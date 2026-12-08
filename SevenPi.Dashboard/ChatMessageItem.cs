using System.Windows.Media;

namespace SevenPi.Dashboard;

public sealed record ChatMessageItem(
    long Id,
    string SenderEmployeeId,
    string SenderDisplayName,
    string Body,
    string SentAtText,
    bool IsMine,
    int ReadByCount,
    int DeliveredCount = 0,
    int RecipientCount = 0,
    string? AttachmentId = null,
    string? AttachmentName = null,
    long AttachmentSize = 0,
    string? AttachmentContentType = null,
    bool ShowSender = false,
    ImageSource? Thumbnail = null,
    bool IsSystem = false,
    DateTime? EditedAtUtc = null)
{
    public bool IsEdited => EditedAtUtc.HasValue;
    public string EditedText => EditedAtUtc.HasValue ? "Edited " + EditedAtUtc.Value.ToLocalTime().ToString("dd MMM HH:mm") : string.Empty;

    /// <summary>My own stored message with text (captions included) can be corrected.</summary>
    public bool CanEdit => IsMine && !IsSystem && Id > 0 && HasBody;

    /// <summary>A local notice (e.g. "Aldrin requested your attention"), not a stored message.</summary>
    public static ChatMessageItem Notice(string text) =>
        new(0, string.Empty, string.Empty, text, DateTime.Now.ToString("HH:mm"), false, 0, IsSystem: true);

    public bool HasBody => !string.IsNullOrEmpty(Body);
    public bool HasAttachment => !string.IsNullOrEmpty(AttachmentId);
    public bool IsImage => HasAttachment && ChatFileTypes.IsPreviewableImage(AttachmentContentType);
    public bool IsFile => HasAttachment && !IsImage;
    public bool IsThumbnailLoading => IsImage && Thumbnail == null;
    public string AttachmentSizeText => ChatFileTypes.FormatSize(AttachmentSize);
    public string AttachmentIcon => ChatFileTypes.IconFor(AttachmentName);

    // WhatsApp-style ticks on my own messages:
    //   one grey tick  = saved on the server (sent)
    //   two grey ticks = reached every recipient's dashboard (delivered)
    //   two blue ticks = every recipient has read it
    private int Recipients => Math.Max(1, RecipientCount);
    private int Delivered => Math.Max(DeliveredCount, ReadByCount);

    public bool IsRead => IsMine && ReadByCount >= Recipients;
    public bool IsDelivered => IsMine && Delivered >= Recipients;

    public string TickText => !IsMine ? string.Empty : IsDelivered || IsRead ? "\u2713\u2713" : "\u2713";

    public string ReadStatusText
    {
        get
        {
            if (!IsMine)
            {
                return string.Empty;
            }

            if (IsRead)
            {
                return Recipients == 1 ? "Read" : "Read by everyone";
            }

            if (IsDelivered)
            {
                return ReadByCount > 0 ? $"Delivered to everyone, read by {ReadByCount} of {Recipients}" : "Delivered";
            }

            return Recipients == 1 || Delivered == 0 ? "Sent" : $"Sent, delivered to {Delivered} of {Recipients}";
        }
    }
}


/// <summary>Small helpers shared by the chat window for file names, sizes and types.</summary>
public static class ChatFileTypes
{
    public const long MaxAttachmentBytes = 25L * 1024 * 1024;

    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".gif"] = "image/gif",
        [".bmp"] = "image/bmp", [".tif"] = "image/tiff", [".tiff"] = "image/tiff", [".webp"] = "image/webp",
        [".pdf"] = "application/pdf", [".txt"] = "text/plain", [".csv"] = "text/csv",
        [".doc"] = "application/msword", [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".xls"] = "application/vnd.ms-excel", [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".ppt"] = "application/vnd.ms-powerpoint", [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        [".zip"] = "application/zip", [".7z"] = "application/x-7z-compressed", [".msg"] = "application/vnd.ms-outlook",
        [".eml"] = "message/rfc822", [".dwg"] = "image/vnd.dwg", [".dxf"] = "image/vnd.dxf", [".step"] = "application/step",
        [".stp"] = "application/step", [".igs"] = "model/iges", [".iges"] = "model/iges", [".stl"] = "model/stl"
    };

    // Formats WPF can decode for an inline preview.
    private static readonly HashSet<string> PreviewableImages = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/png", "image/jpeg", "image/gif", "image/bmp", "image/tiff"
    };

    public static string ContentTypeFor(string fileName) =>
        ContentTypes.TryGetValue(System.IO.Path.GetExtension(fileName), out var type) ? type : "application/octet-stream";

    public static bool IsPreviewableImage(string? contentType) => contentType != null && PreviewableImages.Contains(contentType);

    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024.0):0.#} MB"
    };

    public static string IconFor(string? fileName) => System.IO.Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant() switch
    {
        ".pdf" => "\U0001F4D5",
        ".xls" or ".xlsx" or ".csv" => "\U0001F4CA",
        ".zip" or ".7z" or ".rar" => "\U0001F5DC",
        ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".tif" or ".tiff" => "\U0001F5BC",
        _ => "\U0001F4C4"
    };
}

/// <summary>A file or screenshot waiting in the composer until the user presses Send.</summary>
public sealed class PendingAttachment
{
    public required string FileName { get; init; }
    public required string ContentType { get; init; }
    public required long Size { get; init; }
    public string? FilePath { get; init; }
    public byte[]? Content { get; init; }
    public ImageSource? Preview { get; init; }
    public bool HasPreview => Preview != null;
    public string SizeText => ChatFileTypes.FormatSize(Size);
    public string Icon => ChatFileTypes.IconFor(FileName);

    public byte[] ReadContent() => Content ?? System.IO.File.ReadAllBytes(FilePath!);
}
