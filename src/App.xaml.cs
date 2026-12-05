using System.IO;
using System.Windows;

namespace WeChatReplyAssistant;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var dataIndex = Array.IndexOf(e.Args, "--data-dir");
        if (dataIndex >= 0 && dataIndex + 1 < e.Args.Length) SettingsStore.OverrideDirectory = Path.GetFullPath(e.Args[dataIndex + 1]);
        Directory.CreateDirectory(SettingsStore.DirectoryPath);
        var temporaryDirectory = Path.Combine(SettingsStore.CacheDirectory, "tmp");
        Directory.CreateDirectory(temporaryDirectory);
        Environment.SetEnvironmentVariable("TEMP", temporaryDirectory);
        Environment.SetEnvironmentVariable("TMP", temporaryDirectory);
        if (e.Args.Contains("--diagnose-window"))
        {
            var target = e.Args.SkipWhile(a => a != "--diagnose-window").Skip(1).FirstOrDefault() ?? Path.Combine(SettingsStore.CacheDirectory, "window-diagnostic.json");
            _ = RunWindowDiagnostic(target, e.Args.Contains("--layout-only"));
            return;
        }
        if (e.Args.Contains("--history-self-test"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var target = e.Args.SkipWhile(a => a != "--history-self-test").Skip(1).FirstOrDefault() ?? Path.Combine(SettingsStore.CacheDirectory, "history-ui-test.json");
            var countIndex = Array.IndexOf(e.Args, "--history-count");
            int count = ChatHistory.TargetCount;
            if (countIndex >= 0 && (countIndex + 1 >= e.Args.Length || !ChatHistory.TryParseCount(e.Args[countIndex + 1], out count)))
            { Shutdown(2); return; }
            var platform = e.Args.Contains("--qq-fixture") ? ChatPlatform.QQ : ChatPlatform.WeChat;
            _ = RunHistorySelfTest(target, count, e.Args.Contains("--group-fixture"), e.Args.Contains("--layout-fixture"), platform);
            return;
        }
        if (e.Args.Contains("--test-api"))
        {
            var target = e.Args.SkipWhile(a => a != "--test-api").Skip(1).FirstOrDefault() ?? Path.Combine(SettingsStore.CacheDirectory, "connection-test.json");
            _ = RunConnectionTest(target, e.Args);
            return;
        }
        if (e.Args.Contains("--self-test"))
        {
            var target = e.Args.SkipWhile(a => a != "--self-test").Skip(1).FirstOrDefault() ?? "self-test.json";
            _ = RunSelfTest(target);
            return;
        }
        if (e.Args.Contains("--fixture"))
        {
            new FixtureWindow(platform: e.Args.Contains("--qq-fixture") ? ChatPlatform.QQ : ChatPlatform.WeChat).Show();
            return;
        }
        DispatcherUnhandledException += (_, args) =>
        {
            System.Windows.MessageBox.Show("操作未完成：" + args.Exception.Message, "聊天回复助手");
            args.Handled = true;
        };
        new MainWindow().Show();
    }

    private async Task RunWindowDiagnostic(string target, bool layoutOnly)
    {
        for (int wait = 0; wait < 60 && NativeWindow.ForegroundChat() == IntPtr.Zero; wait++) await Task.Delay(500);
        var rows = new List<object>();
        var settings = new SettingsStore().Load();
        for (int i = 0; i < 3; i++)
        {
            try
            {
                var foreground = NativeWindow.GetForegroundWindow();
                var window = NativeWindow.ForegroundChat();
                if (window == IntPtr.Zero) throw new InvalidOperationException("前台窗口未匹配微信或 QQ 主窗口");
                var reader = layoutOnly ? null : new ScreenReader();
                var chat = reader == null ? await ScreenReader.LocateAsync(settings) : await reader.ReadTitleAsync(settings);
                var observation = reader == null ? null : await reader.ReadMessagesAsync(chat, settings);
                rows.Add(new { Success = true, chat.Platform, Foreground = foreground.ToInt64(), Bounds = NativeWindow.Bounds(window).ToString(), Dpi = NativeWindow.GetDpiForWindow(window), TitleLength = chat.Title.Length, IsGroup = ChatParser.IsGroup(chat.Title), chat.TitleArea, chat.ChatArea, chat.LayoutSource, MessageCount = observation?.Messages.Count, NetworkRequests = 0 });
            }
            catch (Exception error) { rows.Add(new { Success = false, Error = error.ToString(), NetworkRequests = 0 }); }
            await Task.Delay(1000);
        }
        File.WriteAllText(target, System.Text.Json.JsonSerializer.Serialize(rows, new System.Text.Json.JsonSerializerOptions { WriteIndented = true, IncludeFields = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        Shutdown();
    }
    private async Task RunSelfTest(string target)
    {
        var result = await SelfTests.RunAsync();
        File.WriteAllText(target, System.Text.Json.JsonSerializer.Serialize(result, new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        Shutdown(result.All(x => x.Passed) ? 0 : 1);
    }

    private async Task RunConnectionTest(string target, string[] args)
    {
        var settings = new SettingsStore().Load();
        var providerIndex = Array.IndexOf(args, "--provider");
        if (providerIndex >= 0 && providerIndex + 1 < args.Length) settings.Provider = args[providerIndex + 1];
        var modelIndex = Array.IndexOf(args, "--model");
        if (modelIndex >= 0 && modelIndex + 1 < args.Length) settings.Model = args[modelIndex + 1];
        var result = await ConnectionTest.RunAsync(settings);
        File.WriteAllText(target, System.Text.Json.JsonSerializer.Serialize(result, new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        Shutdown(result.Success ? 0 : 1);
    }
    private async Task RunHistorySelfTest(string target, int targetCount, bool group, bool resizedLayout, ChatPlatform platform)
    {
        object report;
        var success = false;
        int fixtureCount = targetCount + 12;
        var fixture = new FixtureWindow(true, fixtureCount, group, resizedLayout, platform);
        fixture.Show(); fixture.Activate();
        try
        {
            for (int wait = 0; wait < 60 && !NativeWindow.IsFixture(NativeWindow.GetForegroundWindow()); wait++) await Task.Delay(500);
            if (!NativeWindow.IsFixture(NativeWindow.GetForegroundWindow())) throw new InvalidOperationException("请将虚构测试窗口置于前台，未读取其他窗口");
            await Task.Delay(500);
            var reader = new ScreenReader();
            var settings = new AssistantSettings { CloudEnabled = false };
            var chat = await reader.ReadTitleAsync(settings);
            if (chat.Platform != platform) throw new InvalidOperationException("虚构测试窗口平台识别错误");
            if (resizedLayout && chat.LayoutSource != "自动")
                throw new InvalidOperationException("测试布局未能全自动定位：" + chat.LayoutSource);
            var expectedTitle = group ? FixtureWindow.GroupTitle : "测试联系人甲";
            if (!ChatParser.SameConversation(chat.Title, expectedTitle))
                throw new InvalidOperationException($"虚构测试标题不匹配：{chat.Title}，未开始自动滚动测试。标题区域 {chat.TitleArea}，消息区域 {chat.ChatArea}");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(100, targetCount * 3)));
            var frames = new List<object>();
            using var viewport = new HistoryViewport(reader, settings, chat, page => frames.Add(new { page.Title, page.Messages }));
            var result = await HistoryCollector.ReadAsync(viewport, chat.Title, null, timeout.Token, targetCount, platform);
            var messages = result.Observation.Messages;
            string Compact(string value) => System.Text.RegularExpressions.Regex.Replace(value, @"\s+", "");
            success = result.AtLatest && messages.Count == targetCount && Compact(messages[0].Text).Contains("第13条") && Compact(messages[^1].Text).Contains($"第{fixtureCount:00}条") && messages.All(x => x.TimeLabel != null);
            if (platform == ChatPlatform.QQ && group)
                success &= chat.ChatArea.Right < chat.WindowBounds.Right - 100 * NativeWindow.GetDpiForWindow(chat.Window) / 96.0;
            var speakers = messages.Select(x => x.Sender).Distinct().ToArray();
            if (group && targetCount >= 3)
                success &= speakers.Contains("我") && speakers.Contains(ChatParser.NamedGroupSenderPrefix + "小林") &&
                    speakers.Contains(ChatParser.NamedGroupSenderPrefix + "小周");
            report = new { Success = success, Group = group, Platform = platform.DisplayName(), chat.LayoutSource, Speakers = speakers, TargetCount = targetCount, MessageCount = messages.Count, result.AtLatest, result.PagesRead, result.Status, FirstMessage = messages.FirstOrDefault()?.Text, LastMessage = messages.LastOrDefault()?.Text, WithTime = messages.Count(x => x.TimeLabel != null), FictionalDataOnly = true, NetworkRequests = 0, Frames = frames };
        }
        catch (Exception error) { report = new { Success = false, Error = error.Message, FictionalDataOnly = true, NetworkRequests = 0 }; }
        File.WriteAllText(target, System.Text.Json.JsonSerializer.Serialize(report, new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        fixture.Close(); Shutdown(success ? 0 : 1);
    }
}
