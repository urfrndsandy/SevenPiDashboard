using System.Diagnostics;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MsgReader.Mime;
using OutlookMessage = MsgReader.Outlook.Storage.Message;
using OutlookRecipientType = MsgReader.Outlook.RecipientType;
using OutlookAttachment = MsgReader.Outlook.Storage.Attachment;

namespace SevenPi.Dashboard;

public partial class EmailViewerWindow : Window
{
    private static readonly Regex CidReference = new(
        @"cid:(?<cid>[^\s\""'<>\)]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly string _filePath;
    private readonly string _attachmentTempFolder;

    public EmailViewerWindow(string filePath)
    {
        InitializeComponent();
        _filePath = filePath;
        _attachmentTempFolder = Path.Combine(Path.GetTempPath(), "7PIEmailAttachments", Path.GetFileNameWithoutExtension(filePath) + "_" + Guid.NewGuid().ToString("N"));
        FilePathText.Text = filePath;
        LoadEmail();
    }

    public static void Show(Window owner, string filePath)
    {
        new EmailViewerWindow(filePath) { Owner = owner }.ShowDialog();
    }

    private void LoadEmail()
    {
        try
        {
            if (!File.Exists(_filePath))
            {
                ShowError("Email file was not found.");
                return;
            }

            var extension = Path.GetExtension(_filePath).ToLowerInvariant();
            if (extension == ".msg")
            {
                LoadMsg();
                return;
            }

            LoadEml();
        }
        catch (Exception ex)
        {
            ShowError("Could not read email: " + ex.Message);
        }
    }

    private void LoadEml()
    {
        var message = Message.Load(new FileInfo(_filePath));
        var headers = message.Headers;
        var subject = headers?.Subject ?? Path.GetFileNameWithoutExtension(_filePath);
        SubjectText.Text = subject;
        Title = subject;
        FromText.Text = headers?.From?.ToString() ?? string.Empty;
        ToText.Text = JoinAddresses(headers?.To);
        CcText.Text = JoinAddresses(headers?.Cc);
        SentText.Text = SafeEmlSentText(headers);

        var textBody = message.TextBody?.GetBodyAsText() ?? string.Empty;
        var htmlBody = message.HtmlBody?.GetBodyAsText() ?? string.Empty;
        SetBody(htmlBody, textBody, GetEmlInlineResources(message.MessagePart));

        AttachmentList.ItemsSource = (message.Attachments == null ? Enumerable.Empty<MessagePart>() : message.Attachments)
            .Select((part, index) => AttachmentItem.FromEml(part, index, SaveEmlAttachment))
            .ToList();
    }

    private static string SafeEmlSentText(MsgReader.Mime.Header.MessageHeader? headers)
    {
        if (headers == null)
        {
            return string.Empty;
        }

        try
        {
            var sent = headers.DateSent;
            return sent == DateTime.MinValue ? headers.Date ?? string.Empty : sent.ToString("dd MMM yyyy HH:mm");
        }
        catch
        {
            return headers.Date ?? string.Empty;
        }
    }

    private void LoadMsg()
    {
        using var message = new OutlookMessage(_filePath);
        SubjectText.Text = string.IsNullOrWhiteSpace(message.Subject) ? Path.GetFileNameWithoutExtension(_filePath) : message.Subject;
        Title = SubjectText.Text;
        FromText.Text = message.Sender?.DisplayName ?? message.Sender?.Email ?? string.Empty;
        ToText.Text = message.GetEmailRecipients(OutlookRecipientType.To, false, false) ?? string.Empty;
        CcText.Text = message.GetEmailRecipients(OutlookRecipientType.Cc, false, false) ?? string.Empty;
        SentText.Text = message.SentOn?.ToLocalTime().ToString("dd MMM yyyy HH:mm") ?? string.Empty;
        SetBody(message.BodyHtml ?? string.Empty, message.BodyText ?? string.Empty, GetMsgInlineResources(message));

        AttachmentList.ItemsSource = message.Attachments
            .OfType<OutlookAttachment>()
            .Select((attachment, index) => AttachmentItem.FromMsg(attachment, index, SaveMsgAttachment))
            .ToList();
    }

    private string SaveEmlAttachment(MessagePart part, string fileName)
    {
        var outputPath = BuildAttachmentPath(fileName);
        part.Save(new FileInfo(outputPath));
        return outputPath;
    }

    private string SaveMsgAttachment(OutlookAttachment attachment, string fileName)
    {
        var outputPath = BuildAttachmentPath(fileName);
        File.WriteAllBytes(outputPath, attachment.Data ?? Array.Empty<byte>());
        return outputPath;
    }

    private string BuildAttachmentPath(string fileName)
    {
        Directory.CreateDirectory(_attachmentTempFolder);
        var safeName = string.Join("_", fileName.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries)).Trim();
        if (string.IsNullOrWhiteSpace(safeName))
        {
            safeName = "attachment.bin";
        }

        var outputPath = Path.Combine(_attachmentTempFolder, safeName);
        if (!File.Exists(outputPath))
        {
            return outputPath;
        }

        var name = Path.GetFileNameWithoutExtension(safeName);
        var extension = Path.GetExtension(safeName);
        for (var i = 2; ; i++)
        {
            outputPath = Path.Combine(_attachmentTempFolder, $"{name} ({i}){extension}");
            if (!File.Exists(outputPath))
            {
                return outputPath;
            }
        }
    }

    private void OpenSelectedAttachment()
    {
        if (AttachmentList.SelectedItem is not AttachmentItem attachment)
        {
            return;
        }

        try
        {
            var path = attachment.SaveToTempFile();
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Could not open attachment: " + ex.Message, "Attachment", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void SetBody(string htmlBody, string textBody, IReadOnlyDictionary<string, InlineResource>? inlineResources = null)
    {
        if (!string.IsNullOrWhiteSpace(htmlBody))
        {
            BodyModeText.Text = "HTML";
            BodyTextBox.Text = string.IsNullOrWhiteSpace(textBody) ? HtmlToPlainText(htmlBody) : textBody;
            HtmlBrowser.NavigateToString(WrapHtml(ResolveEmbeddedImages(htmlBody, inlineResources)));
            return;
        }

        BodyModeText.Text = "Text";
        BodyTextBox.Text = textBody;
        HtmlBrowser.NavigateToString(WrapHtml("<pre>" + WebUtility.HtmlEncode(textBody) + "</pre>"));
    }

    private static IReadOnlyDictionary<string, InlineResource> GetEmlInlineResources(MessagePart? root)
    {
        var resources = new Dictionary<string, InlineResource>(StringComparer.OrdinalIgnoreCase);
        AddEmlInlineResources(root, resources);
        return resources;
    }

    private static void AddEmlInlineResources(MessagePart? part, IDictionary<string, InlineResource> resources)
    {
        if (part == null)
        {
            return;
        }

        var contentId = NormalizeContentId(part.ContentId);
        if (!string.IsNullOrWhiteSpace(contentId) && part.Body is { Length: > 0 } && !resources.ContainsKey(contentId))
        {
            resources[contentId] = new InlineResource(part.ContentType?.MediaType, part.Body);
        }

        foreach (var child in part.MessageParts ?? Enumerable.Empty<MessagePart>())
        {
            AddEmlInlineResources(child, resources);
        }
    }

    private static IReadOnlyDictionary<string, InlineResource> GetMsgInlineResources(OutlookMessage message)
    {
        var resources = new Dictionary<string, InlineResource>(StringComparer.OrdinalIgnoreCase);
        foreach (var attachment in message.Attachments.OfType<OutlookAttachment>())
        {
            var contentId = NormalizeContentId(attachment.ContentId);
            if (!string.IsNullOrWhiteSpace(contentId) && attachment.Data is { Length: > 0 } && !resources.ContainsKey(contentId))
            {
                resources[contentId] = new InlineResource(attachment.MimeType, attachment.Data);
            }
        }

        return resources;
    }

    private static string ResolveEmbeddedImages(string htmlBody, IReadOnlyDictionary<string, InlineResource>? resources)
    {
        if (resources == null || resources.Count == 0)
        {
            return htmlBody;
        }

        return CidReference.Replace(htmlBody, match =>
        {
            var contentId = NormalizeContentId(match.Groups["cid"].Value);
            if (!resources.TryGetValue(contentId, out var resource))
            {
                return match.Value;
            }

            return $"data:{resource.MediaType};base64,{Convert.ToBase64String(resource.Data)}";
        });
    }

    private static string NormalizeContentId(string? value)
    {
        var normalized = (value ?? string.Empty).Trim().Trim('<', '>');
        try
        {
            return Uri.UnescapeDataString(normalized);
        }
        catch (UriFormatException)
        {
            return normalized;
        }
    }

    private void ShowError(string message)
    {
        SubjectText.Text = "Could not open email";
        BodyModeText.Text = "Error";
        BodyTextBox.Text = message;
        HtmlBrowser.NavigateToString(WrapHtml("<p>" + WebUtility.HtmlEncode(message) + "</p>"));
    }

    private static string JoinAddresses(IEnumerable<object>? addresses)
    {
        if (addresses == null)
        {
            return string.Empty;
        }

        return string.Join("; ", addresses.Select(address => address.ToString()).Where(value => !string.IsNullOrWhiteSpace(value)));
    }

    private static string WrapHtml(string body)
    {
        return """
<!doctype html>
<html>
<head>
<meta http-equiv="X-UA-Compatible" content="IE=edge" />
<style>
body { font-family: Segoe UI, Arial, sans-serif; font-size: 14px; color: #101828; margin: 16px; line-height: 1.45; }
img { max-width: 100%; height: auto; }
table { max-width: 100%; }
pre { white-space: pre-wrap; font-family: Consolas, monospace; }
</style>
</head>
<body>
""" + body + """
</body>
</html>
""";
    }

    private static string HtmlToPlainText(string html)
    {
        var withoutTags = System.Text.RegularExpressions.Regex.Replace(html, "<[^>]+>", " ");
        return WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(withoutTags, "\\s+", " ")).Trim();
    }

    private sealed record InlineResource(string? ContentType, byte[] Data)
    {
        public string MediaType { get; } = string.IsNullOrWhiteSpace(ContentType) ? "application/octet-stream" : ContentType;
    }

    private void AttachmentList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        OpenSelectedAttachment();
    }

    private void OpenAttachment_Click(object sender, RoutedEventArgs e)
    {
        OpenSelectedAttachment();
    }

    private void OpenOriginal_Click(object sender, RoutedEventArgs e)
    {
        if (File.Exists(_filePath))
        {
            Process.Start(new ProcessStartInfo(_filePath) { UseShellExecute = true });
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private sealed class AttachmentItem
    {
        private readonly Func<string> _saveToTempFile;

        private AttachmentItem(string fileName, Func<string> saveToTempFile)
        {
            FileName = fileName;
            FileType = BuildFileType(fileName);
            Icon = ShellFileIconProvider.GetSmallIcon(fileName);
            _saveToTempFile = saveToTempFile;
        }

        public string FileName { get; }
        public string FileType { get; }
        public ImageSource? Icon { get; }

        public string SaveToTempFile() => _saveToTempFile();

        public static AttachmentItem FromEml(MessagePart part, int index, Func<MessagePart, string, string> save)
        {
            var fileName = string.IsNullOrWhiteSpace(part.FileName) ? $"attachment-{index + 1}.bin" : part.FileName;
            return new AttachmentItem(fileName, () => save(part, fileName));
        }

        public static AttachmentItem FromMsg(OutlookAttachment attachment, int index, Func<OutlookAttachment, string, string> save)
        {
            var fileName = string.IsNullOrWhiteSpace(attachment.FileName) ? $"attachment-{index + 1}.bin" : attachment.FileName;
            return new AttachmentItem(fileName, () => save(attachment, fileName));
        }

        private static string BuildFileType(string fileName)
        {
            var extension = Path.GetExtension(fileName).TrimStart('.').ToUpperInvariant();
            return string.IsNullOrWhiteSpace(extension) ? "File" : extension + " file";
        }

    }
    private static class ShellFileIconProvider
    {
        private const uint ShgfiIcon = 0x000000100;
        private const uint ShgfiSmallIcon = 0x000000001;
        private const uint ShgfiUseFileAttributes = 0x000000010;
        private const uint FileAttributeNormal = 0x00000080;

        public static ImageSource? GetSmallIcon(string fileName)
        {
            var extension = Path.GetExtension(fileName);
            var lookupName = string.IsNullOrWhiteSpace(extension) ? fileName : "file" + extension;
            var shfi = new ShFileInfo();
            var result = SHGetFileInfo(
                lookupName,
                FileAttributeNormal,
                ref shfi,
                (uint)Marshal.SizeOf<ShFileInfo>(),
                ShgfiIcon | ShgfiSmallIcon | ShgfiUseFileAttributes);

            if (result == IntPtr.Zero || shfi.hIcon == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                var source = Imaging.CreateBitmapSourceFromHIcon(shfi.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(16, 16));
                source.Freeze();
                return source;
            }
            finally
            {
                DestroyIcon(shfi.hIcon);
            }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref ShFileInfo psfi, uint cbFileInfo, uint uFlags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ShFileInfo
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
            public string szTypeName;
        }
    }
}
