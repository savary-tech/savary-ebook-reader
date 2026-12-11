using System.IO;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using SavaryEBookReader.Models;

namespace SavaryEBookReader.Services;

/// <summary>
/// Opens a .epub file and turns it into an EpubBook.
///
/// An EPUB is a ZIP file containing:
///   META-INF/container.xml   -> says where the .opf file is
///   *.opf (the "package")    -> metadata, list of all files (manifest),
///                               and reading order (spine)
///   nav.xhtml (EPUB 3) or
///   toc.ncx   (EPUB 2)       -> the table of contents
///   *.xhtml, *.css, images   -> the actual content
/// </summary>
public static class EpubParser
{
    // XML namespaces used by the different EPUB files.
    private static readonly XNamespace ContainerNs = "urn:oasis:names:tc:opendocument:xmlns:container";
    private static readonly XNamespace OpfNs = "http://www.idpf.org/2007/opf";
    private static readonly XNamespace DcNs = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace NcxNs = "http://www.daisy.org/z3986/2005/ncx/";
    private static readonly XNamespace XhtmlNs = "http://www.w3.org/1999/xhtml";
    private static readonly XNamespace EpubOpsNs = "http://www.idpf.org/2007/ops";

    /// <summary>One entry from the OPF manifest.</summary>
    private record ManifestItem(string Href, string MediaType, string Properties);

    /// <summary>
    /// Unzips the EPUB to a temp folder and reads its structure.
    /// Throws an exception if the file isn't a usable EPUB.
    /// </summary>
    public static EpubBook Open(string epubPath)
    {
        string folder = Path.Combine(
            Path.GetTempPath(), "SavaryEBookReader", Guid.NewGuid().ToString("N"));

        try
        {
            // ---- 1. Unzip ------------------------------------------------
            ZipFile.ExtractToDirectory(epubPath, folder);

            var book = new EpubBook { ContentFolder = folder };

            // ---- 2. container.xml -> where is the .opf? -------------------
            string containerPath = Path.Combine(folder, "META-INF", "container.xml");
            if (!File.Exists(containerPath))
                throw new InvalidDataException("Not a valid EPUB: META-INF/container.xml is missing.");

            XDocument container = LoadXml(containerPath);
            string opfHref = container
                .Descendants(ContainerNs + "rootfile")
                .Select(e => (string?)e.Attribute("full-path"))
                .FirstOrDefault(p => !string.IsNullOrWhiteSpace(p))
                ?? throw new InvalidDataException("Not a valid EPUB: no package (.opf) file listed.");

            string opfDir = GetDirectory(opfHref);
            XDocument opf = LoadXml(ToDiskPath(folder, opfHref));
            XElement root = opf.Root
                ?? throw new InvalidDataException("The package (.opf) file is empty.");

            // ---- 3. Metadata (title, author) -----------------------------
            XElement? metadata = root.Element(OpfNs + "metadata");

            string? title = metadata?.Element(DcNs + "title")?.Value;
            book.Title = string.IsNullOrWhiteSpace(title)
                ? Path.GetFileNameWithoutExtension(epubPath)
                : Clean(title);

            var creators = metadata?.Elements(DcNs + "creator").Select(c => Clean(c.Value))
                           ?? Enumerable.Empty<string>();
            book.Author = string.Join(", ", creators.Where(c => c.Length > 0));

            // ---- 4. Manifest: id -> file ---------------------------------
            var manifest = new Dictionary<string, ManifestItem>();
            foreach (XElement item in root.Element(OpfNs + "manifest")?.Elements(OpfNs + "item")
                                      ?? Enumerable.Empty<XElement>())
            {
                string? id = (string?)item.Attribute("id");
                string? href = (string?)item.Attribute("href");
                if (id is null || href is null) continue;

                manifest[id] = new ManifestItem(
                    ResolvePath(opfDir, href),
                    (string?)item.Attribute("media-type") ?? "",
                    (string?)item.Attribute("properties") ?? "");
            }

            // ---- 5. Spine: reading order ---------------------------------
            XElement? spine = root.Element(OpfNs + "spine");
            foreach (XElement itemref in spine?.Elements(OpfNs + "itemref")
                                         ?? Enumerable.Empty<XElement>())
            {
                string? idref = (string?)itemref.Attribute("idref");
                if (idref is not null && manifest.TryGetValue(idref, out ManifestItem? mi))
                    book.Spine.Add(new SpineItem { Id = idref, Href = mi.Href });
            }

            if (book.Spine.Count == 0)
                throw new InvalidDataException("This EPUB has no readable chapters.");

            // ---- 6. Table of contents ------------------------------------
            // Try EPUB 3 nav document first...
            ManifestItem? nav = manifest.Values.FirstOrDefault(m =>
                m.Properties.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("nav"));
            if (nav is not null)
                TryRead(() => ReadNav(book, nav.Href));

            // ...then EPUB 2 NCX...
            if (book.Toc.Count == 0)
            {
                string? ncxId = (string?)spine?.Attribute("toc");
                ManifestItem? ncx =
                    (ncxId is not null && manifest.TryGetValue(ncxId, out ManifestItem? byId)) ? byId
                    : manifest.Values.FirstOrDefault(m => m.MediaType == "application/x-dtbncx+xml");

                if (ncx is not null)
                    TryRead(() => ReadNcx(book, ncx.Href));
            }

            // ...and if neither worked, list the spine files.
            if (book.Toc.Count == 0)
            {
                for (int i = 0; i < book.Spine.Count; i++)
                    book.Toc.Add(new TocEntry { Label = $"Section {i + 1}", Href = book.Spine[i].Href });
            }

            // ---- 7. Link each TOC entry to its chapter file ----------------
            LinkTocToSpine(book);

            return book;
        }
        catch
        {
            // Don't leave half-extracted junk in the temp folder.
            DeleteFolder(folder);
            throw;
        }
    }

    /// <summary>
    /// Deletes the book's temp folder. Call when closing a book.
    /// </summary>
    public static void Close(EpubBook book) => DeleteFolder(book.ContentFolder);

    // =====================================================================
    //  Table of contents readers
    // =====================================================================

    /// <summary>EPUB 3: an XHTML page with &lt;nav epub:type="toc"&gt;&lt;ol&gt;&lt;li&gt;&lt;a&gt;...</summary>
    private static void ReadNav(EpubBook book, string navHref)
    {
        XDocument doc = LoadXml(ToDiskPath(book.ContentFolder, navHref));
        string navDir = GetDirectory(navHref);

        var navs = doc.Descendants(XhtmlNs + "nav").ToList();
        XElement? tocNav =
            navs.FirstOrDefault(n => ((string?)n.Attribute(EpubOpsNs + "type") ?? "").Contains("toc"))
            ?? navs.FirstOrDefault();

        XElement? list = tocNav?.Element(XhtmlNs + "ol");
        if (list is not null)
            AddNavList(book, list, navDir, depth: 0);
    }

    private static void AddNavList(EpubBook book, XElement ol, string baseDir, int depth)
    {
        foreach (XElement li in ol.Elements(XhtmlNs + "li"))
        {
            XElement? link = li.Element(XhtmlNs + "a");
            string? href = (string?)link?.Attribute("href");
            string label = Clean(link?.Value);

            if (href is not null && label.Length > 0)
                book.Toc.Add(new TocEntry { Label = label, Depth = depth, Href = ResolvePath(baseDir, href) });

            XElement? childList = li.Element(XhtmlNs + "ol");
            if (childList is not null)
                AddNavList(book, childList, baseDir, depth + 1);
        }
    }

    /// <summary>EPUB 2: toc.ncx with &lt;navMap&gt;&lt;navPoint&gt;...</summary>
    private static void ReadNcx(EpubBook book, string ncxHref)
    {
        XDocument doc = LoadXml(ToDiskPath(book.ContentFolder, ncxHref));
        XElement? navMap = doc.Root?.Element(NcxNs + "navMap");
        if (navMap is not null)
            AddNavPoints(book, navMap, GetDirectory(ncxHref), depth: 0);
    }

    private static void AddNavPoints(EpubBook book, XElement parent, string baseDir, int depth)
    {
        foreach (XElement point in parent.Elements(NcxNs + "navPoint"))
        {
            string label = Clean(point.Element(NcxNs + "navLabel")?.Element(NcxNs + "text")?.Value);
            string? src = (string?)point.Element(NcxNs + "content")?.Attribute("src");

            if (src is not null && label.Length > 0)
                book.Toc.Add(new TocEntry { Label = label, Depth = depth, Href = ResolvePath(baseDir, src) });

            AddNavPoints(book, point, baseDir, depth + 1);
        }
    }

    /// <summary>
    /// A broken TOC shouldn't stop the book from opening:
    /// on failure we just fall through to the next option.
    /// </summary>
    private static void TryRead(Action read)
    {
        try { read(); }
        catch (Exception ex) when (ex is XmlException or IOException) { }
    }

    /// <summary>
    /// Sets each TOC entry's SpineIndex: which chapter file it points into.
    /// "OEBPS/Text/ch3.xhtml#sec2" -> the spine item whose Href is "OEBPS/Text/ch3.xhtml".
    /// Entries pointing at files outside the reading order get -1.
    /// </summary>
    private static void LinkTocToSpine(EpubBook book)
    {
        // File -> position in the reading order, built once for quick lookups.
        var spineByFile = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < book.Spine.Count; i++)
            spineByFile.TryAdd(FileKey(book.Spine[i].Href), i);

        foreach (TocEntry entry in book.Toc)
        {
            entry.SpineIndex = spineByFile.TryGetValue(FileKey(entry.Href), out int index)
                ? index
                : -1;
        }
    }

    /// <summary>
    /// The file part of an href, decoded, for comparing:
    /// "Text/Chapter%203.xhtml#top" -> "Text/Chapter 3.xhtml".
    /// </summary>
    private static string FileKey(string href)
    {
        int hash = href.IndexOf('#');
        if (hash >= 0)
            href = href[..hash];

        return Uri.UnescapeDataString(href);
    }

    // =====================================================================
    //  Helpers
    // =====================================================================

    /// <summary>
    /// Loads XML safely: DTDs are skipped so a book can't make us
    /// download anything or expand huge entity definitions.
    /// </summary>
    private static XDocument LoadXml(string path)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null
        };
        using XmlReader reader = XmlReader.Create(path, settings);
        return XDocument.Load(reader);
    }

    /// <summary>
    /// Combines a folder and a relative href, handling "./" and "../".
    /// Keeps any "#fragment". Result uses forward slashes, e.g.
    /// ResolvePath("OEBPS/Text", "../Images/a.png") -> "OEBPS/Images/a.png"
    /// </summary>
    private static string ResolvePath(string baseDir, string href)
    {
        string fragment = "";
        int hash = href.IndexOf('#');
        if (hash >= 0)
        {
            fragment = href[hash..];
            href = href[..hash];
        }

        var parts = baseDir.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        foreach (string segment in href.Split('/'))
        {
            if (segment is "" or ".") continue;
            if (segment == "..")
            {
                if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
            }
            else
            {
                parts.Add(segment);
            }
        }

        return string.Join("/", parts) + fragment;
    }

    /// <summary>"OEBPS/content.opf" -> "OEBPS";  "content.opf" -> ""</summary>
    private static string GetDirectory(string path)
    {
        int slash = path.LastIndexOf('/');
        return slash < 0 ? "" : path[..slash];
    }

    /// <summary>
    /// Turns an href (URL-style, may contain %20 or #anchor) into a real file path.
    /// </summary>
    private static string ToDiskPath(string folder, string href)
    {
        int hash = href.IndexOf('#');
        if (hash >= 0) href = href[..hash];

        string relative = Uri.UnescapeDataString(href).Replace('/', Path.DirectorySeparatorChar);
        return Path.Combine(folder, relative);
    }

    /// <summary>Trims and collapses runs of whitespace/newlines into single spaces.</summary>
    private static string Clean(string? text) =>
        text is null
            ? ""
            : string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static void DeleteFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
        catch (IOException) { }               // file still in use: leave it, it's in Temp
        catch (UnauthorizedAccessException) { }
    }
}