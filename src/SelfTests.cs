using System.Drawing;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace WeChatReplyAssistant;

public record TestResult(string Name, bool Passed, string Detail);

public static class SelfTests
{
    public static async Task<List<TestResult>> RunAsync()
    {
        var tests = new List<TestResult>();
        async Task Check(string name, Func<Task<string>> test)
        {
            try { tests.Add(new(name, true, await test())); }
            catch (Exception e) { tests.Add(new(name, false, e.ToString())); }
        }
        void Require(bool value, string message) { if (!value) throw new Exception(message); }
        await Check("数据和临时缓存跟随程序位置", () =>
        {
            var expectedData = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "data"));
            var expectedCache = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "cache"));
            Require(SettingsStore.DirectoryPath == expectedData && SettingsStore.CacheDirectory == expectedCache, "数据目录未跟随程序位置");
            Require(Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) == Path.Combine(expectedCache, "tmp"), "临时缓存仍指向原目录");
            Require(Directory.Exists(expectedData), "数据目录未创建");
            return Task.FromResult("数据目录及运行临时目录均位于程序所在盘");
        });
        await Check("自动定位适应侧栏、标题和输入框大小，边界不明时保留备用", () =>
        {
            foreach (var (scale, sidebar, header, input) in new[] { (1.0, 235, 72, 100), (1.5, 385, 96, 205) })
            {
                int Px(int value) => (int)(value * scale);
                using var frame = new Bitmap(Px(1000), Px(720), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using var graphics = Graphics.FromImage(frame);
                using var sideFill = new SolidBrush(Color.FromArgb(224, 226, 225));
                using var edge = new SolidBrush(Color.FromArgb(230, 230, 230));
                var topOfInput = frame.Height - Px(input);
                graphics.Clear(Color.FromArgb(247, 247, 247));
                Require(WeChatLayout.Detect(frame, scale) == default, "无可靠边界时不应自动选择坐标");
                graphics.FillRectangle(sideFill, 0, 0, Px(sidebar), frame.Height);
                var partial = WeChatLayout.Detect(frame, scale);
                Require(partial.Sidebar == Px(sidebar) && partial.Header == null && partial.Input == null, "缺失的分隔线应保留备用尺寸");
                graphics.FillRectangle(Brushes.White, Px(sidebar) + Px(8), topOfInput, frame.Width - Px(sidebar) - Px(16), Px(input));
                graphics.FillRectangle(edge, Px(sidebar), Px(header), frame.Width - Px(sidebar), Px(1));
                graphics.FillRectangle(Brushes.Black, Px(sidebar) + Px(74), Px(header) + Px(1), Px(205), Px(16));
                using var noticeEdge = new SolidBrush(Color.FromArgb(217, 217, 217));
                graphics.FillRectangle(noticeEdge, Px(sidebar), Px(header + 20), frame.Width - Px(sidebar), Px(1));
                graphics.FillRectangle(edge, Px(sidebar) + Px(8), topOfInput, frame.Width - Px(sidebar) - Px(16), Px(1));
                graphics.FillRectangle(edge, Px(sidebar) + Px(30), Px(130), Px(180), Px(35));
                var detected = WeChatLayout.Detect(frame, scale);
                Require(detected.Sidebar == Px(sidebar) && detected.Header == Px(header) && detected.Input == Px(input), $"识别坐标不正确：{detected}");
                graphics.FillRectangle(Brushes.Black, Px(sidebar) + Px(50), topOfInput - Px(7), Px(390), Px(5));
                var aboveEditor = WeChatLayout.Detect(frame, scale);
                Require(aboveEditor.Input == Px(input), $"滚动消息靠近输入区时丢失分隔线：{aboveEditor}");
            }
            var target = new ChatTarget("测试", new IntPtr(1), new Rectangle(20, 20, 1000, 720),
                new Rectangle(300, 100, 450, 40), new Rectangle(300, 140, 700, 430), "自动");
            Require(target.SameLayout(target with { ChatArea = new Rectangle(300, 141, 700, 429) }) &&
                !target.SameLayout(target with { ChatArea = new Rectangle(300, 152, 700, 418) }) &&
                !target.SameLayout(target with { WindowBounds = new Rectangle(21, 20, 1000, 720) }), "区域稳定性校验错误");
            return Task.FromResult("验证 100% 和 150% 缩放以及缺少分隔线时的回退");
        });
        await Check("按位置区分发言人并排除时间", () =>
        {
            var messages = ChatParser.Parse([new("17:58", 390, 10, 40, 14), new("晚上有空吗", 65, 60, 100, 20), new("我先确认一下", 650, 120, 130, 20)], 830);
            Require(messages.Count == 2 && messages[0].Sender == "对方" && messages[1].Sender == "我", "发言人或时间过滤失败");
            return Task.FromResult(ChatParser.Transcript(messages));
        });
        await Check("QQ 区域排除群成员栏和输入框，识别浅色文字气泡", () =>
        {
            var bounds = new Rectangle(-200, 70, 1088, 825);
            var list = new Rectangle(107, 161, 600, 581);
            var (title, chat) = QqLayout.FromMessageList(bounds, list, 1);
            Require(title.Left == list.Left && title.Bottom < list.Top && list.Contains(chat) &&
                chat.Right < list.Right && chat.Bottom < list.Bottom, "QQ 区域超出消息列表");
            using var image = new Bitmap(600, 250);
            using (var graphics = Graphics.FromImage(image))
            {
                graphics.Clear(Color.FromArgb(242, 242, 242));
                using var blue = new SolidBrush(Color.FromArgb(203, 233, 251));
                graphics.FillRectangle(Brushes.White, 56, 60, 215, 31);
                graphics.FillRectangle(blue, 357, 114, 194, 31);
            }
            var timeline = BubbleClassifier.Timeline(image, [
                new("17:58", 277, 10, 46, 12), new("小林", 69, 42, 28, 12),
                new("今天有空吗", 69, 67, 96, 14), new("我先看看", 368, 122, 76, 14),
                new("界面提示", 69, 171, 64, 14)
            ], true, 1, platform: ChatPlatform.QQ);
            var messages = ChatParser.Parse(timeline, image.Width);
            Require(messages.Select(x => x.Sender).SequenceEqual(["群成员 · 小林", "我"]) &&
                messages.All(x => x.TimeLabel == "17:58"), "QQ 气泡、时间或发言人识别错误");
            return Task.FromResult("群成员侧栏不进识别区，灰底界面文字不进入上下文");
        });
        await Check("QQ 和微信的同名会话独立授权，请求与旧配置兼容", async () =>
        {
            var fake = new FakeHandler();
            using var client = new ReplyClient(fake);
            var legacy = JsonSerializer.Deserialize<ContactProfile>("""{"Name":"周末群","IsGroup":true,"Enabled":true}""")!;
            var qq = new ContactProfile { Name = "周末群", IsGroup = true, Enabled = true, Platform = ChatPlatform.QQ };
            var settings = new AssistantSettings { CloudEnabled = true, ProtectedApiKey = Secrets.Protect("local-test-placeholder") };
            var messages = new List<ChatMessage> { new("群成员 · 小林", "要去公园吗？", 10) };
            var qqFrame = new ChatObservation("周末群(8)", messages, "test", Platform: ChatPlatform.QQ);
            var wechatFrame = qqFrame with { Platform = ChatPlatform.WeChat };
            Require(legacy.Platform == ChatPlatform.WeChat && RequestPolicy.CanSend(settings, legacy, wechatFrame, automatic: true), "旧配置未保留微信权限");
            Require(!RequestPolicy.CanSend(settings, legacy, qqFrame, automatic: true) && !RequestPolicy.CanSend(settings, qq, wechatFrame), "同名会话串用平台权限");
            Require(!RequestPolicy.CanSend(settings, qq, qqFrame with { IsTest = true }), "QQ 测试窗口可联网");
            var gate = new SessionGate();
            gate.Reset(qqFrame.Title, ChatPlatform.QQ);
            Require(gate.IsCurrent(gate.Epoch, "周末群(9)", ChatPlatform.QQ) &&
                !gate.IsCurrent(gate.Epoch, qqFrame.Title, ChatPlatform.WeChat), "QQ 请求会应用到微信会话");
            Require(ChatParser.Fingerprint(qqFrame.Title, messages, qqFrame.Platform) != ChatParser.Fingerprint(wechatFrame.Title, messages, wechatFrame.Platform), "平台切换没有改变上下文指纹");
            var result = await client.GenerateAsync(settings, qq, qqFrame, default);
            using var payload = JsonDocument.Parse(fake.Body);
            Require(result.Count == 3 && fake.Calls == 1 &&
                payload.RootElement.GetProperty("instructions").GetString()!.Contains("QQ回复顾问"), "QQ 回复请求未使用对应的平台");
            return "使用虚构会话和模拟接口验证";
        });
        await Check("跨聊天及关闭联系人使旧请求失效", () =>
        {
            var gate = new SessionGate(); gate.Reset("测试甲"); var old = gate.Epoch; gate.Reset("测试乙");
            Require(!gate.IsCurrent(old, "测试甲"), "跨聊天旧请求仍有效"); var pending = gate.Epoch; gate.Reset("测试乙");
            Require(!gate.IsCurrent(pending, "测试乙"), "关闭后旧请求仍有效");
            return Task.FromResult("旧请求均被拒绝");
        });
        await Check("群聊人数变化保留会话设置，单聊与群聊隔离", () =>
        {
            Require(ChatParser.NormalizeTitle("测试 甲") == "测试甲", "标题空格处理失败");
            var group = new ContactProfile { Name = "项目群(2026)", Enabled = true, IsGroup = true };
            var existing = JsonSerializer.Deserialize<ContactProfile>("""{"Name":"项目群","Enabled":true}""")!;
            Require(group.Matches("项目群（2026）（12）") && group.Matches("项目群(2026)(13)"), "人数变化或群名内部数字处理错误");
            Require(!existing.IsGroup && existing.Matches("项目群") && !existing.Matches("项目群(12)"), "旧版联系人权限被用于群聊");
            var gate = new SessionGate();
            gate.Reset("测试群（12）");
            Require(gate.IsCurrent(gate.Epoch, "测试群(13)") && !gate.IsCurrent(gate.Epoch, "测试群"), "切换会话的判断错误");
            return Task.FromResult("旧配置仍按单聊解释，稳定群名按类型匹配");
        });
        await Check("群聊成员昵称、多行气泡、缺失昵称与自己的气泡", () =>
        {
            using var image = new Bitmap(830, 295);
            using (var graphics = Graphics.FromImage(image))
            {
                graphics.Clear(Color.FromArgb(247, 247, 247));
                using var incoming = new SolidBrush(Color.FromArgb(235, 235, 235));
                using var outgoing = new SolidBrush(Color.FromArgb(155, 235, 144));
                graphics.FillRectangle(incoming, 68, 50, 220, 47);
                graphics.FillRectangle(incoming, 68, 123, 220, 31);
                graphics.FillRectangle(incoming, 68, 174, 220, 28);
                graphics.FillRectangle(outgoing, 570, 227, 215, 31);
            }
            OcrLine[] lines = [
                new("17:58", 395, 5, 40, 13),
                new("小林", 81, 35, 29, 12), new("第一行", 81, 55, 48, 14),
                new("第二行", 82, 76, 48, 14),
                new("我", 81, 108, 14, 10), new("我是群成员的同名昵称", 81, 132, 145, 14),
                new("另一个未识别昵称的消息", 81, 183, 160, 14),
                new("我的回复", 583, 235, 70, 14)
            ];
            var messages = ChatParser.Parse(BubbleClassifier.Timeline(image, lines, true, 1), image.Width);
            Require(messages.Select(x => x.Sender).SequenceEqual(["群成员 · 小林", "群成员 · 我", ChatParser.UnknownGroupSender, "我"]), ChatParser.Transcript(messages));
            Require(messages[0].Text == "第一行\n第二行" && messages[0].TimeIsDirect && messages.All(x => x.TimeLabel == "17:58"), "多行或时间标签错误");
            var recovered = ChatParser.Parse(BubbleClassifier.Timeline(image, lines.Where(x => x.Text != "小林"), true, 1, lines), image.Width);
            Require(recovered.SequenceEqual(messages), "备用 OCR 未正确补充昵称，或改变了消息正文");
            return Task.FromResult("群昵称与本人不会混淆，缺失昵称有独立标记");
        });
        await Check("已开启的群聊可自动请求，模型收到成员区分", async () =>
        {
            var fake = new FakeHandler();
            using var client = new ReplyClient(fake);
            var settings = new AssistantSettings { CloudEnabled = true, ProtectedApiKey = Secrets.Protect("local-test-placeholder") };
            var group = new ContactProfile { Name = "虚构群", Enabled = true, IsGroup = true };
            var observation = new ChatObservation("虚构群（12）", [new("群成员 · 小林", "周六拍照吗？", 30), new(ChatParser.UnknownGroupSender, "我有空", 60)], "test");
            Require(RequestPolicy.CanSend(settings, group, observation, automatic: true), "已开启群聊的其他成员发言未触发自动请求");
            var ownLast = observation with { Messages = [.. observation.Messages, new("我", "收到", 90)] };
            Require(!RequestPolicy.CanSend(settings, group, ownLast, automatic: true) && RequestPolicy.CanSend(settings, group, ownLast), "最后由本人发言时只应允许手动请求");
            Require(!RequestPolicy.CanSend(settings, group, observation with { Title = "另一群(12)" }, automatic: true) &&
                !RequestPolicy.CanSend(settings, group, observation with { IsTest = true }, automatic: true), "未通过群聊的会话或测试数据校验");
            Require(!RequestPolicy.CanSend(settings, new() { Name = "虚构群", Enabled = true }, observation, automatic: true), "单聊许可被用于群聊");
            group.Enabled = false;
            Require(!RequestPolicy.CanSend(settings, group, observation, automatic: true), "关闭辅助的群聊仍允许自动请求");
            group.Enabled = true;
            settings.CloudEnabled = false;
            Require(!RequestPolicy.CanSend(settings, group, observation, automatic: true), "云端辅助关闭时仍允许自动请求");
            settings.CloudEnabled = true;
            var result = await client.GenerateAsync(settings, group, observation, default);
            using var payload = JsonDocument.Parse(fake.Body);
            var instructions = payload.RootElement.GetProperty("instructions").GetString()!;
            var input = payload.RootElement.GetProperty("input").GetString()!;
            Require(result.Count == 3 && fake.Calls == 1 && instructions.Contains("多人群聊") &&
                input.Contains("群成员 · 小林") && input.Contains(ChatParser.UnknownGroupSender), "请求丢失群聊提示或发言人标签");
            return "使用模拟接口核对群聊提示和发言标签";
        });
        await Check("密钥 Windows 用户加密往返", () =>
        {
            var ciphertext = Secrets.Protect("local-test-placeholder");
            Require(ciphertext != "local-test-placeholder" && Secrets.Unprotect(ciphertext) == "local-test-placeholder", "加密往返失败");
            return Task.FromResult("仅使用虚构测试值");
        });
        await Check("未启用云端或联系人时零网络调用", async () =>
        {
            var fake = new FakeHandler(); using var client = new ReplyClient(fake);
            var settings = new AssistantSettings { ProtectedApiKey = Secrets.Protect("local-test-placeholder") };
            var profile = new ContactProfile { Name = "测试甲", Enabled = true };
            var observation = new ChatObservation("测试甲", [new("对方", "你好", 0)], "test");
            try { await client.GenerateAsync(settings, profile, observation, default); } catch (InvalidOperationException) { }
            Require(fake.Calls == 0, "云端关闭仍请求网络");
            settings.CloudEnabled = true; profile.Enabled = false;
            try { await client.GenerateAsync(settings, profile, observation, default); } catch (InvalidOperationException) { }
            Require(fake.Calls == 0, "联系人关闭仍请求网络");
            profile.Enabled = true;
            Require(!RequestPolicy.CanSend(settings, profile, observation with { Title = "另一个人" }), "标题不匹配仍允许请求");
            Require(!RequestPolicy.CanSend(settings, profile, observation with { IsTest = true }), "虚构测试窗口仍允许联网");
            return "零网络调用";
        });
        await Check("GPT 请求体与三条回复解析（模拟接口）", async () =>
        {
            var fake = new FakeHandler(); using var client = new ReplyClient(fake);
            var settings = new AssistantSettings { CloudEnabled = true, ProtectedApiKey = Secrets.Protect("local-test-placeholder") };
            var profile = new ContactProfile { Name = "测试甲", Enabled = true, Background = "普通朋友" };
            var result = await client.GenerateAsync(settings, profile, new("测试甲", [new("对方", "晚上有空吗", 0)], "test"), default);
            Require(result.Count == 3 && fake.Calls == 1, "回复解析失败");
            using var payload = JsonDocument.Parse(fake.Body);
            Require(!payload.RootElement.GetProperty("store").GetBoolean(), "未关闭响应存储");
            Require(fake.Url == "https://api.openai.com/v1/responses" && !fake.Body.Contains("base64") && !fake.Body.Contains("测试甲"), "请求含非必要数据");
            return "模拟验证通过；未连接真实 OpenAI";
        });
        await Check("DeepSeek 路由、JSON 请求及三条回复解析（模拟接口）", async () =>
        {
            var fake = new FakeHandler(); using var client = new ReplyClient(fake);
            var settings = new AssistantSettings { Provider = "DeepSeek", Model = "deepseek-flash", CloudEnabled = true, ProtectedApiKey = Secrets.Protect("local-test-placeholder") };
            var profile = new ContactProfile { Name = "虚构测试", Enabled = true };
            var result = await client.GenerateAsync(settings, profile, new(profile.Name, [new("对方", "晚上有空吗", 0)], "test"), default);
            using var payload = JsonDocument.Parse(fake.Body);
            Require(fake.Url == "https://api.deepseek.com/chat/completions" && result.Count == 3, "DeepSeek 路由或解析错误");
            Require(payload.RootElement.GetProperty("messages").GetArrayLength() == 2 && payload.RootElement.GetProperty("response_format").GetProperty("type").GetString() == "json_object", "DeepSeek 请求体格式错误");
            Require(!payload.RootElement.TryGetProperty("store", out _) && !payload.RootElement.TryGetProperty("max_output_tokens", out _), "DeepSeek 收到错误的 Responses API 参数");
            return "仅发送到 DeepSeek 官方域名；模拟返回解析成功";
        });
        await Check("DeepSeek 无效密钥和余额不足的错误提示（模拟接口）", async () =>
        {
            foreach (var code in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.PaymentRequired })
            {
                using var client = new ReplyClient(new FakeHandler { Status = code });
                var settings = new AssistantSettings { Provider = "DeepSeek", CloudEnabled = true, ProtectedApiKey = Secrets.Protect("local-test-placeholder") };
                try { await client.GenerateAsync(settings, new() { Name = "虚构测试", Enabled = true }, new("虚构测试", [new("对方", "你好", 0)], "test"), default); throw new Exception("未识别错误状态"); }
                catch (InvalidOperationException error) { Require(error.Message.Contains(code == HttpStatusCode.Unauthorized ? "密钥" : "余额"), "错误提示不正确"); }
            }
            return "401 与 402 均返回可操作提示，不泄露密钥";
        });
        await Check("Windows 中文 OCR 识别双方气泡", async () =>
        {
            var ocr = new LocalOcr();
            using var image = new Bitmap(830, 350);
            using (var graphics = Graphics.FromImage(image))
            {
                graphics.Clear(Color.FromArgb(247, 247, 247));
                using var font = new Font("Microsoft YaHei UI", 17, GraphicsUnit.Pixel);
                using var gray = new SolidBrush(Color.FromArgb(235, 235, 235));
                using var green = new SolidBrush(Color.FromArgb(155, 235, 144));
                graphics.FillRectangle(gray, 60, 60, 230, 50); graphics.DrawString("晚上有空吗", font, Brushes.Black, 75, 75);
                graphics.FillRectangle(green, 580, 150, 210, 50); graphics.DrawString("我先确认一下", font, Brushes.Black, 595, 165);
            }
            var lines = await ocr.ReadAsync(image, 1.5);
            var messages = ChatParser.Parse(BubbleClassifier.TextBubbles(image, lines), image.Width);
            Require(messages.Count == 2 && messages[0].Sender == "对方" && messages[1].Sender == "我", "OCR/气泡识别失败：" + ChatParser.Transcript(messages));
            Require(string.Concat(messages.Select(x => x.Text)).Contains("有空"), "中文文本识别异常：" + ChatParser.Transcript(messages));
            return ocr.Language + "；" + ChatParser.Transcript(messages);
        });
        await Check("气泡颜色区分长回复并排除右侧链接卡片", () =>
        {
            using var image = new Bitmap(830, 280);
            using (var g = Graphics.FromImage(image))
            {
                g.Clear(Color.FromArgb(247, 247, 247));
                using var green = new SolidBrush(Color.FromArgb(155, 235, 144));
                using var gray = new SolidBrush(Color.FromArgb(235, 235, 235));
                g.FillRectangle(green, 150, 30, 640, 55);
                g.FillRectangle(gray, 550, 130, 230, 110);
            }
            var lines = new[] { new OcrLine("这是一条很长的自己发出的回复", 165, 45, 590, 20), new OcrLine("链接预览内容", 565, 150, 160, 20) };
            var messages = ChatParser.Parse(BubbleClassifier.TextBubbles(image, lines), image.Width);
            Require(messages.Count == 1 && messages[0].Sender == "我", "链接卡片或长回复发言人识别错误");
            return Task.FromResult("长回复归为自己；右侧灰色卡片不进入消息");
        });
        await Check("自定义120条完整传入模型请求及动态提示（模拟接口）", async () =>
        {
            foreach (var provider in new[] { "OpenAI", "DeepSeek" })
            {
                var fake = new FakeHandler(); using var client = new ReplyClient(fake);
                var settings = new AssistantSettings { Provider = provider, CloudEnabled = true, ProtectedApiKey = Secrets.Protect("local-test-placeholder"), HistoryMessageCount = 120 };
                var profile = new ContactProfile { Name = "虚构测试", Enabled = true };
                var messages = Enumerable.Range(1, 120).Select(i => new ChatMessage("对方", "虚构内容编号" + i, i, "昨天17:58")).ToList();
                await client.GenerateAsync(settings, profile, new(profile.Name, messages, "test"), default);
                using var payload = JsonDocument.Parse(fake.Body);
                var instruction = provider == "DeepSeek" ? payload.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()! : payload.RootElement.GetProperty("instructions").GetString()!;
                var input = provider == "DeepSeek" ? payload.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()! : payload.RootElement.GetProperty("input").GetString()!;
                using var content = JsonDocument.Parse(input);
                var transcript = content.RootElement.GetProperty("聊天片段").GetString()!;
                Require(instruction.Contains("最近120条") && transcript.Split('\n').Length == 120 && transcript.Contains("虚构内容编号120") && transcript.Contains("昨天17:58"), "传给模型的内容被截断或时间丢失");
            }
            return "两种服务商均收到120条及时间；仅使用模拟接口";
        });
        await Check("完整顶部识别只提取聊天标题，排除搜索与工具栏文字", () =>
        {
            var lines = new[] { new OcrLine("搜索", 120, 75, 65, 18), new OcrLine("h87689", 475, 72, 73, 18), new OcrLine("工具栏", 1300, 73, 70, 18), new OcrLine("时间17:58", 700, 142, 90, 18) };
            Require(ScreenReader.TitleFromHeader(lines, new Rectangle(468, 52, 645, 51)) == "h87689", "标题混入其他区域文字");
            Require(ScreenReader.TitleFromHeader(lines, new Rectangle(900, 52, 200, 51)) == "", "标题不在指定区域仍被接受");
            return Task.FromResult("按照DPI换算后的标题区域过滤；空区域不借用其他文字");
        });
        await Check("150%缩放的短英文数字标题通过完整顶部OCR识别", async () =>
        {
            using var image = new Bitmap(1721, 135);
            using (var graphics = Graphics.FromImage(image))
            {
                graphics.Clear(Color.FromArgb(247, 247, 247));
                using var font = new Font("Microsoft YaHei UI", 18, GraphicsUnit.Pixel);
                graphics.DrawString("搜索", font, Brushes.Gray, 120, 70);
                graphics.DrawString("h87689", font, Brushes.Black, 475, 70);
            }
            var lines = await new LocalOcr().ReadAsync(image, 2);
            var title = ScreenReader.TitleFromHeader(lines, new Rectangle(468, 52, 645, 51));
            Require(title == "h87689", "短标题未正确识别：" + title);
            return "使用虚构标题与真实窗口尺寸比例；无需英文OCR语言包";
        });
        tests.AddRange(await HistoryTests.RunAsync());
        return tests;
    }
    private sealed class FakeHandler : HttpMessageHandler
    {
        public int Calls; public string Body = "", Url = ""; public HttpStatusCode Status = HttpStatusCode.OK;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++; Body = await request.Content!.ReadAsStringAsync(cancellationToken); Url = request.RequestUri!.ToString();
            if (Status != HttpStatusCode.OK) return new(Status);
            var suggestions = JsonSerializer.Serialize(new { suggestions = new[] { new { style = "自然简短", text = "我确认一下，稍后告诉你。" }, new { style = "温和友好", text = "我看看安排，晚点回你呀。" }, new { style = "明确有边界", text = "现在还不能确定，我确认后回复。" } } });
            object result = Url.StartsWith("https://api.deepseek.com/") ? new { choices = new[] { new { finish_reason = "stop", message = new { role = "assistant", content = suggestions } } } } : new { output = new[] { new { type = "message", content = new[] { new { type = "output_text", text = suggestions } } } } };
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(result), Encoding.UTF8, "application/json") };
        }
    }
}
