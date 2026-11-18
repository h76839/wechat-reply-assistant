using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WeChatReplyAssistant;

public sealed class FixtureWindow : Window
{
    public const string WindowTitle = "微信模拟 · 本地测试";
    private bool alternate;
    private bool longHistory;
    private readonly int historyMessageCount;
    private readonly ScrollViewer scroller = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, CanContentScroll = false };
    private readonly TextBlock title = new() { Text = "测试联系人甲", FontSize = 16, Margin = new Thickness(16, 33, 0, 0), VerticalAlignment = VerticalAlignment.Top };
    private readonly StackPanel messages = new() { Margin = new Thickness(0, 0, 8, 0) };
    public FixtureWindow(bool longHistory = false, int historyMessageCount = 72)
    {
        this.longHistory = longHistory;
        this.historyMessageCount = historyMessageCount;
        Title = WindowTitle; Width = 1000; Height = 720; Left = 16; Top = 30;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
        Background = new SolidColorBrush(Color.FromRgb(247, 247, 247));
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(80) });
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(150) });
        var sidebar = new Border { Background = new SolidColorBrush(Color.FromRgb(232, 235, 232)), Padding = new Thickness(22), Child = new TextBlock { Text = "本地测试聊天\n\n所有内容均为虚构。\n\n添加“测试联系人甲”并开启后，\n可验证识别和发言人区分。", FontSize = 14 } };
        Grid.SetRowSpan(sidebar, 3); grid.Children.Add(sidebar);
        Grid.SetColumn(title, 1); grid.Children.Add(title);
        var tools = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 4, 0) };
        var change = new System.Windows.Controls.Button { Content = "切换测试联系人", Padding = new Thickness(9, 3, 9, 3) };
        change.Click += (_, _) => { alternate = !alternate; Render(); };
        var close = new System.Windows.Controls.Button { Content = "关闭测试", Padding = new Thickness(9, 3, 9, 3) }; close.Click += (_, _) => Close();
        var history = new System.Windows.Controls.Button { Content = historyMessageCount + "条历史", Padding = new Thickness(9, 3, 9, 3) };
        history.Click += (_, _) => { this.longHistory = !this.longHistory; Render(); };
        tools.Children.Add(history); tools.Children.Add(change); tools.Children.Add(close); Grid.SetColumn(tools, 1); grid.Children.Add(tools);
        scroller.Content = messages; Grid.SetColumn(scroller, 1); Grid.SetRow(scroller, 1); grid.Children.Add(scroller);
        var input = new Border { Background = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(225, 229, 225)), BorderThickness = new Thickness(1), Padding = new Thickness(18), Child = new TextBlock { Text = "测试窗口不会发送消息，也不会连接 GPT。", Foreground = Brushes.Gray, FontSize = 13 } };
        Grid.SetColumn(input, 1); Grid.SetRow(input, 2); grid.Children.Add(input);
        Content = grid;
        Render();
    }
    private void Render()
    {
        title.Text = alternate ? "测试联系人乙" : "测试联系人甲";
        messages.Children.Clear();
        if (longHistory)
        {
            for (int index = 1; index <= historyMessageCount; index++)
            {
                if ((index - 1) % 4 == 0) messages.Children.Add(new TextBlock { Text = "昨天 " + new DateTime(2026, 10, 20, 17, 0, 0).AddMinutes((index - 1) / 4).ToString("HH:mm"), FontSize = 12, Foreground = Brushes.Gray, HorizontalAlignment = System.Windows.HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 18) });
                Bubble("第" + index.ToString("00") + "条测试消息：" + (alternate ? "资料已收到。" : "周末一起拍照吗？"), index % 2 == 0);
            }
            Dispatcher.BeginInvoke(new Action(scroller.ScrollToEnd), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }
        messages.Children.Add(new TextBlock { Text = "17:58", FontSize = 12, Foreground = Brushes.Gray, HorizontalAlignment = System.Windows.HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 18) });
        if (alternate)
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
    private void Bubble(string text, bool mine)
    {
        messages.Children.Add(new Border
        {
            Background = new SolidColorBrush(mine ? Color.FromRgb(155, 235, 144) : Color.FromRgb(235, 235, 235)),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(13, 10, 13, 10),
            Margin = mine ? new Thickness(80, 0, 48, 25) : new Thickness(66, 0, 80, 25),
            HorizontalAlignment = mine ? System.Windows.HorizontalAlignment.Right : System.Windows.HorizontalAlignment.Left,
            Child = new TextBlock { Text = text, FontFamily = new FontFamily("Microsoft YaHei UI"), FontSize = 16, Foreground = Brushes.Black }
        });
    }
}
