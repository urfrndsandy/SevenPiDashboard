using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace SevenPi.Dashboard.Services;

public static class EmailSubjectReader
{
    private static readonly Regex EncodedWordPattern = new(@"=\?([^?]+)\?([bBqQ])\?([^?]*)\?=", RegexOptions.Compiled);

    public static string GetSubject(string filePath)
    {
        var fallback = Path.GetFileNameWithoutExtension(filePath);
        try
        {
            var subject = ReadHeader(filePath, "Subject");
            subject = DecodeMimeWords(subject).Trim();
            return string.IsNullOrWhiteSpace(subject) ? fallback : subject;
        }
        catch
        {
            return fallback;
        }
    }

    private static string ReadHeader(string filePath, string headerName)
    {
        using var stream = File.OpenRead(filePath);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var subject = new StringBuilder();
        var readingTargetHeader = false;

        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0)
            {
                break;
            }

            if (line.StartsWith(' ') || line.StartsWith('\t'))
            {
                if (readingTargetHeader)
                {
                    subject.Append(' ').Append(line.Trim());
                }

                continue;
            }

            if (readingTargetHeader)
            {
                break;
            }

            var separator = line.IndexOf(':');
            if (separator <= 0)
            {
                continue;
            }

            var name = line[..separator];
            readingTargetHeader = string.Equals(name, headerName, StringComparison.OrdinalIgnoreCase);
            if (readingTargetHeader)
            {
                subject.Append(line[(separator + 1)..].Trim());
            }
        }

        return subject.ToString();
    }

    private static string DecodeMimeWords(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        return EncodedWordPattern.Replace(value, match =>
        {
            var charset = match.Groups[1].Value;
            var encoding = match.Groups[2].Value;
            var encodedText = match.Groups[3].Value;

            try
            {
                var bytes = encoding.Equals("B", StringComparison.OrdinalIgnoreCase)
                    ? Convert.FromBase64String(encodedText)
                    : DecodeQuotedPrintableHeader(encodedText);
                return ResolveEncoding(charset).GetString(bytes);
            }
            catch
            {
                return match.Value;
            }
        });
    }

    private static byte[] DecodeQuotedPrintableHeader(string value)
    {
        var bytes = new List<byte>();
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '_')
            {
                bytes.Add((byte)' ');
                continue;
            }

            if (value[i] == '=' && i + 2 < value.Length && IsHex(value[i + 1]) && IsHex(value[i + 2]))
            {
                bytes.Add(Convert.ToByte(value.Substring(i + 1, 2), 16));
                i += 2;
                continue;
            }

            bytes.Add((byte)value[i]);
        }

        return bytes.ToArray();
    }

    private static Encoding ResolveEncoding(string charset)
    {
        try
        {
            return Encoding.GetEncoding(charset);
        }
        catch
        {
            return Encoding.UTF8;
        }
    }

    private static bool IsHex(char value) => value is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';
}
