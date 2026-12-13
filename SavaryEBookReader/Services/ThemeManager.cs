using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;

namespace SavaryEBookReader.Services;

public enum ReaderTheme
{
    Light,
    Dark,
    Paper
}

/// <summary>
/// Every color one theme uses.
/// "Chrome" = toolbar and status bar, "Panel" = table of contents,
/// "Page" = the book text inside WebView2.
/// </summary>
public sealed record ThemePalette(
    Color ChromeBackground,
    Color ChromeForeground,
    Color ChromeHover,
    Color PanelBackground,
    Color PanelForeground,
    Color PanelHover,
    Color PanelSelected,
    Color Divider,
    Color Accent,
    Color PageBackground,
    Color PageForeground,
    Color PageLink);

/// <summary>
/// One entry in the font menu.
/// Family = the real font name, or null for "use the book's own font".
/// Generic = the CSS fallback if the font is somehow missing.
/// </summary>
public sealed record FontChoice(string Name, string? Family, string Generic)
{
    /// <summary>Font used to draw this entry's name in the menu.</summary>
    public string PreviewFamily => Family ?? "Segoe UI";
}

/// <summary>
/// Controls how the reader looks: the color theme and the page font.
///
/// WPF side: brushes are stored in Application.Current.Resources under the
/// keys below. Controls use {DynamicResource Key}, so they recolor
/// immediately when a brush is replaced.
///
/// Page side: WebView2 doesn't know about WPF resources, so we give it
/// CSS (see PageStyleScript) and MainWindow injects it into each page.
/// </summary>
public static class ThemeManager
{
    // Resource keys used in XAML.
    public const string ChromeBackgroundKey = "ChromeBackgroundBrush";
    public const string ChromeForegroundKey = "ChromeForegroundBrush";
    public const string ChromeHoverKey = "ChromeHoverBrush";
    public const string PanelBackgroundKey = "PanelBackgroundBrush";
    public const string PanelForegroundKey = "PanelForegroundBrush";
    public const string PanelHoverKey = "PanelHoverBrush";
    public const string PanelSelectedKey = "PanelSelectedBrush";
    public const string DividerKey = "DividerBrush";
    public const string AccentKey = "AccentBrush";

    private static readonly Dictionary<ReaderTheme, ThemePalette> Palettes = new()
    {
        // Rich espresso frame, cream panel, clean white page.
        [ReaderTheme.Light] = new(
            ChromeBackground: Hex("#3E2A1F"),
            ChromeForeground: Hex("#F3E9DC"),
            ChromeHover: Hex("#5A3E2E"),
            PanelBackground: Hex("#F6EFE4"),
            PanelForeground: Hex("#3E2A1F"),
            PanelHover: Hex("#EADFCC"),
            PanelSelected: Hex("#E0CFB2"),
            Divider: Hex("#D8C8AE"),
            Accent: Hex("#C9A44A"),
            PageBackground: Hex("#FFFDF9"),
            PageForeground: Hex("#1F1A16"),
            PageLink: Hex("#7A4E2D")),

        // Near-black browns, soft warm text, slightly dimmer gold.
        [ReaderTheme.Dark] = new(
            ChromeBackground: Hex("#1E1510"),
            ChromeForeground: Hex("#E6D9C6"),
            ChromeHover: Hex("#33251C"),
            PanelBackground: Hex("#18110D"),
            PanelForeground: Hex("#D9CBB6"),
            PanelHover: Hex("#2A1E17"),
            PanelSelected: Hex("#3A2A1F"),
            Divider: Hex("#2E2119"),
            Accent: Hex("#B8954A"),
            PageBackground: Hex("#14100D"),
            PageForeground: Hex("#D8CDBD"),
            PageLink: Hex("#C9A55A")),

        // Classic sepia: parchment page, brown ink, low contrast.
        [ReaderTheme.Paper] = new(
            ChromeBackground: Hex("#4B3527"),
            ChromeForeground: Hex("#F1E4CF"),
            ChromeHover: Hex("#634635"),
            PanelBackground: Hex("#EFE3CC"),
            PanelForeground: Hex("#4B3527"),
            PanelHover: Hex("#E4D4B6"),
            PanelSelected: Hex("#D9C59F"),
            Divider: Hex("#D2BE9A"),
            Accent: Hex("#C29B45"),
            PageBackground: Hex("#F4ECD8"),
            PageForeground: Hex("#5B4636"),
            PageLink: Hex("#8A5A2B")),
    };

    /// <summary>
    /// The font menu. All of these ship with Windows 11.
    /// The first entry turns the override off.
    /// </summary>
    public static IReadOnlyList<FontChoice> Fonts { get; } =
    [
        new("Book's original", null,                ""),
        new("Georgia",         "Georgia",           "serif"),
        new("Palatino",        "Palatino Linotype", "serif"),
        new("Sitka",           "Sitka Text",        "serif"),
        new("Segoe UI",        "Segoe UI",          "sans-serif"),
        new("Verdana",         "Verdana",           "sans-serif"),
    ];

    public static ReaderTheme Current { get; private set; } = ReaderTheme.Light;

    // Must come after Fonts: static initializers run top to bottom.
    public static FontChoice CurrentFont { get; private set; } = Fonts[0];
    /// <summary>
    /// Text sizes offered by A− / A+, in percent. The steps get bigger toward the top, where small differences are hard to see.
    /// </summary>
    public static IReadOnlyList<int> TextSizes { get; } = [80, 90, 100, 110, 120, 135, 150, 175, 200];

    /// <summary>Current text size in percent (100 = normal).</summary>
    public static int CurrentTextSize { get; private set; } = 100;

    /// <summary>Current space around the text.</summary>
    public static PageMargins CurrentMargins { get; private set; } = PageMargins.Normal;

    public static bool CanShrinkText => CurrentTextSize > TextSizes[0];
    public static bool CanGrowText => CurrentTextSize < TextSizes[^1];

    public static ThemePalette Palette => Palettes[Current];

    /// <summary>
    /// Raised after the theme OR the font changes, so the page can be restyled.
    /// </summary>
    public static event Action? ThemeChanged;

    /// <summary>
    /// Switches theme: replaces the WPF brushes and notifies listeners.
    /// </summary>
    public static void Apply(ReaderTheme theme)
    {
        Current = theme;
        ThemePalette p = Palettes[theme];
        ResourceDictionary res = Application.Current.Resources;

        res[ChromeBackgroundKey] = MakeBrush(p.ChromeBackground);
        res[ChromeForegroundKey] = MakeBrush(p.ChromeForeground);
        res[ChromeHoverKey] = MakeBrush(p.ChromeHover);
        res[PanelBackgroundKey] = MakeBrush(p.PanelBackground);
        res[PanelForegroundKey] = MakeBrush(p.PanelForeground);
        res[PanelHoverKey] = MakeBrush(p.PanelHover);
        res[PanelSelectedKey] = MakeBrush(p.PanelSelected);
        res[DividerKey] = MakeBrush(p.Divider);
        res[AccentKey] = MakeBrush(p.Accent);

        ThemeChanged?.Invoke();
    }

    /// <summary>
    /// Switches the page font. Only the book page changes; WPF is unaffected.
    /// </summary>
    public static void SetFont(FontChoice font)
    {
        CurrentFont = font;
        ThemeChanged?.Invoke();
    }

    /// <summary>
    /// Sets the text size, snapped to the nearest size in TextSizes
    /// (so a hand-edited settings file can't produce an odd value).
    /// </summary>
    public static void SetTextSize(int percent)
    {
        int snapped = TextSizes.MinBy(size => Math.Abs(size - percent));
        if (snapped == CurrentTextSize)
            return;

        CurrentTextSize = snapped;
        ThemeChanged?.Invoke();
    }

    /// <summary>
    /// One step bigger (+1) or smaller (-1). Does nothing at either end.
    /// </summary>
    public static void StepTextSize(int direction)
    {
        int index = TextSizes.ToList().IndexOf(CurrentTextSize);
        int next = Math.Clamp(index + direction, 0, TextSizes.Count - 1);
        SetTextSize(TextSizes[next]);
    }

    /// <summary>Sets the space around the text.</summary>
    public static void SetMargins(PageMargins margins)
    {
        if (margins == CurrentMargins)
            return;

        CurrentMargins = margins;
        ThemeChanged?.Invoke();
    }

    /// <summary>
    /// CSS for the book page: colors for the current theme, plus the
    /// chosen font (if any).
    /// </summary>
    public static string PageCss()
    {
        ThemePalette p = Palette;
        string bg = Css(p.PageBackground);
        string fg = Css(p.PageForeground);
        string link = Css(p.PageLink);

        var css = new StringBuilder();

        // ---- Colors ----
        // Light only sets the background and keeps the book's own colors.
        // Dark and Paper override all text colors, because a book that
        // hard-codes black text would be unreadable on a dark page.
        css.AppendLine($$"""
            html, body { background-color: {{bg}} !important; }
            """);

        if (Current != ReaderTheme.Light)
        {
            css.AppendLine($$"""
                html, body { color: {{fg}} !important; }
                body * { color: inherit !important; background-color: transparent !important; border-color: {{fg}} !important; }
                body a, body a * { color: {{link}} !important; }
                """);
        }

        // ---- Font ----
        // Everything except code, which stays monospace so it lines up.
        if (CurrentFont.Family is not null)
        {
            css.AppendLine($$"""
                body, body *:not(code):not(pre):not(kbd):not(samp):not(tt) {
                    font-family: '{{CurrentFont.Family}}', {{CurrentFont.Generic}} !important;
                }
                """);
        }

        // ---- Text size ----
        // html sets the base size. body is reset to that base (1rem), so
        // books that fix their body text in pt or px still follow A− / A+.
        // Everything sized in em or % inside the body scales along with it.
        css.AppendLine($$"""
            html { font-size: {{CurrentTextSize}}% !important; }
            body { font-size: 1rem !important; }
            """);

        // ---- Layout: two-page spread ----
        // Spine shadow = the theme's text color at ~12% opacity
        // ("1F" is the alpha in #RRGGBBAA), so it suits every theme.
        css.AppendLine(PageLayout.Css(spineColor: fg + "1F", CurrentMargins));

        return css.ToString();
    }

    /// <summary>
    /// JavaScript that adds (or updates) a &lt;style id="savary-theme"&gt;
    /// element in the page. Running it again just swaps the CSS.
    /// </summary>
    public static string PageStyleScript()
    {
        // JsonSerializer turns the CSS into a safely quoted JS string.
        string cssLiteral = JsonSerializer.Serialize(PageCss());

        return $$"""
            (function () {
                var style = document.getElementById('savary-theme');
                if (!style) {
                    style = document.createElementNS('http://www.w3.org/1999/xhtml', 'style');
                    style.id = 'savary-theme';
                    (document.head || document.documentElement).appendChild(style);
                }
                style.textContent = {{cssLiteral}};
            })();
            """;
    }

    // ---- helpers ----------------------------------------------------------

    private static Color Hex(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    private static string Css(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private static SolidColorBrush MakeBrush(Color c)
    {
        var brush = new SolidColorBrush(c);
        brush.Freeze(); // read-only brushes are faster and thread-safe
        return brush;
    }
}