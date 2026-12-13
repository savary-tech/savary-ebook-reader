using System.IO;
using System.Windows;
using System.Windows.Threading;
using SavaryEBookReader.Services;

namespace SavaryEBookReader;

public partial class App : Application
{
    /// <summary>
    /// The .epub Windows asked us to open (double-click, "Open with"), or null.
    /// MainWindow opens this instead of the last book.
    /// </summary>
    public static string? StartupFile { get; private set; }

    private MainWindow? _window;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += App_DispatcherUnhandledException;

        StartupFile = GetFileArgument(e.Args);

        // ---- One copy per user ----
        if (SingleInstance.TryBecomePrimary())
        {
            // We're the first copy: accept books from later copies.
            // The listener runs on a background thread, so hop to the UI thread.
            SingleInstance.StartListening(path =>
                Dispatcher.InvokeAsync(() => _window?.ReceiveFromOtherCopy(path)));
        }
        else if (SingleInstance.SendToPrimary(StartupFile))
        {
            // The running copy has the book now. Exit without opening a window.
            Shutdown();
            return;
        }
        // else: another copy exists but didn't answer (frozen or closing).
        // Start as a normal window rather than do nothing.

        // Load settings first: everything below depends on them.
        SettingsStore.Load();

        // Create the theme brushes before MainWindow opens,
        // so its DynamicResource references find them immediately.
        ThemeManager.Apply(SettingsStore.Current.Theme);

        // Saved font, or "Book's original" if the name isn't in the list anymore.
        FontChoice font = ThemeManager.Fonts.FirstOrDefault(f => f.Name == SettingsStore.Current.FontName)
                          ?? ThemeManager.Fonts[0];
        ThemeManager.SetFont(font);
        // Saved text size (snapped to the nearest size A− / A+ offers) and margins.
        ThemeManager.SetTextSize(SettingsStore.Current.TextSize);
        ThemeManager.SetMargins(SettingsStore.Current.Margins);

        DeleteLeftoverBooks();

        // Replaces StartupUri="MainWindow.xaml".
        _window = new MainWindow();
        MainWindow = _window;
        _window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SingleInstance.Stop();
        base.OnExit(e);
    }

    /// <summary>
    /// The first command-line argument as a full path, or null if there isn't one.
    /// </summary>
    private static string? GetFileArgument(string[] args)
    {
        if (args.Length == 0 || string.IsNullOrWhiteSpace(args[0]))
            return null;

        try
        {
            // Make it absolute HERE: the running copy may have a different
            // current folder, so "book.epub" would mean something else to it.
            return Path.GetFullPath(args[0]);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>
    /// Last line of defense: if any UI code throws an exception nobody
    /// caught, show it instead of letting the app vanish.
    /// </summary>
    private void App_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show($"Something went wrong:\n\n{e.Exception.Message}",
            "Savary EBook Reader", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true; // keep running
    }

    /// <summary>
    /// If the app crashed or was killed, unzipped books stay in %TEMP%.
    /// Clean up any older than a day. The age check keeps us from deleting
    /// a book that a second open copy of the app is showing right now.
    /// </summary>
    private static void DeleteLeftoverBooks()
    {
        string root = Path.Combine(Path.GetTempPath(), "SavaryEBookReader");
        if (!Directory.Exists(root))
            return;

        DateTime cutoff = DateTime.UtcNow.AddDays(-1);

        foreach (string dir in Directory.GetDirectories(root))
        {
            try
            {
                if (Directory.GetCreationTimeUtc(dir) < cutoff)
                    Directory.Delete(dir, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}