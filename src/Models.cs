using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WeChatReplyAssistant;

public enum ChatPlatform { WeChat, QQ }

public static class ChatPlatformLabels
{
    public static string DisplayName(this ChatPlatform platform) => platform == ChatPlatform.QQ ? "QQ" : "微信";
}

public sealed class ContactProfile
{
    public string Name { get; set; } = "";
    public ChatPlatform Platform { get; set; }
    public bool Enabled { get; set; }
    public bool IsGroup { get; set; }
    public string Background { get; set; } = "";
    public string Style { get; set; } = "自然、简短，像日常聊天；不替我承诺";
    public bool Matches(string title, ChatPlatform platform = ChatPlatform.WeChat) => Platform == platform && IsGroup == ChatParser.IsGroup(title) &&
        ChatParser.NormalizeTitle(Name) == ChatParser.ConversationName(title);
    public override string ToString() => (Enabled ? "●  " : "○  ") + Platform.DisplayName() + " · " + (IsGroup ? "群聊 · " : "") + Name;
}

public sealed class AssistantSettings
{
    public string Provider { get; set; } = "OpenAI";
    public string Model { get; set; } = "gpt-6-luna";
    public string ProtectedApiKey { get; set; } = "";
    public bool CloudEnabled { get; set; }
    public double SidebarDip { get; set; } = 300;
    public double HeaderDip { get; set; } = 80;
    public double InputDip { get; set; } = 150;
    public bool AutoDetectLayout { get; set; } = true;
    public bool AutoReadHistory { get; set; } = true;
    public int HistoryMessageCount { get; set; } = ChatHistory.TargetCount;
    public int CustomHistoryMessageCount { get; set; } = 90;
    public List<ContactProfile> Contacts { get; set; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    public string ApiKey => Secrets.Unprotect(ProtectedApiKey);
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsDeepSeek => string.Equals(Provider, "DeepSeek", StringComparison.OrdinalIgnoreCase);
    [System.Text.Json.Serialization.JsonIgnore]
    public string Endpoint => IsDeepSeek ? "https://api.deepseek.com/chat/completions" : Provider == "OpenAI" ? "https://api.openai.com/v1/responses" : throw new InvalidOperationException("请选择 OpenAI 或 DeepSeek 服务商");
}

public static class Secrets
{
    public static string Protect(string value) => string.IsNullOrWhiteSpace(value) ? "" : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value.Trim()), null, DataProtectionScope.CurrentUser));
    public static string Unprotect(string value)
    {
        try { return string.IsNullOrEmpty(value) ? "" : Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(value), null, DataProtectionScope.CurrentUser)); }
        catch { return ""; }
    }
}

public sealed class SettingsStore
{
    internal static string? OverrideDirectory;
    public static string DirectoryPath => OverrideDirectory ?? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "data"));
    public static string CacheDirectory => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "cache"));
    public static string FilePath => Path.Combine(DirectoryPath, "settings.json");
    public AssistantSettings Load()
    {
        if (!File.Exists(FilePath)) return new();
        var settings = JsonSerializer.Deserialize<AssistantSettings>(File.ReadAllText(FilePath)) ?? throw new InvalidDataException("设置文件无法读取，请先备份：" + FilePath);
        if (!ChatHistory.IsValidCount(settings.HistoryMessageCount)) settings.HistoryMessageCount = ChatHistory.TargetCount;
        if (!ChatHistory.IsValidCount(settings.CustomHistoryMessageCount)) settings.CustomHistoryMessageCount = 90;
        return settings;
    }
    public void Save(AssistantSettings settings)
    {
        Directory.CreateDirectory(DirectoryPath);
        var temp = FilePath + ".new";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, FilePath, true);
    }
}

public record OcrLine(string Text, double X, double Y, double Width, double Height, string? SenderHint = null, bool StartsMessage = false);
public record ChatMessage(string Sender, string Text, double Y, string? TimeLabel = null, bool TimeIsDirect = false);
public record ChatObservation(string Title, List<ChatMessage> Messages, string Fingerprint, bool IsTest = false,
    string ViewportKey = "", ChatPlatform Platform = ChatPlatform.WeChat)
{
    public bool IsConversation(string title, ChatPlatform platform) => Platform == platform && ChatParser.SameConversation(Title, title);
}
public record ReplySuggestion(string Style, string Text);

public static class ChatParser
{
    private static readonly Regex GroupSuffix = new(@"(?<=.)\([0-9]+\)$");
    public const string UnknownGroupSender = "群成员（未识别）";
    public const string NamedGroupSenderPrefix = "群成员 · ";
    public static string NormalizeOcrText(string value) => Regex.Replace(value.Trim(), @"(?<=[\p{IsCJKUnifiedIdeographs}，。？！、：；])\s+(?=[\p{IsCJKUnifiedIdeographs}，。？！、：；])", "");
    public static string NormalizeTitle(string value) => Regex.Replace(value.Trim(), @"\s+", "").Normalize(NormalizationForm.FormKC);
    public static bool IsGroup(string title) => GroupSuffix.IsMatch(NormalizeTitle(title));
    public static string ConversationName(string title) => GroupSuffix.Replace(NormalizeTitle(title), "");
    public static bool SameConversation(string a, string b) => IsGroup(a) == IsGroup(b) && ConversationName(a) == ConversationName(b);
    public static string NormalizeTimeLabel(string value) => Regex.Replace(value.Trim(), @"\s+", "").Replace('：', ':');
    public static bool IsTimestamp(string value) => Regex.IsMatch(NormalizeTimeLabel(value), @"^(?:(?:今天|昨天|前天|星期[一二三四五六日天]|周[一二三四五六日天]|(?:\d{4}年)?\d{1,2}月\d{1,2}日|\d{4}[-/.]\d{1,2}[-/.]\d{1,2})?(?:上午|下午|晚上|凌晨|中午)?\d{1,2}:\d{2}(?::\d{2})?|(?:\d{4}年)?\d{1,2}月\d{1,2}日|今天|昨天|前天|星期[一二三四五六日天]|周[一二三四五六日天])$");
    public static List<ChatMessage> Parse(IEnumerable<OcrLine> source, double width)
    {
        var messages = new List<ChatMessage>();
        string? timeLabel = null;
        var directTime = false;
        foreach (var line in source.OrderBy(x => x.Y).ThenBy(x => x.X))
        {
            var text = NormalizeOcrText(line.Text);
            if (text.Length == 0) continue;
            if (line.SenderHint == null && IsTimestamp(text)) { timeLabel = NormalizeTimeLabel(text); directTime = true; continue; }
            // Capture geometry marks the sender. Centered labels and long image text are excluded.
            var right = line.X + line.Width;
            string? sender = line.SenderHint ?? (line.X < width * .40 ? "对方" : right > width * .78 ? "我" : null);
            if (sender == null) continue;
            if (!directTime && !line.StartsMessage && messages.Count > 0 && messages[^1].Sender == sender && line.Y - messages[^1].Y < Math.Max(25, line.Height * 1.55))
                messages[^1] = messages[^1] with { Text = messages[^1].Text + "\n" + text, Y = line.Y };
            else messages.Add(new(sender, text, line.Y, timeLabel, directTime));
            directTime = false;
        }
        return messages.TakeLast(30).ToList();
    }
    public static string Fingerprint(string title, IEnumerable<ChatMessage> messages, ChatPlatform platform = ChatPlatform.WeChat) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(platform + ":" + IsGroup(title) + ":" + ConversationName(title) + "\n" +
            string.Join("\n", messages.Select(x => x.Sender + ":" + x.Text + "@" + x.TimeLabel + ":" + x.TimeIsDirect)))));
    public static string Transcript(IEnumerable<ChatMessage> messages) => string.Join("\n", messages.Select(x => (x.TimeLabel == null ? "[时间未显示]" : x.TimeIsDirect ? "[" + x.TimeLabel + "]" : "[同一时间段：" + x.TimeLabel + "]") + " " + x.Sender + "：" + x.Text));
}

// Each invalidation supersedes all earlier requests, even if they return after cancellation.
public sealed class SessionGate
{
    public long Epoch { get; private set; }
    public string Title { get; private set; } = "";
    public ChatPlatform Platform { get; private set; }
    public void Reset(string title = "", ChatPlatform platform = ChatPlatform.WeChat) { Epoch++; Title = title; Platform = platform; }
    public bool IsCurrent(long epoch, string title, ChatPlatform platform = ChatPlatform.WeChat) =>
        Epoch == epoch && Platform == platform && ChatParser.SameConversation(Title, title);
}
