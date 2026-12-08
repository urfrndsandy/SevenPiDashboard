using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace SevenPi.Dashboard;

/// <summary>
/// One row of the emoji grid drawn as a single element: cached emoji images, a hover highlight
/// and a skin-tone corner mark. Replaces nine templated buttons per row, so scrolling and
/// opening the picker create a fraction of the visuals.
/// </summary>
public sealed class EmojiRowView : FrameworkElement
{
    public const double CellSize = 36;
    private const double ImageSize = 26;

    public static readonly DependencyProperty CellsProperty = DependencyProperty.Register(
        nameof(Cells),
        typeof(IReadOnlyList<EmojiCell>),
        typeof(EmojiRowView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender,
            (d, _) => ((EmojiRowView)d).SetHover(-1)));

    private static readonly Brush HoverBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xE9, 0xED, 0xEF)));
    private static readonly Brush ToneMarkBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x86, 0x96, 0xA0)));
    private static readonly Geometry ToneMark = Frozen(Geometry.Parse("M 0,5 L 5,5 L 5,0 Z"));

    private int _hover = -1;

    public EmojiRowView()
    {
        Cursor = Cursors.Hand;
        System.Windows.Controls.ToolTipService.SetInitialShowDelay(this, 600);
    }

    public IReadOnlyList<EmojiCell>? Cells
    {
        get => (IReadOnlyList<EmojiCell>?)GetValue(CellsProperty);
        set => SetValue(CellsProperty, value);
    }

    /// <summary>The emoji under a point relative to this row, if any.</summary>
    public EmojiCell? CellAt(Point point)
    {
        var cells = Cells;
        if (cells == null || point.Y < 0 || point.Y >= CellSize || point.X < 0)
        {
            return null;
        }

        var index = (int)(point.X / CellSize);
        return index < cells.Count ? cells[index] : null;
    }

    /// <summary>Screen area of an emoji, for placing the skin-tone popup.</summary>
    public Rect CellBounds(EmojiCell cell)
    {
        var index = Cells?.ToList().IndexOf(cell) ?? -1;
        return index < 0 ? Rect.Empty : new Rect(index * CellSize, 0, CellSize, CellSize);
    }

    protected override Size MeasureOverride(Size availableSize) => new((Cells?.Count ?? 0) * CellSize, CellSize);

    protected override void OnRender(DrawingContext dc)
    {
        var cells = Cells;
        if (cells == null)
        {
            return;
        }

        // Transparent background so the whole row is hit-testable.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, cells.Count * CellSize, CellSize));
        var inset = (CellSize - ImageSize) / 2;
        for (var i = 0; i < cells.Count; i++)
        {
            var x = i * CellSize;
            if (i == _hover)
            {
                dc.DrawRoundedRectangle(HoverBrush, null, new Rect(x, 0, CellSize, CellSize), 6, 6);
            }

            if (cells[i].Image is { } image)
            {
                dc.DrawImage(image, new Rect(x + inset, inset, ImageSize, ImageSize));
            }

            if (cells[i].HasTones)
            {
                dc.PushTransform(new TranslateTransform(x + CellSize - 7, CellSize - 7));
                dc.DrawGeometry(ToneMarkBrush, null, ToneMark);
                dc.Pop();
            }
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var cell = CellAt(e.GetPosition(this));
        SetHover(cell == null ? -1 : (int)(e.GetPosition(this).X / CellSize));
        var tip = cell?.ToolTip;
        if (!Equals(ToolTip, tip))
        {
            ToolTip = tip;
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        SetHover(-1);
    }

    private void SetHover(int index)
    {
        if (_hover != index)
        {
            _hover = index;
            InvalidateVisual();
        }
    }

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
