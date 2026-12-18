using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Tockpit
{
    public class StudentViewModel
    {
        public int Id { get; set; }
        public string FullName { get; set; } = "";
        public string Key { get; set; } = "";
        public Bitmap? Photo { get; set; }
        public string Initials { get; set; } = "";
    }

    public partial class MainWindow : Window
    {
        private readonly WebUntisService _service = new();
        private readonly MoodleService _moodle = new();
        private DateTime _currentWeekStart;
        private bool _isLoggedIn = false;
        private AppSettings _settings = new();
        private readonly string _settingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Tockpit", "settings.json");
        public string DataDir => _settings.ResolvedDataPath;

        private List<StudentViewModel> _allStudents = new();
        private WebUntisLesson? _selectedLesson;
        private List<WebUntisLesson> _allWeekLessons = new();
        private List<WebUntisLesson> _lastLoadedLessons = new();
        private List<ExamInfo> _currentExams = new();
        private bool _examsLoaded = false;
        private List<ClassRegTopic> _classRegTopics = new();
        private LehrstoffWindow? _lehrstoffWindow;
        private List<MoodleCourse> _moodleCourses = new();
        private int? _currentSyStartYear;
        private int? _currentSyEndYear;
        private ExamCalendarWindow? _examCalendarWindow;
        private TimetableBrowserWindow? _timetableBrowserWindow;
        private WerkstaetteDirectory _werkstaetteDirectory = WerkstaetteDirectory.Empty;
        private DispatcherTimer? _timeLineTimer;

        // Belegt-Überlagerung: Kandidatenliste (Klassen+Lehrer, einmal geladen) und
        // pro (Typ, Id, Wochenmontag) gecachte Belegtzeiten. Auswahl liegt in _settings.OverlayElements.
        private List<UntisElement> _overlayCandidates = new();
        private readonly Dictionary<(int Type, int Id, DateTime Week), List<(DateTime Date, int Start, int End, string Info)>> _overlayCache = new();

        private readonly string[] SubjectColors = {
"#4F8EF7","#27AE8F","#E67E22","#9B59B6","#E74C3C",
"#1ABC9C","#2ECC71","#F39C12","#3498DB","#16A085",
"#D35400","#C0392B","#2980B9","#8E44AD","#F1C40F"
};
        private readonly Dictionary<string, string> _subjectColorMap = new();

        // Offizielle Stundenplan-Perioden (Nr., Start, Ende als hhmm) — wird sowohl
        // für die Zeitachsen-Beschriftung als auch dafür genutzt, Doppelstunden mit
        // Pause dazwischen (z.B. über die Mittagspause) korrekt als eine Einheit zu
        // erkennen, auch wenn die reine Zeitlücke > 20 Min. ist (siehe MergeAdjacentLessons).
        internal static readonly (int nr, int start, int end)[] SchoolPeriods =
        {
            (1, 745, 835), (2, 835, 925), (3, 935, 1025), (4, 1025, 1115),
            (5, 1125, 1215), (6, 1215, 1305), (7, 1305, 1355), (8, 1400, 1450),
            (9, 1450, 1540), (10, 1540, 1630), (11, 1640, 1730), (12, 1730, 1820),
        };

        public MainWindow()
        {
            InitializeComponent();
            _currentWeekStart = GetMonday(DateTime.Today);
            LoadSettings();
            if (string.IsNullOrEmpty(_settings.MobileToken)) _settings.MobileToken = MobileServer.NewToken();
            _ = RestartMobileServerAsync();
            Closed += (_, _) => _ = MobileServer.StopAsync();
            _service.OnProgress += msg => Dispatcher.UIThread.Invoke(() => StudentCountLabel.Text = msg);
            Closing += (_, _) => SaveSettings();
            Opened += (_, _) => TryAutoLogin();
        }

        // Hinweise auf fehlende Pfade – einmal pro Programmstart, erst nach erfolgreicher Anmeldung
        private bool _setupHintsShown;
        private async Task ShowSetupHintsAsync()
        {
            if (_setupHintsShown) return;
            _setupHintsShown = true;
            if (string.IsNullOrWhiteSpace(_settings.SeatingExcelMask))
                await DialogHelper.ShowMessageAsync(this,
                    "Die Namensmaske für die Excel-Dateien ist noch nicht gesetzt.\n\n" +
                    "Tockpit legt für jede Klasse/Fach eine eigene Excel-Datei für Bewertungen (z. B. Mitarbeit) an. " +
                    "Default-Name und -Pfad der Datei legt die Namensmaske in den Einstellungen fest, " +
                    "z. B. …/2026_27/<Class>/Mitarbeit_<Subject>.xlsx.\n\n" +
                    "Die Namensmaske ist noch nicht gesetzt – ohne sie musst du die Datei in jedem Sitzplan von Hand wählen.\n\n" +
                    "⚙ Einstellungen → Files/Pfade",
                    "Namensmaske fehlt");
            if (string.IsNullOrWhiteSpace(_settings.PhotoFolder))
                await DialogHelper.ShowMessageAsync(this,
                    "Bitte den Foto-Ordner setzen!\n\n" +
                    "Ohne Foto-Ordner zeigt der Sitzplan keine Fotos. Tockpit lädt die Fotos von WebUntis " +
                    "und legt sie dort in einem Unterordner je Klasse ab.\n\n" +
                    "⚙ Einstellungen → Files/Pfade → Foto-Ordner",
                    "Foto-Ordner fehlt");
        }

        // Ist "Passwort merken" aktiv (Benutzername + gespeichertes Passwort vorhanden), meldet sich
        // das Programm beim Start automatisch an. Schlägt das fehl, bleibt die Anmeldemaske mit der
        // Fehlermeldung sichtbar. Mit gedrückter Umschalttaste beim Start wird nicht automatisch angemeldet
        // (z. B. um ein anderes Konto zu verwenden).
        private void TryAutoLogin()
        {
            if (_isLoggedIn || IsShiftHeld()) return;
            if (string.IsNullOrEmpty(_settings.Username) || string.IsNullOrEmpty(_settings.Password) ||
                string.IsNullOrEmpty(_settings.School) || string.IsNullOrEmpty(_settings.Server)) return;
            LoginBtn_Click(this, new RoutedEventArgs());
        }

        private static bool IsShiftHeld()
        {
            try
            {
                // macOS: aktuelle Modifier-Tasten (CGEventSourceFlagsState, kCGEventSourceStateCombinedSessionState)
                if (OperatingSystem.IsMacOS())
                    return (CGEventSourceFlagsState(0) & 0x20000 /* kCGEventFlagMaskShift */) != 0;
                // Windows: höchstes Bit gesetzt = Taste gerade gedrückt (VK_SHIFT = 0x10)
                if (OperatingSystem.IsWindows())
                    return (GetAsyncKeyState(0x10) & 0x8000) != 0;
            }
            catch { }
            return false; // Linux: keine einfache, zuverlässige Abfrage — dann immer automatisch anmelden
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [System.Runtime.InteropServices.DllImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
        private static extern ulong CGEventSourceFlagsState(int stateID);

        private void LoadSettings()
        {
            try
            {
                if (File.Exists(_settingsPath))
                    _settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_settingsPath)) ?? new();
            }
            catch { }
            LoadPassword();
            ApplySettingsToUI();
            ThemeManager.Apply(_settings.Theme);
            LoadWerkstaetteDirectory();
        }

        // Holt das gemerkte Passwort aus dem Passwortspeicher des Systems. Steht in einer alten
        // settings.json noch ein Klartext-Passwort, wird es einmalig dorthin übernommen und aus
        // der Datei entfernt. Klappt das nicht (kein sicherer Speicher verfügbar), wird das
        // Klartext-Passwort trotzdem entfernt — dann muss man es beim nächsten Start neu eingeben.
        private void LoadPassword()
        {
            if (!string.IsNullOrEmpty(_settings.LegacyPlainPassword))
            {
                if (SecretStore.Save(_settings.LegacyPlainPassword))
                    _settings.Password = _settings.LegacyPlainPassword;
                _settings.LegacyPlainPassword = null;
                // Direkt schreiben, nicht über SaveSettings(): das würde die (noch nicht
                // angewendete) Fenstergröße aus dem Konstruktor übernehmen.
                try { File.WriteAllText(_settingsPath, JsonSerializer.Serialize(_settings)); } catch { }
                return;
            }
            _settings.LegacyPlainPassword = null;
            _settings.Password = SecretStore.Load();
        }

        // Merkt sich das Passwort (oder vergisst es) im Passwortspeicher des Systems.
        private void RememberPassword(string password)
        {
            if (string.IsNullOrEmpty(password))
            {
                SecretStore.Delete();
                _settings.Password = "";
            }
            else if (SecretStore.Save(password))
                _settings.Password = password;
            else
            {
                _settings.Password = "";
                StatusText.Text = "Hinweis: Passwort konnte nicht sicher gespeichert werden (kein Schlüsselbund verfügbar).";
            }
        }

        private void ApplySettingsToUI()
        {
            SchoolBox.Text = _settings.School;
            ServerBox.Text = _settings.Server;
            UsernameBox.Text = _settings.Username;
            if (!string.IsNullOrEmpty(_settings.Password))
            {
                PasswordBox.Text = _settings.Password;
                RememberPasswordBox.IsChecked = true;
            }
            // allererster Start (noch nie angemeldet): "Passwort merken" vorbelegen
            else if (string.IsNullOrEmpty(_settings.Username))
                RememberPasswordBox.IsChecked = true;
            UpdateSettingsTooltip();

            if (_settings.WindowWidth >= MinWidth) Width = _settings.WindowWidth;
            if (_settings.WindowHeight >= MinHeight) Height = _settings.WindowHeight;
            RestoreWindowPosition();
            if (_settings.WindowState == "Maximized") WindowState = WindowState.Maximized;
        }

        // Letzte Position im Normalzustand (beim Maximieren nicht überschreiben).
        private PixelPoint? _lastNormalPosition;

        // Gespeicherte Fensterposition wiederherstellen – aber nur, wenn die Titelleiste dort
        // auf einem aktuell angeschlossenen Bildschirm liegt (z. B. zweiter Monitor abgesteckt).
        // Sonst bleibt es beim Zentrieren (WindowStartupLocation="CenterScreen").
        private void RestoreWindowPosition()
        {
            PositionChanged += (_, e) =>
            {
                if (WindowState == WindowState.Normal) _lastNormalPosition = e.Point;
            };
            if (_settings.WindowX is not int x || _settings.WindowY is not int y) return;
            try
            {
                // Punkt in der Titelleiste, etwas eingerückt – der muss sichtbar und greifbar sein.
                var probe = new PixelPoint(x + 100, y + 15);
                var screens = Screens?.All;
                if (screens == null || !screens.Any(s => s.WorkingArea.Contains(probe))) return;
                WindowStartupLocation = WindowStartupLocation.Manual;
                Position = new PixelPoint(x, y);
                _lastNormalPosition = Position;
            }
            catch { }
        }

        private void SaveSettings()
        {
            try
            {
                if (WindowState == WindowState.Normal)
                {
                    _settings.WindowWidth = Width;
                    _settings.WindowHeight = Height;
                }
                if (WindowState == WindowState.Normal) _lastNormalPosition = Position;
                if (_lastNormalPosition is { } pos)
                {
                    _settings.WindowX = pos.X;
                    _settings.WindowY = pos.Y;
                }
                _settings.WindowState = WindowState == WindowState.Maximized ? "Maximized" : "Normal";
                Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)!);
                File.WriteAllText(_settingsPath, JsonSerializer.Serialize(_settings));
            }
            catch { }
        }

        public string GlobalPhotoFolder => _settings.ResolvedPhotoFolder;

        private void UpdateSettingsTooltip() =>
            ToolTip.SetTip(SettingsBtn, string.IsNullOrWhiteSpace(_settings.PhotoFolder)
                ? "Einstellungen (Foto-Ordner: nicht gesetzt)"
                : $"Einstellungen (Foto-Ordner: {_settings.PhotoFolder})");

        private async void MainBrowseFolderBtn_Click(object? sender, RoutedEventArgs e)
        => await OpenSettingsWindowAsync();

        /// <summary>
        /// Macht aus der Server-Eingabe den reinen Hostnamen: ohne "https://", ohne Pfad, "/" am Ende,
        /// Abfrage oder Leerzeichen. Steht in einer eingefügten WebUntis-URL "school=…", wird die Schule mitgeliefert.
        /// </summary>
        internal static string NormalizeServer(string input, out string? school)
        {
            school = null;
            var s = input.Trim();
            var m = System.Text.RegularExpressions.Regex.Match(s, @"[?&#]school=([^&#/]+)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (m.Success) school = Uri.UnescapeDataString(m.Groups[1].Value.Replace('+', ' ')).Trim();
            int scheme = s.IndexOf("://", StringComparison.Ordinal);
            if (scheme >= 0) s = s[(scheme + 3)..];
            int cut = s.IndexOfAny(new[] { '/', '?', '#', ' ' });
            if (cut >= 0) s = s[..cut];
            return s.TrimEnd('.').ToLowerInvariant();
        }

        private async void LoginBtn_Click(object? sender, RoutedEventArgs e)
        {
            LoginError.Text = "";
            // Eingabe ausbessern ("https://bulme.webuntis.com/WebUntis/?school=BULME" → "bulme.webuntis.com")
            var server = NormalizeServer(ServerBox.Text ?? "", out var schoolFromUrl);
            ServerBox.Text = server;
            if (string.IsNullOrWhiteSpace(SchoolBox.Text) && schoolFromUrl != null) SchoolBox.Text = schoolFromUrl;
            var school = SchoolBox.Text?.Trim() ?? "";
            var user = UsernameBox.Text?.Trim() ?? ""; var pass = PasswordBox.Text ?? "";
            if (string.IsNullOrEmpty(school) || string.IsNullOrEmpty(server) ||
            string.IsNullOrEmpty(user) || string.IsNullOrEmpty(pass))
            { LoginError.Text = "Bitte alle Felder ausfuellen."; return; }

            LoginBtn.IsEnabled = false; LoginBtn.Content = "Anmelden...";
            LoadingOverlay.IsVisible = true;
            bool success = false;
            try
            {
                await _service.LoginAsync(school, server, user, pass);
                success = true;
                _settings.School = school; _settings.Server = server;
                _settings.Username = user;
                SaveSettings();
                ThemeManager.Apply(_settings.Theme);
                StatusText.Text = "";
                RememberPassword(RememberPasswordBox.IsChecked == true ? pass : "");
                SetSignedIn(true);
                await LoadWeekAsync(_currentWeekStart);
                _ = Task.Run(() => LoadMoodleCoursesAsync());
                _ = Task.Run(() => MoodleStartupCheckAsync());
            }
            catch (Exception ex) { LoginError.Text = $"Fehler: {ex.Message}"; }
            finally { LoginBtn.IsEnabled = true; LoginBtn.Content = "Anmelden"; LoadingOverlay.IsVisible = false; }
            if (success) await ShowSetupHintsAsync();
        }

        private void PasswordBox_KeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
                LoginBtn_Click(sender, new RoutedEventArgs());
        }

        private async void MoodleBtn_Click(object? s, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_settings.MoodleUrl) || string.IsNullOrEmpty(_settings.Username))
            {
                await DialogHelper.ShowMessageAsync(this,
                    "Bitte zuerst in den Einstellungen die Moodle-URL konfigurieren und mit WebUntis anmelden.",
                    "Moodle nicht konfiguriert");
                await OpenSettingsWindowAsync();
                return;
            }
            var win = new MoodleWindow(_moodle, _settings, webUntis: _service);
            WindowPlacement.Attach(win, "Moodle", this);
            win.Show(this);
        }

        private async void StudentListsBtn_Click(object? sender, RoutedEventArgs e)
        {
            if (!_isLoggedIn) return;

            var folder = await DialogHelper.PickFolderAsync(this, "Ordner für Schülerlisten wählen");
            if (folder == null) return;

            StudentListsBtn.IsEnabled = false;
            StatusText.Text = "⏳ Lade Klassenliste...";
            try
            {
                await _service.EnsureSessionAsync();
                var classes = await _service.GetTeacherClassesAsync();
                var stamp = DateTime.Now.ToString("yyyyMMdd_HHmm");
                int ok = 0;
                var failed = new List<string>();
                for (int i = 0; i < classes.Count; i++)
                {
                    var cls = classes[i];
                    StatusText.Text = $"⏳ Schülerliste {i + 1}/{classes.Count}: {cls.Name}...";
                    var bytes = await _service.DownloadStudentAddressXlsAsync(cls.Id);
                    if (bytes == null || bytes.Length == 0) { failed.Add(cls.Name); continue; }
                    var path = Path.Combine(folder, $"Student_{SanitizeFileName(cls.Name)}_{stamp}.xls");
                    await File.WriteAllBytesAsync(path, bytes);
                    ok++;
                }
                StatusText.Text = "";
                var msg = $"{ok} von {classes.Count} Schülerlisten gespeichert nach:\n{folder}";
                if (failed.Count > 0) msg += $"\n\nFehlgeschlagen: {string.Join(", ", failed)}";
                await DialogHelper.ShowMessageAsync(this, msg, "Schülerlisten-Export",
                    failed.Count > 0 ? DialogIcon.Warning : DialogIcon.Info);
            }
            catch (Exception ex)
            {
                StatusText.Text = "";
                await DialogHelper.ShowErrorAsync(this, $"Export fehlgeschlagen:\n{ex.Message}");
            }
            finally
            {
                StudentListsBtn.IsEnabled = true;
            }
        }

        private static string SanitizeFileName(string name) =>
            string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

        private void OpenMoodleForLesson(MoodleCourse course, string? excelPath = null)
        {
            var win = new MoodleWindow(_moodle, _settings, course, excelPath, webUntis: _service);
            WindowPlacement.Attach(win, "Moodle", this);
            win.Show(this);
        }

        private async Task LoadMoodleCoursesAsync()
        {
            if (string.IsNullOrEmpty(_settings.MoodleUrl) || string.IsNullOrEmpty(_settings.Username))
                return;
            try
            {
                if (!_moodle.IsLoggedIn)
                    await _moodle.LoginAsync(_settings.MoodleUrl, _settings.Username, _settings.Password);
                _moodleCourses = await _moodle.GetMyCoursesAsync();
                try
                {
                    var (syStart, syEnd) = await _service.GetCurrentSchoolYearRangeAsync();
                    _currentSyStartYear = syStart.Year;
                    _currentSyEndYear = syEnd.Year;
                }
                catch { }
                var weekStart = _currentWeekStart;
                var lessons = _lastLoadedLessons.ToList();
                if (lessons.Any())
                    Dispatcher.UIThread.Invoke(() => BuildTimetable(lessons, weekStart));
            }
            catch { }
        }

        private MoodleCourse? FindMoodleCourse(WebUntisLesson lesson)
        {
            if (!_moodleCourses.Any()) return null;
            var classNames = lesson.Classes.Select(c => c.Name.ToUpperInvariant()).ToList();
            var subjects   = lesson.Subjects.Select(s => s.Name.ToUpperInvariant()).ToList();

            // Trailing _N Suffix entfernen (z.B. DMOD_1 → DMOD, AM_2 → AM)
            var subjectBases = subjects
                .Select(s => System.Text.RegularExpressions.Regex.Replace(s, @"_\d+$", ""))
                .Where(s => s.Length >= 2)
                .Distinct()
                .ToList();

            foreach (var course in _moodleCourses)
            {
                var name   = course.FullName.ToUpperInvariant();
                var tokens = name.Split(new[] { '_', '.', '-', ' ' },
                                        StringSplitOptions.RemoveEmptyEntries)
                                 .ToHashSet();

                bool hasClass   = classNames.Any(c => name.Contains(c));
                bool hasSubject = subjects.Any(s => name.Contains(s))        // exakter Treffer
                               || subjectBases.Any(b => tokens.Contains(b)); // Token-Treffer ohne Suffix

                if (hasClass && hasSubject && MatchesCurrentSchoolYear(course.FullName)) return course;
            }
            return null;
        }

        // Erkennt Schuljahres-Muster im Kursnamen (z.B. "2025.26", "2025-2026", "25/26", "25_26")
        // und schliesst den Kurs aus, falls das erkannte Jahr nicht zum aktuellen Schuljahr passt.
        // Beide Zahlen werden auf 2-stellig normalisiert (ein optionales führendes "20" wird
        // ignoriert), sodass sowohl "2025.26" als auch "25/26" erkannt werden.
        // Kurse ohne erkennbares Jahres-Muster werden nicht gefiltert.
        private static readonly System.Text.RegularExpressions.Regex SchoolYearPattern =
            new(@"(?:20)?(\d{2})[._\-/](?:20)?(\d{2})", System.Text.RegularExpressions.RegexOptions.Compiled);

        private bool MatchesCurrentSchoolYear(string courseName)
        {
            if (_currentSyStartYear is not int syStart || _currentSyEndYear is not int syEnd)
                return true;
            int syStart2 = syStart % 100;
            int syEnd2   = syEnd % 100;

            var matches = SchoolYearPattern.Matches(courseName);
            if (matches.Count == 0) return true;

            foreach (System.Text.RegularExpressions.Match m in matches)
            {
                int start = int.Parse(m.Groups[1].Value);
                int end   = int.Parse(m.Groups[2].Value);
                if (start == syStart2 && end == syEnd2) return true;
            }
            return false;
        }

        private async Task MoodleStartupCheckAsync()
        {
            if (string.IsNullOrEmpty(_settings.MoodleUrl) || string.IsNullOrEmpty(_settings.Username))
                return;
            try
            {
                if (!_moodle.IsLoggedIn)
                    await _moodle.LoginAsync(_settings.MoodleUrl, _settings.Username, _settings.Password);

                var courses = await _moodle.GetMyCoursesAsync();
                var allAssignments = new List<MoodleAssignment>();
                var allUsers = new List<MoodleUser>();

                foreach (var course in courses)
                {
                    allAssignments.AddRange(await _moodle.GetAssignmentsAsync(course.Id));
                    var users = await _moodle.GetEnrolledUsersAsync(course.Id);
                    foreach (var u in users)
                        if (!allUsers.Any(x => x.Id == u.Id))
                            allUsers.Add(u);
                }

                var newItems = await _moodle.CheckNewSubmissionsAsync(allAssignments, allUsers);
                if (newItems.Count > 0)
                {
                    var msg = string.Join("\n", newItems
                        .Take(10)
                        .Select(x => $"• {x.User}  →  {x.Assignment}"));
                    if (newItems.Count > 10)
                        msg += $"\n… und {newItems.Count - 10} weitere";
                    Dispatcher.UIThread.Post(async () => await DialogHelper.ShowMessageAsync(this,
                        $"Neue Moodle-Abgaben seit letztem Check:\n\n{msg}",
                        $"📦 {newItems.Count} neue Abgabe(n)"));
                }
            }
            catch { }
        }

        // Handy-Zugriff (Webserver im lokalen Netz), siehe MobileServer
        private async Task RestartMobileServerAsync()
        {
            if (_settings.MobileEnabled)
                await MobileServer.StartAsync(new MobileServer.Options(_settings.MobilePort, _settings.MobileToken,
                    _settings.MobileHttps, _settings.MobileHttpsPort, _settings.ResolvedDataPath));
            else await MobileServer.StopAsync();
        }

        private async Task OpenSettingsWindowAsync()
        {
            var settingsCopy = new AppSettings
            {
                School          = _settings.School,
                Server          = _settings.Server,
                Username        = _settings.Username,
                Password        = _settings.Password,
                DataPath        = _settings.DataPath,
                PhotoFolder     = _settings.PhotoFolder,
                WerkstaetteListPath = _settings.WerkstaetteListPath,
                Theme           = _settings.Theme,
                MoodleUrl       = _settings.MoodleUrl,
                ExcelDebugLog   = _settings.ExcelDebugLog,
                SeatingExcelMask = _settings.SeatingExcelMask,
                PlusReasons     = new List<string>(_settings.PlusReasons),
                MinusReasons    = new List<string>(_settings.MinusReasons),
                WeightedDice    = _settings.WeightedDice,
                WarnMissingExams = _settings.WarnMissingExams,
                MobileEnabled   = _settings.MobileEnabled,
                MobilePort      = _settings.MobilePort,
                MobileToken     = _settings.MobileToken,
                MobileHttps     = _settings.MobileHttps,
                MobileHttpsPort = _settings.MobileHttpsPort,
            };
            var win = new SettingsWindow(settingsCopy);
            if (await win.ShowDialog<bool>(this))
            {
                _settings.DataPath        = settingsCopy.DataPath;
                _settings.PhotoFolder     = settingsCopy.PhotoFolder;
                _settings.WerkstaetteListPath = settingsCopy.WerkstaetteListPath;
                _settings.Theme           = settingsCopy.Theme;
                _settings.MoodleUrl       = settingsCopy.MoodleUrl;
                _settings.ExcelDebugLog   = settingsCopy.ExcelDebugLog;
                _settings.SeatingExcelMask = settingsCopy.SeatingExcelMask;
                _settings.PlusReasons     = settingsCopy.PlusReasons;
                _settings.MinusReasons    = settingsCopy.MinusReasons;
                _settings.WeightedDice    = settingsCopy.WeightedDice;
                bool warnExamsChanged = _settings.WarnMissingExams != settingsCopy.WarnMissingExams;
                _settings.WarnMissingExams = settingsCopy.WarnMissingExams;
                bool mobileChanged = _settings.MobileEnabled != settingsCopy.MobileEnabled
                    || _settings.MobilePort != settingsCopy.MobilePort || _settings.MobileToken != settingsCopy.MobileToken
                    || _settings.MobileHttps != settingsCopy.MobileHttps || _settings.MobileHttpsPort != settingsCopy.MobileHttpsPort;
                _settings.MobileEnabled   = settingsCopy.MobileEnabled;
                _settings.MobilePort      = settingsCopy.MobilePort;
                _settings.MobileToken     = settingsCopy.MobileToken;
                _settings.MobileHttps     = settingsCopy.MobileHttps;
                _settings.MobileHttpsPort = settingsCopy.MobileHttpsPort;
                if (mobileChanged) _ = RestartMobileServerAsync();
                SaveSettings();
                UpdateSettingsTooltip();
                ThemeManager.Apply(_settings.Theme);
                LoadWerkstaetteDirectory();
                if (warnExamsChanged && _lastLoadedLessons.Count > 0)
                    BuildTimetable(_lastLoadedLessons, _currentWeekStart);
            }
        }

        private void LoadWerkstaetteDirectory()
        {
            _werkstaetteDirectory = WerkstaetteDirectory.LoadFromCsv(_settings.ResolvedWerkstaetteListPath);
        }

        private async void PrevWeek_Click(object? s, RoutedEventArgs e) { _currentWeekStart = _currentWeekStart.AddDays(-7); await LoadWeekAsync(_currentWeekStart); }
        private async void NextWeek_Click(object? s, RoutedEventArgs e) { _currentWeekStart = _currentWeekStart.AddDays(7); await LoadWeekAsync(_currentWeekStart); }
        // "Jetzt": Stunde, die gerade läuft, sonst die nächste in höchstens 15 Minuten (Pause davor) → Sitzplan öffnen
        private async void NowBtn_Click(object? s, RoutedEventArgs e)
        {
            if (!_isLoggedIn) return;
            var monday = GetMonday(DateTime.Today);
            if (_currentWeekStart != monday) { _currentWeekStart = monday; await LoadWeekAsync(monday); }
            var now = DateTime.Now.TimeOfDay;
            var groups = MergeAdjacentLessons(_lastLoadedLessons.Where(l => l.ParsedDate.Date == DateTime.Today).ToList())
                .Where(g => g[0].Code != 1)
                .ToList();
            var group = groups.FirstOrDefault(g => g[0].ParsedStart <= now && now < g[^1].ParsedEnd)
                     ?? groups.Where(g => g[0].ParsedStart > now && g[0].ParsedStart - now <= TimeSpan.FromMinutes(15))
                              .OrderBy(g => g[0].ParsedStart).FirstOrDefault();
            if (group == null)
            {
                await DialogHelper.ShowMessageAsync(this, "Gerade läuft keine Stunde von dir (und in den nächsten 15 Minuten beginnt auch keine).", "Jetzt");
                return;
            }
            _selectedLesson = group[0];
            await OpenStudentPanelAsync(group, showPanel: false);
        }

        private async void TodayBtn_Click(object? s, RoutedEventArgs e) { _currentWeekStart = GetMonday(DateTime.Today); await LoadWeekAsync(_currentWeekStart); }

        private async Task LoadWeekAsync(DateTime weekStart)
        {
            CloseSidePanel();
            LoadingOverlay.IsVisible = true;
            WeekLabel.Text = $"KW {GetWeekNumber(weekStart)} {weekStart:dd.MM.} - {weekStart.AddDays(4):dd.MM.yyyy}";
            try
            {
                if (!await _service.EnsureSessionAsync())
                {
                    StatusText.Text = "Sitzung abgelaufen - bitte neu anmelden";
                    SetSignedIn(false);
                    return;
                }
                List<WebUntisLesson> lessons;
                try
                {
                    lessons = await _service.GetTimetableForWeekAsync(weekStart);
                }
                catch (Exception ex) when (ex.Message.Contains("school year", StringComparison.OrdinalIgnoreCase))
                {
                    // Unterrichtsfreie Zeit ausserhalb eines Schuljahres (z.B. Sommerferien-Woche) --
                    // kein echter Fehler, einfach "Keine Daten" statt Popup anzeigen.
                    TimetableGrid.Children.Clear();
                    TimetableGrid.RowDefinitions.Clear();
                    NoDataText.IsVisible = true;
                    _lastLoadedLessons = new();
                    return;
                }
                NoDataText.IsVisible = false;
                _lastLoadedLessons = lessons;
                BuildTimetable(lessons, weekStart);
                _timeLineTimer?.Stop();
                _timeLineTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
                _timeLineTimer.Tick += (_, _) => BuildTimetable(lessons, weekStart);
                _timeLineTimer.Start();
                _ = RefreshOverlayAsync(weekStart);

                // Prüfungen erst nach dem Rendern laden (teuerster API-Call) und nur
                // einmal pro Sitzung — auch wenn das Ergebnis leer ist.
                if (!_examsLoaded)
                {
                    LoadingOverlay.IsVisible = false;
                    _examsLoaded = true;
                    var (syStart, _) = await _service.GetCurrentSchoolYearRangeAsync();
                    var examsTask = _service.GetExamsAsync();
                    var topicsTask = _service.GetClassRegTopicsAsync(syStart, DateTime.Today);
                    await Task.WhenAll(examsTask, topicsTask);
                    _currentExams = examsTask.Result;
                    _classRegTopics = topicsTask.Result;
                    // Neu zeichnen (auch bei leerem Ergebnis, damit z.B. die
                    // "keine Prüfung eingetragen"-Badges korrekt erscheinen) —
                    // nur wenn inzwischen keine andere Woche geladen wurde.
                    if (_currentWeekStart == weekStart)
                        BuildTimetable(lessons, weekStart);
                }
            }
            catch (Exception ex)
            {
                await DialogHelper.ShowErrorAsync(this, $"Fehler: {ex.Message}");
            }
            finally { LoadingOverlay.IsVisible = false; }
        }

        private void BuildTimetable(List<WebUntisLesson> lessons, DateTime weekStart)
        {
            TimetableGrid.Children.Clear();
            TimetableGrid.RowDefinitions.Clear();
            TimetableGrid.ColumnDefinitions.Clear();

            var workDays = Enumerable.Range(0, 5).Select(i => weekStart.AddDays(i)).ToList();
            var dayLessons = workDays.Select(d => lessons.Where(l => l.ParsedDate.Date == d.Date)
            .OrderBy(l => l.StartTime).ToList()).ToList();
            var all = lessons.Where(l => workDays.Any(d => d.Date == l.ParsedDate.Date)).ToList();
            _allWeekLessons = all;
            var overlayTimes = GetOverlayTimes(weekStart);

            if (!all.Any() && !overlayTimes.Any())
            {
                TimetableGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                TimetableGrid.ColumnDefinitions.Add(new ColumnDefinition());
                var tb = new TextBlock
                {
                    Text = "Keine Stunden diese Woche.",
                    FontSize = 15,
                    Foreground = new SolidColorBrush(Color.FromRgb(100, 120, 160)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 40, 0, 0)
                };
                Grid.SetRow(tb, 0); Grid.SetColumn(tb, 0); TimetableGrid.Children.Add(tb);
                return;
            }

            int startMin = Math.Min(all.Any() ? ToMin(all.Min(l => l.StartTime)) : int.MaxValue,
                                    overlayTimes.Any() ? overlayTimes.Min(o => o.Start) : int.MaxValue);
            int endMin = Math.Max(all.Any() ? ToMin(all.Max(l => l.EndTime)) : 0,
                                  overlayTimes.Any() ? overlayTimes.Max(o => o.End) : 0);
            startMin = (startMin / 60) * 60;
            endMin = ((endMin + 59) / 60) * 60;
            int totalMin = endMin - startMin;

            const double PxPerMin = 1.1;

            TimetableGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
            for (int i = 0; i < 5; i++)
                TimetableGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            TimetableGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(48) });

            const int Grain = 5;
            int rowCount = totalMin / Grain;
            for (int i = 0; i < rowCount; i++)
                TimetableGrid.RowDefinitions.Add(
                new RowDefinition { Height = new GridLength(Grain * PxPerMin) });

            int TimeToGridRow(int hhmm)
            {
                int mins = ToMin(hhmm) - startMin;
                return 1 + mins / Grain;
            }

            for (int col = 0; col < 5; col++)
            {
                var day = workDays[col]; bool isToday = day.Date == DateTime.Today;
                var hdr = new Border
                {
                    Background = isToday
                ? new SolidColorBrush(Color.Parse("#4F8EF7"))
                : new SolidColorBrush(Color.Parse("#F0F3FA")),
                    CornerRadius = new CornerRadius(8, 8, 0, 0),
                    Margin = new Thickness(2, 4, 2, 0)
                };
                var sp = new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                sp.Children.Add(new TextBlock
                {
                    Text = day.ToString("ddd").ToUpper(),
                    FontSize = 11,
                    FontWeight = FontWeight.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Foreground = isToday ? Brushes.White : new SolidColorBrush(Color.FromRgb(100, 120, 160))
                });
                sp.Children.Add(new TextBlock
                {
                    Text = day.ToString("dd.MM"),
                    FontSize = 15,
                    FontWeight = FontWeight.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Foreground = isToday ? Brushes.White : new SolidColorBrush(Color.FromRgb(30, 42, 74))
                });
                hdr.Child = sp;
                Grid.SetRow(hdr, 0); Grid.SetColumn(hdr, col + 1);
                TimetableGrid.Children.Add(hdr);
            }

            var schoolPeriods = SchoolPeriods;

            for (int m = 0; m <= totalMin; m += 30)
            {
                int absMin = startMin + m;
                int gridRow = 1 + m / Grain;
                if (gridRow > rowCount) break;
                bool isHour = (absMin % 60 == 0);
                if (isHour)
                {
                    var timeTb = new TextBlock
                    {
                        Text = $"{absMin / 60:D2}:00",
                        FontSize = 8,
                        Foreground = new SolidColorBrush(Color.FromRgb(175, 188, 210)),
                        HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(0, 1, 4, 0),
                        IsHitTestVisible = false
                    };
                    Grid.SetRow(timeTb, gridRow); Grid.SetColumn(timeTb, 0);
                    timeTb.ZIndex = 3;
                    TimetableGrid.Children.Add(timeTb);
                }
                var line = new Border
                {
                    BorderThickness = new Thickness(0, 1, 0, 0),
                    BorderBrush = new SolidColorBrush(isHour
                ? Color.FromRgb(205, 213, 230)
                : Color.FromArgb(80, 220, 226, 240)),
                    Margin = new Thickness(58, 0, 0, 0)
                };
                Grid.SetRow(line, gridRow); Grid.SetColumn(line, 0);
                Grid.SetColumnSpan(line, 6);
                TimetableGrid.Children.Add(line);
            }

            foreach (var (nr, start, end) in schoolPeriods)
            {
                int startAbsMin = (start / 100) * 60 + (start % 100);
                if (startAbsMin < startMin || startAbsMin >= endMin) continue;
                int gridRow = TimeToGridRow(start);
                var sepLine = new Border
                {
                    BorderThickness = new Thickness(0, 1, 0, 0),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(120, 79, 142, 247)),
                    Margin = new Thickness(0, 0, 4, 0),
                    IsHitTestVisible = false
                };
                Grid.SetRow(sepLine, gridRow); Grid.SetColumn(sepLine, 0);
                Grid.SetColumnSpan(sepLine, 1); sepLine.ZIndex = 4;
                TimetableGrid.Children.Add(sepLine);
                var periodNr = new TextBlock
                {
                    Text = $"{nr}.",
                    FontSize = 9,
                    FontWeight = FontWeight.Bold,
                    Foreground = new SolidColorBrush(Color.FromRgb(79, 130, 200)),
                    VerticalAlignment = VerticalAlignment.Top,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(2, 1, 0, 0),
                    IsHitTestVisible = false
                };
                Grid.SetRow(periodNr, gridRow); Grid.SetColumn(periodNr, 0);
                Grid.SetRowSpan(periodNr, 4); periodNr.ZIndex = 7;
                TimetableGrid.Children.Add(periodNr);
                var periodTime = new TextBlock
                {
                    Text = $"{start / 100:D2}:{start % 100:D2}",
                    FontSize = 8,
                    Foreground = new SolidColorBrush(Color.FromRgb(130, 155, 195)),
                    VerticalAlignment = VerticalAlignment.Top,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(2, 0, 0, 0),
                    IsHitTestVisible = false
                };
                int timeRow = Math.Min(gridRow + 2, rowCount);
                Grid.SetRow(periodTime, timeRow); Grid.SetColumn(periodTime, 0);
                Grid.SetRowSpan(periodTime, 3); periodTime.ZIndex = 7;
                TimetableGrid.Children.Add(periodTime);
            }

            for (int c = 0; c < 5; c += 2)
            {
                var bg = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(12, 230, 235, 250)),
                    IsHitTestVisible = false
                };
                Grid.SetRow(bg, 1); Grid.SetColumn(bg, c + 1);
                Grid.SetRowSpan(bg, rowCount);
                TimetableGrid.Children.Add(bg);
            }

            // vergangene Tage hellgrau hinterlegen
            for (int col = 0; col < 5; col++)
            {
                if (workDays[col].Date >= DateTime.Today) continue;
                var past = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(20, 0, 0, 0)),
                    IsHitTestVisible = false
                };
                Grid.SetRow(past, 1); Grid.SetColumn(past, col + 1);
                Grid.SetRowSpan(past, rowCount);
                TimetableGrid.Children.Add(past);
            }

            AddOverlayBands(overlayTimes, startMin, rowCount, Grain);

            for (int col = 0; col < 5; col++)
            {
                var groups = MergeAdjacentLessons(dayLessons[col]);
                foreach (var group in groups)
                {
                    var first = group.First();
                    var last = group.Last();
                    int startRow = TimeToGridRow(first.StartTime);
                    int endRow = TimeToGridRow(last.EndTime);
                    int rowSpan = Math.Max(1, endRow - startRow);

                    // Folder-Pfad ermitteln fuer diesen Lesson
                    var lessonKey = GetLessonKey(first);
                    var xlPathFile = Path.Combine(DataDir, "Seating", lessonKey + "_xlpath.txt");
                    string? xlPath = null;
                    if (File.Exists(xlPathFile))
                    {
                        var raw = File.ReadAllText(xlPathFile).Trim();
                        if (!string.IsNullOrEmpty(raw)) xlPath = raw;
                    }

                    // Card mit optionalem Folder-Badge, Prüfungs-Badge und Moodle-Badge bauen
                    var subjectName    = first.Subjects.FirstOrDefault()?.Name;
                    var examForCard    = GetExamForLesson(first);
                    var moodleCourse   = FindMoodleCourse(first);
                    var noExamRecorded = _settings.WarnMissingExams && _examsLoaded && !HasAnyExamRecorded(first) && !IsExamExempt(subjectName);
                    var latestTopic    = GetLatestTopicForLesson(first);
                    var hasMissingTopic = latestTopic != null && HasMissingTopicForLesson(first);
                    var card = CreateLessonCard(group,
                    GetSubjectColor(first.Subjects.FirstOrDefault()?.Name ?? "?"),
                    xlPath, examForCard, moodleCourse, noExamRecorded, latestTopic, hasMissingTopic);
                    Grid.SetRow(card, startRow); Grid.SetColumn(card, col + 1);
                    Grid.SetRowSpan(card, rowSpan);
                    card.ZIndex = 10; TimetableGrid.Children.Add(card);
                }
            }

            var _now = DateTime.Now;
            int nowMin = _now.Hour * 60 + _now.Minute;
            if (workDays.Any(d => d.Date == DateTime.Today) && nowMin >= startMin && nowMin <= endMin)
            {
                int nowGridRow = 1 + (nowMin - startMin) / Grain;
                double fracOffset = ((nowMin - startMin) % Grain) * PxPerMin;
                if (nowGridRow >= 1 && nowGridRow <= rowCount)
                {
                    var dot = new Avalonia.Controls.Shapes.Ellipse
                    {
                        Width = 8,
                        Height = 8,
                        Fill = new SolidColorBrush(Color.FromRgb(220, 50, 50)),
                        VerticalAlignment = VerticalAlignment.Top,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Margin = new Thickness(0, fracOffset - 4, 3, 0),
                        IsHitTestVisible = false
                    };
                    Grid.SetRow(dot, nowGridRow); Grid.SetColumn(dot, 0);
                    dot.ZIndex = 55; TimetableGrid.Children.Add(dot);
                    var timeLine = new Border
                    {
                        Height = 2,
                        Background = new SolidColorBrush(Color.FromArgb(200, 220, 50, 50)),
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(0, fracOffset, 0, 0),
                        IsHitTestVisible = false
                    };
                    Grid.SetRow(timeLine, nowGridRow); Grid.SetColumn(timeLine, 1);
                    Grid.SetColumnSpan(timeLine, 5);
                    timeLine.ZIndex = 55; TimetableGrid.Children.Add(timeLine);
                    if (!_scrolledToNow) ScrollToNowLine(timeLine);
                }
            }
            // Unterricht heute schon vorbei → ganz nach unten (letzte Stunden des Tages sichtbar)
            else if (!_scrolledToNow && workDays.Any(d => d.Date == DateTime.Today) && nowMin > endMin)
                ScrollToNowLine(null);
        }

        // Beim ersten Anzeigen (Programmstart) so scrollen, dass die rote Zeitlinie sichtbar ist –
        // nur wenn sie sonst unterhalb des sichtbaren Bereichs läge; sie kommt dann ins obere Drittel.
        private bool _scrolledToNow;

        // timeLine == null: ans Ende scrollen
        private void ScrollToNowLine(Control? timeLine)
        {
            Dispatcher.UIThread.Post(() =>
            {
                double viewport = TimetableScroll.Viewport.Height;
                if (viewport <= 0) return;   // noch nicht angeordnet → beim nächsten Aufbau erneut
                _scrolledToNow = true;
                if (timeLine == null) { TimetableScroll.ScrollToEnd(); return; }
                var p = timeLine.TranslatePoint(new Point(0, 0), TimetableGrid);
                if (p == null) return;
                if (p.Value.Y < viewport - 40) return;
                TimetableScroll.Offset = new Vector(0, Math.Max(0, p.Value.Y - viewport / 3));
            }, DispatcherPriority.Loaded);
        }

        // Belegt-Bänder der Vergleichs-Auswahl hinter den eigenen Karten (ZIndex 5 < Karten 10):
        // pro 5-Min-Raster wird ermittelt, wer belegt ist; gleiche Belegung = ein Band.
        // Je mehr belegt, desto kräftiger die Farbe; weiß = alle frei. Tooltip nennt nur Namen + Zeiten.
        private void AddOverlayBands(List<(int Col, int El, int Start, int End, string Info)> overlayTimes, int startMin, int rowCount, int grain)
        {
            var sel = _settings.OverlayElements;
            if (sel.Count == 0 || overlayTimes.Count == 0) return;
            int total = sel.Count;
            string Hm(int min) => $"{min / 60:D2}:{min % 60:D2}";

            for (int col = 0; col < 5; col++)
            {
                var dayTimes = overlayTimes.Where(o => o.Col == col).ToList();
                if (dayTimes.Count == 0) continue;
                var slotKeys = new string[rowCount];
                var slotBusy = new List<int>[rowCount];
                for (int i = 0; i < rowCount; i++)
                {
                    int s = startMin + i * grain, e = s + grain;
                    slotBusy[i] = dayTimes.Where(o => o.Start < e && o.End > s).Select(o => o.El).Distinct().OrderBy(x => x).ToList();
                    slotKeys[i] = string.Join(",", slotBusy[i]);
                }
                for (int i = 0; i < rowCount;)
                {
                    int j = i;
                    while (j < rowCount && slotKeys[j] == slotKeys[i]) j++;
                    var busy = slotBusy[i];
                    if (busy.Count > 0)
                    {
                        byte alpha = (byte)(45 + 135 * busy.Count / total);
                        var free = Enumerable.Range(0, total).Except(busy).Select(k => sel[k].Name).ToList();
                        var band = new Border
                        {
                            Background = new SolidColorBrush(Color.FromArgb(alpha, 230, 140, 20)),
                            Margin = new Thickness(1, 0, 1, 0),
                        };
                        ToolTip.SetTip(band, $"{Hm(startMin + i * grain)}–{Hm(startMin + j * grain)}\n"
                                      + $"Belegt ({busy.Count}/{total}): {string.Join(", ", busy.Select(k => sel[k].Name))}"
                                      + (free.Count > 0 ? $"\nFrei: {string.Join(", ", free)}" : "\nAlle belegt"));
                        Grid.SetRow(band, 1 + i); Grid.SetColumn(band, col + 1);
                        Grid.SetRowSpan(band, j - i);
                        band.ZIndex = 5;
                        TimetableGrid.Children.Add(band);
                    }
                    i = j;
                }
            }

            // Pro verglichener Stunde Klasse, Fach, Raum grau,
            // rechtsbündig und vertikal zentriert. Gleiche Zeit (mehrere Lehrer) = mehrere Zeilen.
            // Eigene Karten liegen darüber – sichtbar ist es also dort, wo man selbst frei hat.
            foreach (var g in overlayTimes.GroupBy(o => (o.Col, o.Start, o.End)))
            {
                var (col, start, end) = g.Key;
                int r0 = Math.Max(0, (start - startMin) / grain);
                int r1 = Math.Min(rowCount, (end - startMin + grain - 1) / grain);
                if (r1 <= r0) continue;
                var lines = g.Where(o => o.Info.Length > 0)
                             .Select(o => total > 1 ? $"{sel[o.El].Name}: {o.Info}" : o.Info)
                             .Distinct().ToList();
                var frame = new Border
                {
                    Margin = new Thickness(1, 0, 1, 0),
                    IsHitTestVisible = false,
                    Child = new TextBlock
                    {
                        Text = string.Join("\n", lines),
                        FontSize = 11,
                        Foreground = new SolidColorBrush(Color.FromRgb(0x70, 0x70, 0x70)),
                        HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextAlignment = TextAlignment.Right,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Margin = new Thickness(4, 0, 5, 0),
                    },
                };
                Grid.SetRow(frame, 1 + r0); Grid.SetColumn(frame, col + 1);
                Grid.SetRowSpan(frame, r1 - r0);
                frame.ZIndex = 6;
                TimetableGrid.Children.Add(frame);
            }
        }

        // Ordner, in dem die Excel-Datei liegt
        private static string? FolderToOpen(string xlPath) => Path.GetDirectoryName(xlPath);

        // Eigener Tooltip für ein Symbol auf der Stundenkarte. Der Klick selbst wird weiterhin
        // über die Position in outer.PointerReleased ausgewertet (das Symbol behandelt ihn nicht).
        // Ordner-Symbol selbst gezeichnet (Emoji-Farben lassen sich nicht ändern): kräftig gelb,
        // hintere Lasche etwas dunkler.
        private static Control FolderIcon()
        {
            var back = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M0,1.5 Q0,0 1.5,0 L5.5,0 L7,1.5 L14.5,1.5 Q16,1.5 16,3 L16,11 L0,11 Z"),
                Fill = new SolidColorBrush(Color.FromRgb(0xE8, 0xA3, 0x17)),
            };
            var front = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M0,4 Q0,3 1,3 L15,3 Q16,3 16,4 L16,11 Q16,12 15,12 L1,12 Q0,12 0,11 Z"),
                Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0xD5, 0x4F)),
            };
            var canvas = new Canvas { Width = 16, Height = 12, IsHitTestVisible = false };
            canvas.Children.Add(back);
            canvas.Children.Add(front);
            return new Viewbox
            {
                Width = 12, Height = 9,
                Child = canvas,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
            };
        }

        private static void BadgeTip(Border badge, string tip)
        {
            badge.IsHitTestVisible = true;
            badge.Cursor = new Cursor(StandardCursorType.Hand);
            ToolTip.SetTip(badge, tip);
        }

        private async Task OpenExcelFolderAsync(string xlPath)
        {
            var openDir = FolderToOpen(xlPath);
            if (File.Exists(xlPath))
            {
                DialogHelper.RevealInFileManager(xlPath);   // Ordner der Excel-Datei, Datei markiert
            }
            else if (!string.IsNullOrEmpty(openDir) && Directory.Exists(openDir))
            {
                DialogHelper.OpenPath(openDir);
            }
            else
            {
                await DialogHelper.ShowMessageAsync(this, "Ordner nicht gefunden:\n" + openDir, "Fehler", DialogIcon.Warning);
            }
        }

        // Oeffnet die Excel-Datei direkt
        private async Task OpenExcelFileAsync(string xlPath)
        {
            if (!File.Exists(xlPath))
            {
                await DialogHelper.ShowMessageAsync(this, "Excel-Datei nicht gefunden:\n" + xlPath, "Fehler", DialogIcon.Warning);
                return;
            }
            try
            {
                DialogHelper.OpenPath(xlPath);
            }
            catch (Exception ex)
            {
                await DialogHelper.ShowErrorAsync(this, ex.Message, "Fehler beim Öffnen");
            }
        }

        // Hilfsmethode: konsistenter LessonKey (identisch mit SeatingWindow)
        private static string GetLessonKey(WebUntisLesson lesson)
        {
            var day = lesson.ParsedDate.DayOfWeek.ToString();
            var classes = string.Join("-", lesson.Classes.Select(c => c.Name));
            var subj = string.Join("-", lesson.Subjects.Select(s => s.Name));
            return string.Concat($"{day}_{lesson.StartTime}_{classes}_{subj}"
            .Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        }

        // Card baut Folder-Badge direkt in den Card-Content ein (kein separates Grid-Element)
        // xlPath == null bedeutet kein Badge
        private Border CreateLessonCard(List<WebUntisLesson> group, string colorHex, string? xlPath, ExamInfo? exam = null, MoodleCourse? moodleCourse = null, bool noExamRecorded = false, ClassRegTopic? latestTopic = null, bool hasMissingTopic = false)
        {
            var lesson = group.First();
            var last = group.Last();
            var color = Color.Parse(colorHex);
            var lightColor = Color.FromArgb(30, color.R, color.G, color.B);
            var subject = lesson.Subjects.FirstOrDefault()?.Name ?? "-";
            var longName = lesson.Subjects.FirstOrDefault()?.LongName ?? subject;
            var teacher = lesson.Teachers.FirstOrDefault()?.Name ?? "";
            var room = lesson.Rooms.FirstOrDefault()?.Name ?? "";
            bool cancelled = lesson.IsCancelled;
            bool isDouble = group.Count > 1;

            var tooltipText = $"{longName}\n{lesson.ParsedStart:hh\\:mm}-{last.ParsedEnd:hh\\:mm}"
            + (isDouble ? " (Doppelstunde)" : "")
            + (teacher != "" ? $"\n{teacher}" : "") + (room != "" ? $"\n{room}" : "")
            + (lesson.Classes.Count > 0 ? $"\n{string.Join(", ", lesson.Classes.Select(c => c.Name))}" : "");
            if (exam != null)
            {
                var examLabel = string.IsNullOrEmpty(exam.ExamType) ? "Prüfung" : exam.ExamType;
                tooltipText += $"\n\n[Prüfung] {examLabel}: {exam.ClassNames}  {exam.ParsedStart:hh\\:mm}-{exam.ParsedEnd:hh\\:mm}";
            }
            if (noExamRecorded)
                tooltipText += "\n\n⚠ Noch keine Prüfungen im Prüfungskalender eingetragen";
            if (latestTopic != null)
                tooltipText += $"\n\n📖 Lehrstoff ({latestTopic.Date:dd.MM.}): {latestTopic.Topic}"
                              + "\nKlick unten-links: Lehrstoff seit Jahresbeginn"
                              + (hasMissingTopic ? "\n⚠ Es gibt Stunden ohne eingetragenen Lehrstoff" : "");

            var outer = new Border
            {
                CornerRadius = new CornerRadius(7),
                Margin = new Thickness(3, 2, 3, 2),
                Background = new SolidColorBrush(cancelled ? Color.FromArgb(20, 200, 50, 50) : lightColor),
                ClipToBounds = true
            };
            ToolTip.SetTip(outer, tooltipText);
            if (exam != null)
            {
                outer.BorderBrush = new SolidColorBrush(Color.FromRgb(210, 95, 15));
                outer.BorderThickness = new Thickness(2);
            }

            // Klick/Kontextmenü direkt auf der Karte selbst (statt eines separaten,
            // per ZIndex darübergelegten transparenten Buttons wie im ersten Entwurf) —
            // ZIndex-Stapelung zweier Geschwister-Controls in derselben Grid-Zelle hat sich
            // in der Praxis als nicht zuverlässig hit-testbar erwiesen (Klicks kamen nie an).
            // Border ist in Avalonia ein ganz normales Control und unterstützt Pointer-Events,
            // Cursor und ContextMenu direkt.
            outer.Cursor = new Cursor(StandardCursorType.Hand);
            var pressPos = new Point();
            outer.PointerPressed += (s, e) => { pressPos = e.GetPosition(outer); };
            outer.PointerReleased += async (s, e) =>
            {
                if (e.InitialPressMouseButton != MouseButton.Left) return;
                var pos = pressPos;
                var w = outer.Bounds.Width;
                // Moodle-Badge: rechts oben, zweite Reihe (top 20–44)
                if (moodleCourse != null && pos.X >= w - 28 && pos.Y > 20 && pos.Y <= 44)
                {
                    OpenMoodleForLesson(moodleCourse, xlPath);
                    return;
                }
                // Folder/Excel-Badges: rechts oben, erste Reihe (top 0–28)
                if (xlPath != null)
                {
                    if (pos.X >= w - 28 && pos.Y <= 28)
                    {
                        await OpenExcelFolderAsync(xlPath);
                        return;
                    }
                    if (pos.X >= w - 56 && pos.X < w - 28 && pos.Y <= 28)
                    {
                        await OpenExcelFileAsync(xlPath);
                        return;
                    }
                }
                _selectedLesson = lesson;
                await OpenStudentPanelAsync(group, showPanel: false);
            };
            var ctxMenu = new ContextMenu();
            var menuItem = new MenuItem { Header = "Excel-Pfad konfigurieren..." };
            menuItem.Click += async (s, e) => await ConfigureExcelPathAsync(lesson);
            ctxMenu.Items.Add(menuItem);
            var rawSubjectName = lesson.Subjects.FirstOrDefault()?.Name;
            if (_settings.WarnMissingExams && !string.IsNullOrEmpty(rawSubjectName))
            {
                var examExemptItem = new MenuItem
                {
                    Header = $"Keine Prüfungen für \"{rawSubjectName}\"",
                    ToggleType = MenuItemToggleType.CheckBox,
                    IsChecked = IsExamExempt(rawSubjectName),
                };
                examExemptItem.Click += (s, e) => ToggleExamExempt(rawSubjectName);
                ctxMenu.Items.Add(examExemptItem);
            }
            outer.ContextMenu = ctxMenu;

            // Haupt-Layout: farbiger Streifen links + Text rechts
            var ig = new Grid();
            ig.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
            ig.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var stripe = new Border
            {
                Background = new SolidColorBrush(cancelled ? Color.FromRgb(200, 50, 50) : color),
                CornerRadius = new CornerRadius(7, 0, 0, 7),
                IsHitTestVisible = false
            };
            Grid.SetColumn(stripe, 0); ig.Children.Add(stripe);
            var classNames = string.Join(", ", group.SelectMany(g => g.Classes).Select(c => c.Name).Distinct());
            var stack = new StackPanel { Margin = new Thickness(5, 3, 3, 3), IsHitTestVisible = false };
            // Erste Zeile: "Klasse - Fach" ("X" = entfallen); heißen Klasse und Fach gleich
            // (z. B. Lerncafe), nur einmal
            TextBlock MainLine(string text) => new()
            {
                Text = text,
                FontWeight = FontWeight.Bold,
                FontSize = 12,
                Foreground = new SolidColorBrush(cancelled ? Color.FromRgb(180, 30, 30) : Color.FromRgb(20, 30, 60)),
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextDecorations = cancelled ? TextDecorations.Strikethrough : null,
                IsHitTestVisible = false
            };
            string title;
            if (classNames == "" || classNames.Contains(subject, StringComparison.OrdinalIgnoreCase)
                || subject.Contains(classNames, StringComparison.OrdinalIgnoreCase))
                title = classNames.Length > subject.Length ? classNames : subject;
            else
                title = $"{classNames} - {subject}";
            stack.Children.Add(MainLine((cancelled ? "X " : "") + title + (isDouble ? " x2" : "")));
            if (longName != subject)
                stack.Children.Add(new TextBlock
                {
                    Text = longName,
                    FontSize = 9,
                    Foreground = new SolidColorBrush(Color.FromRgb(60, 80, 120)),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    TextWrapping = TextWrapping.NoWrap,
                    IsHitTestVisible = false,
                    FontStyle = FontStyle.Italic
                });
            if (room != "") stack.Children.Add(new TextBlock { Text = room, FontSize = 10, Foreground = new SolidColorBrush(Color.FromRgb(80, 100, 140)), TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false });
            if (teacher != "") stack.Children.Add(new TextBlock { Text = teacher, FontSize = 10, Foreground = new SolidColorBrush(Color.FromRgb(80, 100, 140)), TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false });
            Grid.SetColumn(stack, 1); ig.Children.Add(stack);

            // Always use canvas overlay — holds folder, excel and exam badges.
            // Nicht IsHitTestVisible=false (anders als die einzelnen Badge-Borders darunter):
            // der Lehrstoff-Button weiter unten muss als echtes Kind von canvas klickbar bleiben;
            // leere Flächen ohne eigenes Background blockieren trotzdem nichts für outer darunter.
            var canvas = new Canvas();

            if (xlPath != null)
            {
                var badge = new Border
                {
                    Width = 24,
                    Height = 20,
                    CornerRadius = new CornerRadius(0, 6, 0, 6),
                    Background = new SolidColorBrush(Color.FromArgb(210, 79, 142, 247)),
                    IsHitTestVisible = false,
                    Child = FolderIcon()
                };
                Canvas.SetRight(badge, 0);
                Canvas.SetTop(badge, 0);
                BadgeTip(badge, $"📁 Ordner öffnen\n{FolderToOpen(xlPath)}");
                canvas.Children.Add(badge);

                var excelBadge = new Border
                {
                    Width = 24,
                    Height = 20,
                    CornerRadius = new CornerRadius(0, 0, 0, 6),
                    Background = new SolidColorBrush(Color.FromArgb(210, 33, 150, 83)),
                    IsHitTestVisible = false,
                    Child = new TextBlock
                    {
                        Text = "📊",
                        FontSize = 11,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        IsHitTestVisible = false,
                        Margin = new Thickness(0, 1, 0, 0)
                    }
                };
                Canvas.SetRight(excelBadge, 24);
                Canvas.SetTop(excelBadge, 0);
                BadgeTip(excelBadge, $"📊 Excel-Datei öffnen\n{xlPath}");
                canvas.Children.Add(excelBadge);
            }

            if (exam != null)
            {
                var n = exam.LessonsBeforeExam;
                var badgeText = n < 0 ? "P" : n == 0 ? "P!" : n > 9 ? "P+" : $"P{n}";
                var badgeRgb  = n < 0 ? Color.FromRgb(210,  95,  15)
                              : n == 0 ? Color.FromRgb(192,  57,  43)
                              : n == 1 ? Color.FromRgb(211,  84,   0)
                              : n <= 3 ? Color.FromRgb(230, 126,  34)
                              :          Color.FromRgb( 39, 174,  96);
                var examBadge = new Border
                {
                    Width = 32,
                    Height = 20,
                    CornerRadius = new CornerRadius(5, 0, 0, 0),
                    Background = new SolidColorBrush(Color.FromArgb(225, badgeRgb.R, badgeRgb.G, badgeRgb.B)),
                    IsHitTestVisible = false,
                    Child = new TextBlock
                    {
                        Text = badgeText,
                        FontSize = 10,
                        FontWeight = FontWeight.Bold,
                        Foreground = Brushes.White,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        IsHitTestVisible = false
                    }
                };
                Canvas.SetRight(examBadge, 0);
                Canvas.SetBottom(examBadge, 0);
                canvas.Children.Add(examBadge);
            }

            if (moodleCourse != null)
            {
                var moodleBadge = new Border
                {
                    Width = 24, Height = 20,
                    CornerRadius = new CornerRadius(0, 0, 0, 6),
                    Background = new SolidColorBrush(Color.FromArgb(210, 126, 87, 194)),
                    IsHitTestVisible = false,
                    Child = new TextBlock
                    {
                        Text = "📦",
                        FontSize = 11,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        IsHitTestVisible = false,
                        Margin = new Thickness(0, 1, 0, 0)
                    }
                };
                Canvas.SetRight(moodleBadge, 0);
                Canvas.SetTop(moodleBadge, 20);
                BadgeTip(moodleBadge, $"📦 Moodle-Kurs öffnen\n{moodleCourse.FullName}");
                canvas.Children.Add(moodleBadge);
            }

            if (latestTopic != null)
            {
                var topicBadge = new Border
                {
                    Width = 24,
                    Height = 20,
                    CornerRadius = new CornerRadius(0, 0, 0, 6),
                    Background = new SolidColorBrush(Color.FromArgb(210, 52, 152, 219)),
                    IsHitTestVisible = false,
                    Child = new TextBlock
                    {
                        Text = "📖",
                        FontSize = 11,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        IsHitTestVisible = false,
                        Margin = new Thickness(0, 1, 0, 0)
                    }
                };
                Canvas.SetLeft(topicBadge, 0);
                Canvas.SetBottom(topicBadge, 0);
                canvas.Children.Add(topicBadge);

                // Eigener kleiner Hit-Test-Bereich über dem Lehrstoff-Badge: eigener, isolierter
                // Tooltip (nur der Lehrstoff-Text, nicht die komplette Karteninfo) und eigener
                // Klick-Handler. Als echtes Button-Kind von canvas liegt er automatisch über der
                // Karte und bekommt seine Klicks zuerst (Avalonia markiert sie intern als
                // "Handled", sodass outer.PointerReleased für denselben Klick nicht zusätzlich feuert).
                var topicBtn = new Button
                {
                    Width = 28,
                    Height = 28,
                    Padding = new Thickness(0),
                    BorderThickness = new Thickness(0),
                    Background = Brushes.Transparent,
                    Cursor = new Cursor(StandardCursorType.Hand),
                    Focusable = false
                };
                ToolTip.SetTip(topicBtn, $"📖 {latestTopic.Date:dd.MM.yyyy}\n{latestTopic.Topic}"
                              + (hasMissingTopic ? "\n\n⚠ Es gibt Stunden ohne eingetragenen Lehrstoff" : ""));
                topicBtn.Click += (s, e) => ShowTopicHistory(lesson);
                Canvas.SetLeft(topicBtn, 0);
                Canvas.SetBottom(topicBtn, 0);
                canvas.Children.Add(topicBtn);

                if (hasMissingTopic)
                {
                    var missingDot = new Border
                    {
                        Width = 12,
                        Height = 12,
                        CornerRadius = new CornerRadius(6),
                        Background = new SolidColorBrush(Color.FromRgb(192, 57, 43)),
                        BorderBrush = Brushes.White,
                        BorderThickness = new Thickness(1),
                        IsHitTestVisible = false,
                        Child = new TextBlock
                        {
                            Text = "!",
                            FontSize = 9,
                            FontWeight = FontWeight.Bold,
                            Foreground = Brushes.White,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(0, -1, 0, 0),
                            IsHitTestVisible = false
                        }
                    };
                    Canvas.SetLeft(missingDot, 18);
                    Canvas.SetBottom(missingDot, 14);
                    canvas.Children.Add(missingDot);
                }
            }

            var wrapper = new Grid();
            wrapper.Children.Add(ig);
            wrapper.Children.Add(canvas);

            if (noExamRecorded)
            {
                var warnBadge = new Border
                {
                    Width = 22,
                    Height = 22,
                    CornerRadius = new CornerRadius(11),
                    Background = new SolidColorBrush(Color.FromArgb(230, 192, 57, 43)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false,
                    Child = new TextBlock
                    {
                        Text = "!",
                        FontSize = 14,
                        FontWeight = FontWeight.Bold,
                        Foreground = Brushes.White,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        IsHitTestVisible = false
                    }
                };
                wrapper.Children.Add(warnBadge);
            }

            outer.Child = wrapper;
            return outer;
        }

        private async Task ConfigureExcelPathAsync(WebUntisLesson lesson)
        {
            var key = GetLessonKey(lesson);
            var subj = string.Join("-", lesson.Subjects.Select(s => s.Name));
            var classes = string.Join("-", lesson.Classes.Select(c => c.Name));

            if (_seatingWindows.TryGetValue(key, out var win))
            {
                win.Activate();
                await DialogHelper.ShowMessageAsync(this,
                "Das Sitzplan-Fenster ist bereits offen.\n" +
                "Bitte den Excel-Pfad dort ueber die '...'-Schaltflaeche in der Excel-Leiste setzen.",
                "Excel-Pfad");
                return;
            }

            var seatingDir = Path.Combine(DataDir, "Seating");
            var pathFile = Path.Combine(seatingDir, key + "_xlpath.txt");
            var currentPath = File.Exists(pathFile)
            ? File.ReadAllText(pathFile).Trim() : "";

            var fileName = await DialogHelper.PickSaveFileAsync(this,
                $"Excel-Datei fuer {subj} {classes} waehlen",
                string.IsNullOrEmpty(currentPath) ? null : Path.GetFileName(currentPath),
                ("Excel-Dateien", new[] { "xlsx" }));
            if (fileName == null) return;
            Directory.CreateDirectory(seatingDir);
            File.WriteAllText(pathFile, fileName);
            await DialogHelper.ShowMessageAsync(this, $"Excel-Pfad gespeichert:\n{fileName}", "Pfad gespeichert");
        }

        internal static List<List<WebUntisLesson>> MergeAdjacentLessons(List<WebUntisLesson> dayLessons)
        {
            var groups = new List<List<WebUntisLesson>>();
            if (dayLessons.Count == 0) return groups;

            // WebUntis liefert für dieselbe Stunde gelegentlich mehrere Perioden-
            // Einträge mit identischem Zeit-/Fach-/Klassen-Slot — zwei Varianten, die
            // sich nur über Code unterscheiden lassen:
            // (a) Vertretung: ein Eintrag Code=1 (ausgefallen/ersetzt) + ein Eintrag mit
            //     dem eigentlich aktiven Lehrer -> hier reicht der nicht-ausgefallene Eintrag.
            // (b) Team-Teaching: mehrere Einträge sind GLEICHZEITIG aktiv (Code != 1), je
            //     einer pro Lehrer -> deren Lehrer/Räume müssen zusammengeführt werden,
            //     sonst gingen die mitunterrichtenden Kolleg*innen beim Deduplizieren verloren.
            var deduped = dayLessons
                .GroupBy(l => (
                    l.StartTime, l.EndTime,
                    Subjects: string.Join(",", l.Subjects.Select(s => s.Id).OrderBy(x => x)),
                    Classes: string.Join(",", l.Classes.Select(c => c.Id).OrderBy(x => x))))
                .Select(g =>
                {
                    var active = g.Where(l => l.Code != 1).ToList();
                    if (active.Count <= 1) return g.OrderBy(l => l.Code == 1 ? 1 : 0).First();

                    var combined = CloneLesson(active[0]);
                    foreach (var extra in active.Skip(1))
                    {
                        foreach (var t in extra.Teachers) if (!combined.Teachers.Any(x => x.Id == t.Id)) combined.Teachers.Add(t);
                        foreach (var r in extra.Rooms) if (!combined.Rooms.Any(x => x.Id == r.Id)) combined.Rooms.Add(r);
                    }
                    return combined;
                })
                .ToList();

            var ordered = deduped.OrderBy(l => l.StartTime).ToList();
            var current = new List<WebUntisLesson> { ordered[0] };
            for (int i = 1; i < ordered.Count; i++)
            {
                var prev = ordered[i - 1]; var next = ordered[i];
                // Mengenvergleich statt SequenceEqual — die Reihenfolge von Fach-/
                // Klassenlisten kann sich zwischen Perioden derselben Doppelstunde
                // unterscheiden, auch wenn es inhaltlich dieselben Fächer/Klassen sind.
                bool sameSubject = prev.Subjects.Select(s => s.Id).ToHashSet().SetEquals(next.Subjects.Select(s => s.Id));
                bool sameClass = prev.Classes.Select(c => c.Id).ToHashSet().SetEquals(next.Classes.Select(c => c.Id));
                int gap = ToMin(next.StartTime) - ToMin(prev.EndTime);
                var prevNr = PeriodNrForStart(prev.StartTime);
                var nextNr = PeriodNrForStart(next.StartTime);
                // Auch über eine Pause (z.B. Mittagspause) hinweg als eine Doppelstunde
                // erkennen, wenn die Stundenplan-Periodennummern direkt aufeinanderfolgen —
                // nicht nur bei einer kurzen zeitlichen Lücke (<= 20 Min.).
                bool consecutivePeriods = prevNr.HasValue && nextNr.HasValue && nextNr == prevNr + 1;
                bool adjacent = (gap >= 0 && gap <= 20) || consecutivePeriods;
                // Halb ausgefallene Doppelstunde: entfallene und stattfindende Hälfte NICHT
                // zusammenfassen, sonst bestimmt die erste Hälfte den Status der ganzen Karte.
                bool sameCancelState = prev.IsCancelled == next.IsCancelled;
                if (sameSubject && sameClass && adjacent && sameCancelState)
                    current.Add(next);
                else { groups.Add(current); current = new List<WebUntisLesson> { next }; }
            }
            groups.Add(current);
            return groups;
        }

        // Flache Kopie für den Team-Teaching-Merge in MergeAdjacentLessons — die Listen
        // werden dabei erweitert, dürfen also nicht die Originalobjekte aus dayLessons sein.
        private static WebUntisLesson CloneLesson(WebUntisLesson l) => new()
        {
            Id = l.Id, Date = l.Date, StartTime = l.StartTime, EndTime = l.EndTime,
            Code = l.Code, LessonType = l.LessonType,
            Subjects = new List<SubjectInfo>(l.Subjects),
            Teachers = new List<TeacherInfo>(l.Teachers),
            Rooms = new List<RoomInfo>(l.Rooms),
            Classes = new List<ClassInfo>(l.Classes)
        };

        internal static int? PeriodNrForStart(int hhmm)
        {
            foreach (var p in SchoolPeriods)
                if (p.start == hhmm) return p.nr;
            foreach (var p in SchoolPeriods)
                if (hhmm >= p.start && hhmm < p.end) return p.nr;
            return null;
        }

        internal static int ToMin(int hhmm) => (hhmm / 100) * 60 + (hhmm % 100);

        private ExamInfo? GetExamForLesson(WebUntisLesson lesson)
        {
            if (_currentExams.Count == 0) return null;
            var lessonDate = lesson.ParsedDate.Date;
            var lessonClassIds = lesson.Classes.Select(c => c.Id).Where(id => id > 0).ToHashSet();
            var lessonClassNames = lesson.Classes.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return _currentExams.FirstOrDefault(e =>
                e.Date.Date == lessonDate &&
                e.Classes.Any(ec =>
                    (ec.Id > 0 && lessonClassIds.Contains(ec.Id)) ||
                    lessonClassNames.Contains(ec.Name)));
        }

        // Prüft (unabhängig vom Datum), ob für dieses Fach/diese Klasse überhaupt
        // irgendein Termin im Prüfungskalender eingetragen ist — für das rote
        // Rufzeichen-Badge, wenn noch gar keine Prüfung erfasst wurde.
        private bool HasAnyExamRecorded(WebUntisLesson lesson)
        {
            var subjectName = lesson.Subjects.FirstOrDefault()?.Name;
            if (string.IsNullOrEmpty(subjectName)) return true;
            var lessonClassNames = lesson.Classes.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return _currentExams.Any(e =>
                string.Equals(e.SubjectName, subjectName, StringComparison.OrdinalIgnoreCase) &&
                e.Classes.Any(ec => lessonClassNames.Contains(ec.Name)));
        }

        // Für Fächer wie "Sprechstunde", die nie eine Prüfung haben: unterdrückt das rote
        // "!"-Badge über _settings.ExamExemptSubjects, umschaltbar per Rechtsklick-Kontextmenü
        // auf der Stundenkarte.
        private bool IsExamExempt(string? subjectName) =>
            !string.IsNullOrEmpty(subjectName) &&
            _settings.ExamExemptSubjects.Contains(subjectName, StringComparer.OrdinalIgnoreCase);

        private void ToggleExamExempt(string? subjectName)
        {
            if (string.IsNullOrEmpty(subjectName)) return;
            int removed = _settings.ExamExemptSubjects.RemoveAll(s => string.Equals(s, subjectName, StringComparison.OrdinalIgnoreCase));
            if (removed == 0) _settings.ExamExemptSubjects.Add(subjectName);
            SaveSettings();
            BuildTimetable(_lastLoadedLessons, _currentWeekStart);
        }

        // Letzter eingetragener Lehrstoff für dieses Fach/diese Klasse (für den
        // Hover-Tooltip), unabhängig vom Datum der aktuell betrachteten Stunde,
        // aber nicht später als diese (keine "zukünftigen" Einträge anzeigen).
        private ClassRegTopic? GetLatestTopicForLesson(WebUntisLesson lesson)
        {
            var lessonDate = lesson.ParsedDate.Date;
            return GetTopicHistoryForLesson(lesson)
                .Where(t => t.Date.Date <= lessonDate && t.HasTopic)
                .OrderByDescending(t => t.Date).ThenByDescending(t => t.StartTime)
                .FirstOrDefault();
        }

        // Für das rote "!"-Dot auf dem Lehrstoff-Badge: gibt es für dieses Fach/diese
        // Klasse bis einschließlich zum Tag dieser Stunde eine Periode ohne eingetragenen
        // Lehrstoff? (Spätere Lücken markieren frühere Stunden nicht.)
        private bool HasMissingTopicForLesson(WebUntisLesson lesson)
            => GetTopicHistoryForLesson(lesson).Any(t => !t.HasTopic && t.Date.Date <= lesson.ParsedDate.Date);

        // Komplette Lehrstoff-Historie seit Schuljahresbeginn für dieses Fach/diese
        // Klasse (für das Popup-Fenster bei Klick auf das Lehrstoff-Badge). Perioden
        // am selben Tag mit identischem Lehrstoff-Text (Doppelstunden) werden zu
        // einem Eintrag zusammengefasst.
        private List<ClassRegTopic> GetTopicHistoryForLesson(WebUntisLesson lesson)
        {
            var subjectName = lesson.Subjects.FirstOrDefault()?.Name;
            if (string.IsNullOrEmpty(subjectName)) return new();
            var lessonClassNames = lesson.Classes.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var raw = _classRegTopics
                .Where(t => string.Equals(t.SubjectName, subjectName, StringComparison.OrdinalIgnoreCase)
                         && t.Classes.Any(c => lessonClassNames.Contains(c.Name)))
                .OrderBy(t => t.Date).ThenBy(t => t.StartTime)
                .ToList();
            return MergeAdjacentTopics(raw);
        }

        // Fasst aufeinanderfolgende Perioden am selben Tag mit identischem
        // Lehrstoff-Text zusammen (z.B. Doppelstunden) — analog MergeAdjacentLessons.
        internal static List<ClassRegTopic> MergeAdjacentTopics(List<ClassRegTopic> ordered)
        {
            var merged = new List<ClassRegTopic>();
            foreach (var t in ordered)
            {
                var last = merged.Count > 0 ? merged[^1] : null;
                if (last != null && last.Date.Date == t.Date.Date
                    && string.Equals(last.Topic, t.Topic, StringComparison.Ordinal)
                    && ToMin(t.StartTime) - ToMin(last.EndTime) <= 20)
                {
                    last.EndTime = t.EndTime;
                    last.PeriodCount++;
                }
                else
                {
                    merged.Add(new ClassRegTopic
                    {
                        Id = t.Id,
                        LsId = t.LsId,
                        Date = t.Date,
                        StartTime = t.StartTime,
                        EndTime = t.EndTime,
                        SubjectName = t.SubjectName,
                        Classes = t.Classes,
                        Topic = t.Topic,
                        PeriodCount = 1
                    });
                }
            }
            return merged;
        }

        private void ShowTopicHistory(WebUntisLesson lesson)
        {
            var subject = lesson.Subjects.FirstOrDefault()?.LongName
                          ?? lesson.Subjects.FirstOrDefault()?.Name ?? "";
            var classNames = string.Join(", ", lesson.Classes.Select(c => c.Name));
            var history = GetTopicHistoryForLesson(lesson);
            _lehrstoffWindow?.Close();
            _lehrstoffWindow = new LehrstoffWindow(subject, classNames, history, _service);
            WindowPlacement.Attach(_lehrstoffWindow, "Lehrstoff", this);
            _lehrstoffWindow.Show(this);
        }

        // ── Belegt-Überlagerung (Vergleich mit anderen Lehrern/Klassen) ──────
        private async void OverlayBtn_Click(object? sender, RoutedEventArgs e)
        {
            if (!_isLoggedIn) return;
            if (_overlayCandidates.Count == 0)
            {
                try
                {
                    await _service.EnsureSessionAsync();
                    _overlayCandidates = await _service.GetOverlayCandidatesAsync();
                }
                catch (Exception ex)
                {
                    await DialogHelper.ShowErrorAsync(this, $"Lehrer/Klassen konnten nicht geladen werden:\n{ex.Message}");
                    return;
                }
            }
            var win = new OverlayWindow(_overlayCandidates, _settings.OverlayElements);
            if (!await win.ShowDialog<bool>(this)) return;
            _settings.OverlayElements = win.Selected;
            SaveSettings();
            await RefreshOverlayAsync(_currentWeekStart);
        }

        // Lädt fehlende Belegtzeiten der gewählten Elemente für die Woche und zeichnet neu.
        // Fehler (z.B. "no allowed date" für noch nicht freigegebene Wochen) werden nur gezählt.
        private async Task RefreshOverlayAsync(DateTime weekStart)
        {
            var selected = _settings.OverlayElements.ToList();
            if (selected.Count == 0 && OverlayLegend.Text == "") return;
            var missing = selected.Where(el => !_overlayCache.ContainsKey((el.Type, el.Id, weekStart))).ToList();
            int failed = 0;
            if (missing.Count > 0)
            {
                OverlayLegend.Text = "⏳ Lade Vergleich...";
                try { await _service.EnsureSessionAsync(); } catch { }
                var sem = new System.Threading.SemaphoreSlim(4);
                var fetched = await Task.WhenAll(missing.Select(async el =>
                {
                    await sem.WaitAsync();
                    try { return (el, times: await _service.GetBusyTimesAsync(el, weekStart, weekStart.AddDays(4))); }
                    catch { return (el, times: (List<(DateTime Date, int Start, int End, string Info)>?)null); }
                    finally { sem.Release(); }
                }));
                foreach (var (el, times) in fetched)
                {
                    if (times != null) _overlayCache[(el.Type, el.Id, weekStart)] = times;
                    else failed++;
                }
            }
            if (_currentWeekStart != weekStart) return;
            OverlayLegend.Text = selected.Count == 0 ? ""
                : "Vergleich: " + string.Join(", ", selected.Select(el => el.Name))
                  + (failed > 0 ? $"  ·  ⚠ {failed} ohne Daten" : "");
            ToolTip.SetTip(OverlayLegend, OverlayLegend.Text);
            if (!NoDataText.IsVisible)
                BuildTimetable(_lastLoadedLessons, weekStart);
        }

        // Belegtzeiten aller gewählten Elemente in der Woche: (Spalte 0-4, Element-Index, Start-/Endminute).
        private List<(int Col, int El, int Start, int End, string Info)> GetOverlayTimes(DateTime weekStart)
        {
            var result = new List<(int, int, int, int, string)>();
            var sel = _settings.OverlayElements;
            for (int i = 0; i < sel.Count; i++)
            {
                if (!_overlayCache.TryGetValue((sel[i].Type, sel[i].Id, weekStart), out var times)) continue;
                foreach (var (date, start, end, info) in times)
                {
                    int col = (date.Date - weekStart.Date).Days;
                    if (col < 0 || col > 4 || end <= start) continue;
                    result.Add((col, i, (start / 100) * 60 + start % 100, (end / 100) * 60 + end % 100, info));
                }
            }
            return result;
        }

        private void ExamCalendarBtn_Click(object? sender, RoutedEventArgs e)
        {
            if (!_isLoggedIn) return;
            if (_examCalendarWindow != null)
            { _examCalendarWindow.Activate(); return; }
            _examCalendarWindow = new ExamCalendarWindow(_service, _currentExams);
            _examCalendarWindow.Closed += (_, _) => _examCalendarWindow = null;
            _examCalendarWindow.ExamsRefreshed += exams =>
            {
                _examsLoaded = true;
                _currentExams = exams;
                Dispatcher.UIThread.Invoke(() => BuildTimetable(_lastLoadedLessons, _currentWeekStart));
            };
            WindowPlacement.Attach(_examCalendarWindow, "Pruefungskalender", this);
            _examCalendarWindow.Show(this);
        }

        private void TimetableBrowserBtn_Click(object? sender, RoutedEventArgs e)
        {
            if (!_isLoggedIn) return;
            if (_timetableBrowserWindow != null)
            { _timetableBrowserWindow.Activate(); return; }
            _timetableBrowserWindow = new TimetableBrowserWindow(_service, _werkstaetteDirectory);
            _timetableBrowserWindow.Closed += (_, _) => _timetableBrowserWindow = null;
            WindowPlacement.Attach(_timetableBrowserWindow, "Stundenplaene", this);
            _timetableBrowserWindow.Show(this);
        }

        private async void YearExportBtn_Click(object? sender, RoutedEventArgs e)
        {
            if (!_isLoggedIn) return;

            var includeAllDays = await DialogHelper.ShowConfirmAsync(this,
                "Sollen auch Unterrichtstage ohne eigene Stunden als eigene Zeile im Export enthalten sein (z.B. Tage, an denen du frei hast, Schule aber stattfindet)?",
                "Jahresexport");

            var today = DateTime.Today;
            var syStartYear = today.Month >= 9 ? today.Year : today.Year - 1;
            var fileName = await DialogHelper.PickSaveFileAsync(this, "Jahresexport speichern",
                $"Stunden_{syStartYear}-{syStartYear + 1}.xlsx", ("Excel-Datei", new[] { "xlsx" }));
            if (fileName == null) return;
            if (!await ExcelFileGuard.EnsureWritableAsync(fileName, this)) return;

            YearExportBtn.IsEnabled = false;
            StatusText.Text = "⏳ Exportiere Jahresstunden...";
            try
            {
                await _service.EnsureSessionAsync();
                var lessons = await _service.GetSchoolYearLessonsAsync();
                var held = lessons.Where(l => !l.IsCancelled)
                                   .OrderBy(l => l.Date).ThenBy(l => l.StartTime)
                                   .ToList();

                List<DateTime> emptyDays = new();
                if (includeAllDays)
                {
                    StatusText.Text = "⏳ Ermittle unterrichtsfreie Tage...";
                    emptyDays = await _service.GetTeachingDaysWithoutLessonsAsync(held);
                }

                ExportLessonsToXlsx(held, emptyDays, fileName, _werkstaetteDirectory);
                StatusText.Text = "";
                var extraInfo = includeAllDays ? $" ({emptyDays.Count} zusätzliche Tage ohne eigene Stunden)" : "";
                await DialogHelper.ShowMessageAsync(this, $"{held.Count} Stunden exportiert nach:\n{fileName}{extraInfo}",
                    "Jahresexport");
            }
            catch (Exception ex)
            {
                StatusText.Text = "";
                await DialogHelper.ShowErrorAsync(this, $"Export fehlgeschlagen:\n{ex.Message}");
            }
            finally
            {
                YearExportBtn.IsEnabled = true;
            }
        }

        private static void ExportLessonsToXlsx(List<WebUntisLesson> lessons, List<DateTime> emptyDays, string path,
            WerkstaetteDirectory werkstaette)
        {
            OfficeOpenXml.ExcelPackage.LicenseContext = OfficeOpenXml.LicenseContext.NonCommercial;
            using var pkg = new OfficeOpenXml.ExcelPackage();
            var ws = pkg.Workbook.Worksheets.Add("Stunden");

            string[] headers = { "Datum", "Wochentag", "Von", "Bis", "Fach", "Klasse(n)", "Raum", "Werkstätte/Theorie" };
            for (int c = 0; c < headers.Length; c++)
            {
                ws.Cells[1, c + 1].Value = headers[c];
                ws.Cells[1, c + 1].Style.Font.Bold = true;
            }

            var de = new System.Globalization.CultureInfo("de-AT");
            var combined = lessons.Select(l => (Date: l.ParsedDate.Date, Lesson: (WebUntisLesson?)l))
                .Concat(emptyDays.Select(d => (Date: d, Lesson: (WebUntisLesson?)null)))
                .OrderBy(r => r.Date).ThenBy(r => r.Lesson?.StartTime ?? 0)
                .ToList();

            int row = 2;
            foreach (var (date, l) in combined)
            {
                ws.Cells[row, 1].Value = date;
                ws.Cells[row, 1].Style.Numberformat.Format = "dd.MM.yyyy";
                ws.Cells[row, 2].Value = date.ToString("dddd", de);
                if (l != null)
                {
                    ws.Cells[row, 3].Value = l.ParsedStart.ToString(@"hh\:mm");
                    ws.Cells[row, 4].Value = l.ParsedEnd.ToString(@"hh\:mm");
                    ws.Cells[row, 5].Value = string.Join(", ", l.Subjects.Select(s => s.LongName != "" ? s.LongName : s.Name));
                    ws.Cells[row, 6].Value = string.Join(", ", l.Classes.Select(c => c.Name));
                    ws.Cells[row, 7].Value = string.Join(", ", l.Rooms.Select(r => r.Name));
                    ws.Cells[row, 8].Value = werkstaette.Label(l.Teachers.Select(t => t.Name));
                }
                row++;
            }

            ws.Cells[1, 1, Math.Max(row - 1, 1), headers.Length].AutoFitColumns();
            ws.View.FreezePanes(2, 1);

            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            if (File.Exists(path)) File.Delete(path);
            pkg.SaveAs(new FileInfo(path));
        }

        private readonly Dictionary<string, SeatingWindow> _seatingWindows = new();

        private void OpenSeatingWindow(List<WebUntisLesson> lessonGroup, List<StudentInfo> students)
        {
            var first = lessonGroup.First();
            var key = GetLessonKey(first);
            if (_seatingWindows.TryGetValue(key, out var existing))
            { existing.Activate(); return; }
            var win = new SeatingWindow(lessonGroup, students, _service,
            globalPhotoFolder: GlobalPhotoFolder, dataDir: DataDir,
            excelPathMask: () => _settings.SeatingExcelMask,
            plusReasonOptions: () => _settings.PlusReasons,
            minusReasonOptions: () => _settings.MinusReasons,
            weightedDice: () => _settings.WeightedDice);
            win.Closed += (s, e) => _seatingWindows.Remove(key);
            _seatingWindows[key] = win;
            WindowPlacement.Attach(win, "Sitzplan", this);
            // modal (wie ShowModal): Hauptfenster ist gesperrt, bis der Sitzplan geschlossen ist
            _ = win.ShowDialog(this);
        }

        private async Task OpenStudentPanelAsync(List<WebUntisLesson> lessonGroup, bool showPanel = false)
        {
            var lesson = lessonGroup.First();
            var last = lessonGroup.Last();
            var subject = lesson.Subjects.FirstOrDefault()?.LongName ?? lesson.Subjects.FirstOrDefault()?.Name ?? "Stunde";
            var classes = lesson.Classes.Count > 0 ? string.Join(", ", lesson.Classes.Select(c => c.Name)) : "";
            SidePanelSubject.Text = subject + (classes != "" ? $" ({classes})" : "") + (lessonGroup.Count > 1 ? " x2" : "");
            SidePanelMeta.Text = $"{lesson.ParsedStart:hh\\:mm}-{last.ParsedEnd:hh\\:mm} {lesson.ParsedDate:ddd dd.MM}";

            StudentCountLabel.Text = "Lade Schueler...";
            SearchBox.Text = ""; StudentList.ItemsSource = null; _allStudents = new();
            StudentLoadingPanel.IsVisible = true;
            NoStudentsPanel.IsVisible = false;
            StudentScroller.IsVisible = false;
            DebugBtn.IsVisible = true;
            if (showPanel) { SidePanel.IsVisible = true; TimetablePanel.ColumnDefinitions[1].Width = new GridLength(330); }

            try
            {
                await _service.EnsureSessionAsync();
                var (students, source) = await _service.GetStudentsForLessonAsync(lesson);
                _allStudents = students.Select(s => new StudentViewModel
                {
                    Id = s.Id,
                    FullName = s.FullName,
                    Key = s.Key,
                    Photo = s.Photo,
                    Initials = BuildInitials(s.FirstName, s.LastName)
                }).ToList();

                if (_allStudents.Count == 0)
                {
                    StudentLoadingPanel.IsVisible = false;
                    NoStudentsPanel.IsVisible = true;
                    StudentCountLabel.Text = $"Keine Schueler gefunden ({source})";
                }
                else
                {
                    StudentCountLabel.Text = $"{_allStudents.Count} Schueler {source}";
                    ApplyFilter("");
                    OpenSeatingWindow(lessonGroup, students);

                    // Fotos nachladen, ohne die Liste zu blockieren; danach neu binden.
                    var loadedFor = _allStudents;
                    await _service.LoadPhotosAsync(students);
                    if (!ReferenceEquals(_allStudents, loadedFor)) return; // inzwischen andere Stunde geöffnet
                    for (int i = 0; i < _allStudents.Count && i < students.Count; i++)
                        _allStudents[i].Photo = students[i].Photo;
                    StudentList.ItemsSource = null; // gleiche Listeninstanz → Rebind erzwingen
                    ApplyFilter(SearchBox.Text ?? "");
                }
            }
            catch (Exception ex)
            {
                StudentLoadingPanel.IsVisible = false;
                NoStudentsPanel.IsVisible = true;
                StudentCountLabel.Text = $"Fehler: {ex.Message}";
            }
        }

        private void ApplyFilter(string q)
        {
            var filtered = string.IsNullOrWhiteSpace(q) ? _allStudents
            : _allStudents.Where(s => s.FullName.Contains(q, StringComparison.OrdinalIgnoreCase)
            || s.Key.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
            StudentLoadingPanel.IsVisible = false;
            if (filtered.Count == 0)
            {
                NoStudentsPanel.IsVisible = true;
                StudentScroller.IsVisible = false;
                if (!string.IsNullOrWhiteSpace(q)) StudentCountLabel.Text = $"Keine Treffer fuer '{q}'";
            }
            else
            {
                NoStudentsPanel.IsVisible = false;
                StudentScroller.IsVisible = true;
                StudentList.ItemsSource = filtered;
            }
        }

        private void SearchBox_TextChanged(object? s, TextChangedEventArgs e) => ApplyFilter(SearchBox.Text ?? "");
        private void ClosePanel_Click(object? s, RoutedEventArgs e) => CloseSidePanel();

        private async void DebugBtn_Click(object? sender, RoutedEventArgs e)
        {
            if (_selectedLesson == null) return;
            DebugBtn.IsEnabled = false; DebugBtn.Content = "Analysiere...";
            try
            {
                var log = await _service.DiagnoseStudentsAsync(_selectedLesson);
                await new DebugWindow($"API-Diagnose: {_selectedLesson.Subjects.FirstOrDefault()?.Name} - {_selectedLesson.ParsedDate:dd.MM.yyyy}", log).ShowDialog<object?>(this);
            }
            catch (Exception ex) { await DialogHelper.ShowErrorAsync(this, ex.Message); }
            finally { DebugBtn.IsEnabled = true; DebugBtn.Content = "API-Diagnose"; }
        }

        private void CloseSidePanel()
        {
            SidePanel.IsVisible = false;
            TimetablePanel.ColumnDefinitions[1].Width = new GridLength(0);
        }

        private static string BuildInitials(string fn, string ln) =>
        ((fn.Length > 0 ? fn[0].ToString() : "") + (ln.Length > 0 ? ln[0].ToString() : "")).ToUpper();

        private string GetSubjectColor(string s)
        {
            if (!_subjectColorMap.ContainsKey(s)) _subjectColorMap[s] = SubjectColors[_subjectColorMap.Count % SubjectColors.Length];
            return _subjectColorMap[s];
        }
        private static DateTime GetMonday(DateTime d) =>
        d.AddDays(-(((int)d.DayOfWeek - (int)DayOfWeek.Monday + 7) % 7)).Date;
        private static int GetWeekNumber(DateTime d) =>
        System.Globalization.CultureInfo.CurrentCulture.Calendar
        .GetWeekOfYear(d, System.Globalization.CalendarWeekRule.FirstFourDayWeek, DayOfWeek.Monday);
    }

    public class AppSettings
    {
        public string School { get; set; } = "";
        public string Server { get; set; } = "";
        public string Username { get; set; } = "";
        // Das gemerkte Passwort liegt im Passwortspeicher des Betriebssystems (SecretStore),
        // nicht in settings.json. Hier wird es nur zur Laufzeit gehalten.
        [System.Text.Json.Serialization.JsonIgnore]
        public string Password { get; set; } = "";

        // Nur zum Einlesen alter settings.json-Dateien mit Klartext-Passwort; wird beim Laden
        // in den SecretStore übernommen und danach nicht mehr geschrieben (null = weggelassen).
        [System.Text.Json.Serialization.JsonPropertyName("Password")]
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? LegacyPlainPassword { get; set; }

        public string DataPath { get; set; } = "";
        public string PhotoFolder { get; set; } = "";
        public string Theme { get; set; } = "Light";
        public double WindowWidth { get; set; } = 1200;
        public double WindowHeight { get; set; } = 820;
        public int? WindowX { get; set; }   // Fensterposition in Bildschirm-Pixeln; null = zentrieren
        public int? WindowY { get; set; }
        public string WindowState { get; set; } = "Normal";

        // Moodle
        public string MoodleUrl { get; set; } = "https://moodle.bulme.at";

        // Diagnose
        public bool ExcelDebugLog { get; set; } = false;

        // Vergleich: Klassen/Lehrer, deren Belegtzeiten hinter dem Stundenplan angezeigt werden
        public List<UntisElement> OverlayElements { get; set; } = new();

        // Rotes "!" auf der Stundenkarte, wenn für Klasse/Fach keine Prüfung eingetragen ist
        public bool WarnMissingExams { get; set; } = false;

        // Fächer (Name wie in WebUntis, z.B. "Sprechstunde"), für die das rote "!"-Badge
        // "noch keine Prüfung eingetragen" unterdrückt wird — manche Fächer haben nie Prüfungen.
        public List<string> ExamExemptSubjects { get; set; } = new();

        // CSV-Liste Kurzzeichen -> Werkstätte ja/nein (z.B. aus "Liste_MU.xlsx" konvertiert,
        // siehe WerkstaetteDirectory), für die Werkstätte/Theorie-Kennzeichnung in Auswertungen.
        public string WerkstaetteListPath { get; set; } = "";
        // Namensmaske für Sitzplan-Excel-Dateien (beim Öffnen des Sitzplans und ✨ in den Klasseneinstellungen), siehe ExcelPathMask
        public string SeatingExcelMask { get; set; } = "";
        // Auswahl beim "+"/"−" im Sitzplan; der gewählte Grund landet als Kommentar in der Excel-Zelle
        // Handy-Zugriff: Webserver im lokalen Netz, Zugang nur mit MobileToken in der URL
        public bool MobileEnabled { get; set; } = true;
        public int MobilePort { get; set; } = 5080;
        public string MobileToken { get; set; } = "";
        // optional verschlüsselt (eigenes Zertifikat, muss einmal am iPhone installiert werden)
        public bool MobileHttps { get; set; } = false;
        public int MobileHttpsPort { get; set; } = 5443;
        public List<string> PlusReasons { get; set; } = new() { "Gute Antwort", "Gute Frage", "Hilft anderen", "Aufgabe gut" };
        public List<string> MinusReasons { get; set; } = new() { "Kann nicht antworten", "Stört", "Spielt", "Handy", "Aufgabe mies" };
        // Würfel im Sitzplan: true = gewichtet (weniger Bewertungen → höhere Chance),
        // false = nur unter denen mit den wenigsten Bewertungen
        public bool WeightedDice { get; set; } = false;

        private static readonly string _appDataDefault = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Tockpit");

        public string ResolvedDataPath =>
        string.IsNullOrWhiteSpace(DataPath) ? _appDataDefault : SettingsWindow.ResolvePath(DataPath);

        public string ResolvedPhotoFolder =>
        string.IsNullOrWhiteSpace(PhotoFolder) ? "" : SettingsWindow.ResolvePath(PhotoFolder);

        public string ResolvedWerkstaetteListPath =>
        string.IsNullOrWhiteSpace(WerkstaetteListPath) ? "" : SettingsWindow.ResolvePath(WerkstaetteListPath);
    }
}
