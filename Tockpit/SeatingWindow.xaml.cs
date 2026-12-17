using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Newtonsoft.Json;
using OfficeOpenXml;
using OfficeOpenXml.Style;

using AvBorder = Avalonia.Controls.Border;
using AvImage = Avalonia.Controls.Image;

namespace Tockpit
{
    public partial class SeatingWindow : Window, IMobileSession
    {
        // ── Data ──────────────────────────────────────────────────────────────
        private readonly WebUntisLesson _lesson;
        private readonly List<StudentInfo> _students;
        private readonly WebUntisService _service;
        private readonly string _lessonKey;
        private readonly string _dateStr;
        private string _titleBase = "";
        private string _windowTitleBase = "Sitzplan";
        private readonly string _className;
        private readonly string _globalPhotoFolder;

        private readonly Dictionary<int, int> _scores = new();
        private readonly Dictionary<int, int> _cumulativeScores = new();
        // Anzahl Stunden mit Bewertung (Zahl in der Zelle, auch 0; ohne leere Zellen und "X")
        // Anzahl aller "+" bzw. "−" je Schüler aus FRÜHEREN Stunden (ohne heutige Spalte);
        // die heutigen kommen live über CountGiven dazu.
        // Summe und Anzahl der Bewertungen aus früheren Stunden (ohne heute)
        private readonly Dictionary<int, int> _pastSum = new();
        private readonly Dictionary<int, int> _pastCount = new();
        private readonly Dictionary<int, TextBlock> _countLabels = new();
        private readonly Dictionary<int, TextBlock> _totalLabels = new();
        // Gründe der "+"/"−"-Bewertungen dieser Stunde, je Schüler; landen als Kommentar in der Excel-Zelle
        private readonly Dictionary<int, List<string>> _reasons = new();
        // Schüler mit Bewertung in dieser Stunde (+/−, neutral oder Wert aus Excel).
        // Ohne Bewertung: Karte zeigt "–", Excel-Zelle bleibt leer.
        private readonly HashSet<int> _rated = new();
        private readonly Dictionary<int, Point> _positions = new();

        private readonly Dictionary<int, TextBlock> _scoreLabels = new();
        private readonly Dictionary<int, Button> _plusBtns = new();
        private readonly Dictionary<int, Button> _minusBtns = new();
        // max. Anzahl "+" bzw. "−" je Schüler und Stunde (Datumsspalte)
        private const int MaxPerDirection = 2;
        private readonly Dictionary<int, AvImage> _photoImages = new();
        private readonly Dictionary<int, string> _photoFiles = new();   // Foto-Datei je Schüler (für die Handy-Seite)
        // Foto-Feld: Kartenbreite 150 − Rand 2·2,5 − Abstand 2·8 = 129; Zeilenhöhe 112 − oberer Abstand 6 = 106
        private const double PhotoBoxW = 129, PhotoBoxH = 106;
        // Standard-Ausschnitt bei Hochformat: so viele Pixel oben abschneiden (wie bisher)
        private const double DefaultPhotoTopCrop = 23;
        private readonly Dictionary<int, TextBlock> _initialsLabels = new();

        private AvBorder? _dragCard;
        private IPointer? _dragPointer;
        private Point _dragOffset;
        private double _zoomLevel = 1.0;
        private const double ZoomMin = 0.3;
        private const double ZoomMax = 1.5;
        private const double ZoomStep = 0.1;
        private bool _isRubberBanding = false;
        private Point _rubberStart;
        private Avalonia.Controls.Shapes.Rectangle? _rubberRect;
        private readonly HashSet<int> _selectedCards = new();
        private Point _groupDragStart;
        private Dictionary<int, Point> _groupDragOrigins = new();
        private bool _forceClose = false;

        private readonly List<string> _photoLog = new();

        private readonly string _dataDir;
        // liefert die aktuelle Namensmaske aus den Einstellungen (Excel-Prüfung beim Öffnen, ✨ in den Klasseneinstellungen)
        private readonly Func<string>? _excelPathMask;
        // liefern die Standard-Gründe für "+" bzw. "−" aus den Einstellungen
        private readonly Func<IReadOnlyList<string>>? _plusReasonOptions;
        private readonly Func<bool>? _weightedDice;
        private readonly Func<IReadOnlyList<string>>? _minusReasonOptions;
        private string SeatingDir => Path.Combine(_dataDir, "Seating");
        private string PositionFile => Path.Combine(SeatingDir, _lessonKey + "_pos.json");
        private string ExcelPathFile => Path.Combine(SeatingDir, _lessonKey + "_xlpath.txt");
        // ← lessonKey statt className: je Unterrichtseinheit separat
        private string DisabledFile => Path.Combine(SeatingDir, _lessonKey + "_disabled.json");
        private string ZoomFile => Path.Combine(SeatingDir, _lessonKey + "_zoom.txt");

        private HashSet<int> _disabledStudents = new();

        // Ansicht je Klasse (Checkboxen in der Excel-Leiste)
        private string ViewFile => Path.Combine(SeatingDir, SanitizeFileName(_className) + "_view.json");
        private class ViewOptions { public bool AutoArrange = true; public bool HideAbsent = false; public bool FirstNameFirst = false; }
        private ViewOptions _view = new();
        private bool _loadingView;
        private readonly Avalonia.Threading.DispatcherTimer _relayoutTimer =
            new() { Interval = TimeSpan.FromMilliseconds(200) };
        private const double CardW = 150, CardH = 204;

        private string _excelFilePath = "";
        public string ExcelFilePath
        {
            get => _excelFilePath;
            set => _excelFilePath = (value ?? "").Trim();
        }

        // ── Constructor ───────────────────────────────────────────────────────
        public SeatingWindow(List<WebUntisLesson> allLessons, List<StudentInfo> students,
                             WebUntisService service,
                             string globalPhotoFolder = "",
                             string dataDir = "",
                             Func<string>? excelPathMask = null,
                             Func<IReadOnlyList<string>>? plusReasonOptions = null,
                             Func<IReadOnlyList<string>>? minusReasonOptions = null,
                             Func<bool>? weightedDice = null)
        {
            InitializeComponent();
            _excelPathMask = excelPathMask;
            _plusReasonOptions = plusReasonOptions;
            _weightedDice = weightedDice;
            _minusReasonOptions = minusReasonOptions;
            _lesson = allLessons.First();
            _students = students;
            _service = service;
            _globalPhotoFolder = globalPhotoFolder;
            _dataDir = string.IsNullOrWhiteSpace(dataDir)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                               "Tockpit")
                : dataDir;

            var day = _lesson.ParsedDate.DayOfWeek.ToString();
            _className = _lesson.Classes.FirstOrDefault()?.Name ?? "Klasse";
            var classes = string.Join("-", _lesson.Classes.Select(c => c.Name));
            var subj = string.Join("-", _lesson.Subjects.Select(s => s.Name));
            _lessonKey = SanitizeFileName($"{day}_{_lesson.StartTime}_{classes}_{subj}");
            _dateStr = _lesson.ParsedDate.ToString("yyyy-MM-dd");

            var lastLesson = allLessons.Last();
            _titleBase = $"{subj}  {classes}  –  {day}";
            _windowTitleBase = $"Sitzplan — {subj} {classes}";
            UpdateTitleCount();
            DateLabel.Text = $"{_lesson.ParsedDate:dd.MM.yyyy}  " +
                               $"{_lesson.ParsedStart:hh\\:mm}–{lastLesson.ParsedEnd:hh\\:mm}" +
                               (allLessons.Count > 1 ? $"  ({allLessons.Count}×)" : "");

            // SeatingDir MUSS vor Load* existieren
            Directory.CreateDirectory(SeatingDir);

            foreach (var s in _students) _scores[s.Id] = 0;

            ExcelFilePath = File.Exists(ExcelPathFile)
                ? File.ReadAllText(ExcelPathFile).Trim()
                : "";

            if (!string.IsNullOrEmpty(globalPhotoFolder))
                PhotoFolderBox.Text = globalPhotoFolder;

            LoadPositions();
            LoadDisabled();
            LoadView();
            LoadScoresFromExcel();
            LoadCumulativeScoresFromExcel();
            LoadNoteFromExcel();
            LoadZoom();
            BuildCards();

            ThemeManager.ThemeChanged += OnThemeChanged;
            Closed += (_, _) => ThemeManager.ThemeChanged -= OnThemeChanged;
            // Automatisch anordnen: bei Größenänderung neu verteilen (entprellt)
            _relayoutTimer.Tick += (_, _) => { _relayoutTimer.Stop(); BuildCards(); LoadPhotosFromFolder(); };
            CanvasScroll.SizeChanged += (_, _) => { if (_view.AutoArrange) { _relayoutTimer.Stop(); _relayoutTimer.Start(); } };

            // Handy-Zugriff: dieser Sitzplan ist der aktuelle; Laptop bleibt wach, solange er offen ist
            Opened += (_, _) => { MobileServer.Current = this; StartKeepAwake(); };
            Closed += (_, _) =>
            {
                if (MobileServer.Current == this) MobileServer.Current = null;
                StopKeepAwake();
            };

            Opened += async (_, _) =>
            {
                await CheckExcelFileAsync();
                LoadPhotosFromFolder();
                await FetchMissingPhotosAsync();
            };

            // ⌘F (Mac) bzw. Strg+F (Windows/Linux): Fokus ins Suchfeld
            AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Key == Key.F && (e.KeyModifiers.HasFlag(KeyModifiers.Meta) || e.KeyModifiers.HasFlag(KeyModifiers.Control)))
                {
                    SearchBox.Focus();
                    SearchBox.SelectAll();
                    e.Handled = true;
                }
            }, RoutingStrategies.Tunnel);
        }

        private void OnThemeChanged()
        {
            BuildCards();
            LoadPhotosFromFolder();
        }

        // ── Disabled persistence ──────────────────────────────────────────────
        private void LoadDisabled()
        {
            try
            {
                if (!File.Exists(DisabledFile)) return;
                var json = File.ReadAllText(DisabledFile);
                var ids = JsonConvert.DeserializeObject<List<int>>(json);
                _disabledStudents = ids != null ? new HashSet<int>(ids) : new();
            }
            catch { _disabledStudents = new(); }
        }

        private void SaveDisabled()
        {
            try
            {
                Directory.CreateDirectory(SeatingDir);
                File.WriteAllText(DisabledFile,
                    JsonConvert.SerializeObject(_disabledStudents.ToList()));
            }
            catch { }
        }

        private void LoadView()
        {
            try
            {
                if (File.Exists(ViewFile))
                    _view = JsonConvert.DeserializeObject<ViewOptions>(File.ReadAllText(ViewFile)) ?? new();
            }
            catch { _view = new(); }
            _loadingView = true;
            AutoArrangeCheck.IsChecked = _view.AutoArrange;
            HideAbsentCheck.IsChecked = _view.HideAbsent;
            HideAbsentCheck.IsEnabled = _view.AutoArrange;
            UpdateNameOrderButton();
            _loadingView = false;
        }

        private void SaveView()
        {
            try { File.WriteAllText(ViewFile, JsonConvert.SerializeObject(_view)); } catch { }
        }

        private void ViewOption_Changed(object? sender, RoutedEventArgs e)
        {
            if (_loadingView) return;
            _view.AutoArrange = AutoArrangeCheck.IsChecked == true;
            _view.HideAbsent = HideAbsentCheck.IsChecked == true;
            // Ausblenden nur beim automatischen Anordnen – im fixen Sitzplan entstünden Lücken
            HideAbsentCheck.IsEnabled = _view.AutoArrange;
            SaveView();
            BuildCards();
            LoadPhotosFromFolder();
        }

        private void UpdateNameOrderButton() =>
            NameOrderBtn.Content = _view.FirstNameFirst ? "Vor-/Nachname" : "Nach-/Vorname";

        private void NameOrderBtn_Click(object? sender, RoutedEventArgs e)
        {
            _view.FirstNameFirst = !_view.FirstNameFirst;
            UpdateNameOrderButton();
            SaveView();
            BuildCards();
            LoadPhotosFromFolder();
        }

        // ── Handy-Zugriff (siehe MobileServer) ────────────────────────────────
        public object GetMobileState() => new
        {
            open = true,
            title = TitleLabel.Text ?? "",
            date = DateLabel.Text ?? "",
            plusReasons = _plusReasonOptions?.Invoke() ?? Array.Empty<string>(),
            minusReasons = _minusReasonOptions?.Invoke() ?? Array.Empty<string>(),
            weightedDice = _weightedDice?.Invoke() == true,
            students = _students.Where(st => !_disabledStudents.Contains(st.Id)).Select(st => new
            {
                id = st.Id,
                first = st.FirstName,
                last = st.LastName,
                absent = st.IsAbsent,
                rated = _rated.Contains(st.Id),
                score = _scores.GetValueOrDefault(st.Id),
                reasons = _reasons.GetValueOrDefault(st.Id)?.ToList() ?? new List<string>(),
                canPlus = CanAdd(st.Id, +1),
                canMinus = CanAdd(st.Id, -1),
                count = TotalsFor(st.Id).Count,
                total = TotalsFor(st.Id).Total,
                photo = _photoFiles.ContainsKey(st.Id),
                photoPos = MobilePhotoPos(st.Id),
                photoFit = _photoFit.Contains(st.Id),
            }).ToList(),
        };

        public string? GetMobilePhotoPath(int studentId) =>
            !_disabledStudents.Contains(studentId) && _photoFiles.TryGetValue(studentId, out var f) ? f : null;

        // Bildausschnitt wie am Laptop als CSS object-position (Handy-Foto hat dasselbe Seitenverhältnis)
        private string MobilePhotoPos(int id)
        {
            if (!_photoImages.TryGetValue(id, out var img) || img.Source is not Bitmap bmp) return "50% 20%";
            var pct = Math.Round(PhotoOffset(id, bmp) * 100);
            return IsLandscape(bmp) ? $"{pct}% 50%" : $"50% {pct}%";
        }

        public object MobileRate(int studentId, int delta, string reason)
        {
            var st = _students.FirstOrDefault(x => x.Id == studentId);
            if (st == null || st.IsAbsent || _disabledStudents.Contains(studentId)) return GetMobileState();
            if (delta == 0) ResetToday(studentId, neutral: true, reason);   // Tippen auf die Tageszahl → "Neutrale Mitarbeit"
            else if (delta is 1 or -1)
                AddScore(studentId, delta, string.IsNullOrWhiteSpace(reason) ? "(ohne Grund)" : reason);
            return GetMobileState();
        }

        // macOS: Ruhezustand verhindern, solange der Sitzplan offen ist (-w: endet spätestens mit Tockpit)
        private System.Diagnostics.Process? _caffeinate;
        private void StartKeepAwake()
        {
            if (!OperatingSystem.IsMacOS()) return;
            try
            {
                _caffeinate = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    "/usr/bin/caffeinate", $"-i -w {Environment.ProcessId}") { UseShellExecute = false, CreateNoWindow = true });
            }
            catch { }
        }
        private void StopKeepAwake()
        {
            try { if (_caffeinate is { HasExited: false }) _caffeinate.Kill(); } catch { }
            _caffeinate = null;
        }

        private async void MobileQrBtn_Click(object? sender, RoutedEventArgs e)
        {
            if (!MobileServer.IsRunning)
            {
                await DialogHelper.ShowMessageAsync(this, MobileServer.Error != null
                    ? $"Der Webserver für das Handy konnte nicht starten (Port {MobileServer.Port}):\n{MobileServer.Error}"
                    : "Der Handy-Zugriff ist ausgeschaltet.\n⚙ Einstellungen → Misc → Handy-Zugriff", "Handy-Zugriff");
                return;
            }
            await MobileServer.EnsureCertificateCurrentAsync();   // IP geändert → https-Zertifikat neu ausstellen
            var codes = new List<(string, string)>();
            if (MobileServer.LocalIPv4() is { } ip) codes.Add(("Über die IP-Adresse", MobileServer.UrlFor(ip)));
            if (MobileServer.BonjourName() is { } name)
                codes.Add(("Über den Mac-Namen (bleibt gleich, wenn sich die IP ändert)", MobileServer.UrlFor(name)));
            if (codes.Count == 0)
            {
                await DialogHelper.ShowMessageAsync(this, "Keine Netzwerkverbindung gefunden.", "Handy-Zugriff");
                return;
            }
            await DialogHelper.ShowQrAsync(this, "Handy verbinden",
                "Mit der Handy-Kamera scannen (Handy im selben WLAN). Funktionieren beide, ist der Mac-Name besser fürs App-Icon.",
                codes,
                (MobileServer.HttpsActive ? "🔒 Verschlüsselt (https). " : "Unverschlüsselt (http). ") +
                "Die Seite zeigt immer den gerade offenen Sitzplan. Als App: in Safari Teilen → „Zum Home-Bildschirm“.");
        }

        // ── Excel-Pfad: von MainWindow-Kontextmenü setzen ─────────────────────
        public void SetExcelPathFromContextMenu(string newPath)
        {
            ExcelFilePath = newPath;
            try { File.WriteAllText(ExcelPathFile, newPath); } catch { }
            LoadNoteFromExcel();
        }

        // ── Kein Pfad: Warnung ────────────────────────────────────────────────
        // ── Schließen ─────────────────────────────────────────────────────────
        // Avalonia kennt keinen blockierenden MessageBox/Dialog-Aufruf innerhalb eines
        // synchronen Closing-Handlers wie WPF - daher hier immer erst abbrechen (e.Cancel),
        // async nachfragen/speichern, und danach per _forceClose wirklich schließen.
        private async void Window_Closing(object? sender, WindowClosingEventArgs e)
        {
            if (_forceClose) return;
            e.Cancel = true;

            if (string.IsNullOrEmpty(ExcelFilePath))
            {
                var closeAnyway = await DialogHelper.ShowConfirmAsync(this,
                    "Es wurde kein Excel-Pfad gesetzt.\n" +
                    "Die Bewertungen dieser Stunde werden NICHT gespeichert.\n\n" +
                    "Fenster trotzdem schließen?",
                    "Kein Excel-Pfad – Daten gehen verloren", DialogIcon.Warning);
                if (!closeAnyway) return;
                if (!_view.AutoArrange) SavePositions();
                _forceClose = true;
                Close();
                return;
            }
            var excelOpen = ExcelFileGuard.IsOpen(ExcelFilePath);
            if (excelOpen && !await DialogHelper.ShowOkCancelAsync(this,
                    $"Die Excel-Datei ist geöffnet:\n{ExcelFilePath}\n\n" +
                    "Die Änderungen können nicht gespeichert werden.\n\n" +
                    "OK = Änderungen verwerfen und schließen\nAbbrechen = Fenster bleibt offen",
                    "Excel ist geöffnet"))
                return;
            if (!_view.AutoArrange) SavePositions();
            try { File.WriteAllText(ExcelPathFile, ExcelFilePath); } catch { }
            if (!excelOpen) await SaveXlsxAsync(silent: true, refreshUi: false);
            _forceClose = true;
            Close();
        }

        // Klick auf die Statuszeile: Kontextmenü mit "Fotoordner öffnen"
        private void StatusLabel_PointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            var item = new MenuItem { Header = "📂 Fotoordner öffnen" };
            item.Click += (_, _) => OpenPhotoFolder();
            var fitAll = new MenuItem { Header = "🖼 Alle Fotos – ganzes Foto zeigen" };
            fitAll.Click += (_, _) => SetPhotoFitAll(true);
            var fillAll = new MenuItem { Header = "↔ Alle Fotos – an Breite einpassen" };
            fillAll.Click += (_, _) => SetPhotoFitAll(false);
            var menu = new ContextMenu();
            menu.Items.Add(item);
            menu.Items.Add(new Separator());
            menu.Items.Add(fitAll);
            menu.Items.Add(fillAll);
            menu.Open(StatusLabel);
            e.Handled = true;
        }

        private void OpenPhotoFolder()
        {
            var folder = (PhotoFolderBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(folder)) folder = _globalPhotoFolder;
            if (string.IsNullOrEmpty(folder)) { StatusLabel.Text = "⚠ Kein Foto-Ordner"; return; }
            var classDir = Path.Combine(folder, _className);
            try { Directory.CreateDirectory(classDir); } catch { }
            DialogHelper.OpenPath(Directory.Exists(classDir) ? classDir : folder);
        }

        // ── Photo loading ─────────────────────────────────────────────────────
        private void LoadPhotosFromFolder()
        {
            _photoLog.Clear();
            _photoFiles.Clear();
            var folder = (PhotoFolderBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(folder)) folder = _globalPhotoFolder;

            if (string.IsNullOrEmpty(folder))
            {
                Log("ℹ Kein Foto-Ordner gesetzt.");
                StatusLabel.Text = "⚠ Kein Foto-Ordner";
                return;
            }
            try { Directory.CreateDirectory(folder); }
            catch (Exception ex) { Log($"❌ Ordner-Fehler: {ex.Message}"); StatusLabel.Text = "❌ Ordner-Fehler"; return; }

            var classDir = Path.Combine(folder, _className);
            Log($"📂 Basis:  {folder}");
            Log($"📂 Klasse: {classDir}");
            if (!Directory.Exists(classDir)) { Directory.CreateDirectory(classDir); Log("✅ Klassen-Ordner angelegt."); }

            var existingFiles = Directory.GetFiles(classDir, "*.jpg")
                .Concat(Directory.GetFiles(classDir, "*.jpeg"))
                .Concat(Directory.GetFiles(classDir, "*.png")).ToList();
            Log($"📷 {existingFiles.Count} Dateien gefunden");

            int loaded = 0, placeholders = 0, errors = 0;
            foreach (var student in _students)
            {
                var expectedFileName = PhotoFileName(student);
                var expectedBase = Path.GetFileNameWithoutExtension(expectedFileName);
                var match = FindPhotoFile(existingFiles, student);

                if (match == null)
                {
                    var ph = Path.Combine(classDir, expectedFileName);
                    int n = 2;
                    while (File.Exists(ph) && new FileInfo(ph).Length > 0)
                        ph = Path.Combine(classDir, $"{expectedBase}.{n++}.jpg");
                    try { File.WriteAllBytes(ph, Array.Empty<byte>()); placeholders++; }
                    catch (Exception ex) { Log($"❌ Platzhalter: {ex.Message}"); errors++; }
                    continue;
                }

                if (new FileInfo(match).Length == 0) continue;
                try
                {
                    var bmp = LoadBitmap(match);
                    if (bmp == null) { errors++; continue; }
                    _photoFiles[student.Id] = match;
                    if (_photoImages.TryGetValue(student.Id, out var imgEl))
                    {
                        imgEl.Source = bmp;
                        LayoutPhoto(student.Id, imgEl, bmp);
                        if (_initialsLabels.TryGetValue(student.Id, out var tb))
                            tb.IsVisible = false;
                    }
                    loaded++;
                }
                catch (Exception ex) { Log($"❌ {student.FullName}: {ex.Message}"); errors++; }
            }

            StatusLabel.Text = $"✅ {loaded} Fotos"
                + (placeholders > 0 ? $"  · {placeholders} Platzhalter" : "")
                + (errors > 0 ? $"  · {errors} Fehler" : "");
        }


        // ── Bildausschnitt der Fotos (Shift+Mausrad) ─────────────────────────
        private Dictionary<int, double>? _photoOffsetsCache;
        private string PhotoOffsetsFile => Path.Combine(SeatingDir, "photo_offsets.json");   // je Schüler, für alle Stunden

        private Dictionary<int, double> _photoOffsets
        {
            get
            {
                if (_photoOffsetsCache != null) return _photoOffsetsCache;
                try
                {
                    if (File.Exists(PhotoOffsetsFile))
                        _photoOffsetsCache = JsonConvert.DeserializeObject<Dictionary<int, double>>(File.ReadAllText(PhotoOffsetsFile));
                }
                catch { /* dann Standard */ }
                return _photoOffsetsCache ??= new Dictionary<int, double>();
            }
        }

        // ── Persönliche Notizen je Schüler (z. B. Allergien) ─────────────────
        // Eine Datei für alle Klassen/Fächer: Seating/student_notes.json, Schlüssel = WebUntis-Schüler-Id.
        // Gesundheitsdaten → nur lokal im Datenordner, nur für den eigenen Benutzer lesbar.
        private sealed class StudentNote { public string Name { get; set; } = ""; public string Note { get; set; } = ""; }
        private Dictionary<int, StudentNote>? _studentNotesCache;
        private readonly Dictionary<int, AvBorder> _noteIcons = new();
        private string StudentNotesFile => Path.Combine(SeatingDir, "student_notes.json");

        private Dictionary<int, StudentNote> _studentNotes
        {
            get
            {
                if (_studentNotesCache != null) return _studentNotesCache;
                try
                {
                    if (File.Exists(StudentNotesFile))
                        _studentNotesCache = JsonConvert.DeserializeObject<Dictionary<int, StudentNote>>(File.ReadAllText(StudentNotesFile));
                }
                catch { /* dann leer */ }
                return _studentNotesCache ??= new Dictionary<int, StudentNote>();
            }
        }

        private string StudentNoteText(int id) => _studentNotes.TryGetValue(id, out var n) ? n.Note : "";

        private bool SaveStudentNotes()
        {
            try
            {
                Directory.CreateDirectory(SeatingDir);
                File.WriteAllText(StudentNotesFile, JsonConvert.SerializeObject(_studentNotes, Formatting.Indented));
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(StudentNotesFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                return true;
            }
            catch { return false; }
        }

        private async Task EditStudentNoteAsync(StudentInfo student)
        {
            var name = $"{student.FirstName} {student.LastName}";
            var text = await DialogHelper.ShowMultilineInputAsync(this,
                $"Notiz zu {name} (z. B. Allergien) – gilt in allen Klassen und Fächern, nur lokal gespeichert:",
                "Notiz zum Schüler", StudentNoteText(student.Id));
            if (text == null) return;
            text = text.Trim();
            if (text == StudentNoteText(student.Id)) return;
            if (text.Length == 0) _studentNotes.Remove(student.Id);
            else _studentNotes[student.Id] = new StudentNote { Name = $"{student.LastName} {student.FirstName}", Note = text };
            if (!SaveStudentNotes())
                await DialogHelper.ShowErrorAsync(this, $"Notiz konnte nicht gespeichert werden:\n{StudentNotesFile}");
            UpdateNoteIcon(student.Id);
        }

        // Notizzettel links oben im Foto: sichtbar, wenn es eine Notiz gibt; sonst nur schwach beim Überfahren des Fotos
        private AvBorder CreateNoteIcon(StudentInfo student, AvBorder photoBorder)
        {
            var paper = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M1,0 L11,0 L15,4 L15,15 Q15,16 14,16 L1,16 Q0,16 0,15 L0,1 Q0,0 1,0 Z"),
                Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0xE0, 0x66)),
                Stroke = new SolidColorBrush(Color.FromRgb(0xC9, 0x9A, 0x06)), StrokeThickness = 0.8,
            };
            var fold = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M11,0 L11,4 L15,4 Z"),
                Fill = new SolidColorBrush(Color.FromRgb(0xE8, 0xB8, 0x2E)),
            };
            var lines = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M3,6.5 L12,6.5 M3,9.5 L12,9.5 M3,12.5 L9,12.5"),
                Stroke = new SolidColorBrush(Color.FromRgb(0x8A, 0x6D, 0x10)), StrokeThickness = 1,
            };
            var canvas = new Canvas { Width = 16, Height = 16 };
            canvas.Children.Add(paper); canvas.Children.Add(fold); canvas.Children.Add(lines);
            var icon = new AvBorder
            {
                Width = 20, Height = 20, Margin = new Thickness(3),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Background = Brushes.Transparent,
                Cursor = new Cursor(StandardCursorType.Hand),
                Child = new Viewbox { Width = 17, Height = 17, Child = canvas },
            };
            // Klick öffnet den Editor (Ereignis abfangen, sonst startet das Verschieben der Karte)
            icon.PointerPressed += (_, e) => e.Handled = true;
            icon.PointerReleased += async (_, e) =>
            {
                if (e.InitialPressMouseButton != MouseButton.Left) return;
                e.Handled = true;
                await EditStudentNoteAsync(student);
            };
            photoBorder.PointerEntered += (_, _) => { if (StudentNoteText(student.Id) == "") icon.Opacity = 0.45; };
            photoBorder.PointerExited += (_, _) => { if (StudentNoteText(student.Id) == "") icon.Opacity = 0; };
            _noteIcons[student.Id] = icon;
            UpdateNoteIcon(student.Id);
            return icon;
        }

        private void UpdateNoteIcon(int id)
        {
            if (!_noteIcons.TryGetValue(id, out var icon)) return;
            var note = StudentNoteText(id);
            icon.Opacity = note == "" ? (icon.IsPointerOver ? 0.45 : 0) : 1;
            ToolTip.SetTip(icon, note == "" ? "Notiz anlegen (z. B. Allergien)" : note);
        }

        private static bool IsLandscape(Bitmap bmp) => bmp.Size.Width / Math.Max(1, bmp.Size.Height) >= PhotoBoxW / PhotoBoxH;

        /// <summary>0 = oberer (bzw. linker) Bildrand sichtbar, 1 = unterer (bzw. rechter).
        /// Ohne gespeicherten Wert: Hochformat leicht nach unten versetzt, Querformat mittig.</summary>
        private double PhotoOffset(int id, Bitmap bmp)
        {
            if (_photoOffsets.TryGetValue(id, out var v)) return v;
            if (IsLandscape(bmp)) return 0.5;
            double overflow = PhotoBoxW * bmp.Size.Height / Math.Max(1, bmp.Size.Width) - PhotoBoxH;
            return overflow <= 0 ? 0 : Math.Min(1, DefaultPhotoTopCrop / overflow);
        }

        // ── Ganzes Foto zeigen (einpassen statt zuschneiden), je Schüler ────
        private HashSet<int>? _photoFitCache;
        private string PhotoFitFile => Path.Combine(SeatingDir, "photo_fit.json");

        private HashSet<int> _photoFit
        {
            get
            {
                if (_photoFitCache != null) return _photoFitCache;
                try
                {
                    if (File.Exists(PhotoFitFile))
                        _photoFitCache = JsonConvert.DeserializeObject<HashSet<int>>(File.ReadAllText(PhotoFitFile));
                }
                catch { /* dann leer */ }
                return _photoFitCache ??= new HashSet<int>();
            }
        }

        private void TogglePhotoFit(int id)
        {
            if (!_photoFit.Remove(id)) _photoFit.Add(id);
            SavePhotoFit();
            RelayoutPhoto(id);
        }

        // Setzt die Einstellung für alle Schüler dieser Stunde; einzelne lassen sich danach wieder umschalten.
        private void SetPhotoFitAll(bool fit)
        {
            foreach (var st in _students)
            {
                if (fit) _photoFit.Add(st.Id); else _photoFit.Remove(st.Id);
                RelayoutPhoto(st.Id);
            }
            SavePhotoFit();
        }

        private void RelayoutPhoto(int id)
        {
            if (_photoImages.TryGetValue(id, out var img) && img.Source is Bitmap bmp)
                LayoutPhoto(id, img, bmp);
        }

        private void SavePhotoFit()
        {
            try { Directory.CreateDirectory(SeatingDir); File.WriteAllText(PhotoFitFile, JsonConvert.SerializeObject(_photoFit.OrderBy(i => i))); }
            catch { /* nur Komfort */ }
        }

        private void SavePhotoOffsets()
        {
            try { Directory.CreateDirectory(SeatingDir); File.WriteAllText(PhotoOffsetsFile, JsonConvert.SerializeObject(_photoOffsets)); }
            catch { /* nur Komfort */ }
        }

        // Querformat: Höhe füllen, seitlich zuschneiden; Hochformat: Breite füllen, oben/unten zuschneiden.
        private void LayoutPhoto(int id, AvImage img, Bitmap bmp)
        {
            double ratio = bmp.Size.Width / Math.Max(1, bmp.Size.Height);
            double off = PhotoOffset(id, bmp);
            img.VerticalAlignment = VerticalAlignment.Top;
            if (_photoFit.Contains(id))
            {
                // ganzes Foto, mittig – freie Fläche bleibt grau (Hintergrund der Fotobox)
                double scale = Math.Min(PhotoBoxW / Math.Max(1, bmp.Size.Width), PhotoBoxH / Math.Max(1, bmp.Size.Height));
                img.Width = bmp.Size.Width * scale;
                img.Height = bmp.Size.Height * scale;
                img.HorizontalAlignment = HorizontalAlignment.Center;
                img.VerticalAlignment = VerticalAlignment.Center;
                img.Margin = new Thickness(0);
            }
            else if (IsLandscape(bmp))
            {
                img.Height = PhotoBoxH;
                img.Width = PhotoBoxH * ratio;
                img.HorizontalAlignment = HorizontalAlignment.Left;
                img.Margin = new Thickness(-(img.Width - PhotoBoxW) * off, 0, 0, 0);
            }
            else
            {
                img.Width = PhotoBoxW;
                img.Height = PhotoBoxW / ratio;
                img.HorizontalAlignment = HorizontalAlignment.Center;
                img.Margin = new Thickness(0, -Math.Max(0, img.Height - PhotoBoxH) * off, 0, 0);
            }
        }

        private static Bitmap? LoadBitmap(string path)
        {
            try
            {
                using var ms = new MemoryStream(File.ReadAllBytes(path));
                return Bitmap.DecodeToWidth(ms, 140);
            }
            catch { return null; }
        }

        private void Log(string msg) => _photoLog.Add(msg);

        // Schüler ohne WebUntis-Foto (weißer Avatar) – pro Programmlauf nur einmal nachfragen.
        private static readonly HashSet<int> _noWebUntisPhoto = new();

        // Fehlende Fotos (keine Datei oder nur leerer Platzhalter) beim Öffnen automatisch von
        // WebUntis holen und in den Klassen-Fotoordner legen. Vorhandene Fotos bleiben unberührt.
        private async Task FetchMissingPhotosAsync()
        {
            var folder = (PhotoFolderBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(folder)) folder = _globalPhotoFolder;
            if (string.IsNullOrEmpty(folder)) return;
            var classDir = Path.Combine(folder, _className);

            var missing = _students.Where(s =>
            {
                if (_noWebUntisPhoto.Contains(s.Id)) return false;
                var dest = Path.Combine(classDir, PhotoFileName(s));
                return !File.Exists(dest) || new FileInfo(dest).Length <= 100;
            }).ToList();
            if (missing.Count == 0) return;

            try { Directory.CreateDirectory(classDir); }
            catch { return; }

            StatusLabel.Text = $"⏳ Hole {missing.Count} Fotos von WebUntis...";
            _photoLog.Add($"=== WebUntis-Download: {DateTime.Now:HH:mm:ss} ===");

            int ok = 0, fail = 0;
            var sem = new SemaphoreSlim(4);
            var lck = new object();

            await Task.WhenAll(missing.Select(async student =>
            {
                await sem.WaitAsync();
                try
                {
                    var fileName = PhotoFileName(student);
                    var (bmp, rawBytes, detail) = await _service.GetStudentPhotoDetailedAsync(student.Id);
                    if (bmp == null || rawBytes == null)
                    {
                        Log($"   ⚠ {fileName}: {detail}");
                        lock (lck) { fail++; _noWebUntisPhoto.Add(student.Id); }
                        return;
                    }
                    File.WriteAllBytes(Path.Combine(classDir, fileName), rawBytes);
                    Log($"   ✅ {fileName}  ({detail})");
                    lock (lck) ok++;
                }
                catch (Exception ex) { Log($"❌ {student.FullName}: {ex.Message}"); lock (lck) fail++; }
                finally { sem.Release(); }
            }));

            LoadPhotosFromFolder();
            if (fail > 0) StatusLabel.Text += $"  · {fail} ohne WebUntis-Foto";
        }

        // ── Notiz zur Klasse (Blatt "Notizen" der Excel-Datei, Zelle A2) ───────
        // Die Excel-Datei gehört zu Klasse + Fach → die Notiz ist in jeder Stunde dieser Klasse zu sehen.
        private const string NoteSheet = "Notizen";
        private string _savedNote = "";
        private bool _noteSaving;

        private void LoadNoteFromExcel()
        {
            _savedNote = "";
            var path = ExcelFilePath;
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                try
                {
                    ExcelPackage.LicenseContext = LicenseContext.NonCommercial;
                    using var pkg = new ExcelPackage(new FileInfo(path));
                    var ws = pkg.Workbook.Worksheets.FirstOrDefault(s =>
                        string.Equals(s.Name, NoteSheet, StringComparison.OrdinalIgnoreCase));
                    _savedNote = ws?.Cells[2, 1].Value?.ToString()?.Trim() ?? "";
                }
                catch { }
            }
            NoteBox.Text = _savedNote;
        }

        /// <summary>Schreibt die Notiz ins Blatt "Notizen" (legt es nur an, wenn es etwas zu schreiben gibt).</summary>
        private string WriteNote(ExcelPackage pkg)
        {
            var text = (NoteBox.Text ?? "").Trim();
            var ws = pkg.Workbook.Worksheets.FirstOrDefault(s =>
                string.Equals(s.Name, NoteSheet, StringComparison.OrdinalIgnoreCase));
            if (ws == null)
            {
                if (text.Length == 0) return text;
                ws = pkg.Workbook.Worksheets.Add(NoteSheet);
                ws.Cells[1, 1].Value = "Notiz zur Klasse (wird in Tockpit oben im Sitzplan angezeigt)";
                ws.Cells[1, 1].Style.Font.Bold = true;
                ws.Column(1).Width = 100;
                ws.Cells[2, 1].Style.WrapText = true;
            }
            ws.Cells[2, 1].Value = text.Length == 0 ? null : text;
            return text;
        }

        private async Task SaveNoteAsync()
        {
            var text = (NoteBox.Text ?? "").Trim();
            if (text == _savedNote || _noteSaving) return;   // Enter und LostFocus lösen beide aus
            if (string.IsNullOrEmpty(ExcelFilePath))
            { StatusLabel.Text = "⚠ Notiz nicht gespeichert – kein Excel-Pfad"; return; }
            if (ExcelFileGuard.IsOpen(ExcelFilePath))
            { StatusLabel.Text = "⚠ Notiz nicht gespeichert – Excel-Datei ist offen"; return; }
            _noteSaving = true;
            try { await SaveXlsxAsync(silent: true, refreshUi: false); }
            finally { _noteSaving = false; }
            if (_savedNote == text) StatusLabel.Text = "📝 Notiz gespeichert";
        }

        private async void NoteBox_LostFocus(object? sender, RoutedEventArgs e) => await SaveNoteAsync();

        private async void NoteBox_KeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                // Shift+Enter: Zeilenumbruch einfügen (Enter allein beendet die Eingabe)
                e.Handled = true;
                var t = NoteBox.Text ?? "";
                int a = Math.Min(NoteBox.SelectionStart, NoteBox.SelectionEnd), b = Math.Max(NoteBox.SelectionStart, NoteBox.SelectionEnd);
                a = Math.Clamp(a, 0, t.Length); b = Math.Clamp(b, a, t.Length);
                NoteBox.Text = t[..a] + "\n" + t[b..];
                NoteBox.SelectionStart = NoteBox.SelectionEnd = NoteBox.CaretIndex = a + 1;
            }
            else if (e.Key == Key.Enter) { e.Handled = true; LeaveTextField(); await SaveNoteAsync(); }
            else if (e.Key == Key.Escape) { e.Handled = true; NoteBox.Text = _savedNote; LeaveTextField(); }
        }

        /// <summary>Fokus aus dem Eingabefeld nehmen (der Canvas selbst ist nicht fokussierbar).</summary>
        private void LeaveTextField() => TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();

        private void NoteBox_TextChanged(object? sender, TextChangedEventArgs e)
        {
            NoteBox.Classes.Set("filled", !string.IsNullOrWhiteSpace(NoteBox.Text));
            ToolTip.SetTip(NoteBox, string.IsNullOrWhiteSpace(NoteBox.Text)
                ? "Notiz zur Klasse – gilt für alle Stunden dieser Klasse, wird in der Excel-Datei (Blatt „Notizen“) gespeichert. Shift+Enter: neue Zeile, Enter: speichern, Esc: verwerfen"
                : NoteBox.Text);
        }

        // ── Score persistence ─────────────────────────────────────────────────
        private void LoadScoresFromExcel()
        {
            var path = ExcelFilePath;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            try
            {
                ExcelPackage.LicenseContext = LicenseContext.NonCommercial;
                using var pkg = new ExcelPackage(new FileInfo(path));
                var ws = pkg.Workbook.Worksheets.FirstOrDefault(s =>
                    string.Equals(s.Name, "Mitarbeit", StringComparison.OrdinalIgnoreCase));
                if (ws == null) { StatusLabel.Text = "Keine \"Mitarbeit\"-Tabelle gefunden"; return; }
                if (ws.Dimension == null) return;

                int lastCol = ws.Dimension.End.Column, lastRow = ws.Dimension.End.Row;
                int targetCol = -1;
                for (int c = 3; c <= lastCol; c++)
                    if ((ws.Cells[1, c].Value?.ToString() ?? "") == _dateStr)
                    { targetCol = c; break; }

                if (targetCol < 0) { StatusLabel.Text = "📊 Neue Stunde – Werte bei 0"; return; }

                for (int row = 2; row <= lastRow; row++)
                {
                    if (!int.TryParse(ws.Cells[row, 1].Value?.ToString(), out int sid)) continue;
                    var raw = ws.Cells[row, targetCol].Value;
                    if (raw != null && double.TryParse(raw.ToString(), out double d))
                    {
                        _scores[sid] = (int)d;
                        _rated.Add(sid);
                    }
                    var note = ws.Cells[row, targetCol].Comment?.Text;
                    if (!string.IsNullOrWhiteSpace(note))
                        _reasons[sid] = note.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                }
                StatusLabel.Text = $"📊 Werte geladen ({_dateStr})";
            }
            catch { }
        }

        // Summe über alle Datumsspalten je Schüler (für die farbliche Mitarbeit-Statusanzeige
        // auf den Karten) — bewusst selbst aufsummiert statt die "∑ Mitarbeit"-Formelzelle (Spalte C)
        // zu lesen, da EPPlus Formelzellen ohne vorheriges Calculate() als leer liefert.
        private void LoadCumulativeScoresFromExcel()
        {
            _cumulativeScores.Clear();
            _pastSum.Clear();
            _pastCount.Clear();
            var path = ExcelFilePath;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            try
            {
                ExcelPackage.LicenseContext = LicenseContext.NonCommercial;
                using var pkg = new ExcelPackage(new FileInfo(path));
                var ws = pkg.Workbook.Worksheets.FirstOrDefault(s =>
                    string.Equals(s.Name, "Mitarbeit", StringComparison.OrdinalIgnoreCase));
                if (ws?.Dimension == null) return;

                int lastCol = ws.Dimension.End.Column, lastRow = ws.Dimension.End.Row;
                for (int row = 2; row <= lastRow; row++)
                {
                    if (!int.TryParse(ws.Cells[row, 1].Value?.ToString(), out int sid)) continue;
                    int sum = 0, pastSum = 0, pastCount = 0;
                    for (int c = 4; c <= lastCol; c++)
                    {
                        var raw = ws.Cells[row, c].Value;
                        if (raw == null || !double.TryParse(raw.ToString(), out double d)) continue;
                        sum += (int)d;
                        if ((ws.Cells[1, c].Value?.ToString() ?? "") == _dateStr) continue;
                        pastSum += (int)d;
                        pastCount += RatingCount((int)d, ws.Cells[row, c].Comment?.Text?.Split('\n'));
                    }
                    _cumulativeScores[sid] = sum;
                    _pastSum[sid] = pastSum;
                    _pastCount[sid] = pastCount;
                }
            }
            catch { }
        }

        // ── Position persistence ──────────────────────────────────────────────
        private void LoadPositions()
        {
            if (!File.Exists(PositionFile)) return;
            try
            {
                var dict = JsonConvert.DeserializeObject<Dictionary<int, SerPoint>>(
                    File.ReadAllText(PositionFile));
                if (dict == null) return;
                foreach (var (id, p) in dict) _positions[id] = new Point(p.X, p.Y);
            }
            catch { }
        }

        private void SavePositions()
        {
            var dict = _positions.ToDictionary(
                kv => kv.Key,
                kv => new SerPoint { X = kv.Value.X, Y = kv.Value.Y });
            File.WriteAllText(PositionFile, JsonConvert.SerializeObject(dict));
        }

        private class SerPoint { public double X; public double Y; }

        // ── Build cards ───────────────────────────────────────────────────────
        // Automatisch anordnen: Karten (alphabetisch, Abwesende ggf. ausgeblendet) zeilenweise ab links oben,
        // so viele Spalten, wie in den sichtbaren Bereich passen. Canvas mindestens so groß wie der sichtbare Bereich.
        private Dictionary<int, Point> AutoLayout()
        {
            const double gx = 20, gy = 20;
            var visible = _students.Where(st => !(_view.HideAbsent && st.IsAbsent)).ToList();
            double w = Math.Max(CardW + 2 * gx, (CanvasScroll.Bounds.Width - 2) / _zoomLevel);
            double h = Math.Max(CardH + 2 * gy, (CanvasScroll.Bounds.Height - 2) / _zoomLevel);
            int n = Math.Max(1, visible.Count);
            int cols = Math.Clamp((int)Math.Floor((w - gx) / (CardW + gx)), 1, n);
            int rows = (int)Math.Ceiling(n / (double)cols);

            SeatingCanvas.Width = Math.Max(w, cols * CardW + (cols + 1) * gx);
            SeatingCanvas.Height = Math.Max(h, rows * CardH + (rows + 1) * gy);

            var result = new Dictionary<int, Point>();
            int i = 0;
            var sorted = _view.FirstNameFirst
                ? visible.OrderBy(x => x.FirstName).ThenBy(x => x.LastName)
                : visible.OrderBy(x => x.LastName).ThenBy(x => x.FirstName);
            foreach (var st in sorted)
            {
                int c = i % cols, r = i / cols;
                result[st.Id] = new Point(gx + c * (CardW + gx), gy + r * (CardH + gy));
                i++;
            }
            return result;
        }

        // Fixer Sitzplan: alle Karten an der gespeicherten Position, sonst im Standardraster
        private Dictionary<int, Point> FixedLayout()
        {
            SeatingCanvas.Width = 1600;
            SeatingCanvas.Height = 1800;
            int cols = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(_students.Count)));
            return _students.Select((st, i) => (st.Id, Pos: _positions.TryGetValue(st.Id, out var saved)
                    ? saved
                    : new Point(30 + (i % cols) * 170, 30 + (i / cols) * 230)))
                .ToDictionary(x => x.Id, x => x.Pos);
        }

        // Titel mit Anzahl der Anwesenden (nicht abwesend, nicht deaktiviert)
        private void UpdateTitleCount()
        {
            int present = _students.Count(st => !st.IsAbsent && !_disabledStudents.Contains(st.Id));
            TitleLabel.Text = $"{_titleBase}  ({present})";
            Title = $"{_windowTitleBase} ({present})";
        }

        private void BuildCards()
        {
            UpdateTitleCount();
            SeatingCanvas.Children.Clear();
            _scoreLabels.Clear();
            _plusBtns.Clear();
            _minusBtns.Clear();
            _countLabels.Clear();
            _totalLabels.Clear();
            _photoImages.Clear();
            _noteIcons.Clear();
            _initialsLabels.Clear();
            _selectedCards.Clear();

            ZoomHost.LayoutTransform = new ScaleTransform(_zoomLevel, _zoomLevel);
            if (ZoomLabel != null) ZoomLabel.Text = $"{(int)Math.Round(_zoomLevel * 100)} %";
            SeatingCanvas.PointerPressed -= Canvas_PointerPressed;
            SeatingCanvas.PointerPressed += Canvas_PointerPressed;
            SeatingCanvas.PointerMoved -= Canvas_PointerMoved;
            SeatingCanvas.PointerMoved += Canvas_PointerMoved;
            SeatingCanvas.PointerReleased -= Canvas_PointerReleased;
            SeatingCanvas.PointerReleased += Canvas_PointerReleased;

            var layout = _view.AutoArrange ? AutoLayout() : FixedLayout();
            DrawGrid();   // erst nach dem Festlegen der Canvas-Größe

            foreach (var student in _students)
            {
                if (!layout.TryGetValue(student.Id, out var pos)) continue;   // ausgeblendet
                var card = CreateCard(student);
                if (_view.AutoArrange) card.Cursor = new Cursor(StandardCursorType.Arrow);
                Canvas.SetLeft(card, pos.X);
                Canvas.SetTop(card, pos.Y);
                SeatingCanvas.Children.Add(card);
            }
            _baseOpacity.Clear();
            ApplySearch(scrollToFirst: false);
        }

        // ── Schülersuche ──────────────────────────────────────────────────────
        // Nicht passende Karten werden abgeblendet; Groß-/Kleinschreibung und Akzente egal
        // ("bozn" findet "Božnik"). Enter springt zum ersten Treffer, Esc leert das Feld.
        private readonly Dictionary<int, double> _baseOpacity = new();

        private void SearchBox_TextChanged(object? sender, TextChangedEventArgs e)
        {
            SearchClearBtn.IsVisible = !string.IsNullOrEmpty(SearchBox.Text);
            ApplySearch(scrollToFirst: true);
        }

        private void SearchClearBtn_Click(object? sender, RoutedEventArgs e) => SearchBox.Text = "";

        private void SearchBox_KeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { SearchBox.Text = ""; e.Handled = true; }
            else if (e.Key == Key.Enter) { ApplySearch(scrollToFirst: true); e.Handled = true; }
        }

        private void ApplySearch(bool scrollToFirst)
        {
            var query = (SearchBox.Text ?? "").Trim();
            var compare = System.Globalization.CultureInfo.InvariantCulture.CompareInfo;
            const System.Globalization.CompareOptions opts =
                System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace;
            AvBorder? firstMatch = null;

            foreach (var card in SeatingCanvas.Children.OfType<AvBorder>())
            {
                if (card.Tag is not int id) continue;
                var student = _students.FirstOrDefault(s => s.Id == id);
                if (student == null) continue;
                if (!_baseOpacity.TryGetValue(id, out var baseOpacity))
                    _baseOpacity[id] = baseOpacity = card.Opacity;

                bool match = query.Length == 0
                    || compare.IndexOf($"{student.LastName} {student.FirstName}", query, opts) >= 0
                    || compare.IndexOf($"{student.FirstName} {student.LastName}", query, opts) >= 0;
                card.Opacity = match ? baseOpacity : baseOpacity * 0.2;
                if (match && query.Length > 0) firstMatch ??= card;
            }

            if (scrollToFirst) firstMatch?.BringIntoView();
        }

        // ── Export: Schülerliste mit Anwesenheit als CSV ──────────────────────
        // Trennzeichen ";" und UTF-8 mit BOM, damit Excel (deutsch) Spalten und Umlaute richtig erkennt.
        private async void ExportCsvBtn_Click(object? sender, RoutedEventArgs e)
        {
            var path = await DialogHelper.PickSaveFileAsync(this, "Schülerliste exportieren",
                $"{SanitizeFileName(_className)}_{_dateStr}_Anwesenheit.csv", ("CSV-Datei", new[] { "*.csv" }));
            if (path == null) return;

            static string Field(string v) => v.IndexOfAny(new[] { ';', '"', '\n', '\r' }) >= 0 ? $"\"{v.Replace("\"", "\"\"")}\"" : v;
            var sorted = _view.FirstNameFirst
                ? _students.OrderBy(x => x.FirstName).ThenBy(x => x.LastName)
                : _students.OrderBy(x => x.LastName).ThenBy(x => x.FirstName);
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("Name;Anwesend");
            foreach (var st in sorted)
            {
                var name = _view.FirstNameFirst ? $"{st.FirstName} {st.LastName}" : $"{st.LastName} {st.FirstName}";
                sb.AppendLine($"{Field(name)};{(st.IsAbsent ? "0" : "1")}");
            }
            // Formel statt Wert, damit Excel mitrechnet; CSV-Formeln liest Excel in der eigenen Sprache → SUMME
            sb.AppendLine(_students.Count > 0 ? $"Summe;=SUMME(B2:B{_students.Count + 1})" : "Summe;0");
            try
            {
                await File.WriteAllTextAsync(path, sb.ToString(), new System.Text.UTF8Encoding(true));
            }
            catch (Exception ex)
            {
                await DialogHelper.ShowMessageAsync(this, $"Export fehlgeschlagen:\n{ex.Message}", "Export");
            }
        }

        // ── Intelligenter Würfel ──────────────────────────────────────────────
        // Zufällig ein anwesender Schüler nach Anzahl der Bewertungen (inkl. heute).
        // Gewichtet (Einstellung): wer die wenigsten hat, hat die größte Chance; jede Bewertung mehr halbiert sie.
        // Sonst (Standard): nur unter denen mit den wenigsten Bewertungen.
        // Der zuletzt gewürfelte kommt nicht direkt noch einmal dran (außer er ist der einzige).
        private readonly Random _dice = new();
        private int? _lastDiceId;

        private void DiceBtn_Click(object? sender, RoutedEventArgs e)
        {
            var shown = SeatingCanvas.Children.OfType<AvBorder>().Select(c => c.Tag).OfType<int>().ToHashSet();
            var candidates = _students
                .Where(s => !s.IsAbsent && !_disabledStudents.Contains(s.Id) && shown.Contains(s.Id))
                .Select(s => (Student: s, Count: TotalsFor(s.Id).Count))
                .ToList();
            if (candidates.Count == 0) return;
            if (candidates.Count > 1 && _lastDiceId is int last) candidates.RemoveAll(c => c.Student.Id == last);
            int min = candidates.Min(c => c.Count);
            if (_weightedDice?.Invoke() != true) candidates.RemoveAll(c => c.Count > min);
            var weights = candidates.Select(c => Math.Pow(0.5, c.Count - min)).ToList();
            double roll = _dice.NextDouble() * weights.Sum();
            int i = 0;
            while (i < candidates.Count - 1 && (roll -= weights[i]) >= 0) i++;
            var st = candidates[i].Student;
            _lastDiceId = st.Id;
            // Name ins Suchfeld → andere Karten werden abgeblendet, zum Treffer wird gescrollt (Esc leert)
            SearchBox.Text = _view.FirstNameFirst ? $"{st.FirstName} {st.LastName}" : $"{st.LastName} {st.FirstName}";
        }

        private AvBorder CreateCard(StudentInfo student)
        {
            SolidColorBrush R(string key) =>
                (SolidColorBrush)Application.Current!.Resources[key]!;

            int cumulative = _cumulativeScores.GetValueOrDefault(student.Id, 0);
            var card = new AvBorder
            {
                Width = 150,
                Height = 204,
                CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(TintColor(R("SW_CardBg").Color, CumulativeStatusColor(cumulative), 0.30)),
                BorderBrush = new SolidColorBrush(CumulativeStatusColor(cumulative)),
                BorderThickness = new Thickness(2.5),
                Cursor = new Cursor(StandardCursorType.SizeAll),
                Tag = student.Id,
                BoxShadow = BoxShadows.Parse("2 3 14 0 #8C000000"),
            };
            int ratings = TotalsFor(student.Id).Count;
            ToolTip.SetTip(card, $"Gesamt-Mitarbeit: {cumulative.ToString("+0;-0;0")} " +
                                 $"({ratings} {(ratings == 1 ? "Bewertung" : "Bewertungen")})");

            var outer = new Grid();
            outer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(112) });
            outer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            outer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(14) });
            outer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38) });

            // Photo
            var photoBorder = new AvBorder
            {
                Margin = new Thickness(8, 6, 8, 0),
                CornerRadius = new CornerRadius(7),
                Background = R("SW_PhotoBg"),
                ClipToBounds = true,
            };
            var photoGrid = new Grid();
            var initials = new TextBlock
            {
                Text = GetInitials(student),
                FontSize = 32,
                FontWeight = FontWeight.Bold,
                Foreground = R("SW_InitialsFg"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            _initialsLabels[student.Id] = initials;
            photoGrid.Children.Add(initials);
            var imgEl = new AvImage
            {
                Stretch = Stretch.Fill,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
            };
            _photoImages[student.Id] = imgEl;
            ToolTip.SetTip(photoBorder, "Shift + Mausrad: Bildausschnitt verschieben\n" +
                                        (OperatingSystem.IsMacOS() ? "Shift + ⌥ + Mausrad" : "Shift + Alt + Mausrad") +
                                        ": bei allen sichtbaren Fotos");
            var photoSid = student.Id;
            photoBorder.AddHandler(PointerWheelChangedEvent, (_, e) =>
            {
                if ((e.KeyModifiers & KeyModifiers.Shift) == 0 || imgEl.Source is not Bitmap) return;
                if (_photoFit.Contains(photoSid) && !e.KeyModifiers.HasFlag(KeyModifiers.Alt)) { e.Handled = true; return; }
                e.Handled = true;
                // Shift+Rad liefert je nach Plattform Delta.Y oder Delta.X
                double d = Math.Abs(e.Delta.Y) > Math.Abs(e.Delta.X) ? e.Delta.Y : e.Delta.X;
                if (d == 0) return;
                double step = -Math.Sign(d) * 0.1;
                // mit Alt/Option: alle sichtbaren Fotos relativ verschieben (ausgeblendete Schüler haben keine Karte)
                var targets = e.KeyModifiers.HasFlag(KeyModifiers.Alt)
                    ? _photoImages.ToList()
                    : new List<KeyValuePair<int, AvImage>> { new(photoSid, imgEl) };
                foreach (var (sid, img) in targets)
                {
                    if (img.Source is not Bitmap bmp) continue;
                    _photoOffsets[sid] = Math.Round(Math.Clamp(PhotoOffset(sid, bmp) + step, 0, 1), 2);
                    LayoutPhoto(sid, img, bmp);
                }
                SavePhotoOffsets();
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
            photoGrid.Children.Add(imgEl);
            photoGrid.Children.Add(CreateNoteIcon(student, photoBorder));
            photoBorder.Child = photoGrid;
            Grid.SetRow(photoBorder, 0);
            outer.Children.Add(photoBorder);

            // Name
            var nameTb = new TextBlock
            {
                Text = _view.FirstNameFirst ? $"{student.FirstName}\n{student.LastName}" : $"{student.LastName}\n{student.FirstName}",
                FontSize = 14,
                FontWeight = FontWeight.SemiBold,
                Foreground = R("SW_NameFg"),
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 1, 4, 0),
                TextWrapping = TextWrapping.NoWrap,
                IsHitTestVisible = false,
            };
            Grid.SetRow(nameTb, 1);
            outer.Children.Add(nameTb);

            // Score row
            var scoreRow = new Grid { Margin = new Thickness(6, 0, 6, 2) };
            scoreRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            scoreRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
            scoreRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            int initScore = _scores.GetValueOrDefault(student.Id, 0);
            var scoreLabel = new TextBlock
            {
                Text = initScore.ToString("+0;-0;0"),
                FontSize = 20,
                FontWeight = FontWeight.Bold,
                Foreground = ScoreColor(initScore),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            _scoreLabels[student.Id] = scoreLabel;
            // als Button, damit der Klick nicht als Karten-Drag startet
            var scoreBtn = new Button
            {
                Content = scoreLabel,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = new Cursor(StandardCursorType.Hand),
            };
            scoreBtn.Click += (_, _) => ShowTodayMenu(scoreBtn, student.Id);
            Grid.SetColumn(scoreBtn, 1);
            scoreRow.Children.Add(scoreBtn);

            var minus = MakeScoreBtn("−", student.Id, -1);
            Grid.SetColumn(minus, 0); scoreRow.Children.Add(minus);
            var plus = MakeScoreBtn("+", student.Id, +1);
            Grid.SetColumn(plus, 2); scoreRow.Children.Add(plus);

            Grid.SetRow(scoreRow, 3);
            outer.Children.Add(scoreRow);

            // links Anzahl der Bewertungen ("#5"), rechts Gesamtsumme (grün/rot) – jeweils inkl. heute
            var totalsRow = new Grid { Margin = new Thickness(6, 0, 6, 0) };
            totalsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            totalsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
            totalsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            TextBlock TotalLabel(HorizontalAlignment align) => new()
            {
                FontSize = 11,
                FontWeight = FontWeight.Bold,
                Foreground = Brushes.Gray,
                HorizontalAlignment = align,
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            var countLabel = TotalLabel(HorizontalAlignment.Left);
            var totalLabel = TotalLabel(HorizontalAlignment.Center);
            Grid.SetColumn(countLabel, 0); totalsRow.Children.Add(countLabel);
            Grid.SetColumn(totalLabel, 2); totalsRow.Children.Add(totalLabel);
            _countLabels[student.Id] = countLabel;
            _totalLabels[student.Id] = totalLabel;
            RefreshScoreLabel(student.Id);
            Grid.SetRow(totalsRow, 2);
            outer.Children.Add(totalsRow);

            card.Child = outer;

            // ── Abwesenheits-Overlay ──────────────────────────────────────────
            if (student.IsAbsent)
            {
                card.Opacity = 0.65;
                card.BorderBrush = new SolidColorBrush(Color.FromRgb(211, 47, 47));
                card.BorderThickness = new Thickness(2.5);

                var absentBadge = new AvBorder
                {
                    Width = 28,
                    Height = 28,
                    CornerRadius = new CornerRadius(14),
                    Background = new SolidColorBrush(Color.FromRgb(211, 47, 47)),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, -10, -10, 0),
                    Child = new TextBlock
                    {
                        Text = "🚫",
                        FontSize = 14,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                    IsHitTestVisible = false,
                };
                absentBadge.ZIndex = 10;
                card.Child = null;
                var w1 = new Grid();
                w1.Children.Add(outer);
                w1.Children.Add(absentBadge);
                card.Child = w1;
            }

            // ── Deaktiviert-Overlay ───────────────────────────────────────────
            if (_disabledStudents.Contains(student.Id))
            {
                card.Opacity = 0.35;
                card.BorderBrush = new SolidColorBrush(Color.FromRgb(120, 120, 120));
                card.BorderThickness = new Thickness(1.5);

                var disabledBadge = new AvBorder
                {
                    Width = 28,
                    Height = 28,
                    CornerRadius = new CornerRadius(14),
                    Background = new SolidColorBrush(Color.FromRgb(100, 100, 100)),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(-10, -10, 0, 0),
                    Child = new TextBlock
                    {
                        Text = "✖",
                        FontSize = 13,
                        Foreground = Brushes.White,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                    IsHitTestVisible = false,
                };
                disabledBadge.ZIndex = 10;
                var currentChild = card.Child;
                card.Child = null;
                var w2 = new Grid();
                if (currentChild != null) w2.Children.Add(currentChild);
                w2.Children.Add(disabledBadge);
                card.Child = w2;
            }

            // ── Rechtsklick-Kontextmenü ───────────────────────────────────────
            card.PointerReleased += (s, e) =>
            {
                if (e.InitialPressMouseButton != MouseButton.Right) return;
                if (card.Tag is not int sid) return;
                bool isDisabled = _disabledStudents.Contains(sid);

                var menu = new ContextMenu();
                var item = new MenuItem
                {
                    Header = isDisabled ? "✅ Schüler aktivieren" : "🚫 Schüler deaktivieren",
                };
                item.Click += (_, _) =>
                {
                    if (isDisabled) _disabledStudents.Remove(sid);
                    else _disabledStudents.Add(sid);
                    SaveDisabled();
                    BuildCards();
                    LoadPhotosFromFolder();
                };
                menu.Items.Add(item);

                var copyItem = new MenuItem { Header = "📋 Namen in die Zwischenablage" };
                copyItem.Click += async (_, _) =>
                {
                    var name = _view.FirstNameFirst ? $"{student.FirstName} {student.LastName}" : $"{student.LastName} {student.FirstName}";
                    if (Clipboard != null) await Clipboard.SetTextAsync(name);
                };
                menu.Items.Add(copyItem);

                var noteItem = new MenuItem { Header = StudentNoteText(student.Id) == "" ? "🗒 Notiz anlegen …" : "🗒 Notiz bearbeiten …" };
                noteItem.Click += async (_, _) => await EditStudentNoteAsync(student);
                menu.Items.Add(noteItem);

                var fitItem = new MenuItem
                {
                    Header = "🖼 Ganzes Foto zeigen (nicht zuschneiden)",
                    ToggleType = MenuItemToggleType.CheckBox,
                    IsChecked = _photoFit.Contains(sid),
                    IsEnabled = _photoImages.TryGetValue(sid, out var fitImg) && fitImg.Source is Bitmap,
                };
                fitItem.Click += (_, _) => TogglePhotoFit(sid);
                menu.Items.Add(fitItem);
                card.ContextMenu = menu;
                menu.Open(card);
            };

            card.PointerPressed += Card_PointerPressed;
            card.PointerReleased += Card_PointerReleased;
            card.PointerMoved += Card_PointerMoved;

            return card;
        }

        private static SolidColorBrush ScoreColor(int v) =>
            v > 0 ? new SolidColorBrush(Color.FromRgb(129, 199, 132))
          : v < 0 ? new SolidColorBrush(Color.FromRgb(239, 154, 154))
          : new SolidColorBrush(Colors.White);

        // Statusfarbe für die Gesamt-Mitarbeit (Summe über alle Stunden): neutrales Grau
        // bei 0, Verlauf Richtung Grün für positive bzw. Rot für negative Summen. Skala ±6 Punkte
        // entspricht voller Farbsättigung — bei Bedarf hier anpassen.
        private static Color CumulativeStatusColor(int sum)
        {
            const double scale = 6.0;
            double t = Math.Clamp(sum / scale, -1.0, 1.0);
            var neutral = Color.FromRgb(158, 158, 158);
            var target = t >= 0 ? Color.FromRgb(46, 125, 50) : Color.FromRgb(198, 40, 40);
            double a = Math.Abs(t);
            return Color.FromRgb(
                (byte)(neutral.R + (target.R - neutral.R) * a),
                (byte)(neutral.G + (target.G - neutral.G) * a),
                (byte)(neutral.B + (target.B - neutral.B) * a));
        }

        // Mischt die Statusfarbe mit dem (theme-abhängigen) Karten-Hintergrund, damit die
        // Ampelfarbe auch innerhalb der Karte sichtbar ist, statt nur am Rahmen.
        private static Color TintColor(Color baseColor, Color tint, double amount)
        {
            return Color.FromRgb(
                (byte)(baseColor.R + (tint.R - baseColor.R) * amount),
                (byte)(baseColor.G + (tint.G - baseColor.G) * amount),
                (byte)(baseColor.B + (tint.B - baseColor.B) * amount));
        }

        private void RefreshScoreLabel(int id)
        {
            if (!_scoreLabels.TryGetValue(id, out var tb)) return;
            int v = _scores.GetValueOrDefault(id);
            bool rated = _rated.Contains(id);
            tb.Text = rated ? v.ToString("+0;-0;0") : "–";
            tb.Foreground = rated ? ScoreColor(v) : Brushes.Gray;
            var reasons = _reasons.GetValueOrDefault(id);
            ToolTip.SetTip(tb, reasons is { Count: > 0 } ? string.Join("\n", reasons) : null);
            UpdateScoreButtons(id);
            UpdateTotals(id);
        }

        /// <summary>
        /// Anzahl der Einzelbewertungen einer Stunde: jede "+ …"/"− …"-Zeile zählt; ältere Werte ohne Gründe
        /// zählen mindestens so viele, wie der Saldo hergibt; eine neutrale Bewertung ("○ …" bzw. 0 ohne Gründe) zählt als eine.
        /// </summary>
        private static int RatingCount(int value, IEnumerable<string>? lines)
        {
            int n = lines?.Count(l => l.TrimStart() is var t && (t.StartsWith("+") || t.StartsWith("−") || t.StartsWith("-") || t.StartsWith("○"))) ?? 0;
            return Math.Max(1, Math.Max(n, Math.Abs(value)));
        }

        /// <summary>Anzahl der Bewertungen und Gesamtsumme, jeweils inkl. heute.</summary>
        private (int Count, int Total) TotalsFor(int id)
        {
            bool rated = _rated.Contains(id);
            return (_pastCount.GetValueOrDefault(id) + (rated ? RatingCount(_scores.GetValueOrDefault(id), _reasons.GetValueOrDefault(id)) : 0),
                    _pastSum.GetValueOrDefault(id) + (rated ? _scores.GetValueOrDefault(id) : 0));
        }

        private void UpdateTotals(int id)
        {
            var (count, total) = TotalsFor(id);
            if (_countLabels.TryGetValue(id, out var c))
            {
                c.Text = $"#{count}";
                ToolTip.SetTip(c, $"{count} {(count == 1 ? "Bewertung" : "Bewertungen")} insgesamt");
            }
            if (_totalLabels.TryGetValue(id, out var t))
            {
                t.Text = total.ToString("+0;−0;0");
                t.Foreground = total > 0 ? new SolidColorBrush(Color.FromRgb(46, 125, 50))
                             : total < 0 ? new SolidColorBrush(Color.FromRgb(198, 40, 40))
                             : Brushes.Gray;
                ToolTip.SetTip(t, "Gesamtsumme Mitarbeit");
            }
        }

        // Anzahl vergebener "+" bzw. "−" in dieser Stunde: aus den Gründen ("+ …"/"− …");
        // ohne Gründe (ältere Excel-Werte) liefert zumindest der Saldo eine Untergrenze.
        private int CountGiven(int id, int delta)
        {
            var prefix = delta > 0 ? "+" : "−";
            int fromReasons = _reasons.GetValueOrDefault(id)?.Count(r => r.StartsWith(prefix)) ?? 0;
            int fromScore = Math.Max(0, delta > 0 ? _scores.GetValueOrDefault(id) : -_scores.GetValueOrDefault(id));
            return Math.Max(fromReasons, fromScore);
        }

        private bool CanAdd(int id, int delta) => CountGiven(id, delta) < MaxPerDirection;

        private void UpdateScoreButtons(int id)
        {
            if (_plusBtns.TryGetValue(id, out var p)) SetLimitState(p, CanAdd(id, +1), "+");
            if (_minusBtns.TryGetValue(id, out var m)) SetLimitState(m, CanAdd(id, -1), "−");
        }

        // nicht IsEnabled=false: deaktivierte Buttons zeigen keinen Tooltip
        private static void SetLimitState(Button btn, bool enabled, string sign)
        {
            btn.Opacity = enabled ? 1.0 : 0.3;
            btn.Cursor = new Cursor(enabled ? StandardCursorType.Hand : StandardCursorType.Arrow);
            ToolTip.SetTip(btn, enabled ? null : $"Maximum erreicht: {MaxPerDirection}× „{sign}“ pro Stunde");
        }

        // Grund wird mit Vorzeichen gemerkt ("+ Gute Frage", "− Handy"), damit im Excel-Kommentar
        // erkennbar bleibt, wofür er war.
        private void AddScore(int studentId, int delta, string reason)
        {
            if (!CanAdd(studentId, delta)) return;
            // bisher nur neutral ohne Text (0, kein Kommentar) → als "○" festhalten, damit sie mitzählt
            bool neutralOnly = _rated.Contains(studentId) && _scores.GetValueOrDefault(studentId) == 0
                               && _reasons.GetValueOrDefault(studentId) is not { Count: > 0 };
            if (neutralOnly) _reasons[studentId] = new List<string> { "○" };
            _rated.Add(studentId);
            _scores[studentId] = _scores.GetValueOrDefault(studentId) + delta;
            if (!_reasons.TryGetValue(studentId, out var list))
                _reasons[studentId] = list = new List<string>();
            list.Add($"{(delta > 0 ? "+" : "−")} {reason}");
            RefreshScoreLabel(studentId);
        }

        // Klick auf die Tageszahl: nur diesen Schüler neutral (0) setzen oder seine heutige Bewertung löschen
        // Neutral optional mit eigenem Text: als "○ Text" bei den Gründen (Excel-Kommentar), zählt als eine Bewertung
        private void ResetToday(int studentId, bool neutral, string? reason = null)
        {
            _scores[studentId] = 0;
            _reasons.Remove(studentId);
            if (neutral && !string.IsNullOrWhiteSpace(reason)) _reasons[studentId] = new List<string> { $"○ {reason.Trim()}" };
            if (neutral) _rated.Add(studentId); else _rated.Remove(studentId);
            RefreshScoreLabel(studentId);
        }

        private void ShowTodayMenu(Control target, int studentId)
        {
            void Reset(bool neutral) => ResetToday(studentId, neutral);
            var neutralItem = new MenuItem { Header = "⚪ Neutrale Mitarbeit (0)" };
            neutralItem.Click += (_, _) => Reset(neutral: true);
            var neutralTextItem = new MenuItem { Header = "✏️ Neutral mit eigenem Text …" };
            neutralTextItem.Click += async (_, _) =>
            {
                var text = await DialogHelper.ShowInputAsync(this, "Text zur neutralen Mitarbeit (0):", "Neutrale Mitarbeit");
                if (!string.IsNullOrWhiteSpace(text)) ResetToday(studentId, neutral: true, text);
            };
            var deleteItem = new MenuItem { Header = "🗑 Heutige Bewertungen löschen" };
            deleteItem.Click += (_, _) => Reset(neutral: false);
            var flyout = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
            flyout.Items.Add(neutralItem);
            flyout.Items.Add(neutralTextItem);
            flyout.Items.Add(deleteItem);
            flyout.ShowAt(target);
        }

        // "+"/"−" fragen nach dem Grund: Standardtexte aus den Einstellungen + eigener Text.
        // Menü wird bei jedem Klick frisch gebaut (Einstellungen können sich geändert haben)
        // und erst danach geöffnet – Einträge erst in "Opening" zu setzen ergibt ein leeres Mini-Popup.
        private void ShowReasonMenu(Button btn, int studentId, int delta)
        {
            var options = (delta > 0 ? _plusReasonOptions : _minusReasonOptions)?.Invoke() ?? Array.Empty<string>();
            var flyout = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
            foreach (var reason in options)
            {
                var item = new MenuItem { Header = reason };
                item.Click += (_, _) => AddScore(studentId, delta, reason);
                flyout.Items.Add(item);
            }
            if (flyout.Items.Count > 0) flyout.Items.Add(new Separator());
            var custom = new MenuItem { Header = "✏️ Eigener Text …" };
            custom.Click += async (_, _) =>
            {
                var text = await DialogHelper.ShowInputAsync(this, $"Grund für {(delta > 0 ? "+1" : "−1")}:", "Eigener Grund");
                if (!string.IsNullOrWhiteSpace(text)) AddScore(studentId, delta, text.Trim());
            };
            flyout.Items.Add(custom);
            flyout.ShowAt(btn);
        }

        // Avalonias Standard-Button-Template respektiert Background/CornerRadius bereits direkt -
        // kein eigenes ControlTemplate (WPF FrameworkElementFactory-Äquivalent) nötig für den runden Look.
        private Button MakeScoreBtn(string label, int studentId, int delta)
        {
            var bgBrush = delta > 0
                ? (SolidColorBrush)Application.Current!.Resources["SW_PlusBg"]!
                : (SolidColorBrush)Application.Current!.Resources["SW_MinusBg"]!;
            var btn = new Button
            {
                Content = label,
                FontSize = 15,
                FontWeight = FontWeight.Bold,
                Foreground = Brushes.White,
                Background = bgBrush,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(7),
                Width = 34,
                Height = 34,
                Cursor = new Cursor(StandardCursorType.Hand),
            };
            btn.Click += (_, _) => { if (CanAdd(studentId, delta)) ShowReasonMenu(btn, studentId, delta); };
            (delta > 0 ? _plusBtns : _minusBtns)[studentId] = btn;
            SetLimitState(btn, CanAdd(studentId, delta), delta > 0 ? "+" : "−");
            return btn;
        }

        private static string GetInitials(StudentInfo s)
        {
            var f = s.FirstName?.Length > 0 ? s.FirstName[0].ToString() : "";
            var l = s.LastName?.Length > 0 ? s.LastName[0].ToString() : "";
            return (f + l).ToUpper();
        }

        // ── Drag ──────────────────────────────────────────────────────────────
        private void Card_PointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (sender is not AvBorder card) return;
            if (!e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) return;
            if (card.Tag is not int sid) return;
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) || e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                if (_selectedCards.Contains(sid)) _selectedCards.Remove(sid);
                else _selectedCards.Add(sid);
                HighlightSelection(); e.Handled = true; return;
            }
            if (!_selectedCards.Contains(sid))
            { _selectedCards.Clear(); _selectedCards.Add(sid); HighlightSelection(); }
            if (_view.AutoArrange) { e.Handled = true; return; }   // automatisch angeordnet: kein Verschieben
            _dragCard = card;
            _dragOffset = e.GetPosition(card);
            _groupDragStart = e.GetPosition(SeatingCanvas);
            _groupDragOrigins = _selectedCards.ToDictionary(id => id, id =>
            {
                if (_positions.TryGetValue(id, out var p)) return p;
                // Fallback: aktuelle Canvas-Position der Karte lesen
                var c = SeatingCanvas.Children.OfType<AvBorder>()
                            .FirstOrDefault(b => b.Tag is int t && t == id);
                var pos = c != null
                    ? new Point(Canvas.GetLeft(c), Canvas.GetTop(c))
                    : new Point(0, 0);
                _positions[id] = pos;   // sofort eintragen
                return pos;
            });
            _dragPointer = e.Pointer;
            e.Pointer.Capture(card);
            e.Handled = true;
        }

        private void Card_PointerMoved(object? sender, PointerEventArgs e)
        {
            if (_dragCard == null) return;
            var cur = e.GetPosition(SeatingCanvas);
            double dx = cur.X - _groupDragStart.X;
            double dy = cur.Y - _groupDragStart.Y;
            foreach (var id in _selectedCards)
            {
                if (!_groupDragOrigins.TryGetValue(id, out var origin)) continue;
                double nx = Math.Max(0, Math.Min(origin.X + dx, SeatingCanvas.Width - 155));
                double ny = Math.Max(0, Math.Min(origin.Y + dy, SeatingCanvas.Height - 220));
                _positions[id] = new Point(nx, ny);
                var cardEl = SeatingCanvas.Children.OfType<AvBorder>()
                    .FirstOrDefault(b => b.Tag is int t && t == id);
                if (cardEl != null) { Canvas.SetLeft(cardEl, nx); Canvas.SetTop(cardEl, ny); }
            }
            e.Handled = true;
        }

        private void Card_PointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            _dragPointer?.Capture(null);
            _dragPointer = null;
            _dragCard = null;
        }

        private void HighlightSelection()
        {
            SolidColorBrush R(string key) => (SolidColorBrush)Application.Current!.Resources[key]!;
            foreach (var card in SeatingCanvas.Children.OfType<AvBorder>())
            {
                if (card.Tag is not int sid) continue;
                if (_selectedCards.Contains(sid))
                { card.BorderThickness = new Thickness(2.5); card.BorderBrush = new SolidColorBrush(Color.FromRgb(79, 142, 247)); }
                else
                { card.BorderThickness = new Thickness(1.5); card.BorderBrush = R("SW_CardBorder"); }
            }
        }

        private void Canvas_PointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (e.Source is not Canvas) return;
            if (!e.GetCurrentPoint(SeatingCanvas).Properties.IsLeftButtonPressed) return;
            _isRubberBanding = true;
            _rubberStart = e.GetPosition(SeatingCanvas);
            if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift) && !e.KeyModifiers.HasFlag(KeyModifiers.Control))
            { _selectedCards.Clear(); HighlightSelection(); }
            _rubberRect = new Avalonia.Controls.Shapes.Rectangle
            {
                Stroke = new SolidColorBrush(Color.FromRgb(79, 142, 247)),
                StrokeThickness = 1.5,
                StrokeDashArray = new AvaloniaList<double> { 4, 2 },
                Fill = new SolidColorBrush(Color.FromArgb(30, 79, 142, 247)),
                IsHitTestVisible = false
            };
            Canvas.SetLeft(_rubberRect, _rubberStart.X);
            Canvas.SetTop(_rubberRect, _rubberStart.Y);
            SeatingCanvas.Children.Add(_rubberRect);
            e.Pointer.Capture(SeatingCanvas);
            e.Handled = true;
        }

        private void Canvas_PointerMoved(object? sender, PointerEventArgs e)
        {
            if (!_isRubberBanding || _rubberRect == null) return;
            var cur = e.GetPosition(SeatingCanvas);
            double x = Math.Min(cur.X, _rubberStart.X);
            double y = Math.Min(cur.Y, _rubberStart.Y);
            double w = Math.Abs(cur.X - _rubberStart.X);
            double h = Math.Abs(cur.Y - _rubberStart.Y);
            Canvas.SetLeft(_rubberRect, x); Canvas.SetTop(_rubberRect, y);
            _rubberRect.Width = w; _rubberRect.Height = h;
            e.Handled = true;
        }

        private void Canvas_PointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (!_isRubberBanding) return;
            _isRubberBanding = false;
            e.Pointer.Capture(null);
            if (_rubberRect != null)
            {
                var selRect = new Rect(Canvas.GetLeft(_rubberRect), Canvas.GetTop(_rubberRect),
                    _rubberRect.Width, _rubberRect.Height);
                SeatingCanvas.Children.Remove(_rubberRect); _rubberRect = null;
                foreach (var card in SeatingCanvas.Children.OfType<AvBorder>())
                {
                    if (card.Tag is not int sid) continue;
                    var cardRect = new Rect(Canvas.GetLeft(card), Canvas.GetTop(card),
                        card.Bounds.Width > 0 ? card.Bounds.Width : 150,
                        card.Bounds.Height > 0 ? card.Bounds.Height : 215);
                    if (selRect.Intersects(cardRect)) _selectedCards.Add(sid);
                }
                HighlightSelection();
            }
            e.Handled = true;
        }

        // ── Raster ──────────────────────────────────────────────────────────
        private void DrawGrid()
        {
            const double gridSize = 40.0;
            double cw = SeatingCanvas.Width, ch = SeatingCanvas.Height;
            var minor = new SolidColorBrush(Color.FromArgb(28, 150, 170, 210));
            var major = new SolidColorBrush(Color.FromArgb(55, 100, 130, 200));
            for (double x = 0; x <= cw; x += gridSize)
            {
                bool m = ((int)Math.Round(x) % (int)(gridSize * 5)) == 0;
                var l = new Avalonia.Controls.Shapes.Line
                {
                    StartPoint = new Point(x, 0),
                    EndPoint = new Point(x, ch),
                    Stroke = m ? major : minor,
                    StrokeThickness = m ? 1.0 : 0.5,
                    IsHitTestVisible = false
                };
                l.ZIndex = -1; SeatingCanvas.Children.Add(l);
            }
            for (double y = 0; y <= ch; y += gridSize)
            {
                bool m = ((int)Math.Round(y) % (int)(gridSize * 5)) == 0;
                var l = new Avalonia.Controls.Shapes.Line
                {
                    StartPoint = new Point(0, y),
                    EndPoint = new Point(cw, y),
                    Stroke = m ? major : minor,
                    StrokeThickness = m ? 1.0 : 0.5,
                    IsHitTestVisible = false
                };
                l.ZIndex = -1; SeatingCanvas.Children.Add(l);
            }
        }

        // ── Zoom ─────────────────────────────────────────────────────────────
        private void LoadZoom()
        {
            try
            {
                if (!File.Exists(ZoomFile)) return;
                var raw = File.ReadAllText(ZoomFile).Trim();
                if (double.TryParse(raw, System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out double z))
                    _zoomLevel = Math.Max(ZoomMin, Math.Min(ZoomMax, z));
            }
            catch { }
        }

        private void SaveZoom()
        {
            try
            {
                Directory.CreateDirectory(SeatingDir);
                File.WriteAllText(ZoomFile,
                    _zoomLevel.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            catch { }
        }

        private void ZoomInBtn_Click(object? sender, RoutedEventArgs e)
        { _zoomLevel = Math.Min(ZoomMax, Math.Round(_zoomLevel + ZoomStep, 1)); SaveZoom(); BuildCards(); LoadPhotosFromFolder(); }

        private void ZoomOutBtn_Click(object? sender, RoutedEventArgs e)
        { _zoomLevel = Math.Max(ZoomMin, Math.Round(_zoomLevel - ZoomStep, 1)); SaveZoom(); BuildCards(); LoadPhotosFromFolder(); }

        private void ZoomResetBtn_Click(object? sender, RoutedEventArgs e)
        { _zoomLevel = 1.0; SaveZoom(); BuildCards(); LoadPhotosFromFolder(); }

        // ── Toolbar ───────────────────────────────────────────────────────────
        // Reset ▾ → Kartenpositionen: alle Karten zurück ins Standardraster
        private async void ResetPositions_Click(object? sender, RoutedEventArgs e)
        {
            if (!await DialogHelper.ShowConfirmAsync(this,
                    "Alle Schülerkarten wieder im Standardraster anordnen?\nDie aktuelle Sitzordnung dieser Stunde geht verloren.",
                    "Kartenpositionen zurücksetzen")) return;
            _positions.Clear();
            try { SavePositions(); } catch { }
            BuildCards();
            LoadPhotosFromFolder();
        }

        // Reset ▾ → Heutige Bewertungen: alle Mitarbeitswerte dieser Stunde auf 0
        private async void ResetScores_Click(object? sender, RoutedEventArgs e)
        {
            if (!await DialogHelper.ShowConfirmAsync(this, "Alle heutigen Bewertungen löschen? (Excel-Zellen bleiben dann leer)", "Heutige Bewertungen zurücksetzen")) return;
            _reasons.Clear();
            _rated.Clear();
            foreach (var s in _students) { _scores[s.Id] = 0; RefreshScoreLabel(s.Id); }
        }

        private void CloseBtn_Click(object? sender, RoutedEventArgs e) => Close();

        private async void OpenFolderBtn_Click(object? sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(ExcelFilePath))
            {
                await DialogHelper.ShowMessageAsync(this, "Bitte zuerst unter ⚙ → Klasseneinstellungen einen Excel-Pfad setzen.",
                    "Kein Pfad");
                return;
            }
            var dir = Path.GetDirectoryName(ExcelFilePath);
            if (File.Exists(ExcelFilePath)) DialogHelper.RevealInFileManager(ExcelFilePath);
            else if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) DialogHelper.OpenPath(dir);
            else await DialogHelper.ShowMessageAsync(this, $"Der Ordner existiert noch nicht:\n{dir}", "Ordner fehlt");
        }

        private async void OpenExcelBtn_Click(object? sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(ExcelFilePath))
            {
                await DialogHelper.ShowMessageAsync(this, "Bitte zuerst unter ⚙ → Klasseneinstellungen einen Excel-Pfad setzen.",
                    "Kein Pfad");
                return;
            }
            // vorher speichern – außer Excel hat die Datei schon offen (dann nur nach vorne holen)
            if (!ExcelFileGuard.IsOpen(ExcelFilePath))
                await SaveXlsxAsync(silent: true);
            if (!File.Exists(ExcelFilePath)) return;   // Speichern fehlgeschlagen (Fehler wurde angezeigt)
            try
            {
                DialogHelper.OpenPath(ExcelFilePath);
            }
            catch (Exception ex)
            {
                await DialogHelper.ShowErrorAsync(this, ex.Message);
            }
        }

        // ── Excel export ──────────────────────────────────────────────────────
        private async Task SaveXlsxAsync(bool silent, bool refreshUi = true)
        {
            if (string.IsNullOrEmpty(ExcelFilePath)) return;
            if (!await ExcelFileGuard.EnsureWritableAsync(ExcelFilePath, this)) return;

            // In eine temporaere Datei schreiben — so bleibt die Originaldatei
            // unangetastet, falls beim Speichern (z.B. wegen einer von Excel
            // gesperrten Datei oder eines EPPlus-Fehlers) etwas schiefgeht.
            var tempPath = ExcelFilePath + ".tmp";
            try
            {
                ExcelPackage.LicenseContext = LicenseContext.NonCommercial;
                Directory.CreateDirectory(Path.GetDirectoryName(ExcelFilePath)!);

                ExcelPackage pkg;
                ExcelWorksheet ws;
                List<string>? originalSheetNames = null;

                if (File.Exists(ExcelFilePath))
                {
                    pkg = new ExcelPackage(new FileInfo(ExcelFilePath));
                    originalSheetNames = pkg.Workbook.Worksheets.Select(s => s.Name).ToList();
                    ws = pkg.Workbook.Worksheets.FirstOrDefault(s =>
                              string.Equals(s.Name, "Mitarbeit", StringComparison.OrdinalIgnoreCase))
                          ?? pkg.Workbook.Worksheets.Add("Mitarbeit");
                }
                else
                {
                    pkg = new ExcelPackage();
                    ws = pkg.Workbook.Worksheets.Add("Mitarbeit");
                }

                InitSheet(ws);
                EnsureStudentRows(ws);
                // Stunde in der Zukunft ohne Bewertung/Abwesenheit: keine (leere) Datumsspalte anlegen
                bool nothingToWrite = _lesson.ParsedDate.Date > DateTime.Today
                    && !_students.Any(st => _rated.Contains(st.Id) || st.IsAbsent);
                int col = nothingToWrite ? FindDateCol(ws, _dateStr) : FindOrCreateDateCol(ws, _dateStr);

                for (int row = 2; col > 0 && row <= (ws.Dimension?.End.Row ?? 1); row++)
                {
                    if (!int.TryParse(ws.Cells[row, 1].Value?.ToString(), out int sid)) continue;
                    if (_disabledStudents.Contains(sid)) continue;

                    var cell = ws.Cells[row, col];
                    cell.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;

                    var student = _students.FirstOrDefault(s => s.Id == sid);
                    if (student?.IsAbsent == true)
                    {
                        cell.Value = "X";
                        cell.Style.Font.Color.SetColor(System.Drawing.Color.FromArgb(211, 47, 47));
                        cell.Style.Font.Bold = true;
                    }
                    else if (!_rated.Contains(sid))
                    {
                        // ohne Bewertung: leere Zelle statt 0
                        cell.Value = null;
                        if (cell.Comment != null) ws.Comments.Remove(cell.Comment);
                    }
                    else if (_scores.TryGetValue(sid, out int score))
                    {
                        cell.Value = score;
                        cell.Style.Font.Color.SetColor(
                            score > 0 ? System.Drawing.Color.FromArgb(27, 94, 32) :
                            score < 0 ? System.Drawing.Color.FromArgb(183, 28, 28) :
                                        System.Drawing.Color.Black);

                        // Gründe der Bewertungen als Kommentar (Hinweis) an der Zelle
                        if (cell.Comment != null) ws.Comments.Remove(cell.Comment);
                        if (_reasons.TryGetValue(sid, out var reasons) && reasons.Count > 0)
                            ws.Comments.Add(cell, string.Join("\n", reasons), "Tockpit").AutoFit = true;
                    }
                }

                RefreshSumRow(ws);
                var noteText = WriteNote(pkg);

                if (File.Exists(tempPath)) File.Delete(tempPath);
                pkg.SaveAs(new FileInfo(tempPath));
                pkg.Dispose();

                // Sicherheitscheck: sind alle vorher vorhandenen Arbeitsblaetter
                // noch da? Falls nicht, Originaldatei NICHT ueberschreiben.
                if (originalSheetNames != null)
                {
                    List<string> missing;
                    using (var verify = new ExcelPackage(new FileInfo(tempPath)))
                    {
                        var newNames = new HashSet<string>(
                            verify.Workbook.Worksheets.Select(s => s.Name),
                            StringComparer.OrdinalIgnoreCase);
                        missing = originalSheetNames.Where(n => !newNames.Contains(n)).ToList();
                    }

                    if (missing.Count > 0)
                    {
                        File.Delete(tempPath);
                        await DialogHelper.ShowErrorAsync(this,
                            "Speichern abgebrochen: Beim Schreiben wären folgende Arbeitsblätter " +
                            $"verloren gegangen:\n{string.Join(", ", missing)}\n\n" +
                            "Die Excel-Datei wurde NICHT verändert.",
                            "Excel-Fehler – Speichern abgebrochen");
                        return;
                    }
                }

                // Backup der bisherigen Datei, dann temporaere Datei uebernehmen
                if (File.Exists(ExcelFilePath))
                {
                    var bakPath = Path.Combine(
                        Path.GetDirectoryName(ExcelFilePath)!,
                        Path.GetFileNameWithoutExtension(ExcelFilePath) + ".bak" + Path.GetExtension(ExcelFilePath));
                    try { File.Copy(ExcelFilePath, bakPath, overwrite: true); } catch { }
                }
                File.Copy(tempPath, ExcelFilePath, overwrite: true);
                File.Delete(tempPath);
                _savedNote = noteText;

                if (refreshUi)
                {
                    LoadCumulativeScoresFromExcel();
                    BuildCards();
                    LoadPhotosFromFolder();
                }

                if (!silent)
                    await DialogHelper.ShowMessageAsync(this, $"Gespeichert:\n{ExcelFilePath}", "Excel gespeichert");
                else
                    StatusLabel.Text = "💾 Excel auto-gespeichert";
            }
            catch (Exception ex)
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                await DialogHelper.ShowErrorAsync(this, $"Fehler beim Excel-Speichern:\n{ex.Message}\n\n" +
                    "Die Excel-Datei wurde NICHT verändert.", "Excel-Fehler");
            }
        }

        private void InitSheet(ExcelWorksheet ws)
        {
            ws.Column(1).Hidden = true;
            ws.Column(2).Width = 26;
            ws.Cells[1, 2].Value = "Schüler";
            StyleHeader(ws.Cells[1, 2]);

            // Spalte 3 = Summe der Mitarbeit je Schüler. Bestehende Dateien (Datumsspalten
            // beginnen noch in Spalte 3) bekommen die Spalte nachträglich eingefügt.
            if (ws.Cells[1, 3].Value?.ToString() != SumColHeader)
            {
                if (ws.Cells[1, 3].Value != null)
                    ws.InsertColumn(3, 1);
                ws.Cells[1, 3].Value = SumColHeader;
                StyleHeader(ws.Cells[1, 3]);
            }
            ws.Column(3).Width = 13;
        }

        private const string SumColHeader = "∑ Mitarbeit";

        private void EnsureStudentRows(ExcelWorksheet ws)
        {
            var existing = new Dictionary<int, int>();
            if (ws.Dimension != null)
                for (int r = 2; r <= ws.Dimension.End.Row; r++)
                    if (int.TryParse(ws.Cells[r, 1].Value?.ToString(), out int id))
                        existing[id] = r;

            int next = Math.Max(2, (ws.Dimension?.End.Row ?? 1) + 1);
            while (ws.Cells[next, 2].Value?.ToString() == "∑ Summe") next++;

            foreach (var s in _students.OrderBy(x => x.LastName).ThenBy(x => x.FirstName))
            {
                if (_disabledStudents.Contains(s.Id)) continue;
                if (existing.ContainsKey(s.Id)) continue;
                ws.Cells[next, 1].Value = s.Id;
                ws.Cells[next, 2].Value = $"{s.LastName} {s.FirstName}";
                ws.Cells[next, 2].Style.Font.Name = "Arial";
                ws.Cells[next, 2].Style.Font.Size = 11;
                next++;
            }
        }

        private static int FindDateCol(ExcelWorksheet ws, string date)
        {
            int last = Math.Max(ws.Dimension?.End.Column ?? 3, 3);
            for (int c = 4; c <= last; c++)
                if (ws.Cells[1, c].Value?.ToString() == date) return c;
            return -1;
        }

        private int FindOrCreateDateCol(ExcelWorksheet ws, string date)
        {
            var found = FindDateCol(ws, date);
            if (found > 0) return found;
            int last = Math.Max(ws.Dimension?.End.Column ?? 3, 3);
            int nc = last + 1;
            ws.Column(nc).Width = 13;
            ws.Cells[1, nc].Value = date;
            StyleHeader(ws.Cells[1, nc]);
            return nc;
        }

        private void RefreshSumRow(ExcelWorksheet ws)
        {
            if (ws.Dimension == null) return;
            int last = ws.Dimension.End.Row, lcol = ws.Dimension.End.Column, sumRow = -1;
            for (int r = 2; r <= last; r++)
                if (ws.Cells[r, 2].Value?.ToString() == "∑ Summe") { sumRow = r; break; }
            if (sumRow < 0) sumRow = last + 1;

            ws.Cells[sumRow, 2].Value = "∑ Summe";
            ws.Cells[sumRow, 2].Style.Font.Bold = true;
            ws.Cells[sumRow, 2].Style.Font.Name = "Arial";

            // Summe je Schüler (Spalte 3): "X" (gefehlt) ist Text und zählt in SUM als 0
            if (lcol >= 4)
                for (int r = 2; r < sumRow; r++)
                {
                    if (!int.TryParse(ws.Cells[r, 1].Value?.ToString(), out _)) continue;
                    var sc = ws.Cells[r, 3];
                    sc.Formula = $"=SUM({ws.Cells[r, 4].Address}:{ws.Cells[r, lcol].Address})";
                    sc.Style.Font.Bold = true;
                    sc.Style.Font.Name = "Arial";
                    sc.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                    sc.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    sc.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.FromArgb(227, 242, 253));
                }

            for (int c = 3; c <= lcol; c++)
            {
                ws.Cells[sumRow, c].Formula =
                    $"=SUM({ws.Cells[2, c].Address}:{ws.Cells[sumRow - 1, c].Address})";
                ws.Cells[sumRow, c].Style.Font.Bold = true;
                ws.Cells[sumRow, c].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                ws.Cells[sumRow, c].Style.Fill.PatternType = ExcelFillStyle.Solid;
                ws.Cells[sumRow, c].Style.Fill.BackgroundColor
                    .SetColor(System.Drawing.Color.FromArgb(227, 242, 253));
            }
        }

        private static void StyleHeader(ExcelRange cell)
        {
            cell.Style.Font.Bold = true;
            cell.Style.Font.Name = "Arial";
            cell.Style.Font.Size = 11;
            cell.Style.Font.Color.SetColor(System.Drawing.Color.White);
            cell.Style.Fill.PatternType = ExcelFillStyle.Solid;
            cell.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.FromArgb(31, 78, 121));
            cell.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
            cell.Style.VerticalAlignment = ExcelVerticalAlignment.Center;
        }

        private static string SanitizeFileName(string s) =>
            string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

        // Dateiname ohne fremde Sonderzeichen (Altinbaş → Altinbas, Šimić → Simic); deutsche Umlaute, ß und é bleiben.
        // Sonst Probleme mit Unicode-Normalisierung (NFC/NFD), ş vs. ș usw.
        private static string PhotoFileName(StudentInfo s) =>
            SanitizeLastName(FoldToAscii(s.LastName)) + "_" + FoldToAscii(s.FirstName.Trim()) + ".jpg";

        private static string FoldToAscii(string s)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var ch in s.Normalize(System.Text.NormalizationForm.FormC))
            {
                if ("äöüÄÖÜßéÉ".Contains(ch)) { sb.Append(ch); continue; }
                foreach (var c in ch.ToString().Normalize(System.Text.NormalizationForm.FormD))
                {
                    if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
                    sb.Append(c switch
                    {
                        'ı' => "i", 'İ' => "I", 'ł' => "l", 'Ł' => "L", 'ø' => "o", 'Ø' => "O",
                        'đ' => "d", 'Đ' => "D", 'æ' => "ae", 'Æ' => "AE", 'œ' => "oe", 'Œ' => "OE",
                        _ => c.ToString(),
                    });
                }
            }
            return sb.ToString();
        }

        // Passende Fotodatei (auch "Name.2.jpg"); echte Bilder vor leeren Platzhaltern.
        private static string? FindPhotoFile(IEnumerable<string> files, StudentInfo s)
        {
            var expected = Path.GetFileNameWithoutExtension(PhotoFileName(s));
            return files
                .Where(f => string.Equals(
                    System.Text.RegularExpressions.Regex.Replace(Path.GetFileNameWithoutExtension(f), @"\.\d+$", ""),
                    expected, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => new FileInfo(f).Length > 0)
                .FirstOrDefault();
        }

        private static string SanitizeLastName(string s) =>
            string.Concat(s.Select(c =>
                Path.GetInvalidFileNameChars().Contains(c) || c == ' ' ? '_' : c));
    }
}
