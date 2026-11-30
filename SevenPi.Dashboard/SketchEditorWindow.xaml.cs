using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using Microsoft.Win32;

namespace SevenPi.Dashboard;

/// <summary>Annotate a snip (pen, highlighter, rectangle, arrow, text, eraser, undo) before sharing it.</summary>
public partial class SketchEditorWindow : Window
{
    private enum Tool { Pen, Highlighter, Rectangle, Arrow, Text, Eraser }

    private readonly BitmapSource _shot;
    private readonly double _pixelScale;
    private readonly Stack<Action> _undo = new();
    private Tool _tool = Tool.Pen;
    private Color _colour = Color.FromRgb(0xE5, 0x39, 0x35);
    private double _size = 4;
    private bool _undoing;

    private Shape? _drawingShape;
    private Point _shapeStart;

    public byte[]? ResultPng { get; private set; }

    public SketchEditorWindow(BitmapSource shot)
    {
        InitializeComponent();
        _shot = shot;

        // Lay the surface out 1:1 with screen pixels (in WPF units), so drawing feels natural.
        _pixelScale = SnipOverlayWindow.SystemScale;
        var width = shot.PixelWidth / _pixelScale;
        var height = shot.PixelHeight / _pixelScale;
        Surface.Width = width;
        Surface.Height = height;
        ShotImage.Source = shot;
        InfoText.Text = $"{shot.PixelWidth} × {shot.PixelHeight}";

        var work = SystemParameters.WorkArea;
        Width = Math.Clamp(width + 60, MinWidth, work.Width * 0.92);
        Height = Math.Clamp(height + 150, MinHeight, work.Height * 0.92);

        Ink.Strokes.StrokesChanged += Strokes_StrokesChanged;
        ApplyTool();
    }

    // ------------------------------------------------------------ toolbar

    private void Tool_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized)
        {
            return;
        }

        _tool = sender switch
        {
            _ when ReferenceEquals(sender, HighlighterTool) => Tool.Highlighter,
            _ when ReferenceEquals(sender, RectangleTool) => Tool.Rectangle,
            _ when ReferenceEquals(sender, ArrowTool) => Tool.Arrow,
            _ when ReferenceEquals(sender, TextTool) => Tool.Text,
            _ when ReferenceEquals(sender, EraserTool) => Tool.Eraser,
            _ => Tool.Pen
        };
        ApplyTool();
    }

    private void Colour_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is Control { Background: SolidColorBrush brush })
        {
            _colour = brush.Color;
            ApplyTool();
        }
    }

    private void Size_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && double.TryParse(tag, out var size))
        {
            _size = size;
            ApplyTool();
        }
    }

    private void ApplyTool()
    {
        if (Ink == null)
        {
            return;
        }

        switch (_tool)
        {
            case Tool.Pen:
                Ink.EditingMode = InkCanvasEditingMode.Ink;
                Ink.DefaultDrawingAttributes = new DrawingAttributes
                {
                    Color = _colour, Width = _size, Height = _size, FitToCurve = true, IgnorePressure = true
                };
                Ink.Cursor = Cursors.Pen;
                break;
            case Tool.Highlighter:
                Ink.EditingMode = InkCanvasEditingMode.Ink;
                Ink.DefaultDrawingAttributes = new DrawingAttributes
                {
                    Color = _colour, Width = _size * 2.5, Height = _size * 5, IsHighlighter = true,
                    StylusTip = StylusTip.Rectangle, FitToCurve = true, IgnorePressure = true
                };
                Ink.Cursor = Cursors.Pen;
                break;
            case Tool.Eraser:
                Ink.EditingMode = InkCanvasEditingMode.EraseByStroke;
                Ink.Cursor = Cursors.Arrow;
                break;
            case Tool.Text:
                Ink.EditingMode = InkCanvasEditingMode.None;
                Ink.Cursor = Cursors.IBeam;
                break;
            default:
                Ink.EditingMode = InkCanvasEditingMode.None;
                Ink.Cursor = Cursors.Cross;
                break;
        }
    }

    // ------------------------------------------------------------ shapes, text and eraser

    private void Ink_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var position = e.GetPosition(Ink);
        switch (_tool)
        {
            case Tool.Eraser:
                if (FindChild(e.OriginalSource as DependencyObject) is { } element)
                {
                    RemoveChild(element);
                    e.Handled = true;
                }

                break;

            case Tool.Text:
                if (FindChild(e.OriginalSource as DependencyObject) is TextBox)
                {
                    return; // keep editing the existing text
                }

                AddTextBox(position);
                e.Handled = true;
                break;

            case Tool.Rectangle:
            case Tool.Arrow:
                _shapeStart = position;
                _drawingShape = _tool == Tool.Rectangle
                    ? new Rectangle { Stroke = new SolidColorBrush(_colour), StrokeThickness = _size, RadiusX = 2, RadiusY = 2 }
                    : new Path { Stroke = new SolidColorBrush(_colour), Fill = new SolidColorBrush(_colour), StrokeThickness = _size,
                        StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
                _drawingShape.IsHitTestVisible = true;
                Ink.Children.Add(_drawingShape);
                UpdateShape(position);
                Ink.CaptureMouse();
                e.Handled = true;
                break;
        }
    }

    private void Ink_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_drawingShape != null && e.LeftButton == MouseButtonState.Pressed)
        {
            UpdateShape(e.GetPosition(Ink));
        }
    }

    private void Ink_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_drawingShape == null)
        {
            return;
        }

        var shape = _drawingShape;
        _drawingShape = null;
        Ink.ReleaseMouseCapture();
        var end = e.GetPosition(Ink);
        if ((end - _shapeStart).Length < 4)
        {
            Ink.Children.Remove(shape);
            return;
        }

        UpdateShape(end, shape);
        PushUndo(() => Ink.Children.Remove(shape));
    }

    private void UpdateShape(Point end, Shape? shape = null)
    {
        shape ??= _drawingShape;
        if (shape is Rectangle rect)
        {
            var bounds = new Rect(_shapeStart, end);
            InkCanvas.SetLeft(rect, bounds.Left);
            InkCanvas.SetTop(rect, bounds.Top);
            rect.Width = bounds.Width;
            rect.Height = bounds.Height;
        }
        else if (shape is Path path)
        {
            path.Data = ArrowGeometry(_shapeStart, end, path.StrokeThickness);
        }
    }

    private static Geometry ArrowGeometry(Point start, Point end, double thickness)
    {
        var direction = end - start;
        var length = direction.Length;
        var group = new GeometryGroup();
        if (length < 0.5)
        {
            return group;
        }

        direction /= length;
        var headLength = Math.Min(length * 0.6, 10 + thickness * 3);
        var headWidth = headLength * 0.6;
        var normal = new Vector(-direction.Y, direction.X);
        var baseCentre = end - direction * headLength;

        // Shaft stops at the head so the round cap doesn't poke through the tip.
        group.Children.Add(new LineGeometry(start, baseCentre + direction * (thickness / 2)));
        var head = new StreamGeometry();
        using (var ctx = head.Open())
        {
            ctx.BeginFigure(end, true, true);
            ctx.LineTo(baseCentre + normal * headWidth, true, true);
            ctx.LineTo(baseCentre - normal * headWidth, true, true);
        }

        group.Children.Add(head);
        return group;
    }

    private void AddTextBox(Point position)
    {
        var box = new TextBox
        {
            MinWidth = 40,
            Background = Brushes.Transparent,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x80, 0x00, 0xA8, 0x84)),
            BorderThickness = new Thickness(1),
            Foreground = new SolidColorBrush(_colour),
            CaretBrush = new SolidColorBrush(_colour),
            FontSize = 12 + _size * 2,
            FontWeight = FontWeights.SemiBold,
            AcceptsReturn = true,
            Padding = new Thickness(2, 0, 2, 0)
        };
        box.LostKeyboardFocus += (_, _) =>
        {
            box.BorderThickness = new Thickness(0);
            if (string.IsNullOrWhiteSpace(box.Text))
            {
                Ink.Children.Remove(box);
            }
        };
        box.GotKeyboardFocus += (_, _) => box.BorderThickness = new Thickness(1);
        InkCanvas.SetLeft(box, position.X);
        InkCanvas.SetTop(box, position.Y - box.FontSize * 0.7);
        Ink.Children.Add(box);
        PushUndo(() => Ink.Children.Remove(box));
        Dispatcher.BeginInvoke(new Action(() => box.Focus()), System.Windows.Threading.DispatcherPriority.Input);
    }

    private UIElement? FindChild(DependencyObject? source)
    {
        while (source != null && !ReferenceEquals(source, Ink))
        {
            if (source is UIElement element && Ink.Children.Contains(element))
            {
                return element;
            }

            source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        }

        return null;
    }

    private void RemoveChild(UIElement element)
    {
        var index = Ink.Children.IndexOf(element);
        Ink.Children.Remove(element);
        PushUndo(() => Ink.Children.Insert(Math.Min(index, Ink.Children.Count), element));
    }

    // ------------------------------------------------------------ undo

    private void Strokes_StrokesChanged(object? sender, StrokeCollectionChangedEventArgs e)
    {
        if (_undoing)
        {
            return;
        }

        var added = e.Added.Cast<Stroke>().ToList();
        var removed = e.Removed.Cast<Stroke>().ToList();
        if (added.Count == 0 && removed.Count == 0)
        {
            return;
        }

        PushUndo(() =>
        {
            foreach (var stroke in added)
            {
                Ink.Strokes.Remove(stroke);
            }

            Ink.Strokes.Add(new StrokeCollection(removed));
        });
    }

    private void PushUndo(Action undo)
    {
        _undo.Push(undo);
    }

    private void Undo()
    {
        if (_undo.Count == 0)
        {
            return;
        }

        _undoing = true;
        try
        {
            _undo.Pop()();
        }
        finally
        {
            _undoing = false;
        }
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => Undo();

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        var strokes = Ink.Strokes.Clone();
        var children = Ink.Children.Cast<UIElement>().ToList();
        if (strokes.Count == 0 && children.Count == 0)
        {
            return;
        }

        _undoing = true;
        Ink.Strokes.Clear();
        Ink.Children.Clear();
        _undoing = false;
        PushUndo(() =>
        {
            Ink.Strokes.Add(strokes);
            foreach (var child in children)
            {
                Ink.Children.Add(child);
            }
        });
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var typing = Keyboard.FocusedElement is TextBox;
        if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control && !typing)
        {
            Undo();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Attach_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && !typing)
        {
            Copy_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (!typing && Keyboard.Modifiers == ModifierKeys.None)
        {
            ToggleButton? target = e.Key switch
            {
                Key.P => PenTool,
                Key.H => HighlighterTool,
                Key.R => RectangleTool,
                Key.A => ArrowTool,
                Key.T => TextTool,
                Key.E => EraserTool,
                _ => null
            };
            if (target != null)
            {
                target.IsChecked = true;
                e.Handled = true;
            }
        }
    }

    // ------------------------------------------------------------ output

    private BitmapSource RenderSnip()
    {
        Keyboard.ClearFocus();
        Ink.Focus();
        foreach (var box in Ink.Children.OfType<TextBox>().ToList())
        {
            box.BorderThickness = new Thickness(0);
            if (string.IsNullOrWhiteSpace(box.Text))
            {
                Ink.Children.Remove(box);
            }
        }

        Surface.UpdateLayout();
        var width = Surface.Width;
        var height = Surface.Height;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new VisualBrush(Surface)
            {
                Viewbox = new Rect(0, 0, width, height),
                ViewboxUnits = BrushMappingMode.Absolute,
                Stretch = Stretch.Fill
            }, null, new Rect(0, 0, width, height));
        }

        var bitmap = new RenderTargetBitmap(_shot.PixelWidth, _shot.PixelHeight, 96 * _pixelScale, 96 * _pixelScale, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private static byte[] ToPng(BitmapSource bitmap)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(bitmap, PixelFormats.Bgr32, null, 0)));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private void Attach_Click(object sender, RoutedEventArgs e)
    {
        ResultPng = ToPng(RenderSnip());
        DialogResult = true;
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetImage(RenderSnip());
            InfoText.Text = "Copied to the clipboard.";
        }
        catch (Exception ex)
        {
            InfoText.Text = "Could not copy: " + ex.Message;
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            FileName = $"Screenshot {DateTime.Now:yyyy-MM-dd HH.mm.ss}.png",
            Filter = "PNG image (*.png)|*.png",
            DefaultExt = ".png"
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            File.WriteAllBytes(dialog.FileName, ToPng(RenderSnip()));
            InfoText.Text = "Saved to " + dialog.FileName;
        }
        catch (Exception ex)
        {
            InfoText.Text = "Could not save: " + ex.Message;
        }
    }
}
