using System.Drawing;
using System.Runtime.InteropServices;

namespace WeChatReplyAssistant;

// Native input belongs to the standalone application. Only mouse-wheel events are sent;
// no clicks, typing, or message-sending keys are synthesized.
public sealed class WheelSession : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] private struct MouseInput { public int Dx, Dy; public uint Data, Flags, Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Explicit)] private struct InputUnion { [FieldOffset(0)] public MouseInput Mouse; }
    [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Type; public InputUnion Union; }
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativeWindow.Point point);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    private readonly NativeWindow.Point original;
    private readonly NativeWindow.Point center;
    private readonly IntPtr window;
    private readonly Rectangle area;
    private bool positioned, stopped;
    public WheelSession(IntPtr hwnd, Rectangle chatArea)
    {
        window = hwnd; area = chatArea;
        if (!GetCursorPos(out original)) throw new InvalidOperationException("无法读取鼠标位置");
        center = new() { X = area.Left + area.Width / 2, Y = area.Top + area.Height / 2 };
        GetAsyncKeyState(0x1B); // Discard an old Escape event from before this operation.
    }
    public void Check(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (stopped || GetAsyncKeyState(0x1B) != 0 || NativeWindow.ForegroundChat() != window)
        { stopped = true; throw new OperationCanceledException("补读已停止：按下 Esc 或窗口已切换"); }
        if (positioned && (!GetCursorPos(out var cursor) || Math.Abs(cursor.X - center.X) > 10 || Math.Abs(cursor.Y - center.Y) > 10))
        { stopped = true; throw new OperationCanceledException("鼠标已由你接管，补读已停止"); }
    }
    public void Scroll(int notches, CancellationToken token)
    {
        Check(token);
        if (!NativeWindow.Uncovered(window, area)) throw new OperationCanceledException("聊天区域被遮挡，补读已停止");
        if (!positioned)
        {
            if (!SetCursorPos(center.X, center.Y)) throw new InvalidOperationException("无法定位聊天滚动区域");
            positioned = true;
        }
        Check(token);
        var inputs = Enumerable.Range(0, Math.Abs(notches)).Select(_ => new Input { Union = new InputUnion { Mouse = new MouseInput { Data = unchecked((uint)(Math.Sign(notches) * 120)), Flags = 0x0800 } } }).ToArray();
        if (SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) != inputs.Length) throw new InvalidOperationException("聊天窗口未接受滚动输入，请确认它与助手使用相同的运行权限");
    }
    public void Dispose()
    {
        if (positioned && !stopped && NativeWindow.ForegroundChat() == window && GetCursorPos(out var cursor) && Math.Abs(cursor.X - center.X) <= 10 && Math.Abs(cursor.Y - center.Y) <= 10)
            SetCursorPos(original.X, original.Y);
    }
}

public sealed class HistoryViewport : IHistoryViewport
{
    private readonly ScreenReader reader;
    private readonly AssistantSettings settings;
    private readonly ChatTarget target;
    private readonly WheelSession wheel;
    private readonly Action<ChatObservation>? trace;
    public HistoryViewport(ScreenReader reader, AssistantSettings settings, ChatTarget target, Action<ChatObservation>? trace = null)
    { this.reader = reader; this.settings = settings; this.target = target; this.trace = trace; wheel = new(target.Window, target.ChatArea); }
    private async Task VerifyAsync(CancellationToken token)
    {
        wheel.Check(token);
        var current = await reader.ReadTitleAsync(settings);
        wheel.Check(token);
        if (!ChatParser.SameConversation(current.Title, target.Title))
            throw new OperationCanceledException("聊天标题已变化，补读已停止");
        if (!current.SameLayout(target))
        {
            var detail = trace == null ? "" : $"（{target.LayoutSource} {target.ChatArea} → {current.LayoutSource} {current.ChatArea}）";
            throw new OperationCanceledException("聊天区域已变化，补读已停止" + detail);
        }
    }
    public async Task<ChatObservation> ReadAsync(CancellationToken token)
    {
        await VerifyAsync(token);
        var page = await reader.ReadMessagesAsync(target, settings);
        wheel.Check(token);
        trace?.Invoke(page);
        return page;
    }
    public async Task ScrollAsync(int notches, CancellationToken token)
    {
        await VerifyAsync(token);
        // Some renderers coalesce a batch into a single wheel step. Space individual notches
        // so each scroll is processed before reading the overlapping viewport.
        for (int i = 0; i < Math.Abs(notches); i++)
        {
            wheel.Scroll(Math.Sign(notches), token);
            await Task.Delay(55, token);
            wheel.Check(token);
        }
        await Task.Delay(420, token);
        wheel.Check(token);
    }
    public void Dispose() => wheel.Dispose();
}
