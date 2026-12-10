using System.IO;
using System.Text.Json;
using SavaryEBookReader.Models;

namespace SavaryEBookReader.Services;

/// <summary>
/// Loads and saves AppSettings, and manages the recent-books list.
///
/// The file lives in %APPDATA%\SavaryEBookReader\settings.json (Roaming
/// AppData: Windows' place for user settings). The installer's uninstall
/// step only clears %LOCALAPPDATA%, so settings survive a reinstall.
/// </summary>
public static class SettingsStore
{
    private static readonly string FolderPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "SavaryEBookReader");

    private static readonly string FilePath = Path.Combine(FolderPath, "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>The settings in use. Call Load() once at startup.</summary>
    public static AppSettings Current { get; private set; } = new();

    // =====================================================================
    //  Load / save
    // =====================================================================

    /// <summary>
    /// Reads settings.json. A missing or damaged file just means "use defaults":
    /// settings are never worth refusing to start over.
    /// </summary>
    public static void Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                string json = File.ReadAllText(FilePath);
                Current = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Current = new AppSettings();
        }

        // A hand-edited file could contain "RecentBooks": null.
        Current.RecentBooks ??= new List<RecentBook>();
    }

    /// <summary>
    /// Writes settings.json. Writes to a temporary file first, then swaps it in,
    /// so a crash or power cut mid-write can't leave a half-written file.
    /// </summary>
    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(FolderPath);

            string tempPath = FilePath + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(Current, JsonOptions));
            File.Move(tempPath, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Couldn't save (disk full, folder locked...). Not worth interrupting
            // the reader for; the next save will try again.
        }
    }

    // =====================================================================
    //  Recent books
    // =====================================================================

    /// <summary>The saved entry for this file, or null if it's never been opened.</summary>
    public static RecentBook? FindRecent(string epubPath)
    {
        string key = Normalize(epubPath);
        return Current.RecentBooks.FirstOrDefault(r =>
            string.Equals(Normalize(r.Path), key, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Records that a book was just opened: moves it to the top of the list
    /// (adding it if new), refreshes its title/author, trims the list to
    /// MaxRecentBooks, and saves. Returns its entry, including any saved position.
    /// </summary>
    public static RecentBook RememberOpened(string epubPath, EpubBook book)
    {
        RecentBook entry = FindRecent(epubPath) ?? new RecentBook { Path = Normalize(epubPath) };

        entry.Title = book.Title;
        entry.Author = book.Author;
        entry.SpineCount = book.Spine.Count;
        entry.LastOpenedUtc = DateTime.UtcNow;

        // If the book changed since last time (fewer chapters), don't point past the end.
        if (entry.SpineIndex >= book.Spine.Count)
        {
            entry.SpineIndex = 0;
            entry.ChapterProgress = 0;
        }

        Current.RecentBooks.Remove(entry);
        Current.RecentBooks.Insert(0, entry);

        if (Current.RecentBooks.Count > AppSettings.MaxRecentBooks)
            Current.RecentBooks.RemoveRange(AppSettings.MaxRecentBooks,
                                            Current.RecentBooks.Count - AppSettings.MaxRecentBooks);

        Save();
        return entry;
    }

    /// <summary>Saves where the reader is in a book.</summary>
    public static void SavePosition(string epubPath, int spineIndex, double chapterProgress)
    {
        RecentBook? entry = FindRecent(epubPath);
        if (entry is null)
            return;

        entry.SpineIndex = spineIndex;
        entry.ChapterProgress = Math.Clamp(chapterProgress, 0, 1);
        Save();
    }

    /// <summary>Removes a book from the list (e.g. its file no longer exists).</summary>
    public static void Forget(string epubPath)
    {
        RecentBook? entry = FindRecent(epubPath);
        if (entry is not null && Current.RecentBooks.Remove(entry))
            Save();
    }

    /// <summary>
    /// Turns any spelling of a path into one standard form, so
    /// "C:\Books\..\Books\a.epub" and "C:\Books\a.epub" count as the same file.
    /// </summary>
    private static string Normalize(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }
}