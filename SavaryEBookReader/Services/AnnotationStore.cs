using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SavaryEBookReader.Models;

namespace SavaryEBookReader.Services;

/// <summary>
/// Loads and saves each book's bookmarks and highlights.
///
/// One file per book, in %APPDATA%\SavaryEBookReader\Annotations\.
/// The file name is a fingerprint (hash) of the book's path, so any
/// path, however long or oddly named, gives a short, safe file name.
/// </summary>
public static class AnnotationStore
{
    private static readonly string FolderPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "SavaryEBookReader", "Annotations");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>
    /// The book's notes, or an empty set if it has none yet.
    /// Never throws: a damaged file is set aside (not deleted) and
    /// the book starts with no notes.
    /// </summary>
    public static BookAnnotations Load(string bookPath)
    {
        string file = FileFor(bookPath);

        try
        {
            if (File.Exists(file))
            {
                string json = File.ReadAllText(file);
                BookAnnotations? loaded = JsonSerializer.Deserialize<BookAnnotations>(json);
                if (loaded is not null)
                    return loaded;
            }
        }
        catch (JsonException)
        {
            // Damaged (e.g. hand-edited with a typo). Rename it instead of
            // overwriting it on the next save, so it can still be repaired.
            SetAside(file);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        return new BookAnnotations { BookPath = bookPath };
    }

    /// <summary>
    /// Saves the book's notes: written to a temporary file first, then
    /// swapped in, so a crash mid-save can't leave a half-written file.
    /// </summary>
    public static void Save(BookAnnotations notes)
    {
        try
        {
            Directory.CreateDirectory(FolderPath);

            string file = FileFor(notes.BookPath);
            string temp = file + ".tmp";

            File.WriteAllText(temp, JsonSerializer.Serialize(notes, JsonOptions));
            File.Move(temp, file, overwrite: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// "C:\Books\Alice.epub" -> "...\Annotations\9f86d081884c7d65.json".
    /// The same book path always gives the same name. Windows paths ignore
    /// capitals, so the path is uppercased first: "alice.EPUB" = "Alice.epub".
    /// </summary>
    private static string FileFor(string bookPath)
    {
        string normalized;
        try
        {
            normalized = Path.GetFullPath(bookPath).ToUpperInvariant();
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            normalized = bookPath.ToUpperInvariant();
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        string name = Convert.ToHexString(hash, 0, 8).ToLowerInvariant(); // first 8 bytes = 16 characters

        return Path.Combine(FolderPath, name + ".json");
    }

    /// <summary>Renames a damaged file to "name.damaged-20261213-190211.json".</summary>
    private static void SetAside(string file)
    {
        try
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string aside = Path.ChangeExtension(file, $".damaged-{stamp}.json");
            File.Move(file, aside);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}