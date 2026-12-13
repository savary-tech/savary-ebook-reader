using System.IO;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using SavaryEBookReader.Models;

namespace SavaryEBookReader.Services;

/// <summary>
/// One search hit: the Occurrence-th match (0-based) in a chapter, with
/// some text on either side for the results list.
/// </summary>
public sealed record SearchResult(
    int SpineIndex,
    int Occurrence,
    string Chapter,
    string Before,
    string Match,
    string After);

/// <summary>
/// Searches the text of every chapter in a book.
///
/// Matching ignores capitals and accents ("cafe" finds "Café"). The page
/// script that highlights a result (PageLayout.FindScript) uses exactly the
/// same rules, so "the 3rd match in chapter 7" means the same text on both sides.
/// </summary>
public static partial class BookSearch
{
    /// <summary>Stop after this many results: more isn't useful to scroll through.</summary>
    public const int MaxResults = 500;

    /// <summary>Shortest search allowed (one letter would match almost everything).</summary>
    public const int MinQueryLength = 2;

    /// <summary>How much text to show on each side of a match.</summary>
    private const int ContextChars = 45;

    /// <summary>
    /// Chapter texts, extracted once per book and reused by later searches.
    /// A ConditionalWeakTable lets the entry disappear with the book itself.
    /// </summary>
    private static readonly ConditionalWeakTable<EpubBook, string[]> TextCache = new();

    /// <summary>
    /// Finds every match of query in the book, in reading order.
    /// Slow-ish on big books the first time (it reads every chapter),
    /// so call it from a background thread.
    /// </summary>
    public static List<SearchResult> Search(EpubBook book, string query, CancellationToken token)
    {
        var results = new List<SearchResult>();

        string needle = Fold(query.Trim());
        if (needle.Length < MinQueryLength)
            return results;

        string[] chapters = GetChapterTexts(book, token);

        for (int spine = 0; spine < chapters.Length; spine++)
        {
            token.ThrowIfCancellationRequested();

            string text = chapters[spine];
            if (text.Length == 0)
                continue;

            // map turns a position in the folded text back into a position
            // in the original text, for the result's snippet.
            string folded = Fold(text, out int[] map);
            string chapterName = ChapterName(book, spine);

            int occurrence = 0;
            int at = folded.IndexOf(needle, StringComparison.Ordinal);
            while (at >= 0)
            {
                int start = map[at];
                int end = map[at + needle.Length - 1] + 1;
                results.Add(MakeResult(spine, occurrence, chapterName, text, start, end - start));
                    if (results.Count >= MaxResults)
                    return results;

                occurrence++;
                // Continue AFTER this match: matches never overlap
                // (the page script counts them the same way).
                at = folded.IndexOf(needle, at + needle.Length, StringComparison.Ordinal);
            }
        }

        return results;
    }

    // ---- Matching rules ------------------------------------------------------

    /// <summary>
    /// Makes text comparable: lowercase, accents removed, and any run of
    /// whitespace (spaces, line breaks, non-breaking spaces) becomes ONE space.
    /// map[i] = the position in the original text of folded character i.
    /// </summary>
    public static string Fold(string text, out int[] map)
    {
        var sb = new StringBuilder(text.Length);
        var positions = new List<int>(text.Length);
        bool lastWasSpace = false;

        for (int i = 0; i < text.Length; i++)
        {
            char f = FoldChar(text[i]);
            if (f == ' ')
            {
                if (lastWasSpace)
                    continue; // already have a space for this run
                lastWasSpace = true;
            }
            else
            {
                lastWasSpace = false;
            }

            sb.Append(f);
            positions.Add(i);
        }

        map = positions.ToArray();
        return sb.ToString();
    }

    /// <summary>Fold without the position map (for the search text itself).</summary>
    public static string Fold(string text) => Fold(text, out _);

    private static char FoldChar(char c)
    {
        if (char.IsWhiteSpace(c))
            return ' ';

        if (c < 128)
            return char.ToLowerInvariant(c); // plain ASCII: fast path

        // Half of an emoji or other 2-part character: can't be normalized alone.
        if (char.IsSurrogate(c))
            return c;

        // "é" decomposes into "e" + an accent mark: keep just the "e".
        string decomposed = c.ToString().Normalize(NormalizationForm.FormD);
        return char.ToLowerInvariant(decomposed[0]);
    }

    // ---- Result text -----------------------------------------------------------

    private static SearchResult MakeResult(int spine, int occurrence, string chapter, string text, int at, int length)
    {
        int beforeStart = Math.Max(0, at - ContextChars);
        int afterEnd = Math.Min(text.Length, at + length + ContextChars);

        string before = Collapse(text[beforeStart..at]);
        string match = Collapse(text.Substring(at, length));
        string after = Collapse(text[(at + length)..afterEnd]);

        // Start and end on whole words, with "…" where the text was cut.
        if (beforeStart > 0)
        {
            int space = before.IndexOf(' ');
            before = "…" + (space >= 0 && space < before.Length - 1 ? before[(space + 1)..] : before);
        }
        if (afterEnd < text.Length)
        {
            int space = after.LastIndexOf(' ');
            after = (space > 0 ? after[..space] : after) + "…";
        }

        return new SearchResult(spine, occurrence, chapter, before.TrimStart(), match, after.TrimEnd());
    }

    /// <summary>Turns line breaks and runs of spaces into single spaces.</summary>
    private static string Collapse(string text) => WhitespaceRun().Replace(text, " ");

    /// <summary>
    /// The chapter's own table-of-contents entry, or the last one before it
    /// (a long chapter may be split over several files), or "Section N".
    /// </summary>
    private static string ChapterName(EpubBook book, int spine)
    {
        TocEntry? exact = book.Toc.FirstOrDefault(t => t.SpineIndex == spine);
        if (exact is not null)
            return exact.Label;

        TocEntry? earlier = book.Toc.LastOrDefault(t => t.SpineIndex >= 0 && t.SpineIndex < spine);
        return earlier?.Label ?? $"Section {spine + 1}";
    }

    // ---- Reading chapter text ----------------------------------------------------

    private static string[] GetChapterTexts(EpubBook book, CancellationToken token)
    {
        if (TextCache.TryGetValue(book, out string[]? cached))
            return cached;

        var texts = new string[book.Spine.Count];
        for (int i = 0; i < texts.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            texts[i] = ReadChapterText(book, book.Spine[i].Href);
        }

        TextCache.AddOrUpdate(book, texts);
        return texts;
    }

    /// <summary>
    /// The text inside &lt;body&gt;, in the same order the browser sees it,
    /// leaving out scripts and styles. "" if the file can't be read.
    /// </summary>
    private static string ReadChapterText(EpubBook book, string href)
    {
        try
        {
            string path = ToDiskPath(book.ContentFolder, href);
            if (!File.Exists(path))
                return "";

            string xml = File.ReadAllText(path);

            // XHTML is XML, but XML only knows 5 named entities (&amp; &lt; &gt;
            // &quot; &apos;). Books often use HTML ones like &nbsp; or &mdash;:
            // turn those into the actual characters first, or parsing fails.
            xml = NamedEntity().Replace(xml, m =>
                m.Groups[1].Value is "amp" or "lt" or "gt" or "quot" or "apos"
                    ? m.Value
                    : WebUtility.HtmlDecode(m.Value));

            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore, // never fetch or expand DTDs
                XmlResolver = null
            };

            using var reader = XmlReader.Create(new StringReader(xml), settings);
            XDocument doc = XDocument.Load(reader);

            XElement? body = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "body");
            if (body is null)
                return "";

            var sb = new StringBuilder();
            foreach (XText node in body.DescendantNodes().OfType<XText>())
            {
                string? parent = node.Parent?.Name.LocalName;
                if (parent is "script" or "style")
                    continue;

                sb.Append(node.Value);
            }
            return sb.ToString();
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            return ""; // a broken chapter just isn't searchable
        }
    }

    /// <summary>"Text/Chapter%201.xhtml#top" -> full path on disk.</summary>
    private static string ToDiskPath(string folder, string href)
    {
        int hash = href.IndexOf('#');
        if (hash >= 0)
            href = href[..hash];

        string relative = Uri.UnescapeDataString(href).Replace('/', Path.DirectorySeparatorChar);
        return Path.Combine(folder, relative);
    }

    [GeneratedRegex(@"&([A-Za-z][A-Za-z0-9]*);")]
    private static partial Regex NamedEntity();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRun();
}