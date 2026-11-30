namespace SevenPi.Dashboard.Models;

public sealed record ChatLoginResponse(string AccessToken, DateTime ExpiresAtUtc, ChatUser User);

public sealed record ChatUser(
    string EmployeeId,
    string DisplayName,
    string EmailAddress,
    bool IsOnline,
    IReadOnlyList<string>? ContactGroups = null)
{
    public string PresenceText => IsOnline ? "Online" : "Offline";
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
    long LastReadMessageId)
{
    public bool HasUnread => UnreadCount > 0;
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
    string? AttachmentContentType = null)
{
    public string PreviewText => Body.Length > 0 ? Body : "\U0001F4CE " + (AttachmentName ?? "Attachment");

    public string SentAtText => SentAtUtc.ToLocalTime().ToString("HH:mm");
}

public sealed record ChatTyping(string ConversationId, string EmployeeId, string DisplayName);

public sealed record ChatReadReceipt(string ConversationId, string EmployeeId, string DisplayName, long LastReadMessageId);

public sealed record ChatDeliveryReceipt(string ConversationId, string EmployeeId, long LastDeliveredMessageId);

public sealed record ChatBuzz(string ConversationId, string SenderEmployeeId, string SenderDisplayName, DateTimeOffset SentAtUtc);

public sealed record ChatBuzzResult(int Delivered, int Offline);

public sealed record CreateChatConversation(bool IsGroup, string? Title, IReadOnlyList<string> MemberEmployeeIds);

public sealed record ChatCreatedConversation(string ConversationId);
