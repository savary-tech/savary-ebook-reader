using System.Text.Json.Serialization;
using SavaryEBookReader.Services;

namespace SavaryEBookReader.Models;

/// <summary>
/// Everything the app remembers between runs.
/// Saved as JSON in %APPDATA%\SavaryEBookReader\settings.json.
/// </summary>
public class AppSettings
{
    /// <summary>How many books the Recent menu keeps.</summary>
    public const int MaxRecentBooks = 10;

    /// <summary>Stored as text ("Dark"), not a number, so the file stays readable.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<ReaderTheme>))]
    public ReaderTheme Theme { get; set; } = ReaderTheme.Light;

    /// <summary>The FontChoice.Name that was picked, e.g. "Georgia".</summary>
    public string FontName { get; set; } = "Book's original";

    /// <summary>Text size in percent (100 = normal). One of ThemeManager.TextSizes.</summary>
    public int TextSize { get; set; } = 100;

    /// <summary>Stored as text ("Wide"), not a number, like Theme.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<PageMargins>))]
    public PageMargins Margins { get; set; } = PageMargins.Normal;

    /// <summary>Whether the side panel (Contents / Search / Notes) is showing.</summary>
    public bool SidePanelOpen { get; set; } = true;

    /// <summary>The side panel's width when open, as last dragged.</summary>
    public double SidePanelWidth { get; set; } = 260;

    /// <summary>
    /// How many times the "Looking for me? I'm in the side panel." hint has been shown. It stops at 5: by then you know where search lives.
    /// </summary>
    public int SearchHintsShown { get; set; }

    public double WindowWidth { get; set; } = 1200;
    public double WindowHeight { get; set; } = 800;
    public bool WindowMaximized { get; set; }


    public List<RecentBook> RecentBooks { get; set; } = new();
}

/// <summary>
/// One book in the Recent menu, with where you stopped reading it.
/// </summary>
public class RecentBook
{
    /// <summary>Full path to the .epub file. This is what identifies the book.</summary>
    public string Path { get; set; } = "";

    public string Title { get; set; } = "";
    public string Author { get; set; } = "";
    public DateTime LastOpenedUtc { get; set; }

    /// <summary>Which chapter (spine item) you were in.</summary>
    public int SpineIndex { get; set; }

    /// <summary>How many chapters the book has (for the "% read" figure).</summary>
    public int SpineCount { get; set; }

    /// <summary>
    /// How far into that chapter: 0.0 = start, 0.5 = halfway.
    /// A fraction rather than a page number, because the number of pages
    /// changes with the window size and font.
    /// </summary>
    public double ChapterProgress { get; set; }

    /// <summary>
    /// Approximate % of the whole book read, treating every chapter as the same length.
    /// </summary>
    [JsonIgnore]
    public int PercentRead =>
        SpineCount <= 0 ? 0 : (int)Math.Round(100 * (SpineIndex + ChapterProgress) / SpineCount);

    /// <summary>Second line in the Recent menu, e.g. "Jack Carr · 42%".</summary>
    [JsonIgnore]
    public string Details =>
        string.IsNullOrEmpty(Author) ? $"{PercentRead}%" : $"{Author} · {PercentRead}%";
}