using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace Tockpit
{
    public partial class SettingsWindow : Window
    {
        private readonly AppSettings _settings;

        public SettingsWindow(AppSettings settings)
        {
            InitializeComponent();
            _settings = settings;
            DataPathBox.Text = settings.DataPath;
            PhotoPathBox.Text = settings.PhotoFolder;
            WerkstaetteListPathBox.Text = settings.WerkstaetteListPath;
            SeatingExcelMaskBox.Text = settings.SeatingExcelMask;
            SeatingExcelMaskHint.Text = ExcelPathMask.Help;
            MoodleUrlBox.Text = settings.MoodleUrl;
            PlusReasonsBox.Text = string.Join("\n", settings.PlusReasons);
            WeightedDiceCheck.IsChecked = settings.WeightedDice;
            WarnMissingExamsCheck.IsChecked = settings.WarnMissingExams;
            MinusReasonsBox.Text = string.Join("\n", settings.MinusReasons);
            ExcelDebugLogCheck.IsChecked = settings.ExcelDebugLog;
            MobileEnabledCheck.IsChecked = settings.MobileEnabled;
            MobilePortBox.Text = settings.MobilePort.ToString();
            MobileHttpsCheck.IsChecked = settings.MobileHttps;
            MobileHttpsPortBox.Text = settings.MobileHttpsPort.ToString();
            if (settings.Theme == "Dark")
                ThemeDark.IsChecked = true;
            else
                ThemeLight.IsChecked = true;
        }

        public static string ResolvePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return path;
            if (path == "~" || path.StartsWith("~/"))
                path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path.TrimStart('~', '/'));
            if (Path.IsPathRooted(path)) return path;
            var exeDir = AppDomain.CurrentDomain.BaseDirectory;
            return Path.GetFullPath(Path.Combine(exeDir, path));
        }

        public static string MakeRelativeIfPossible(string absolutePath)
        {
            if (string.IsNullOrWhiteSpace(absolutePath)) return absolutePath;
            var exeDir = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory)
                             .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var abs = Path.GetFullPath(absolutePath)
                             .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (abs.StartsWith(exeDir, StringComparison.OrdinalIgnoreCase))
            {
                var rel = ".\\" + abs.Substring(exeDir.Length).TrimEnd('\\', '/');
                return rel;
            }
            return absolutePath.TrimEnd('\\', '/');
        }

        private async void BrowseDataPath_Click(object? sender, RoutedEventArgs e)
        {
            var chosen = await DialogHelper.PickFolderAsync(this, "Datenpfad waehlen", ResolvePath(DataPathBox.Text ?? ""));
            if (chosen != null) DataPathBox.Text = MakeRelativeIfPossible(chosen);
        }

        /// <summary>
        /// Ordner "&lt;sub&gt;/&lt;prefix&gt;&lt;Schuljahr&gt;" unter dem angegebenen Basisordner (ab August zählt das
        /// neue Schuljahr), z. B. ~/Library/Application Support/Tockpit/Fotos2026/ – am Mac/Linux mit "~" abgekürzt.
        /// </summary>
        private static string SchoolYearFolder(Environment.SpecialFolder baseFolder, string sub, string prefix)
        {
            var now = DateTime.Now;
            int year = now.Month >= 8 ? now.Year : now.Year - 1;
            var path = Path.Combine(Environment.GetFolderPath(baseFolder),
                                    sub, $"{prefix}{year}") + Path.DirectorySeparatorChar;
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!OperatingSystem.IsWindows() && path.StartsWith(home + "/"))
                path = "~" + path[home.Length..];
            return path;
        }

        // Ordner werden beim ersten Foto bzw. der ersten Excel-Datei angelegt.
        private void PhotoPathWizard_Click(object? sender, RoutedEventArgs e) =>
            PhotoPathBox.Text = SchoolYearFolder(Environment.SpecialFolder.ApplicationData, "Tockpit", "Fotos");

        // Excel-Dateien gehören dem Benutzer → in "Dokumente", nicht zu den Einstellungen.
        // <Subject> im Dateinamen, weil jede Datei genau ein Blatt "Mitarbeit" hat (sonst teilen sich Fächer einer Klasse eine Liste).
        private void ExcelMaskWizard_Click(object? sender, RoutedEventArgs e) =>
            SeatingExcelMaskBox.Text = Path.Combine(SchoolYearFolder(Environment.SpecialFolder.MyDocuments, "Unterricht", ""),
                                                    "<Class>", "Tockpit_<Subject>.xlsx");

        private async void BrowsePhotoPath_Click(object? sender, RoutedEventArgs e)
        {
            var chosen = await DialogHelper.PickFolderAsync(this, "Foto-Basisordner waehlen", ResolvePath(PhotoPathBox.Text ?? ""));
            if (chosen != null) PhotoPathBox.Text = MakeRelativeIfPossible(chosen);
        }

        private async void BrowseWerkstaetteList_Click(object? sender, RoutedEventArgs e)
        {
            var chosen = await DialogHelper.PickOpenFileAsync(this, "Werkstätten-Liste (CSV) waehlen",
                ("CSV-Dateien", new[] { "csv" }), ("Alle Dateien", new[] { "*" }));
            if (chosen == null) return;
            WerkstaetteListPathBox.Text = MakeRelativeIfPossible(chosen);
        }

        private void Theme_Checked(object? sender, RoutedEventArgs e)
        {
            var theme = (ThemeDark?.IsChecked == true) ? "Dark" : "Light";
            ThemeManager.Apply(theme);
        }

        private async void TestMoodleBtn_Click(object? sender, RoutedEventArgs e)
        {
            var url  = (MoodleUrlBox.Text ?? "").Trim();
            var user = _settings.Username;
            var pass = _settings.Password;
            if (string.IsNullOrEmpty(url))
            {
                MoodleTestResult.Text = "Bitte Moodle-URL eingeben.";
                MoodleTestResult.Foreground = Brushes.OrangeRed;
                return;
            }
            if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(pass))
            {
                MoodleTestResult.Text = "Kein Passwort gespeichert. Bitte 'Passwort merken' in WebUntis aktivieren.";
                MoodleTestResult.Foreground = Brushes.OrangeRed;
                return;
            }
            TestMoodleBtn.IsEnabled = false;
            MoodleTestResult.Text = "Verbinde …";
            MoodleTestResult.Foreground = Brushes.Gray;
            try
            {
                var svc = new MoodleService();
                await svc.LoginAsync(url, user, pass);
                var courses = await svc.GetMyCoursesAsync();
                MoodleTestResult.Text = $"✓ Verbindung OK — {courses.Count} Kurs(e) gefunden.";
                MoodleTestResult.Foreground = Brushes.Green;
            }
            catch (Exception ex)
            {
                MoodleTestResult.Text = $"✗ Fehler: {ex.Message}";
                MoodleTestResult.Foreground = Brushes.Red;
            }
            finally { TestMoodleBtn.IsEnabled = true; }
        }

        private void SaveBtn_Click(object? sender, RoutedEventArgs e)
        {
            _settings.DataPath      = (DataPathBox.Text ?? "").Trim();
            _settings.PhotoFolder   = (PhotoPathBox.Text ?? "").Trim();
            _settings.WerkstaetteListPath = (WerkstaetteListPathBox.Text ?? "").Trim();
            _settings.SeatingExcelMask = (SeatingExcelMaskBox.Text ?? "").Trim();
            _settings.Theme        = (ThemeDark?.IsChecked == true) ? "Dark" : "Light";
            _settings.MoodleUrl     = (MoodleUrlBox.Text ?? "").Trim();
            _settings.ExcelDebugLog = ExcelDebugLogCheck.IsChecked == true;
            _settings.MobileEnabled = MobileEnabledCheck.IsChecked == true;
            if (int.TryParse(MobilePortBox.Text, out int port) && port is >= 1024 and <= 65535)
                _settings.MobilePort = port;
            _settings.MobileHttps = MobileHttpsCheck.IsChecked == true;
            if (int.TryParse(MobileHttpsPortBox.Text, out int hport) && hport is >= 1024 and <= 65535 && hport != _settings.MobilePort)
                _settings.MobileHttpsPort = hport;
            _settings.PlusReasons   = ReasonLines(PlusReasonsBox.Text);
            _settings.WeightedDice  = WeightedDiceCheck.IsChecked == true;
            _settings.WarnMissingExams = WarnMissingExamsCheck.IsChecked == true;
            _settings.MinusReasons  = ReasonLines(MinusReasonsBox.Text);
            Close(true);
        }

        private void RenewMobileToken_Click(object? sender, RoutedEventArgs e)
        {
            _settings.MobileToken = MobileServer.NewToken();
            MobileTokenHint.Text = "Neuer Code wird beim Speichern aktiv – danach den QR-Code am Handy neu scannen.";
        }

        // Einmalig am iPhone: CA-Zertifikat laden, installieren und ihm vertrauen
        private async void MobileCertBtn_Click(object? sender, RoutedEventArgs e)
        {
            if (!MobileServer.IsRunning || MobileServer.LocalIPv4() is not { } ip)
            {
                await DialogHelper.ShowMessageAsync(this,
                    "Der Handy-Zugriff muss eingeschaltet und gespeichert sein, und der Laptop braucht eine Netzwerkverbindung.",
                    "Zertifikat fürs iPhone");
                return;
            }
            try { MobileCertificates.LoadOrCreateCa(_settings.ResolvedDataPath).Dispose(); }
            catch (Exception ex) { await DialogHelper.ShowErrorAsync(this, ex.Message); return; }
            await DialogHelper.ShowQrAsync(this, "Zertifikat fürs iPhone",
                "Einmalig, damit das iPhone der verschlüsselten Verbindung vertraut.\n" +
                "⚠ Nur mit Safari! Öffnet die Kamera einen anderen Browser (z. B. Firefox), die Adresse unter dem QR-Code in Safari eintippen.",
                new[] { ("Scannen und in Safari öffnen", MobileServer.CaUrlFor(ip)) },
                "1. Safari: „Diese Website versucht, ein Konfigurationsprofil zu laden“ → Zulassen\n" +
                "2. Einstellungen-App → ganz oben „Profil geladen“ → Installieren → iPhone-Code → Installieren → Fertig\n" +
                "    (fehlt der Eintrag: Allgemein → VPN und Geräteverwaltung → „Tockpit Handy-Zugriff“; nach ca. 8 Minuten verfällt er, dann Schritt 1 wiederholen)\n" +
                "3. Vertrauen einschalten – eigener Schritt, leicht zu übersehen:\n" +
                "    Einstellungen → Allgemein → Info → ganz unten „Zertifikatsvertrauenseinstellungen“ → Schalter bei „Tockpit …“ ein → Fortfahren\n" +
                "4. Hier „Verschlüsselte Verbindung (https)“ anhaken und speichern, dann im Sitzplan 📱 neu scannen.\n\n" +
                "Ohne Schritt 3 meldet das iPhone „Diese Verbindung ist nicht privat“.\n" +
                "Entfernen: Einstellungen → Allgemein → VPN und Geräteverwaltung → „Tockpit Handy-Zugriff“ → Profil entfernen.");
        }

        private static System.Collections.Generic.List<string> ReasonLines(string? text) =>
            (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

        private void CancelBtn_Click(object? sender, RoutedEventArgs e)
        {
            ThemeManager.Apply(_settings.Theme);
            Close(false);
        }
    }
}
