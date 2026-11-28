using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Interactivity;
using Avalonia.Media;
using OfficeOpenXml;
using OfficeOpenXml.Style;

namespace Tockpit
{
    // Statusfarbe für die DataGrid-Status-Spalte - ersetzt die WPF-DataTrigger-Variante,
    // die es in Avalonias Style-System in dieser Form nicht gibt.
    public class StatusColorConverter : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is SubmissionStatus status)
                return status switch
                {
                    SubmissionStatus.OnTime => new SolidColorBrush(Color.Parse("#2E7D32")),
                    SubmissionStatus.Late => new SolidColorBrush(Color.Parse("#E65100")),
                    SubmissionStatus.Missing => new SolidColorBrush(Color.Parse("#C62828")),
                    SubmissionStatus.Draft => new SolidColorBrush(Color.Parse("#1565C0")),
                    _ => Avalonia.AvaloniaProperty.UnsetValue,
                };
            return Avalonia.AvaloniaProperty.UnsetValue;
        }

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    // Statusfarbe für die DataGrid-Anwesend-Spalte (true/false/null).
    public class PresentColorConverter : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is bool present)
                return new SolidColorBrush(Color.Parse(present ? "#2E7D32" : "#C62828"));
            return Avalonia.AvaloniaProperty.UnsetValue;
        }

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    public partial class MoodleWindow : Window
    {
        private readonly MoodleService _moodle;
        private readonly AppSettings _settings;
        private readonly MoodleCourse? _initialCourse;
        private readonly WebUntisService? _webUntis;
        private string? _excelPath;

        private List<MoodleCourse> _courses = new();
        private List<MoodleAssignment> _assignments = new();
        private List<MoodleUser> _users = new();
        private List<MoodleSubmissionRow> _rows = new();
        private MoodleAssignment? _selectedAssignment;
        private List<MoodleQuiz> _quizzes = new();
        private MoodleQuiz? _selectedQuiz;

        public MoodleWindow(MoodleService moodle, AppSettings settings,
            MoodleCourse? initialCourse = null, string? excelPath = null,
            WebUntisService? webUntis = null)
        {
            InitializeComponent();
            _moodle = moodle;
            _settings = settings;
            _initialCourse = initialCourse;
            _excelPath = excelPath;
            _webUntis = webUntis;
            Loaded += async (_, _) => await InitAsync();
        }

        private async Task InitAsync()
        {
            SetLoading(true);
            try
            {
                if (!_moodle.IsLoggedIn)
                    await _moodle.LoginAsync(_settings.MoodleUrl,
                        _settings.Username, _settings.Password);

                _courses = await _moodle.GetMyCoursesAsync();
                CourseCombo.ItemsSource = _courses;

                if (_initialCourse != null)
                {
                    var match = _courses.FirstOrDefault(c => c.Id == _initialCourse.Id);
                    if (match != null) CourseCombo.SelectedItem = match;
                    else if (_courses.Count > 0) CourseCombo.SelectedIndex = 0;
                }
                else if (_courses.Count > 0)
                    CourseCombo.SelectedIndex = 0;

                StatusLabel.Text = $"{_courses.Count} Kurs(e) geladen.";
            }
            catch (Exception ex) { StatusLabel.Text = $"Fehler: {ex.Message}"; }
            finally { SetLoading(false); }
        }

        private async void CourseCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (CourseCombo.SelectedItem is not MoodleCourse course) return;
            AssignCombo.ItemsSource = null;
            _assignments.Clear();
            _selectedAssignment = null;
            OpenMoodleBtn.IsEnabled = false;
            ExportExcelBtn.IsEnabled = false;
            DownloadSubmissionsBtn.IsEnabled = false;
            ExportAllBtn.IsEnabled = false;
            RefreshBtn.IsEnabled = false;
            DueDateLabel.Text = "";
            StatsLabel.Text = "";
            SubmissionGrid.ItemsSource = null;
            QuizCombo.ItemsSource = null;
            _quizzes.Clear();
            _selectedQuiz = null;
            DownloadQuizAnswersBtn.IsEnabled = false;

            SetLoading(true);
            try
            {
                _assignments = await _moodle.GetAssignmentsAsync(course.Id);
                _users = await _moodle.GetEnrolledUsersAsync(course.Id);
                _quizzes = await _moodle.GetQuizzesAsync(course.Id);
                AssignCombo.ItemsSource = _assignments;
                QuizCombo.ItemsSource = _quizzes;
                // Löst AssignCombo_SelectionChanged aus, das die Aufgabe gleich lädt.
                if (_assignments.Count > 0)
                    AssignCombo.SelectedIndex = 0;
                ExportAllBtn.IsEnabled = _assignments.Count > 0;
                StatusLabel.Text = $"{_assignments.Count} Aufgabe(n), {_quizzes.Count} Test(s), {_users.Count} Teilnehmer geladen.";
            }
            catch (Exception ex) { StatusLabel.Text = $"Fehler: {ex.Message}"; }
            finally { SetLoading(false); }
        }

        private async void AssignCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            _selectedAssignment = AssignCombo.SelectedItem as MoodleAssignment;
            if (_selectedAssignment == null) return;

            var due = _selectedAssignment.DueDateUtc;
            DueDateLabel.Text = due.HasValue
                ? $"Abgabefrist: {due.Value:dd.MM.yyyy HH:mm}"
                : "Keine Abgabefrist";

            OpenMoodleBtn.IsEnabled = true;
            RefreshBtn.IsEnabled = true;
            SubmissionGrid.ItemsSource = null;
            StatsLabel.Text = "";

            await LoadSubmissionsAsync();
        }

        private void QuizCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            _selectedQuiz = QuizCombo.SelectedItem as MoodleQuiz;
            DownloadQuizAnswersBtn.IsEnabled = _selectedQuiz != null;
        }

        private async void DownloadQuizAnswersBtn_Click(object? sender, RoutedEventArgs e)
        {
            if (_selectedQuiz == null || !_users.Any()) return;

            var fileName = await DialogHelper.PickSaveFileAsync(this, "Testantworten speichern",
                SanitizeFileName($"Testantworten_{_selectedQuiz.Name}") + ".json",
                ("JSON-Datei", new[] { "json" }), ("Textdatei", new[] { "txt" }));
            if (fileName == null) return;

            DownloadQuizAnswersBtn.IsEnabled = false;
            SetLoading(true);
            try
            {
                var (questions, students) = await _moodle.GetQuizAnswersAsync(_selectedQuiz, _users,
                    new Progress<string>(s => StatusLabel.Text = s));

                bool asJson = Path.GetExtension(fileName).Equals(".json", StringComparison.OrdinalIgnoreCase);
                if (asJson)
                    WriteQuizAnswersJson(_selectedQuiz, questions, students, fileName);
                else
                    WriteQuizAnswersTxt(_selectedQuiz, questions, students, fileName);

                int withAnswer = students.Count(d => d.Attempt != null);
                StatusLabel.Text = $"{withAnswer}/{students.Count} Antworten in {fileName} gespeichert.";

                if (await DialogHelper.ShowConfirmAsync(this,
                        $"{withAnswer}/{students.Count} Schülerantworten gespeichert:\n{fileName}\n\nDatei öffnen?",
                        "Gespeichert", DialogIcon.Info))
                    DialogHelper.OpenPath(fileName);
            }
            catch (Exception ex)
            {
                await DialogHelper.ShowErrorAsync(this, $"Fehler:\n{ex.Message}");
            }
            finally
            {
                SetLoading(false);
                DownloadQuizAnswersBtn.IsEnabled = _selectedQuiz != null;
            }
        }

        private static void WriteQuizAnswersJson(MoodleQuiz quiz, List<MoodleQuizQuestion> questions,
            List<(MoodleUser User, MoodleQuizAttempt? Attempt, List<MoodleQuizAnswer> Answers)> data, string path)
        {
            var json = new
            {
                Quiz = quiz.Name,
                ExportedAt = DateTime.Now,
                Questions = questions.Select(q => new { q.Slot, q.Number, q.Text, q.Options, q.MaxMark }),
                Students = data.Select(d => new
                {
                    Name       = d.User.FullName,
                    UserId     = d.User.Id,
                    FinishedAt = d.Attempt?.FinishedAt,
                    Grade      = d.Attempt?.SumGrades,
                    Answers    = d.Answers.Select(a => new
                    {
                        a.Slot,
                        a.Number,
                        a.Mark,
                        a.Text
                    })
                })
            };
            var options = new System.Text.Json.JsonSerializerOptions
            {
                WriteIndented = true,
                // Default-Encoder escaped aus HTML-Sicherheitsgründen auch Anführungszeichen (")
                // und jedes Nicht-ASCII-Zeichen (═ für ═ usw.) — für eine lokale Datei unnötig
                // und macht eingebetteten SQL-Code kaum lesbar.
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            };
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(json, options));
        }

        private static void WriteQuizAnswersTxt(MoodleQuiz quiz, List<MoodleQuizQuestion> questions,
            List<(MoodleUser User, MoodleQuizAttempt? Attempt, List<MoodleQuizAnswer> Answers)> data, string path)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"Test: {quiz.Name}");
            sb.AppendLine($"Exportiert: {DateTime.Now:dd.MM.yyyy HH:mm}");
            sb.AppendLine(new string('=', 60));
            sb.AppendLine();

            sb.AppendLine("FRAGEN:");
            foreach (var q in questions)
            {
                var maxMarkInfo = q.MaxMark.HasValue ? $"  (max. {q.MaxMark} Punkte)" : "";
                sb.AppendLine($"[Frage {q.Number}]{maxMarkInfo}");
                sb.AppendLine(string.IsNullOrWhiteSpace(q.Text) ? "(kein Fragetext)" : q.Text);
                if (q.Options.Count > 0)
                {
                    sb.AppendLine("Antwortmöglichkeiten:");
                    foreach (var opt in q.Options)
                        sb.AppendLine($"  - {opt}");
                }
                sb.AppendLine();
            }
            sb.AppendLine(new string('=', 60));
            sb.AppendLine();

            foreach (var (user, attempt, answers) in data)
            {
                sb.AppendLine($"--- {user.FullName} ---");
                if (attempt == null)
                {
                    sb.AppendLine("(kein abgeschlossener Versuch)");
                }
                else
                {
                    var gradeInfo = attempt.SumGrades.HasValue ? $"  |  Bewertung: {attempt.SumGrades}" : "";
                    sb.AppendLine($"Abgeschlossen: {attempt.FinishedAt:dd.MM.yyyy HH:mm}{gradeInfo}");
                    foreach (var a in answers)
                    {
                        var markInfo = a.Mark.HasValue ? $"  ({a.Mark} Punkte)" : "";
                        if (answers.Count > 1)
                            sb.AppendLine($"[Frage {a.Number}]{markInfo}");
                        else if (a.Mark.HasValue)
                            sb.AppendLine($"Punkte: {a.Mark}");
                        sb.AppendLine(string.IsNullOrWhiteSpace(a.Text) ? "(keine Antwort)" : a.Text);
                    }
                }
                sb.AppendLine();
            }
            File.WriteAllText(path, sb.ToString());
        }

        private async void LoadBtn_Click(object? sender, RoutedEventArgs e)
            => await LoadSubmissionsAsync();

        private async void RefreshBtn_Click(object? sender, RoutedEventArgs e)
            => await LoadSubmissionsAsync();

        private async Task LoadSubmissionsAsync()
        {
            if (_selectedAssignment == null || !_users.Any()) return;
            SetLoading(true);
            try
            {
                _rows = await _moodle.GetSubmissionRowsAsync(_selectedAssignment, _users);

                string attendanceInfo;
                if (_webUntis == null)
                {
                    attendanceInfo = "  |  Anwesenheit: –";
                }
                else if (!_selectedAssignment.AssignedDate.HasValue)
                {
                    attendanceInfo = "  |  Anwesenheit: Aufgabendatum fehlt";
                }
                else
                {
                    try
                    {
                        var (attendance, lessonDate) = await _webUntis.GetAttendanceForFirstLessonAfterAsync(
                            _selectedAssignment.AssignedDate.Value.Date,
                            _selectedAssignment.CourseName);
                        int matched = 0;
                        foreach (var row in _rows)
                            if (TryGetAttendance(row.User, attendance, out var isAbsent))
                            {
                                row.IsPresent = !isAbsent;
                                matched++;
                            }
                        attendanceInfo = lessonDate.HasValue
                            ? $"  |  Anwesenheit: {lessonDate.Value:dd.MM.yyyy} ({matched}/{_rows.Count})"
                            : $"  |  Anwesenheit: kein Unterricht ab {_selectedAssignment.AssignedDate.Value:dd.MM.yyyy}";
                    }
                    catch (Exception ex)
                    {
                        attendanceInfo = $"  |  Anwesenheit: Fehler – {ex.Message}";
                    }
                }

                SubmissionGrid.ItemsSource = _rows;
                UpdateStats();
                ExportExcelBtn.IsEnabled = true;
                DownloadSubmissionsBtn.IsEnabled = _rows.Any(r => r.Submission != null &&
                    (r.Submission.Files.Count > 0 || !string.IsNullOrWhiteSpace(r.Submission.OnlineText)));
                StatusLabel.Text = $"Zuletzt aktualisiert: {DateTime.Now:HH:mm:ss}{attendanceInfo}";
            }
            catch (Exception ex) { StatusLabel.Text = $"Fehler: {ex.Message}"; }
            finally { SetLoading(false); }
        }

        private void UpdateStats()
        {
            int total   = _rows.Count;
            int onTime  = _rows.Count(r => r.Status == SubmissionStatus.OnTime);
            int late    = _rows.Count(r => r.Status == SubmissionStatus.Late);
            int missing = _rows.Count(r => r.Status == SubmissionStatus.Missing);
            int draft   = _rows.Count(r => r.Status == SubmissionStatus.Draft);
            StatsLabel.Text = $"Gesamt: {total}  |  Pünktlich: {onTime}  |  Verspätet: {late}  |  Fehlend: {missing}"
                + (draft > 0 ? $"  |  Entwurf: {draft}" : "");
        }

        private async void OpenMoodleBtn_Click(object? sender, RoutedEventArgs e)
        {
            if (_selectedAssignment == null) return;
            OpenMoodleBtn.IsEnabled = false;
            try
            {
                var target  = _selectedAssignment.AssignUrl(_settings.MoodleUrl);
                var openUrl = await _moodle.GetAutoLoginUrlAsync(target);
                DialogHelper.OpenPath(openUrl);
            }
            finally { OpenMoodleBtn.IsEnabled = true; }
        }

        private async Task<string?> GetOrAskExcelPathAsync()
        {
            if (!string.IsNullOrEmpty(_excelPath) && File.Exists(_excelPath)) return _excelPath;
            var fileName = await DialogHelper.PickOpenFileAsync(this, "Excel-Datei für Abgaben wählen",
                ("Excel-Dateien", new[] { "xlsx" }));
            if (fileName == null) return null;
            _excelPath = fileName;
            return _excelPath;
        }

        private async void ExportExcelBtn_Click(object? sender, RoutedEventArgs e)
        {
            if (_selectedAssignment == null || !_rows.Any()) return;
            var path = await GetOrAskExcelPathAsync();
            if (path == null) return;
            if (!await ExcelFileGuard.EnsureWritableAsync(path, this)) return;
            try
            {
                ExcelPackage.LicenseContext = LicenseContext.NonCommercial;
                using var pkg = BuildFreshPackageKeepingOtherSheets(path, "Abgaben");
                WriteAbgabenSheet(pkg, _selectedAssignment, _rows);
                SaveExcelSafe(pkg, path);
                StatusLabel.Text = $"Excel gespeichert: {path}";
                if (await DialogHelper.ShowConfirmAsync(this, $"Gespeichert:\n{path}\n\nDatei öffnen?", "Excel gespeichert"))
                    DialogHelper.OpenPath(path);
            }
            catch (Exception ex)
            {
                await DialogHelper.ShowErrorAsync(this, $"Fehler:\n{ex.Message}\n\n{ex.InnerException?.Message}", "Excel-Fehler");
            }
        }

        private async void DownloadSubmissionsBtn_Click(object? sender, RoutedEventArgs e)
        {
            if (_selectedAssignment == null || !_rows.Any()) return;

            var fileName = await DialogHelper.PickSaveFileAsync(this, "Abgaben als ZIP speichern",
                SanitizeFileName($"Abgaben_{_selectedAssignment.Name}") + ".zip",
                ("ZIP-Datei", new[] { "zip" }));
            if (fileName == null) return;

            DownloadSubmissionsBtn.IsEnabled = false;
            SetLoading(true);
            var tempDir = Path.Combine(Path.GetTempPath(), "Tockpit_Abgaben_" + Guid.NewGuid());
            try
            {
                Directory.CreateDirectory(tempDir);
                int count = await _moodle.DownloadSubmissionFilesAsync(_rows, tempDir,
                    new Progress<string>(s => StatusLabel.Text = s));

                if (count == 0)
                {
                    await DialogHelper.ShowMessageAsync(this, "Keine Abgabedateien gefunden.", "Keine Dateien");
                    return;
                }

                if (File.Exists(fileName)) File.Delete(fileName);
                ZipFile.CreateFromDirectory(tempDir, fileName);

                StatusLabel.Text = $"{count} Datei(en) in {fileName} gespeichert.";
                if (await DialogHelper.ShowConfirmAsync(this, $"{count} Datei(en) gespeichert:\n{fileName}\n\nOrdner öffnen?", "ZIP erstellt"))
                    DialogHelper.RevealInFileManager(fileName);
            }
            catch (Exception ex)
            {
                await DialogHelper.ShowErrorAsync(this, $"Fehler:\n{ex.Message}");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
                SetLoading(false);
                DownloadSubmissionsBtn.IsEnabled = true;
            }
        }

        private static string SanitizeFileName(string name)
        {
            foreach (var c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name.Trim();
        }

        private async void ExportAllBtn_Click(object? sender, RoutedEventArgs e)
        {
            if (!_assignments.Any() || !_users.Any()) return;
            var path = await GetOrAskExcelPathAsync();
            if (path == null) return;
            if (!await ExcelFileGuard.EnsureWritableAsync(path, this)) return;

            ExportAllBtn.IsEnabled   = false;
            ExportExcelBtn.IsEnabled = false;
            RefreshBtn.IsEnabled     = false;
            SetLoading(true);
            try
            {
                // Abgaben für alle Aufgaben laden
                var allRows = new List<(MoodleAssignment Assignment, List<MoodleSubmissionRow> Rows)>();
                var attendanceWarnings = new List<string>();
                for (int i = 0; i < _assignments.Count; i++)
                {
                    var assign = _assignments[i];
                    StatusLabel.Text = $"Lade {i + 1}/{_assignments.Count}: {assign.Name} …";
                    var rows = await _moodle.GetSubmissionRowsAsync(assign, _users);

                    if (_webUntis != null && assign.AssignedDate.HasValue)
                    {
                        StatusLabel.Text = $"Lade {i + 1}/{_assignments.Count}: {assign.Name} – Anwesenheit …";
                        try
                        {
                            var (attendance, lessonDate) = await _webUntis.GetAttendanceForFirstLessonAfterAsync(
                                assign.AssignedDate.Value.Date, assign.CourseName);
                            foreach (var r in rows)
                                if (TryGetAttendance(r.User, attendance, out var isAbsent))
                                    r.IsPresent = !isAbsent;
                            if (lessonDate == null)
                                attendanceWarnings.Add($"• {assign.Name}: kein Unterricht ab {assign.AssignedDate.Value:dd.MM.yy}");
                        }
                        catch (Exception ex)
                        {
                            attendanceWarnings.Add($"• {assign.Name}: {ex.Message}");
                        }
                    }
                    else if (assign.AssignedDate == null)
                    {
                        attendanceWarnings.Add($"• {assign.Name}: kein Aufgabendatum (AllowFrom={assign.AllowSubmissionsFromDate}, Created={assign.TimeCreated}, Due={assign.DueDate})");
                    }

                    allRows.Add((assign, rows));
                }

                ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

                if (_settings.ExcelDebugLog)
                    DumpDebugData(path, allRows);

                // Datei könnte während des Ladens wieder geöffnet worden sein
                if (!await ExcelFileGuard.EnsureWritableAsync(path, this)) return;

                var exportCache = _moodle.LoadCache();
                InjectAbgabenIntoXlsx(allRows, exportCache, path);
                _moodle.UpdateCacheFromExport(allRows);

                StatusLabel.Text = $"{_assignments.Count} Aufgaben gespeichert: {path}";
                int withAttendance = allRows.Sum(x => x.Rows.Count(r => r.IsPresent.HasValue));
                var warnText = attendanceWarnings.Any()
                    ? $"\n\nAnwesenheit nicht geladen ({attendanceWarnings.Count}):\n" +
                      string.Join("\n", attendanceWarnings.Take(5))
                    : $"\n\nAnwesenheit: {withAttendance} Einträge geladen.";

                if (await DialogHelper.ShowConfirmAsync(this,
                        $"{_assignments.Count} Aufgaben in Excel geschrieben:\n{path}{warnText}\n\nDatei öffnen?",
                        "Excel gespeichert"))
                    DialogHelper.OpenPath(path);
            }
            catch (Exception ex)
            {
                await DialogHelper.ShowErrorAsync(this, $"Fehler:\n{ex.Message}\n\n{ex.InnerException?.Message}", "Excel-Fehler");
            }
            finally
            {
                SetLoading(false);
                ExportAllBtn.IsEnabled   = _assignments.Count > 0;
                ExportExcelBtn.IsEnabled = _rows.Any();
                RefreshBtn.IsEnabled     = _selectedAssignment != null;
            }
        }

        private void WriteAllAssignmentsAsColumns(ExcelPackage pkg,
            List<(MoodleAssignment Assignment, List<MoodleSubmissionRow> Rows)> allData,
            MoodleCache? prevCache = null)
        {
            const string sheetName = "Abgaben";
            if (pkg.Workbook.Worksheets.Any(s =>
                    string.Equals(s.Name, sheetName, StringComparison.OrdinalIgnoreCase)))
                pkg.Workbook.Worksheets.Delete(sheetName);
            var ws = pkg.Workbook.Worksheets.Add(sheetName);

            // Alle Schüler alphabetisch — Union über alle Aufgaben
            var allUsers = allData
                .SelectMany(d => d.Rows.Select(r => r.User))
                .GroupBy(u => u.Id)
                .Select(g => g.First())
                .OrderBy(u => u.FullName)
                .ToList();

            var darkBlue     = System.Drawing.Color.FromArgb(30, 42, 74);
            var white        = System.Drawing.Color.White;
            var lightGrey    = System.Drawing.Color.FromArgb(245, 245, 245);
            var separator    = System.Drawing.Color.FromArgb(50, 80, 160);
            var orange       = System.Drawing.Color.FromArgb(255, 140, 0);
            var emptyGradeBg = System.Drawing.Color.FromArgb(255, 253, 230);
            var infoBg       = System.Drawing.Color.FromArgb(220, 230, 255);

            int totalCols = allData.Count * 3 + 1;

            // ── Zeile 1: Export-Zeitstempel ───────────────────────────────────
            var hasPrev = prevCache != null && prevCache.CheckedAt.Year > 2000;
            var prevStr = hasPrev
                ? $"  |  Orange = geändert seit Export vom {prevCache!.CheckedAt:dd.MM.yyyy HH:mm}"
                : "";
            ws.Cells[1, 1, 1, totalCols].Merge = true;
            var infoCell = ws.Cells[1, 1];
            infoCell.Value = $"Exportiert: {DateTime.Now:dd.MM.yyyy HH:mm}{prevStr}";
            infoCell.Style.Font.Italic = true;
            infoCell.Style.Font.Size   = 9;
            infoCell.Style.Font.Color.SetColor(System.Drawing.Color.FromArgb(30, 60, 120));
            infoCell.Style.Fill.PatternType = ExcelFillStyle.Solid;
            infoCell.Style.Fill.BackgroundColor.SetColor(infoBg);
            infoCell.Style.HorizontalAlignment = ExcelHorizontalAlignment.Left;
            infoCell.Style.VerticalAlignment   = ExcelVerticalAlignment.Center;
            ws.Row(1).Height = 14;

            // ── Zeile 2: Spalte 1 "Name" ──────────────────────────────────────
            ws.Cells[2, 1].Value = "Name";
            StyleHeaderCell(ws.Cells[2, 1], darkBlue, white);
            ws.Cells[3, 1].Style.Fill.PatternType = ExcelFillStyle.Solid;
            ws.Cells[3, 1].Style.Fill.BackgroundColor.SetColor(lightGrey);
            ws.Cells[4, 1].Style.Fill.PatternType = ExcelFillStyle.Solid;
            ws.Cells[4, 1].Style.Fill.BackgroundColor.SetColor(lightGrey);
            ws.Column(1).Width = 26;

            // ── Je Aufgabe: 3 Spalten (Status | Note | Anwesend) ─────────────
            for (int a = 0; a < allData.Count; a++)
            {
                int sc     = a * 3 + 2;   // Status-Spalte
                int gc     = a * 3 + 3;   // Noten-Spalte
                int ac     = a * 3 + 4;   // Anwesend-Spalte
                var assign = allData[a].Assignment;

                // Zeile 2: Aufgabenname über alle 3 Spalten (merged)
                ws.Cells[2, sc, 2, ac].Merge = true;
                var hCell = ws.Cells[2, sc];
                hCell.Value = assign.Name;
                StyleHeaderCell(hCell, darkBlue, white);
                hCell.Style.Border.Left.Style = ExcelBorderStyle.Medium;
                hCell.Style.Border.Left.Color.SetColor(separator);

                // Zeile 3: Fristinfo (Status-Spalte) | "Note" (Noten-Spalte)
                var fristText = assign.DueDateUtc.HasValue
                    ? $"Frist: {assign.DueDateUtc.Value:dd.MM.yy HH:mm}"
                    : "Keine Frist";
                var fCell = ws.Cells[3, sc];
                fCell.Value = fristText;
                fCell.Style.Font.Italic = true;
                fCell.Style.Font.Size   = 9;
                fCell.Style.Font.Color.SetColor(System.Drawing.Color.FromArgb(80, 80, 120));
                fCell.Style.Fill.PatternType = ExcelFillStyle.Solid;
                fCell.Style.Fill.BackgroundColor.SetColor(lightGrey);
                fCell.Style.Border.Left.Style = ExcelBorderStyle.Medium;
                fCell.Style.Border.Left.Color.SetColor(separator);

                var gHdr = ws.Cells[3, gc];
                gHdr.Value = "Note";
                gHdr.Style.Font.Bold = true;
                gHdr.Style.Font.Size = 9;
                gHdr.Style.Font.Color.SetColor(System.Drawing.Color.FromArgb(80, 80, 120));
                gHdr.Style.Fill.PatternType = ExcelFillStyle.Solid;
                gHdr.Style.Fill.BackgroundColor.SetColor(lightGrey);
                gHdr.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;

                var aHdr = ws.Cells[3, ac];
                aHdr.Value = "A";
                aHdr.Style.Font.Bold = true;
                aHdr.Style.Font.Size = 9;
                aHdr.Style.Font.Color.SetColor(System.Drawing.Color.FromArgb(80, 80, 120));
                aHdr.Style.Fill.PatternType = ExcelFillStyle.Solid;
                aHdr.Style.Fill.BackgroundColor.SetColor(lightGrey);
                aHdr.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;

                // Zeile 4: URL der Aufgabe (allein stehend → in Excel anklickbar)
                ws.Cells[4, sc, 4, ac].Merge = true;
                var urlCell = ws.Cells[4, sc];
                var assignUrl = assign.AssignUrl(_settings.MoodleUrl);
                urlCell.Value = assignUrl;
                urlCell.Style.Font.Italic     = true;
                urlCell.Style.Font.Size       = 9;
                urlCell.Style.Font.UnderLine  = true;
                urlCell.Style.Font.Color.SetColor(System.Drawing.Color.FromArgb(17, 85, 204));
                urlCell.Style.Fill.PatternType = ExcelFillStyle.Solid;
                urlCell.Style.Fill.BackgroundColor.SetColor(lightGrey);
                urlCell.Style.Border.Left.Style = ExcelBorderStyle.Medium;
                urlCell.Style.Border.Left.Color.SetColor(separator);

                ws.Column(sc).Width = 28;
                ws.Column(gc).Width = 8;
                ws.Column(ac).Width = 6;
            }

            // ── Datenzeilen ab Zeile 5 ────────────────────────────────────────
            var lookup = allData.ToDictionary(
                d => d.Assignment.Id,
                d => d.Rows.ToDictionary(r => r.User.Id));

            bool anyAttendance = allData.Any(d => d.Rows.Any(r => r.IsPresent.HasValue));

            for (int s = 0; s < allUsers.Count; s++)
            {
                int row  = s + 5;
                var user = allUsers[s];

                ws.Cells[row, 1].Value = user.FullName;
                ws.Cells[row, 1].Style.Font.Bold = true;
                ws.Cells[row, 1].Style.Border.Right.Style = ExcelBorderStyle.Thin;
                ws.Cells[row, 1].Style.Border.Right.Color.SetColor(System.Drawing.Color.FromArgb(200, 200, 200));
                if (s % 2 == 1)
                {
                    ws.Cells[row, 1].Style.Fill.PatternType = ExcelFillStyle.Solid;
                    ws.Cells[row, 1].Style.Fill.BackgroundColor.SetColor(lightGrey);
                }

                for (int a = 0; a < allData.Count; a++)
                {
                    int sc     = a * 3 + 2;
                    int gc     = a * 3 + 3;
                    int ac     = a * 3 + 4;
                    var assign = allData[a].Assignment;

                    MoodleSubmissionRow? subRow = null;
                    lookup[assign.Id].TryGetValue(user.Id, out subRow);

                    var status   = subRow?.Status ?? SubmissionStatus.Missing;
                    var icon     = subRow?.StatusIcon ?? "✗";
                    var time     = subRow?.SubmittedAtStr ?? "–";
                    var gradeStr = subRow?.GradeStr ?? "";

                    var bg = status switch
                    {
                        SubmissionStatus.OnTime  => System.Drawing.Color.FromArgb(200, 230, 201),
                        SubmissionStatus.Late    => System.Drawing.Color.FromArgb(255, 224, 178),
                        SubmissionStatus.Missing => System.Drawing.Color.FromArgb(255, 205, 210),
                        SubmissionStatus.Draft   => System.Drawing.Color.FromArgb(187, 222, 251),
                        _                        => System.Drawing.Color.White
                    };

                    // Status-Zelle
                    var sCell = ws.Cells[row, sc];
                    sCell.Value = status == SubmissionStatus.Missing ? "✗" : $"{icon}  {time}";
                    sCell.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    sCell.Style.Fill.BackgroundColor.SetColor(bg);
                    sCell.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                    sCell.Style.VerticalAlignment   = ExcelVerticalAlignment.Center;
                    sCell.Style.Font.Size = 10;
                    sCell.Style.Border.Left.Style = ExcelBorderStyle.Medium;
                    sCell.Style.Border.Left.Color.SetColor(separator);

                    // Note-Zelle
                    var gCell = ws.Cells[row, gc];
                    if (!string.IsNullOrEmpty(gradeStr))
                    {
                        gCell.Value = gradeStr;
                        gCell.Style.Font.Bold = true;
                    }
                    gCell.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    gCell.Style.Fill.BackgroundColor.SetColor(
                        string.IsNullOrEmpty(gradeStr) ? emptyGradeBg : bg);
                    gCell.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                    gCell.Style.VerticalAlignment   = ExcelVerticalAlignment.Center;
                    gCell.Style.Font.Size = 10;

                    // Anwesend-Zelle
                    var aPresent = subRow?.IsPresent;
                    var aCell = ws.Cells[row, ac];
                    aCell.Value = subRow?.IsPresentStr ?? "–";
                    aCell.Style.Font.Bold = aPresent.HasValue;
                    aCell.Style.Font.Color.SetColor(aPresent.HasValue
                        ? System.Drawing.Color.Black
                        : System.Drawing.Color.FromArgb(190, 190, 190));
                    aCell.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                    aCell.Style.VerticalAlignment   = ExcelVerticalAlignment.Center;
                    aCell.Style.Font.Size = 10;
                    aCell.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    var aBg = aPresent switch
                    {
                        true  => System.Drawing.Color.FromArgb(200, 230, 201),
                        false => System.Drawing.Color.FromArgb(255, 205, 210),
                        _     => s % 2 == 1 ? lightGrey : System.Drawing.Color.White
                    };
                    aCell.Style.Fill.BackgroundColor.SetColor(aBg);

                    // Änderungserkennung
                    if (prevCache != null)
                    {
                        var prev      = _moodle.GetCachedSubmission(prevCache, assign.Id, user.Id);
                        var curStatus = subRow?.Submission?.Status ?? "new";
                        var curTime   = subRow?.Submission?.TimeModified ?? 0;
                        double? curGrade = subRow?.Grade?.Grade;

                        if (prev.HasValue)
                        {
                            bool statusChanged = prev.Value.status != curStatus ||
                                                 prev.Value.timeModified != curTime;
                            bool gradeChanged  = prev.Value.gradeValue.HasValue &&
                                (curGrade.HasValue != prev.Value.gradeValue.HasValue ||
                                 (curGrade.HasValue &&
                                  Math.Abs(curGrade.Value - prev.Value.gradeValue.Value) > 0.001));

                            if (statusChanged) ApplyChangeBorder(sCell, orange);
                            if (gradeChanged)  ApplyChangeBorder(gCell, orange);
                        }
                    }
                }

                // Zeile ausgrauen (z.B. Schüler nicht im Unterricht) – nur wenn Anwesenheit
                // überhaupt für irgendjemanden geladen wurde, sonst würde alles grau
                bool allNull = anyAttendance && allData.All(d =>
                {
                    d.Rows.ToDictionary(r2 => r2.User.Id).TryGetValue(user.Id, out var sr);
                    return sr == null || !sr.IsPresent.HasValue;
                });
                if (allNull)
                {
                    var dimRange = ws.Cells[row, 1, row, totalCols];
                    dimRange.Style.Font.Color.SetColor(System.Drawing.Color.FromArgb(180, 180, 180));
                    dimRange.Style.Font.Bold = false;
                    dimRange.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    dimRange.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.FromArgb(238, 238, 238));
                }
            }

            ws.Row(2).Height = 28;
            ws.Row(3).Height = 16;
            ws.Row(4).Height = 14;
            for (int s = 0; s < allUsers.Count; s++)
                ws.Row(s + 5).Height = 22;

            // Kopfzeilen + Namensspalte fixieren
            ws.View.FreezePanes(5, 2);
        }

        // Öffnet die bestehende xlsx und löscht nur das zu ersetzende Sheet.
        // Alle anderen Sheets (inkl. Theme, Tabellen, Verbindungen, custom XML, Druckeinstellungen)
        // bleiben 1:1 erhalten — EPPlus trägt unbekannte Package-Teile durch.
        private static ExcelPackage BuildFreshPackageKeepingOtherSheets(string existingPath, string skipSheet)
        {
            if (!File.Exists(existingPath)) return new ExcelPackage();
            var pkg = new ExcelPackage(new MemoryStream(File.ReadAllBytes(existingPath)));
            var old = pkg.Workbook.Worksheets.FirstOrDefault(w =>
                string.Equals(w.Name, skipSheet, StringComparison.OrdinalIgnoreCase));
            if (old != null) pkg.Workbook.Worksheets.Delete(old);
            return pkg;
        }

        // ── ZIP-Injection: Abgaben-Sheet in bestehende xlsx einbauen ──────────
        // EPPlus 7.3.2 crasht beim SaveAs wenn andere Sheets Group-Shapes enthalten
        // (ExcelDrawingsGroup.GetPixelTop NullRef). Lösung: Abgaben in frischem
        // EPPlus-Package generieren (kein Crash, keine anderen Sheets), dann per
        // ZIP direkt in die bestehende xlsx injizieren ohne andere Teile anzufassen.

        private static readonly XNamespace _nsWb  = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private static readonly XNamespace _nsR   = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private static readonly XNamespace _nsRel = "http://schemas.openxmlformats.org/package/2006/relationships";
        private static readonly XNamespace _nsCt  = "http://schemas.openxmlformats.org/package/2006/content-types";

        private void InjectAbgabenIntoXlsx(
            List<(MoodleAssignment Assignment, List<MoodleSubmissionRow> Rows)> allData,
            MoodleCache? prevCache, string targetPath)
        {
            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;
            using var freshPkg = new ExcelPackage();
            WriteAllAssignmentsAsColumns(freshPkg, allData, prevCache);
            using var freshMs = new MemoryStream();
            freshPkg.SaveAs(freshMs);
            byte[] freshBytes = freshMs.ToArray();

            if (!File.Exists(targetPath))
            {
                File.WriteAllBytes(targetPath, freshBytes);
                return;
            }
            var tmp = targetPath + ".~writing";
            try
            {
                ZipMergeAbgaben(targetPath, freshBytes, tmp);
                File.Move(tmp, targetPath, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }
        }

        private static void ZipMergeAbgaben(string existingPath, byte[] freshBytes, string outPath)
        {
            static XDocument LoadXml(ZipArchive z, string path)
            {
                var e = z.GetEntry(path) ?? throw new InvalidOperationException($"ZIP entry missing: {path}");
                using var s = e.Open();
                return XDocument.Load(s);
            }
            static byte[] ReadBytes(ZipArchive z, string path)
            {
                var e = z.GetEntry(path)!;
                using var s = e.Open(); using var ms = new MemoryStream(); s.CopyTo(ms); return ms.ToArray();
            }
            static void WriteEntry(ZipArchive z, string path, byte[] data)
            {
                var e = z.CreateEntry(path, System.IO.Compression.CompressionLevel.Optimal);
                using var s = e.Open(); s.Write(data, 0, data.Length);
            }
            static byte[] XmlBytes(XDocument doc)
            {
                using var ms = new MemoryStream(); doc.Save(ms); return ms.ToArray();
            }

            using var existZ = ZipFile.OpenRead(existingPath);
            using var freshZ = new ZipArchive(new MemoryStream(freshBytes), ZipArchiveMode.Read);

            var wb     = LoadXml(existZ, "xl/workbook.xml");
            var wbRel  = LoadXml(existZ, "xl/_rels/workbook.xml.rels");
            var sheets = wb.Root!.Element(_nsWb + "sheets")!;

            // Vorhandenes Abgaben-Sheet lokalisieren
            var abgElem = sheets.Elements(_nsWb + "sheet")
                .FirstOrDefault(s => StringComparer.OrdinalIgnoreCase.Equals(s.Attribute("name")?.Value, "Abgaben"));
            string? oldRId    = abgElem?.Attribute(_nsR + "id")?.Value;
            string? oldPartPath = null;
            if (oldRId != null)
            {
                var t = wbRel.Root!.Elements(_nsRel + "Relationship")
                    .FirstOrDefault(r => r.Attribute("Id")?.Value == oldRId)?.Attribute("Target")?.Value;
                if (t != null) oldPartPath = t.StartsWith("worksheets/") ? "xl/" + t : t;
            }

            // Neuen Part-Pfad und rId bestimmen
            string newRId, newPartPath;
            int newSheetId;
            if (abgElem != null)
            {
                newRId = oldRId!;
                newPartPath = oldPartPath!;
                newSheetId = int.TryParse(abgElem.Attribute("sheetId")?.Value, out var x) ? x : 99;
            }
            else
            {
                int maxR = wbRel.Root!.Elements(_nsRel + "Relationship")
                    .Select(r => { var v = (r.Attribute("Id")?.Value ?? "").Replace("rId", ""); return int.TryParse(v, out var n) ? n : 0; })
                    .DefaultIfEmpty(0).Max();
                newRId = $"rId{maxR + 1}";
                newSheetId = sheets.Elements(_nsWb + "sheet")
                    .Select(s => int.TryParse(s.Attribute("sheetId")?.Value, out var n) ? n : 0)
                    .DefaultIfEmpty(0).Max() + 1;
                int fn = newSheetId;
                newPartPath = $"xl/worksheets/sheet{fn}.xml";
                while (existZ.GetEntry(newPartPath) != null) newPartPath = $"xl/worksheets/sheet{++fn}.xml";
            }

            // SharedStrings und Styles mergen
            var (mergedSs, ssMap)       = MergeSharedStrings(existZ, freshZ);
            var (mergedStyles, styleMap) = MergeStyles(existZ, freshZ);

            // Fresh Sheet XML laden und Indizes patchen
            var freshSheetXml = ReadBytes(freshZ, "xl/worksheets/sheet1.xml");
            var patchedSheet  = PatchSheetXml(freshSheetXml, styleMap, ssMap);

            // workbook.xml aktualisieren
            abgElem?.Remove();
            sheets.Add(new XElement(_nsWb + "sheet",
                new XAttribute("name", "Abgaben"),
                new XAttribute("sheetId", newSheetId),
                new XAttribute(_nsR + "id", newRId)));

            // workbook.xml.rels aktualisieren (nur wenn neues Sheet)
            bool ssIsNew = existZ.GetEntry("xl/sharedStrings.xml") == null && mergedSs != null;
            if (oldRId == null)
            {
                var relTarget = newPartPath.StartsWith("xl/") ? newPartPath["xl/".Length..] : newPartPath;
                wbRel.Root!.Add(new XElement(_nsRel + "Relationship",
                    new XAttribute("Id", newRId),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet"),
                    new XAttribute("Target", relTarget)));
            }
            if (ssIsNew)
            {
                int maxR2 = wbRel.Root!.Elements(_nsRel + "Relationship")
                    .Select(r => { var v = (r.Attribute("Id")?.Value ?? "").Replace("rId", ""); return int.TryParse(v, out var n) ? n : 0; })
                    .DefaultIfEmpty(0).Max();
                wbRel.Root!.Add(new XElement(_nsRel + "Relationship",
                    new XAttribute("Id", $"rId{maxR2 + 1}"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/sharedStrings"),
                    new XAttribute("Target", "sharedStrings.xml")));
            }

            // [Content_Types].xml: Override für neues Sheet / neue sharedStrings ergänzen
            var ct = LoadXml(existZ, "[Content_Types].xml");
            if (oldPartPath == null) // neues Sheet
                ct.Root!.Add(new XElement(_nsCt + "Override",
                    new XAttribute("PartName", "/" + newPartPath),
                    new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")));
            if (ssIsNew)
                ct.Root!.Add(new XElement(_nsCt + "Override",
                    new XAttribute("PartName", "/xl/sharedStrings.xml"),
                    new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sharedStrings+xml")));

            // Output-ZIP schreiben
            var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                { "xl/workbook.xml", "xl/_rels/workbook.xml.rels", "xl/styles.xml", "xl/sharedStrings.xml", "[Content_Types].xml" };
            if (oldPartPath != null) skip.Add(oldPartPath);

            using var outZ = ZipFile.Open(outPath, ZipArchiveMode.Create);
            foreach (var entry in existZ.Entries)
            {
                if (skip.Contains(entry.FullName)) continue;
                var oe = outZ.CreateEntry(entry.FullName, System.IO.Compression.CompressionLevel.Optimal);
                using var src = entry.Open(); using var dst = oe.Open(); src.CopyTo(dst);
            }
            WriteEntry(outZ, "xl/workbook.xml",            XmlBytes(wb));
            WriteEntry(outZ, "xl/_rels/workbook.xml.rels", XmlBytes(wbRel));
            WriteEntry(outZ, "[Content_Types].xml",        XmlBytes(ct));
            WriteEntry(outZ, newPartPath,                  patchedSheet);
            if (mergedStyles != null) WriteEntry(outZ, "xl/styles.xml",       mergedStyles);
            if (mergedSs     != null) WriteEntry(outZ, "xl/sharedStrings.xml", mergedSs);
        }

        private static (byte[]? bytes, Dictionary<int, int> map) MergeSharedStrings(ZipArchive existZ, ZipArchive freshZ)
        {
            var ssMap     = new Dictionary<int, int>();
            var freshEntry = freshZ.GetEntry("xl/sharedStrings.xml");
            if (freshEntry == null) return (null, ssMap);

            XDocument freshSs; using (var s = freshEntry.Open()) freshSs = XDocument.Load(s);
            XDocument existSs;
            var existEntry = existZ.GetEntry("xl/sharedStrings.xml");
            if (existEntry != null) { using var s = existEntry.Open(); existSs = XDocument.Load(s); }
            else existSs = new XDocument(new XElement(_nsWb + "sst",
                new XAttribute("count", "0"), new XAttribute("uniqueCount", "0")));

            var existSiList = existSs.Root!.Elements(_nsWb + "si").ToList();
            int next = existSiList.Count;

            foreach (var (freshSi, freshIdx) in freshSs.Root!.Elements(_nsWb + "si").Select((e, i) => (e, i)))
            {
                int found = -1;
                for (int i = 0; i < existSiList.Count; i++)
                    if (XNode.DeepEquals(existSiList[i], freshSi)) { found = i; break; }

                if (found >= 0)
                    ssMap[freshIdx] = found;
                else
                {
                    var copy = new XElement(freshSi);
                    existSs.Root!.Add(copy);
                    existSiList.Add(copy);
                    ssMap[freshIdx] = next++;
                }
            }
            existSs.Root!.SetAttributeValue("uniqueCount", next);
            existSs.Root!.SetAttributeValue("count", next);

            using var ms = new MemoryStream(); existSs.Save(ms); return (ms.ToArray(), ssMap);
        }

        private static (byte[]? bytes, Dictionary<int, int> map) MergeStyles(ZipArchive existZ, ZipArchive freshZ)
        {
            var styleMap   = new Dictionary<int, int>();
            var freshEntry = freshZ.GetEntry("xl/styles.xml");
            if (freshEntry == null) return (null, styleMap);

            XDocument freshSt; using (var s = freshEntry.Open()) freshSt = XDocument.Load(s);
            XDocument existSt;
            var existEntry = existZ.GetEntry("xl/styles.xml");
            if (existEntry != null) { using var s = existEntry.Open(); existSt = XDocument.Load(s); }
            else { using var s2 = freshEntry.Open(); existSt = XDocument.Load(s2); }

            // numFmts: nach numFmtId, nicht positional
            var numFmtMap = MergeNumFmts(existSt, freshSt);

            // positionale Sub-Listen
            var fontMap   = MergeXmlCollection(existSt, freshSt, _nsWb + "fonts",   _nsWb + "font");
            var fillMap   = MergeXmlCollection(existSt, freshSt, _nsWb + "fills",   _nsWb + "fill");
            var borderMap = MergeXmlCollection(existSt, freshSt, _nsWb + "borders", _nsWb + "border");
            var csxfMap   = MergeXmlCollection(existSt, freshSt, _nsWb + "cellStyleXfs", _nsWb + "xf");

            // cellXfs: Attribute remappen, dann find-or-add
            var existCxfs  = existSt.Root!.Element(_nsWb + "cellXfs")!;
            var freshCxfs  = freshSt.Root?.Element(_nsWb + "cellXfs");
            if (freshCxfs != null)
            {
                var existList = existCxfs.Elements(_nsWb + "xf").ToList();
                int next      = existList.Count;

                foreach (var (freshXf, freshIdx) in freshCxfs.Elements(_nsWb + "xf").Select((e, i) => (e, i)))
                {
                    var remapped = new XElement(freshXf);
                    RemapAttr(remapped, "fontId",   fontMap);
                    RemapAttr(remapped, "fillId",   fillMap);
                    RemapAttr(remapped, "borderId", borderMap);
                    RemapAttr(remapped, "xfId",     csxfMap);
                    RemapAttr(remapped, "numFmtId", numFmtMap);

                    int found = -1;
                    for (int i = 0; i < existList.Count; i++)
                        if (XNode.DeepEquals(existList[i], remapped)) { found = i; break; }

                    if (found >= 0) styleMap[freshIdx] = found;
                    else
                    {
                        var copy = new XElement(remapped);
                        existCxfs.Add(copy); existList.Add(copy);
                        styleMap[freshIdx] = next++;
                    }
                }
                existCxfs.SetAttributeValue("count", existList.Count);
            }

            using var ms = new MemoryStream(); existSt.Save(ms); return (ms.ToArray(), styleMap);
        }

        private static Dictionary<int, int> MergeNumFmts(XDocument existSt, XDocument freshSt)
        {
            var map        = new Dictionary<int, int>();
            var freshColl  = freshSt.Root?.Element(_nsWb + "numFmts");
            if (freshColl == null) return map;

            var existColl = existSt.Root!.Element(_nsWb + "numFmts");
            if (existColl == null)
            {
                existColl = new XElement(_nsWb + "numFmts");
                existSt.Root!.AddFirst(existColl);
            }
            int nextId = existColl.Elements(_nsWb + "numFmt")
                .Select(e => int.TryParse(e.Attribute("numFmtId")?.Value, out var n) ? n : 0)
                .DefaultIfEmpty(163).Max() + 1;

            var existByCode = existColl.Elements(_nsWb + "numFmt")
                .ToDictionary(e => e.Attribute("formatCode")?.Value ?? "", e => int.Parse(e.Attribute("numFmtId")?.Value ?? "0"));

            foreach (var freshFmt in freshColl.Elements(_nsWb + "numFmt"))
            {
                int freshId = int.TryParse(freshFmt.Attribute("numFmtId")?.Value, out var fid) ? fid : 0;
                if (freshId < 164) { map[freshId] = freshId; continue; } // built-in IDs sind universell
                var code = freshFmt.Attribute("formatCode")?.Value ?? "";
                if (existByCode.TryGetValue(code, out var existId)) map[freshId] = existId;
                else
                {
                    existColl.Add(new XElement(_nsWb + "numFmt",
                        new XAttribute("numFmtId", nextId),
                        new XAttribute("formatCode", code)));
                    existByCode[code] = nextId;
                    map[freshId] = nextId++;
                }
            }
            existColl.SetAttributeValue("count", existColl.Elements(_nsWb + "numFmt").Count());
            return map;
        }

        private static Dictionary<int, int> MergeXmlCollection(
            XDocument existDoc, XDocument freshDoc, XName collName, XName elemName)
        {
            var map       = new Dictionary<int, int>();
            var freshColl = freshDoc.Root?.Element(collName);
            if (freshColl == null) return map;
            var existColl = existDoc.Root!.Element(collName);
            if (existColl == null) { existDoc.Root!.Add(new XElement(collName)); existColl = existDoc.Root!.Element(collName)!; }

            var existList = existColl.Elements(elemName).ToList();
            int next      = existList.Count;

            foreach (var (freshEl, freshIdx) in freshColl.Elements(elemName).Select((e, i) => (e, i)))
            {
                int found = -1;
                for (int i = 0; i < existList.Count; i++)
                    if (XNode.DeepEquals(existList[i], freshEl)) { found = i; break; }

                if (found >= 0) map[freshIdx] = found;
                else
                {
                    var copy = new XElement(freshEl);
                    existColl.Add(copy); existList.Add(copy);
                    map[freshIdx] = next++;
                }
            }
            existColl.SetAttributeValue("count", next);
            return map;
        }

        private static void RemapAttr(XElement el, string attr, Dictionary<int, int> map)
        {
            var v = el.Attribute(attr)?.Value;
            if (v != null && int.TryParse(v, out var idx) && map.TryGetValue(idx, out var newIdx))
                el.SetAttributeValue(attr, newIdx);
        }

        private static byte[] PatchSheetXml(byte[] sheetBytes, Dictionary<int, int> styleMap, Dictionary<int, int> ssMap)
        {
            var doc = XDocument.Load(new MemoryStream(sheetBytes));
            foreach (var cell in doc.Descendants(_nsWb + "c"))
            {
                // Style-Index patchen
                var s = cell.Attribute("s")?.Value;
                if (s != null && int.TryParse(s, out var si) && styleMap.TryGetValue(si, out var newSi))
                    cell.SetAttributeValue("s", newSi);

                // SharedString-Index patchen
                if (cell.Attribute("t")?.Value == "s")
                {
                    var vEl = cell.Element(_nsWb + "v");
                    if (vEl != null && int.TryParse(vEl.Value, out var ss) && ssMap.TryGetValue(ss, out var newSs))
                        vEl.Value = newSs.ToString();
                }


            }
            using var ms = new MemoryStream(); doc.Save(ms); return ms.ToArray();
        }

        private static void SaveExcelSafe(ExcelPackage pkg, string targetPath)
        {
            var tmp = targetPath + ".~writing";
            try
            {
                using var ms = new MemoryStream();
                pkg.SaveAs(ms);
                File.WriteAllBytes(tmp, ms.ToArray());
                File.Move(tmp, targetPath, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }
        }

        private static void DumpDebugData(string excelPath,
            List<(MoodleAssignment Assignment, List<MoodleSubmissionRow> Rows)> allData)
        {
            try
            {
                var dumpPath = excelPath + ".debug_dump.json";
                var entries = new List<object>();
                foreach (var (assign, rows) in allData)
                {
                    entries.Add(new
                    {
                        AssignmentId             = assign.Id,
                        AssignmentName           = assign.Name,
                        CourseName               = assign.CourseName,
                        DueDate                  = assign.DueDateUtc?.ToString("o"),
                        AllowSubmissionsFromDate = assign.AllowSubmissionsFromDate,
                        TimeCreated              = assign.TimeCreated,
                        AssignedDate             = assign.AssignedDate?.ToString("o"),
                        Users = rows.Select(row => new
                        {
                            UserId        = row.User.Id,
                            UserName      = row.User.FullName,
                            Status        = row.Status.ToString(),
                            SubmittedAt   = row.SubmittedAtStr,
                            Grade         = row.GradeStr,
                            IsPresent     = row.IsPresentStr,
                        }).ToList()
                    });
                }
                var json = Newtonsoft.Json.JsonConvert.SerializeObject(
                    new { Timestamp = DateTime.Now, ExcelPath = excelPath, Rows = entries },
                    Newtonsoft.Json.Formatting.Indented);
                File.WriteAllText(dumpPath, json);
            }
            catch { }
        }

        // Entfernt Diakritika (č→c, ž→z, ö→o …) und Kommas, normalisiert Leerzeichen.
        private static string NormalizeName(string name)
        {
            var decomposed = name.Normalize(System.Text.NormalizationForm.FormD);
            var sb = new System.Text.StringBuilder(decomposed.Length);
            foreach (char c in decomposed)
                if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) !=
                    System.Globalization.UnicodeCategory.NonSpacingMark)
                    sb.Append(c);
            return sb.ToString()
                     .Normalize(System.Text.NormalizationForm.FormC)
                     .Replace(",", " ")
                     .ToLowerInvariant()
                     .Trim();
        }

        // Versucht einen WebUntis-Anwesenheitseintrag für einen Moodle-User zu finden.
        // Stufen: Exakt → Vor/Nachname-Reihenfolge → Diakritika-normalisiert → Token-Set normalisiert.
        private static bool TryGetAttendance(MoodleUser user,
            Dictionary<string, bool> attendance, out bool isAbsent)
        {
            // Stufe 1: exakter Match (Dictionary ist OrdinalIgnoreCase)
            if (attendance.TryGetValue(user.FullName, out isAbsent)) return true;
            if (attendance.TryGetValue(user.FullNameForwardOrder, out isAbsent)) return true;
            if (attendance.TryGetValue(user.FullNameReverseOrder, out isAbsent)) return true;

            // Stufe 2: normalisierte Token-Mengen (löst Diakritika, Kommas, Reihenfolge)
            var mTokens = NormalizeName(user.FullName)
                              .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                              .ToHashSet();
            if (mTokens.Count == 0) { isAbsent = false; return false; }

            foreach (var kvp in attendance)
            {
                var uTokens = NormalizeName(kvp.Key)
                                  .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                                  .ToHashSet();
                if (mTokens.SetEquals(uTokens))
                {
                    isAbsent = kvp.Value;
                    return true;
                }
            }
            isAbsent = false;
            return false;
        }

        private static void ApplyChangeBorder(ExcelRange cell, System.Drawing.Color color)
        {
            cell.Style.Border.Top.Style    = ExcelBorderStyle.Medium;
            cell.Style.Border.Bottom.Style = ExcelBorderStyle.Medium;
            cell.Style.Border.Left.Style   = ExcelBorderStyle.Medium;
            cell.Style.Border.Right.Style  = ExcelBorderStyle.Medium;
            cell.Style.Border.Top.Color.SetColor(color);
            cell.Style.Border.Bottom.Color.SetColor(color);
            cell.Style.Border.Left.Color.SetColor(color);
            cell.Style.Border.Right.Color.SetColor(color);
            cell.Style.Font.Bold = true;
        }

        private static void StyleHeaderCell(ExcelRange cell,
            System.Drawing.Color bg, System.Drawing.Color fg)
        {
            cell.Style.Font.Bold = true;
            cell.Style.Font.Size = 11;
            cell.Style.Fill.PatternType = ExcelFillStyle.Solid;
            cell.Style.Fill.BackgroundColor.SetColor(bg);
            cell.Style.Font.Color.SetColor(fg);
            cell.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
            cell.Style.VerticalAlignment   = ExcelVerticalAlignment.Center;
        }

        private void WriteAbgabenSheet(ExcelPackage pkg, MoodleAssignment assignment,
            List<MoodleSubmissionRow> rows)
        {
            const string sheetName = "Abgaben";
            ExcelWorksheet ws;
            if (pkg.Workbook.Worksheets.Any(s =>
                    string.Equals(s.Name, sheetName, StringComparison.OrdinalIgnoreCase)))
            {
                ws = pkg.Workbook.Worksheets[sheetName];
                // vorhandene Aufgabe aktualisieren oder neue Sektion anhängen
                UpdateOrAppendAssignment(ws, assignment, rows);
            }
            else
            {
                ws = pkg.Workbook.Worksheets.Add(sheetName);
                WriteAssignmentBlock(ws, 1, assignment, rows);
            }
        }

        private void UpdateOrAppendAssignment(ExcelWorksheet ws,
            MoodleAssignment assignment, List<MoodleSubmissionRow> rows)
        {
            // Suche ob diese Aufgabe schon im Sheet ist (anhand Aufgabenname in Zelle)
            int existingHeaderRow = -1;
            int lastRow = ws.Dimension?.End.Row ?? 0;
            for (int r = 1; r <= lastRow; r++)
            {
                var val = ws.Cells[r, 1].Value?.ToString() ?? "";
                if (val.Contains(assignment.Name, StringComparison.OrdinalIgnoreCase))
                {
                    existingHeaderRow = r;
                    break;
                }
            }

            if (existingHeaderRow > 0)
            {
                // Bereich dieser Aufgabe löschen und neu schreiben
                int blockEnd = existingHeaderRow + 2 + rows.Count;
                for (int r = existingHeaderRow; r <= blockEnd; r++)
                    ws.DeleteRow(existingHeaderRow);
                WriteAssignmentBlock(ws, existingHeaderRow, assignment, rows);
            }
            else
            {
                // Am Ende anhängen (2 Leerzeilen Abstand)
                int startRow = Math.Max(1, (ws.Dimension?.End.Row ?? 0) + 3);
                WriteAssignmentBlock(ws, startRow, assignment, rows);
            }
        }

        private void WriteAssignmentBlock(ExcelWorksheet ws, int startRow,
            MoodleAssignment assignment, List<MoodleSubmissionRow> rows)
        {
            int r = startRow;

            // Zeile 1: Link zur Aufgabe
            var linkCell = ws.Cells[r, 1];
            linkCell.Value = assignment.Name;
            linkCell.Style.Font.Bold = true;
            linkCell.Style.Font.Size = 13;
            linkCell.Style.Font.Color.SetColor(System.Drawing.Color.FromArgb(21, 101, 192));
            ws.Cells[r, 2].Value = assignment.DueDateUtc.HasValue
                ? $"Frist: {assignment.DueDateUtc.Value:dd.MM.yyyy HH:mm}"
                : "Keine Frist";
            ws.Cells[r, 2].Style.Font.Italic = true;
            ws.Cells[r, 2].Style.Font.Color.SetColor(System.Drawing.Color.FromArgb(90, 90, 90));
            r++;

            // Zeile 2: Spaltenheader
            var headers = new[] { "Name", "Status", "Abgabezeitpunkt", "Punkte", "Anwesend" };
            for (int c = 0; c < headers.Length; c++)
            {
                ws.Cells[r, c + 1].Value = headers[c];
                ws.Cells[r, c + 1].Style.Font.Bold = true;
                ws.Cells[r, c + 1].Style.Fill.PatternType = ExcelFillStyle.Solid;
                ws.Cells[r, c + 1].Style.Fill.BackgroundColor
                    .SetColor(System.Drawing.Color.FromArgb(30, 42, 74));
                ws.Cells[r, c + 1].Style.Font.Color.SetColor(System.Drawing.Color.White);
                ws.Cells[r, c + 1].Style.Border.Bottom.Style = ExcelBorderStyle.Thin;
            }
            ws.Cells[r, 4].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
            r++;

            var emptyGradeBg = System.Drawing.Color.FromArgb(255, 253, 230);

            // Datenzeilen
            foreach (var row in rows)
            {
                ws.Cells[r, 1].Value = row.User.FullName;
                ws.Cells[r, 2].Value = $"{row.StatusIcon} {row.StatusLabel}";
                ws.Cells[r, 3].Value = row.SubmittedAtStr;

                var statusColor = row.Status switch
                {
                    SubmissionStatus.OnTime  => System.Drawing.Color.FromArgb(200, 230, 201),
                    SubmissionStatus.Late    => System.Drawing.Color.FromArgb(255, 224, 178),
                    SubmissionStatus.Missing => System.Drawing.Color.FromArgb(255, 205, 210),
                    SubmissionStatus.Draft   => System.Drawing.Color.FromArgb(187, 222, 251),
                    _                        => System.Drawing.Color.White
                };
                ws.Cells[r, 1, r, 3].Style.Fill.PatternType = ExcelFillStyle.Solid;
                ws.Cells[r, 1, r, 3].Style.Fill.BackgroundColor.SetColor(statusColor);

                var gradeStr = row.GradeStr;
                var gCell = ws.Cells[r, 4];
                if (!string.IsNullOrEmpty(gradeStr))
                {
                    gCell.Value = gradeStr;
                    gCell.Style.Font.Bold = true;
                }
                gCell.Style.Fill.PatternType = ExcelFillStyle.Solid;
                gCell.Style.Fill.BackgroundColor.SetColor(
                    string.IsNullOrEmpty(gradeStr) ? emptyGradeBg : statusColor);
                gCell.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;

                var aCell = ws.Cells[r, 5];
                aCell.Value = row.IsPresentStr;
                aCell.Style.Font.Bold = row.IsPresent.HasValue;
                aCell.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                aCell.Style.Fill.PatternType = ExcelFillStyle.Solid;
                var aBg = row.IsPresent switch
                {
                    true  => System.Drawing.Color.FromArgb(200, 230, 201),
                    false => System.Drawing.Color.FromArgb(255, 205, 210),
                    null  => System.Drawing.Color.White
                };
                aCell.Style.Fill.BackgroundColor.SetColor(aBg);

                // Gesamte Zeile ausblenden wenn Anwesenheit unbekannt (nicht in WebUntis)
                if (!row.IsPresent.HasValue)
                {
                    var dimRange = ws.Cells[r, 1, r, 5];
                    dimRange.Style.Font.Color.SetColor(System.Drawing.Color.FromArgb(180, 180, 180));
                    dimRange.Style.Font.Bold = false;
                    dimRange.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    dimRange.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.FromArgb(238, 238, 238));
                }

                r++;
            }

            // Spaltenbreiten
            ws.Column(1).Width = 28;
            ws.Column(2).Width = 14;
            ws.Column(3).Width = 20;
            ws.Column(4).Width = 10;
            ws.Column(5).Width = 10;
        }

        private void SetLoading(bool loading)
        {
            LoadingOverlay.IsVisible = loading;
            LoadBtn.IsEnabled   = !loading;
            CourseCombo.IsEnabled = !loading;
            AssignCombo.IsEnabled = !loading;
        }
    }
}
