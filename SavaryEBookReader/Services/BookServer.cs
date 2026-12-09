using System.IO;
using Microsoft.Web.WebView2.Core;
using SavaryEBookReader.Models;

namespace SavaryEBookReader.Services;

/// <summary>
/// Serves the unzipped book's files to WebView2 at https://book.example/...
///
/// We do this ourselves (instead of SetVirtualHostNameToFolderMapping) so
/// every file goes out with a Content-Security-Policy header that forbids
/// the BOOK from running scripts. Scripts the APP injects with
/// ExecuteScriptAsync aren't affected, so our page-turning code still works.
/// </summary>
public static class BookServer
{
    /// <summary>Fake address for the book. .example is reserved, so it never clashes with a real site.</summary>
    public const string Host = "book.example";

    /// <summary>Which requests WebView2 should hand to us.</summary>
    public const string UrlFilter = "https://" + Host + "/*";

    /// <summary>
    /// script-src 'none': no &lt;script&gt; tags, no onclick="...", no javascript: links.
    /// object-src 'none': no plugins/embedded objects either.
    /// Styles, images and fonts are unaffected.
    /// </summary>
    private const string ContentSecurityPolicy = "script-src 'none'; object-src 'none'";

    /// <summary>File extension -> what the browser should treat it as.</summary>
    private static readonly Dictionary<string, string> MimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        // Pages
        [".xhtml"] = "application/xhtml+xml",
        [".xht"] = "application/xhtml+xml",
        [".html"] = "text/html",
        [".htm"] = "text/html",
        [".xml"] = "application/xml",
        // Styles
        [".css"] = "text/css",
        // Images
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".png"] = "image/png",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".svg"] = "image/svg+xml",
        // Fonts
        [".ttf"] = "font/ttf",
        [".otf"] = "font/otf",
        [".woff"] = "font/woff",
        [".woff2"] = "font/woff2",
        // Media
        [".mp3"] = "audio/mpeg",
        [".mp4"] = "video/mp4",
    };

    /// <summary>
    /// Builds the response for one request: the file's bytes with the right
    /// type and the no-scripts rule, or 404 if it doesn't exist.
    /// </summary>
    public static CoreWebView2WebResourceResponse Respond(
        CoreWebView2Environment environment, EpubBook? book, string requestUri)
    {
        string? path = book is null ? null : ResolveFile(book, requestUri);
        if (path is null)
            return NotFound(environment);

        byte[] bytes;
        try
        {
            // Read the whole file into memory instead of handing WebView2 an open file:
            // an open file stays locked, which would stop us deleting the temp folder later.
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return NotFound(environment);
        }

        string mime = MimeTypes.GetValueOrDefault(Path.GetExtension(path), "application/octet-stream");
        string headers =
            $"Content-Type: {mime}\r\n" +
            $"Content-Security-Policy: {ContentSecurityPolicy}\r\n" +
            "Cache-Control: no-store";

        return environment.CreateWebResourceResponse(new MemoryStream(bytes), 200, "OK", headers);
    }

    /// <summary>
    /// "https://book.example/OEBPS/Text/ch%201.xhtml" -> "%TEMP%\...\OEBPS\Text\ch 1.xhtml",
    /// or null if it doesn't exist or points outside the book's folder.
    /// </summary>
    private static string? ResolveFile(EpubBook book, string requestUri)
    {
        if (!Uri.TryCreate(requestUri, UriKind.Absolute, out Uri? uri))
            return null;

        string relative = Uri.UnescapeDataString(uri.AbsolutePath).TrimStart('/');

        string root = Path.GetFullPath(book.ContentFolder)
                          .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string full = Path.GetFullPath(Path.Combine(root, relative));

        // Never serve anything outside the book's folder (e.g. via "../../").
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            return null;

        return File.Exists(full) ? full : null;
    }

    private static CoreWebView2WebResourceResponse NotFound(CoreWebView2Environment environment) =>
        environment.CreateWebResourceResponse(null, 404, "Not Found", "");
}