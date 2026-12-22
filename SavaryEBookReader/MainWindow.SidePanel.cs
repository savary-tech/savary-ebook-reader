using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using SavaryEBookReader.Models;
using SavaryEBookReader.Services;

namespace SavaryEBookReader;

/// <summary>
/// The collapsible side panel (Contents / Search / Notes), the toolbar's
/// magnifying glass, and the "Looking for me?" hint. Same MainWindow class,
/// split into another file like MainWindow.Annotations.cs.
/// </summary>
public partial class MainWindow
{
    /// <summary>The narrowest the panel can be dragged while it's open.</summary>
    private const double SidePanelMinWidth = 160;

    /// <summary>How many times the hint is shown before it retires for good.</summary>
    private const int MaxSearchHints = 5;

    /// <summary>
    /// Set just before the panel is shown or hidden, so the resize that follows
    /// keeps the text you were reading on screen instead of just snapping.
    /// </summary>
    private bool _keepPlaceOnResize;

    /// <summary>Closes the hint bubble after a few seconds.</summary>
    private readonly DispatcherTimer _searchHintTimer = new() { Interval = TimeSpan.FromSeconds(4.5) };

    private bool IsSidePanelOpen => SidePanel.Visibility == Visibility.Visible;

    // =====================================================================
    //  Setup
    // =====================================================================

    /// <summary>Called once from the constructor.</summary>
    private void InitSidePanelUi()
    {
        // Start the way it was left last time.
        ApplySidePanelLayout(SettingsStore.Current.SidePanelOpen);

        // The hint goes away by itself, as soon as you type, or if the window moves, resizes or loses focus (a popup doesn't follow the window, and it would float over other apps).
        _searchHintTimer.Tick += (_, _) => HideSearchHint();
        SearchBox.TextChanged += (_, _) => HideSearchHint();
        Deactivated += (_, _) => HideSearchHint();
        LocationChanged += (_, _) => HideSearchHint();
        SizeChanged += (_, _) => HideSearchHint();
    }

    // =====================================================================
    //  Showing and hiding the panel
    // =====================================================================

    private async void PanelButton_Click(object sender, RoutedEventArgs e)
    {
        await SetSidePanelOpenAsync(!IsSidePanelOpen);
    }

    /// <summary> Shows or hides the panel, keeping your place on the page, and saves the choice. Does nothing if it's already that way. </summary>
    private async Task SetSidePanelOpenAsync(bool open)
    {
        if (open == IsSidePanelOpen)
            return;

        // Both are floating popups placed at fixed spots: once the page moves sideways they'd be pointing at the wrong place.
        CloseHighlightBar();
        HideSearchHint();

        if (!open)
        {
            // Remember the width to come back to (normally already saved
            // when the splitter was last dragged, but this costs nothing).
            if (SidePanelColumn.ActualWidth >= SidePanelMinWidth)
                SettingsStore.Current.SidePanelWidth = SidePanelColumn.ActualWidth;

            // If the cursor is in the panel (say, the search box), move it to
            // the page first, so the keyboard isn't left talking to nothing.
            if (SidePanel.IsKeyboardFocusWithin)
                Viewer.Focus();
        }

        // Note which letter is first on screen. The resize that's about to
        // happen will turn to whichever page that letter lands on.
        await RunScriptAsync(PageLayout.RememberPlaceScript);
        _keepPlaceOnResize = true;

        ApplySidePanelLayout(open);

        SettingsStore.Current.SidePanelOpen = open;
        SettingsStore.Save();
    }

    /// <summary>Sets the columns, visibility and tooltip for open or closed.</summary>
    private void ApplySidePanelLayout(bool open)
    {
        if (open)
        {
            // Come back at the saved width, but never more than half the window
            // (in case the window is much smaller than when it was saved).
            double width = Math.Max(SettingsStore.Current.SidePanelWidth, SidePanelMinWidth);
            if (!double.IsNaN(Width))
                width = Math.Min(width, Math.Max(SidePanelMinWidth, Width / 2));

            SidePanelColumn.MinWidth = SidePanelMinWidth;
            SidePanelColumn.Width = new GridLength(width);
            SplitterColumn.Width = new GridLength(4);
        }
        else
        {
            // MinWidth first: with a minimum of 160, a width of 0 would be ignored.
            SidePanelColumn.MinWidth = 0;
            SidePanelColumn.Width = new GridLength(0);
            SplitterColumn.Width = new GridLength(0);
        }

        Visibility visibility = open ? Visibility.Visible : Visibility.Collapsed;
        SidePanel.Visibility = visibility;
        SidePanelSplitter.Visibility = visibility;

        PanelButton.ToolTip = open ? "Hide side panel" : "Show side panel";
    }

    /// <summary>Let go of the splitter: save the new width.</summary>
    private void SidePanelSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        SettingsStore.Current.SidePanelWidth = SidePanelColumn.ActualWidth;
        SettingsStore.Save();
    }

    // =====================================================================
    //  Search: the magnifying glass, Ctrl+F, and the hint
    // =====================================================================

    /// <summary>Toolbar magnifying glass: open search, plus the hint (5 times).</summary>
    private async void SearchButton_Click(object sender, RoutedEventArgs e)
    {
        await OpenSearchAsync();
        MaybeShowSearchHint();
    }

    /// <summary>
    /// Opens the panel if it's hidden, switches to the Search tab and puts
    /// the cursor in the box. Used by the magnifying glass and by Ctrl+F.
    /// </summary>
    private async Task OpenSearchAsync()
    {
        await SetSidePanelOpenAsync(true);
        SearchTab.IsChecked = true;
        FocusSearchBox();
    }

    /// <summary> Shows search panel hint if it hasn't been shown 5 times yet, and counts this time. </summary>
    private void MaybeShowSearchHint()
    {
        AppSettings settings = SettingsStore.Current;
        if (settings.SearchHintsShown >= MaxSearchHints)
            return;

        settings.SearchHintsShown++;
        SettingsStore.Save();

        // Wait until the panel (maybe only just opened) has been laid out, so the bubble is placed beside the search box where it is now.
        Dispatcher.InvokeAsync(() =>
        {
            SearchHintPopup.IsOpen = false;
            SearchHintPopup.IsOpen = true;

            _searchHintTimer.Stop();
            _searchHintTimer.Start();
        }, DispatcherPriority.Loaded);
    }

    private void HideSearchHint()
    {
        _searchHintTimer.Stop();
        SearchHintPopup.IsOpen = false;
    }
}