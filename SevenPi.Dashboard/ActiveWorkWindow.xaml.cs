using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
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
    private static readonly TimeSpan AutosaveInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan VisibilityInterval = TimeSpan.FromMinutes(15);
    private static readonly IntPtr HwndTopmost = new(-1);
    private const int SwShownoactivate = 4;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;

    private readonly IWorkService _workService;
    private readonly CurrentWorkSession _session;
    private readonly DispatcherTimer _displayTimer;
    private readonly DispatcherTimer _autosaveTimer;
    private readonly DispatcherTimer _visibilityTimer;
    private readonly DateTime _startedAt = DateTime.Now;
    private bool _allowClose;

    public ActiveWorkWindow(IWorkService workService, CurrentWorkSession session)
    {
        InitializeComponent();
        _workService = workService;
        _session = session;

        ProjectText.Text = session.Project;
        ActivityText.Text = session.Activity;

        _displayTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _displayTimer.Tick += (_, _) => RefreshElapsed();

        _autosaveTimer = new DispatcherTimer { Interval = AutosaveInterval };
        _autosaveTimer.Tick += (_, _) => SaveCurrentHours(true);

        _visibilityTimer = new DispatcherTimer { Interval = VisibilityInterval };
        _visibilityTimer.Tick += (_, _) => ShowTopMostWithoutFocus();

        Loaded += (_, _) => PositionBottomRight();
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

    private void RefreshElapsed()
    {
        var elapsed = TimeSpan.FromHours(_session.ExistingHours) + (DateTime.Now - _startedAt);
        ElapsedText.Text = $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
    }

    private double CurrentTotalHours()
    {
        var elapsed = TimeSpan.FromHours(_session.ExistingHours) + (DateTime.Now - _startedAt);
        return elapsed.TotalHours;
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
            return;
        }

        e.Cancel = true;
        Hide();
    }
}