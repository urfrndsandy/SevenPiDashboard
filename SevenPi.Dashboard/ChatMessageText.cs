using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace SevenPi.Dashboard;

/// <summary>
/// Message text in a chat bubble: selectable for copy and paste, colour emoji, and web addresses
/// and Windows paths (\\server\share\..., C:\...) shown as links that open on click.
/// A read-only RichTextBox does the selection; this class sizes it to the text (a plain
/// RichTextBox always takes the full width) and copies emoji back out as text.
/// </summary>
public sealed class ChatMessageText : RichTextBox
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(ChatMessageText),
        new FrameworkPropertyMetadata(string.Empty, (d, _) => ((ChatMessageText)d).Rebuild()));

    private static readonly Brush LinkBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x02, 0x7E, 0xB5)));
    // A RichTextBox keeps ~10.5 px of inner spacing around its text (measured; independent of
    // the text), plus a little so rounding never wraps the last word.
    private const double SizeSlack = 12;

    // WhatsApp-style: a message of only 1-3 emoji is shown large (one emoji largest).
    private static readonly double[] JumboSizes = { 48, 40, 34 };
    private const double JumboMargin = 4; // room for the bounce animation, which grows the emoji a little

    // Messages whose big emoji have already played their animation in this session.
    private static readonly HashSet<string> Animated = new(StringComparer.Ordinal);

    private double _naturalWidth = -1;
    private bool _waitingForEmoji;
    private int _jumboCount;
    private readonly List<Image> _jumboImages = new();

    public ChatMessageText()
    {
        IsReadOnly = true;
        IsDocumentEnabled = true; // links clickable while read-only
        IsUndoEnabled = false;
        AutoWordSelection = false;
        Background = Brushes.Transparent;
        BorderThickness = new Thickness(0);
        Padding = new Thickness(0);
        FocusVisualStyle = null;
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Document = new FlowDocument { PagePadding = new Thickness(0) };
        Loaded += (_, _) => AnimateJumboOnce();
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (_, e) =>
        {
            CopySelection();
            e.Handled = true;
        }, (_, e) =>
        {
            e.CanExecute = !Selection.IsEmpty;
            e.Handled = true;
        }));
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public bool HasSelection => !Selection.IsEmpty;

    /// <summary>Copies the selected part of the message (emoji included as text).</summary>
    public void CopySelection()
    {
        var text = SelectedPlainText();
        if (text.Length == 0)
        {
            return;
        }

        try
        {
            Clipboard.SetText(text);
        }
        catch
        {
            // Clipboard busy in another app; nothing useful to tell the user.
        }
    }

    private string SelectedPlainText()
    {
        var builder = new StringBuilder();
        var end = Selection.End;
        for (var pointer = Selection.Start; pointer != null && pointer.CompareTo(end) < 0;
             pointer = pointer.GetNextContextPosition(LogicalDirection.Forward))
        {
            switch (pointer.GetPointerContext(LogicalDirection.Forward))
            {
                case TextPointerContext.Text:
                    var run = pointer.GetTextInRun(LogicalDirection.Forward);
                    var available = pointer.GetOffsetToPosition(end);
                    builder.Append(available < run.Length ? run[..Math.Max(0, available)] : run);
                    break;
                case TextPointerContext.ElementStart:
                    switch (pointer.GetAdjacentElement(LogicalDirection.Forward))
                    {
                        case InlineUIContainer { Tag: string emoji }:
                            builder.Append(emoji);
                            break;
                        case LineBreak:
                            builder.Append(Environment.NewLine);
                            break;
                    }

                    break;
            }
        }

        return builder.ToString();
    }

    private void Rebuild()
    {
        _naturalWidth = -1;
        var text = (Text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
        _jumboCount = JumboEmojiCount(text);
        _jumboImages.Clear();
        var paragraph = new Paragraph { Margin = new Thickness(0) };
        var position = 0;
        foreach (var link in ChatLinkParser.Parse(text))
        {
            AddText(paragraph.Inlines, text[position..link.Start]);
            var hyperlink = new Hyperlink
            {
                Foreground = LinkBrush,
                Cursor = Cursors.Hand,
                ToolTip = (link.IsPath ? "Open " : "Open in browser: ") + link.Target,
                Tag = link
            };
            AddText(hyperlink.Inlines, text.Substring(link.Start, link.Length));
            hyperlink.Click += Link_Click;
            hyperlink.ContextMenu = BuildLinkMenu(link);
            paragraph.Inlines.Add(hyperlink);
            position = link.Start + link.Length;
        }

        AddText(paragraph.Inlines, text[position..]);
        Document.Blocks.Clear();
        Document.Blocks.Add(paragraph);
        InvalidateMeasure();
        if (IsLoaded)
        {
            AnimateJumboOnce();
        }

        // Emoji list still loading in the background: show plain text now, colour emoji when ready.
        if (!EmojiImageCache.IsCatalogLoaded && !_waitingForEmoji && ContainsPossibleEmoji(text))
        {
            _waitingForEmoji = true;
            EmojiImageCache.LoadCatalogAsync().ContinueWith(_ => Dispatcher.BeginInvoke(new Action(() =>
            {
                _waitingForEmoji = false;
                Rebuild();
            })), TaskScheduler.Default);
        }
    }

    private void AddText(InlineCollection inlines, string text)
    {
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0)
            {
                inlines.Add(new LineBreak());
            }

            AddLine(inlines, lines[i]);
        }
    }

    private void AddLine(InlineCollection inlines, string line)
    {
        if (line.Length == 0)
        {
            return;
        }

        if (!EmojiImageCache.IsCatalogLoaded || !ContainsPossibleEmoji(line))
        {
            inlines.Add(new Run(line));
            return;
        }

        var position = 0;
        foreach (System.Text.RegularExpressions.Match match in Emoji.Wpf.EmojiData.MatchOne.Matches(line))
        {
            var image = EmojiImageCache.Get(match.Value);
            if (image == null)
            {
                continue;
            }

            if (match.Index > position)
            {
                inlines.Add(new Run(line[position..match.Index]));
            }

            var size = EmojiSize;
            var emojiImage = new Image
            {
                Source = image,
                Width = size,
                Height = size,
                ToolTip = null
            };
            if (_jumboCount > 0)
            {
                emojiImage.Margin = new Thickness(JumboMargin);
                emojiImage.RenderTransformOrigin = new Point(0.5, 0.5);
                emojiImage.Cursor = Cursors.Hand;
                emojiImage.MouseLeftButtonUp += (_, _) => PlayJumboAnimation();
                _jumboImages.Add(emojiImage);
            }

            // Bottom of the emoji on the bottom of the text line (not the baseline), so the line grows
            // to fit the whole emoji instead of the emoji hanging below the line and being cut off.
            inlines.Add(new InlineUIContainer(emojiImage)
            {
                Tag = match.Value,
                BaselineAlignment = BaselineAlignment.TextBottom
            });
            position = match.Index + match.Length;
        }

        if (position < line.Length)
        {
            inlines.Add(new Run(line[position..]));
        }
    }

    private double EmojiSize => _jumboCount > 0 ? JumboSizes[_jumboCount - 1] : Math.Round(FontSize * 1.3);

    /// <summary>1-3 when the message is nothing but that many emoji (spaces allowed), otherwise 0.</summary>
    private static int JumboEmojiCount(string text)
    {
        if (!EmojiImageCache.IsCatalogLoaded || text.Length > 64 || !ContainsPossibleEmoji(text))
        {
            return 0;
        }

        var count = 0;
        var rest = Emoji.Wpf.EmojiData.MatchOne.Replace(text, match =>
        {
            if (EmojiImageCache.Get(match.Value) != null)
            {
                count++;
                return string.Empty;
            }

            return match.Value;
        });
        return count is >= 1 and <= 3 && string.IsNullOrWhiteSpace(rest) ? count : 0;
    }

    // ---- big emoji: pop in and give a little bounce, like WhatsApp; click to play again ----

    private void AnimateJumboOnce()
    {
        if (_jumboImages.Count == 0)
        {
            return;
        }

        // Once per message per session, so scrolling back up does not replay every emoji.
        var key = DataContext is ChatMessageItem { Id: > 0 } item ? "id:" + item.Id : null;
        if (key != null && !Animated.Add(key))
        {
            return;
        }

        PlayJumboAnimation();
    }

    private void PlayJumboAnimation()
    {
        for (var i = 0; i < _jumboImages.Count; i++)
        {
            var image = _jumboImages[i];
            var scale = new ScaleTransform(1, 1);
            var rotate = new RotateTransform(0);
            image.RenderTransform = new TransformGroup { Children = { scale, rotate } };
            var delay = TimeSpan.FromMilliseconds(90 * i); // multiple emoji ripple left to right

            // Pop in with a springy overshoot, then two small "beats".
            var grow = new DoubleAnimationUsingKeyFrames { BeginTime = delay };
            grow.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.3, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            grow.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(550)),
                new ElasticEase { Oscillations = 2, Springiness = 5 }));
            AddBeat(grow, 750);
            AddBeat(grow, 1050);

            var wiggle = new DoubleAnimationUsingKeyFrames { BeginTime = delay };
            wiggle.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(550))));
            wiggle.KeyFrames.Add(new EasingDoubleKeyFrame(-9, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(680)), new SineEase()));
            wiggle.KeyFrames.Add(new EasingDoubleKeyFrame(9, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(860)), new SineEase()));
            wiggle.KeyFrames.Add(new EasingDoubleKeyFrame(-5, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1020)), new SineEase()));
            wiggle.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1250)), new SineEase()));

            scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            rotate.BeginAnimation(RotateTransform.AngleProperty, wiggle);
        }
    }

    private static void AddBeat(DoubleAnimationUsingKeyFrames animation, double startMs)
    {
        animation.KeyFrames.Add(new EasingDoubleKeyFrame(1.12, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(startMs + 110)), new QuadraticEase()));
        animation.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(startMs + 260)), new QuadraticEase()));
    }

    private static bool ContainsPossibleEmoji(string text)
    {
        foreach (var c in text)
        {
            // Surrogates (most emoji), and the symbol / dingbat blocks used by older emoji.
            if (char.IsSurrogate(c) || c is >= '\u2190' and <= '\u2BFF' || c == '\u00A9' || c == '\u00AE' || c == '\u3030' || c == '\u303D')
            {
                return true;
            }
        }

        return false;
    }

    private void Link_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Hyperlink { Tag: ChatLink link })
        {
            ChatLinkLauncher.Open(link, Window.GetWindow(this));
            e.Handled = true;
        }
    }

    private ContextMenu BuildLinkMenu(ChatLink link)
    {
        var open = new MenuItem { Header = "Open" };
        open.Click += (_, _) => ChatLinkLauncher.Open(link, Window.GetWindow(this));
        var copy = new MenuItem { Header = link.IsPath ? "Copy path" : "Copy link" };
        copy.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(link.Target);
            }
            catch
            {
            }
        };
        var menu = new ContextMenu();
        menu.Items.Add(open);
        menu.Items.Add(copy);
        return menu;
    }

    // ---- sizing: as wide as the longest line, never wider than the bubble allows ----

    protected override Size MeasureOverride(Size constraint)
    {
        var natural = NaturalWidth();
        var width = double.IsInfinity(constraint.Width) ? natural : Math.Min(natural, constraint.Width);
        var measured = base.MeasureOverride(new Size(width, constraint.Height));
        return new Size(width, measured.Height);
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == FontSizeProperty || e.Property == FontFamilyProperty || e.Property == FontWeightProperty)
        {
            _naturalWidth = -1;
            InvalidateMeasure();
        }
    }

    private double NaturalWidth()
    {
        if (_naturalWidth >= 0)
        {
            return _naturalWidth;
        }

        var typeface = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var mode = TextOptions.GetTextFormattingMode(this);
        var widest = 0.0;
        foreach (var line in (Text ?? string.Empty).Replace("\r\n", "\n").Split('\n'))
        {
            var plain = line;
            var emojiCount = 0;
            if (EmojiImageCache.IsCatalogLoaded && ContainsPossibleEmoji(line))
            {
                plain = Emoji.Wpf.EmojiData.MatchOne.Replace(line, match =>
                {
                    emojiCount++;
                    return string.Empty;
                });
            }

            var formatted = new FormattedText(plain, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, FontSize,
                Brushes.Black, null, mode, pixelsPerDip);
            var emojiWidth = EmojiSize + (_jumboCount > 0 ? 2 * JumboMargin : 0);
            widest = Math.Max(widest, formatted.WidthIncludingTrailingWhitespace + emojiCount * emojiWidth);
        }

        _naturalWidth = Math.Ceiling(widest + SizeSlack);
        return _naturalWidth;
    }

    // ---- let the mouse wheel scroll the chat, not this text box ----

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        e.Handled = true;
        if (VisualTreeHelper.GetParent(this) is UIElement parent)
        {
            parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
            {
                RoutedEvent = MouseWheelEvent,
                Source = this
            });
        }
    }

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
