namespace SevenPi.ChatService.Models;

public sealed record EmployeeRecord(string EmployeeId, string DisplayName, string EmailAddress);

public sealed record ChatLoginRequest(string UserName, string Password);

public sealed record ChatLoginResponse(string AccessToken, DateTime ExpiresAtUtc, EmployeeRecord User);

public sealed record ChatUserDto(string EmployeeId, string DisplayName, string EmailAddress, bool IsOnline, string Presence = "offline");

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
    long LastReadMessageId,
    IReadOnlyList<string>? ParticipantIds = null);

public sealed record ChatMessageDto(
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
    DateTime? EditedAtUtc = null);

/// <summary>A message's text was changed by its sender.</summary>
public sealed record ChatMessageEditDto(string ConversationId, long MessageId, string Body, DateTime EditedAtUtc);

/// <summary>A file stored on disk under the attachment root and linked to one chat message.</summary>
public sealed record ChatAttachmentInfo(
    string AttachmentId,
    string ConversationId,
    string FileName,
    string ContentType,
    long SizeBytes,
    string StoragePath);

public sealed record MarkReadRequest(long LastMessageId);

/// <summary>An FCM registration token from the mobile app.</summary>
public sealed record PushDeviceRequest(string Token, string? Platform);

public sealed record ChatTypingDto(string ConversationId, string EmployeeId, string DisplayName);

/// <summary>"Get attention" buzz: pops the chat up on the recipients' screens.</summary>
public sealed record ChatBuzzDto(string ConversationId, string SenderEmployeeId, string SenderDisplayName, DateTimeOffset SentAtUtc);

/// <summary>How many recipients were online to receive a buzz, and how many were offline.</summary>
public sealed record ChatBuzzResultDto(int Delivered, int Offline);

public sealed record ChatReadReceiptDto(string ConversationId, string EmployeeId, string DisplayName, long LastReadMessageId);

public sealed record ChatDeliveryReceiptDto(string ConversationId, string EmployeeId, long LastDeliveredMessageId);

public sealed record SessionIdentity(string EmployeeId, string DisplayName, string EmailAddress);

public sealed record ChatSecret(int Version, string Database, string Username, string Host, int Port, string Password);

public sealed record EmployeeDatabaseSecret(int Version, string ConnectionString);
