using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using EmojiData = Emoji.Wpf.EmojiData;

namespace SevenPi.Dashboard;

/// <summary>
/// WhatsApp-style colour emoji picker: category strip, search, recents and skin tones (right-click).
/// Colour rendering comes from Emoji.Wpf, which draws the Segoe UI Emoji colour layers itself.
/// </summary>
public partial class EmojiPicker : UserControl
{
    private const int Columns = 9;
    private const int MaxRecent = 27;

    private static readonly string RecentPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "7Pi Dashboard", "DesktopHub", "recent-emoji.txt");

    // WhatsApp's categories, mapped onto the Unicode groups.
    private static readonly (string Title, string Icon, string[] Groups)[] CategoryMap =
    {
        ("Smileys & People", "😀", new[] { "Smileys & Emotion", "People & Body" }),
        ("Animals & Nature", "🐻", new[] { "Animals & Nature" }),
        ("Food & Drink", "🍔", new[] { "Food & Drink" }),
        ("Activity", "⚽", new[] { "Activities" }),
        ("Travel & Places", "🚗", new[] { "Travel & Places" }),
        ("Objects", "💡", new[] { "Objects" }),
        ("Symbols", "🔣", new[] { "Symbols" }),
        ("Flags", "🏳️", new[] { "Flags" })
    };

    private static volatile List<(string Title, List<EmojiCell> Emoji)>? _catalog;
    private static List<EmojiCell>? _searchIndex;

    private readonly List<EmojiCategory> _categories = new();
    private readonly List<string> _recent = new();
    private readonly System.Windows.Threading.DispatcherTimer _searchDelay;
    private bool _loaded;
    // The list is only rebuilt when the recents changed since it was last shown.
    private bool _recentDirty = true;
    private int _pendingScrollRow = -1;
    private ScrollViewer? _scrollViewer;

    public event EventHandler<string>? EmojiPicked;

    public EmojiPicker()
    {
        InitializeComponent();
        LoadRecent();
        _searchDelay = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        _searchDelay.Tick += (_, _) =>
        {
            _searchDelay.Stop();
            RunSearch();
        };
    }

    /// <summary>
    /// Builds the emoji grid on first use. The emoji list itself loads on a background thread
    /// (normally already done by EmojiImageCache.WarmUp), so this never blocks the chat.
    /// </summary>
    public async void EnsureLoaded()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        try
        {
            if (_catalog == null)
            {
                LoadingText.Visibility = Visibility.Visible;
                await EmojiImageCache.LoadCatalogAsync();
            }

            _categories.Clear();
            _categories.Add(new EmojiCategory("Recent", RecentIcon));
            _categories.AddRange(_catalog!.Select(c => new EmojiCategory(c.Title, CategoryMap.First(m => m.Title == c.Title).Icon)));
            CategoryBar.ItemsSource = _categories;
            ShowAll(scroll: true);
            LoadingText.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            LoadingText.Text = "Emoji could not be loaded: " + ex.Message;
            LoadingText.Visibility = Visibility.Visible;
        }
    }

    private const string RecentIcon = "\U0001F552";

    /// <summary>The emoji shown first when the picker opens (recents, category icons, top of Smileys).</summary>
    internal static IEnumerable<string> WarmUpTexts()
    {
        foreach (var text in LoadRecentFile())
        {
            yield return text;
        }

        yield return RecentIcon;
        foreach (var (_, icon, _) in CategoryMap)
        {
            yield return icon;
        }

        if (_catalog is { Count: > 0 })
        {
            foreach (var cell in _catalog[0].Emoji.Take(Columns * 12))
            {
                yield return cell.Text;
            }
        }
    }

    public void FocusSearch()
    {
        SearchBox.Focus();
    }

    internal static void BuildCatalog()
    {
        if (_catalog != null)
        {
            return;
        }

        var groups = EmojiData.AllGroups;
        var catalog = new List<(string, List<EmojiCell>)>();
        var index = new List<EmojiCell>();
        foreach (var (title, _, groupNames) in CategoryMap)
        {
            var cells = groups
                .Where(g => groupNames.Contains(g.Name, StringComparer.OrdinalIgnoreCase))
                .SelectMany(g => g.EmojiList)
                .Where(e => e.Renderable && !HasSkinTone(e.Text))
                .Select(e => new EmojiCell(e))
                .ToList();
            if (cells.Count == 0)
            {
                continue;
            }

            catalog.Add((title, cells));
            index.AddRange(cells);
        }

        // _catalog last: it is the "ready" flag read by the UI thread.
        _searchIndex = index;
        _catalog = catalog;
    }

    private static bool HasSkinTone(string text)
    {
        for (var i = 0; i < text.Length - 1; i++)
        {
            if (char.IsSurrogatePair(text[i], text[i + 1]))
            {
                var cp = char.ConvertToUtf32(text[i], text[i + 1]);
                if (cp is >= 0x1F3FB and <= 0x1F3FF)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private void ShowAll(bool scroll)
    {
        _recentDirty = false;
        var rows = new List<object>();
        var recentCells = _recent
            .Select(text => EmojiData.LookupByText.TryGetValue(text, out var e) && e.Renderable ? new EmojiCell(e) : null)
            .Where(c => c != null)
            .Cast<EmojiCell>()
            .ToList();

        var recentCategory = _categories[0];
        recentCategory.RowIndex = rows.Count;
        rows.Add(new EmojiHeaderRow("Recent"));
        if (recentCells.Count == 0)
        {
            rows.Add(new EmojiHeaderRow("Emoji you use will show up here"));
        }
        else
        {
            AddRows(rows, recentCells);
        }

        foreach (var (title, cells) in _catalog!)
        {
            var category = _categories.First(c => c.Title == title);
            category.RowIndex = rows.Count;
            rows.Add(new EmojiHeaderRow(title));
            AddRows(rows, cells);
        }

        SetRows(rows);
        if (!scroll)
        {
            return;
        }

        SetActiveCategory(_recent.Count > 0 ? _categories[0] : _categories.ElementAtOrDefault(1));
        if (_recent.Count > 0)
        {
            ScrollToRow(0);
        }
        else if (_categories.Count > 1)
        {
            ScrollToRow(_categories[1].RowIndex);
        }
    }

    private static void AddRows(List<object> rows, IReadOnlyList<EmojiCell> cells)
    {
        for (var i = 0; i < cells.Count; i += Columns)
        {
            rows.Add(new EmojiCellRow(cells.Skip(i).Take(Columns).ToList()));
        }
    }

    private void SetRows(List<object> rows)
    {
        EmojiList.ItemsSource = rows;
    }

    private void ScrollToRow(int row)
    {
        // No forced UpdateLayout() (that stalled the UI): scroll once WPF has laid the list out.
        _pendingScrollRow = row;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _scrollViewer ??= FindScrollViewer(EmojiList);
            if (_pendingScrollRow >= 0 && _scrollViewer != null)
            {
                // ScrollUnit=Item: the vertical offset is measured in rows.
                _scrollViewer.ScrollToVerticalOffset(_pendingScrollRow);
            }

            _pendingScrollRow = -1;
        }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer viewer)
        {
            return viewer;
        }

        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            if (FindScrollViewer(System.Windows.Media.VisualTreeHelper.GetChild(root, i)) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private void SetActiveCategory(EmojiCategory? active)
    {
        foreach (var category in _categories)
        {
            category.IsActive = ReferenceEquals(category, active);
        }
    }

    private void EmojiList_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_categories.Count == 0 || !string.IsNullOrWhiteSpace(SearchBox.Text))
        {
            return;
        }

        var top = (int)Math.Round(e.VerticalOffset);
        var active = _categories.Where(c => c.RowIndex >= 0 && c.RowIndex <= top + 1).OrderByDescending(c => c.RowIndex).FirstOrDefault();
        SetActiveCategory(active ?? _categories[0]);
    }

    private void Category_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: EmojiCategory category })
        {
            return;
        }

        if (!string.IsNullOrEmpty(SearchBox.Text))
        {
            SearchBox.Text = string.Empty;
            _searchDelay.Stop();
            ShowAll(scroll: false);
        }
        else if (_recentDirty)
        {
            ShowAll(scroll: false);
        }

        ScrollToRow(category.RowIndex);
        SetActiveCategory(category);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (_catalog == null)
        {
            return;
        }

        // Wait for a pause in typing instead of rebuilding the grid on every key.
        _searchDelay.Stop();
        _searchDelay.Start();
    }

    private void RunSearch()
    {
        if (_catalog == null)
        {
            return;
        }

        var query = SearchBox.Text.Trim();
        if (query.Length == 0)
        {
            ShowAll(scroll: true);
            return;
        }

        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var matches = _searchIndex!
            .Where(c => words.All(w => c.Name.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(c => c.Name.StartsWith(words[0], StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .Take(300)
            .ToList();
        var rows = new List<object> { new EmojiHeaderRow(matches.Count == 0 ? "No emoji found" : "Search results") };
        AddRows(rows, matches);
        SetRows(rows);
        SetActiveCategory(null);
        ScrollToRow(0);
    }

    private void Row_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is EmojiRowView row && row.CellAt(e.GetPosition(row)) is { } cell)
        {
            e.Handled = true;
            Pick(cell.Text);
        }
    }

    private void Row_MouseRightButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is not EmojiRowView row || row.CellAt(e.GetPosition(row)) is not { HasTones: true } cell)
        {
            return;
        }

        ToneList.ItemsSource = cell.Tones;
        TonePopup.PlacementTarget = row;
        TonePopup.PlacementRectangle = row.CellBounds(cell);
        TonePopup.IsOpen = true;
        e.Handled = true;
    }

    private void Tone_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: EmojiCell cell })
        {
            TonePopup.IsOpen = false;
            Pick(cell.Text);
        }
    }

    private void Pick(string text)
    {
        _recent.Remove(text);
        _recent.Insert(0, text);
        if (_recent.Count > MaxRecent)
        {
            _recent.RemoveRange(MaxRecent, _recent.Count - MaxRecent);
        }

        _recentDirty = true;
        SaveRecent();
        EmojiPicked?.Invoke(this, text);
    }

    /// <summary>Refresh the "Recent" row (call when the picker is reopened).</summary>
    public void RefreshRecent()
    {
        // Only rebuild when an emoji was picked since the list was last built.
        if (_catalog != null && _categories.Count > 0 && _recentDirty && string.IsNullOrWhiteSpace(SearchBox.Text))
        {
            ShowAll(scroll: true);
        }
    }

    private void LoadRecent()
    {
        _recent.AddRange(LoadRecentFile());
    }

    private static IReadOnlyList<string> LoadRecentFile()
    {
        try
        {
            if (File.Exists(RecentPath))
            {
                return File.ReadAllLines(RecentPath).Where(l => l.Length > 0).Take(MaxRecent).ToList();
            }
        }
        catch
        {
            // Recents are a convenience only.
        }

        return Array.Empty<string>();
    }

    private void SaveRecent()
    {
        // Off the UI thread: a slow or roaming AppData folder must not freeze the chat.
        var snapshot = _recent.ToArray();
        _ = Task.Run(() =>
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(RecentPath)!);
                File.WriteAllLines(RecentPath, snapshot);
            }
            catch
            {
                // Ignore: recents are a convenience only.
            }
        });
    }
}

public sealed class EmojiCategory : INotifyPropertyChanged
{
    private bool _isActive;

    public EmojiCategory(string title, string icon)
    {
        Title = title;
        Icon = icon;
    }

    public string Title { get; }
    public string Icon { get; }
    public System.Windows.Media.ImageSource? IconImage => EmojiImageCache.Get(Icon);
    public int RowIndex { get; set; } = -1;

    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive != value)
            {
                _isActive = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsActive)));
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed record EmojiHeaderRow(string Title);

public sealed record EmojiCellRow(IReadOnlyList<EmojiCell> Cells);

public sealed class EmojiCell
{
    public EmojiCell(EmojiData.Emoji emoji)
    {
        Text = emoji.Text;
        Name = emoji.Name ?? string.Empty;
        if (emoji.HasVariations && emoji.VariationList is { Count: > 0 } variations)
        {
            Tones = new[] { this }
                .Concat(variations.Where(v => v.Renderable && v.Text != emoji.Text).Select(v => new EmojiCell(v.Text, v.Name ?? string.Empty)))
                .ToList();
        }
        else
        {
            Tones = Array.Empty<EmojiCell>();
        }
    }

    private EmojiCell(string text, string name)
    {
        Text = text;
        Name = name;
        Tones = Array.Empty<EmojiCell>();
    }

    public string Text { get; }
    public string Name { get; }
    /// <summary>Drawn once and cached; only cells scrolled into view ever ask for it.</summary>
    public System.Windows.Media.ImageSource? Image => EmojiImageCache.Get(Text);
    public IReadOnlyList<EmojiCell> Tones { get; }
    public bool HasTones => Tones.Count > 1;
    public string ToolTip => HasTones ? Name + " (right-click for skin tones)" : Name;
}
