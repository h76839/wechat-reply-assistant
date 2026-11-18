namespace WeChatReplyAssistant;

public static class HistoryTests
{
    public static async Task<List<TestResult>> RunAsync()
    {
        var result = new List<TestResult>();
        async Task Check(string name, Func<Task> body)
        { try { await body(); result.Add(new(name, true, "通过；仅使用虚构数据")); } catch (Exception error) { result.Add(new(name, false, error.ToString())); } }
        void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        await Check("时间分段、精确标签和未显示时间不混淆", () =>
        {
            var messages = ChatParser.Parse([
                new("第一条", 40, 10, 100, 16, "对方"),
                new("昨天 17:58", 340, 50, 100, 16),
                new("第二条", 40, 90, 100, 16, "对方"),
                new("第三条", 600, 140, 100, 16, "我"),
                new("今天 08:15", 340, 180, 100, 16),
                new("第四条", 40, 220, 100, 16, "对方")], 830);
            Require(messages.Count == 4 && messages[0].TimeLabel == null && messages[1].TimeIsDirect && !messages[2].TimeIsDirect && messages[3].TimeLabel == "今天08:15", "时间归属错误");
            var transcript = ChatParser.Transcript(messages);
            Require(transcript.Contains("[时间未显示]") && transcript.Contains("[同一时间段：昨天17:58]"), "时间来源没有明确标注");
            Require(new[] { "2026年10月20日 17:58", "10月20日 17:58", "星期二 20:15", "2026/10/20 17:58" }.All(ChatParser.IsTimestamp), "日期时间格式未识别");
            return Task.CompletedTask;
        });
        await Check("文字消息本身是时间时仍保留为消息", () =>
        {
            var messages = ChatParser.Parse([new("17:58", 600, 90, 100, 16, "我")], 830);
            Require(messages.Count == 1 && messages[0].Text == "17:58", "时间文本气泡被误删"); return Task.CompletedTask;
        });
        await Check("单页上限从16条扩展至30条", () =>
        {
            var messages = ChatParser.Parse(Enumerable.Range(1, 36).Select(i => new OcrLine("消息" + i, 40, i * 45, 100, 16, "对方")), 830);
            Require(messages.Count == 30 && messages[0].Text == "消息7" && messages[^1].Text == "消息36", "最近30条截取错误"); return Task.CompletedTask;
        });
        await Check("跨屏重叠合并且保留相邻相同内容", () =>
        {
            ChatMessage M(string text, int i) => new("对方", text, i * 50);
            var history = new ChatHistory([M("锚点甲", 1), M("好", 2), M("好", 3), M("锚点乙", 4)]);
            Require(history.PrependOlder([M("更早消息", 0), M("锚点甲", 1), M("好", 2), M("好", 3)]), "未合并重叠页面");
            Require(history.Recent().Count == 5 && history.Recent().Count(x => x.Text == "好") == 2, "重复消息被吞掉或页面被重复添加");
            Require(!history.PrependOlder([M("没有重叠1", 1), M("没有重叠2", 2)]), "不确定页面仍被拼接"); return Task.CompletedTask;
        });
        await Check("补读旧时间标签后更新同一时间段", () =>
        {
            var history = new ChatHistory([new("对方", "锚点甲", 0), new("我", "锚点乙", 50), new("对方", "最新", 100)]);
            Require(history.PrependOlder([new("对方", "更早", 0, "昨天17:58", true), new("对方", "锚点甲", 50, "昨天17:58"), new("我", "锚点乙", 100, "昨天17:58")]), "时间上下文未拼接");
            Require(history.Recent().All(x => x.TimeLabel == "昨天17:58") && !history.Recent()[^1].TimeIsDirect, "为未显示时间的消息编造了精确时间"); return Task.CompletedTask;
        });
        await Check("两条准确锚点之间允许少量OCR差异，数字变化不能合并", () =>
        {
            ChatMessage M(string text, int i) => new(i % 2 == 0 ? "我" : "对方", text, i * 50);
            var original = new[] { M("第一条准确锚点消息内容足够长", 1), M("这是第35条测试消息内容足够长", 2), M("第三条准确锚点消息内容足够长", 3) };
            var history = new ChatHistory(original);
            Require(history.PrependOlder([M("更早的历史消息", 0), original[0], original[1] with { Text = "这是第35条测试氵肖息内容足够长" }, original[2]]), "准确锚点之间的字形变化无法合并");
            Require(history.Recent().Count == 4, "同一消息被重复添加");
            var separated = new ChatHistory(original);
            Require(!separated.PrependOlder([M("其他历史消息", 0), original[0], original[1] with { Text = "这是第36条测试消息内容足够长" }, original[2]]), "数字不同的消息被错误合并");
            return Task.CompletedTask;
        });
        await Check("自动翻页读取最近30条并回到最新位置", async () =>
        {
            using var viewport = new FakeViewport(42);
            var collected = await HistoryCollector.ReadAsync(viewport, "测试甲", null, default);
            Require(collected.ReachedTarget && collected.AtLatest && viewport.AtBottom, "未收集到30条或未回到最新位置");
            Require(collected.Observation.Messages.Count == 30 && collected.Observation.Messages[0].Text == "消息13" && collected.Observation.Messages[^1].Text == "消息42", "读取范围错误");
            Require(collected.Observation.Messages.All(x => x.TimeLabel != null), "可见的时间上下文没有传递");
        });
        await Check("少于30条时报告实际数量", async () =>
        {
            using var viewport = new FakeViewport(9);
            var collected = await HistoryCollector.ReadAsync(viewport, "测试甲", null, default);
            Require(!collected.ReachedTarget && collected.AtLatest && collected.Observation.Messages.Count == 9 && collected.Status.Contains("9/30"), "不足30条时错误宣称完成");
        });
        await Check("补读过程中联系人变化立即停止", async () =>
        {
            using var viewport = new FakeViewport(42) { SwitchAfterScroll = 2 };
            try { await HistoryCollector.ReadAsync(viewport, "测试甲", null, default); throw new Exception("联系人变化未中止"); }
            catch (OperationCanceledException) { Require(viewport.ScrollCount == 2, "切换后仍继续滚动"); }
        });
        await Check("取消补读后不再滚动或复位", async () =>
        {
            using var source = new CancellationTokenSource();
            using var viewport = new FakeViewport(42) { CancelAfterScroll = () => source.Cancel() };
            try { await HistoryCollector.ReadAsync(viewport, "测试甲", null, source.Token); throw new Exception("取消未生效"); }
            catch (OperationCanceledException) { Require(viewport.ScrollCount == 1, "取消后仍进行了滚动"); }
        });
        await Check("新消息到来保留最近30条及时间，浏览旧页不替换最新消息", () =>
        {
            var data = Enumerable.Range(1, 34).Select(i => new ChatMessage("对方", "消息" + i, i * 40, "昨天17:58", i == 1)).ToList();
            var history = new ChatHistory(data.Take(30));
            Require(history.AppendNewer(data.Skip(26)), "新消息未合并");
            var recent = history.Recent();
            Require(recent.Count == 30 && recent[0].Text == "消息5" && recent[^1].Text == "消息34", "新消息窗口没有保持30条");
            Require(!history.AppendNewer(data.Take(8)), "旧页面被当作最新消息"); return Task.CompletedTask;
        });
        foreach (var count in new[] { 1, 17, 60, 120, 300 })
        {
            await Check($"按指定条数补读{count}条、保留时间并返回最新", async () =>
            {
                using var viewport = new FakeViewport(count + 12);
                var collected = await HistoryCollector.ReadAsync(viewport, "测试甲", null, default, count);
                var messages = collected.Observation.Messages;
                Require(collected.ReachedTarget && collected.AtLatest && viewport.AtBottom, "未完成补读或未回到底部");
                Require(messages.Count == count && messages[0].Text == "消息13" && messages[^1].Text == "消息" + (count + 12), "指定条数被截断或消息范围错误");
                Require(messages.All(x => x.TimeLabel != null), "时间背景丢失");
            });
        }
        await Check("大于原缓存上限时新消息仍保留自定义120条", () =>
        {
            var data = Enumerable.Range(1, 125).Select(i => new ChatMessage("对方", "消息" + i, i * 40, "昨天17:58", i == 1)).ToList();
            var history = new ChatHistory(data.Take(120), 120);
            Require(history.AppendNewer(data.Skip(116)), "新消息未合并");
            var recent = history.Recent();
            Require(recent.Count == 120 && recent[0].Text == "消息6" && recent[^1].Text == "消息125", "缓存仍被90条限制");
            return Task.CompletedTask;
        });
        await Check("仅选1条时保留本机重叠锚点，后续识别仍可对齐", async () =>
        {
            using var viewport = new FakeViewport(13);
            var collected = await HistoryCollector.ReadAsync(viewport, "测试甲", null, default, 1);
            var buffer = new ChatHistory(collected.BufferedMessages, 1);
            var latestPage = await viewport.ReadAsync(default);
            Require(buffer.AppendNewer(latestPage.Messages), "少量上下文丢失跨屏匹配锚点");
            Require(buffer.Recent().Count == 1 && buffer.Recent()[0].Text == "消息13", "本机锚点混入给模型的上下文");
        });
        await Check("不足自定义条数时显示实际数量和目标数", async () =>
        {
            using var viewport = new FakeViewport(45);
            var collected = await HistoryCollector.ReadAsync(viewport, "测试甲", null, default, 60);
            Require(!collected.ReachedTarget && collected.AtLatest && collected.Observation.Messages.Count == 45 && collected.Status.Contains("45/60"), "不足时错误宣称读取60条");
        });
        await Check("自定义输入边界校验并在无效目标下拒绝滚动", async () =>
        {
            Require(new[] { "1", "60", " 120 ", "300" }.All(text => ChatHistory.TryParseCount(text, out _)), "有效条数被拒绝");
            Require(new[] { "", "0", "-1", "301", "1.5", "abc", "99999999999" }.All(text => !ChatHistory.TryParseCount(text, out _)), "无效输入未拒绝");
            using var viewport = new FakeViewport(42);
            try { await HistoryCollector.ReadAsync(viewport, "测试甲", null, default, 301); throw new Exception("无效目标仍被接受"); }
            catch (ArgumentOutOfRangeException) { Require(viewport.ScrollCount == 0, "无效条数仍触发滚动"); }
        });
        await Check("条数保存、旧版配置兼容和损坏数值回退", () =>
        {
            var originalDirectory = SettingsStore.OverrideDirectory;
            var directory = System.IO.Path.Combine(SettingsStore.CacheDirectory, "settings-count-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                SettingsStore.OverrideDirectory = directory;
                var store = new SettingsStore();
                store.Save(new AssistantSettings { HistoryMessageCount = 60, CustomHistoryMessageCount = 120 });
                Require(store.Load().HistoryMessageCount == 60 && store.Load().CustomHistoryMessageCount == 120, "选择的条数未保存");
                System.IO.File.WriteAllText(SettingsStore.FilePath, "{}");
                Require(store.Load().HistoryMessageCount == 30 && store.Load().CustomHistoryMessageCount == 90, "旧版设置没有默认值");
                System.IO.File.WriteAllText(SettingsStore.FilePath, "{\"HistoryMessageCount\":301,\"CustomHistoryMessageCount\":0}");
                Require(store.Load().HistoryMessageCount == 30 && store.Load().CustomHistoryMessageCount == 90, "异常设置没有回退");
            }
            finally
            {
                SettingsStore.OverrideDirectory = originalDirectory;
                if (System.IO.Directory.Exists(directory)) System.IO.Directory.Delete(directory, true);
            }
            return Task.CompletedTask;
        });
        return result;
    }
    private sealed class FakeViewport : IHistoryViewport
    {
        private readonly List<ChatMessage> data;
        private int offset;
        public int ScrollCount;
        public int SwitchAfterScroll = int.MaxValue;
        public Action? CancelAfterScroll;
        public bool AtBottom => offset == Math.Max(0, data.Count - 8);
        public FakeViewport(int count)
        {
            data = Enumerable.Range(1, count).Select(i => new ChatMessage(i % 2 == 0 ? "我" : "对方", "消息" + i, 0, "昨天" + new DateTime(2026, 10, 20, 17, 0, 0).AddMinutes((i - 1) / 4).ToString("HH:mm"), (i - 1) % 4 == 0)).ToList();
            offset = Math.Max(0, count - 8);
        }
        public Task<ChatObservation> ReadAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string? visibleTime = null;
            var page = data.Skip(offset).Take(8).Select((m, i) =>
            { if (m.TimeIsDirect) visibleTime = m.TimeLabel; return m with { Y = 30 + i * 45, TimeLabel = visibleTime }; }).ToList();
            var title = ScrollCount >= SwitchAfterScroll ? "另一个联系人" : "测试甲";
            return Task.FromResult(new ChatObservation(title, page, ChatParser.Fingerprint(title, page), true, "offset:" + offset));
        }
        public Task ScrollAsync(int notches, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); ScrollCount++;
            offset = Math.Clamp(offset + (notches > 0 ? -3 : 12), 0, Math.Max(0, data.Count - 8));
            CancelAfterScroll?.Invoke(); return Task.CompletedTask;
        }
        public void Dispose() { }
    }
}
