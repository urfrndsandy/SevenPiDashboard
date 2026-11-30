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

    private static List<(string Title, List<EmojiCell> Emoji)>? _catalog;
    private static List<EmojiCell>? _searchIndex;

    private readonly List<EmojiCategory> _categories = new();
    private readonly List<string> _recent = new();
    private List<object> _rows = new();
    private bool _loaded;

    public event EventHandler<string>? EmojiPicked;

    public EmojiPicker()
    {
        InitializeComponent();
        LoadRecent();
    }

    /// <summary>Builds the emoji list on first use (parsing the emoji font takes a moment).</summary>
    public void EnsureLoaded()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        LoadingText.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                BuildCatalog();
                _categories.Clear();
                _categories.Add(new EmojiCategory("Recent", "🕒"));
                _categories.AddRange(_catalog!.Select(c => new EmojiCategory(c.Title, CategoryMap.First(m => m.Title == c.Title).Icon)));
                CategoryBar.ItemsSource = _categories;
                ShowAll();
            }
            catch (Exception ex)
            {
                LoadingText.Text = "Emoji could not be loaded: " + ex.Message;
                return;
            }

            LoadingText.Visibility = Visibility.Collapsed;
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    public void FocusSearch()
    {
        SearchBox.Focus();
    }

    private static void BuildCatalog()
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

        _catalog = catalog;
        _searchIndex = index;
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

    private void ShowAll()
    {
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
        _rows = rows;
        EmojiList.ItemsSource = rows;
    }

    private void ScrollToRow(int row)
    {
        EmojiList.UpdateLayout();
        if (FindScrollViewer(EmojiList) is { } viewer)
        {
            // ScrollUnit=Item: the vertical offset is measured in rows.
            viewer.ScrollToVerticalOffset(row);
        }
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
            SearchBox.Text = string.Empty; // rebuilds the full list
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

        var query = SearchBox.Text.Trim();
        if (query.Length == 0)
        {
            ShowAll();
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

    private void Cell_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: EmojiCell cell })
        {
            Pick(cell.Text);
        }
    }

    private void Cell_RightClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: EmojiCell { HasTones: true } cell } target)
        {
            return;
        }

        ToneList.ItemsSource = cell.Tones;
        TonePopup.PlacementTarget = target;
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

        SaveRecent();
        EmojiPicked?.Invoke(this, text);
    }

    /// <summary>Refresh the "Recent" row (call when the picker is reopened).</summary>
    public void RefreshRecent()
    {
        if (_catalog != null && string.IsNullOrWhiteSpace(SearchBox.Text))
        {
            ShowAll();
        }
    }

    private void LoadRecent()
    {
        try
        {
            if (File.Exists(RecentPath))
            {
                _recent.AddRange(File.ReadAllLines(RecentPath).Where(l => l.Length > 0).Take(MaxRecent));
            }
        }
        catch
        {
            // Recents are a convenience only.
        }
    }

    private void SaveRecent()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(RecentPath)!);
            File.WriteAllLines(RecentPath, _recent);
        }
        catch
        {
            // Ignore: recents are a convenience only.
        }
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
    public IReadOnlyList<EmojiCell> Tones { get; }
    public bool HasTones => Tones.Count > 1;
    public string ToolTip => HasTones ? Name + " (right-click for skin tones)" : Name;
}
