using System.Text.Json.Serialization;

namespace SavaryEBookReader.Models;

/// <summary>The four highlight colors. Saved by name ("Gold") in the notes file.</summary>
public enum HighlightColor
{
    Gold,
    Green,
    Blue,
    Pink
}

/// <summary>
/// What bookmarks and highlights have in common: where they are and what
/// text they show in the Notes tab.
///
/// A position is "character number Start of this chapter's text": all the
/// text inside &lt;body&gt;, in order, the same way search counts it.
/// It doesn't change with the window size, font or margins.
/// </summary>
public abstract class Annotation
{
    /// <summary>Identifies it in the page and in the Notes list.</summary>
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Which chapter (spine item).</summary>
    public int SpineIndex { get; set; }

    /// <summary>Where it starts: character offset in the chapter's text.</summary>
    public int Start { get; set; }

    /// <summary>Chapter name at the time it was made, for the Notes tab.</summary>
    public string Chapter { get; set; } = "";

    /// <summary>
    /// Bookmark: the first words of its page.
    /// Highlight: the highlighted text.
    /// </summary>
    public string Text { get; set; } = "";

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>A saved page. Start = the first letter on that page.</summary>
public class Bookmark : Annotation
{
}

/// <summary>Highlighted text, from Start up to (not including) End.</summary>
public class Highlight : Annotation
{
    public int End { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter<HighlightColor>))]
    public HighlightColor Color { get; set; } = HighlightColor.Gold;

    /// <summary>
    /// The color as "#RRGGBB", for the color bar in the Notes tab.
    /// (WPF turns a "#RRGGBB" string into a brush by itself.)
    /// </summary>
    [JsonIgnore]
    public string SwatchHex => HighlightColors.Hex(Color);
}

/// <summary>
/// The highlight colors, defined once: the Notes tab, the color buttons
/// and the page (at partial opacity, so text shows through) all use these.
/// Soft enough to read black text on, and visible on a dark page too.
/// </summary>
public static class HighlightColors
{
    public static IReadOnlyList<HighlightColor> All { get; } =
        [HighlightColor.Gold, HighlightColor.Green, HighlightColor.Blue, HighlightColor.Pink];

    public static (byte R, byte G, byte B) Rgb(HighlightColor color) => color switch
    {
        HighlightColor.Green => (126, 186, 110),
        HighlightColor.Blue => (108, 158, 220),
        HighlightColor.Pink => (226, 128, 170),
        _ => (212, 168, 60), // Gold: same family as the app's accent
    };

    public static string Hex(HighlightColor color)
    {
        var (r, g, b) = Rgb(color);
        return $"#{r:X2}{g:X2}{b:X2}";
    }
}

/// <summary>
/// Everything saved for one book. One JSON file per book.
/// </summary>
public class BookAnnotations
{
    /// <summary>The .epub this belongs to (stored inside the file, for reference).</summary>
    public string BookPath { get; set; } = "";

    public List<Bookmark> Bookmarks { get; set; } = new();
    public List<Highlight> Highlights { get; set; } = new();

    /// <summary>
    /// Both kinds together, in reading order: what the Notes tab lists. At the same spot, a bookmark comes before a highlight.
    /// </summary>
    [JsonIgnore]
    public IEnumerable<Annotation> All =>
        Bookmarks.Cast<Annotation>()
            .Concat(Highlights)
            .OrderBy(a => a.SpineIndex)
            .ThenBy(a => a.Start)
            .ThenBy(a => a is Highlight ? 1 : 0);
}