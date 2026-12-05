using System.Drawing;
using System.Windows.Automation;

namespace WeChatReplyAssistant;

internal static class QqLayout
{
    public static (Rectangle Title, Rectangle Messages) Locate(IntPtr window, Rectangle bounds, double scale)
    {
        Rectangle messageList;
        try
        {
            // QQNT exposes the scrollable messages as a separate element from the editor and member roster.
            var list = AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.NameProperty, "消息列表"));
            if (list == null || list.Current.IsOffscreen)
                throw new InvalidOperationException("请在 QQ 主窗口的「消息」页打开一个聊天");
            var rect = list.Current.BoundingRectangle;
            messageList = Rectangle.FromLTRB((int)Math.Ceiling(rect.Left), (int)Math.Ceiling(rect.Top),
                (int)Math.Floor(rect.Right), (int)Math.Floor(rect.Bottom));
        }
        catch (ElementNotAvailableException)
        {
            throw new InvalidOperationException("QQ 消息列表已变化，等待重新识别");
        }
        return FromMessageList(bounds, messageList, scale);
    }

    internal static (Rectangle Title, Rectangle Messages) FromMessageList(Rectangle bounds, Rectangle list, double scale)
    {
        if (!bounds.Contains(list) || list.Width < 230 * scale || list.Height < 120 * scale ||
            list.Top < bounds.Top + 54 * scale || list.Bottom > bounds.Bottom - 25 * scale)
            throw new InvalidOperationException("QQ 聊天区域不可用，请放大 QQ 主窗口后重试");

        int x = list.Left;
        // The conversation title sits within the window header even when banners move the list down.
        int titleTop = bounds.Top + (int)(34 * scale);
        int titleBottom = Math.Min(list.Top - (int)(4 * scale), bounds.Top + (int)(85 * scale));
        int titleWidth = Math.Min((int)(430 * scale), list.Width - (int)(60 * scale));
        if (titleBottom - titleTop < 18 * scale)
            throw new InvalidOperationException("QQ 聊天标题区域太小，请放大 QQ 主窗口后重试");
        return (new Rectangle(x, titleTop, titleWidth, titleBottom - titleTop),
            Rectangle.Inflate(list, -(int)Math.Max(3, 4 * scale), -(int)Math.Max(3, 4 * scale)));
    }
}
