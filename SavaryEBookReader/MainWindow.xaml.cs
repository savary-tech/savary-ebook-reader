using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;
using SavaryEBookReader.Models;
using SavaryEBookReader.Services;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;

namespace SavaryEBookReader;

public partial class MainWindow : Window
{
    /// <summary>The fake address the book is served from (see BookServer).</summary>
    private const string BookHost = BookServer.Host;

    private EpubBook? _book;      // the open book, or null
    private string? _bookPath;    // the .epub file it came from
    private int _spineIndex = -1; // which chapter (spine item) is showing

    private int _page;            // current page within the chapter (0-based)
    private int _pageCount;       // pages in the current chapter

    /// <summary>
    /// Set when "Previous" crosses into the previous chapter:
    /// once it loads, jump to its last page instead of its first.
    /// </summary>
    private bool _openAtEnd;

    /// <summary>
    /// Set when opening a book with a saved position: once its chapter
    /// loads, go to this fraction of the chapter instead of the first page.
    /// </summary>
    private double? _restoreProgress;

    /// <summary>
    /// True while a new chapter is loading. Page turns are ignored until it's done,
    /// so holding down an arrow key can't skip through several chapters at once.
    /// </summary>
    private bool _loadingChapter;

    /// <summary>Used to wait until resizing stops before re-aligning pages.</summary>
    private int _resizeCounter;
    /// <summary>
    /// True while the app itself is changing the TOC selection (highlighting the current chapter). TocList_SelectionChanged ignores those changes;
    /// only clicks by the user should navigate.
    /// </summary>

    private bool _syncingToc;
    /// <summary>True once WebView2 is set up and books can be opened.
    /// And a book handed over by another copy before we were ready. Opened at the end of MainWindow_Loaded.
    /// </summary>
    private bool _ready;
    private string? _pendingFile;

    /// <summary>
    /// Lets only one restyle run at a time. Clicking A+ three times quickly would otherwise start three overlapping remember/restyle/move runs.
    /// </summary>
    private readonly SemaphoreSlim _restyleLock = new(1, 1);

    /// <summary>Cancels a running search when a new one starts.</summary>
    private CancellationTokenSource? _searchCts;
    /// <summary>The text the current results were found with (the box may have changed since).</summary>

    private string? _searchQuery;
    /// <summary>
    /// Set when a search result is in another chapter: once that chapter loads, find and highlight this match and turn to its page.
    /// </summary>
    private (string Query, int Occurrence)? _pendingFind;

    public MainWindow()
    {
        // Read the saved theme BEFORE building the window: the XAML's
        // IsChecked="True" on the sun button switches to Light (and saves it)
        // while the window is being built.
        ReaderTheme savedTheme = SettingsStore.Current.Theme;

        InitializeComponent();

        RestoreWindowSize();

        // Now select the saved theme's button; its Checked event applies the theme.
        RadioButton themeButton = savedTheme switch
        {
            ReaderTheme.Dark => DarkThemeButton,
            ReaderTheme.Paper => PaperThemeButton,
            _ => LightThemeButton,
        };
        themeButton.IsChecked = true;

        // Can't open a book until WebView2 is ready (see MainWindow_Loaded).
        OpenButton.IsEnabled = false;
        RecentButton.IsEnabled = false;
        Loaded += MainWindow_Loaded;

        // The title bar can only be colored once the native window exists.
        SourceInitialized += (_, _) => ApplyTitleBarColors();

        // Arrow keys, Page Up/Down, Home/End.
        PreviewKeyDown += Window_PreviewKeyDown;

        // Side panel starts on Contents. (Set here, not in XAML: the tab's Checked handler needs both panels to exist already.)
        ContentsTab.IsChecked = true;
        InitAnnotationsUi();
        InitSidePanelUi();

        // Fill the font menu and highlight the current choice.
        FontList.ItemsSource = ThemeManager.Fonts;
        FontList.SelectedItem = ThemeManager.CurrentFont;
        UpdateTextSettingsUi();

        // Restyle the page whenever the theme or font changes.
        ThemeManager.ThemeChanged += ApplyThemeToViewer;
        ApplyThemeToViewer();
    }

    // =====================================================================
    //  Startup / shutdown
    // =====================================================================

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            // Store WebView2's cache in %LOCALAPPDATA% instead of next to the .exe,
            // so the app works even if it's installed somewhere read-only.
            Viewer.CreationProperties = new CoreWebView2CreationProperties
            {
                UserDataFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SavaryEBookReader", "WebView2")
            };

            await Viewer.EnsureCoreWebView2Async();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            StatusText.Text = "WebView2 runtime not found";
            MessageBox.Show(this,
                "The Microsoft Edge WebView2 Runtime is not installed.\n\n" +
                "Install the \"Evergreen\" runtime from Microsoft and restart the app.",
                "Savary EBook Reader", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        CoreWebView2 core = Viewer.CoreWebView2;

        // Scripts are ON so our wheel listener can run, but the book's own. scripts are still blocked by the Content-Security-Policy header
        // that BookServer adds to every file.
        core.Settings.IsScriptEnabled = true;
        core.Settings.IsWebMessageEnabled = true;
        core.Settings.IsStatusBarEnabled = false;

        // Every request for https://book.example/... is answered by BookServer.
        core.AddWebResourceRequestedFilter(BookServer.UrlFilter, CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += Core_WebResourceRequested;

        core.NavigationStarting += Core_NavigationStarting;
        core.NewWindowRequested += Core_NewWindowRequested;
        core.DOMContentLoaded += Core_DOMContentLoaded;
        core.SourceChanged += Core_SourceChanged;
        core.WebMessageReceived += Core_WebMessageReceived;
        Viewer.NavigationCompleted += Viewer_NavigationCompleted;
        Viewer.SizeChanged += Viewer_SizeChanged;

        OpenButton.IsEnabled = true;
        RecentButton.IsEnabled = true;
        _ready = true;

        // A book Windows asked us to open (double-click, "Open with"), or one
        // another copy handed over while we were starting, wins over the last book.
        string? requested = _pendingFile ?? App.StartupFile;
        _pendingFile = null;
        if (requested is not null)
        {
            await OpenBookAsync(requested);
            return;
        }

        // Pick up where you left off: reopen the last book, if it's still there.
        RecentBook? last = SettingsStore.Current.RecentBooks.FirstOrDefault();
        if (last is not null && File.Exists(last.Path))
            await OpenBookAsync(last.Path, quiet: true);
    }

    // =====================================================================
    //  Books handed over by another copy of the app
    // =====================================================================

    /// <summary>
    /// Called (on the UI thread) when a second copy was started, e.g. by
    /// double-clicking an .epub while the reader is already open.
    /// path = the book to open, or null for "just come to the front".
    /// </summary>
    public async void ReceiveFromOtherCopy(string? path)
    {
        BringToFront();

        if (path is null)
            return;

        // Still starting up: MainWindow_Loaded will open it when ready.
        if (!_ready)
        {
            _pendingFile = path;
            return;
        }

        FontPopup.IsOpen = false;
        RecentPopup.IsOpen = false;

        await OpenBookAsync(path);
    }

    /// <summary>
    /// Restores the window if it's minimized and puts it in front of other windows.
    /// </summary>
    private void BringToFront()
    {
        // SC_RESTORE puts it back the way it was, maximized included.
        // (Setting WindowState = Normal would un-maximize it.)
        if (WindowState == WindowState.Minimized)
            SystemCommands.RestoreWindow(this);

        Activate();

        // Briefly "always on top": a reliable nudge to the front of the stack
        // if Windows didn't let Activate() bring the window forward.
        Topmost = true;
        Topmost = false;
    }

    protected override void OnClosed(EventArgs e)
    {
        SaveWindowSize();

        // ThemeManager is static and lives as long as the app;
        // unsubscribe so it doesn't keep calling a closed window.
        ThemeManager.ThemeChanged -= ApplyThemeToViewer;

        Viewer.Dispose(); // shut down the browser so it lets go of the files
        if (_book is not null)
            EpubParser.Close(_book);

        base.OnClosed(e);
    }

    /// <summary>
    /// Uses the saved window size, kept within the screen in case the
    /// monitor got smaller since last time.
    /// </summary>
    private void RestoreWindowSize()
    {
        AppSettings s = SettingsStore.Current;
        Rect screen = SystemParameters.WorkArea;

        Width = Math.Min(Math.Max(s.WindowWidth, 640), screen.Width);
        Height = Math.Min(Math.Max(s.WindowHeight, 480), screen.Height);

        if (s.WindowMaximized)
            WindowState = WindowState.Maximized;
    }

    /// <summary>
    /// Saves the window size. When maximized, saves the size it will
    /// return to when un-maximized (RestoreBounds), not the screen size.
    /// </summary>
    private void SaveWindowSize()
    {
        AppSettings s = SettingsStore.Current;
        Rect bounds = WindowState == WindowState.Normal
            ? new Rect(Left, Top, Width, Height)
            : RestoreBounds;

        if (!bounds.IsEmpty)
        {
            s.WindowWidth = bounds.Width;
            s.WindowHeight = bounds.Height;
        }
        s.WindowMaximized = WindowState == WindowState.Maximized;

        SettingsStore.Save();
    }

    // =====================================================================
    //  Serving the book
    // =====================================================================

    private void Core_WebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        e.Response = BookServer.Respond(Viewer.CoreWebView2.Environment, _book, e.Request.Uri);
    }

    // =====================================================================
    //  Talking to the page
    // =====================================================================

    /// <summary>
    /// Runs a script in the page and returns its result as JSON,
    /// or null if there's no page or the browser is busy/closing.
    /// </summary>
    private async Task<string?> RunScriptAsync(string script)
    {
        try
        {
            if (Viewer.CoreWebView2 is null || _book is null)
                return null;

            return await Viewer.CoreWebView2.ExecuteScriptAsync(script);
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException or ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Inserts the theme + font + layout CSS. With prepare = true (new page),
    /// also un-justifies the text and starts the wheel listener. All in ONE
    /// script, so it's guaranteed to finish before any page-turn script.
    /// </summary>
    private Task<string?> StylePageAsync(bool prepare)
    {
        string script = ThemeManager.PageStyleScript();
        if (prepare)
            script += "\n" + PageLayout.PrepareScript
                    + "\n" + PageLayout.InputScript
                    + "\n" + PageLayout.NotesInputScript;

        return RunScriptAsync(script);
    }

    /// <summary>
    /// Moves within the chapter, updates the buttons and the label,
    /// and saves the new reading position.
    /// progress is only used by PageMove.Restore.
    /// </summary>
    private async Task<PageState?> MovePageAsync(PageMove move, double progress = 0)
    {
        string? json = await RunScriptAsync(PageLayout.MoveScript(move, progress));
        if (json is null)
            return null;

        PageState? state = PageLayout.ParseState(json);
        if (state is not null)
        {
            _page = state.Page;
            _pageCount = state.Pages;
            UpdateNavigationUi();
            SaveReadingPosition();
            await SyncTocSelectionAsync();
            await OnPageMovedForNotesAsync();
        }
        return state;
    }

    /// <summary>
    /// Saves "chapter + fraction of the chapter" for the open book.
    /// page ÷ pages: page 3 of 10 -> 0.3.
    /// </summary>
    private void SaveReadingPosition()
    {
        if (_bookPath is null || _spineIndex < 0 || _pageCount <= 0)
            return;

        SettingsStore.SavePosition(_bookPath, _spineIndex, (double)_page / _pageCount);
    }

    /// <summary>
    /// Messages from the wheel listener in the page: "next" or "prev".
    /// </summary>
    private async void Core_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        // Only accept messages from the book's pages.
        if (!Uri.TryCreate(e.Source, UriKind.Absolute, out Uri? source) ||
            !source.Host.Equals(BookHost, StringComparison.OrdinalIgnoreCase))
            return;

        string message;
        try
        {
            message = e.TryGetWebMessageAsString();
        }
        catch (ArgumentException)
        {
            return; // not a plain string: not ours
        }

        if (message == "next")
            await GoNextAsync();
        else if (message == "prev")
            await GoPrevAsync();
        else if (message.StartsWith('{') && PageLayout.ParseMessage(message) is { } notesMessage)
            HandleNotesMessage(notesMessage); // selection / highlight click / dismiss
    }

    // =====================================================================
    //  Themes
    // =====================================================================

    /// <summary>
    /// One handler for all three theme buttons: work out which was clicked,
    /// apply it, and remember it for next time.
    /// </summary>
    private void ThemeButton_Checked(object sender, RoutedEventArgs e)
    {
        ReaderTheme theme =
            sender == DarkThemeButton ? ReaderTheme.Dark :
            sender == PaperThemeButton ? ReaderTheme.Paper :
                                         ReaderTheme.Light;

        ThemeManager.Apply(theme);

        SettingsStore.Current.Theme = theme;
        SettingsStore.Save();
    }

    /// <summary>
    /// Brings the page in line with the current theme, font, text size and margins.
    /// Anything but a color change reflows the text, so remember the first letter
    /// on the spread beforehand and turn to wherever it ended up.
    /// </summary>
    private async void ApplyThemeToViewer()
    {
        // Title bar follows the theme too.
        ApplyTitleBarColors();

        // Color shown before a page paints and behind pages with no background.
        // Setting it avoids a white flash in Dark mode.
        System.Windows.Media.Color bg = ThemeManager.Palette.PageBackground;
        Viewer.DefaultBackgroundColor = System.Drawing.Color.FromArgb(bg.R, bg.G, bg.B);

        await _restyleLock.WaitAsync();
        try
        {
            await RunScriptAsync(PageLayout.RememberPlaceScript);
            await StylePageAsync(prepare: false);
            await MovePageAsync(PageMove.Keep);
        }
        finally
        {
            _restyleLock.Release();
        }
    }

    /// <summary>
    /// Makes the title bar match the toolbar under it: same brown
    /// background, same text color, and a brown (not gold) border.
    /// </summary>
    private void ApplyTitleBarColors()
    {
        ThemePalette p = ThemeManager.Palette;
        TitleBar.Apply(this,
            background: p.ChromeBackground,
            text: p.ChromeForeground,
            border: p.ChromeBackground);
    }

    /// <summary>Every new page gets styled as soon as its content has loaded.</summary>
    private async void Core_DOMContentLoaded(object? sender, CoreWebView2DOMContentLoadedEventArgs e)
    {
        await StylePageAsync(prepare: true);
    }

    // =====================================================================
    //  Fonts
    // =====================================================================

    private void FontButton_Click(object sender, RoutedEventArgs e)
    {
        FontPopup.IsOpen = true;
    }

    /// <summary>
    /// While the menu is open, the A button ignores clicks. Otherwise clicking it
    /// to close the menu would close it (click outside) and then instantly reopen it
    /// (button Click).
    /// </summary>
    private void FontPopup_Opened(object? sender, EventArgs e)
    {
        FontButton.IsHitTestVisible = false;
    }

    private void FontPopup_Closed(object? sender, EventArgs e)
    {
        FontButton.IsHitTestVisible = true;
    }

    private void FontList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FontList.SelectedItem is FontChoice font && font != ThemeManager.CurrentFont)
        {
            ThemeManager.SetFont(font); // raises ThemeChanged -> ApplyThemeToViewer -> page restyled

            SettingsStore.Current.FontName = font.Name;
            SettingsStore.Save();
        }

        FontPopup.IsOpen = false;
    }

    // =====================================================================
    //  Text size and margins (in the font menu)
    // =====================================================================

    private void TextSmallerButton_Click(object sender, RoutedEventArgs e) => ChangeTextSize(-1);

    private void TextBiggerButton_Click(object sender, RoutedEventArgs e) => ChangeTextSize(+1);

    /// <summary>
    /// One step smaller (-1) or bigger (+1). The menu stays open,
    /// so you can click several times and watch the page change.
    /// </summary>
    private void ChangeTextSize(int direction)
    {
        ThemeManager.StepTextSize(direction); // raises ThemeChanged -> page restyled

        SettingsStore.Current.TextSize = ThemeManager.CurrentTextSize;
        SettingsStore.Save();

        UpdateTextSettingsUi();
    }

    private void MarginButton_Checked(object sender, RoutedEventArgs e)
    {
        PageMargins margins =
            sender == MarginNarrowButton ? PageMargins.Narrow :
            sender == MarginWideButton ? PageMargins.Wide :
            PageMargins.Normal;

        // Also fires when UpdateTextSettingsUi selects the button: nothing to do then.
        if (margins == ThemeManager.CurrentMargins)
            return;

        ThemeManager.SetMargins(margins); // raises ThemeChanged -> page restyled

        SettingsStore.Current.Margins = margins;
        SettingsStore.Save();
    }

    /// <summary>
    /// Shows the current size ("120%"), greys out A− / A+ at either end,
    /// and selects the current margin button.
    /// </summary>
    private void UpdateTextSettingsUi()
    {
        TextSizeLabel.Text = $"{ThemeManager.CurrentTextSize}%";
        TextSmallerButton.IsEnabled = ThemeManager.CanShrinkText;
        TextBiggerButton.IsEnabled = ThemeManager.CanGrowText;

        RadioButton marginButton = ThemeManager.CurrentMargins switch
        {
            PageMargins.Narrow => MarginNarrowButton,
            PageMargins.Wide => MarginWideButton,
            _ => MarginNormalButton,
        };
        marginButton.IsChecked = true;
    }

    // =====================================================================
    //  Side panel tabs and search
    // =====================================================================

    private void PanelTab_Checked(object sender, RoutedEventArgs e)
    {
        TocList.Visibility = sender == ContentsTab ? Visibility.Visible : Visibility.Collapsed;
        SearchPanel.Visibility = sender == SearchTab ? Visibility.Visible : Visibility.Collapsed;
        NotesPanel.Visibility = sender == NotesTab ? Visibility.Visible : Visibility.Collapsed;

        if (sender == SearchTab)
            FocusSearchBox();
    }

    private void FocusSearchBox()
    {
        // The box may have only just become visible: wait until WPF has
        // laid it out, then focus it and select any old text to type over.
        Dispatcher.InvokeAsync(() =>
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        }, DispatcherPriority.Input);
    }

    private async void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await RunSearchAsync();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            SearchBox.Clear(); // TextChanged does the rest
        }
    }

    private async void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        // Emptied the box: clear the results and the highlight on the page.
        if (SearchBox.Text.Length == 0)
        {
            ResetSearch();
            await RunScriptAsync(PageLayout.ClearSearchScript);
        }
    }

    /// <summary>Searches the whole book (on a background thread) and lists the results.</summary>
    private async Task RunSearchAsync()
    {
        if (_book is null)
        {
            SearchStatus.Text = "Open a book first.";
            return;
        }

        string query = SearchBox.Text.Trim();
        if (query.Length < BookSearch.MinQueryLength)
        {
            SearchStatus.Text = $"Type at least {BookSearch.MinQueryLength} characters.";
            return;
        }

        // Stop a search that's still running, and start fresh.
        _searchCts?.Cancel();
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        EpubBook book = _book;

        SearchStatus.Text = "Searching…";
        SearchResultsList.ItemsSource = null;
        await RunScriptAsync(PageLayout.ClearSearchScript);

        List<SearchResult> results;
        try
        {
            results = await Task.Run(() => BookSearch.Search(book, query, cts.Token), cts.Token);
        }
        catch (OperationCanceledException)
        {
            return; // a newer search replaced this one
        }

        // A newer search started, or another book was opened, while we searched.
        if (cts != _searchCts || book != _book)
            return;

        _searchQuery = query;
        SearchResultsList.ItemsSource = results;
        SearchStatus.Text = results.Count switch
        {
            0 => $"No results for “{query}”.",
            1 => "1 result",
            >= BookSearch.MaxResults => $"First {BookSearch.MaxResults} results. Try a longer phrase.",
            _ => $"{results.Count} results",
        };
    }

    private async void SearchResultsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_book is null || _searchQuery is null
            || SearchResultsList.SelectedItem is not SearchResult result)
            return;

        if (result.SpineIndex == _spineIndex && !_loadingChapter)
        {
            // Same chapter: highlight it and turn to its page right away.
            await RunScriptAsync(PageLayout.FindScript(_searchQuery, result.Occurrence));
            await MovePageAsync(PageMove.Keep);
        }
        else
        {
            // Another chapter: load it; NavigationCompleted finishes the job.
            _pendingFind = (_searchQuery, result.Occurrence);
            _openAtEnd = false;
            _restoreProgress = null;
            GoToSpine(result.SpineIndex);
        }
    }

    /// <summary>Back to an empty search (new book, or the box was cleared).</summary>
    private void ResetSearch()
    {
        _searchCts?.Cancel();
        _searchCts = null;
        _searchQuery = null;
        _pendingFind = null;
        SearchResultsList.ItemsSource = null;
        SearchStatus.Text = "Type a word or phrase, then press Enter.";
    }

    // =====================================================================
    //  Recent books
    // =====================================================================

    private void RecentButton_Click(object sender, RoutedEventArgs e)
    {
        // A fresh copy of the list each time, so titles and "% read" are up to date.
        RecentList.ItemsSource = SettingsStore.Current.RecentBooks.ToList();

        bool hasBooks = RecentList.Items.Count > 0;
        RecentList.Visibility = hasBooks ? Visibility.Visible : Visibility.Collapsed;
        RecentEmptyText.Visibility = hasBooks ? Visibility.Collapsed : Visibility.Visible;

        RecentPopup.IsOpen = true;
    }

    /// <summary>Same trick as the font menu: ignore the button while its menu is open.</summary>
    private void RecentPopup_Opened(object? sender, EventArgs e)
    {
        RecentButton.IsHitTestVisible = false;
    }

    private void RecentPopup_Closed(object? sender, EventArgs e)
    {
        RecentButton.IsHitTestVisible = true;
    }

    private async void RecentList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RecentList.SelectedItem is not RecentBook entry)
            return;

        RecentPopup.IsOpen = false;

        // Already reading this one? Nothing to do.
        if (_bookPath is not null && SettingsStore.FindRecent(_bookPath) == entry)
            return;

        await OpenBookAsync(entry.Path);
    }

    // =====================================================================
    //  Opening a book
    // =====================================================================

    private async void OpenButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open EPUB",
            Filter = "EPUB books (*.epub)|*.epub|All files (*.*)|*.*"
        };
        if (dialog.ShowDialog(this) == true)
            await OpenBookAsync(dialog.FileName);
    }

    /// <summary>
    /// Opens a book from a file and shows it at its saved position (if any).
    /// quiet = true (used at startup): no error pop-ups, and a missing file
    /// stays in the Recent list (it might be on a drive that isn't plugged in).
    /// </summary>
    private async Task OpenBookAsync(string path, bool quiet = false)
    {
        if (!File.Exists(path))
        {
            if (!quiet)
            {
                MessageBox.Show(this,
                    $"This book can't be found anymore:\n\n{path}\n\nIt has been removed from the Recent list.",
                    "Open EPUB", MessageBoxButton.OK, MessageBoxImage.Warning);
                SettingsStore.Forget(path);
            }
            return;
        }

        StatusText.Text = "Opening…";
        OpenButton.IsEnabled = false;
        RecentButton.IsEnabled = false;

        EpubBook newBook;
        try
        {
            // Unzipping can take a moment: do it off the UI thread so the window doesn't freeze.
            newBook = await Task.Run(() => EpubParser.Open(path));
        }
        catch (Exception ex)
        {
            if (!quiet)
            {
                MessageBox.Show(this, $"Couldn't open this book:\n\n{ex.Message}",
                    "Open EPUB", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            StatusText.Text = _book is null ? "No book open" : DescribeBook(_book);
            return;
        }
        finally
        {
            OpenButton.IsEnabled = true;
            RecentButton.IsEnabled = true;
        }

        // Move it to the top of Recent and get its saved position.
        RecentBook entry = SettingsStore.RememberOpened(path, newBook);

        EpubBook? oldBook = _book;
        _bookPath = path;
        ShowBook(newBook, entry.SpineIndex, entry.ChapterProgress);

        if (oldBook is not null)
            EpubParser.Close(oldBook); // delete the previous book's temp folder
    }

    /// <summary>
    /// Displays a book, starting at the given chapter and fraction of it.
    /// </summary>
    private void ShowBook(EpubBook book, int spineIndex, double chapterProgress)
    {
        // BookServer reads _book on every request, so switching books = replacing it.
        _book = book;
        _spineIndex = -1;
        _page = 0;
        _pageCount = 0;
        _openAtEnd = false;
        _restoreProgress = chapterProgress > 0 ? chapterProgress : null;

        Title = $"{book.Title} - Savary EBook Reader";
        StatusText.Text = DescribeBook(book);
        TocList.ItemsSource = book.Toc;
        ResetSearch();

        // This book's bookmarks and highlights.
        if (_bookPath is not null)
            LoadNotes(_bookPath);

        GoToSpine(Math.Clamp(spineIndex, 0, book.Spine.Count - 1));
    }

    private static string DescribeBook(EpubBook book) =>
        string.IsNullOrEmpty(book.Author) ? book.Title : $"{book.Title} — {book.Author}";

    // =====================================================================
    //  Navigation
    // =====================================================================

    private async void NextButton_Click(object sender, RoutedEventArgs e) => await GoNextAsync();

    private async void PrevButton_Click(object sender, RoutedEventArgs e) => await GoPrevAsync();

    /// <summary>Next spread; at the end of a chapter, the next chapter.</summary>
    private async Task GoNextAsync()
    {
        if (_loadingChapter)
            return;

        PageState? state = await MovePageAsync(PageMove.Next);

        if (state is { Moved: false })
            GoToSpine(_spineIndex + 1);
    }

    /// <summary>Previous spread; at the start of a chapter, the LAST page of the previous one.</summary>
    private async Task GoPrevAsync()
    {
        if (_loadingChapter)
            return;

        PageState? state = await MovePageAsync(PageMove.Prev);

        if (state is { Moved: false } && _spineIndex > 0)
        {
            _openAtEnd = true;
            GoToSpine(_spineIndex - 1);
        }
    }

    /// <summary>
    /// Keyboard paging. Works whether the focus is on the page or the toolbar
    /// (WebView2 passes non-typing keys like arrows back to WPF).
    /// </summary>
    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Ctrl+F: jump to the search box, from anywhere and opens the side panel first if it's hidden.
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            await OpenSearchAsync();
            return;
        }

        if (_book is null)
            return;

        // Ctrl+B: bookmark this page (or remove its bookmark).
        if (e.Key == Key.B && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            await ToggleBookmarkAsync();
            return;
        }

        // Escape closes the highlight color bar.
        if (e.Key == Key.Escape && HighlightPopup.IsOpen)
        {
            e.Handled = true;
            CloseHighlightBar();
            return;
        }

        // Let the table of contents, the search and notes panels, and the menus
        // use the arrow keys (and Home/End) themselves.
        if (TocList.IsKeyboardFocusWithin || SearchPanel.IsKeyboardFocusWithin
            || NotesPanel.IsKeyboardFocusWithin
            || FontPopup.IsOpen || RecentPopup.IsOpen)
            return;

        switch (e.Key)
        {
            case Key.Right:
            case Key.Down:
            case Key.PageDown:
                e.Handled = true;
                await GoNextAsync();
                break;

            case Key.Left:
            case Key.Up:
            case Key.PageUp:
                e.Handled = true;
                await GoPrevAsync();
                break;

            case Key.Home:
                e.Handled = true;
                await MovePageAsync(PageMove.First);
                break;

            case Key.End:
                e.Handled = true;
                await MovePageAsync(PageMove.Last);
                break;
        }
    }

    private void TocList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // The app just highlighted the current chapter: not a click, don't navigate.
        if (_syncingToc)
            return;

        if (TocList.SelectedItem is TocEntry entry)
            Navigate(entry.Href);
    }

    private void GoToSpine(int index)
    {
        if (_book is null || index < 0 || index >= _book.Spine.Count)
            return;

        _loadingChapter = true;
        Navigate(_book.Spine[index].Href);
    }

    private void Navigate(string href)
    {
        Viewer.CoreWebView2.Navigate($"https://{BookHost}/{href}");
    }

    /// <summary>
    /// Runs after every chapter load, however it happened (button, TOC, or
    /// a link inside the book). Works out which chapter is showing, then
    /// turns to the right page: the last one (after "Previous"), a saved
    /// position (just opened the book), the one holding the #anchor
    /// (TOC entries), or the first.
    /// </summary>
    private async void Viewer_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        _loadingChapter = false;

        if (_book is null || Viewer.Source is null)
            return;
        if (!Viewer.Source.Host.Equals(BookHost, StringComparison.OrdinalIgnoreCase))
            return;

        string current = Uri.UnescapeDataString(Viewer.Source.AbsolutePath.TrimStart('/'));

        int index = _book.Spine.FindIndex(s =>
            Uri.UnescapeDataString(s.Href).Equals(current, StringComparison.OrdinalIgnoreCase));

        if (index >= 0)
            _spineIndex = index;

        // Draw this chapter's saved highlights.
        await ShowChapterHighlightsAsync();

        // A bookmark or highlight in this chapter was clicked in the Notes tab.
        if (await TryFinishPendingGoToAsync())
            return;

        if (_openAtEnd)
        {
            _openAtEnd = false;
            await MovePageAsync(PageMove.Last);
        }
        else if (_restoreProgress is double progress)
        {
            _restoreProgress = null;
            await MovePageAsync(PageMove.Restore, progress);
        }
        else if (_pendingFind is var (query, occurrence))
        {
            // A search result in this chapter was clicked: highlight it, go to its page.
            _pendingFind = null;
            await RunScriptAsync(PageLayout.FindScript(query, occurrence));
            await MovePageAsync(PageMove.Keep);
        }
        else
        {
            await MovePageAsync(PageMove.Anchor);
        }
    }

    /// <summary>
    /// A TOC entry pointing elsewhere in the SAME chapter doesn't reload the
    /// page; only the #anchor changes. Turn to the page that holds it.
    /// </summary>
    private async void Core_SourceChanged(object? sender, CoreWebView2SourceChangedEventArgs e)
    {
        if (!e.IsNewDocument)
            await MovePageAsync(PageMove.Anchor);
    }


    /// <summary>
    /// Resizing the window (or dragging the splitter) changes the page width,
    /// so pages need re-aligning. This fires many times per second while
    /// dragging, so wait until it's been still for 150 ms.
    /// Showing or hiding the side panel asks for its place to be kept (_keepPlaceOnResize): turn to the page where the remembered letter
    /// landed, not just the nearest page.
    /// </summary>
    private async void Viewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        int myTurn = ++_resizeCounter;
        await Task.Delay(150);

        if (myTurn != _resizeCounter) // a newer resize came in: let that one handle it
            return;

        PageMove move = _keepPlaceOnResize ? PageMove.Keep : PageMove.Snap;
        _keepPlaceOnResize = false;
        await MovePageAsync(move);
    }

    private void UpdateNavigationUi()
    {
        int chapters = _book?.Spine.Count ?? 0;
        bool hasChapter = _spineIndex >= 0;

        PrevButton.IsEnabled = hasChapter && (_spineIndex > 0 || _page > 0);
        NextButton.IsEnabled = hasChapter && (_spineIndex < chapters - 1 || _page < _pageCount - 1);

        ChapterLabel.Text = hasChapter && _pageCount > 0
            ? $"Page {_page + 1} of {_pageCount}  ·  Section {_spineIndex + 1} of {chapters}"
            : "";
    }

    // =====================================================================
    //  Table of contents: highlight where you are
    // =====================================================================

    /// <summary>
    /// Selects (highlights) the TOC entry for the current position and
    /// scrolls the list to show it.
    /// </summary>
    private async Task SyncTocSelectionAsync()
    {
        if (_book is null || _spineIndex < 0)
            return;

        int spineIndex = _spineIndex;

        // Entries that point INTO this chapter (with #anchors): ask the page
        // which page each one starts on.
        List<string> anchors = _book.Toc
            .Where(t => t.SpineIndex == spineIndex && t.Anchor is not null)
            .Select(t => t.Anchor!)
            .Distinct()
            .ToList();

        Dictionary<string, int> anchorPages = new();
        if (anchors.Count > 0)
        {
            string? json = await RunScriptAsync(PageLayout.AnchorPagesScript(anchors));
            if (json is not null)
                anchorPages = PageLayout.ParseAnchorPages(json);
        }

        // Moved to another chapter while we were waiting? That move will sync itself.
        if (spineIndex != _spineIndex)
            return;

        TocEntry? current = FindCurrentTocEntry(anchorPages);
        if (current == TocList.SelectedItem)
            return;

        _syncingToc = true;
        try
        {
            TocList.SelectedItem = current;
            if (current is not null)
                TocList.ScrollIntoView(current);
        }
        finally
        {
            _syncingToc = false;
        }
    }

    /// <summary>
    /// The entry you're "inside": of all entries that start at or before the
    /// current page, the one that starts LAST. On a tie (two entries starting
    /// at the same spot), the later one in the list wins, unless the user
    /// clicked one of them, which then stays selected.
    /// Null if you're before the first entry (e.g. on the cover).
    /// </summary>
    private TocEntry? FindCurrentTocEntry(Dictionary<string, int> anchorPages)
    {
        if (_book is null)
            return null;

        TocEntry? best = null;
        (int Spine, int Page) bestPos = (-1, -1);

        TocEntry? clicked = TocList.SelectedItem as TocEntry;
        (int Spine, int Page)? clickedPos = null;

        foreach (TocEntry entry in _book.Toc)
        {
            // Not linked to a chapter, or in a later chapter: not reached yet.
            if (entry.SpineIndex < 0 || entry.SpineIndex > _spineIndex)
                continue;

            // Where the entry starts. Entries in earlier chapters count as their
            // chapter's page 0; we're past all of them anyway, so the TOC order
            // (later wins) decides between them.
            int page = 0;
            if (entry.SpineIndex == _spineIndex)
            {
                if (entry.Anchor is not null && anchorPages.TryGetValue(entry.Anchor, out int anchorPage))
                    page = anchorPage;

                if (page > _page)
                    continue; // starts further on in this chapter: not reached yet
            }

            var pos = (entry.SpineIndex, page);

            // ">=" rather than ">": on a tie, the later entry in the list wins.
            if (IsAtOrAfter(pos, bestPos))
            {
                best = entry;
                bestPos = pos;
            }

            if (entry == clicked)
                clickedPos = pos;
        }

        // Keep the user's own click if it starts at the same spot as the winner.
        if (clicked is not null && clickedPos == bestPos)
            return clicked;

        return best;
    }

    /// <summary>Is position a at or after position b? Chapter first, then page.</summary>
    private static bool IsAtOrAfter((int Spine, int Page) a, (int Spine, int Page) b) =>
        a.Spine > b.Spine || (a.Spine == b.Spine && a.Page >= b.Page);

    // =====================================================================
    //  Keep the viewer inside the book
    // =====================================================================

    /// <summary>
    /// Links to real websites open in the user's normal browser
    /// instead of replacing the book.
    /// </summary>
    private void Core_NavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out Uri? uri))
            return;

        if (uri.Host.Equals(BookHost, StringComparison.OrdinalIgnoreCase) || uri.Scheme == "about")
            return; // inside the book: allow

        e.Cancel = true;
        OpenExternally(uri);
    }

    /// <summary>Links with target="_blank" would open a popup window. Don't.</summary>
    private void Core_NewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;

        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out Uri? uri))
            return;

        if (uri.Host.Equals(BookHost, StringComparison.OrdinalIgnoreCase))
            Viewer.CoreWebView2.Navigate(e.Uri);
        else
            OpenExternally(uri);
    }

    private static void OpenExternally(Uri uri)
    {
        if (uri.Scheme is "http" or "https" or "mailto")
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }
}