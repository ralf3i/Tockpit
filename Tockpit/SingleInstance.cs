using System.IO.Pipes;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

namespace Tockpit;

/// <summary>
/// Verhindert einen zweiten Start von Tockpit (pro Benutzer):
/// Die erste Instanz hält eine exklusiv gesperrte Datei offen. Eine zweite Instanz bekommt die Sperre nicht,
/// meldet sich über eine lokale Pipe bei der ersten (die ihr Fenster nach vorne holt) und beendet sich.
/// </summary>
internal static class SingleInstance
{
    private static readonly string Id = "Tockpit-" + Environment.UserName;
    private static FileStream? _lock;

    /// <summary>true = diese Instanz ist die erste und darf starten.</summary>
    public static bool TryAcquire()
    {
        try
        {
            var file = Path.Combine(Path.GetTempPath(), Id + ".lock");
            _lock = new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            NotifyFirstInstance();
            return false;
        }
        catch
        {
            return true;   // Sperre nicht möglich (z. B. Rechte) → lieber starten als gar nicht
        }
    }

    private static void NotifyFirstInstance()
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", Id, PipeDirection.Out);
            pipe.Connect(2000);
            pipe.WriteByte(1);
        }
        catch { /* erste Instanz antwortet nicht – trotzdem nicht doppelt starten */ }
    }

    /// <summary>In der ersten Instanz: auf Meldungen weiterer Starts warten und dann das Hauptfenster zeigen.</summary>
    public static void ListenForActivation(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var thread = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var pipe = new NamedPipeServerStream(Id, PipeDirection.In, 1);
                    pipe.WaitForConnection();
                    pipe.ReadByte();
                    Dispatcher.UIThread.Post(() => BringToFront(desktop.MainWindow));
                }
                catch
                {
                    Thread.Sleep(1000);
                }
            }
        }) { IsBackground = true, Name = "SingleInstance" };
        thread.Start();
    }

    private static void BringToFront(Window? w)
    {
        if (w == null) return;
        if (!w.IsVisible) w.Show();
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
        // Fallback, falls das Betriebssystem das Aktivieren einer Hintergrund-App blockiert
        w.Topmost = true;
        w.Topmost = false;
    }
}
