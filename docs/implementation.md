# 实现与验证

## 补读流程

```mermaid
flowchart TD
  A["进入已开启的单聊，或手动选择条数"] --> B["核对微信前台窗口、联系人和位置"]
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
| [ScreenReader.cs](../src/ScreenReader.cs) | 验证微信窗口、按 DPI 换算区域、OCR、发言人与时间标签识别 |
| [HistoryViewport.cs](../src/HistoryViewport.cs) | 滚轮输入、翻页等待与停止条件 |
| [ChatHistory.cs](../src/ChatHistory.cs) | 重叠匹配、合并、时间补全与最近消息窗口 |
| [MainWindow.xaml.cs](../src/MainWindow.xaml.cs) | 自动与手动触发、联系人许可、界面状态 |
| [ReplyClient.cs](../src/ReplyClient.cs) | 服务商路由、请求与回复解析 |
| [SelfTests.cs](../src/SelfTests.cs) 和 [HistoryTests.cs](../src/HistoryTests.cs) | 使用虚构数据与模拟接口的自检 |

0.4.1 在旧标题区域 OCR 返回空结果时识别微信顶部，再从原来的标题区域筛选文本。此前在微信 4.1.15.55 和 Windows 150% 缩放下复现了短标题识别失败，同一环境下修复后连续三次成功读取标题和可见文字。

## 重现测试

请先在仓库根目录运行 `build.ps1 -Test`。自检覆盖标题识别、时间分段、跨屏去重、条数边界、取消补读和两种提供商的模拟请求。

需要测试实际翻页时，可在构建后执行下方命令并将打开的虚构聊天置于前台。为避免中断，等待报告生成后再移动鼠标。

```powershell
$report = Join-Path $PWD 'cache/history-fixture.json'
Start-Process -Wait -FilePath .\app\WeChatReplyAssistant.exe -ArgumentList @('--history-self-test', ('"' + $report + '"'), '--history-count', '60')
Get-Content -LiteralPath $report -Raw -Encoding utf8
```

将 `--history-self-test` 换成 `--diagnose-window`，并去掉 `--history-count` 及条数，可以对前台真实微信执行只读诊断。建议改用另一个报告文件名。诊断记录窗口几何、DPI、标题长度、消息数量和错误等信息。

## DeepSeek 上下文缓存实验

曾以 `deepseek-flash` 和相同的 60 条虚构消息重复请求三次。按 API 返回的命中 token 数除以输入 token 数得到以下结果。

| 请求 | 输入 token | 命中 token | 未命中 token | 命中率 |
| --- | ---: | ---: | ---: | ---: |
| 首次 | 1,983 | 0 | 1,983 | 0% |
| 第二次 | 1,983 | 1,792 | 191 | 90.37% |
| 第三次 | 1,983 | 1,792 | 191 | 90.37% |

三次合计 60.25%。这组结果只反映当时重复发送同一份合成上下文的测试。应用目前没有记录日常请求的缓存统计。原始 API 报告和本机诊断输出不随源码分发。
