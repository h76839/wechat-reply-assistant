using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;
using DrawingBitmap = System.Drawing.Bitmap;
using DrawingRectangle = System.Drawing.Rectangle;

namespace WeChatReplyAssistant;

public static class NativeWindow
{
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct Point { public int X, Y; }
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref Point point);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int maxCount);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    public static bool IsOwnForeground()
    {
        var hwnd = GetForegroundWindow();
        GetWindowThreadProcessId(hwnd, out var id);
        var title = new StringBuilder(256); GetWindowText(hwnd, title, title.Capacity);
        return id == Environment.ProcessId && title.ToString() != FixtureWindow.WindowTitle;
    }
    public static IntPtr ForegroundWeChat()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero || IsIconic(hwnd)) return IntPtr.Zero;
        GetWindowThreadProcessId(hwnd, out var id);
        try
        {
            using var process = Process.GetProcessById((int)id);
            var title = new StringBuilder(256);
            GetWindowText(hwnd, title, title.Capacity);
            if (title.ToString() == FixtureWindow.WindowTitle && process.ProcessName == "WeChatReplyAssistant") return hwnd;
            if (process.ProcessName is not ("Weixin" or "WeChat")) return IntPtr.Zero;
            // Settings, image viewers, and other owned windows are not chat windows.
            return title.ToString() is "微信" or "WeChat" ? hwnd : IntPtr.Zero;
        }
        catch { return IntPtr.Zero; }
    }
    public static DrawingRectangle Bounds(IntPtr hwnd)
    {
        if (!GetClientRect(hwnd, out var r)) throw new InvalidOperationException("无法读取微信窗口大小");
        var p = new Point();
        if (!ClientToScreen(hwnd, ref p)) throw new InvalidOperationException("无法定位微信窗口");
        return new(p.X, p.Y, r.Right, r.Bottom);
    }
    public static bool IsFixture(IntPtr hwnd)
    {
        var title = new StringBuilder(256); GetWindowText(hwnd, title, title.Capacity);
        return title.ToString() == FixtureWindow.WindowTitle;
    }
    public static bool Uncovered(IntPtr hwnd, DrawingRectangle area)
    {
        foreach (var p in new[] { new Point { X = area.Left + 3, Y = area.Top + 3 }, new Point { X = area.Right - 3, Y = area.Top + 3 }, new Point { X = area.Left + 3, Y = area.Bottom - 3 }, new Point { X = area.Right - 3, Y = area.Bottom - 3 }, new Point { X = area.Left + area.Width / 2, Y = area.Top + area.Height / 2 } })
            if (GetAncestor(WindowFromPoint(p), 2) != hwnd) return false;
        return true;
    }
    public static DrawingBitmap Capture(DrawingRectangle area)
    {
        if (area.Width < 20 || area.Height < 20) throw new InvalidOperationException("识别区域太小，请调整区域设置");
        var bitmap = new DrawingBitmap(area.Width, area.Height, PixelFormat.Format32bppArgb);
        try
        {
            using var graphics = Graphics.FromImage(bitmap);
            graphics.CopyFromScreen(area.Location, System.Drawing.Point.Empty, area.Size, CopyPixelOperation.SourceCopy);
            return bitmap;
        }
        catch { bitmap.Dispose(); throw; }
    }
}

public sealed class LocalOcr
{
    private readonly OcrEngine engine;
    private readonly SemaphoreSlim queue = new(1, 1);
    public string Language { get; }
    public LocalOcr()
    {
        var language = OcrEngine.AvailableRecognizerLanguages.FirstOrDefault(x => x.LanguageTag.StartsWith("zh", StringComparison.OrdinalIgnoreCase));
        if (language == null) throw new InvalidOperationException("Windows 尚未安装中文文字识别。请在 Windows 设置 → 时间和语言 → 语言和区域，添加简体中文及其基本输入功能后重试。");
        engine = OcrEngine.TryCreateFromLanguage(language) ?? throw new InvalidOperationException("中文文字识别引擎无法启动");
        Language = language.LanguageTag;
    }
    public async Task<List<OcrLine>> ReadAsync(DrawingBitmap image, double scale = 1)
    {
        await queue.WaitAsync();
        try { return await ReadCoreAsync(image, scale); }
        finally { queue.Release(); }
    }
    private async Task<List<OcrLine>> ReadCoreAsync(DrawingBitmap image, double scale)
    {
        scale = Math.Min(scale, OcrEngine.MaxImageDimension / (double)Math.Max(image.Width, image.Height));
        using var scaled = new DrawingBitmap(image, new System.Drawing.Size((int)(image.Width * scale), (int)(image.Height * scale)));
        using var png = new MemoryStream();
        scaled.Save(png, ImageFormat.Png);
        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream.GetOutputStreamAt(0))) { writer.WriteBytes(png.ToArray()); await writer.StoreAsync(); }
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        using var software = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
        var result = await engine.RecognizeAsync(software);
        return result.Lines.Select(line =>
        {
            var x = line.Words.Min(w => w.BoundingRect.X) / scale;
            var y = line.Words.Min(w => w.BoundingRect.Y) / scale;
            var right = line.Words.Max(w => w.BoundingRect.Right) / scale;
            var bottom = line.Words.Max(w => w.BoundingRect.Bottom) / scale;
            return new OcrLine(line.Text, x, y, right - x, bottom - y);
        }).ToList();
    }
}

public static class BubbleClassifier
{
    // Require the expected light-theme bubble fill; text inside images is not intentionally ingested.
    public static string? Sender(DrawingBitmap bitmap, OcrLine line)
    {
        int gray = 0, green = 0, total = 0;
        var left = Math.Max(0, (int)line.X - 5);
        var right = Math.Min(bitmap.Width - 1, (int)(line.X + line.Width) + 5);
        var top = Math.Max(0, (int)line.Y - 4);
        var bottom = Math.Min(bitmap.Height - 1, (int)(line.Y + line.Height) + 4);
        for (var y = top; y <= bottom; y += 2)
        for (var x = left; x <= right; x += 2)
        {
            total++;
            var c = bitmap.GetPixel(x, y);
            if (c.G > c.R + 8 && c.G > c.B + 8 && c.G > 150) green++;
            if (Math.Abs(c.R - c.G) <= 5 && Math.Abs(c.G - c.B) <= 5 && c.R >= 222 && c.R <= 242) gray++;
        }
        if (total == 0) return null;
        if (green > total * .38) return "我";
        // Right-hand gray cards are links or file previews, not outgoing text bubbles.
        if (gray > total * .38 && line.X < bitmap.Width * .40) return "对方";
        return null;
    }
    public static IEnumerable<OcrLine> TextBubbles(DrawingBitmap bitmap, IEnumerable<OcrLine> lines) =>
        lines.Select(line => line with { SenderHint = Sender(bitmap, line) }).Where(line => line.SenderHint != null);
}

public sealed class ScreenReader
{
    private readonly LocalOcr ocr = new();
    public string Language => ocr.Language;
    public static string TitleFromHeader(IEnumerable<OcrLine> lines, DrawingRectangle relativeTitleArea) =>
        ChatParser.NormalizeTitle(string.Join("", lines.Where(line => line.X >= relativeTitleArea.Left &&
            line.X + line.Width <= relativeTitleArea.Right && line.Y + line.Height / 2 >= relativeTitleArea.Top &&
            line.Y + line.Height / 2 <= relativeTitleArea.Bottom).OrderBy(line => line.Y).ThenBy(line => line.X).Select(line => line.Text)));
    public async Task<(string Title, IntPtr Window, DrawingRectangle TitleArea, DrawingRectangle ChatArea)> ReadTitleAsync(AssistantSettings settings)
    {
        var hwnd = NativeWindow.ForegroundWeChat();
        if (hwnd == IntPtr.Zero) throw new InvalidOperationException("请将微信主窗口放在前台");
        var bounds = NativeWindow.Bounds(hwnd);
        var dpi = NativeWindow.GetDpiForWindow(hwnd) / 96.0;
        var sidebar = (int)(settings.SidebarDip * dpi);
        var header = (int)(settings.HeaderDip * dpi);
        var input = (int)(settings.InputDip * dpi);
        if (bounds.Width < sidebar + 300 * dpi || bounds.Height < header + input + 150 * dpi)
            throw new InvalidOperationException("微信窗口太小，请放大窗口或调整识别区域");
        var titleArea = new DrawingRectangle(bounds.Left + sidebar + (int)(12 * dpi), bounds.Top + (int)(35 * dpi), Math.Min((int)(430 * dpi), bounds.Width - sidebar - (int)(140 * dpi)), (int)(34 * dpi));
        var chatArea = new DrawingRectangle(bounds.Left + sidebar + (int)(8 * dpi), bounds.Top + header, bounds.Width - sidebar - (int)(20 * dpi), bounds.Height - header - input);
        if (!NativeWindow.Uncovered(hwnd, titleArea)) throw new InvalidOperationException("聊天标题被遮挡，请移开悬浮窗口");
        using var image = NativeWindow.Capture(titleArea);
        var lines = await ocr.ReadAsync(image, 2);
        var title = ChatParser.NormalizeTitle(string.Join("", lines.OrderBy(line => line.Y).Select(line => line.Text)));
        // Short Latin/digit titles can disappear in a thin strip. Preserve the normal
        // Chinese-title path; retry with the complete header only when it yields no title.
        if (title.Length == 0)
        {
            var headerArea = new DrawingRectangle(bounds.Left, bounds.Top, bounds.Width, Math.Min(bounds.Height, (int)(90 * dpi)));
            using var headerImage = NativeWindow.Capture(headerArea);
            var headerLines = await ocr.ReadAsync(headerImage, 2);
            title = TitleFromHeader(headerLines, new DrawingRectangle(titleArea.Left - headerArea.Left, titleArea.Top - headerArea.Top, titleArea.Width, titleArea.Height));
        }
        if (hwnd != NativeWindow.ForegroundWeChat()) throw new InvalidOperationException("窗口已切换，等待重新识别");
        if (title.Length == 0 || title.Length > 60) throw new InvalidOperationException("没有识别到聊天标题，请检查识别区域");
        return (title, hwnd, titleArea, chatArea);
    }
    public async Task<ChatObservation> ReadMessagesAsync((string Title, IntPtr Window, DrawingRectangle TitleArea, DrawingRectangle ChatArea) target, AssistantSettings settings)
    {
        if (NativeWindow.ForegroundWeChat() != target.Window || !NativeWindow.Uncovered(target.Window, target.ChatArea)) throw new InvalidOperationException("聊天区域被遮挡或微信已离开前台");
        using var image = NativeWindow.Capture(target.ChatArea);
        var lines = await ocr.ReadAsync(image, 2);
        var verified = await ReadTitleAsync(settings);
        if (verified.Title != target.Title || verified.Window != target.Window || verified.ChatArea != target.ChatArea)
            throw new InvalidOperationException("聊天或窗口位置已变化，等待重新识别");
        // Time markers are retained outside bubble filtering.
        var timeline = lines.Where(line => line.Y >= 3 && line.Y + line.Height < image.Height - 3)
            .Select(line => line with { SenderHint = BubbleClassifier.Sender(image, line) })
            .Where(line => line.SenderHint != null || (ChatParser.IsTimestamp(line.Text) && line.X + line.Width / 2 > image.Width * .25 && line.X + line.Width / 2 < image.Width * .75)).ToList();
        var messages = ChatParser.Parse(timeline, image.Width);
        var viewportKey = string.Join("|", timeline.Select(line => line.Text + ":" + Math.Round(line.Y)));
        return new(target.Title, messages, ChatParser.Fingerprint(target.Title, messages), NativeWindow.IsFixture(target.Window), viewportKey);
    }
}
