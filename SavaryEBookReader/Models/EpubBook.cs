namespace SavaryEBookReader.Models;

/// <summary>
/// Everything the reader needs to know about an opened book.
/// Filled in by EpubParser; used by MainWindow.
/// </summary>
public class EpubBook
{
    public string Title { get; set; } = "Untitled";
    public string Author { get; set; } = "";

    /// <summary>
    /// The folder on disk where the .epub was unzipped.
    /// WebView2 loads the chapter files straight from here.
    /// </summary>
    public string ContentFolder { get; set; } = "";

    /// <summary>
    /// The chapters in reading order. Prev/Next move through this list.
    /// </summary>
    public List<SpineItem> Spine { get; } = new();

    /// <summary>
    /// The table of contents shown in the left-hand list.
    /// </summary>
    public List<TocEntry> Toc { get; } = new();
}

/// <summary>
/// One file in the reading order (usually one chapter).
/// </summary>
public class SpineItem
{
    public string Id { get; set; } = "";

    /// <summary>
    /// Path relative to ContentFolder, using forward slashes,
    /// e.g. "OEBPS/Text/chapter01.xhtml".
    /// </summary>
    public string Href { get; set; } = "";
}

/// <summary>
/// One line in the table of contents.
/// </summary>
public class TocEntry
{
    public string Label { get; set; } = "";

    /// <summary>
    /// Nesting level: 0 = top level, 1 = sub-section, and so on.
    /// </summary>
    public int Depth { get; set; }

    /// <summary>
    /// Path relative to ContentFolder. May end with "#anchor"
    /// to point to a spot partway through a chapter.
    /// </summary>
    public string Href { get; set; } = "";

    /// <summary>
    /// Which spine item (chapter file) this entry points into, or -1 if it
    /// doesn't match any. Filled in by EpubParser.
    /// </summary>
    public int SpineIndex { get; set; } = -1;

    /// <summary>
    /// The part of Href after "#", decoded ("ch3.xhtml#sec%202" -> "sec 2"),
    /// or null if the entry points to the start of its file.
    /// </summary>
    public string? Anchor
    {
        get
        {
            int hash = Href.IndexOf('#');
            if (hash < 0 || hash == Href.Length - 1)
                return null;

            return Uri.UnescapeDataString(Href[(hash + 1)..]);
        }
    }

    /// <summary>
    /// What the ListBox shows. Indented by depth so sub-sections appear nested.
    /// </summary>
    public string Title => new string(' ', Depth * 4) + Label;
}