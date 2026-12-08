using System.Windows.Media;
using System.Windows.Threading;

namespace SevenPi.Dashboard;

/// <summary>
/// Emoji.Wpf re-draws the colour glyph layers every time an emoji image is shown (about 3.5 ms
/// per emoji, no caching), and its emoji list takes most of a second to load. Doing both on the UI
/// thread is what made the chat stall when the emoji button was clicked. Here the list is loaded
/// on a background thread, and each emoji is drawn once, frozen and reused after that.
/// </summary>
public static class EmojiImageCache
{
    private static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.Ordinal);
    private static readonly object CatalogSync = new();
    private static Task? _catalogTask;
    private static bool _warming;

    /// <summary>Loads the emoji list off the UI thread (once). Await before using the catalogue.</summary>
    public static Task LoadCatalogAsync()
    {
        lock (CatalogSync)
        {
            return _catalogTask ??= Task.Run(EmojiPicker.BuildCatalog);
        }
    }

    /// <summary>True once the emoji list is ready, so text can be scanned for emoji without a stall.</summary>
    public static bool IsCatalogLoaded => _catalogTask is { IsCompletedSuccessfully: true };

    /// <summary>The rendered emoji, or null if it cannot be drawn. UI thread only.</summary>
    public static ImageSource? Get(string text)
    {
        if (Cache.TryGetValue(text, out var cached))
        {
            return cached;
        }

        ImageSource? source = null;
        try
        {
            var host = new System.Windows.Controls.Image();
            Emoji.Wpf.Image.SetSource(host, text);
            source = host.Source;
            if (source is { CanFreeze: true, IsFrozen: false })
            {
                source.Freeze();
            }
        }
        catch
        {
            // Leave it blank rather than failing the whole picker.
        }

        Cache[text] = source;
        return source;
    }

    /// <summary>
    /// Loads the catalogue in the background, then pre-draws the first screen of the picker in
    /// small idle-time slices, so the first click on the emoji button opens instantly.
    /// </summary>
    public static async void WarmUp(Dispatcher dispatcher)
    {
        if (_warming)
        {
            return;
        }

        _warming = true;
        List<string> queue;
        try
        {
            await LoadCatalogAsync();
            queue = EmojiPicker.WarmUpTexts().Distinct().ToList();
        }
        catch
        {
            return;
        }

        var position = 0;
        void Slice()
        {
            // A handful per slice (~25 ms) so typing never waits on it.
            var end = Math.Min(queue.Count, position + 8);
            for (; position < end; position++)
            {
                Get(queue[position]);
            }

            if (position < queue.Count)
            {
                dispatcher.BeginInvoke(new Action(Slice), DispatcherPriority.ApplicationIdle);
            }
        }

        _ = dispatcher.BeginInvoke(new Action(Slice), DispatcherPriority.ApplicationIdle);
    }
}
