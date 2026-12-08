namespace SevenPi.Dashboard.Models;

public sealed record ChatLoginResponse(string AccessToken, DateTime ExpiresAtUtc, ChatUser User);

/// <summary>Spark-style presence: at the desk, idle / locked, or not signed in.</summary>
public enum ChatPresence
{
    Offline,
    Away,
    Online
}

public static class ChatPresenceText
{
    public static ChatPresence Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "online" => ChatPresence.Online,
        "away" => ChatPresence.Away,
        _ => ChatPresence.Offline
    };

    public static string Describe(ChatPresence presence) => presence switch
    {
        ChatPresence.Online => "Online",
        ChatPresence.Away => "Away",
        _ => "Offline"
    };
}

public sealed record ChatUser(
    string EmployeeId,
    string DisplayName,
    string EmailAddress,
    bool IsOnline,
    IReadOnlyList<string>? ContactGroups = null,
    ChatPresence Presence = ChatPresence.Offline)
{
    public string PresenceText => ChatPresenceText.Describe(Presence);
    public IReadOnlyList<string> GroupNames => ContactGroups ?? Array.Empty<string>();
}

public sealed record ChatContactGroup(string GroupName, IReadOnlyList<ChatUser> Users)
{
    public const string Ungrouped = "Not in any group";

    /// <summary>Open/closed state of the group's expander (two-way bound).</summary>
    public bool IsExpanded { get; set; } = true;

    public string OnlineSummary => $"({Users.Count(user => user.IsOnline)} online)";
}

public sealed record ChatConversation(
    string Id,
    bool IsGroup,
    string Title,
    string Participants,
    string LastMessage,
    DateTime? LastMessageAtUtc,
    int UnreadCount,
    bool HasOnlineParticipant,
    long LastReadMessageId,
    IReadOnlyList<string>? ParticipantIds = null,
    ChatPresence Presence = ChatPresence.Offline)
{
    public bool HasUnread => UnreadCount > 0;
    public string PresenceText => ChatPresenceText.Describe(Presence);
}

public sealed record ChatMessage(
    long Id,
    string ConversationId,
    string SenderEmployeeId,
    string SenderDisplayName,
    string Body,
    DateTime SentAtUtc,
    int ReadByCount,
    int DeliveredCount = 0,
    int RecipientCount = 0,
    string? AttachmentId = null,
    string? AttachmentName = null,
    long AttachmentSize = 0,
    string? AttachmentContentType = null,
    DateTime? EditedAtUtc = null)
{
    public string PreviewText => Body.Length > 0 ? Body : "\U0001F4CE " + (AttachmentName ?? "Attachment");

    public string SentAtText => SentAtUtc.ToLocalTime().ToString("HH:mm");
}

public sealed record ChatMessageEdit(string ConversationId, long MessageId, string Body, DateTime EditedAtUtc);

public sealed record ChatTyping(string ConversationId, string EmployeeId, string DisplayName);

public sealed record ChatReadReceipt(string ConversationId, string EmployeeId, string DisplayName, long LastReadMessageId);

public sealed record ChatDeliveryReceipt(string ConversationId, string EmployeeId, long LastDeliveredMessageId);

public sealed record ChatBuzz(string ConversationId, string SenderEmployeeId, string SenderDisplayName, DateTimeOffset SentAtUtc);

public sealed record ChatBuzzResult(int Delivered, int Offline);

public sealed record CreateChatConversation(bool IsGroup, string? Title, IReadOnlyList<string> MemberEmployeeIds);

public sealed record ChatCreatedConversation(string ConversationId);
