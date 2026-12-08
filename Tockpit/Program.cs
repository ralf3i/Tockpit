using Avalonia;

namespace Tockpit;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (!SingleInstance.TryAcquire()) return;   // läuft schon → dort nach vorne geholt
        MigrateLegacyAppData();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .WithInterFont()
        .LogToTrace();

    // Die App hieß früher "WebUntisViewer": Einstellungen und Caches einmalig
    // nach %AppData%\Tockpit übernehmen, falls dort noch nichts liegt.
    private static void MigrateLegacyAppData()
    {
        try
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var oldDir = Path.Combine(appData, "WebUntisViewer");
            var newDir = Path.Combine(appData, "Tockpit");
            if (!Directory.Exists(oldDir) || Directory.Exists(newDir)) return;
            CopyDirectory(oldDir, newDir);
        }
        catch
        {
            // Migration ist optional – App startet notfalls mit Standardwerten.
        }
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: false);
        foreach (var dir in Directory.GetDirectories(source))
            CopyDirectory(dir, Path.Combine(target, Path.GetFileName(dir)));
    }
}
