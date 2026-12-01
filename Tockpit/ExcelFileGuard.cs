using Avalonia.Controls;

namespace Tockpit
{
    // Prüft vor jedem Schreibzugriff, ob die xlsx-Datei gerade (z.B. in Excel) geöffnet ist,
    // und lässt den Benutzer sie schließen, bevor die Operation weiterläuft.
    // Avalonia-Dialoge sind nur async erreichbar (kein blockierendes MessageBox wie in WPF),
    // daher ist das hier (anders als im WPF-Original) eine async-Methode - jeder Call-Site muss awaiten.
    public static class ExcelFileGuard
    {
        // true = Datei ist beschreibbar (oder existiert noch nicht) → Operation darf starten.
        // false = Benutzer hat abgebrochen.
        public static async Task<bool> EnsureWritableAsync(string? path, Window owner)
        {
            while (IsOpen(path))
            {
                var text = $"Die Excel-Datei ist noch geöffnet:\n{path}\n\n" +
                           "Bitte in Excel schließen und dann auf \"OK\" klicken.";
                var ok = await DialogHelper.ShowOkCancelAsync(owner, text, "Excel-Datei ist geöffnet");
                if (!ok) return false;
            }
            return true;
        }

        // true = Datei existiert und ist gerade (z. B. in Excel) geöffnet.
        public static bool IsOpen(string? path) =>
            !string.IsNullOrEmpty(path) && File.Exists(path) && IsLocked(path);

        private static bool IsLocked(string path)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                return false;
            }
            catch (IOException) { return true; }
            catch { return false; } // z.B. schreibgeschützt → der eigentliche Schreibvorgang meldet das
        }
    }
}
