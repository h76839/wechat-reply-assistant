using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace WeChatReplyAssistant;

public partial class MainWindow : Window
{
    private readonly SettingsStore store = new();
    private readonly AssistantSettings settings;
    private readonly ReplyClient replies = new();
    private readonly SessionGate gate = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(1200) };
    private ScreenReader? reader;
    private CancellationTokenSource? requestCancellation;
    private bool monitoring, reading, generating;
    private string titleCandidate = "", lastRequested = "";
    private ChatPlatform candidatePlatform;
    private int stableCount, automaticRequests;
    private DateTime lastRequestAt = DateTime.MinValue;
    private ChatObservation? observation;
    private ContactProfile? editing;
    private bool closed;
    private bool historyRunning, historyAttempted, contextAtLatest = true, historyVerifiedLatest;
    private ChatHistory? historyBuffer;
    private CancellationTokenSource? historyCancellation;

    public MainWindow()
    {
        InitializeComponent();
        try { settings = store.Load(); }
        catch (Exception error)
        {
            System.Windows.MessageBox.Show(error.Message + "\n原型不会覆盖无法读取的设置。", "读取设置失败");
            throw;
        }
        ApiKeyBox.Password = settings.ApiKey;
        ModelBox.Text = settings.Model;
        CloudBox.IsChecked = settings.CloudEnabled;
        ProviderBox.SelectedIndex = settings.IsDeepSeek ? 1 : 0;
        SidebarBox.Text = settings.SidebarDip.ToString(CultureInfo.InvariantCulture);
        HeaderBox.Text = settings.HeaderDip.ToString(CultureInfo.InvariantCulture);
        InputBox.Text = settings.InputDip.ToString(CultureInfo.InvariantCulture);
        AutoLayoutBox.IsChecked = settings.AutoDetectLayout;
        AutoHistoryBox.IsChecked = settings.AutoReadHistory;
        CustomHistoryCountBox.Text = settings.CustomHistoryMessageCount.ToString(CultureInfo.InvariantCulture);
        UpdateHistoryLabels();
        RefreshContacts();
        NewContact(null!, null!);
        Left = Math.Max(0, SystemParameters.WorkArea.Right - Width - 16);
        Top = SystemParameters.WorkArea.Top + 24;
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 40);
        timer.Tick += async (_, _) => await TickAsync();
        Closing += (_, _) => { closed = true; timer.Stop(); requestCancellation?.Cancel(); historyCancellation?.Cancel(); replies.Dispose(); };
        UpdateFooter();
    }

    private ContactProfile? ActiveProfile() => settings.Contacts.FirstOrDefault(x => x.Matches(gate.Title, gate.Platform));
    private void UpdateFooter() => FooterText.Text = "本机中文识别 · " + (settings.CloudEnabled && settings.ApiKey.Length > 0 ? settings.Provider + " 已配置" : "尚未启用云端") + " · 自动请求 " + automaticRequests + "/10";
    private void Invalidate(string title = "", ChatPlatform? platform = null)
    {
        gate.Reset(title, platform ?? gate.Platform);
        if (title.Length == 0) LayoutStatus.Text = "";
        requestCancellation?.Cancel();
        historyCancellation?.Cancel();
        historyBuffer = null; historyAttempted = false; contextAtLatest = true; historyVerifiedLatest = false;
        observation = null;
        RepliesPanel.Children.Clear();
        GenerateButton.IsEnabled = false;
        TranscriptBox.Text = "";
        ReplyStatus.Text = "等待识别当前聊天。";
    }
    private void RefreshCurrent()
    {
        CurrentTitle.Text = string.IsNullOrEmpty(gate.Title) ? "等待识别" : gate.Title;
        PlatformText.Text = gate.Title.Length == 0 ? "当前聊天" : gate.Platform.DisplayName() + " · 当前聊天";
        bool group = ChatParser.IsGroup(gate.Title);
        CurrentEnabled.IsEnabled = gate.Title.Length > 0;
        CurrentEnabled.Content = group ? "为这个群聊开启辅助" : "为这个联系人开启辅助";
        CurrentEnabled.IsChecked = ActiveProfile()?.Enabled == true;
    }
    private void ToggleMonitor(object sender, RoutedEventArgs e)
    {
        monitoring = !monitoring;
        if (monitoring)
        {
            try { reader ??= new ScreenReader(); }
            catch (Exception error) { monitoring = false; StatusText.Text = error.Message; return; }
            timer.Start();
            MonitorButton.Content = "暂停识别";
            StatusText.Text = "已开始，请切换到微信或 QQ 主窗口。";
        }
        else
        {
            timer.Stop();
            Invalidate(); RefreshCurrent();
            MonitorButton.Content = "开始识别";
            StatusText.Text = "已暂停，当前消息和建议已清除。";
        }
    }
    private async Task TickAsync()
    {
        if (!monitoring || reading || historyRunning || reader == null || closed) return;
        if (NativeWindow.IsOwnForeground())
        {
            if (gate.Title.Length > 0) StatusText.Text = "显示上次识别结果，返回" + gate.Platform.DisplayName() + "后继续更新。";
            return;
        }
        if (NativeWindow.ForegroundChat() == IntPtr.Zero)
        {
            if (gate.Title.Length > 0) { Invalidate(); RefreshCurrent(); }
            titleCandidate = ""; stableCount = 0;
            StatusText.Text = "等待微信或 QQ 位于前台。";
            return;
        }
        reading = true;
        try
        {
            var target = await reader.ReadTitleAsync(settings);
            if (!monitoring || closed) return;
            if (target.Platform != candidatePlatform || !ChatParser.SameConversation(target.Title, titleCandidate))
            {
                titleCandidate = target.Title; candidatePlatform = target.Platform; stableCount = 1;
                Invalidate(target.Title, target.Platform); RefreshCurrent();
                StatusText.Text = "正在核对聊天标题…";
                return;
            }
            stableCount++;
            if (stableCount < 2) return;
            if (!gate.IsCurrent(gate.Epoch, target.Title, target.Platform)) { Invalidate(target.Title, target.Platform); RefreshCurrent(); }
            LayoutStatus.Text = "识别区域 · " + target.LayoutSource;
            var profile = ActiveProfile();
            if (profile?.Enabled != true)
            {
                StatusText.Text = ChatParser.IsGroup(target.Title) ? "此群聊尚未开启，只识别标题。" : "此联系人尚未开启，只识别标题。";
                return;
            }
            if (settings.AutoReadHistory && !historyAttempted)
            {
                if (!await CollectHistoryAsync(target)) return;
                if (!monitoring || closed || ActiveProfile()?.Enabled != true) return;
            }
            var expectedEpoch = gate.Epoch;
            var current = await reader.ReadMessagesAsync(target, settings);
            if (!monitoring || closed || !gate.IsCurrent(expectedEpoch, target.Title, target.Platform) || ActiveProfile()?.Enabled != true) return;
            if (historyBuffer == null) historyBuffer = new ChatHistory(current.Messages, settings.HistoryMessageCount);
            else if (!historyBuffer.AppendNewer(current.Messages))
            {
                contextAtLatest = false; GenerateButton.IsEnabled = false;
                ReplyStatus.Text = "当前页面与最新上下文未对齐，请回到聊天底部或重新补读历史。";
                return;
            }
            contextAtLatest = !settings.AutoReadHistory || historyVerifiedLatest;
            var context = historyBuffer.Recent();
            current = current with { Messages = context, Fingerprint = ChatParser.Fingerprint(current.Title, context, current.Platform) };
            ApplyObservation(current);
            StatusText.Text = "消息上下文 " + current.Messages.Count + "/" + settings.HistoryMessageCount + " 条 · " + DateTime.Now.ToString("HH:mm:ss");
            GenerateButton.IsEnabled = contextAtLatest && RequestPolicy.CanSend(settings, profile, observation) && !generating;
            if (!contextAtLatest) { ReplyStatus.Text = "历史补读未完成，请选择条数重新补读。"; return; }
            if (current.IsTest) ReplyStatus.Text = "本地测试聊天：只验证识别，不会提交给 GPT。";
            else if (!settings.CloudEnabled || settings.ApiKey.Length == 0)
                ReplyStatus.Text = "本机识别已就绪。填写 GPT 设置后才能生成建议。";
            else if (current.Messages.Count == 0) ReplyStatus.Text = "等待可识别的文字消息。";
            else if (current.Messages[^1].Sender == "我")
                ReplyStatus.Text = profile.IsGroup ? "最后一条由你发出，等待其他成员发言。" : "最后一条是你发出的消息，等待对方回复。";
            else if (!generating && current.Fingerprint != lastRequested)
            {
                if (automaticRequests >= 10) ReplyStatus.Text = "本次启动的自动请求已达 10 次；可手动点击重新生成。";
                else if ((DateTime.UtcNow - lastRequestAt).TotalSeconds < 30) ReplyStatus.Text = "消息已更新，稍后自动生成（每次至少间隔 30 秒）。";
                else _ = GenerateAsync(true);
            }
        }
        catch (Exception error)
        {
            if (!closed)
            {
                // Opening the assistant during OCR should keep the last fully verified snapshot.
                // No partial OCR result is accepted and no request starts on this path.
                if (NativeWindow.IsOwnForeground())
                {
                    StatusText.Text = "显示上次识别结果，返回" + gate.Platform.DisplayName() + "后继续更新。";
                    return;
                }
                Invalidate(); RefreshCurrent();
                titleCandidate = ""; stableCount = 0;
                StatusText.Text = error.Message;
            }
        }
        finally { reading = false; }
    }
    private async Task GenerateAsync(bool automatic)
    {
        var snapshot = observation;
        var profile = ActiveProfile();
        if (generating || historyRunning || !contextAtLatest || snapshot == null || profile == null ||
            !RequestPolicy.CanSend(settings, profile, snapshot, automatic)) return;
        if ((DateTime.UtcNow - lastRequestAt).TotalSeconds < 5) { ReplyStatus.Text = "请稍等几秒再生成。"; return; }
        var epoch = gate.Epoch;
        requestCancellation?.Dispose();
        requestCancellation = new();
        var cancellation = requestCancellation.Token;
        generating = true;
        GenerateButton.IsEnabled = false;
        lastRequested = snapshot.Fingerprint;
        lastRequestAt = DateTime.UtcNow;
        if (automatic) automaticRequests++;
        UpdateFooter();
        ReplyStatus.Text = "GPT 正在根据当前可见消息生成建议…";
        try
        {
            var result = await replies.GenerateAsync(settings, profile, snapshot, cancellation);
            if (closed || cancellation.IsCancellationRequested || !gate.IsCurrent(epoch, snapshot.Title, snapshot.Platform)) return;
            if (!NativeWindow.IsOwnForeground())
            {
                if (NativeWindow.ForegroundChat() == IntPtr.Zero) return;
                var fresh = await reader!.ReadTitleAsync(settings);
                if (!snapshot.IsConversation(fresh.Title, fresh.Platform) || !gate.IsCurrent(epoch, snapshot.Title, snapshot.Platform)) return;
            }
            if (ActiveProfile()?.Enabled != true) return;
            ShowReplies(result);
            ReplyStatus.Text = "建议已生成，可以修改后复制。";
        }
        catch (OperationCanceledException) { if (gate.IsCurrent(epoch, snapshot.Title, snapshot.Platform)) ReplyStatus.Text = "请求已取消或超时，可以重新生成。"; }
        catch (Exception error) { if (!closed && gate.IsCurrent(epoch, snapshot.Title, snapshot.Platform)) ReplyStatus.Text = error is System.Net.Http.HttpRequestException ? "暂时无法连接所选服务商，请检查网络后重试。" : error.Message; }
        finally
        {
            generating = false;
            if (!closed) GenerateButton.IsEnabled = !historyRunning && contextAtLatest && RequestPolicy.CanSend(settings, ActiveProfile(), observation);
        }
    }
    private void ShowReplies(List<ReplySuggestion> items)
    {
        RepliesPanel.Children.Clear();
        foreach (var item in items)
        {
            var content = new StackPanel();
            content.Children.Add(new TextBlock { Text = item.Style, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 7) });
            var box = new TextBox { Text = item.Text, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MinHeight = 65, MaxHeight = 160, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            content.Children.Add(box);
            var copy = new System.Windows.Controls.Button { Content = "复制回复", HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
            copy.Click += (_, _) => { try { System.Windows.Clipboard.SetText(box.Text); ReplyStatus.Text = "已复制，可以粘贴到聊天窗口。"; } catch { ReplyStatus.Text = "剪贴板暂时不可用，请手动复制。"; } };
            content.Children.Add(copy);
            RepliesPanel.Children.Add(new Border { Background = System.Windows.Media.Brushes.White, CornerRadius = new CornerRadius(10), Padding = new Thickness(13), Margin = new Thickness(0, 0, 0, 10), Child = content });
        }
    }
    private void ToggleContact(object sender, RoutedEventArgs e)
    {
        if (gate.Title.Length == 0) return;
        var profile = ActiveProfile();
        if (profile == null)
        {
            var name = ChatParser.ConversationName(gate.Title);
            if (settings.Contacts.Any(x => x.Platform == gate.Platform && ChatParser.NormalizeTitle(x.Name) == name))
            {
                RefreshCurrent();
                StatusText.Text = "这个平台已有同名会话，请设置不同名称后再开启。";
                return;
            }
            profile = new() { Name = name, IsGroup = ChatParser.IsGroup(gate.Title), Platform = gate.Platform };
            settings.Contacts.Add(profile);
        }
        profile.Enabled = CurrentEnabled.IsChecked == true;
        store.Save(settings);
        var title = gate.Title;
        Invalidate(title); RefreshCurrent(); RefreshContacts();
        lastRequested = "";
        StatusText.Text = profile.Enabled ? "已开启，返回" + profile.Platform.DisplayName() + "后读取消息。" : "已关闭此会话的辅助。";
    }
    private void RefreshContacts() { ContactsList.ItemsSource = null; ContactsList.ItemsSource = settings.Contacts.OrderBy(x => x.Name).ToList(); }
    private void EditCurrent(object sender, RoutedEventArgs e)
    {
        ContactsTab.IsSelected = true;
        var profile = ActiveProfile();
        if (profile != null) { ContactsList.SelectedItem = profile; LoadContact(profile); }
        else
        {
            NewContact(sender, e);
            ContactName.Text = ChatParser.ConversationName(gate.Title);
            ContactIsGroup.IsChecked = ChatParser.IsGroup(gate.Title);
            ContactPlatform.SelectedIndex = (int)gate.Platform;
        }
    }
    private void LoadContact(ContactProfile profile)
    {
        editing = profile;
        ContactName.Text = profile.Name; ContactEnabled.IsChecked = profile.Enabled;
        ContactIsGroup.IsChecked = profile.IsGroup;
        ContactPlatform.SelectedIndex = (int)profile.Platform;
        ContactBackground.Text = profile.Background; ContactStyle.Text = profile.Style;
    }
    private void ContactSelected(object sender, SelectionChangedEventArgs e) { if (ContactsList.SelectedItem is ContactProfile p) LoadContact(p); }
    private void NewContact(object sender, RoutedEventArgs e)
    {
        editing = null; ContactsList.SelectedItem = null;
        ContactName.Text = ""; ContactEnabled.IsChecked = false;
        ContactIsGroup.IsChecked = false;
        ContactPlatform.SelectedIndex = 0;
        ContactBackground.Text = ""; ContactStyle.Text = new ContactProfile().Style;
    }
    private void SaveContact(object sender, RoutedEventArgs e)
    {
        var name = ChatParser.NormalizeTitle(ContactName.Text);
        bool group = ContactIsGroup.IsChecked == true;
        var platform = ContactPlatform.SelectedIndex == 1 ? ChatPlatform.QQ : ChatPlatform.WeChat;
        if (name.Length == 0 || name.Length > 60 || (!group && ChatParser.IsGroup(name))) { System.Windows.MessageBox.Show("请填写有效的联系人备注名或群名称，并核对会话类型。"); return; }
        if (settings.Contacts.Any(x => x != editing && x.Platform == platform && ChatParser.NormalizeTitle(x.Name) == name))
        { System.Windows.MessageBox.Show("这个平台已有同名会话。请编辑已有设置，或给会话设置不同名称。"); return; }
        var profile = editing ?? new ContactProfile();
        profile.Name = name; profile.Enabled = ContactEnabled.IsChecked == true;
        profile.IsGroup = group; profile.Platform = platform;
        profile.Background = ContactBackground.Text.Trim(); profile.Style = ContactStyle.Text.Trim();
        if (editing == null) settings.Contacts.Add(profile);
        editing = profile;
        store.Save(settings); RefreshContacts();
        var title = gate.Title; Invalidate(title); RefreshCurrent(); lastRequested = "";
        ContactsList.SelectedItem = profile;
        StatusText.Text = "会话设置已保存。";
    }
    private void RemoveContact(object sender, RoutedEventArgs e)
    {
        if (editing == null) return;
        settings.Contacts.Remove(editing); store.Save(settings); RefreshContacts(); NewContact(sender, e);
        var title = gate.Title; Invalidate(title); RefreshCurrent();
    }
    private void SaveSettings(object sender, RoutedEventArgs e)
    {
        if (!double.TryParse(SidebarBox.Text, out var sidebar) || sidebar < 180 || sidebar > 600 ||
            !double.TryParse(HeaderBox.Text, out var header) || header < 60 || header > 200 ||
            !double.TryParse(InputBox.Text, out var input) || input < 80 || input > 450 || string.IsNullOrWhiteSpace(ModelBox.Text))
        { SettingsStatus.Text = "请检查模型名称和区域尺寸。"; return; }
        settings.Model = ModelBox.Text.Trim(); settings.ProtectedApiKey = Secrets.Protect(ApiKeyBox.Password);
        settings.Provider = ProviderBox.SelectedIndex == 1 ? "DeepSeek" : "OpenAI";
        settings.CloudEnabled = CloudBox.IsChecked == true;
        settings.AutoReadHistory = AutoHistoryBox.IsChecked == true;
        settings.AutoDetectLayout = AutoLayoutBox.IsChecked == true;
        settings.SidebarDip = sidebar; settings.HeaderDip = header; settings.InputDip = input;
        store.Save(settings);
        Invalidate(); RefreshCurrent(); titleCandidate = ""; stableCount = 0; lastRequested = "";
        SettingsStatus.Text = settings.CloudEnabled && settings.ApiKey.Length == 0 ? "设置已保存。尚未填写密钥，当前只进行本机识别。" : "设置已保存。";
        UpdateFooter();
    }
    private void SetTopmost(object sender, RoutedEventArgs e) => Topmost = ((System.Windows.Controls.CheckBox)sender).IsChecked == true;
    private async void GenerateClicked(object sender, RoutedEventArgs e) => await GenerateAsync(false);
    private void OpenFixture(object sender, RoutedEventArgs e) => new FixtureWindow().Show();
    private void OpenQqFixture(object sender, RoutedEventArgs e) => new FixtureWindow(platform: ChatPlatform.QQ).Show();

    private void ApplyObservation(ChatObservation current)
    {
        if (observation?.Fingerprint == current.Fingerprint) return;
        gate.Reset(current.Title, current.Platform); requestCancellation?.Cancel(); RepliesPanel.Children.Clear();
        observation = current; RefreshCurrent();
        TranscriptBox.Text = current.Messages.Count > 0 ? ChatParser.Transcript(current.Messages) : "暂未识别到文字气泡。图片、表情和语音暂不处理。";
    }
    private async Task<bool> CollectHistoryAsync(ChatTarget target)
    {
        historyRunning = true; historyAttempted = true; contextAtLatest = false;
        requestCancellation?.Cancel(); gate.Reset(target.Title, target.Platform);
        historyCancellation?.Dispose(); historyCancellation = new();
        var token = historyCancellation.Token;
        SetHistoryControls(true); GenerateButton.IsEnabled = false;
        var epoch = gate.Epoch;
        try
        {
            using var viewport = new HistoryViewport(reader!, settings, target);
            var result = await HistoryCollector.ReadAsync(viewport, target.Title, new Progress<string>(text => { if (!closed && !token.IsCancellationRequested) HistoryStatus.Text = text; }), token, settings.HistoryMessageCount, target.Platform);
            token.ThrowIfCancellationRequested();
            if (!monitoring || closed || !gate.IsCurrent(epoch, target.Title, target.Platform) || ActiveProfile()?.Enabled != true) return false;
            historyBuffer = new ChatHistory(result.BufferedMessages, settings.HistoryMessageCount);
            contextAtLatest = result.AtLatest;
            historyVerifiedLatest = result.AtLatest;
            ApplyObservation(result.Observation);
            HistoryStatus.Text = result.Status + (result.AtLatest ? "；已回到最新消息。" : "；未确认最新位置，已暂停建议。") ;
            return result.AtLatest;
        }
        catch (OperationCanceledException error) { if (!closed) HistoryStatus.Text = string.IsNullOrWhiteSpace(error.Message) ? "补读已停止。" : error.Message; return false; }
        catch (Exception error) { if (!closed) HistoryStatus.Text = "补读未完成：" + error.Message; return false; }
        finally
        {
            historyRunning = false;
            if (!closed) SetHistoryControls(false);
        }
    }
    private async void ReadHistoryClicked(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button button && int.TryParse(button.Tag?.ToString(), out var count))
            await StartHistoryAsync(count, false);
    }
    private async void CustomHistoryClicked(object sender, RoutedEventArgs e)
    {
        if (!ChatHistory.TryParseCount(CustomHistoryCountBox.Text, out var count))
        {
            HistoryStatus.Text = "请输入1～300之间的整数条数。";
            CustomHistoryCountBox.Focus(); CustomHistoryCountBox.SelectAll();
            return;
        }
        await StartHistoryAsync(count, true);
    }
    private void UpdateHistoryLabels()
    {
        HistoryHeading.Text = $"最近消息与时间（最多{settings.HistoryMessageCount}条）";
        AutoHistoryText.Text = $"首次进入已开启的会话时，自动滚动补读最近{settings.HistoryMessageCount}条文字消息";
    }
    private void SetHistoryControls(bool busy)
    {
        HistoryButton.IsEnabled = History60Button.IsEnabled = CustomHistoryButton.IsEnabled = CustomHistoryCountBox.IsEnabled = !busy;
        CancelHistoryButton.IsEnabled = busy;
    }
    private async Task StartHistoryAsync(int count, bool custom)
    {
        if (historyRunning || reading) return;
        var previousCount = settings.HistoryMessageCount;
        var previousCustomCount = settings.CustomHistoryMessageCount;
        settings.HistoryMessageCount = count;
        if (custom) settings.CustomHistoryMessageCount = count;
        try { store.Save(settings); }
        catch (Exception error)
        {
            settings.HistoryMessageCount = previousCount; settings.CustomHistoryMessageCount = previousCustomCount;
            HistoryStatus.Text = "条数未保存：" + error.Message; return;
        }
        UpdateHistoryLabels();
        if (count != previousCount)
        {
            var title = gate.Title;
            Invalidate(title); RefreshCurrent(); lastRequested = "";
        }
        if (!monitoring || reader == null || gate.Title.Length == 0 || ActiveProfile()?.Enabled != true)
        { HistoryStatus.Text = $"已设为{count}条。请先开始识别，并为当前会话开启辅助。"; return; }
        var expectedTitle = gate.Title;
        var expectedPlatform = gate.Platform;
        historyAttempted = true;
        historyRunning = true; historyCancellation?.Dispose(); historyCancellation = new();
        var token = historyCancellation.Token;
        SetHistoryControls(true);
        requestCancellation?.Cancel(); contextAtLatest = false; GenerateButton.IsEnabled = false;
        try
        {
            HistoryStatus.Text = $"请在 3 秒内切回这个{expectedPlatform.DisplayName()}聊天。随后补读{count}条，Esc 可停止。";
            await Task.Delay(3000, token);
            var target = await reader.ReadTitleAsync(settings);
            if (target.Platform != expectedPlatform || !ChatParser.SameConversation(target.Title, expectedTitle))
                throw new OperationCanceledException("聊天已切换，未开始补读");
            token.ThrowIfCancellationRequested();
            await CollectHistoryAsync(target);
        }
        catch (OperationCanceledException) { HistoryStatus.Text = "补读已取消。"; }
        catch (Exception error) { HistoryStatus.Text = error.Message; }
        finally { historyRunning = false; if (!closed) SetHistoryControls(false); }
    }
    private void CancelHistoryClicked(object sender, RoutedEventArgs e) => historyCancellation?.Cancel();

    private void ProviderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ModelBox == null || CloudConsentText == null || EndpointText == null) return;
        var deepSeek = ProviderBox.SelectedIndex == 1;
        if (deepSeek && ModelBox.Text.StartsWith("gpt-", StringComparison.OrdinalIgnoreCase)) ModelBox.Text = "deepseek-flash";
        else if (!deepSeek && ModelBox.Text.StartsWith("deepseek-", StringComparison.OrdinalIgnoreCase)) ModelBox.Text = "gpt-6-luna";
        var provider = deepSeek ? "DeepSeek" : "OpenAI";
        EndpointText.Text = deepSeek ? "接口：https://api.deepseek.com" : "接口：https://api.openai.com";
        CloudConsentText.Text = "允许已开启会话的识别文字发送给 " + provider;
        if (ConnectionStatus != null) ConnectionStatus.Text = "请确认密钥属于 " + provider + "；测试连接只提交一段固定虚构聊天。";
    }
    private async void TestConnectionClicked(object sender, RoutedEventArgs e)
    {
        var testSettings = new AssistantSettings
        {
            Provider = ProviderBox.SelectedIndex == 1 ? "DeepSeek" : "OpenAI",
            Model = ModelBox.Text.Trim(),
            ProtectedApiKey = Secrets.Protect(ApiKeyBox.Password)
        };
        if (testSettings.ApiKey.Length == 0 || testSettings.Model.Length == 0) { ConnectionStatus.Text = "请先填写密钥和模型名称。"; return; }
        TestConnectionButton.IsEnabled = false;
        ConnectionStatus.Text = "正在测试 " + testSettings.Provider + "，不会使用真实聊天内容…";
        try
        {
            var result = await ConnectionTest.RunAsync(testSettings);
            if (!closed) ConnectionStatus.Text = result.Message + "（" + result.ElapsedSeconds + " 秒）";
        }
        finally { if (!closed) TestConnectionButton.IsEnabled = true; }
    }
}
