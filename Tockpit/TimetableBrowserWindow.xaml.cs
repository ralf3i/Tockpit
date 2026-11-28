using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace Tockpit
{
    // Stundenplan-Browser: links eine beliebige Klasse wählen (alle Klassen der Schule,
    // wie bei der Vergleichs-Überlagerung über getKlassen/getTeachers — siehe
    // WebUntisService.GetOverlayCandidatesAsync), rechts deren Wochenstundenplan mit
    // Fach (Kürzel + Langname), Lehrer (Kürzel + Vollname), Raum und Art/Status je Stunde.
    // Logik (Fehlerbehandlung am Schuljahresrand, Wochen-Navigation) analog MainWindow;
    // Perioden-Raster/Doppelstunden-Zusammenführung wird direkt von dort übernommen
    // (MainWindow.SchoolPeriods/MergeAdjacentLessons/PeriodNrForStart, internal static).
    public partial class TimetableBrowserWindow : Window
    {
        private readonly WebUntisService _service;
        private readonly WerkstaetteDirectory _werkstaette;
        private List<UntisElement> _allClasses = new();
        private List<UntisElement> _myClasses = new(); // Teilmenge von _allClasses: eigene Klassen für Schnellzugriff
        private Dictionary<int, string> _teacherMap = new(); // Lehrer-Id -> Vollname (Nachname Vorname)
        private UntisElement? _selectedClass;
        private DateTime _currentWeekStart;
        private List<WebUntisLesson> _lastLessons = new();
        private static readonly CultureInfo De = new("de-AT");
        private bool _loaded;

        // Optionale Prüfungs-Einblendung (analog ExamCalendarWindow "Nur meine"/"Alle"):
        // "Nur meine" lädt einmal die eigenen Prüfungen des Schuljahres (GetExamsAsync) und
        // filtert nach Klassenname; "Alle" braucht GetClassExamsAsync, das nur für Klassen
        // funktioniert, die der Lehrer selbst unterrichtet (_classExamLessons in
        // WebUntisService, aufgebaut über GetTeacherClassesAsync in LoadClassesAsync) —
        // für fremde Klassen bleibt die Liste dann einfach leer.
        private List<ExamInfo>? _myExamsCache;
        private readonly Dictionary<int, List<ExamInfo>> _classExamsCache = new();
        private List<ExamInfo> _activeExams = new();

        public TimetableBrowserWindow(WebUntisService service, WerkstaetteDirectory werkstaette)
        {
            InitializeComponent();
            _service = service;
            _werkstaette = werkstaette;
            _currentWeekStart = GetMonday(DateTime.Today);
            Loaded += async (_, _) => { _loaded = true; await LoadClassesAsync(); };
        }

        private static DateTime GetMonday(DateTime d) => d.AddDays(-(((int)d.DayOfWeek + 6) % 7)).Date;

        private static int GetWeekNumber(DateTime d) =>
            CultureInfo.CurrentCulture.Calendar.GetWeekOfYear(d, CalendarWeekRule.FirstFourDayWeek, DayOfWeek.Monday);

        // ── Laden ────────────────────────────────────────────────────────────

        private async Task LoadClassesAsync()
        {
            try
            {
                await _service.EnsureSessionAsync();
                var candidatesTask = _service.GetOverlayCandidatesAsync();
                var myClassesTask = _service.GetTeacherClassesAsync();
                await Task.WhenAll(candidatesTask, myClassesTask);
                var candidates = candidatesTask.Result;

                _allClasses = candidates.Where(c => c.Type == 1)
                    .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
                _teacherMap = candidates.Where(c => c.Type == 2)
                    .ToDictionary(c => c.Id, c => c.LongName);

                // Eigene Klassen für den Schnellzugriff — dieselben Objekte wie in _allClasses
                // (Referenzgleichheit nötig, damit ClassListBox.SelectedItem = ... beim Klick
                // auf einen Chip die richtige Zeile markiert).
                var myIds = myClassesTask.Result.Select(c => c.Id).ToHashSet();
                _myClasses = _allClasses.Where(c => myIds.Contains(c.Id)).ToList();

                ClassLoadingText.IsVisible = false;
                FillClassList();
                FillMyClasses();
            }
            catch (Exception ex)
            {
                ClassLoadingText.Text = "Klassen konnten nicht geladen werden.";
                await DialogHelper.ShowErrorAsync(this, $"Fehler beim Laden: {ex.Message}");
            }
        }

        private void FillClassList()
        {
            var filter = (ClassSearchBox.Text ?? "").Trim();
            ClassListBox.ItemsSource = _allClasses
                .Where(c => filter.Length == 0 || c.Display.Contains(filter, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        // Kleine Chips für die eigenen Klassen, oberhalb der Suche — schneller Zugriff
        // ohne erst tippen zu müssen; die gerade gewählte Klasse ist hervorgehoben.
        private void FillMyClasses()
        {
            MyClassesWrap.Children.Clear();
            foreach (var cls in _myClasses)
            {
                bool selected = _selectedClass?.Id == cls.Id;
                var chip = new Border
                {
                    Background = new SolidColorBrush(selected ? Color.FromRgb(79, 142, 247) : Color.FromRgb(234, 241, 252)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(79, 142, 247)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(14),
                    Padding = new Thickness(10, 5, 10, 5),
                    Margin = new Thickness(0, 0, 6, 6),
                    Cursor = new Cursor(StandardCursorType.Hand),
                    Child = new TextBlock
                    {
                        Text = cls.Name, FontSize = 12, FontWeight = FontWeight.SemiBold,
                        Foreground = new SolidColorBrush(selected ? Colors.White : Color.FromRgb(30, 42, 74))
                    }
                };
                ToolTip.SetTip(chip, cls.Display);
                var captured = cls;
                chip.PointerReleased += (_, e) => { if (e.InitialPressMouseButton == MouseButton.Left) SelectClass(captured); };
                MyClassesWrap.Children.Add(chip);
            }
            MyClassesPanel.IsVisible = _myClasses.Count > 0;
        }

        private void ClassSearchBox_TextChanged(object? sender, TextChangedEventArgs e)
        {
            if (_loaded) FillClassList();
        }

        private async void ClassListBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (ClassListBox.SelectedItem is not UntisElement cls) return;
            await ApplySelectedClassAsync(cls);
        }

        // Klick auf einen "Meine Klassen"-Chip: Auswahl in der Suchliste synchronisieren,
        // das löst ClassListBox_SelectionChanged aus — außer die Klasse ist schon gewählt
        // (dann feuert kein SelectionChanged, da sich an der Auswahl nichts ändert).
        private async void SelectClass(UntisElement cls)
        {
            if (_selectedClass?.Id == cls.Id) return;
            ClassSearchBox.Text = "";
            FillClassList();
            ClassListBox.SelectedItem = _allClasses.FirstOrDefault(c => c.Id == cls.Id);
            if (_selectedClass?.Id != cls.Id) await ApplySelectedClassAsync(cls);
        }

        private async Task ApplySelectedClassAsync(UntisElement cls)
        {
            _selectedClass = cls;
            SelectedClassLabel.Text = cls.Display;
            NoClassHint.IsVisible = false;
            FillMyClasses();
            await RefreshExamsAsync();
            await LoadWeekAsync(_currentWeekStart);
        }

        // ── Prüfungen (optional) ─────────────────────────────────────────────

        private async void ShowExamsCheck_Changed(object? sender, RoutedEventArgs e)
        {
            if (!_loaded) return;
            bool on = ShowExamsCheck.IsChecked == true;
            ExamMineBtn.IsEnabled = on;
            ExamAllBtn.IsEnabled = on;
            await RefreshExamsAsync();
            BuildGrid(_lastLessons, _currentWeekStart);
        }

        private async void ExamScope_Changed(object? sender, RoutedEventArgs e)
        {
            if (!_loaded || ShowExamsCheck.IsChecked != true) return;
            await RefreshExamsAsync();
            BuildGrid(_lastLessons, _currentWeekStart);
        }

        private async Task RefreshExamsAsync()
        {
            _activeExams = new();
            if (ShowExamsCheck.IsChecked != true || _selectedClass == null) return;

            LoadingOverlay.IsVisible = true;
            try
            {
                await _service.EnsureSessionAsync();
                if (ExamAllBtn.IsChecked == true)
                {
                    if (!_classExamsCache.TryGetValue(_selectedClass.Id, out var exams))
                    {
                        exams = await _service.GetClassExamsAsync(new ClassInfo { Id = _selectedClass.Id, Name = _selectedClass.Name });
                        _classExamsCache[_selectedClass.Id] = exams;
                    }
                    _activeExams = exams;
                }
                else
                {
                    _myExamsCache ??= await _service.GetExamsAsync();
                    var clsName = _selectedClass.Name;
                    _activeExams = _myExamsCache
                        .Where(ex => ex.Classes.Any(c => string.Equals(c.Name, clsName, StringComparison.OrdinalIgnoreCase)))
                        .ToList();
                }
            }
            catch { _activeExams = new(); }
            finally { LoadingOverlay.IsVisible = false; }
        }

        // Date+Klasse allein reicht nicht: eine Klasse hat an einem Tag meist mehrere
        // verschiedene Fächer/Stunden, und ohne Fach-Abgleich würde eine einzelne Prüfung
        // alle Stunden dieses Tages als "Prüfung" markieren. Zusätzlich das Fach vergleichen
        // (ExamInfo.SubjectName vs. der Stunden-Kurzbezeichnungen) behebt das.
        private ExamInfo? GetExamForLesson(WebUntisLesson lesson)
        {
            if (_activeExams.Count == 0) return null;
            var lessonDate = lesson.ParsedDate.Date;
            var lessonClassIds = lesson.Classes.Select(c => c.Id).Where(id => id > 0).ToHashSet();
            var lessonClassNames = lesson.Classes.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var lessonSubjectNames = lesson.Subjects.Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return _activeExams.FirstOrDefault(e =>
                e.Date.Date == lessonDate &&
                e.Classes.Any(ec =>
                    (ec.Id > 0 && lessonClassIds.Contains(ec.Id)) ||
                    lessonClassNames.Contains(ec.Name)) &&
                (string.IsNullOrEmpty(e.SubjectName) || lessonSubjectNames.Contains(e.SubjectName)));
        }

        private async void PrevWeekBtn_Click(object? sender, RoutedEventArgs e)
        { _currentWeekStart = _currentWeekStart.AddDays(-7); await LoadWeekAsync(_currentWeekStart); }

        private async void NextWeekBtn_Click(object? sender, RoutedEventArgs e)
        { _currentWeekStart = _currentWeekStart.AddDays(7); await LoadWeekAsync(_currentWeekStart); }

        private async void TodayBtn_Click(object? sender, RoutedEventArgs e)
        { _currentWeekStart = GetMonday(DateTime.Today); await LoadWeekAsync(_currentWeekStart); }

        private async Task LoadWeekAsync(DateTime weekStart)
        {
            WeekLabel.Text = $"KW {GetWeekNumber(weekStart)}  {weekStart:dd.MM.} – {weekStart.AddDays(4):dd.MM.yyyy}";
            if (_selectedClass == null) return;
            // Schnappschuss: wird am Ende mit dem dann aktuellen Zustand verglichen, damit eine
            // spaeter gestartete, aber schneller fertige Anfrage (anderer Klick auf eine andere
            // Klasse/Woche) nicht von dieser langsameren, aelteren Anfrage ueberschrieben wird.
            var requestedClassId = _selectedClass.Id;

            LoadingOverlay.IsVisible = true;
            try
            {
                if (!await _service.EnsureSessionAsync())
                {
                    await DialogHelper.ShowMessageAsync(this, "Sitzung abgelaufen – bitte das Hauptfenster neu anmelden.", "Hinweis", DialogIcon.Warning);
                    return;
                }
                var lessons = await _service.GetTimetableForElementAsync(requestedClassId, 1, weekStart, weekStart.AddDays(4));
                if (_selectedClass?.Id != requestedClassId || _currentWeekStart != weekStart) return;
                NoDataText.IsVisible = false;
                _lastLessons = lessons;
                BuildGrid(lessons, weekStart);
            }
            catch (Exception ex) when (ex.Message.Contains("school year", StringComparison.OrdinalIgnoreCase))
            {
                // Unterrichtsfreie Zeit außerhalb eines Schuljahres (z.B. Sommerferien) —
                // kein echter Fehler, einfach "Keine Daten" statt Popup (analog MainWindow.LoadWeekAsync).
                if (_selectedClass?.Id != requestedClassId || _currentWeekStart != weekStart) return;
                TimetableGrid.Children.Clear();
                TimetableGrid.RowDefinitions.Clear();
                TimetableGrid.ColumnDefinitions.Clear();
                NoDataText.IsVisible = true;
                _lastLessons = new();
            }
            catch (Exception ex)
            {
                await DialogHelper.ShowErrorAsync(this, $"Fehler: {ex.Message}");
            }
            finally
            {
                if (_selectedClass?.Id == requestedClassId && _currentWeekStart == weekStart)
                    LoadingOverlay.IsVisible = false;
            }
        }

        // ── Raster ───────────────────────────────────────────────────────────

        private void BuildGrid(List<WebUntisLesson> lessons, DateTime weekStart)
        {
            TimetableGrid.Children.Clear();
            TimetableGrid.RowDefinitions.Clear();
            TimetableGrid.ColumnDefinitions.Clear();

            var periods = MainWindow.SchoolPeriods;

            TimetableGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
            for (int i = 0; i < 5; i++)
                TimetableGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            TimetableGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            foreach (var _ in periods)
                TimetableGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = 64 });

            var workDays = Enumerable.Range(0, 5).Select(i => weekStart.AddDays(i)).ToList();

            var corner = new Border { Background = new SolidColorBrush(Color.FromRgb(240, 243, 250)) };
            Grid.SetRow(corner, 0); Grid.SetColumn(corner, 0);
            TimetableGrid.Children.Add(corner);

            for (int col = 0; col < 5; col++)
            {
                var day = workDays[col];
                bool isToday = day.Date == DateTime.Today;
                var hdr = new Border
                {
                    Background = new SolidColorBrush(isToday ? Color.FromRgb(79, 142, 247) : Color.FromRgb(240, 243, 250)),
                    Margin = new Thickness(2, 0, 2, 4),
                    Padding = new Thickness(0, 6, 0, 6),
                    CornerRadius = new CornerRadius(6, 6, 0, 0)
                };
                var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                sp.Children.Add(new TextBlock
                {
                    Text = day.ToString("dddd", De), FontSize = 12, FontWeight = FontWeight.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Foreground = isToday ? Brushes.White : new SolidColorBrush(Color.FromRgb(30, 42, 74))
                });
                sp.Children.Add(new TextBlock
                {
                    Text = day.ToString("dd.MM."), FontSize = 11,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Foreground = isToday ? Brushes.White : new SolidColorBrush(Color.FromRgb(100, 120, 160))
                });
                hdr.Child = sp;
                Grid.SetRow(hdr, 0); Grid.SetColumn(hdr, col + 1);
                TimetableGrid.Children.Add(hdr);
            }

            for (int i = 0; i < periods.Length; i++)
            {
                var (nr, start, end) = periods[i];
                var cell = new Border
                {
                    BorderBrush = new SolidColorBrush(Color.FromRgb(230, 234, 242)),
                    BorderThickness = new Thickness(0, 1, 1, 0)
                };
                var sp = new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(2, 6, 2, 0)
                };
                sp.Children.Add(new TextBlock { Text = $"{nr}.", FontSize = 12, FontWeight = FontWeight.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center, Foreground = new SolidColorBrush(Color.FromRgb(79, 130, 200)) });
                sp.Children.Add(new TextBlock { Text = $"{start / 100:D2}:{start % 100:D2}", FontSize = 9,
                    HorizontalAlignment = HorizontalAlignment.Center, Foreground = new SolidColorBrush(Color.FromRgb(130, 155, 195)) });
                sp.Children.Add(new TextBlock { Text = $"{end / 100:D2}:{end % 100:D2}", FontSize = 9,
                    HorizontalAlignment = HorizontalAlignment.Center, Foreground = new SolidColorBrush(Color.FromRgb(130, 155, 195)) });
                cell.Child = sp;
                Grid.SetRow(cell, i + 1); Grid.SetColumn(cell, 0);
                TimetableGrid.Children.Add(cell);
            }

            // Perioden-Nr. -> Grid-Zeile (1-basiert nach der Headerzeile); über den Index
            // statt der Nummer selbst, damit es auch robust bleibt, falls SchoolPeriods
            // einmal nicht lückenlos bei 1 beginnt.
            var rowOfNr = periods.Select((p, idx) => (p.nr, row: idx + 1)).ToDictionary(x => x.nr, x => x.row);
            int ResolveRow(int hhmm)
            {
                var nr = MainWindow.PeriodNrForStart(hhmm);
                if (nr.HasValue && rowOfNr.TryGetValue(nr.Value, out var r)) return r;
                if (MainWindow.ToMin(hhmm) <= MainWindow.ToMin(periods[0].start)) return 1;
                if (MainWindow.ToMin(hhmm) >= MainWindow.ToMin(periods[^1].end)) return periods.Length;
                return periods
                    .Select((p, idx) => (idx, dist: Math.Abs(MainWindow.ToMin(hhmm) - MainWindow.ToMin(p.start))))
                    .OrderBy(x => x.dist).First().idx + 1;
            }

            for (int col = 0; col < 5; col++)
            {
                var day = workDays[col];
                var dayLessons = lessons.Where(l => l.ParsedDate.Date == day.Date).OrderBy(l => l.StartTime).ToList();
                var groups = MainWindow.MergeAdjacentLessons(dayLessons);
                var buckets = groups.GroupBy(g => ResolveRow(g.First().StartTime));
                foreach (var bucket in buckets)
                {
                    var groupList = bucket.ToList();
                    int startRow = bucket.Key;
                    int endRow = groupList.Max(g => ResolveRow(g.Last().StartTime));
                    int rowSpan = Math.Max(1, endRow - startRow + 1);

                    Control content;
                    if (groupList.Count == 1)
                        content = CreateLessonCard(groupList[0]);
                    else
                    {
                        // Parallel laufende Gruppen derselben Klasse zur selben Zeit
                        // (z.B. Teilungsgruppen) nebeneinander in dieselbe Zelle.
                        var ug = new UniformGrid { Columns = groupList.Count };
                        foreach (var g in groupList) ug.Children.Add(CreateLessonCard(g));
                        content = ug;
                    }
                    Grid.SetRow(content, startRow); Grid.SetRowSpan(content, rowSpan); Grid.SetColumn(content, col + 1);
                    TimetableGrid.Children.Add(content);
                }
            }
        }

        private Border CreateLessonCard(List<WebUntisLesson> group)
        {
            var first = group[0];
            bool cancelled = group.All(l => l.Code == 1);
            bool irregular = !cancelled && group.Any(l => l.Code != 0);
            bool isWerkstaette = _werkstaette.IsWerkstaette(first.Teachers.Select(t => t.Name)) == true;
            var exam = GetExamForLesson(first);

            // Status (Entfall/Vertretung) hat Vorrang vor der Werkstätte/Theorie-Einfärbung,
            // da er dringlicher ist; sonst Türkis für Werkstätte, Blau für Theorie/Unterricht.
            Color stripeColor = cancelled ? Color.FromRgb(192, 57, 43)
                               : irregular ? Color.FromRgb(230, 126, 34)
                               : isWerkstaette ? Color.FromRgb(0, 137, 123)
                               : Color.FromRgb(79, 142, 247);
            var cardBg = Color.FromArgb(18, stripeColor.R, stripeColor.G, stripeColor.B);

            var outer = new Border
            {
                CornerRadius = new CornerRadius(8),
                Margin = new Thickness(2),
                Background = new SolidColorBrush(cardBg),
                BorderBrush = new SolidColorBrush(Color.FromArgb(60, stripeColor.R, stripeColor.G, stripeColor.B)),
                BorderThickness = new Thickness(1)
            };
            if (exam != null)
            {
                outer.BorderBrush = new SolidColorBrush(Color.FromRgb(210, 95, 15));
                outer.BorderThickness = new Thickness(2);
            }

            var ig = new Grid();
            ig.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
            ig.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var stripe = new Border { Background = new SolidColorBrush(stripeColor), CornerRadius = new CornerRadius(8, 0, 0, 8) };
            Grid.SetColumn(stripe, 0);
            ig.Children.Add(stripe);

            var content = new StackPanel { Margin = new Thickness(7, 5, 7, 5) };
            Grid.SetColumn(content, 1);
            ig.Children.Add(content);

            var fgMain = new SolidColorBrush(cancelled ? Color.FromRgb(140, 145, 155) : Color.FromRgb(20, 30, 60));
            var fgSub = new SolidColorBrush(cancelled ? Color.FromRgb(160, 165, 175) : Color.FromRgb(60, 80, 120));

            var subjShort = string.Join(" / ", first.Subjects.Select(s => s.Name));
            var subjLong = string.Join(", ", first.Subjects.Select(s => s.LongName).Where(n => !string.IsNullOrEmpty(n)));
            content.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(subjShort) ? "—" : subjShort,
                FontSize = 13, FontWeight = FontWeight.Bold, Foreground = fgMain,
                TextDecorations = cancelled ? TextDecorations.Strikethrough : null,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (!string.IsNullOrEmpty(subjLong))
                content.Children.Add(new TextBlock { Text = subjLong, FontSize = 10, Foreground = fgSub, TextWrapping = TextWrapping.Wrap });

            var teacherText = string.Join(", ", first.Teachers.Select(t =>
                _teacherMap.TryGetValue(t.Id, out var full) && !string.IsNullOrEmpty(full) ? $"{t.Name} ({full})" : t.Name));
            if (!string.IsNullOrEmpty(teacherText))
                content.Children.Add(new TextBlock { Text = "👤 " + teacherText, FontSize = 10.5, Foreground = fgSub,
                    Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap });

            var roomText = string.Join(", ", first.Rooms.Select(r => r.Name));
            if (!string.IsNullOrEmpty(roomText))
                content.Children.Add(new TextBlock { Text = "📍 " + roomText, FontSize = 10.5, Foreground = fgSub,
                    Margin = new Thickness(0, 2, 0, 0) });

            if (first.Classes.Count > 1)
                content.Children.Add(new TextBlock
                {
                    Text = "Klassen: " + string.Join(", ", first.Classes.Select(c => c.Name)),
                    FontSize = 9.5, FontStyle = FontStyle.Italic, Foreground = fgSub,
                    Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap
                });

            var statusParts = new List<string>();
            if (cancelled) statusParts.Add("Entfall");
            else if (irregular) statusParts.Add("Vertretung/Änderung");
            statusParts.Add(LessonTypeLabel(first.LessonType));
            var wsLabel = _werkstaette.Label(first.Teachers.Select(t => t.Name));
            if (!string.IsNullOrEmpty(wsLabel)) statusParts.Add(wsLabel);
            content.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", statusParts), FontSize = 9.5, FontWeight = FontWeight.SemiBold,
                Foreground = new SolidColorBrush(stripeColor), Margin = new Thickness(0, 4, 0, 0)
            });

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
                    Width = 22, Height = 17,
                    CornerRadius = new CornerRadius(0, 7, 0, 7),
                    Background = new SolidColorBrush(badgeRgb),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Child = new TextBlock
                    {
                        Text = badgeText, FontSize = 9, FontWeight = FontWeight.Bold,
                        Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                Grid.SetColumnSpan(examBadge, 2);
                ig.Children.Add(examBadge);
            }

            outer.Child = ig;
            ToolTip.SetTip(outer, BuildTooltip(group, cancelled, irregular, exam));
            return outer;
        }

        private string BuildTooltip(List<WebUntisLesson> group, bool cancelled, bool irregular, ExamInfo? exam)
        {
            var first = group[0]; var last = group[^1];
            var subj = string.Join(", ", first.Subjects.Select(s => string.IsNullOrEmpty(s.LongName) ? s.Name : $"{s.Name} – {s.LongName}"));
            var teachers = string.Join(", ", first.Teachers.Select(t =>
                _teacherMap.TryGetValue(t.Id, out var full) && !string.IsNullOrEmpty(full) ? $"{t.Name} ({full})" : t.Name));
            var rooms = string.Join(", ", first.Rooms.Select(r => r.Name));
            var classes = string.Join(", ", first.Classes.Select(c => c.Name));
            var status = cancelled ? "Entfall" : irregular ? "Vertretung/Änderung" : "Normal";
            var wsLabel = _werkstaette.Label(first.Teachers.Select(t => t.Name));
            var tooltip = $"{first.ParsedDate:dddd, dd.MM.yyyy}, {first.ParsedStart:hh\\:mm}–{last.ParsedEnd:hh\\:mm}\n" +
                   $"Fach: {subj}\nLehrer: {teachers}\nRaum: {rooms}\nKlassen: {classes}\n" +
                   $"Art: {LessonTypeLabel(first.LessonType)}  ·  Status: {status}" +
                   (string.IsNullOrEmpty(wsLabel) ? "" : $"  ·  {wsLabel}");
            if (exam != null)
            {
                var examLabel = string.IsNullOrEmpty(exam.ExamType) ? "Prüfung" : exam.ExamType;
                tooltip += $"\n\n📝 Prüfung: {examLabel}" +
                           (exam.StartTime > 0 ? $"  {exam.ParsedStart:hh\\:mm}–{exam.ParsedEnd:hh\\:mm}" : "");
            }
            return tooltip;
        }

        private static string LessonTypeLabel(string lstype) => lstype switch
        {
            "ls" or "" => "Unterricht",
            "oh" => "Sprechstunde",
            "bs" => "Pausenaufsicht",
            _ => lstype
        };

        // ── CSV-Export ───────────────────────────────────────────────────────

        private async void ExportCsvBtn_Click(object? sender, RoutedEventArgs e)
        {
            if (_selectedClass == null)
            {
                await DialogHelper.ShowMessageAsync(this, "Bitte zuerst links eine Klasse auswählen.", "Hinweis");
                return;
            }
            var cls = _selectedClass;

            DateTime defaultTo;
            try { (_, defaultTo) = await _service.GetCurrentSchoolYearRangeAsync(); }
            catch { defaultTo = _currentWeekStart.AddMonths(3); }
            var rangeDlg = new ExportRangeWindow(_currentWeekStart, defaultTo);
            if (!await rangeDlg.ShowDialog<bool>(this)) return;

            ExportCsvBtn.IsEnabled = false;
            LoadingOverlay.IsVisible = true;
            try
            {
                await _service.EnsureSessionAsync();
                var lessons = await FetchLessonsChunkedAsync(cls.Id, rangeDlg.From, rangeDlg.To);

                var fileName = await DialogHelper.PickSaveFileAsync(this, "Stundenplan als CSV exportieren",
                    $"Stundenplan_{SanitizeFileName(cls.Name)}_{rangeDlg.From:yyyyMMdd}-{rangeDlg.To:yyyyMMdd}.csv",
                    ("CSV-Datei", new[] { "csv" }));
                if (fileName == null) return;

                WriteTimetableCsv(fileName, lessons);
                await DialogHelper.ShowMessageAsync(this, $"{lessons.Count} Stunde{(lessons.Count != 1 ? "n" : "")} exportiert nach:\n{fileName}",
                    "Export erfolgreich");
            }
            catch (Exception ex) when (ex.Message.Contains("school year", StringComparison.OrdinalIgnoreCase))
            {
                await DialogHelper.ShowMessageAsync(this, "Der gewählte Zeitraum verlässt das aktuelle Schuljahr bzw. überschneidet zwei Schuljahre. " +
                    "Bitte den Zeitraum entsprechend einschränken.", "Hinweis", DialogIcon.Warning);
            }
            catch (Exception ex)
            {
                await DialogHelper.ShowErrorAsync(this, $"Export fehlgeschlagen:\n{ex.Message}");
            }
            finally
            {
                ExportCsvBtn.IsEnabled = true;
                LoadingOverlay.IsVisible = false;
            }
        }

        // Analog GetSchoolYearLessonsAsync: monatsweise statt in einem großen Request,
        // damit auch ein ganzes Schuljahr als Zeitraum nicht an einer zu großen Antwort scheitert.
        private async Task<List<WebUntisLesson>> FetchLessonsChunkedAsync(int classId, DateTime start, DateTime end)
        {
            var all = new List<WebUntisLesson>();
            var cursor = start.Date;
            while (cursor <= end.Date)
            {
                var chunkEnd = new DateTime(cursor.Year, cursor.Month, DateTime.DaysInMonth(cursor.Year, cursor.Month));
                if (chunkEnd > end.Date) chunkEnd = end.Date;
                var lessons = await _service.GetTimetableForElementAsync(classId, 1, cursor, chunkEnd);
                all.AddRange(lessons);
                cursor = chunkEnd.AddDays(1);
            }
            return all.OrderBy(l => l.Date).ThenBy(l => l.StartTime).ToList();
        }

        private void WriteTimetableCsv(string path, List<WebUntisLesson> lessons)
        {
            var rows = new List<string>
            {
                CsvUtil.Row("Datum", "Wochentag", "Start", "Ende", "Klassen",
                    "Fach-Kürzel", "Fach-Name", "Lehrer-Kürzel", "Lehrer-Name", "Raum", "Art", "Status", "Werkstätte/Theorie")
            };
            foreach (var l in lessons)
            {
                var teacherFull = string.Join(", ", l.Teachers.Select(t => _teacherMap.TryGetValue(t.Id, out var f) ? f : ""));
                rows.Add(CsvUtil.Row(
                    l.ParsedDate.ToString("dd.MM.yyyy"),
                    l.ParsedDate.ToString("dddd", De),
                    l.ParsedStart.ToString("hh\\:mm"),
                    l.ParsedEnd.ToString("hh\\:mm"),
                    string.Join(", ", l.Classes.Select(c => c.Name)),
                    string.Join("/", l.Subjects.Select(s => s.Name)),
                    string.Join(", ", l.Subjects.Select(s => s.LongName).Where(n => !string.IsNullOrEmpty(n))),
                    string.Join(", ", l.Teachers.Select(t => t.Name)),
                    teacherFull,
                    string.Join(", ", l.Rooms.Select(r => r.Name)),
                    LessonTypeLabel(l.LessonType),
                    l.Code == 1 ? "Entfall" : l.Code == 2 ? "Vertretung/Änderung" : "Normal",
                    _werkstaette.Label(l.Teachers.Select(t => t.Name))));
            }
            CsvUtil.WriteFile(path, rows);
        }

        private static string SanitizeFileName(string name) =>
            string.Concat(name.Select(c => System.IO.Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
    }
}
