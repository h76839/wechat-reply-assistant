# 实现与验证

## 补读流程

```mermaid
flowchart TD
  A["进入已开启的会话，或手动选择条数"] --> B["核对前台窗口、平台、会话类型和位置"]
  B --> C["下滚并确认聊天底部"]
  C --> D["在本机识别可见文字及时间标签"]
  D --> E{"已有足够消息与时间线索，或无法继续？"}
  E -- 否 --> F["向上滚动，按重叠消息合并去重"]
  F --> D
  E -- 是 --> G["返回底部并尝试合并期间出现的新消息"]
  G --> H{"确认回到最新位置？"}
  H -- 是 --> I["使用最近 N 条作为上下文"]
  H -- 否 --> J["显示结果，暂停生成建议"]
```

滚动前后持续检查窗口和联系人。主动取消后停止滚动。重叠匹配不够可靠时保留已读取部分。在达到目标但最早一条缺少时间背景时，程序会尝试额外读取少量消息以寻找标签，最终仍只保留最近 N 条供界面和模型使用。

| 文件 | 职责 |
| --- | --- |
| [ScreenReader.cs](../src/ScreenReader.cs) | 验证前台聊天窗口、按 DPI 换算区域、OCR、发言人与时间标签识别 |
| [WeChatLayout.cs](../src/WeChatLayout.cs) | 根据浅色界面分隔线估计侧栏、标题和输入区尺寸 |
| [QqLayout.cs](../src/QqLayout.cs) | 用 Windows 无障碍接口获取 QQNT 的消息列表边界，排除输入框和群成员侧栏 |
| [HistoryViewport.cs](../src/HistoryViewport.cs) | 滚轮输入、翻页等待与停止条件 |
| [ChatHistory.cs](../src/ChatHistory.cs) | 重叠匹配、合并、时间补全与最近消息窗口 |
| [MainWindow.xaml.cs](../src/MainWindow.xaml.cs) | 自动与手动触发、联系人许可、界面状态 |
| [ReplyClient.cs](../src/ReplyClient.cs) | 服务商路由、请求与回复解析 |
| [SelfTests.cs](../src/SelfTests.cs) 和 [HistoryTests.cs](../src/HistoryTests.cs) | 使用虚构数据与模拟接口的自检 |

0.4.1 在旧标题区域 OCR 返回空结果时识别微信顶部，再从原来的标题区域筛选文本。此前在微信 4.1.15.55 和 Windows 150% 缩放下复现了短标题识别失败，同一环境下修复后连续三次成功读取标题和可见文字。

0.5.0 使用标题末尾的人数判断群聊。设置和跨屏校验使用固定群名称及会话类型。群消息结合昵称位置、文字气泡颜色与行间背景来归属发言者。补读合并时可用重叠页中读到的昵称补全一侧缺失的昵称，同时仍需要可靠的重叠消息。自 0.5.2 起，群聊沿用单聊的自动生成条件和请求上限。

0.6.0 加入 Windows QQNT。会话设置、补读结果和建议按平台区分，缺少平台字段的旧会话设置按微信读取。当前适配中文浅色主题 QQ 主窗口的消息页。

## 重现测试

请先在仓库根目录运行 `build.ps1 -Test`。自检覆盖标题识别、时间分段、跨屏去重、条数边界、取消补读和两种提供商的模拟请求。

需要测试实际翻页时，可在构建后执行下方命令并将打开的虚构聊天置于前台。为避免中断，等待报告生成后再移动鼠标。

```powershell
$report = Join-Path $PWD 'cache/history-fixture.json'
Start-Process -Wait -FilePath .\app\WeChatReplyAssistant.exe -ArgumentList @('--history-self-test', ('"' + $report + '"'), '--history-count', '60')
Get-Content -LiteralPath $report -Raw -Encoding utf8
```

在参数数组末尾加入 `'--group-fixture'`，可改为虚构群聊并检查两位成员和自己的发言。
加入 `'--qq-fixture'` 可使用 QQ 浅色气泡和消息列表。加入 `'--layout-fixture'` 可改变侧栏、标题与输入区的尺寸。

将 `--history-self-test` 换成 `--diagnose-window`，并去掉 `--history-count` 及条数，可以对前台微信或 QQ 执行本地诊断。改用另一个报告文件名。诊断记录窗口几何、DPI、标题长度、消息数量和错误。对于 QQ，可增加 `--layout-only`，只检查窗口定位，不截图或识别聊天文字。

## DeepSeek 上下文缓存实验

曾以 `deepseek-flash` 和相同的 60 条虚构消息重复请求三次。按 API 返回的命中 token 数除以输入 token 数得到以下结果。

| 请求 | 输入 token | 命中 token | 未命中 token | 命中率 |
| --- | ---: | ---: | ---: | ---: |
| 首次 | 1,983 | 0 | 1,983 | 0% |
| 第二次 | 1,983 | 1,792 | 191 | 90.37% |
| 第三次 | 1,983 | 1,792 | 191 | 90.37% |

三次合计 60.25%。这组结果只反映当时重复发送同一份合成上下文的测试。应用目前没有记录日常请求的缓存统计。原始 API 报告和本机诊断输出不随源码分发。
