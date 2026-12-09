using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;
using SavaryEBookReader.Models;
using SavaryEBookReader.Services;

namespace SavaryEBookReader;

public partial class MainWindow : Window
{
    /// <summary>
    /// Fake web address that WebView2 maps to the book's temp folder.
    /// "https://book.example/OEBPS/ch1.xhtml" -> "%TEMP%\...\OEBPS\ch1.xhtml"
    /// (.example is reserved, so it can never clash with a real website.)
    /// </summary>
    private const string BookHost = "book.example";

    private EpubBook? _book;      // the open book, or null
    private int _spineIndex = -1; // which chapter (spine item) is showing

    private int _page;            // current page within the chapter (0-based)
    private int _pageCount;       // pages in the current chapter

    /// <summary>
    /// Set when "Previous" crosses into the previous chapter:
    /// once it loads, jump to its last page instead of its first.
    /// </summary>
    private bool _openAtEnd;

    /// <summary>Used to wait until resizing stops before re-aligning pages.</summary>
    private int _resizeCounter;

    public MainWindow()
    {
        InitializeComponent();

        // Can't open a book until WebView2 is ready (see MainWindow_Loaded).
        OpenButton.IsEnabled = false;
        Loaded += MainWindow_Loaded;

        // Fill the font menu and highlight the current choice.
        FontList.ItemsSource = ThemeManager.Fonts;
        FontList.SelectedItem = ThemeManager.CurrentFont;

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

        // Books are documents, not web apps: no scripts, no browser status bar.
        core.Settings.IsScriptEnabled = false;
        core.Settings.IsStatusBarEnabled = false;

        core.NavigationStarting += Core_NavigationStarting;
        core.NewWindowRequested += Core_NewWindowRequested;
        core.DOMContentLoaded += Core_DOMContentLoaded;
        core.SourceChanged += Core_SourceChanged;
        Viewer.NavigationCompleted += Viewer_NavigationCompleted;
        Viewer.SizeChanged += Viewer_SizeChanged;

        OpenButton.IsEnabled = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        // ThemeManager is static and lives as long as the app;
        // unsubscribe so it doesn't keep calling a closed window.
        ThemeManager.ThemeChanged -= ApplyThemeToViewer;

        Viewer.Dispose(); // shut down the browser so it lets go of the files
        if (_book is not null)
            EpubParser.Close(_book);

        base.OnClosed(e);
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
    /// also un-justifies the text. Both go in ONE script, so they're
    /// guaranteed to finish before any page-turn script that comes after.
    /// </summary>
    private Task<string?> StylePageAsync(bool prepare)
    {
        string script = ThemeManager.PageStyleScript();
        if (prepare)
            script += "\n" + PageLayout.PrepareScript;

        return RunScriptAsync(script);
    }

    /// <summary>
    /// Moves within the chapter, then updates the buttons and the label.
    /// </summary>
    private async Task<PageState?> MovePageAsync(PageMove move)
    {
        string? json = await RunScriptAsync(PageLayout.MoveScript(move));
        if (json is null)
            return null;

        PageState? state = PageLayout.ParseState(json);
        if (state is not null)
        {
            _page = state.Page;
            _pageCount = state.Pages;
            UpdateNavigationUi();
        }
        return state;
    }

    // =====================================================================
    //  Themes
    // =====================================================================

    /// <summary>
    /// One handler for all three theme buttons: work out which was clicked.
    /// Also runs once at startup, because Light has IsChecked="True" in the XAML.
    /// </summary>
    private void ThemeButton_Checked(object sender, RoutedEventArgs e)
    {
        ReaderTheme theme =
            sender == DarkThemeButton ? ReaderTheme.Dark :
            sender == PaperThemeButton ? ReaderTheme.Paper :
                                         ReaderTheme.Light;

        ThemeManager.Apply(theme);
    }

    /// <summary>
    /// Brings the page in line with the current theme/font.
    /// A new font changes how much fits on a page, so re-align afterwards.
    /// </summary>
    private async void ApplyThemeToViewer()
    {
        // Color shown before a page paints and behind pages with no background.
        // Setting it avoids a white flash in Dark mode.
        System.Windows.Media.Color bg = ThemeManager.Palette.PageBackground;
        Viewer.DefaultBackgroundColor = System.Drawing.Color.FromArgb(bg.R, bg.G, bg.B);

        await StylePageAsync(prepare: false);
        await MovePageAsync(PageMove.Snap);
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
            ThemeManager.SetFont(font); // raises ThemeChanged -> ApplyThemeToViewer -> page restyled

        FontPopup.IsOpen = false;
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
        if (dialog.ShowDialog(this) != true)
            return;

        StatusText.Text = "Opening…";
        OpenButton.IsEnabled = false;

        EpubBook newBook;
        try
        {
            // Unzipping can take a moment: do it off the UI thread
            // so the window doesn't freeze.
            newBook = await Task.Run(() => EpubParser.Open(dialog.FileName));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Couldn't open this book:\n\n{ex.Message}",
                "Open EPUB", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusText.Text = _book is null ? "No book open" : DescribeBook(_book);
            return;
        }
        finally
        {
            OpenButton.IsEnabled = true;
        }

        EpubBook? oldBook = _book;
        ShowBook(newBook);

        if (oldBook is not null)
            EpubParser.Close(oldBook); // delete the previous book's temp folder
    }

    private void ShowBook(EpubBook book)
    {
        CoreWebView2 core = Viewer.CoreWebView2;

        if (_book is not null)
            core.ClearVirtualHostNameToFolderMapping(BookHost);

        core.SetVirtualHostNameToFolderMapping(
            BookHost, book.ContentFolder, CoreWebView2HostResourceAccessKind.DenyCors);

        _book = book;
        _spineIndex = -1;
        _page = 0;
        _pageCount = 0;
        _openAtEnd = false;

        Title = $"{book.Title} - Savary EBook Reader";
        StatusText.Text = DescribeBook(book);
        TocList.ItemsSource = book.Toc;

        GoToSpine(0);
    }

    private static string DescribeBook(EpubBook book) =>
        string.IsNullOrEmpty(book.Author) ? book.Title : $"{book.Title} — {book.Author}";

    // =====================================================================
    //  Navigation
    // =====================================================================

    /// <summary>Next spread; at the end of a chapter, the next chapter.</summary>
    private async void NextButton_Click(object sender, RoutedEventArgs e)
    {
        PageState? state = await MovePageAsync(PageMove.Next);

        if (state is null || !state.Moved)
            GoToSpine(_spineIndex + 1);
    }

    /// <summary>Previous spread; at the start of a chapter, the LAST page of the previous one.</summary>
    private async void PrevButton_Click(object sender, RoutedEventArgs e)
    {
        PageState? state = await MovePageAsync(PageMove.Prev);

        if ((state is null || !state.Moved) && _spineIndex > 0)
        {
            _openAtEnd = true;
            GoToSpine(_spineIndex - 1);
        }
    }

    private void TocList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TocList.SelectedItem is TocEntry entry)
            Navigate(entry.Href);
    }

    private void GoToSpine(int index)
    {
        if (_book is null || index < 0 || index >= _book.Spine.Count)
            return;

        Navigate(_book.Spine[index].Href);
    }

    private void Navigate(string href)
    {
        Viewer.CoreWebView2.Navigate($"https://{BookHost}/{href}");
    }

    /// <summary>
    /// Runs after every chapter load, however it happened (button, TOC, or
    /// a link inside the book). Works out which chapter is showing, then
    /// turns to the right page: the last one (after "Previous"), the
    /// one holding the #anchor (TOC entries), or the first.
    /// </summary>
    private async void Viewer_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (_book is null || Viewer.Source is null)
            return;
        if (!Viewer.Source.Host.Equals(BookHost, StringComparison.OrdinalIgnoreCase))
            return;

        string current = Uri.UnescapeDataString(Viewer.Source.AbsolutePath.TrimStart('/'));

        int index = _book.Spine.FindIndex(s =>
            Uri.UnescapeDataString(s.Href).Equals(current, StringComparison.OrdinalIgnoreCase));

        if (index >= 0)
            _spineIndex = index;

        PageMove move = _openAtEnd ? PageMove.Last : PageMove.Anchor;
        _openAtEnd = false;

        await MovePageAsync(move);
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
    /// </summary>
    private async void Viewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        int myTurn = ++_resizeCounter;
        await Task.Delay(150);

        if (myTurn == _resizeCounter) // no newer resize since
            await MovePageAsync(PageMove.Snap);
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