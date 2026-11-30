using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using SevenPi.Dashboard.Models;
using SevenPi.Dashboard.Services;

namespace SevenPi.Dashboard;

public partial class ActiveWorkWindow : Window
{
    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr RegisterPowerSettingNotification(IntPtr recipient, ref Guid powerSettingGuid, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterPowerSettingNotification(IntPtr handle);

    private static readonly TimeSpan AutosaveInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan VisibilityInterval = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan IdlePauseDelay = TimeSpan.FromMinutes(5);
    private static readonly IntPtr HwndTopmost = new(-1);
    private static Guid ConsoleDisplayStateGuid = new("6FE69556-704A-47A0-8F24-C28D936FDA47");
    private const int SwShownoactivate = 4;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const int WmPowerbroadcast = 0x0218;
    private const int PbtPowerSettingChange = 0x8013;
    private const uint DeviceNotifyWindowHandle = 0x00000000;
    private const byte DisplayOff = 0;
    private const byte DisplayOn = 1;

    private readonly IWorkService _workService;
    private readonly CurrentWorkSession _session;
    private readonly DispatcherTimer _displayTimer;
    private readonly DispatcherTimer _autosaveTimer;
    private readonly DispatcherTimer _visibilityTimer;
    private TimeSpan _activeElapsed;
    private DateTime _activeSegmentStartedAt = DateTime.Now;
    private IntPtr _powerNotificationHandle;
    private HwndSource? _hwndSource;
    private bool _isPaused;
    private bool _isDisplayOff;
    private bool _allowClose;

    public ActiveWorkWindow(IWorkService workService, CurrentWorkSession session)
    {
        InitializeComponent();
        _workService = workService;
        _session = session;
        _activeElapsed = TimeSpan.FromHours(session.ExistingHours);

        ProjectText.Text = session.Project;
        ActivityText.Text = session.Activity;

        _displayTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _displayTimer.Tick += (_, _) =>
        {
            EvaluateIdleState();
            RefreshElapsed();
        };

        _autosaveTimer = new DispatcherTimer { Interval = AutosaveInterval };
        _autosaveTimer.Tick += (_, _) => SaveCurrentHours(true);

        _visibilityTimer = new DispatcherTimer { Interval = VisibilityInterval };
        _visibilityTimer.Tick += (_, _) => ShowTopMostWithoutFocus();

        Loaded += (_, _) => PositionBottomRight();
        SourceInitialized += ActiveWorkWindow_SourceInitialized;
        Closing += ActiveWorkWindow_Closing;
    }

    public event EventHandler? ChangeWorkRequested;

    public void StartQuietly()
    {
        RefreshElapsed();
        _displayTimer.Start();
        _autosaveTimer.Start();
        _visibilityTimer.Start();
        SaveCurrentHours(true);
    }

    public void ShowTopMostWithoutFocus()
    {
        if (!IsVisible)
        {
            Show();
        }

        PositionBottomRight();
        RefreshElapsed();
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero)
        {
            ShowWindow(handle, SwShownoactivate);
            SetWindowPos(handle, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
        }
    }

    public void SaveAndClose(bool keepLive)
    {
        SaveCurrentHours(keepLive);
        _allowClose = true;
        Close();
    }

    private void ActiveWorkWindow_SourceInitialized(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(handle);
        _hwndSource?.AddHook(WndProc);
        if (handle != IntPtr.Zero)
        {
            _powerNotificationHandle = RegisterPowerSettingNotification(handle, ref ConsoleDisplayStateGuid, DeviceNotifyWindowHandle);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmPowerbroadcast && wParam.ToInt32() == PbtPowerSettingChange)
        {
            var setting = Marshal.PtrToStructure<PowerBroadcastSetting>(lParam);
            if (setting.PowerSetting == ConsoleDisplayStateGuid)
            {
                if (setting.Data == DisplayOff)
                {
                    _isDisplayOff = true;
                    PauseTracking("Paused while monitor is off", DateTime.Now);
                }
                else if (setting.Data == DisplayOn)
                {
                    _isDisplayOff = false;
                    EvaluateIdleState();
                }
            }
        }

        return IntPtr.Zero;
    }

    private void EvaluateIdleState()
    {
        if (_isDisplayOff)
        {
            return;
        }

        var lastInputAt = GetLastInputTime();
        if (lastInputAt < _activeSegmentStartedAt)
        {
            // A newly created work session must not inherit a stale or
            // session-incompatible last-input value from Windows.
            lastInputAt = _activeSegmentStartedAt;
        }

        var idleDuration = DateTime.Now - lastInputAt;
        if (idleDuration >= IdlePauseDelay)
        {
            PauseTracking("Paused while idle", lastInputAt);
            return;
        }

        ResumeTracking();
    }

    private void PauseTracking(string reason, DateTime effectivePauseStart)
    {
        if (_isPaused)
        {
            IdleStatusText.Text = reason;
            return;
        }

        var pauseAt = effectivePauseStart < _activeSegmentStartedAt ? DateTime.Now : effectivePauseStart;
        if (pauseAt > DateTime.Now)
        {
            pauseAt = DateTime.Now;
        }

        _activeElapsed += pauseAt - _activeSegmentStartedAt;
        if (_activeElapsed < TimeSpan.Zero)
        {
            _activeElapsed = TimeSpan.Zero;
        }

        _isPaused = true;
        IdleStatusText.Text = reason;
        SaveCurrentHours(true);
    }

    private void ResumeTracking()
    {
        if (!_isPaused)
        {
            IdleStatusText.Text = string.Empty;
            return;
        }

        _activeSegmentStartedAt = DateTime.Now;
        _isPaused = false;
        IdleStatusText.Text = "Resumed " + DateTime.Now.ToString("HH:mm");
        SaveCurrentHours(true);
    }

    private void RefreshElapsed()
    {
        var elapsed = CurrentElapsed();
        ElapsedText.Text = $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
    }

    private double CurrentTotalHours()
    {
        return CurrentElapsed().TotalHours;
    }

    private TimeSpan CurrentElapsed()
    {
        return _isPaused ? _activeElapsed : _activeElapsed + (DateTime.Now - _activeSegmentStartedAt);
    }

    private void SaveCurrentHours(bool keepLive)
    {
        try
        {
            _workService.SaveWorkSession(_session, CurrentTotalHours(), keepLive);
            SavedText.Text = "Saved " + DateTime.Now.ToString("HH:mm");
        }
        catch (Exception ex)
        {
            SavedText.Text = "Save failed: " + ex.Message;
        }
    }

    private void PositionBottomRight()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Right - Width - 24;
        Top = area.Bottom - Height - 24;
    }

    private void Hide_Click(object sender, RoutedEventArgs e)
    {
        Hide();
    }

    private void SaveNow_Click(object sender, RoutedEventArgs e)
    {
        SaveCurrentHours(true);
    }

    private void ChangeWork_Click(object sender, RoutedEventArgs e)
    {
        SaveCurrentHours(false);
        Hide();
        ChangeWorkRequested?.Invoke(this, EventArgs.Empty);
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void ActiveWorkWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowClose)
        {
            _displayTimer.Stop();
            _autosaveTimer.Stop();
            _visibilityTimer.Stop();
            if (_powerNotificationHandle != IntPtr.Zero)
            {
                UnregisterPowerSettingNotification(_powerNotificationHandle);
                _powerNotificationHandle = IntPtr.Zero;
            }

            _hwndSource?.RemoveHook(WndProc);
            _hwndSource = null;
            return;
        }

        e.Cancel = true;
        Hide();
    }

    private static DateTime GetLastInputTime()
    {
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        if (!GetLastInputInfo(ref info) || info.Time == 0)
        {
            return DateTime.Now;
        }

        // GetLastInputInfo and Environment.TickCount both use the same wrapping
        // 32-bit Windows tick counter. Unsigned subtraction preserves the real
        // idle duration when that counter wraps after approximately 49.7 days.
        var currentTick = unchecked((uint)Environment.TickCount);
        var idleMilliseconds = unchecked(currentTick - info.Time);
        return DateTime.Now.AddMilliseconds(-idleMilliseconds);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerBroadcastSetting
    {
        public Guid PowerSetting;
        public uint DataLength;
        public byte Data;
    }
}
