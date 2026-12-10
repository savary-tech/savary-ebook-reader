using System.IO;
using System.Windows;
using System.Windows.Threading;
using SavaryEBookReader.Services;

namespace SavaryEBookReader;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += App_DispatcherUnhandledException;

        // Load settings first: everything below depends on them.
        SettingsStore.Load();

        // Create the theme brushes before MainWindow opens,
        // so its DynamicResource references find them immediately.
        ThemeManager.Apply(SettingsStore.Current.Theme);

        // Saved font, or "Book's original" if the name isn't in the list anymore.
        FontChoice font = ThemeManager.Fonts.FirstOrDefault(f => f.Name == SettingsStore.Current.FontName)
                          ?? ThemeManager.Fonts[0];
        ThemeManager.SetFont(font);

        DeleteLeftoverBooks();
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