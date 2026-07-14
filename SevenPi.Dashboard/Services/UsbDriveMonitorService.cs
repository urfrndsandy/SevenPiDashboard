using System.Net;
using System.Net.Mail;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using SevenPi.Dashboard.Models;

namespace SevenPi.Dashboard.Services;

public sealed class UsbDriveChangedEventArgs(char driveLetter, TimeSpan? duration) : EventArgs
{
    public char DriveLetter { get; } = driveLetter;
    public TimeSpan? Duration { get; } = duration;
}

public sealed class UsbDriveMonitorService : IDisposable
{
    private const int WmDeviceChange = 0x0219;
    private const int DbtDeviceArrival = 0x8000;
    private const int DbtDeviceRemovalComplete = 0x8004;
    private const int DbtDevTypeVolume = 0x00000002;

    private readonly Dictionary<char, DateTime> _insertTimes = new();
    private HwndSource? _source;

    public event EventHandler<UsbDriveChangedEventArgs>? DriveArrived;
    public event EventHandler<UsbDriveChangedEventArgs>? DriveRemoved;

    public void Attach(Window window)
    {
        if (_source != null)
        {
            return;
        }

        var handle = new WindowInteropHelper(window).Handle;
        _source = HwndSource.FromHwnd(handle);
        _source?.AddHook(WndProc);
    }

    public void Dispose()
    {
        _source?.RemoveHook(WndProc);
        _source = null;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmDeviceChange || lParam == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        try
        {
            var volume = Marshal.PtrToStructure<DevBroadcastVolume>(lParam);
            if (volume.DeviceType != DbtDevTypeVolume)
            {
                return IntPtr.Zero;
            }

            foreach (var driveLetter in DriveMaskToLetters(volume.UnitMask))
            {
                if (wParam.ToInt32() == DbtDeviceArrival)
                {
                    _insertTimes[driveLetter] = DateTime.Now;
                    DriveArrived?.Invoke(this, new UsbDriveChangedEventArgs(driveLetter, null));
                }
                else if (wParam.ToInt32() == DbtDeviceRemovalComplete)
                {
                    TimeSpan? duration = _insertTimes.Remove(driveLetter, out var insertedAt) ? DateTime.Now - insertedAt : null;
                    DriveRemoved?.Invoke(this, new UsbDriveChangedEventArgs(driveLetter, duration));
                }
            }
        }
        catch
        {
            // Other device-change messages can use different payloads. Ignore those quietly.
        }

        return IntPtr.Zero;
    }

    private static IEnumerable<char> DriveMaskToLetters(int mask)
    {
        const string drives = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        for (var index = 0; index < drives.Length; index++)
        {
            if ((mask & (1 << index)) != 0)
            {
                yield return drives[index];
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DevBroadcastVolume
    {
        public int Size;
        public int DeviceType;
        public int Reserved;
        public int UnitMask;
    }
}

public sealed class UsbDriveAlertService(DatabaseSettings settings)
{
    public void Send(AuthenticatedUser user, UsbDriveChangedEventArgs change, bool inserted)
    {
        if (!IsConfigured())
        {
            return;
        }

        using var client = new SmtpClient(settings.UsbAlertSmtpHost, settings.UsbAlertSmtpPort)
        {
            EnableSsl = settings.UsbAlertEnableSsl,
            Credentials = new NetworkCredential(settings.UsbAlertSenderEmail, settings.UsbAlertSenderPassword)
        };

        foreach (var recipient in settings.UsbAlertRecipients)
        {
            using var message = BuildMessage(user, change, inserted, recipient, settings.UsbAlertSenderEmail);
            client.Send(message);
        }
    }

    private bool IsConfigured()
    {
        return !string.IsNullOrWhiteSpace(settings.UsbAlertSmtpHost)
            && !string.IsNullOrWhiteSpace(settings.UsbAlertSenderEmail)
            && !string.IsNullOrWhiteSpace(settings.UsbAlertSenderPassword)
            && settings.UsbAlertRecipients.Count > 0;
    }

    private static MailMessage BuildMessage(AuthenticatedUser user, UsbDriveChangedEventArgs change, bool inserted, string recipient, string senderEmail)
    {
        var subject = inserted ? "New USB detected" : user.DisplayName + " Removed USB";
        var action = inserted ? "inserted" : "removed";
        var duration = change.Duration == null ? string.Empty : "<p>Connected for: " + WebUtility.HtmlEncode(change.Duration.Value.ToString()) + "</p>";
        var body = $"<html><body><h3>Hello</h3><p>{WebUtility.HtmlEncode(user.DisplayName)} ({WebUtility.HtmlEncode(user.EmailAddress)}) {action} drive {change.DriveLetter}:.</p>{duration}<p>Thanks</p></body></html>";

        return new MailMessage
        {
            From = new MailAddress(senderEmail, "7Pi USB Monitor"),
            Subject = subject,
            Body = body,
            IsBodyHtml = true
        }.WithRecipient(recipient);
    }
}

internal static class MailMessageExtensions
{
    public static MailMessage WithRecipient(this MailMessage message, string recipient)
    {
        message.To.Add(recipient);
        return message;
    }
}