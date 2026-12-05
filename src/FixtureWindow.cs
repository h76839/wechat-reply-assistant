using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WeChatReplyAssistant;

public sealed class FixtureWindow : Window
{
    public const string WindowTitle = "微信模拟 · 本地测试";
    public const string QqWindowTitle = "QQ 模拟 · 本地测试";
    public const string GroupTitle = "测试群聊(8)";
    private bool alternate;
    private bool longHistory;
    private bool group;
    private readonly ChatPlatform platform;
    private readonly int historyMessageCount;
    private readonly ScrollViewer scroller = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, CanContentScroll = false };
    private readonly TextBlock title = new() { Text = "测试联系人甲", FontSize = 16, Margin = new Thickness(16, 33, 0, 0), VerticalAlignment = VerticalAlignment.Top };
    private readonly StackPanel messages = new() { Margin = new Thickness(0, 0, 8, 0) };
    public FixtureWindow(bool longHistory = false, int historyMessageCount = 72, bool group = false,
        bool resizedLayout = false, ChatPlatform platform = ChatPlatform.WeChat)
    {
        this.longHistory = longHistory;
        this.historyMessageCount = historyMessageCount;
        this.group = group;
        this.platform = platform;
        bool qq = platform == ChatPlatform.QQ;
        Title = qq ? QqWindowTitle : WindowTitle; Width = 1000; Height = 720; Left = 16; Top = 30;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
        Background = new SolidColorBrush(qq ? Color.FromRgb(242, 242, 242) : Color.FromRgb(247, 247, 247));
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(resizedLayout ? 380 : 300) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(resizedLayout ? 96 : qq ? 92 : 80) });
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(resizedLayout ? 195 : 150) });
        var sidebar = new Border { Background = new SolidColorBrush(Color.FromRgb(232, 235, 232)), Padding = new Thickness(22), Child = new TextBlock { Text = "本地测试聊天\n\n所有内容均为虚构。\n\n添加“测试联系人甲”并开启后，\n可验证识别和发言人区分。", FontSize = 14 } };
        Grid.SetRowSpan(sidebar, 3); grid.Children.Add(sidebar);
        var separator = new Border { BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = new SolidColorBrush(Color.FromRgb(232, 232, 232)) };
        Grid.SetColumn(separator, 1); grid.Children.Add(separator);
        if (qq) title.Margin = new Thickness(16, 51, 0, 0);
        Grid.SetColumn(title, 1); grid.Children.Add(title);
        var tools = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 4, 0) };
        var change = new System.Windows.Controls.Button { Content = "切换测试联系人", Padding = new Thickness(9, 3, 9, 3) };
        change.Click += (_, _) => { alternate = !alternate; Render(); };
        var close = new System.Windows.Controls.Button { Content = "关闭测试", Padding = new Thickness(9, 3, 9, 3) }; close.Click += (_, _) => Close();
        var history = new System.Windows.Controls.Button { Content = historyMessageCount + "条历史", Padding = new Thickness(9, 3, 9, 3) };
        history.Click += (_, _) => { this.longHistory = !this.longHistory; Render(); };
        var toggleGroup = new System.Windows.Controls.Button { Content = "单聊 / 群聊", Padding = new Thickness(9, 3, 9, 3) };
        toggleGroup.Click += (_, _) => { this.group = !this.group; Render(); };
        tools.Children.Add(history); tools.Children.Add(toggleGroup); tools.Children.Add(change); tools.Children.Add(close); Grid.SetColumn(tools, 1); grid.Children.Add(tools);
        scroller.Content = messages;
        if (qq)
        {
            System.Windows.Automation.AutomationProperties.SetName(scroller, "消息列表");
            var memberColumn = new ColumnDefinition { Width = new GridLength(group ? 164 : 0) };
            grid.ColumnDefinitions.Add(memberColumn);
            var roster = new Border { Background = Brushes.White, Padding = new Thickness(12),
                Child = new TextBlock { Text = "群聊成员 8\n\n测试侧栏，不能读进聊天" } };
            Grid.SetColumn(roster, 2); Grid.SetRow(roster, 1); Grid.SetRowSpan(roster, 2); grid.Children.Add(roster);
            toggleGroup.Click += (_, _) => memberColumn.Width = new GridLength(this.group ? 164 : 0);
        }
        Grid.SetColumn(scroller, 1); Grid.SetRow(scroller, 1); grid.Children.Add(scroller);
        var input = new Border { Background = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(225, 229, 225)), BorderThickness = new Thickness(1), Padding = new Thickness(18), Child = new TextBlock { Text = "测试窗口不会发送消息，也不会连接 GPT。", Foreground = Brushes.Gray, FontSize = 13 } };
        Grid.SetColumn(input, 1); Grid.SetRow(input, 2); grid.Children.Add(input);
        Content = grid;
        Render();
    }
    private void Render()
    {
        title.Text = group ? (alternate ? "另一个测试群(5)" : GroupTitle) : (alternate ? "测试联系人乙" : "测试联系人甲");
        messages.Children.Clear();
        if (longHistory)
        {
            for (int index = 1; index <= historyMessageCount; index++)
            {
                if ((index - 1) % 4 == 0) messages.Children.Add(new TextBlock { Text = "昨天 " + new DateTime(2026, 10, 20, 17, 0, 0).AddMinutes((index - 1) / 4).ToString("HH:mm"), FontSize = 12, Foreground = Brushes.Gray, HorizontalAlignment = System.Windows.HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 18) });
                bool mine = group ? index % 3 == 0 : index % 2 == 0;
                string? member = group && !mine ? (index % 3 == 1 ? "小林" : "小周") : null;
                Bubble("第" + index.ToString("00") + "条测试消息：" + (alternate ? "资料已收到。" : "周末一起拍照吗？"), mine, member);
            }
            Dispatcher.BeginInvoke(new Action(scroller.ScrollToEnd), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }
        messages.Children.Add(new TextBlock { Text = "17:58", FontSize = 12, Foreground = Brushes.Gray, HorizontalAlignment = System.Windows.HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 18) });
        if (group)
        {
            Bubble("大家周六下午有空吗？", false, "小林");
            Bubble("我四点以后有空。", false, "小周");
            Bubble("我先看一下行程。", true);
            Bubble("那我们可以四点集合吗？", false, "小林");
        }
        else if (alternate)
        {
            Bubble("明天的资料整理好了吗？", false);
            Bubble("我先检查一下，稍后告诉你。", true);
            Bubble("好的，不着急。", false);
        }
        else
        {
            Bubble("周六有空一起拍照吗？", false);
            Bubble("可能有空，你想去哪里？", true);
            Bubble("下午去公园，三点可以吗？", false);
        }
        Dispatcher.BeginInvoke(new Action(scroller.ScrollToEnd), System.Windows.Threading.DispatcherPriority.Loaded);
    }
    private void Bubble(string text, bool mine, string? member = null)
    {
        var fill = platform == ChatPlatform.QQ
            ? (mine ? Color.FromRgb(203, 233, 251) : Colors.White)
            : (mine ? Color.FromRgb(155, 235, 144) : Color.FromRgb(235, 235, 235));
        if (member != null)
            messages.Children.Add(new TextBlock { Text = member, Foreground = Brushes.DimGray, FontSize = 12,
                Margin = new Thickness(79, 0, 0, 2), HorizontalAlignment = System.Windows.HorizontalAlignment.Left });
        messages.Children.Add(new Border
        {
            Background = new SolidColorBrush(fill),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(13, member == null ? 10 : 6, 13, 10),
            Margin = mine ? new Thickness(80, 0, 48, 25) : new Thickness(66, 0, 80, 25),
            HorizontalAlignment = mine ? System.Windows.HorizontalAlignment.Right : System.Windows.HorizontalAlignment.Left,
            Child = new TextBlock { Text = text, FontFamily = new FontFamily("Microsoft YaHei UI"), FontSize = 16, Foreground = Brushes.Black }
        });
    }
}
