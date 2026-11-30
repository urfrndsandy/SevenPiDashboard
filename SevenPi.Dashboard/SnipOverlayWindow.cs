using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace SevenPi.Dashboard;

/// <summary>
/// 7Pi's own screen snipping overlay: freezes a screenshot of every monitor, dims it and lets the user
/// drag a rectangle (Enter = full screen, Esc = cancel). Returns the selected pixels.
/// </summary>
public sealed class SnipOverlayWindow : Window
{
    private static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(0x00, 0xA8, 0x84));

    private readonly BitmapSource _screen;
    private readonly RectangleGeometry _hole = new(Rect.Empty);
    private readonly Rectangle _selectionBorder;
    private readonly Border _sizeLabel;
    private readonly TextBlock _sizeText;
    private readonly Canvas _canvas;
    private readonly Border _toolbar;
    private Point _start;
    private bool _dragging;
    private Rect _selection = Rect.Empty;

    public BitmapSource? Result { get; private set; }

    /// <summary>Shows the overlay and returns the snipped area, or null when cancelled.</summary>
    public static BitmapSource? CaptureRegion()
    {
        var screen = CaptureVirtualScreen(out var bounds);
        var overlay = new SnipOverlayWindow(screen, bounds);
        overlay.ShowDialog();
        return overlay.Result;
    }

    /// <summary>System DPI scale (the dashboard is system-DPI aware, so screen pixels / scale = WPF units).</summary>
    public static double SystemScale
    {
        get
        {
            using var g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero);
            return g.DpiX / 96.0;
        }
    }

    private static BitmapSource CaptureVirtualScreen(out Rect boundsDip)
    {
        var vs = System.Windows.Forms.SystemInformation.VirtualScreen;
        using var bitmap = new System.Drawing.Bitmap(vs.Width, vs.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        using (var g = System.Drawing.Graphics.FromImage(bitmap))
        {
            g.CopyFromScreen(vs.Left, vs.Top, 0, 0, vs.Size, System.Drawing.CopyPixelOperation.SourceCopy);
        }

        var hBitmap = bitmap.GetHbitmap();
        try
        {
            var source = Imaging.CreateBitmapSourceFromHBitmap(hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            var scale = SystemScale;
            boundsDip = new Rect(vs.Left / scale, vs.Top / scale, vs.Width / scale, vs.Height / scale);
            return source;
        }
        finally
        {
            DeleteObject(hBitmap);
        }
    }

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    private SnipOverlayWindow(BitmapSource screen, Rect bounds)
    {
        _screen = screen;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowInTaskbar = false;
        Topmost = true;
        Left = bounds.Left;
        Top = bounds.Top;
        Width = bounds.Width;
        Height = bounds.Height;
        Cursor = Cursors.Cross;
        Title = "7Pi Snip";
        Background = Brushes.Black;

        _canvas = new Canvas { Width = bounds.Width, Height = bounds.Height, Background = Brushes.Transparent };
        var image = new Image { Source = screen, Width = bounds.Width, Height = bounds.Height, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        _canvas.Children.Add(image);

        var dim = new Path
        {
            Fill = new SolidColorBrush(Color.FromArgb(0x80, 0, 0, 0)),
            Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, bounds.Width, bounds.Height)), _hole),
            IsHitTestVisible = false
        };
        _canvas.Children.Add(dim);

        _selectionBorder = new Rectangle { Stroke = Accent, StrokeThickness = 2, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        _canvas.Children.Add(_selectionBorder);

        _sizeText = new TextBlock { Foreground = Brushes.White, FontSize = 11 };
        _sizeLabel = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x11, 0x1B, 0x21)),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2, 6, 2),
            Child = _sizeText,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };
        _canvas.Children.Add(_sizeLabel);

        _toolbar = BuildToolbar();
        _canvas.Children.Add(_toolbar);

        Content = _canvas;
        Loaded += (_, _) => PositionToolbar();
        MouseLeftButtonDown += Overlay_MouseDown;
        MouseMove += Overlay_MouseMove;
        MouseLeftButtonUp += Overlay_MouseUp;
        KeyDown += Overlay_KeyDown;
        Deactivated += (_, _) =>
        {
            // Alt+Tab away cancels the snip, like the Windows tool.
            if (IsVisible && Result == null && !_dragging)
            {
                Close();
            }
        };
    }

    private Border BuildToolbar()
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(new TextBlock
        {
            Text = "Drag to select an area  ·  Enter = full screen  ·  Esc = cancel",
            Foreground = new SolidColorBrush(Color.FromRgb(0x3B, 0x4A, 0x54)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 12, 0)
        });
        panel.Children.Add(ToolbarButton("Full screen", (_, _) => SelectFullScreen()));
        panel.Children.Add(ToolbarButton("Cancel", (_, _) => Close()));
        return new Border
        {
            Background = Brushes.White,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(6),
            Child = panel,
            Cursor = Cursors.Arrow,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Opacity = 0.35 }
        };
    }

    private static Button ToolbarButton(string text, RoutedEventHandler click)
    {
        var button = new Button
        {
            Content = text,
            Padding = new Thickness(10, 3, 10, 3),
            Margin = new Thickness(4, 0, 0, 0),
            Background = new SolidColorBrush(Color.FromRgb(0xF0, 0xF2, 0xF5)),
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand
        };
        button.Click += click;
        return button;
    }

    private void PositionToolbar()
    {
        // Centre the hint bar on the monitor the mouse is on (primary screen as a fallback).
        _toolbar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var scale = SystemScale;
        var cursor = System.Windows.Forms.Cursor.Position;
        var screen = System.Windows.Forms.Screen.FromPoint(cursor).Bounds;
        var left = screen.Left / scale - Left + (screen.Width / scale - _toolbar.DesiredSize.Width) / 2;
        Canvas.SetLeft(_toolbar, Math.Max(0, left));
        Canvas.SetTop(_toolbar, screen.Top / scale - Top + 16);
        Activate();
        Focus();
    }

    private void Overlay_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInside(e.OriginalSource as DependencyObject, _toolbar))
        {
            return;
        }

        _start = e.GetPosition(_canvas);
        _dragging = true;
        _toolbar.Visibility = Visibility.Collapsed;
        CaptureMouse();
        UpdateSelection(new Rect(_start, _start));
    }

    private void Overlay_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragging)
        {
            UpdateSelection(new Rect(_start, e.GetPosition(_canvas)));
        }
    }

    private void Overlay_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }

        _dragging = false;
        ReleaseMouseCapture();
        if (_selection.Width < 4 || _selection.Height < 4)
        {
            // A click without a drag: start over.
            UpdateSelection(Rect.Empty);
            _toolbar.Visibility = Visibility.Visible;
            return;
        }

        Finish(_selection);
    }

    private void Overlay_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
        }
        else if (e.Key == Key.Enter)
        {
            SelectFullScreen();
        }
    }

    private void SelectFullScreen()
    {
        // "Full screen" = the monitor the mouse is on.
        var scale = SystemScale;
        var screen = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).Bounds;
        Finish(new Rect(screen.Left / scale - Left, screen.Top / scale - Top, screen.Width / scale, screen.Height / scale));
    }

    private void UpdateSelection(Rect rect)
    {
        _selection = rect;
        if (rect.IsEmpty)
        {
            _hole.Rect = Rect.Empty;
            _selectionBorder.Visibility = Visibility.Collapsed;
            _sizeLabel.Visibility = Visibility.Collapsed;
            return;
        }

        _hole.Rect = rect;
        _selectionBorder.Visibility = Visibility.Visible;
        _selectionBorder.Width = rect.Width;
        _selectionBorder.Height = rect.Height;
        Canvas.SetLeft(_selectionBorder, rect.Left);
        Canvas.SetTop(_selectionBorder, rect.Top);

        var (px, _) = ToPixels(rect);
        _sizeText.Text = $"{px.Width} × {px.Height}";
        _sizeLabel.Visibility = Visibility.Visible;
        Canvas.SetLeft(_sizeLabel, rect.Left);
        Canvas.SetTop(_sizeLabel, rect.Top >= 24 ? rect.Top - 22 : rect.Bottom + 4);
    }

    private (Int32Rect Pixels, bool Valid) ToPixels(Rect rect)
    {
        var sx = _screen.PixelWidth / _canvas.Width;
        var sy = _screen.PixelHeight / _canvas.Height;
        var x = (int)Math.Round(rect.X * sx);
        var y = (int)Math.Round(rect.Y * sy);
        var w = (int)Math.Round(rect.Width * sx);
        var h = (int)Math.Round(rect.Height * sy);
        x = Math.Clamp(x, 0, _screen.PixelWidth - 1);
        y = Math.Clamp(y, 0, _screen.PixelHeight - 1);
        w = Math.Clamp(w, 1, _screen.PixelWidth - x);
        h = Math.Clamp(h, 1, _screen.PixelHeight - y);
        return (new Int32Rect(x, y, w, h), w > 0 && h > 0);
    }

    private void Finish(Rect rect)
    {
        var (pixels, valid) = ToPixels(rect);
        if (!valid)
        {
            Close();
            return;
        }

        var cropped = new CroppedBitmap(_screen, pixels);
        cropped.Freeze();
        Result = cropped;
        Close();
    }

    private static bool IsInside(DependencyObject? element, DependencyObject container)
    {
        while (element != null)
        {
            if (ReferenceEquals(element, container))
            {
                return true;
            }

            element = element is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element);
        }

        return false;
    }
}
