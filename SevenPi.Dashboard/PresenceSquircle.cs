using System.Windows;
using System.Windows.Media;
using SevenPi.Dashboard.Models;

namespace SevenPi.Dashboard;

/// <summary>
/// Small Spark-style presence badge drawn as a squircle (superellipse):
/// green = online, amber with a clock hand = away, hollow grey = offline.
/// Draws itself directly (no template), so it costs next to nothing in long lists.
/// </summary>
public sealed class PresenceSquircle : FrameworkElement
{
    public static readonly DependencyProperty PresenceProperty = DependencyProperty.Register(
        nameof(Presence),
        typeof(ChatPresence),
        typeof(PresenceSquircle),
        new FrameworkPropertyMetadata(ChatPresence.Offline, FrameworkPropertyMetadataOptions.AffectsRender, OnPresenceChanged));

    private static readonly Brush OnlineFill = Freeze(new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E)));
    private static readonly Brush AwayFill = Freeze(new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B)));
    private static readonly Brush OfflineFill = Freeze(new SolidColorBrush(Colors.White));
    private static readonly Pen RingPen = Freeze(new Pen(Brushes.White, 1.5));
    private static readonly Pen OfflinePen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x98, 0xA2, 0xB3)), 1.6));
    private static readonly Dictionary<double, Geometry> Shapes = new();

    public PresenceSquircle()
    {
        Width = 10;
        Height = 10;
        SnapsToDevicePixels = true;
        ToolTip = ChatPresenceText.Describe(ChatPresence.Offline);
    }

    public ChatPresence Presence
    {
        get => (ChatPresence)GetValue(PresenceProperty);
        set => SetValue(PresenceProperty, value);
    }

    private static void OnPresenceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((PresenceSquircle)d).ToolTip = ChatPresenceText.Describe((ChatPresence)e.NewValue);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 2)
        {
            return;
        }

        var offset = new TranslateTransform((ActualWidth - size) / 2, (ActualHeight - size) / 2);
        dc.PushTransform(offset);
        var shape = ShapeFor(size);
        switch (Presence)
        {
            case ChatPresence.Online:
                dc.DrawGeometry(OnlineFill, RingPen, shape);
                break;
            case ChatPresence.Away:
                dc.DrawGeometry(AwayFill, RingPen, shape);
                if (size >= 9)
                {
                    // A tiny clock hand, so "away" does not rely on colour alone.
                    var hand = new Pen(Brushes.White, Math.Max(1, size / 9)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                    var c = size / 2;
                    dc.DrawLine(hand, new Point(c, size * 0.26), new Point(c, c));
                    dc.DrawLine(hand, new Point(c, c), new Point(size * 0.70, c));
                }

                break;
            default:
                dc.DrawGeometry(OfflineFill, OfflinePen, ShapeFor(size, inset: 0.8));
                break;
        }

        dc.Pop();
    }

    /// <summary>Superellipse |x|^4 + |y|^4 = r^4 — the iOS-style "squircle".</summary>
    private static Geometry ShapeFor(double size, double inset = 0.75)
    {
        var key = Math.Round(size * 4) / 4 + inset * 1000;
        if (Shapes.TryGetValue(key, out var cached))
        {
            return cached;
        }

        const int Steps = 48;
        const double Exponent = 4;
        var radius = size / 2 - inset;
        var centre = size / 2;
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            for (var i = 0; i <= Steps; i++)
            {
                var t = 2 * Math.PI * i / Steps;
                var cos = Math.Cos(t);
                var sin = Math.Sin(t);
                var x = centre + radius * Math.Sign(cos) * Math.Pow(Math.Abs(cos), 2 / Exponent);
                var y = centre + radius * Math.Sign(sin) * Math.Pow(Math.Abs(sin), 2 / Exponent);
                if (i == 0)
                {
                    ctx.BeginFigure(new Point(x, y), isFilled: true, isClosed: true);
                }
                else
                {
                    ctx.LineTo(new Point(x, y), isStroked: true, isSmoothJoin: true);
                }
            }
        }

        geometry.Freeze();
        Shapes[key] = geometry;
        return geometry;
    }

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
