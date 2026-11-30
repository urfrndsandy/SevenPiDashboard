using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace SevenPi.Dashboard;

public partial class DashboardToastWindow : Window
{
    private static readonly IntPtr HwndTopmost = new(-1);
    private const int SwShownoactivate = 4;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;

    private readonly DispatcherTimer _closeTimer = new() { Interval = TimeSpan.FromSeconds(7) };
    private readonly Action? _primaryAction;
    private bool _allowClose;

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    public DashboardToastWindow(string title, string message, string actionText, Action? primaryAction, ToastTone tone, bool clickAnywhere = false)
    {
        InitializeComponent();
        _primaryAction = primaryAction;
        TitleText.Text = title;
        MessageText.Text = message;
        PrimaryButton.Content = actionText;
        // clickAnywhere: the whole notification is the action (chat messages), so no button.
        PrimaryButton.Visibility = primaryAction == null || clickAnywhere ? Visibility.Collapsed : Visibility.Visible;
        if (clickAnywhere && primaryAction != null)
        {
            RootBorder.Cursor = System.Windows.Input.Cursors.Hand;
            RootBorder.MouseLeftButtonUp += (_, _) => RunPrimaryAction();
            ToolTip = "Click to open";
        }
        ApplyTone(tone);
        _closeTimer.Tick += (_, _) => CloseToast();
        Loaded += (_, _) => ShowWithoutFocus();
        Closing += Toast_Closing;
    }

    public void Dismiss()
    {
        CloseToast();
    }

    public void StartAutoClose()
    {
        _closeTimer.Stop();
        _closeTimer.Start();
    }

    private void ApplyTone(ToastTone tone)
    {
        var color = tone switch
        {
            ToastTone.Warning => Color.FromRgb(245, 158, 11),
            ToastTone.Success => Color.FromRgb(15, 118, 110),
            ToastTone.Work => Color.FromRgb(37, 99, 235),
            _ => Color.FromRgb(15, 118, 110)
        };
        AccentBar.Background = new SolidColorBrush(color);
        IconText.Foreground = new SolidColorBrush(color);
        IconText.Text = tone switch
        {
            ToastTone.Warning => "!",
            ToastTone.Work => ">",
            _ => "7"
        };
    }

    private void ShowWithoutFocus()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Right - Width - 24;
        Top = area.Bottom - Height - 24;
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero)
        {
            ShowWindow(handle, SwShownoactivate);
            SetWindowPos(handle, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
        }
    }

    private void PrimaryButton_Click(object sender, RoutedEventArgs e)
    {
        RunPrimaryAction();
    }

    private void RunPrimaryAction()
    {
        CloseToast();
        _primaryAction?.Invoke();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        CloseToast();
    }

    private void CloseToast()
    {
        _allowClose = true;
        _closeTimer.Stop();
        Close();
    }

    private void Toast_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowClose)
        {
            return;
        }

        e.Cancel = true;
        Hide();
    }
}

public enum ToastTone
{
    Default,
    Success,
    Warning,
    Work
}