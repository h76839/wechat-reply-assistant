using System.Text.RegularExpressions;

namespace WeChatReplyAssistant;

public sealed class ChatHistory
{
    public const int TargetCount = 30;
    public const int MaximumCount = 300;
    public static bool IsValidCount(int count) => count >= 1 && count <= MaximumCount;
    public static bool TryParseCount(string text, out int count) => int.TryParse(text.Trim(), out count) && IsValidCount(count);
    private List<ChatMessage> messages = [];
    private readonly int targetCount;
    public int Count => messages.Count;
    public ChatHistory(IEnumerable<ChatMessage> initial, int targetCount = TargetCount)
    {
        if (!IsValidCount(targetCount)) throw new ArgumentOutOfRangeException(nameof(targetCount));
        this.targetCount = targetCount;
        messages = initial.ToList();
    }
    private static string TextKey(ChatMessage message) => Regex.Replace(message.Text.Normalize(System.Text.NormalizationForm.FormKC), @"\s+", "");
    private static bool Same(ChatMessage a, ChatMessage b) => a.Sender == b.Sender && TextKey(a) == TextKey(b) &&
        !(a.TimeIsDirect && b.TimeIsDirect && a.TimeLabel != null && b.TimeLabel != null && a.TimeLabel != b.TimeLabel);
    private static bool IsNameMissingInOneFrame(string a, string b) =>
        a == ChatParser.UnknownGroupSender && b.StartsWith(ChatParser.NamedGroupSenderPrefix, StringComparison.Ordinal) ||
        b == ChatParser.UnknownGroupSender && a.StartsWith(ChatParser.NamedGroupSenderPrefix, StringComparison.Ordinal);
    private static bool OcrCompatible(ChatMessage a, ChatMessage b)
    {
        if (Same(a, b)) return true;
        if (a.TimeIsDirect && b.TimeIsDirect && a.TimeLabel != b.TimeLabel) return false;
        var x = TextKey(a); var y = TextKey(b);
        if (a.Sender != b.Sender) return IsNameMissingInOneFrame(a.Sender, b.Sender) && x == y;
        if (Math.Min(x.Length, y.Length) + a.Sender.Length + 1 < 14 || Math.Abs(x.Length - y.Length) > 2 ||
            string.Join("|", Regex.Matches(x, @"\d+").Select(m => m.Value)) != string.Join("|", Regex.Matches(y, @"\d+").Select(m => m.Value))) return false;
        var previous = Enumerable.Range(0, y.Length + 1).ToArray();
        for (int i = 1; i <= x.Length; i++)
        {
            var next = new int[y.Length + 1]; next[0] = i;
            for (int j = 1; j <= y.Length; j++) next[j] = Math.Min(Math.Min(next[j - 1] + 1, previous[j] + 1), previous[j - 1] + (x[i - 1] == y[j - 1] ? 0 : 1));
            previous = next;
        }
        return previous[^1] <= 2;
    }
    private static ChatMessage Evidence(ChatMessage a, ChatMessage b)
    {
        var evidence = a.TimeIsDirect ? a : b.TimeIsDirect ? b : a.TimeLabel != null ? a : a with { TimeLabel = b.TimeLabel };
        if (IsNameMissingInOneFrame(a.Sender, b.Sender))
            evidence = evidence with { Sender = a.Sender == ChatParser.UnknownGroupSender ? b.Sender : a.Sender };
        if (!Same(a, b) && OcrCompatible(a, b)) evidence = evidence with { Text = TextKey(a).Length <= TextKey(b).Length ? a.Text : b.Text };
        return evidence;
    }
    private static List<ChatMessage>? MergeOlder(List<ChatMessage> older, List<ChatMessage> known)
    {
        if (known.Count == 0) return older.ToList();
        int bestLength = 0, bestOld = 0, bestKnown = 0;
        // A clipped bubble at a viewport edge may be replaced, but never skip arbitrary history.
        for (var k = 0; k < Math.Min(3, known.Count); k++)
        for (var o = 0; o < older.Count; o++)
        {
            int length = 0, exact = 0;
            while (k + length < known.Count && o + length < older.Count && OcrCompatible(older[o + length], known[k + length]))
            { if (Same(older[o + length], known[k + length])) exact++; length++; }
            bool singleAnchor = length == 1 && older[o].Sender == known[k].Sender &&
                ((older.Count == 1 && known.Count == 1) || (older[o].TimeIsDirect && known[k].TimeIsDirect && older[o].TimeLabel != null && older[o].TimeLabel == known[k].TimeLabel));
            if ((exact >= 2 || singleAnchor) && length > bestLength) { bestLength = length; bestOld = o; bestKnown = k; }
        }
        if (bestLength == 0) return null;
        var result = older.Take(bestOld).ToList();
        for (int i = 0; i < bestLength; i++) result.Add(Evidence(older[bestOld + i], known[bestKnown + i]));
        result.AddRange(known.Skip(bestKnown + bestLength));
        return result;
    }
    public bool PrependOlder(IEnumerable<ChatMessage> older)
    {
        var merged = MergeOlder(older.ToList(), messages);
        if (merged == null) return false;
        messages = CarryTimes(merged);
        return true;
    }
    public bool AppendNewer(IEnumerable<ChatMessage> newer)
    {
        var merged = MergeOlder(newer.Reverse().ToList(), messages.AsEnumerable().Reverse().ToList());
        if (merged == null) return false;
        merged.Reverse(); messages = CarryTimes(merged).TakeLast(Math.Max(8, targetCount + 6)).ToList();
        return true;
    }
    private static List<ChatMessage> CarryTimes(List<ChatMessage> source)
    {
        string? time = null;
        return source.Select(message =>
        {
            if (message.TimeLabel != null) time = message.TimeLabel;
            return message.TimeLabel == null && time != null ? message with { TimeLabel = time, TimeIsDirect = false } : message;
        }).ToList();
    }
    public List<ChatMessage> Recent() => CarryTimes(messages).TakeLast(targetCount).ToList();
    // Keep overlap anchors locally even when the user requests only one or two messages.
    public List<ChatMessage> Buffered() => CarryTimes(messages).TakeLast(Math.Max(8, targetCount + 6)).ToList();
}

public interface IHistoryViewport : IDisposable
{
    Task<ChatObservation> ReadAsync(CancellationToken token);
    Task ScrollAsync(int notches, CancellationToken token);
}

public record HistoryReadResult(ChatObservation Observation, bool ReachedTarget, bool AtLatest, string Status, int PagesRead)
{
    public List<ChatMessage> BufferedMessages { get; init; } = [];
}

public static class HistoryCollector
{
    private static bool SameViewport(ChatObservation a, ChatObservation b) => a.ViewportKey.Length > 0 && b.ViewportKey.Length > 0 ? a.ViewportKey == b.ViewportKey : a.Fingerprint == b.Fingerprint;
    private static async Task<(ChatObservation Frame, bool AtBottom)> BottomAsync(IHistoryViewport viewport, ChatObservation first, CancellationToken token, int pageLimit)
    {
        var page = first;
        for (int i = 0; i < pageLimit; i++)
        {
            await viewport.ScrollAsync(-12, token);
            var next = await viewport.ReadAsync(token);
            if (!next.IsConversation(first.Title, first.Platform)) throw new OperationCanceledException("聊天已切换，已停止补读");
            if (SameViewport(page, next)) return (next, true);
            page = next;
        }
        return (page, false);
    }
    public static async Task<HistoryReadResult> ReadAsync(IHistoryViewport viewport, string expectedTitle,
        IProgress<string>? progress, CancellationToken token, int targetCount = ChatHistory.TargetCount, ChatPlatform platform = ChatPlatform.WeChat)
    {
        if (!ChatHistory.IsValidCount(targetCount)) throw new ArgumentOutOfRangeException(nameof(targetCount));
        int pageLimit = Math.Max(35, targetCount * 2 + 10);
        int bottomPageLimit = Math.Max(12, targetCount / 3 + 4);
        var initial = await viewport.ReadAsync(token);
        if (!initial.IsConversation(expectedTitle, platform)) throw new OperationCanceledException("聊天已切换，已停止补读");
        var latest = await BottomAsync(viewport, initial, token, bottomPageLimit);
        if (!latest.AtBottom) throw new InvalidOperationException("无法确认最新消息位置，请先手动滚动到聊天底部，再补读");
        var history = new ChatHistory(latest.Frame.Messages, targetCount);
        var previous = latest.Frame;
        int pages = 1, unchanged = 0;
        string stopReason = "已到达可读取历史的顶部";
        for (int page = 0; page < pageLimit; page++)
        {
            token.ThrowIfCancellationRequested();
            var recent = history.Recent();
            if (history.Count >= targetCount && (recent[0].TimeLabel != null || history.Count >= targetCount + 6)) break;
            progress?.Report($"补读历史中：已识别 {Math.Min(history.Count, targetCount)}/{targetCount} 条；请勿移动鼠标，Esc 可停止。");
            await viewport.ScrollAsync(3, token);
            var older = await viewport.ReadAsync(token); pages++;
            if (!older.IsConversation(expectedTitle, platform)) throw new OperationCanceledException("聊天已切换，已停止补读");
            if (SameViewport(previous, older))
            {
                if (++unchanged >= 2) break;
                continue;
            }
            unchanged = 0;
            if (older.Messages.Count == 0 || !history.PrependOlder(older.Messages))
            {
                stopReason = "页面重叠不足或包含无法识别的内容，未拼接不确定的消息";
                break;
            }
            previous = older;
            if (page == pageLimit - 1) stopReason = "已达到本次补读页数上限";
        }
        progress?.Report("补读完成，正在回到最新消息…");
        var restored = await BottomAsync(viewport, await viewport.ReadAsync(token), token, bottomPageLimit);
        if (!restored.Frame.IsConversation(expectedTitle, platform)) throw new OperationCanceledException("聊天已切换，已停止补读");
        var synchronized = history.AppendNewer(restored.Frame.Messages);
        var messages = history.Recent();
        bool atLatest = restored.AtBottom && (synchronized || restored.Frame.Fingerprint == latest.Frame.Fingerprint);
        var observation = restored.Frame with { Messages = messages, Fingerprint = ChatParser.Fingerprint(expectedTitle, messages, platform) };
        return new(observation, messages.Count >= targetCount, atLatest,
            messages.Count >= targetCount ? $"已读取最近 {targetCount} 条文字消息及可见时间信息" : $"已读取 {messages.Count}/{targetCount} 条文字消息；{stopReason}", pages) { BufferedMessages = history.Buffered() };
    }
}
