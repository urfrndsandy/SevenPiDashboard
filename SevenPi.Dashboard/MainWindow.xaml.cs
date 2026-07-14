using System.ComponentModel;
using System.Drawing;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using SevenPi.Dashboard.Models;
using SevenPi.Dashboard.Services;
using SevenPi.Dashboard.ViewModels;
using Forms = System.Windows.Forms;

namespace SevenPi.Dashboard;

public partial class MainWindow : Window
{
    private static readonly TimeSpan ActivityReminderDelay = TimeSpan.FromMinutes(10);

    private readonly MainViewModel _viewModel;
    private readonly LoginPreferenceService _loginPreferenceService;
    private readonly IWorkService _workService;
    private readonly IProjectEmailService _projectEmailService;
    private readonly IProjectManagementService _projectManagementService;
    private readonly IProgressReportTrackingService _progressReportTrackingService;
    private readonly IEndOfDayService _endOfDayService;
    private readonly IReportsService _reportsService;
    private readonly UsbDriveMonitorService _usbDriveMonitor;
    private readonly UsbDriveAlertService _usbDriveAlertService;
    private readonly DashboardUpdateService _updateService;
    private readonly DispatcherTimer _activityReminderTimer;
    private readonly DispatcherTimer _updateCheckTimer;
    private readonly Forms.NotifyIcon _notifyIcon;
    private ActiveWorkWindow? _activeWorkWindow;
    private DashboardToastWindow? _toastWindow;
    private bool _allowExit;
    private bool _updateInProgress;
    private bool _endOfDayReminderShown;
    private bool _hasActiveWorkSession;
    private bool _trayNoticeShown;

    public MainWindow()
    {
        InitializeComponent();
        var settings = new DatabaseSettings();
        var connections = new DbConnectionFactory(settings);
        _loginPreferenceService = new LoginPreferenceService();
        _workService = new MySqlWorkService(connections);
        _projectEmailService = new ProjectEmailService(connections, settings);
        _projectManagementService = new MySqlProjectManagementService(connections);
        _progressReportTrackingService = new MySqlProgressReportTrackingService(connections);
        _endOfDayService = new MySqlEndOfDayService(connections);
        _reportsService = new MySqlReportsService(connections);
        _usbDriveMonitor = new UsbDriveMonitorService();
        _usbDriveAlertService = new UsbDriveAlertService(settings);
        _updateService = new DashboardUpdateService(settings);
        _usbDriveMonitor.DriveArrived += UsbDriveMonitor_DriveArrived;
        _usbDriveMonitor.DriveRemoved += UsbDriveMonitor_DriveRemoved;
        _viewModel = new MainViewModel(
            new DatabaseAuthenticationService(connections),
            new MySqlDashboardSummaryService(connections, settings, _progressReportTrackingService),
            new InMemoryMessageTransport());
        DataContext = _viewModel;

        _activityReminderTimer = new DispatcherTimer { Interval = ActivityReminderDelay };
        _activityReminderTimer.Tick += ActivityReminderTimer_Tick;
        _updateCheckTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(settings.UpdateCheckMinutes) };
        _updateCheckTimer.Tick += UpdateCheckTimer_Tick;
        _notifyIcon = CreateNotifyIcon();

        SourceInitialized += MainWindow_SourceInitialized;
        StateChanged += MainWindow_StateChanged;
        Closing += MainWindow_Closing;
        Closed += MainWindow_Closed;
        SystemEvents.SessionEnding += SystemEvents_SessionEnding;

        LoadRememberedLogin();
        _updateCheckTimer.Start();
        Loaded += async (_, _) => await CheckForUpdatesAsync();
    }

    private void LoadRememberedLogin()
    {
        var preference = _loginPreferenceService.Load();
        RememberLoginCheckBox.IsChecked = preference.RememberMe;
        UserNameBox.Text = preference.EmailAddress;
        PasswordBox.Password = preference.Password;
    }

    private void Login_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Login(UserNameBox.Text, PasswordBox.Password))
        {
            _loginPreferenceService.Save(RememberLoginCheckBox.IsChecked == true, UserNameBox.Text.Trim(), PasswordBox.Password);
            if (RememberLoginCheckBox.IsChecked != true)
            {
                PasswordBox.Clear();
            }

            BeginActivityReminder();
            ShowToast("You are logged in", "Choose Start Work now, or I will remind you in 10 minutes.", ToastTone.Success, "Start Work", StartWork);
            return;
        }

        System.Windows.MessageBox.Show(_viewModel.StatusMessage, "7Pi Dashboard Login", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        _usbDriveMonitor.Attach(this);
    }

    private void UsbDriveMonitor_DriveArrived(object? sender, UsbDriveChangedEventArgs e)
    {
        if (_viewModel.CurrentUser == null)
        {
            return;
        }

        var body = $"Drive {e.DriveLetter}: inserted by {_viewModel.CurrentUser.DisplayName}.";
        _viewModel.SendMessage("USB drive inserted", body);
        ShowToast("USB drive detected", body, ToastTone.Warning);
        SendUsbAlertAsync(e, inserted: true);
    }

    private void UsbDriveMonitor_DriveRemoved(object? sender, UsbDriveChangedEventArgs e)
    {
        if (_viewModel.CurrentUser == null)
        {
            return;
        }

        var durationText = e.Duration == null ? string.Empty : " Used for " + FormatDuration(e.Duration.Value) + ".";
        var body = $"Drive {e.DriveLetter}: removed by {_viewModel.CurrentUser.DisplayName}.{durationText}";
        _viewModel.SendMessage("USB drive removed", body);
        ShowToast("USB drive removed", body, ToastTone.Warning);
        SendUsbAlertAsync(e, inserted: false);
    }

    private void SendUsbAlertAsync(UsbDriveChangedEventArgs e, bool inserted)
    {
        var user = _viewModel.CurrentUser;
        if (user == null)
        {
            return;
        }

        _ = Task.Run(() => _usbDriveAlertService.Send(user, e, inserted));
    }

    private static string FormatDuration(TimeSpan duration)
    {
        return duration.TotalHours >= 1
            ? duration.ToString(@"h\:mm\:ss")
            : duration.ToString(@"m\:ss");
    }
    private void Logout_Click(object sender, RoutedEventArgs e)
    {
        if (RememberLoginCheckBox.IsChecked != true)
        {
            UserNameBox.Clear();
            PasswordBox.Clear();
        }

        CloseActiveWorkWindow(false);
        _hasActiveWorkSession = false;
        _activityReminderTimer.Stop();
        _viewModel.Logout();
        ShowMainWindow();
    }

    private void StartWork_Click(object sender, RoutedEventArgs e)
    {
        StartWork();
    }

    private void OpenShipmentCalendar_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.CurrentUser == null)
        {
            return;
        }

        ShowMainWindow();
        new ShipmentCalendarWindow(_workService, _viewModel.CurrentUser) { Owner = this }.ShowDialog();
    }

    private void OpenProjectEmails_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.CurrentUser == null)
        {
            return;
        }

        ShowMainWindow();
        new ProjectEmailWindow(_projectEmailService, _viewModel.CurrentUser) { Owner = this }.ShowDialog();
    }

    private void OpenProjectManagement_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.CurrentUser == null)
        {
            return;
        }

        ShowMainWindow();
        new ProjectManagementWindow(_projectManagementService) { Owner = this }.ShowDialog();
    }


    private void OpenEndOfDay_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.CurrentUser == null)
        {
            return;
        }

        ShowMainWindow();
        new EndOfDayWindow(_endOfDayService, _viewModel.CurrentUser) { Owner = this }.ShowDialog();
    }

    private void OpenReports_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.CurrentUser == null)
        {
            return;
        }

        ShowMainWindow();
        new ReportsWindow(_reportsService) { Owner = this }.ShowDialog();
    }

    private void MetricCard_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || _viewModel.CurrentUser == null || _viewModel.Summary == null || sender is not FrameworkElement element || element.DataContext is not DashboardMetric metric)
        {
            return;
        }

        if (!string.Equals(metric.Label, "Progress reports", StringComparison.OrdinalIgnoreCase) || _viewModel.Summary.ProgressReports.Count == 0)
        {
            return;
        }

        ShowMainWindow();
        var window = new ProgressReportsWindow(_progressReportTrackingService, _viewModel.CurrentUser, _viewModel.Summary.ProgressReports, () => _viewModel.RefreshCurrentSummary()) { Owner = this };
        window.ShowDialog();
    }
    private void ProgressReportSent_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.CurrentUser == null || sender is not System.Windows.Controls.Button button || button.Tag is not ProgressReportReminder reminder)
        {
            return;
        }

        try
        {
            _progressReportTrackingService.MarkSent(_viewModel.CurrentUser.EmployeeId, reminder.ProjectId, reminder.ReportDate, _viewModel.CurrentUser.DisplayName);
            _viewModel.RefreshCurrentSummary();
            ShowToast("Progress report marked sent", reminder.ProjectName + " will not show again for this report date.", ToastTone.Success);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(ex.Message, "Progress report", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
    private void SendMessage_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.SendMessage("Manual message", "This is a local test message from the new desktop shell.");
    }

    private void MinimizeToTray_Click(object sender, RoutedEventArgs e)
    {
        HideToTray(true);
    }

    private void ExitApplication_Click(object sender, RoutedEventArgs e)
    {
        ExitApplication();
    }

    private void StartWork()
    {
        if (_viewModel.CurrentUser == null)
        {
            ShowMainWindow();
            return;
        }

        ShowMainWindow();
        var window = new WorkSelectionWindow(_workService, _viewModel.CurrentUser) { Owner = this };
        if (window.ShowDialog() == true && window.StartedSession != null)
        {
            var session = window.StartedSession;
            StartActiveWorkWindow(session);
            _hasActiveWorkSession = true;
            _activityReminderTimer.Stop();
            _viewModel.SendMessage("Work started", session.Project + " - " + session.Activity + " is now live.");
            ShowToast("Work started", session.Project + " - " + session.Activity + " is tracking in the background.", ToastTone.Work, "Show Timer", ShowActiveWorkWindow);
        }
        else
        {
            BeginActivityReminder();
        }
    }

    private void BeginActivityReminder()
    {
        _activityReminderTimer.Stop();
        if (_viewModel.CurrentUser != null && !_hasActiveWorkSession)
        {
            _activityReminderTimer.Start();
        }
    }

    private void ActivityReminderTimer_Tick(object? sender, EventArgs e)
    {
        _activityReminderTimer.Stop();
        if (_viewModel.CurrentUser == null || _hasActiveWorkSession)
        {
            return;
        }

        ShowToast("Select your work", "Please choose your allotted work so your timesheet can start correctly.", ToastTone.Warning, "Start Work", StartWork);
        StartWork();
    }

    private async void UpdateCheckTimer_Tick(object? sender, EventArgs e)
    {
        await CheckForUpdatesAsync();
    }

    private async Task CheckForUpdatesAsync()
    {
        if (_updateInProgress)
        {
            return;
        }

        try
        {
            var update = await Task.Run(_updateService.CheckForUpdate);
            if (update.IsAvailable)
            {
                BeginApplicationUpdate(update);
            }
        }
        catch
        {
            // Update checks should stay quiet when the server path is unavailable.
        }
    }

    private void BeginApplicationUpdate(UpdateCheckResult update)
    {
        if (_updateInProgress)
        {
            return;
        }

        try
        {
            _updateInProgress = true;
            _updateCheckTimer.Stop();
            _activityReminderTimer.Stop();
            ShowToast("Updating 7Pi Dashboard", $"Installing version {update.ServerVersion} and restarting.", ToastTone.Success);
            CloseActiveWorkWindow(true);
            _hasActiveWorkSession = false;
            _updateService.LaunchUpdater(update);
            _allowExit = true;
            CloseToast();
            _notifyIcon.Visible = false;
            Close();
            System.Windows.Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            _updateInProgress = false;
            _updateCheckTimer.Start();
            System.Windows.MessageBox.Show("The update could not be started: " + ex.Message, "7Pi Dashboard Update", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
    private Forms.NotifyIcon CreateNotifyIcon()
    {
        var notifyIcon = new Forms.NotifyIcon
        {
            Text = "7Pi Dashboard",
            Icon = LoadTrayIcon(),
            Visible = true,
            ContextMenuStrip = new Forms.ContextMenuStrip()
        };

        notifyIcon.ContextMenuStrip.Items.Add("Open Dashboard", null, (_, _) => Dispatcher.Invoke(ShowMainWindow));
        notifyIcon.ContextMenuStrip.Items.Add("Start Work", null, (_, _) => Dispatcher.Invoke(StartWork));
        notifyIcon.ContextMenuStrip.Items.Add("Show Active Work", null, (_, _) => Dispatcher.Invoke(ShowActiveWorkWindow));
        notifyIcon.ContextMenuStrip.Items.Add("Minimize to Tray", null, (_, _) => Dispatcher.Invoke(() => HideToTray(true)));
        notifyIcon.ContextMenuStrip.Items.Add(new Forms.ToolStripSeparator());
        notifyIcon.ContextMenuStrip.Items.Add("Exit", null, (_, _) => Dispatcher.Invoke(ExitApplication));
        notifyIcon.DoubleClick += (_, _) => Dispatcher.Invoke(ShowMainWindow);

        return notifyIcon;
    }

    private void StartActiveWorkWindow(CurrentWorkSession session)
    {
        CloseActiveWorkWindow(false);
        _activeWorkWindow = new ActiveWorkWindow(_workService, session);
        _activeWorkWindow.ChangeWorkRequested += ActiveWorkWindow_ChangeWorkRequested;
        _activeWorkWindow.StartQuietly();
    }

    private void ShowActiveWorkWindow()
    {
        if (_activeWorkWindow == null)
        {
            ShowToast("No active work", "Start work first to open the active timer.", ToastTone.Warning, "Start Work", StartWork);
            return;
        }

        _activeWorkWindow.ShowTopMostWithoutFocus();
    }

    private void CloseActiveWorkWindow(bool keepLive)
    {
        if (_activeWorkWindow == null)
        {
            return;
        }

        _activeWorkWindow.ChangeWorkRequested -= ActiveWorkWindow_ChangeWorkRequested;
        _activeWorkWindow.SaveAndClose(keepLive);
        _activeWorkWindow = null;
    }

    private void ActiveWorkWindow_ChangeWorkRequested(object? sender, EventArgs e)
    {
        CloseActiveWorkWindow(false);
        _hasActiveWorkSession = false;
        StartWork();
    }

    private static System.Drawing.Icon LoadTrayIcon()
    {
        var iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "app.ico");
        if (System.IO.File.Exists(iconPath))
        {
            return new System.Drawing.Icon(iconPath);
        }

        return System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? string.Empty) ?? SystemIcons.Application;
    }

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized && _viewModel.CurrentUser != null)
        {
            HideToTray(true);
        }
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowExit || _viewModel.CurrentUser == null)
        {
            return;
        }

        e.Cancel = true;
        HideToTray(true);
    }

    private void SystemEvents_SessionEnding(object sender, SessionEndingEventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            if (_viewModel.CurrentUser == null)
            {
                return;
            }

            _allowExit = true;
            _activityReminderTimer.Stop();
            _updateCheckTimer.Stop();
            CloseActiveWorkWindow(false);
            ShowEndOfDayReminderIfNeeded();
        });
    }

    private void ShowEndOfDayReminderIfNeeded()
    {
        if (_endOfDayReminderShown || _viewModel.CurrentUser == null)
        {
            return;
        }

        _endOfDayReminderShown = true;
        try
        {
            var pendingTasks = _endOfDayService.LoadTasks(_viewModel.CurrentUser.EmployeeId);
            if (pendingTasks.Count == 0)
            {
                return;
            }

            ShowMainWindow();
            System.Windows.MessageBox.Show(
                "Please review your pending end-of-day tasks before leaving.",
                "End of Day Reminder",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            new EndOfDayWindow(_endOfDayService, _viewModel.CurrentUser) { Owner = this }.ShowDialog();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show("Could not load end-of-day tasks: " + ex.Message, "End of Day Reminder", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        _activityReminderTimer.Stop();
        _updateCheckTimer.Stop();
        CloseActiveWorkWindow(false);
        CloseToast();
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _usbDriveMonitor.Dispose();
        SystemEvents.SessionEnding -= SystemEvents_SessionEnding;
    }

    private void HideToTray(bool showNotice)
    {
        if (_viewModel.CurrentUser == null)
        {
            WindowState = WindowState.Minimized;
            return;
        }

        Hide();
        if (showNotice && !_trayNoticeShown)
        {
            ShowToast("Still running", "Use the tray icon to open the dashboard or start work.", ToastTone.Default, "Open", ShowMainWindow);
            _trayNoticeShown = true;
        }
    }

    private void ShowMainWindow()
    {
        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        Focus();
    }

    private void ShowToast(string title, string message, ToastTone tone = ToastTone.Default, string actionText = "Open", Action? action = null)
    {
        CloseToast();
        _toastWindow = new DashboardToastWindow(title, message, actionText, action, tone);
        _toastWindow.Closed += (_, _) => _toastWindow = null;
        _toastWindow.Show();
        _toastWindow.StartAutoClose();
    }

    private void CloseToast()
    {
        _toastWindow?.Dismiss();
        _toastWindow = null;
    }

    private void ExitApplication()
    {
        _allowExit = true;
        _activityReminderTimer.Stop();
        _updateCheckTimer.Stop();
        CloseActiveWorkWindow(false);
        ShowEndOfDayReminderIfNeeded();
        CloseToast();
        _notifyIcon.Visible = false;
        Close();
        System.Windows.Application.Current.Shutdown();
    }
}














