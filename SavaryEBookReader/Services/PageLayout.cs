using System.Text.Json;

namespace SavaryEBookReader.Services;

/// <summary>Page margins. Saved by name in settings.json.</summary>
public enum PageMargins
{
    Narrow,
    Normal,
    Wide
}

public enum PageMove
{
    Next,
    Prev,
    First,   // first page of the chapter
    Last,
    Anchor,  // the page holding the #anchor in the URL (or the first page if none)
    Snap,     // stay on the current page, re-aligned (after a resize or font change)
    Restore,  // a saved spot: the page at a given fraction of the chapter (0.0 - 1.0)
    Keep     // the page holding the spot RememberPlaceScript saved (after a style change)
}

/// <summary>
/// Where we are inside the current chapter.
/// Page is 0-based. Moved = false means the move would have gone past
/// the start/end of the chapter, so the caller should change chapter.
/// </summary>
public sealed record PageState(int Page, int Pages, bool Moved);

/// <summary>
/// Lays each chapter out like an open book: two columns per screen,
/// turned sideways one screen at a time.
///
/// The trick: give &lt;body&gt; a fixed height (the window) and 2 columns.
/// Text that doesn't fit spills into extra columns to the right, so the
/// chapter becomes a long horizontal strip. Turning a page = scrolling
/// sideways by exactly one window width.
/// </summary>
public static class PageLayout
{
    /// <summary>Page margins in pixels.</summary>
    public static int SideMarginFor(PageMargins margins) => margins switch
    {
        PageMargins.Narrow => 24,
        PageMargins.Wide => 96,
        _ => 48
    };

    /// <summary>Space above and below the text.</summary>
    private const int TopBottomMargin = 40;

    /// <summary>Windows narrower than this show one page instead of two.</summary>
    private const int SinglePageBelow = 900;


    /// <summary>
    /// The layout CSS. Appended after the theme CSS by ThemeManager.
    /// spineColor = color of the soft shadow down the middle of the spread.
    /// margins = how much space around the text.
    /// </summary>
    public static string Css(string spineColor, PageMargins margins = PageMargins.Normal)
    {
        int side = SideMarginFor(margins);

        // The gap between the two pages is always 2 x the side margin.
        // That's what makes one column + one gap exactly half the window,
        // so turning by one window width always lands on a full new spread.
        return $$"""
            html {
                height: 100vh !important;
                margin: 0 !important;
                padding: 0 !important;
                overflow: hidden !important;
            }

            body {
                height: 100vh !important;
                width: auto !important;
                max-width: none !important;
                margin: 0 !important;
                padding: {{TopBottomMargin}}px {{side}}px !important;
                box-sizing: border-box !important;

                column-count: 2 !important;
                column-gap: {{side * 2}}px !important;
                column-fill: auto !important;

                background: transparent !important;
                line-height: 1.6;
            }

            /* Pictures must fit inside one column and one page. */
            img, svg, video {
                max-width: 100% !important;
                max-height: calc(100vh - {{TopBottomMargin * 2}}px) !important;
                object-fit: contain;
                break-inside: avoid;
            }

            /* Don't leave a heading alone at the bottom of a column. */
            h1, h2, h3, h4, h5, h6 { break-after: avoid; }
            
            /* The search result you clicked: soft gold behind the text. */
            ::highlight(savary-search) {
                background-color: rgba(212, 168, 60, 0.55);
            }

            /* Narrow window: one page at a time. */
            @media (max-width: {{SinglePageBelow}}px) {
                body { column-count: 1 !important; }
            }

            /* Wide window: soft shadow down the middle, like a book's fold.
               "fixed" keeps it in the middle of the window while pages scroll. */
            @media (min-width: {{SinglePageBelow + 1}}px) {
                html {
                    background-image: linear-gradient(to right,
                        transparent 47%, {{spineColor}} 50%, transparent 53%) !important;
                    background-attachment: fixed !important;
                }
            }
            """;
    }

    /// <summary>
    /// Runs once per page load. Turns justified text into left-aligned text,
    /// and leaves centered or right-aligned text alone.
    /// (CSS can't say "only override justify", so this checks each element.)
    /// </summary>
    public const string PrepareScript = """
        (function () {
            if (!document.body) return;
            var all = [document.body].concat(Array.prototype.slice.call(document.body.querySelectorAll('*')));
            for (var i = 0; i < all.length; i++) {
                if (getComputedStyle(all[i]).textAlign === 'justify')
                    all[i].style.setProperty('text-align', 'left', 'important');
            }
        })();
        """;
    /// <summary>
    /// Runs once per page load. Catches the mouse wheel inside the page and
    /// tells the app "next" or "prev" through WebView2's message channel
    /// (window.chrome.webview.postMessage -> WebMessageReceived in C#).
    ///
    /// Touchpads and smooth-scrolling mice send a burst of wheel events for
    /// one flick, so we turn ONE page per gesture, plus one more every 0.6 s
    /// if you keep scrolling.
    /// </summary>
    public const string InputScript = """
        (function () {
            if (window.__savaryInput || !window.chrome || !window.chrome.webview) return;
            window.__savaryInput = true;

            var lastEvent = 0;   // time of the most recent wheel event
            var lastTurn = 0;    // time we last turned a page

            window.addEventListener('wheel', function (e) {
                if (e.ctrlKey) return;      // Ctrl + wheel = zoom: leave it to the browser
                e.preventDefault();

                var now = Date.now();
                var newGesture = now - lastEvent > 200;   // 200 ms of quiet = a new flick
                lastEvent = now;

                // Use whichever direction moved more (vertical wheel or sideways swipe).
                var delta = Math.abs(e.deltaY) >= Math.abs(e.deltaX) ? e.deltaY : e.deltaX;
                if (Math.abs(delta) < 2) return;          // ignore tiny jitters

                if (!newGesture && now - lastTurn < 600) return;
                lastTurn = now;

                window.chrome.webview.postMessage(delta > 0 ? 'next' : 'prev');
            }, { passive: false });
        })();
        """;

    /// <summary>
    /// Run BEFORE changing text size, margins, font or theme. Remembers the
    /// first letter on the current spread, so MoveScript(PageMove.Keep) can
    /// find the page it lands on after the text has reflowed.
    /// </summary>
    public const string RememberPlaceScript = """
        (function () {
            var body = document.body;
            if (!body) return false;

            // Where the text starts: inside the body's padding (the margins).
            var cs = getComputedStyle(body);
            var left = parseFloat(cs.paddingLeft) || 0;
            var top = parseFloat(cs.paddingTop) || 0;
            var w = document.documentElement.clientWidth;
            var h = document.documentElement.clientHeight;

            window.__savaryPlace = null;

            // Walk down the left page, then the right page, until we hit text.
            // (The top line might be empty space above a heading.)
            var xs = [left + 4, w / 2 + left + 4];
            for (var i = 0; i < xs.length; i++) {
                for (var y = top + 4; y < h - 4; y += 12) {
                    var r = document.caretRangeFromPoint(xs[i], y);
                    if (r && r.startContainer.nodeType === 3 && body.contains(r.startContainer)) {
                        // Stretch the empty caret over one letter, so it has a position on screen.
                        var node = r.startContainer;
                        if (r.startOffset < node.length) r.setEnd(node, r.startOffset + 1);
                        else if (r.startOffset > 0) r.setStart(node, r.startOffset - 1);

                        window.__savaryPlace = r;
                        return true;
                    }
                }
            }
            return false; // e.g. a page that's only a picture
        })()
        """;
    /// <summary>
    /// Finds the occurrence-th match (0-based) of query in this chapter, using
    /// exactly the same rules as BookSearch.Fold, highlights it, and saves it
    /// as the place for MoveScript(PageMove.Keep) to turn to.
    /// Returns true if found.
    /// </summary>
    public static string FindScript(string query, int occurrence)
    {
        string queryJs = JsonSerializer.Serialize(query);

        return $$"""
            (function (query, occurrence) {
                // ---- Same matching rules as BookSearch.FoldChar ----
                function fold(c) {
                    if (c !== '\ufeff' && /[\s\u0085]/.test(c)) return ' ';
                    var code = c.charCodeAt(0);
                    if (code < 128) return c.toLowerCase();
                    if (code >= 0xD800 && code <= 0xDFFF) return c; // half of an emoji
                    return c.normalize('NFD').charAt(0).toLowerCase().charAt(0);
                }

                // Runs of whitespace become ONE space. map[i] = position of
                // folded character i in the original text (BookSearch.Fold).
                function foldText(s, map) {
                    var out = '', lastSpace = false;
                    for (var i = 0; i < s.length; i++) {
                        var f = fold(s.charAt(i));
                        if (f === ' ') {
                            if (lastSpace) continue;
                            lastSpace = true;
                        } else {
                            lastSpace = false;
                        }
                        out += f;
                        if (map) map.push(i);
                    }
                    return out;
                }

                var body = document.body;
                if (!body || !window.CSS || !CSS.highlights || !window.Highlight) return false;

                // ---- All the text in <body>, in order (like BookSearch.ReadChapterText) ----
                var nodes = [], starts = [], raw = '';
                var walker = document.createTreeWalker(body,
                    NodeFilter.SHOW_TEXT | NodeFilter.SHOW_CDATA_SECTION);
                for (var n = walker.nextNode(); n; n = walker.nextNode()) {
                    var parent = n.parentNode ? n.parentNode.localName : '';
                    if (parent === 'script' || parent === 'style') continue;
                    nodes.push(n);
                    starts.push(raw.length);
                    raw += n.data;
                }

                var map = [];
                var text = foldText(raw, map);
                var needle = foldText(query, null);
                if (!needle) return false;

                // ---- The occurrence-th match, never overlapping (like BookSearch) ----
                var at = -1, from = 0;
                for (var k = 0; k <= occurrence; k++) {
                    at = text.indexOf(needle, from);
                    if (at < 0) return false;
                    from = at + needle.length;
                }
                var rawStart = map[at];
                var rawEnd = map[at + needle.length - 1] + 1;

                // ---- Back from "position in all the text" to "this text node, this offset" ----
                function locate(pos, isEnd) {
                    for (var i = 0; i < nodes.length; i++) {
                        var start = starts[i], end = start + nodes[i].data.length;
                        if (isEnd ? (pos > start && pos <= end) : (pos >= start && pos < end))
                            return { node: nodes[i], offset: pos - start };
                    }
                    return null;
                }
                var s = locate(rawStart, false), e = locate(rawEnd, true);
                if (!s || !e) return false;

                var range = document.createRange();
                range.setStart(s.node, s.offset);
                range.setEnd(e.node, e.offset);

                // Color it (::highlight(savary-search) in the layout CSS)...
                CSS.highlights.set('savary-search', new Highlight(range));
                // ...and let MoveScript('keep') turn to its page.
                window.__savaryPlace = range.cloneRange();
                return true;
            })({{queryJs}}, {{occurrence}})
            """;
    }

    /// <summary>Removes the search highlight from the page.</summary>
    public const string ClearSearchScript = """
        (function () {
            if (window.CSS && CSS.highlights) CSS.highlights.delete('savary-search');
        })()
        """;

    /// <summary>
    /// Script that moves within the chapter and reports where we ended up,
    /// as JSON: {"page":2,"pages":9,"moved":true}
    /// progress is only used by PageMove.Restore (0.0 = start, 1.0 = end).
    /// </summary>
    public static string MoveScript(PageMove move, double progress = 0)
    {
        // Always write the number with a dot (0.375), never a comma (0,375),
        // whatever the PC's regional settings are: JavaScript only understands dots.
        string progressJs = Math.Clamp(progress, 0, 1)
            .ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);

        return $$"""
            (function (mode, progress) {
                var root = document.scrollingElement || document.documentElement;
                var w = document.documentElement.clientWidth || 1;
                var startLeft = root.scrollLeft;

                // --- Count pages (with the end marker hidden, so it isn't counted) ---
                var marker = document.getElementById('savary-end');
                if (marker) marker.style.display = 'none';

                var pages = Math.max(1, Math.ceil((root.scrollWidth - 2) / w));

                // --- End marker ---
                // The browser can only scroll as far as the content goes, and the
                // content stops at the last column's right edge: one margin SHORT
                // of where the last spread starts. This invisible 1px element sits
                // at the very end of the last spread, so every spread can be
                // scrolled to exactly.
                if (!marker) {
                    marker = document.createElementNS('http://www.w3.org/1999/xhtml', 'div');
                    marker.id = 'savary-end';
                    marker.setAttribute('aria-hidden', 'true');
                    (document.body || document.documentElement).appendChild(marker);
                }
                marker.style.cssText =
                    'position:absolute; top:0; width:1px; height:1px; display:block; ' +
                    'left:' + (pages * w - 1) + 'px;';

                // --- Where are we, where do we go ---
                var current = Math.min(pages - 1, Math.floor((startLeft + 2) / w));
                var target = current;

                if (mode === 'next') target = current + 1;
                else if (mode === 'prev') target = current - 1;
                else if (mode === 'first') target = 0;
                else if (mode === 'last') target = pages - 1;
                else if (mode === 'restore') target = Math.min(pages - 1, Math.round(progress * pages));
                else if (mode === 'anchor') {
                var id = decodeURIComponent(location.hash.slice(1));
                var el = id ? document.getElementById(id) : null;
                target = el
                    ? Math.floor((el.getBoundingClientRect().left + root.scrollLeft + 2) / w)
                    : 0;
                }
                else if (mode === 'keep') {
                // The letter RememberPlaceScript saved: which page is it on now?
                var place = window.__savaryPlace;
                var rect = place ? place.getClientRects()[0] : null;
                if (rect)
                    target = Math.floor((rect.left + root.scrollLeft + 2) / w);
                window.__savaryPlace = null; // use it once
                }
                // 'snap' (and 'keep' with nothing saved): target stays = current

                if (target < 0 || target >= pages) target = current;

                root.scrollLeft = target * w;

                var actual = Math.min(pages - 1, Math.floor((root.scrollLeft + 2) / w));
                return { page: actual, pages: pages, moved: actual !== current };
            })('{{move.ToString().ToLowerInvariant()}}', {{progressJs}})
            """;
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// Reads the JSON that MoveScript returns. Null if the page wasn't ready (e.g. mid-navigation).
    /// </summary>
    public static PageState? ParseState(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<PageState>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Script that reports which page (0-based) each of these element IDs is on,
    /// as JSON: {"sec 1":0,"sec 2":1,"sec 3":3}.
    /// IDs that don't exist in the page are left out.
    /// </summary>
    public static string AnchorPagesScript(IEnumerable<string> ids)
    {
        // JsonSerializer writes the list as a safe JavaScript array literal,
        // even if an ID contains quotes or other special characters.
        string idsJs = JsonSerializer.Serialize(ids);

        return $$"""
            (function (ids) {
                var root = document.scrollingElement || document.documentElement;
                var w = document.documentElement.clientWidth || 1;
                var pages = {};
                for (var i = 0; i < ids.length; i++) {
                    var el = document.getElementById(ids[i]);
                    if (el)
                        pages[ids[i]] = Math.floor((el.getBoundingClientRect().left + root.scrollLeft + 2) / w);
                }
                return pages;
            })({{idsJs}})
            """;
    }

    /// <summary>
    /// Reads the JSON that AnchorPagesScript returns.
    /// An empty dictionary if the page wasn't ready.
    /// </summary>
    public static Dictionary<string, int> ParseAnchorPages(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, int>>(json) ?? new();
        }
        catch (JsonException)
        {
            return new();
        }
    }

}