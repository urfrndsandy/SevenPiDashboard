using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Windows.Forms;

namespace SevenPi.TimerDiagnostics
{
    public sealed class DiagnosticForm : Form
    {
        private const int WmPowerBroadcast = 0x0218;
        private const int PbtPowerSettingChange = 0x8013;
        private const uint DeviceNotifyWindowHandle = 0;

        // Current physical console monitor state.
        private Guid _consoleDisplayStateGuid = new Guid("6FE69556-704A-47A0-8F24-C28D936FDA47");

        // Display state for the interactive session containing this application.
        private Guid _sessionDisplayStatusGuid = new Guid("2B84C20E-AD23-4DDF-93DB-05FFBD7EFCA5");

        private readonly Timer _sampleTimer = new Timer { Interval = 1000 };
        private readonly Stopwatch _workStopwatch = Stopwatch.StartNew();
        private readonly string _logDirectory;
        private readonly string _logPath;
        private readonly Label _timerValue = CreateValueLabel(28);
        private readonly Label _heartbeatValue = CreateValueLabel();
        private readonly Label _inputValue = CreateValueLabel();
        private readonly Label _idleValue = CreateValueLabel();
        private readonly Label _legacyIdleValue = CreateValueLabel();
        private readonly Label _consoleDisplayValue = CreateValueLabel();
        private readonly Label _sessionDisplayValue = CreateValueLabel();
        private readonly Label _sessionValue = CreateValueLabel();
        private readonly Label _logValue = CreateValueLabel();
        private readonly RichTextBox _eventsBox = new RichTextBox();

        private IntPtr _consoleNotificationHandle;
        private IntPtr _sessionNotificationHandle;
        private DateTime _lastSampleAt = DateTime.Now;
        private string _consoleDisplayState = "No event received";
        private string _sessionDisplayState = "No event received";
        private bool _sessionLocked;
        private int _sampleNumber;

        public DiagnosticForm()
        {
            Text = "7Pi Timer Diagnostics (.NET Framework 4.8)";
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(920, 690);
            Size = new Size(1040, 760);
            Font = new Font("Segoe UI", 9F);

            _logDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SevenPi",
                "TimerDiagnostics");
            Directory.CreateDirectory(_logDirectory);
            _logPath = Path.Combine(_logDirectory, "timer-diagnostics-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log");

            BuildInterface();

            _sampleTimer.Tick += SampleTimer_Tick;
            SystemEvents.SessionSwitch += SystemEvents_SessionSwitch;
            Shown += (_, __) =>
            {
                LogEnvironment();
                TakeSample("START");
                _sampleTimer.Start();
            };
            FormClosed += DiagnosticForm_FormClosed;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            RegisterPowerNotifications();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WmPowerBroadcast && m.WParam.ToInt32() == PbtPowerSettingChange && m.LParam != IntPtr.Zero)
            {
                var header = Marshal.PtrToStructure<PowerBroadcastSettingHeader>(m.LParam);
                var stateValue = header.DataLength >= 4
                    ? Marshal.ReadInt32(m.LParam, Marshal.SizeOf(typeof(PowerBroadcastSettingHeader)))
                    : Marshal.ReadByte(m.LParam, Marshal.SizeOf(typeof(PowerBroadcastSettingHeader)));
                var stateText = DisplayStateName(stateValue) + " (" + stateValue + ")";

                if (header.PowerSetting == _consoleDisplayStateGuid)
                {
                    _consoleDisplayState = stateText;
                    Log("POWER console-display=" + stateText);
                }
                else if (header.PowerSetting == _sessionDisplayStatusGuid)
                {
                    _sessionDisplayState = stateText;
                    Log("POWER session-display=" + stateText);
                }

                UpdateDisplayLabels();
            }

            base.WndProc(ref m);
        }

        private void BuildInterface()
        {
            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(18),
                ColumnCount = 1,
                RowCount = 4
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(root);

            var title = new Label
            {
                AutoSize = true,
                Text = "7Pi active-work timer diagnostics",
                Font = new Font("Segoe UI", 20F, FontStyle.Bold),
                Margin = new Padding(0, 0, 0, 4)
            };
            root.Controls.Add(title, 0, 0);

            var subtitle = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(960, 0),
                Text = "Leave this running for at least 10 minutes. Work normally, lock/unlock once if practical, and note whether Console and Session display states disagree.",
                ForeColor = Color.DimGray,
                Margin = new Padding(0, 0, 0, 14)
            };
            root.Controls.Add(subtitle, 0, 1);

            var content = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Horizontal,
                SplitterDistance = 330
            };
            root.Controls.Add(content, 0, 2);

            var status = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 9,
                CellBorderStyle = TableLayoutPanelCellBorderStyle.Single
            };
            status.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230));
            status.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (var i = 0; i < 9; i++)
            {
                status.RowStyles.Add(new RowStyle(SizeType.Percent, 11.11F));
            }

            AddStatusRow(status, 0, "Independent work timer", _timerValue);
            AddStatusRow(status, 1, "UI heartbeat", _heartbeatValue);
            AddStatusRow(status, 2, "GetLastInputInfo", _inputValue);
            AddStatusRow(status, 3, "Corrected idle duration", _idleValue);
            AddStatusRow(status, 4, "Legacy dashboard calculation", _legacyIdleValue);
            AddStatusRow(status, 5, "Console display state", _consoleDisplayValue);
            AddStatusRow(status, 6, "Session display state", _sessionDisplayValue);
            AddStatusRow(status, 7, "Windows session", _sessionValue);
            AddStatusRow(status, 8, "Log file", _logValue);
            content.Panel1.Controls.Add(status);

            _eventsBox.Dock = DockStyle.Fill;
            _eventsBox.ReadOnly = true;
            _eventsBox.BackColor = Color.FromArgb(17, 24, 39);
            _eventsBox.ForeColor = Color.Gainsboro;
            _eventsBox.Font = new Font("Consolas", 9F);
            _eventsBox.WordWrap = false;
            content.Panel2.Controls.Add(_eventsBox);

            var buttons = new FlowLayoutPanel
            {
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                Margin = new Padding(0, 12, 0, 0)
            };
            var resetButton = new Button { Text = "Reset work timer", AutoSize = true, Padding = new Padding(10, 4, 10, 4) };
            resetButton.Click += (_, __) =>
            {
                _workStopwatch.Restart();
                Log("ACTION work-timer-reset");
            };
            var snapshotButton = new Button { Text = "Write snapshot", AutoSize = true, Padding = new Padding(10, 4, 10, 4) };
            snapshotButton.Click += (_, __) => TakeSample("MANUAL");
            var folderButton = new Button { Text = "Open log folder", AutoSize = true, Padding = new Padding(10, 4, 10, 4) };
            folderButton.Click += (_, __) => Process.Start("explorer.exe", _logDirectory);
            buttons.Controls.Add(resetButton);
            buttons.Controls.Add(snapshotButton);
            buttons.Controls.Add(folderButton);
            root.Controls.Add(buttons, 0, 3);

            _logValue.Text = _logPath;
        }

        private void SampleTimer_Tick(object sender, EventArgs e)
        {
            TakeSample("TICK");
        }

        private void TakeSample(string source)
        {
            var now = DateTime.Now;
            var heartbeatGap = now - _lastSampleAt;
            _lastSampleAt = now;
            _sampleNumber++;

            var inputOk = TryReadLastInput(out var lastInputTick, out var correctedIdleMs, out var legacyIdleMs);
            _timerValue.Text = FormatElapsed(_workStopwatch.Elapsed);
            _heartbeatValue.Text = heartbeatGap.TotalMilliseconds.ToString("0") + " ms" +
                                   (heartbeatGap.TotalMilliseconds > 2500 ? "  <-- UI DELAY" : string.Empty);
            _heartbeatValue.ForeColor = heartbeatGap.TotalMilliseconds > 2500 ? Color.Firebrick : Color.DarkGreen;
            _inputValue.Text = inputOk
                ? "OK; raw tick=" + lastInputTick + "; current tick=" + unchecked((uint)Environment.TickCount)
                : "FAILED; Win32 error=" + Marshal.GetLastWin32Error();
            _idleValue.Text = inputOk ? FormatMilliseconds(correctedIdleMs) : "Unavailable";
            _legacyIdleValue.Text = inputOk ? FormatSignedMilliseconds(legacyIdleMs) : "Unavailable";
            _legacyIdleValue.ForeColor = legacyIdleMs > 300000 ? Color.Firebrick : Color.DarkGreen;
            UpdateDisplayLabels();

            var snapshot = new StringBuilder()
                .Append(source)
                .Append(" sample=").Append(_sampleNumber)
                .Append(" heartbeatMs=").Append(heartbeatGap.TotalMilliseconds.ToString("0"))
                .Append(" stopwatchMs=").Append(_workStopwatch.ElapsedMilliseconds)
                .Append(" inputOk=").Append(inputOk)
                .Append(" lastInputTick=").Append(lastInputTick)
                .Append(" currentTick=").Append(unchecked((uint)Environment.TickCount))
                .Append(" correctedIdleMs=").Append(correctedIdleMs)
                .Append(" legacyIdleMs=").Append(legacyIdleMs)
                .Append(" consoleDisplay=").Append(_consoleDisplayState)
                .Append(" sessionDisplay=").Append(_sessionDisplayState)
                .Append(" locked=").Append(_sessionLocked)
                .ToString();
            Log(snapshot);
        }

        private void UpdateDisplayLabels()
        {
            _consoleDisplayValue.Text = _consoleDisplayState;
            _sessionDisplayValue.Text = _sessionDisplayState;
            _consoleDisplayValue.ForeColor = StateColor(_consoleDisplayState);
            _sessionDisplayValue.ForeColor = StateColor(_sessionDisplayState);
            _sessionValue.Text = "ID=" + Process.GetCurrentProcess().SessionId +
                                 "; remote=" + SystemInformation.TerminalServerSession +
                                 "; locked=" + _sessionLocked +
                                 "; user=" + WindowsIdentity.GetCurrent().Name;
        }

        private void RegisterPowerNotifications()
        {
            _consoleNotificationHandle = RegisterPowerSettingNotification(Handle, ref _consoleDisplayStateGuid, DeviceNotifyWindowHandle);
            var consoleError = _consoleNotificationHandle == IntPtr.Zero ? Marshal.GetLastWin32Error() : 0;
            _sessionNotificationHandle = RegisterPowerSettingNotification(Handle, ref _sessionDisplayStatusGuid, DeviceNotifyWindowHandle);
            var sessionError = _sessionNotificationHandle == IntPtr.Zero ? Marshal.GetLastWin32Error() : 0;
            Log("REGISTER console=" + (_consoleNotificationHandle != IntPtr.Zero) + " error=" + consoleError +
                " session=" + (_sessionNotificationHandle != IntPtr.Zero) + " error=" + sessionError);
        }

        private void SystemEvents_SessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            _sessionLocked = e.Reason == SessionSwitchReason.SessionLock
                ? true
                : e.Reason == SessionSwitchReason.SessionUnlock
                    ? false
                    : _sessionLocked;
            Log("SESSION switch=" + e.Reason + " sessionId=" + Process.GetCurrentProcess().SessionId);
            UpdateDisplayLabels();
        }

        private void LogEnvironment()
        {
            Log("ENV machine=" + Environment.MachineName +
                " user=" + WindowsIdentity.GetCurrent().Name +
                " os=" + Environment.OSVersion +
                " clr=" + Environment.Version +
                " 64bitOS=" + Environment.Is64BitOperatingSystem +
                " 64bitProcess=" + Environment.Is64BitProcess +
                " sessionId=" + Process.GetCurrentProcess().SessionId +
                " remote=" + SystemInformation.TerminalServerSession +
                " uptimeMs=" + GetTickCount64() +
                " screens=" + Screen.AllScreens.Length +
                " power=" + SystemInformation.PowerStatus.PowerLineStatus);

            foreach (var screen in Screen.AllScreens)
            {
                Log("SCREEN name=" + screen.DeviceName + " primary=" + screen.Primary +
                    " bounds=" + screen.Bounds + " workingArea=" + screen.WorkingArea);
            }
        }

        private void Log(string message)
        {
            var line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " | " + message;
            try
            {
                File.AppendAllText(_logPath, line + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // Keep the on-screen diagnostic alive even if logging is blocked.
            }

            if (!IsDisposed && IsHandleCreated)
            {
                _eventsBox.AppendText(line + Environment.NewLine);
                if (_eventsBox.Lines.Length > 500)
                {
                    var lines = _eventsBox.Lines;
                    var kept = new string[350];
                    Array.Copy(lines, lines.Length - kept.Length, kept, 0, kept.Length);
                    _eventsBox.Lines = kept;
                    _eventsBox.SelectionStart = _eventsBox.TextLength;
                }
                _eventsBox.ScrollToCaret();
            }
        }

        private void DiagnosticForm_FormClosed(object sender, FormClosedEventArgs e)
        {
            _sampleTimer.Stop();
            SystemEvents.SessionSwitch -= SystemEvents_SessionSwitch;
            if (_consoleNotificationHandle != IntPtr.Zero)
            {
                UnregisterPowerSettingNotification(_consoleNotificationHandle);
            }
            if (_sessionNotificationHandle != IntPtr.Zero)
            {
                UnregisterPowerSettingNotification(_sessionNotificationHandle);
            }
            Log("STOP elapsedMs=" + _workStopwatch.ElapsedMilliseconds);
        }

        private static bool TryReadLastInput(out uint lastInputTick, out uint correctedIdleMs, out long legacyIdleMs)
        {
            var info = new LastInputInfo { Size = (uint)Marshal.SizeOf(typeof(LastInputInfo)) };
            var ok = GetLastInputInfo(ref info);
            lastInputTick = info.Time;
            correctedIdleMs = ok ? unchecked((uint)Environment.TickCount - info.Time) : 0;
            legacyIdleMs = ok ? unchecked((long)GetTickCount64() - info.Time) : 0;
            return ok;
        }

        private static string DisplayStateName(int value)
        {
            switch (value)
            {
                case 0: return "OFF";
                case 1: return "ON";
                case 2: return "DIMMED";
                default: return "UNKNOWN";
            }
        }

        private static Color StateColor(string state)
        {
            return state.StartsWith("ON", StringComparison.OrdinalIgnoreCase)
                ? Color.DarkGreen
                : state.StartsWith("No event", StringComparison.OrdinalIgnoreCase)
                    ? Color.DarkOrange
                    : Color.Firebrick;
        }

        private static string FormatElapsed(TimeSpan value)
        {
            return ((int)value.TotalHours).ToString("00") + ":" + value.Minutes.ToString("00") + ":" + value.Seconds.ToString("00");
        }

        private static string FormatMilliseconds(uint value)
        {
            return TimeSpan.FromMilliseconds(value).ToString(@"hh\:mm\:ss\.fff") + " (" + value + " ms)";
        }

        private static string FormatSignedMilliseconds(long value)
        {
            return value + " ms";
        }

        private static Label CreateValueLabel(float fontSize = 10F)
        {
            return new Label
            {
                AutoSize = true,
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", fontSize, fontSize >= 20 ? FontStyle.Bold : FontStyle.Regular),
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(8, 4, 8, 4)
            };
        }

        private static void AddStatusRow(TableLayoutPanel panel, int row, string name, Label value)
        {
            panel.Controls.Add(new Label
            {
                Text = name,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Segoe UI", 9F, FontStyle.Bold),
                Padding = new Padding(8, 4, 8, 4)
            }, 0, row);
            panel.Controls.Add(value, 1, row);
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetLastInputInfo(ref LastInputInfo info);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr RegisterPowerSettingNotification(IntPtr recipient, ref Guid powerSettingGuid, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterPowerSettingNotification(IntPtr handle);

        [DllImport("kernel32.dll")]
        private static extern ulong GetTickCount64();

        [StructLayout(LayoutKind.Sequential)]
        private struct LastInputInfo
        {
            public uint Size;
            public uint Time;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PowerBroadcastSettingHeader
        {
            public Guid PowerSetting;
            public uint DataLength;
        }
    }
}
