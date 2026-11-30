using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace SevenPi.Dashboard;

/// <summary>
/// "Buzz": pulls a chat window in front of everything (including a full-screen RDP window),
/// shakes it, plays a buzz sound and flashes the taskbar button until the user looks at it.
/// </summary>
public static class ChatAttention
{
    private static readonly TimeSpan StayOnTopFor = TimeSpan.FromSeconds(8);
    private static byte[]? _buzzSound;
    private static DateTime _lastGrabUtc = DateTime.MinValue;

    public static void Grab(Window window)
    {
        if (!window.IsVisible)
        {
            window.Show();
        }

        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }

        // Topmost works even when Windows refuses to hand focus to a background app,
        // so the chat appears over whatever (or whichever remote session) the user is in.
        var wasTopmost = window.Topmost;
        window.Topmost = true;
        window.Activate();
        Flash(window);

        // Several buzzes in a row: one sound and shake is enough.
        var now = DateTime.UtcNow;
        if (now - _lastGrabUtc > TimeSpan.FromSeconds(2))
        {
            PlayBuzz();
            Shake(window);
        }

        _lastGrabUtc = now;

        if (!wasTopmost)
        {
            var timer = new DispatcherTimer { Interval = StayOnTopFor };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                window.Topmost = false;
            };
            timer.Start();
        }
    }

    private static void Shake(Window window)
    {
        if (window.WindowState != WindowState.Normal)
        {
            return;
        }

        var left = window.Left;
        var animation = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        double[] offsets = { -14, 14, -12, 12, -9, 9, -6, 6, -3, 3, 0 };
        for (var i = 0; i < offsets.Length; i++)
        {
            animation.KeyFrames.Add(new LinearDoubleKeyFrame(left + offsets[i], KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(45 * (i + 1)))));
        }

        animation.Completed += (_, _) =>
        {
            window.BeginAnimation(Window.LeftProperty, null);
            window.Left = left;
        };
        window.BeginAnimation(Window.LeftProperty, animation);
    }

    private static void PlayBuzz()
    {
        try
        {
            _buzzSound ??= CreateBuzzWave();
            var player = new SoundPlayer(new MemoryStream(_buzzSound));
            player.Play(); // asynchronous
        }
        catch
        {
            SystemSounds.Exclamation.Play();
        }
    }

    /// <summary>Three short "bzz" pulses, generated so it does not depend on the Windows sound scheme.</summary>
    private static byte[] CreateBuzzWave()
    {
        const int sampleRate = 22050;
        const double pulseSeconds = 0.13;
        const double gapSeconds = 0.07;
        const int pulses = 3;
        var samplesPerPulse = (int)(sampleRate * pulseSeconds);
        var samplesPerGap = (int)(sampleRate * gapSeconds);
        var totalSamples = pulses * (samplesPerPulse + samplesPerGap);

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8.ToArray());
        writer.Write(36 + totalSamples * 2);
        writer.Write("WAVE"u8.ToArray());
        writer.Write("fmt "u8.ToArray());
        writer.Write(16);
        writer.Write((short)1); // PCM
        writer.Write((short)1); // mono
        writer.Write(sampleRate);
        writer.Write(sampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8.ToArray());
        writer.Write(totalSamples * 2);

        for (var p = 0; p < pulses; p++)
        {
            for (var i = 0; i < samplesPerPulse; i++)
            {
                var t = (double)i / sampleRate;
                // A low buzzy tone (square-ish 180 Hz plus a 540 Hz overtone) with soft edges.
                var envelope = Math.Min(1.0, Math.Min(i, samplesPerPulse - i) / (sampleRate * 0.01));
                var square = Math.Sign(Math.Sin(2 * Math.PI * 180 * t)) * 0.55 + Math.Sin(2 * Math.PI * 540 * t) * 0.45;
                writer.Write((short)(square * envelope * 0.45 * short.MaxValue));
            }

            for (var i = 0; i < samplesPerGap; i++)
            {
                writer.Write((short)0);
            }
        }

        writer.Flush();
        return stream.ToArray();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint cbSize;
        public IntPtr hwnd;
        public uint dwFlags;
        public uint uCount;
        public uint dwTimeout;
    }

    private const uint FlashAll = 0x3;           // caption + taskbar button
    private const uint FlashUntilForeground = 0xC;

    [DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FlashInfo info);

    /// <summary>Flash the taskbar button until the user switches to the window (no sound, no focus change).</summary>
    public static void FlashTaskbar(Window window) => Flash(window);

    private static void Flash(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        var info = new FlashInfo
        {
            cbSize = (uint)Marshal.SizeOf<FlashInfo>(),
            hwnd = handle,
            dwFlags = FlashAll | FlashUntilForeground,
            uCount = uint.MaxValue,
            dwTimeout = 0
        };
        FlashWindowEx(ref info);
    }
}
