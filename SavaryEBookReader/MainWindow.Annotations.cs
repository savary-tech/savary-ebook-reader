using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SavaryEBookReader.Models;
using SavaryEBookReader.Services;

namespace SavaryEBookReader;

/// <summary>
/// Bookmarks and highlights. This is the same MainWindow class as
/// MainWindow.xaml.cs: "partial" lets one class be split over several files.
/// </summary>
public partial class MainWindow
{
    /// <summary>The open book's bookmarks and highlights (null = no book).</summary>
    private BookAnnotations? _notes;

    /// <summary>Text selected on the page, waiting for a color to be picked.</summary>
    private PageLayout.PageMessage? _pendingSelection;

    /// <summary>A saved highlight that was clicked, for recoloring or removing.</summary>
    private Highlight? _activeHighlight;

    /// <summary>
    /// Set when a note in another chapter is clicked: once that chapter
    /// loads, turn to these characters. (Like _pendingFind for search.)
    /// </summary>
    private (int Start, int End)? _pendingGoTo;

    // =====================================================================
    //  Setup and loading
    // =====================================================================

    /// <summary>Called once from the constructor.</summary>
    private void InitAnnotationsUi()
    {
        // Color the dots in the color bar from HighlightColors (one definition).
        foreach (Button swatch in SwatchPanel.Children.OfType<Button>())
        {
            if (Enum.TryParse(swatch.Tag as string, out HighlightColor color))
            {
                var (r, g, b) = HighlightColors.Rgb(color);
                swatch.Background = new SolidColorBrush(Color.FromRgb(r, g, b));
            }
        }

        // The color bar doesn't follow the window around: close it instead.
        LocationChanged += (_, _) => CloseHighlightBar();
        SizeChanged += (_, _) => CloseHighlightBar();
    }

    /// <summary>Called when a book is opened: load its notes and list them.</summary>
    private void LoadNotes(string bookPath)
    {
        _notes = AnnotationStore.Load(bookPath);
        _notes.BookPath = bookPath;
        _pendingGoTo = null;

        CloseHighlightBar();
        RefreshNotesList();
        BookmarkButton.IsEnabled = true;
        BookmarkButton.IsChecked = false;
    }

    private void SaveNotes()
    {
        if (_notes is not null)
            AnnotationStore.Save(_notes);
    }

    /// <summary>Rebuilds the Notes tab, in reading order.</summary>
    private void RefreshNotesList()
    {
        List<Annotation> items = _notes?.All.ToList() ?? new();
        NotesList.ItemsSource = items;
        NotesEmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // =====================================================================
    //  Keeping the page and the toolbar up to date
    // =====================================================================

    /// <summary>Draws the current chapter's highlights. Call after each chapter load.</summary>
    private async Task ShowChapterHighlightsAsync()
    {
        if (_notes is null || _spineIndex < 0)
            return;

        IEnumerable<Highlight> inChapter = _notes.Highlights.Where(h => h.SpineIndex == _spineIndex);
        await RunScriptAsync(PageLayout.ShowHighlightsScript(inChapter));
    }

    /// <summary>
    /// Called after every page move: fill in the ribbon if this page has
    /// a bookmark, and close the color bar (its position is out of date).
    /// </summary>
    private async Task OnPageMovedForNotesAsync()
    {
        CloseHighlightBar();
        BookmarkButton.IsChecked = (await BookmarksOnCurrentPageAsync()).Count > 0;
    }

    /// <summary>The bookmarks whose first letter is on the spread you're looking at.</summary>
    private async Task<List<Bookmark>> BookmarksOnCurrentPageAsync()
    {
        if (_notes is null || _spineIndex < 0)
            return new();

        int spine = _spineIndex;
        List<Bookmark> inChapter = _notes.Bookmarks.Where(b => b.SpineIndex == spine).ToList();
        if (inChapter.Count == 0)
            return new();

        string? json = await RunScriptAsync(
            PageLayout.OffsetPagesScript(inChapter.Select(b => b.Start).Distinct()));

        // Turned to another chapter while waiting: these answers are stale.
        if (json is null || spine != _spineIndex)
            return new();

        Dictionary<int, int> pages = PageLayout.ParseOffsetPages(json);
        return inChapter
            .Where(b => pages.TryGetValue(b.Start, out int page) && page == _page)
            .ToList();
    }

    // =====================================================================
    //  Bookmarks
    // =====================================================================

    private async void BookmarkButton_Click(object sender, RoutedEventArgs e) => await ToggleBookmarkAsync();

    /// <summary>
    /// Bookmarks the current page, or removes its bookmark if it has one.
    /// (Button and Ctrl+B.)
    /// </summary>
    private async Task ToggleBookmarkAsync()
    {
        if (_book is null || _notes is null || _spineIndex < 0)
            return;

        int spine = _spineIndex;
        List<Bookmark> here = await BookmarksOnCurrentPageAsync();
        if (spine != _spineIndex)
            return;

        if (here.Count > 0)
        {
            foreach (Bookmark bookmark in here)
                _notes.Bookmarks.Remove(bookmark);
        }
        else
        {
            string? json = await RunScriptAsync(PageLayout.CurrentPlaceScript);
            PageLayout.PagePlace? place = json is null ? null : PageLayout.ParsePlace(json);

            // No text on this spread (e.g. a full-page picture): nothing to mark.
            if (place is null || spine != _spineIndex)
            {
                BookmarkButton.IsChecked = false;
                return;
            }

            _notes.Bookmarks.Add(new Bookmark
            {
                SpineIndex = spine,
                Start = place.Start,
                Chapter = BookSearch.ChapterName(_book, spine),
                Text = Snippet(place.Text, 120)
            });
        }

        SaveNotes();
        RefreshNotesList();
        await OnPageMovedForNotesAsync(); // ribbon reflects the new state
    }

    // =====================================================================
    //  Highlights: the color bar
    // =====================================================================

    /// <summary>A JSON message from NotesInputScript (see Core_WebMessageReceived).</summary>
    private void HandleNotesMessage(PageLayout.PageMessage message)
    {
        switch (message.Type)
        {
            case "dismiss":
                CloseHighlightBar();
                break;

            case "selection":
                if (_notes is null || _spineIndex < 0)
                    return;
                _pendingSelection = message;
                _activeHighlight = null;
                ShowHighlightBar(message, canRemove: false);
                break;

            case "highlight":
                if (_notes is null || !Guid.TryParse(message.Id, out Guid id))
                    return;
                _activeHighlight = _notes.Highlights.FirstOrDefault(h => h.Id == id);
                if (_activeHighlight is null)
                    return;
                _pendingSelection = null;
                ShowHighlightBar(message, canRemove: true);
                break;
        }
    }

    /// <summary>
    /// Opens the color bar just above the text (or below it, if there's no
    /// room above). Page coordinates are in CSS pixels; WPF works in its own
    /// units, which match CSS pixels at 100% zoom, hence * ZoomFactor.
    /// </summary>
    private void ShowHighlightBar(PageLayout.PageMessage message, bool canRemove)
    {
        RemoveHighlightPanel.Visibility = canRemove ? Visibility.Visible : Visibility.Collapsed;

        // Measure the bar first: its size decides where it fits.
        var bar = (FrameworkElement)HighlightPopup.Child;
        bar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Size size = bar.DesiredSize;

        double zoom = Viewer.ZoomFactor;
        double left = message.Left * zoom;
        double above = message.Top * zoom - size.Height;
        double below = message.Bottom * zoom + 6;

        HighlightPopup.HorizontalOffset = Math.Clamp(left, 0, Math.Max(0, Viewer.ActualWidth - size.Width));
        HighlightPopup.VerticalOffset = above >= 0 ? above : below;

        // Close and reopen so a bar that's already open jumps to the new spot.
        HighlightPopup.IsOpen = false;
        HighlightPopup.IsOpen = true;
    }

    private void CloseHighlightBar()
    {
        HighlightPopup.IsOpen = false;
        _pendingSelection = null;
        _activeHighlight = null;
    }

    /// <summary>A color dot: highlight the selection, or recolor the clicked highlight.</summary>
    private async void HighlightColor_Click(object sender, RoutedEventArgs e)
    {
        if (_book is null || _notes is null
            || sender is not Button { Tag: string tag }
            || !Enum.TryParse(tag, out HighlightColor color))
            return;

        if (_activeHighlight is not null)
        {
            _activeHighlight.Color = color;
        }
        else if (_pendingSelection is { } selection && _spineIndex >= 0)
        {
            _notes.Highlights.Add(new Highlight
            {
                SpineIndex = _spineIndex,
                Start = selection.Start,
                End = selection.End,
                Color = color,
                Chapter = BookSearch.ChapterName(_book, _spineIndex),
                Text = Snippet(selection.Text ?? "", 2000)
            });

            // The new color should show, not the blue selection on top of it.
            await RunScriptAsync("window.getSelection().removeAllRanges()");
        }
        else
        {
            return;
        }

        CloseHighlightBar();
        SaveNotes();
        RefreshNotesList();
        await ShowChapterHighlightsAsync();
    }

    private async void RemoveHighlight_Click(object sender, RoutedEventArgs e)
    {
        if (_notes is null || _activeHighlight is null)
            return;

        _notes.Highlights.Remove(_activeHighlight);

        CloseHighlightBar();
        SaveNotes();
        RefreshNotesList();
        await ShowChapterHighlightsAsync();
    }

    // =====================================================================
    //  The Notes tab
    // =====================================================================

    /// <summary>Clicking a note: turn to it (loading its chapter first if needed).</summary>
    private async void NotesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_book is null || NotesList.SelectedItem is not Annotation note)
            return;

        // Unselect right away, so clicking the same note again jumps again.
        NotesList.SelectedItem = null;

        int end = note is Highlight highlight ? highlight.End : note.Start + 1;

        if (note.SpineIndex == _spineIndex && !_loadingChapter)
        {
            await RunScriptAsync(PageLayout.GoToOffsetScript(note.Start, end));
            await MovePageAsync(PageMove.Keep);
        }
        else
        {
            _pendingGoTo = (note.Start, end);
            _pendingFind = null;
            _openAtEnd = false;
            _restoreProgress = null;
            GoToSpine(note.SpineIndex);
        }
    }

    /// <summary>
    /// After a chapter loads: if a note in it was clicked, turn to it.
    /// Returns true if it did (so NavigationCompleted skips its usual move).
    /// </summary>
    private async Task<bool> TryFinishPendingGoToAsync()
    {
        if (_pendingGoTo is not var (start, end))
            return false;

        _pendingGoTo = null;
        await RunScriptAsync(PageLayout.GoToOffsetScript(start, end));
        await MovePageAsync(PageMove.Keep);
        return true;
    }

    /// <summary>The × on a row: delete that bookmark or highlight.</summary>
    private async void DeleteNoteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_notes is null || sender is not FrameworkElement { DataContext: Annotation note })
            return;

        if (note is Bookmark bookmark)
            _notes.Bookmarks.Remove(bookmark);
        else if (note is Highlight highlight)
            _notes.Highlights.Remove(highlight);

        SaveNotes();
        RefreshNotesList();

        // If it was in the chapter on screen, update the page and the ribbon.
        if (note.SpineIndex == _spineIndex)
        {
            await ShowChapterHighlightsAsync();
            await OnPageMovedForNotesAsync();
        }
    }

    // =====================================================================
    //  Helpers
    // =====================================================================

    /// <summary>
    /// Text for the Notes tab: whitespace collapsed, and cut at a word
    /// boundary with "…" if longer than max.
    /// </summary>
    private static string Snippet(string text, int max)
    {
        string flat = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (flat.Length <= max)
            return flat;

        int cut = flat.LastIndexOf(' ', max);
        if (cut < max / 2)
            cut = max; // one very long word: cut mid-word
        return flat[..cut] + "…";
    }
}