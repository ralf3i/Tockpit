using System.Text.Json;
using Avalonia;
using Avalonia.Controls;

namespace Tockpit
{
    // Merkt sich Position, Größe und Maximiert-Zustand von Arbeitsfenstern (Sitzplan,
    // Prüfungskalender, …) pro Fenstertyp in window_placement.json im AppData-Ordner.
    //
    // Beim Öffnen:
    //   - gespeicherte Position liegt auf einem angeschlossenen Bildschirm → dorthin
    //   - sonst (noch nichts gespeichert, Bildschirm abgesteckt) → mittig über dem Hauptfenster
    //   - ist schon ein Fenster desselben Typs an dieser Stelle offen → leicht versetzt
    //
    // Aufruf vor Show():  WindowPlacement.Attach(win, "Sitzplan", this);
    public static class WindowPlacement
    {
        private sealed class Entry
        {
            public double Width { get; set; }
            public double Height { get; set; }
            public int X { get; set; }
            public int Y { get; set; }
            public bool Maximized { get; set; }
        }

        private const int CascadeOffset = 30;

        private static readonly string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Tockpit", "window_placement.json");

        private static Dictionary<string, Entry>? _entries;
        private static readonly Dictionary<string, List<Window>> _open = new();

        public static void Attach(Window win, string key, Window? owner)
        {
            var entries = Load();
            entries.TryGetValue(key, out var saved);

            if (saved != null)
            {
                if (saved.Width >= win.MinWidth && saved.Width > 0) win.Width = saved.Width;
                if (saved.Height >= win.MinHeight && saved.Height > 0) win.Height = saved.Height;
            }

            if (!_open.TryGetValue(key, out var openOfKind)) _open[key] = openOfKind = new List<Window>();

            PixelPoint? pos = null;
            if (saved != null && IsOnScreen(owner ?? win, new PixelPoint(saved.X, saved.Y)))
                pos = new PixelPoint(saved.X, saved.Y);
            else if (owner != null)
                pos = CenterOver(owner, win);

            if (pos is { } p)
            {
                // nicht exakt über einem schon offenen Fenster desselben Typs
                while (openOfKind.Any(w => w.Position == p))
                    p = new PixelPoint(p.X + CascadeOffset, p.Y + CascadeOffset);
                win.WindowStartupLocation = WindowStartupLocation.Manual;
                win.Position = p;
            }

            // Nur maximieren, wenn die gespeicherte Position gültig war (sonst wäre es
            // womöglich auf dem falschen Bildschirm) und noch kein gleiches Fenster offen ist.
            if (saved?.Maximized == true && pos != null && openOfKind.Count == 0 &&
                IsOnScreen(owner ?? win, new PixelPoint(saved.X, saved.Y)))
                win.WindowState = WindowState.Maximized;

            Track(win, key, openOfKind);
        }

        private static void Track(Window win, string key, List<Window> openOfKind)
        {
            openOfKind.Add(win);
            var normalPos = win.Position;
            var normalSize = new Size(win.Width, win.Height);

            win.PositionChanged += (_, e) =>
            {
                if (win.WindowState == WindowState.Normal) normalPos = e.Point;
            };
            win.PropertyChanged += (_, e) =>
            {
                if (e.Property == TopLevel.ClientSizeProperty && win.WindowState == WindowState.Normal)
                    normalSize = win.ClientSize;
            };
            // Werte beim Schließen-Versuch erfassen, solange das Fenster noch existiert –
            // in Closed liefert Position auf macOS schon (0,0).
            var maximized = false;
            win.Closing += (_, _) =>
            {
                maximized = win.WindowState == WindowState.Maximized;
                if (win.WindowState == WindowState.Normal)
                {
                    normalPos = win.Position;
                    normalSize = win.ClientSize;
                }
            };
            win.Closed += (_, _) =>
            {
                openOfKind.Remove(win);
                var entries = Load();
                entries[key] = new Entry
                {
                    Width = normalSize.Width,
                    Height = normalSize.Height,
                    X = normalPos.X,
                    Y = normalPos.Y,
                    Maximized = maximized,
                };
                Save(entries);
            };
        }

        // Punkt in der Titelleiste (etwas eingerückt) muss auf einem Bildschirm liegen.
        private static bool IsOnScreen(Window reference, PixelPoint topLeft)
        {
            try
            {
                var probe = new PixelPoint(topLeft.X + 100, topLeft.Y + 15);
                var screens = reference.Screens?.All;
                return screens != null && screens.Any(s => s.WorkingArea.Contains(probe));
            }
            catch { return false; }
        }

        private static PixelPoint? CenterOver(Window owner, Window win)
        {
            if (double.IsNaN(win.Width) || double.IsNaN(win.Height)) return null;
            var scale = owner.DesktopScaling;
            var ownerW = owner.ClientSize.Width * scale;
            var ownerH = owner.ClientSize.Height * scale;
            var x = owner.Position.X + (int)((ownerW - win.Width * scale) / 2);
            var y = owner.Position.Y + (int)((ownerH - win.Height * scale) / 2);
            return new PixelPoint(Math.Max(x, owner.Position.X), Math.Max(y, owner.Position.Y));
        }

        private static Dictionary<string, Entry> Load()
        {
            if (_entries != null) return _entries;
            try
            {
                if (File.Exists(FilePath))
                    _entries = JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(FilePath));
            }
            catch { }
            return _entries ??= new Dictionary<string, Entry>();
        }

        private static void Save(Dictionary<string, Entry> entries)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(entries,
                    new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }
    }
}
