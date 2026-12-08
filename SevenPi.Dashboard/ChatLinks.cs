using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;

namespace SevenPi.Dashboard;

/// <summary>A clickable part of a chat message: where it sits in the text and what it opens.</summary>
public readonly record struct ChatLink(int Start, int Length, string Target, bool IsPath);

/// <summary>
/// Finds web addresses and Windows paths (\\server\share\..., C:\...) in chat text.
/// Paths often contain spaces ("\\10.10.1.50\Projects\New folder"), so an unquoted path runs to
/// the end of the line, but stops after a file name ("...\quote.pdf please check") or where
/// another path or address starts. A path in quotes is taken exactly.
/// </summary>
public static class ChatLinkParser
{
    private static readonly Regex Candidate = new(
        @"""(?<qpath>(?:\\\\|[A-Za-z]:\\)[^""\r\n]+)""" +                               // "quoted path"
        @"|(?<url>\b(?:https?|ftp|file)://[^\s<>""]+)" +                                  // http://...
        @"|(?<www>\bwww\.[A-Za-z0-9-]+\.[^\s<>""]+)" +                                    // www.example.com
        @"|(?<path>(?:\\\\[^\\/\s:*?""<>|]+\\|(?<![\w\\/])[A-Za-z]:\\)[^\r\n<>""|*?]*)",  // \\server\... or C:\...
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FileNameEnd = new(@"\.[A-Za-z0-9]{1,5}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex NextLinkStart = new(@"^(?:\\\\|[A-Za-z]:\\|https?://|www\.)", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private const string TrailingPunctuation = ".,;:!?'";

    public static IReadOnlyList<ChatLink> Parse(string? text)
    {
        var links = new List<ChatLink>();
        if (string.IsNullOrEmpty(text) || (text.IndexOf('\\') < 0 && text.IndexOf("://", StringComparison.Ordinal) < 0 && text.IndexOf("www.", StringComparison.OrdinalIgnoreCase) < 0))
        {
            return links;
        }

        var position = 0;
        while (position < text.Length)
        {
            var match = Candidate.Match(text, position);
            if (!match.Success)
            {
                break;
            }

            ChatLink? link = null;
            if (match.Groups["qpath"].Success)
            {
                var group = match.Groups["qpath"];
                link = new ChatLink(group.Index, group.Length, group.Value, true);
            }
            else if (match.Groups["url"].Success || match.Groups["www"].Success)
            {
                var length = TrimEnd(text, match.Index, match.Length);
                var value = text.Substring(match.Index, length);
                var target = match.Groups["www"].Success ? "http://" + value : value;
                if (Uri.TryCreate(target, UriKind.Absolute, out _))
                {
                    link = new ChatLink(match.Index, length, target, false);
                }
            }
            else
            {
                var length = PathLength(text, match.Index, match.Length);
                if (length > 3)
                {
                    link = new ChatLink(match.Index, length, text.Substring(match.Index, length), true);
                }
            }

            if (link is { } found)
            {
                links.Add(found);
                position = found.Start + found.Length + (match.Groups["qpath"].Success ? 1 : 0);
            }
            else
            {
                position = match.Index + Math.Max(1, match.Length);
            }
        }

        return links;
    }

    private static int PathLength(string text, int start, int length)
    {
        // Stop at a space after a file name, or where another path/address begins.
        for (var i = start; i < start + length; i++)
        {
            if (!char.IsWhiteSpace(text[i]))
            {
                continue;
            }

            var before = text.Substring(start, i - start).TrimEnd();
            var lastSegment = before[(before.LastIndexOf('\\') + 1)..];
            var after = text.Substring(i, start + length - i).TrimStart();
            if (FileNameEnd.IsMatch(lastSegment) || NextLinkStart.IsMatch(after))
            {
                return TrimEnd(text, start, before.Length);
            }
        }

        return TrimEnd(text, start, length);
    }

    /// <summary>Drops trailing spaces and sentence punctuation; a ")" stays if the link opened one.</summary>
    private static int TrimEnd(string text, int start, int length)
    {
        while (length > 0)
        {
            var last = text[start + length - 1];
            if (char.IsWhiteSpace(last) || TrailingPunctuation.IndexOf(last) >= 0)
            {
                length--;
            }
            else if (last == ')' && text.Substring(start, length).Count(c => c == '(') < text.Substring(start, length).Count(c => c == ')'))
            {
                length--;
            }
            else
            {
                break;
            }
        }

        return length;
    }
}

/// <summary>Opens a link from a chat message in the browser or File Explorer.</summary>
public static class ChatLinkLauncher
{
    // Clicking a path must never run a program someone sent: these are shown in Explorer instead.
    private static readonly HashSet<string> RunnableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".scr", ".pif", ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh",
        ".msi", ".msp", ".msc", ".hta", ".cpl", ".jar", ".lnk", ".reg", ".dll", ".sys", ".inf", ".application", ".appref-ms",
        ".url", ".scf", ".settingcontent-ms", ".library-ms", ".appx", ".msix", ".appinstaller"
    };

    public static void Open(ChatLink link, Window? owner)
    {
        var target = link.Target;
        if (!link.IsPath && Uri.TryCreate(target, UriKind.Absolute, out var uri))
        {
            if (uri.IsFile)
            {
                target = uri.LocalPath;
            }
            else if (uri.Scheme is "http" or "https" or "ftp")
            {
                Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }, owner, target);
                return;
            }
            else
            {
                return;
            }
        }

        // Network paths can take a while to answer (or time out): check them off the UI thread.
        var dispatcher = owner?.Dispatcher ?? Application.Current?.Dispatcher;
        _ = Task.Run(() =>
        {
            var resolved = Resolve(target);
            dispatcher?.BeginInvoke(new Action(() =>
            {
                if (resolved == null)
                {
                    ShowInfo(owner, $"Could not open:\n{target}\n\nIt may have been moved or renamed, or you may not have access to it.");
                    return;
                }

                var (path, isFolder) = resolved.Value;
                if (isFolder)
                {
                    Start(new ProcessStartInfo("explorer.exe", Quote(path)) { UseShellExecute = true }, owner, path);
                }
                else if (RunnableExtensions.Contains(Path.GetExtension(path)))
                {
                    Start(new ProcessStartInfo("explorer.exe", "/select," + Quote(path)) { UseShellExecute = true }, owner, path);
                }
                else
                {
                    Start(new ProcessStartInfo(path) { UseShellExecute = true }, owner, path);
                }
            }));
        });
    }

    /// <summary>
    /// The path as written, or else the longest part of it before a space that exists
    /// (for "\\server\folder please check", the link covers the words after it too).
    /// </summary>
    private static (string Path, bool IsFolder)? Resolve(string target)
    {
        var candidate = target.Trim();
        if (candidate.Contains('"'))
        {
            return null;
        }

        while (candidate.Length > 3)
        {
            try
            {
                if (Directory.Exists(candidate))
                {
                    return (candidate, true);
                }

                if (File.Exists(candidate))
                {
                    return (candidate, false);
                }
            }
            catch
            {
                return null;
            }

            var space = candidate.LastIndexOf(' ');
            if (space <= 0)
            {
                break;
            }

            candidate = candidate[..space].TrimEnd();
        }

        return null;
    }

    private static string Quote(string path) => "\"" + path + "\"";

    private static void Start(ProcessStartInfo info, Window? owner, string shown)
    {
        try
        {
            Process.Start(info)?.Dispose();
        }
        catch (Exception ex)
        {
            ShowInfo(owner, $"Could not open:\n{shown}\n\n{ex.Message}");
        }
    }

    private static void ShowInfo(Window? owner, string text)
    {
        if (owner is { IsVisible: true })
        {
            MessageBox.Show(owner, text, "7Pi Chat", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            MessageBox.Show(text, "7Pi Chat", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
