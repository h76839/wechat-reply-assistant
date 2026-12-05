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
        return id == Environment.ProcessId && !IsFixture(hwnd);
    }
    public static IntPtr ForegroundChat() => ForegroundChat(out _);
    public static IntPtr ForegroundChat(out ChatPlatform platform)
    {
        platform = ChatPlatform.WeChat;
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero || IsIconic(hwnd)) return IntPtr.Zero;
        GetWindowThreadProcessId(hwnd, out var id);
        try
        {
            using var process = Process.GetProcessById((int)id);
            var title = new StringBuilder(256);
            GetWindowText(hwnd, title, title.Capacity);
            var caption = title.ToString();
            if (id == Environment.ProcessId && caption is FixtureWindow.WindowTitle or FixtureWindow.QqWindowTitle)
            {
                platform = caption == FixtureWindow.QqWindowTitle ? ChatPlatform.QQ : ChatPlatform.WeChat;
                return hwnd;
            }
            if (process.ProcessName == "QQ" && caption == "QQ")
            {
                platform = ChatPlatform.QQ;
                return hwnd;
            }
            // Settings, image viewers, and other owned windows are not chat windows.
            return process.ProcessName is ("Weixin" or "WeChat") && caption is ("微信" or "WeChat") ? hwnd : IntPtr.Zero;
        }
        catch { return IntPtr.Zero; }
    }
    public static DrawingRectangle Bounds(IntPtr hwnd)
    {
        if (!GetClientRect(hwnd, out var r)) throw new InvalidOperationException("无法读取聊天窗口大小");
        var p = new Point();
        if (!ClientToScreen(hwnd, ref p)) throw new InvalidOperationException("无法定位聊天窗口");
        return new(p.X, p.Y, r.Right, r.Bottom);
    }
    public static bool IsFixture(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var id);
        if (id != Environment.ProcessId) return false;
        var title = new StringBuilder(256); GetWindowText(hwnd, title, title.Capacity);
        return title.ToString() is FixtureWindow.WindowTitle or FixtureWindow.QqWindowTitle;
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
    private static bool IsIncomingFill(Color pixel, ChatPlatform platform) => platform == ChatPlatform.QQ
        ? pixel.R >= 252 && pixel.G >= 252 && pixel.B >= 252
        : Math.Abs(pixel.R - pixel.G) <= 5 && Math.Abs(pixel.G - pixel.B) <= 5 && pixel.R >= 222 && pixel.R <= 242;

    // Require the expected light-theme bubble fill; text inside images is not intentionally ingested.
    public static string? Sender(DrawingBitmap bitmap, OcrLine line, ChatPlatform platform = ChatPlatform.WeChat)
    {
        int incoming = 0, outgoing = 0, total = 0;
        var left = Math.Max(0, (int)line.X - 5);
        var right = Math.Min(bitmap.Width - 1, (int)(line.X + line.Width) + 5);
        var top = Math.Max(0, (int)line.Y - 4);
        var bottom = Math.Min(bitmap.Height - 1, (int)(line.Y + line.Height) + 4);
        for (var y = top; y <= bottom; y += 2)
        for (var x = left; x <= right; x += 2)
        {
            total++;
            var c = bitmap.GetPixel(x, y);
            if (platform == ChatPlatform.QQ ? c.B >= 238 && c.G >= c.R + 8 && c.B >= c.G + 3
                : c.G > c.R + 8 && c.G > c.B + 8 && c.G > 150) outgoing++;
            if (IsIncomingFill(c, platform)) incoming++;
        }
        if (total == 0) return null;
        if (outgoing > total * .38 && (platform != ChatPlatform.QQ || line.X + line.Width > bitmap.Width * .54)) return "我";
        if (incoming > total * .38 && line.X < bitmap.Width * .40) return "对方";
        return null;
    }
    public static IEnumerable<OcrLine> TextBubbles(DrawingBitmap bitmap, IEnumerable<OcrLine> lines) =>
        lines.Select(line => line with { SenderHint = Sender(bitmap, line) }).Where(line => line.SenderHint != null);

    public static List<OcrLine> Timeline(DrawingBitmap bitmap, IEnumerable<OcrLine> lines, bool group, double scale,
        IReadOnlyList<OcrLine>? alternateLabels = null, ChatPlatform platform = ChatPlatform.WeChat)
    {
        bool IsCenteredTime(OcrLine line) => ChatParser.IsTimestamp(line.Text) &&
            line.X + line.Width / 2 > bitmap.Width * .25 && line.X + line.Width / 2 < bitmap.Width * .75;
        bool DirectlyAbove(OcrLine upper, OcrLine lower) => Math.Abs(upper.X - lower.X) <= 12 * scale &&
            lower.Y >= upper.Y + upper.Height && lower.Y - (upper.Y + upper.Height) <= 16 * scale;
        string? MemberName(OcrLine label, OcrLine body)
        {
            if (!DirectlyAbove(label, body) || label.Y < 3 || label.Height > body.Height * 1.2 || IsCenteredTime(label)) return null;
            var name = ChatParser.NormalizeOcrText(label.Text);
            return name.Length is > 0 and <= 40 ? name : null;
        }
        var timeline = new List<OcrLine>();
        var backup = alternateLabels?.OrderByDescending(line => line.Y).ToArray();
        var ordered = lines.Where(line => line.Y >= 3 && line.Y + line.Height < bitmap.Height - 3)
            .OrderBy(line => line.Y).ThenBy(line => line.X);
        OcrLine? previous = null;
        foreach (var raw in ordered)
        {
            var line = raw with { SenderHint = Sender(bitmap, raw, platform) };
            if (group && line.SenderHint == "对方")
            {
                string? name = previous is { SenderHint: null } ? MemberName(previous, line) : null;
                // An OCR pass can skip small nicknames. Alternate lines can supply a nearby
                // name, but never add message text or cross the last recognized line.
                if (name == null && backup != null)
                {
                    foreach (var candidate in backup)
                    {
                        if (previous != null && candidate.Y < previous.Y + previous.Height - 2 * scale) continue;
                        name = MemberName(candidate, line);
                        if (name != null && Sender(bitmap, candidate, platform) == null) break;
                        name = null;
                    }
                }
                if (name != null)
                {
                    line = line with { SenderHint = ChatParser.NamedGroupSenderPrefix + name, StartsMessage = true };
                }
                else if (previous?.SenderHint is { } sender && sender != "我" && DirectlyAbove(previous, line) &&
                    SharesIncomingFill(bitmap, previous, line, scale, platform))
                {
                    line = line with { SenderHint = sender };
                }
                else
                {
                    line = line with { SenderHint = ChatParser.UnknownGroupSender, StartsMessage = true };
                }
            }
            if (line.SenderHint != null || IsCenteredTime(line)) timeline.Add(line);
            previous = line;
        }
        return timeline;
    }

    private static bool SharesIncomingFill(DrawingBitmap bitmap, OcrLine previous, OcrLine line, double scale, ChatPlatform platform)
    {
        var x = Math.Clamp((int)(Math.Min(previous.X, line.X) - 3 * scale), 0, bitmap.Width - 1);
        var y = (int)((previous.Y + previous.Height + line.Y) / 2);
        return IsIncomingFill(bitmap.GetPixel(x, y), platform);
    }
}

public sealed record ChatTarget(string Title, IntPtr Window, DrawingRectangle WindowBounds, DrawingRectangle TitleArea,
    DrawingRectangle ChatArea, string LayoutSource, ChatPlatform Platform = ChatPlatform.WeChat)
{
    // Antialiased dividers can shift by a pixel as chat content scrolls. The native
    // window geometry must still match exactly, and larger changes cancel the read.
    public bool SameLayout(ChatTarget other) => Platform == other.Platform && Window == other.Window && WindowBounds == other.WindowBounds &&
        Near(TitleArea, other.TitleArea) && Near(ChatArea, other.ChatArea);

    private static bool Near(DrawingRectangle a, DrawingRectangle b) => Math.Abs(a.Left - b.Left) <= 2 &&
        Math.Abs(a.Top - b.Top) <= 2 && Math.Abs(a.Right - b.Right) <= 2 && Math.Abs(a.Bottom - b.Bottom) <= 2;
}

public sealed class ScreenReader
{
    private readonly LocalOcr ocr = new();
    public string Language => ocr.Language;
    public static string TitleFromHeader(IEnumerable<OcrLine> lines, DrawingRectangle relativeTitleArea) =>
        ChatParser.NormalizeTitle(string.Join("", lines.Where(line => line.X >= relativeTitleArea.Left &&
            line.X + line.Width <= relativeTitleArea.Right && line.Y + line.Height / 2 >= relativeTitleArea.Top &&
            line.Y + line.Height / 2 <= relativeTitleArea.Bottom).OrderBy(line => line.Y).ThenBy(line => line.X).Select(line => line.Text)));
    internal static async Task<ChatTarget> LocateAsync(AssistantSettings settings)
    {
        var hwnd = NativeWindow.ForegroundChat(out var platform);
        if (hwnd == IntPtr.Zero) throw new InvalidOperationException("请将微信或 QQ 主窗口放在前台");
        var bounds = NativeWindow.Bounds(hwnd);
        var dpi = NativeWindow.GetDpiForWindow(hwnd) / 96.0;
        if (dpi <= 0) throw new InvalidOperationException("聊天窗口已变化，等待重新识别");
        if (platform == ChatPlatform.QQ)
        {
            var (title, messages) = await Task.Run(() => QqLayout.Locate(hwnd, bounds, dpi));
            if (hwnd != NativeWindow.ForegroundChat() || NativeWindow.Bounds(hwnd) != bounds)
                throw new InvalidOperationException("QQ 窗口已变化，等待重新识别");
            return new("", hwnd, bounds, title, messages, "自动", platform);
        }
        var detected = default(DetectedLayout);
        int inset = (int)(8 * dpi);
        if (settings.AutoDetectLayout && bounds.Width >= 470 * dpi && bounds.Height >= 270 * dpi &&
            NativeWindow.Uncovered(hwnd, DrawingRectangle.Inflate(bounds, -inset, -inset)))
        {
            using var layoutImage = NativeWindow.Capture(bounds);
            detected = WeChatLayout.Detect(layoutImage, dpi);
        }
        var sidebar = detected.Sidebar ?? (int)(settings.SidebarDip * dpi);
        var header = detected.Header ?? (int)(settings.HeaderDip * dpi);
        var input = detected.Input ?? (int)(settings.InputDip * dpi);
        if (bounds.Width < sidebar + 300 * dpi || bounds.Height < header + input + 130 * dpi)
            throw new InvalidOperationException("微信窗口太小，请放大窗口或调整识别区域");
        // Group notices can extend the area above the messages. The chat name stays in
        // the top title band and must not move down with the bottom of a notice.
        var titleArea = new DrawingRectangle(bounds.Left + sidebar + (int)(12 * dpi), bounds.Top + (int)(35 * dpi),
            Math.Min((int)(430 * dpi), bounds.Width - sidebar - (int)(140 * dpi)), (int)(34 * dpi));
        var chatArea = new DrawingRectangle(bounds.Left + sidebar + (int)(8 * dpi), bounds.Top + header, bounds.Width - sidebar - (int)(20 * dpi), bounds.Height - header - input);
        return new("", hwnd, bounds, titleArea, chatArea, detected.Source, platform);
    }
    public async Task<ChatTarget> ReadTitleAsync(AssistantSettings settings)
    {
        var target = await LocateAsync(settings);
        var titleArea = target.TitleArea;
        var bounds = target.WindowBounds;
        var hwnd = target.Window;
        var dpi = NativeWindow.GetDpiForWindow(hwnd) / 96.0;
        if (!NativeWindow.Uncovered(hwnd, titleArea)) throw new InvalidOperationException("聊天标题被遮挡，请移开悬浮窗口");
        using var image = NativeWindow.Capture(titleArea);
        var lines = await ocr.ReadAsync(image, 2);
        var title = ChatParser.NormalizeTitle(string.Join("", lines.OrderBy(line => line.Y).Select(line => line.Text)));
        // Short Latin/digit titles can disappear in a thin strip. Preserve the normal
        // Chinese-title path; retry with the complete header only when it yields no title.
        if (title.Length == 0 || target.Platform == ChatPlatform.QQ)
        {
            var headerHeight = Math.Max(target.ChatArea.Top - bounds.Top, (int)(90 * dpi));
            var headerArea = new DrawingRectangle(bounds.Left, bounds.Top, bounds.Width, Math.Min(bounds.Height, headerHeight));
            using var headerImage = NativeWindow.Capture(headerArea);
            var headerLines = await ocr.ReadAsync(headerImage, 2);
            var headerTitle = TitleFromHeader(headerLines, new DrawingRectangle(titleArea.Left - headerArea.Left, titleArea.Top - headerArea.Top, titleArea.Width, titleArea.Height));
            if (title.Length == 0 || (headerTitle.Length <= 60 && headerTitle.Contains(title, StringComparison.Ordinal)))
                title = headerTitle;
        }
        if (hwnd != NativeWindow.ForegroundChat() || NativeWindow.Bounds(hwnd) != bounds)
            throw new InvalidOperationException("窗口已切换或尺寸已变，等待重新识别");
        if (title.Length == 0 || title.Length > 60) throw new InvalidOperationException("没有识别到聊天标题，请检查识别区域");
        return target with { Title = title };
    }
    public async Task<ChatObservation> ReadMessagesAsync(ChatTarget target, AssistantSettings settings)
    {
        if (NativeWindow.ForegroundChat() != target.Window || !NativeWindow.Uncovered(target.Window, target.ChatArea))
            throw new InvalidOperationException("聊天区域被遮挡或聊天窗口已离开前台");
        if (NativeWindow.Bounds(target.Window) != target.WindowBounds)
            throw new InvalidOperationException("聊天窗口位置或大小已变化，等待重新识别");
        using var image = NativeWindow.Capture(target.ChatArea);
        var lines = await ocr.ReadAsync(image, 2);
        double scale = NativeWindow.GetDpiForWindow(target.Window) / 96.0;
        bool group = ChatParser.IsGroup(target.Title);
        var timeline = BubbleClassifier.Timeline(image, lines, group, scale, platform: target.Platform);
        if (group && timeline.Any(x => x.SenderHint == ChatParser.UnknownGroupSender))
        {
            var alternate = await ocr.ReadAsync(image, 1.5);
            timeline = BubbleClassifier.Timeline(image, lines, true, scale, alternate, target.Platform);
        }
        var verified = await ReadTitleAsync(settings);
        if (!ChatParser.SameConversation(verified.Title, target.Title) || !verified.SameLayout(target))
            throw new InvalidOperationException("聊天或窗口位置已变化，等待重新识别");
        var messages = ChatParser.Parse(timeline, image.Width);
        var viewportKey = string.Join("|", timeline.Select(line => line.Text + ":" + Math.Round(line.Y)));
        return new(target.Title, messages, ChatParser.Fingerprint(target.Title, messages, target.Platform),
            NativeWindow.IsFixture(target.Window), viewportKey, target.Platform);
    }
}
