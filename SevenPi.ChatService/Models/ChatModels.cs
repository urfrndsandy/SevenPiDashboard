namespace SevenPi.ChatService.Models;

public sealed record EmployeeRecord(string EmployeeId, string DisplayName, string EmailAddress);

public sealed record ChatLoginRequest(string UserName, string Password);

public sealed record ChatLoginResponse(string AccessToken, DateTime ExpiresAtUtc, EmployeeRecord User);

public sealed record ChatUserDto(string EmployeeId, string DisplayName, string EmailAddress, bool IsOnline);

public sealed record CreateConversationRequest(bool IsGroup, string? Title, IReadOnlyList<string> MemberEmployeeIds);

public sealed record ChatConversationDto(
    string Id,
    bool IsGroup,
    string Title,
    string Participants,
    string LastMessage,
    DateTime? LastMessageAtUtc,
    int UnreadCount,
    bool HasOnlineParticipant,
    long LastReadMessageId);

public sealed record ChatMessageDto(
    long Id,
    string ConversationId,
    string SenderEmployeeId,
    string SenderDisplayName,
    string Body,
    DateTime SentAtUtc,
    int ReadByCount,
    int DeliveredCount = 0,
    int RecipientCount = 0);

public sealed record MarkReadRequest(long LastMessageId);

public sealed record ChatTypingDto(string ConversationId, string EmployeeId, string DisplayName);

public sealed record ChatReadReceiptDto(string ConversationId, string EmployeeId, string DisplayName, long LastReadMessageId);

public sealed record ChatDeliveryReceiptDto(string ConversationId, string EmployeeId, long LastDeliveredMessageId);

public sealed record SessionIdentity(string EmployeeId, string DisplayName, string EmailAddress);

public sealed record ChatSecret(int Version, string Database, string Username, string Host, int Port, string Password);

public sealed record EmployeeDatabaseSecret(int Version, string ConnectionString);
