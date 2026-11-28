using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Tockpit
{
    // Prüfungskalender (inkl. der früheren "Freie Tage"):
    // - links die eigenen Klassen zum Anhaken (beim Öffnen alle), darunter
    //   "Nur meine" (GetExamsAsync) vs. "Alle" (GetClassExamsAsync, alle Lehrer der
    //   angehakten Klassen; eigene — auch vom Kollegen bei Team-Teaching eingetragene —
    //   fett/dunkelrot mit ★)
    // - oben Monat (Mo–Fr; Tage mit Prüfung grau, ohne Prüfung grün, z.B. zur Planung
    //   von Exkursionen) vs. Liste. Beide scrollen vertikal und zeichnen nur die
    //   sichtbaren Monate (LazyMonths); Klick auf einen Tag springt in die Liste.
    public partial class ExamCalendarWindow : Window
    {
        private readonly WebUntisService _service;
        private List<ExamInfo> _myExams;
        private HashSet<(int, DateTime)> _myKeys = new();
        private HashSet<(int, DateTime)> _teamKeys = new(); // Team-Teaching-Prüfungen (vom Kollegen eingetragen)
        private readonly Dictionary<int, Task<List<ExamInfo>>> _examsByClass = new();
        private readonly List<(ClassInfo cls, CheckBox box)> _classBoxes = new();
        private HashSet<DateTime> _freeDays = new();
        private DateTime _syStart, _syEnd;
        // Monats- und Listenansicht zeichnen jeweils nur so viele Monate wie sichtbar,
        // weitere werden beim Scrollen angehängt/vorangestellt (LazyMonths, unten)
        private LazyMonths _monthLazy = null!;
        private LazyMonths _listLazy = null!;
        private Dictionary<DateTime, List<ExamInfo>> _examsByDay = new();
        private List<ExamInfo> _shownExams = new();
        private readonly Dictionary<DateTime, Control> _listDayHeaders = new();
        private bool _showFree;
        private int _pendingLoads;
        private readonly System.Threading.SemaphoreSlim _loadLimit = new(4);
        private readonly bool _ready;
        private bool _monthView = true;
        private DateTime? _jumpDate;          // Ziel-Tag beim Sprung Monat → Liste (blau umrandet)
        private bool _bulkToggle; // unterdrückt Einzel-Events bei "Alle"/"Keine"
        private static readonly CultureInfo De = new("de-AT");

        public event Action<List<ExamInfo>>? ExamsRefreshed;

        public ExamCalendarWindow(WebUntisService service, List<ExamInfo> initialExams)
        {
            InitializeComponent();
            _service = service;
            _myExams = initialExams;
            UpdateMyKeys();
            BuildWeekdayHeader();
            _monthLazy = new LazyMonths(this, MonthsStack, MonthScroller, CreateMonthBlock);
            _listLazy = new LazyMonths(this, ExamList, ExamScroller, CreateListMonthBlock);
            _ready = true;
            Rebuild();
            Loaded += async (_, _) => await LoadClassesAsync();
        }

        private void UpdateMyKeys() =>
            _myKeys = _myExams.Select(e => (e.ExamId, e.Date.Date)).ToHashSet();

        private bool AllMode => AllTeachersBtn.IsChecked == true;

        // ── Laden ────────────────────────────────────────────────────────────

        private async Task LoadClassesAsync()
        {
            try
            {
                await _service.EnsureSessionAsync();
                (_syStart, _syEnd) = await _service.GetCurrentSchoolYearRangeAsync();
                var classesTask = _service.GetTeacherClassesAsync();
                var freeTask = _service.GetSchoolFreeDaysAsync();
                await Task.WhenAll(classesTask, freeTask);
                _freeDays = freeTask.Result;

                ClassList.Children.Clear();
                foreach (var cls in classesTask.Result)
                {
                    var box = new CheckBox
                    {
                        IsChecked = true, // standardmäßig alle Klassen
                        Content = cls.Name,
                        FontSize = 13,
                        Foreground = new SolidColorBrush(Color.FromRgb(30, 42, 74)),
                        Margin = new Thickness(0, 3, 0, 3)
                    };
                    var c = cls;
                    box.IsCheckedChanged += async (_, _) =>
                    {
                        if (_bulkToggle) return;
                        if (box.IsChecked == true) await ClassToggledAsync(c);
                        else Rebuild();
                    };
                    ClassList.Children.Add(box);
                    _classBoxes.Add((cls, box));
                }
                if (_classBoxes.Count == 0)
                    ClassList.Children.Add(new TextBlock { Text = "Keine Klassen gefunden", FontSize = 11,
                        Foreground = new SolidColorBrush(Color.FromRgb(107, 122, 153)) });
                Rebuild();
            }
            catch (Exception ex)
            {
                ClassLoadingText.Text = "Klassen konnten nicht geladen werden.";
                await DialogHelper.ShowErrorAsync(this, $"Fehler beim Laden: {ex.Message}");
            }
        }

        private async Task ClassToggledAsync(ClassInfo cls)
        {
            // Klassen-Prüfungen aller Lehrer nur bei Bedarf laden ("Nur meine" braucht sie nicht)
            if (AllMode) await EnsureClassExamsAsync(cls);
            Rebuild();
        }

        private async Task EnsureClassExamsAsync(ClassInfo cls)
        {
            if (!_examsByClass.TryGetValue(cls.Id, out var task))
            {
                task = LoadClassExamsAsync(cls);
                _examsByClass[cls.Id] = task;
            }
            if (task.IsCompleted) return;
            _pendingLoads++;
            Rebuild();
            try { await task; }
            finally { _pendingLoads--; }
        }

        private async Task<List<ExamInfo>> LoadClassExamsAsync(ClassInfo cls)
        {
            await _loadLimit.WaitAsync(); // bei "Alle Klassen" nicht alle Requests gleichzeitig
            try
            {
                await _service.EnsureSessionAsync();
                return await _service.GetClassExamsAsync(cls);
            }
            catch
            {
                _examsByClass.Remove(cls.Id); // beim nächsten Anhaken neu versuchen
                return new();
            }
            finally { _loadLimit.Release(); }
        }

        private async Task LoadTickedClassExamsAsync()
        {
            var ticked = TickedClasses();
            await Task.WhenAll(ticked.Select(EnsureClassExamsAsync));
            Rebuild();
        }

        private async void RefreshBtn_Click(object? sender, RoutedEventArgs e)
        {
            RefreshBtn.IsEnabled = false;
            LoadingOverlay.IsVisible = true;
            try
            {
                await _service.EnsureSessionAsync();
                _myExams = await _service.GetExamsAsync();
                UpdateMyKeys();
                ExamsRefreshed?.Invoke(_myExams);
                _examsByClass.Clear();
                if (AllMode) await LoadTickedClassExamsAsync();
                Rebuild();
            }
            catch (Exception ex)
            {
                await DialogHelper.ShowErrorAsync(this, $"Fehler beim Laden: {ex.Message}");
            }
            finally
            {
                RefreshBtn.IsEnabled = true;
                LoadingOverlay.IsVisible = false;
            }
        }

        // Exportiert die aktuell gewählte Auswahl (Klassen + Nur meine/Alle) als CSV,
        // Zeitraum wird beim Export abgefragt (ExportRangeWindow).
        private async void ExportCsvBtn_Click(object? sender, RoutedEventArgs e)
        {
            var defaultFrom = DateTime.Today;
            var defaultTo = _syEnd != default ? _syEnd : DateTime.Today.AddMonths(3);
            var rangeDlg = new ExportRangeWindow(defaultFrom, defaultTo);
            if (!await rangeDlg.ShowDialog<bool>(this)) return;

            var exams = CurrentExams()
                .Where(ex => ex.Date.Date >= rangeDlg.From.Date && ex.Date.Date <= rangeDlg.To.Date)
                .OrderBy(ex => ex.Date).ThenBy(ex => ex.StartTime).ThenBy(ex => ex.ClassNames)
                .ToList();

            var fileName = await DialogHelper.PickSaveFileAsync(this, "Prüfungen als CSV exportieren",
                $"Pruefungen_{rangeDlg.From:yyyyMMdd}-{rangeDlg.To:yyyyMMdd}.csv",
                ("CSV-Datei", new[] { "csv" }));
            if (fileName == null) return;

            try
            {
                WriteExamsCsv(fileName, exams);
                await DialogHelper.ShowMessageAsync(this,
                    $"{exams.Count} Prüfung{(exams.Count != 1 ? "en" : "")} exportiert nach:\n{fileName}",
                    "Export erfolgreich");
            }
            catch (Exception ex)
            {
                await DialogHelper.ShowErrorAsync(this, $"Export fehlgeschlagen:\n{ex.Message}");
            }
        }

        private void WriteExamsCsv(string path, List<ExamInfo> exams)
        {
            var rows = new List<string>
            {
                CsvUtil.Row("Datum", "Wochentag", "Klassen", "Fach", "Prüfungsart",
                    "Von", "Bis", "Lehrer", "Meine Prüfung")
            };
            foreach (var ex in exams)
                rows.Add(CsvUtil.Row(
                    ex.Date.ToString("dd.MM.yyyy", De),
                    ex.Date.ToString("dddd", De),
                    ex.ClassNames,
                    ex.SubjectName,
                    ex.ExamType,
                    ex.StartTime > 0 ? ex.ParsedStart.ToString("hh\\:mm") : "",
                    ex.EndTime > 0 ? ex.ParsedEnd.ToString("hh\\:mm") : "",
                    ex.TeacherNames,
                    IsMine(ex) ? "Ja" : "Nein"));
            CsvUtil.WriteFile(path, rows);
        }

        private async void FilterChanged(object? sender, RoutedEventArgs e)
        {
            if (!_ready) return;
            Rebuild();
            if (sender == AllTeachersBtn && AllTeachersBtn.IsChecked == true) await LoadTickedClassExamsAsync();
        }

        private async void SelectAllBtn_Click(object? sender, RoutedEventArgs e) => await SetAllClassesAsync(true);
        private async void SelectNoneBtn_Click(object? sender, RoutedEventArgs e) => await SetAllClassesAsync(false);

        private async Task SetAllClassesAsync(bool check)
        {
            _bulkToggle = true;
            try { foreach (var (_, box) in _classBoxes) box.IsChecked = check; }
            finally { _bulkToggle = false; }
            Rebuild();
            if (check && AllMode) await LoadTickedClassExamsAsync();
        }

        private void ViewBtn_Click(object? sender, RoutedEventArgs e)
        {
            if (sender == MonthViewBtn) { _monthView = true; Rebuild(); }
            else ShowDayInList(DateTime.Today, highlight: false);
        }

        // Listenansicht, zu diesem Tag gescrollt (Klick auf einen Tag in der Monatsansicht:
        // blau umrandet; hat der Tag keine Prüfung, bekommt er trotzdem einen Eintrag).
        private void ShowDayInList(DateTime day, bool highlight = true)
        {
            _monthView = false;
            _jumpDate = highlight ? day : null;
            _listLazy.Include(new DateTime(day.Year, day.Month, 1));
            Rebuild();
            _jumpDate = null;

            Dispatcher.UIThread.Post(() =>
            {
                // Tag selbst oder nächster folgender Eintrag
                var target = _listDayHeaders.Where(h => h.Key >= day).OrderBy(h => h.Key)
                                            .Select(h => h.Value).FirstOrDefault();
                if (target != null) _listLazy.ScrollTo(target);
            }, DispatcherPriority.Loaded);
        }

        private void PrevMonthBtn_Click(object? sender, RoutedEventArgs e) => _monthLazy.ScrollToMonth(_monthLazy.TopVisibleMonth().AddMonths(-1));
        private void NextMonthBtn_Click(object? sender, RoutedEventArgs e) => _monthLazy.ScrollToMonth(_monthLazy.TopVisibleMonth().AddMonths(1));

        private void MonthScroller_ScrollChanged(object? sender, ScrollChangedEventArgs e) => _monthLazy.OnScrollChanged();
        private void MonthScroller_PointerWheelChanged(object? sender, PointerWheelEventArgs e) => _monthLazy.OnMouseWheel(e);
        private void ExamScroller_ScrollChanged(object? sender, ScrollChangedEventArgs e) => _listLazy.OnScrollChanged();
        private void ExamScroller_PointerWheelChanged(object? sender, PointerWheelEventArgs e) => _listLazy.OnMouseWheel(e);

        // ── Daten ────────────────────────────────────────────────────────────

        private List<ClassInfo> TickedClasses() =>
            _classBoxes.Where(cb => cb.box.IsChecked == true).Select(cb => cb.cls).ToList();

        // "Nur meine": eigene Prüfungen, ggf. auf angehakte Klassen eingeschränkt
        // (ohne Haken = alle eigenen). Eigene Prüfungen kennen nur Klassennamen, keine Ids.
        // "Alle": Prüfungen aller Lehrer der angehakten Klassen; eine Prüfung mehrerer
        // Klassen wird zu einem Eintrag zusammengeführt, eigene werden über ExamId+Datum
        // erkannt und um Uhrzeit/verbleibende UE ergänzt.
        private List<ExamInfo> CurrentExams()
        {
            var ticked = TickedClasses();
            if (!AllMode)
            {
                if (ticked.Count == 0) return _myExams;
                var names = ticked.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                return _myExams.Where(e => e.Classes.Any(c => names.Contains(c.Name))).ToList();
            }

            var mine = _myExams.GroupBy(e => (e.ExamId, e.Date.Date)).ToDictionary(g => g.Key, g => g.First());
            var merged = new Dictionary<(int, DateTime), ExamInfo>();
            var teamKeys = new HashSet<(int, DateTime)>();
            foreach (var cls in ticked)
            {
                if (!_examsByClass.TryGetValue(cls.Id, out var t) || !t.IsCompletedSuccessfully) continue;
                foreach (var e in t.Result)
                {
                    var key = (e.ExamId, e.Date.Date);
                    if (merged.TryGetValue(key, out var m))
                    {
                        if (!m.Classes.Any(c => c.Id == cls.Id)) m.Classes.Add(cls);
                        continue;
                    }
                    var copy = new ExamInfo
                    {
                        ExamId = e.ExamId, ExamType = e.ExamType, SubjectName = e.SubjectName,
                        TeacherNames = e.TeacherNames, Date = e.Date, Classes = new() { cls }
                    };
                    if (mine.TryGetValue(key, out var my))
                    {
                        copy.StartTime = my.StartTime;
                        copy.EndTime = my.EndTime;
                        copy.LessonsBeforeExam = my.LessonsBeforeExam;
                    }
                    else if (FindMyLessonSlot(cls.Id, e) is { } slot)
                    {
                        // Gemeinsamer Unterricht: Kollege hat die Prüfung unter seinem Namen eingetragen
                        teamKeys.Add(key);
                        copy.StartTime = slot.start;
                        copy.EndTime = slot.end;
                    }
                    merged[key] = copy;
                }
            }
            _teamKeys = teamKeys;
            return merged.Values.ToList();
        }

        // Unterrichte ich diese Klasse an diesem Tag im Fach der Prüfung?
        // Fächer ohne "_N"-Suffix verglichen (DMOD_1 == DMOD).
        private (string subject, int start, int end)? FindMyLessonSlot(int classId, ExamInfo e)
        {
            if (!_service.MyLessonSlots.TryGetValue((classId, e.Date.Date), out var slots)) return null;
            var subj = StripSuffix(e.SubjectName);
            foreach (var s in slots)
                if (string.Equals(StripSuffix(s.subject), subj, StringComparison.OrdinalIgnoreCase))
                    return s;
            return null;
        }

        private static string StripSuffix(string s) =>
            System.Text.RegularExpressions.Regex.Replace(s ?? "", @"_\d+$", "");

        private bool IsMine(ExamInfo e) =>
            _myKeys.Contains((e.ExamId, e.Date.Date)) || _teamKeys.Contains((e.ExamId, e.Date.Date));

        // ── Darstellung ──────────────────────────────────────────────────────

        private void Rebuild()
        {
            if (!_ready) return;
            bool month = _monthView;
            // aktive Ansicht blau, inaktive grau
            MonthViewBtn.Background = new SolidColorBrush(month ? Color.FromRgb(79, 142, 247) : Color.FromRgb(138, 148, 168));
            ListViewBtn.Background = new SolidColorBrush(month ? Color.FromRgb(138, 148, 168) : Color.FromRgb(79, 142, 247));
            ListPanel.IsVisible = !month;
            MonthPanel.IsVisible = month;

            ClassHint.Text = AllMode
                ? "Nur Klassen, die du selbst unterrichtest. Zeigt alle Prüfungen der angehakten Klassen (auch anderer Lehrer)."
                : "Ohne Haken: alle deine Prüfungen. Mit Haken: nur deine Prüfungen in diesen Klassen.";

            // Die Prüfungsdaten liegen fürs ganze Schuljahr im Speicher — nur das Zeichnen
            // ist auf die sichtbaren Monate beschränkt.
            _shownExams = CurrentExams();
            // Grün = "keine Prüfung" ist nur aussagekräftig, wenn überhaupt Daten da sind
            _showFree = !AllMode || TickedClasses().Count > 0;
            // In "Alle" sollen eigene/Team-Prüfungen immer zuerst stehen, sonst gehen
            // sie bei Monats-Zellen (max. 4 Zeilen sichtbar) zwischen fremden Prüfungen unter.
            _examsByDay = _shownExams
                .GroupBy(e => e.Date.Date)
                .ToDictionary(g => g.Key, g => (AllMode
                    ? g.OrderByDescending(IsMine).ThenBy(e => e.StartTime).ThenBy(e => e.ClassNames)
                    : g.OrderBy(e => e.StartTime).ThenBy(e => e.ClassNames)).ToList());

            if (month)
                _monthLazy.Rebuild();
            else
            {
                bool needClasses = AllMode && TickedClasses().Count == 0;
                NoExamsText.Text = "Links mindestens eine Klasse anhaken,\num alle Prüfungen dieser Klassen zu sehen.";
                NoExamsPanel.IsVisible = needClasses;
                ExamScroller.IsVisible = !needClasses;
                _listDayHeaders.Clear();
                _listLazy.Rebuild();
            }
            UpdateMonthLabel();
        }

        // Listenansicht: ein Block pro Monat mit Datums-Überschriften + Prüfungskarten.
        // Heute (und ein angesprungener Tag) erscheinen auch ohne Prüfung.
        private Control CreateListMonthBlock(DateTime month)
        {
            var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            panel.Children.Add(new TextBlock
            {
                Text = month.ToString("MMMM yyyy", De),
                FontSize = 15,
                FontWeight = FontWeight.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(30, 42, 74)),
                Margin = new Thickness(2, 6, 0, 0)
            });

            var end = month.AddMonths(1);
            var days = _examsByDay.Keys.Where(d => d >= month && d < end).ToHashSet();
            if (DateTime.Today >= month && DateTime.Today < end) days.Add(DateTime.Today);
            if (_jumpDate is { } jd && jd >= month && jd < end) days.Add(jd);

            if (days.Count == 0)
                panel.Children.Add(EmptyHint("Keine Prüfungen in diesem Monat"));

            foreach (var date in days.OrderBy(d => d))
            {
                var header = CreateDateHeader(date, De);
                if (date == _jumpDate)
                {
                    header.BorderBrush = new SolidColorBrush(Color.FromRgb(79, 142, 247));
                    header.BorderThickness = new Thickness(2);
                }
                _listDayHeaders[date] = header;
                panel.Children.Add(header);
                if (!_examsByDay.TryGetValue(date, out var dayExams))
                {
                    panel.Children.Add(EmptyHint("Keine Prüfung an diesem Tag"));
                    continue;
                }
                foreach (var exam in dayExams)
                    panel.Children.Add(CreateExamCard(exam, AllMode && IsMine(exam)));
            }
            return panel;
        }

        private static TextBlock EmptyHint(string text) => new()
        {
            Text = text,
            FontSize = 12,
            FontStyle = FontStyle.Italic,
            Foreground = new SolidColorBrush(Color.FromRgb(107, 122, 153)),
            Margin = new Thickness(12, 4, 0, 4)
        };

        private void BuildWeekdayHeader()
        {
            var names = new[] { "Mo", "Di", "Mi", "Do", "Fr" };
            for (int i = 0; i < 5; i++)
            {
                WeekdayHeader.ColumnDefinitions.Add(new ColumnDefinition());
                var tb = new TextBlock
                {
                    Text = names[i],
                    FontSize = 12,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromRgb(107, 122, 153)),
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                Grid.SetColumn(tb, i);
                WeekdayHeader.Children.Add(tb);
            }
        }

        private DateTime MinMonth => _syStart == default
            ? new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-12)
            : new DateTime(_syStart.Year, _syStart.Month, 1);
        private DateTime MaxMonth => _syEnd == default
            ? new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(12)
            : new DateTime(_syEnd.Year, _syEnd.Month, 1);

        // Oben: Monat + Prüfungsanzahl des gerade oben sichtbaren Monats der aktiven Ansicht
        private void UpdateMonthLabel()
        {
            if (!_ready) return;
            var lazy = _monthView ? _monthLazy : _listLazy;
            var m = lazy.TopVisibleMonth();
            MonthLabel.Text = m.ToString("MMMM yyyy", De);
            if (_pendingLoads > 0) { ExamCountLabel.Text = "Lade Prüfungen der Klassen..."; return; }
            var end = m.AddMonths(1);
            int n = _shownExams.Count(e => e.Date >= m && e.Date < end);
            ExamCountLabel.Text = $"{n} Prüfung{(n != 1 ? "en" : "")} im {m.ToString("MMMM", De)}";
        }

        // Vertikal scrollende Folge von Monatsblöcken, die nur so weit gezeichnet wird, wie
        // man sieht: startet beim aktuellen Monat, hängt beim Scrollen ans Ende den nächsten
        // Monat an, Mausrad oben am Rand stellt den Vormonat voran (Schuljahr als Grenze).
        private sealed class LazyMonths
        {
            private readonly ExamCalendarWindow _w;
            private readonly Panel _stack;
            private readonly ScrollViewer _scroller;
            private readonly Func<DateTime, Control> _create;
            private readonly List<(DateTime month, Control el)> _blocks = new();
            private DateTime _first = new(DateTime.Today.Year, DateTime.Today.Month, 1);
            private DateTime _last = new(DateTime.Today.Year, DateTime.Today.Month, 1);

            public LazyMonths(ExamCalendarWindow w, Panel stack, ScrollViewer scroller, Func<DateTime, Control> create)
            { _w = w; _stack = stack; _scroller = scroller; _create = create; }

            private bool Visible => _scroller.IsVisible;

            // Bereich so erweitern, dass dieser Monat enthalten ist (vor dem nächsten Rebuild)
            public void Include(DateTime month)
            {
                if (month < _first) _first = month;
                if (month > _last) _last = month;
            }

            // Alle gerenderten Monate mit aktuellen Daten neu zeichnen, Scrollposition bleibt
            public void Rebuild()
            {
                var offset = _scroller.Offset.Y;
                _stack.Children.Clear();
                _blocks.Clear();
                for (var m = _first; m <= _last; m = m.AddMonths(1))
                {
                    var el = _create(m);
                    _stack.Children.Add(el);
                    _blocks.Add((m, el));
                }
                _scroller.Offset = new Vector(_scroller.Offset.X, offset);
            }

            private void Append()
            {
                if (_last >= _w.MaxMonth) return;
                _last = _last.AddMonths(1);
                var el = _create(_last);
                _stack.Children.Add(el);
                _blocks.Add((_last, el));
            }

            // Voranstellen verschiebt den Inhalt — Scrollposition um die neue Höhe korrigieren
            private void Prepend()
            {
                if (_first <= _w.MinMonth) return;
                _first = _first.AddMonths(-1);
                var el = _create(_first);
                _stack.Children.Insert(0, el);
                _blocks.Insert(0, (_first, el));
                _stack.UpdateLayout();
                _scroller.Offset = new Vector(_scroller.Offset.X,
                    _scroller.Offset.Y + el.Bounds.Height + el.Margin.Top + el.Margin.Bottom);
            }

            public void OnScrollChanged()
            {
                if (!_w._ready || !Visible) return;
                // Ende in Sichtweite → nächsten Monat anhängen (füllt auch beim Öffnen auf)
                if (_scroller.Offset.Y + _scroller.Viewport.Height > _scroller.Extent.Height - 150 && _last < _w.MaxMonth)
                    Dispatcher.UIThread.Post(Append, DispatcherPriority.Background);
                _w.UpdateMonthLabel();
            }

            // Oben am Rand weiter hochscrollen → Vormonat (ScrollChanged feuert dort nicht mehr)
            public void OnMouseWheel(PointerWheelEventArgs e)
            {
                if (e.Delta.Y > 0 && _scroller.Offset.Y <= 0 && _first > _w.MinMonth)
                    Prepend();
            }

            public DateTime TopVisibleMonth()
            {
                var top = _first;
                if (!Visible) return top;
                foreach (var (m, el) in _blocks)
                {
                    if (!el.IsAttachedToVisualTree()) break;
                    var y = el.TranslatePoint(new Point(0, 0), _scroller)?.Y ?? double.MaxValue;
                    if (y <= 40) top = m; else break;
                }
                return top;
            }

            public void ScrollToMonth(DateTime month)
            {
                if (month < _w.MinMonth || month > _w.MaxMonth) return;
                while (month < _first) Prepend();
                while (month > _last) Append();
                ScrollTo(_blocks.First(b => b.month == month).el);
            }

            public void ScrollTo(Control el)
            {
                _stack.UpdateLayout();
                var y = el.TranslatePoint(new Point(0, 0), _stack)?.Y ?? 0;
                _scroller.Offset = new Vector(_scroller.Offset.X, Math.Max(0, y - 4));
            }
        }

        private Control CreateMonthBlock(DateTime month)
        {
            var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
            panel.Children.Add(new TextBlock
            {
                Text = month.ToString("MMMM yyyy", De),
                FontSize = 15,
                FontWeight = FontWeight.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(30, 42, 74)),
                Margin = new Thickness(4, 0, 0, 4)
            });

            var grid = new Grid();
            for (int i = 0; i < 5; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            panel.Children.Add(grid);

            // Nur Tage dieses Monats (Mo–Fr); Wochen, die in den Vormonat reichen,
            // bleiben dort leer — der Tag erscheint im eigenen Monatsblock.
            var start = month.AddDays(-(((int)month.DayOfWeek + 6) % 7));
            var last = month.AddMonths(1).AddDays(-1);
            int row = -1;
            for (var d = start; d <= last; d = d.AddDays(1))
            {
                int col = ((int)d.DayOfWeek + 6) % 7;
                if (col == 0)
                {
                    row++;
                    grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                }
                if (col > 4 || d < month) continue;
                var cell = CreateDayCell(d, _showFree, _examsByDay.TryGetValue(d, out var ex) ? ex : null);
                Grid.SetRow(cell, row);
                Grid.SetColumn(cell, col);
                grid.Children.Add(cell);
            }
            return panel;
        }

        private Border CreateDayCell(DateTime d, bool showFree, List<ExamInfo>? exams)
        {
            const bool inMonth = true; // es werden nur Tage des eigenen Monats gezeichnet
            bool noSchool = _freeDays.Contains(d) || (_syStart != default && (d < _syStart || d > _syEnd));
            bool past = d < DateTime.Today;
            bool hasExam = exams is { Count: > 0 };
            bool markMine = AllMode;
            bool isToday = d == DateTime.Today;

            Color bg, border, fg;
            if (!inMonth || noSchool || (past && !hasExam))
            {
                bg = Color.FromRgb(240, 241, 244); border = Color.FromRgb(218, 221, 227); fg = Color.FromRgb(170, 175, 185);
            }
            else if (hasExam)
            {
                bg = past ? Color.FromRgb(228, 230, 235) : Color.FromRgb(200, 204, 212);
                border = Color.FromRgb(175, 180, 190);
                fg = past ? Color.FromRgb(140, 145, 155) : Color.FromRgb(60, 65, 80);
            }
            else if (showFree)
            {
                bg = Color.FromRgb(213, 245, 227); border = Color.FromRgb(39, 174, 96); fg = Color.FromRgb(20, 90, 50);
            }
            else
            {
                bg = Colors.White; border = Color.FromRgb(218, 221, 227); fg = Color.FromRgb(30, 42, 74);
            }
            // Heute: oranger Rahmen + Hintergrund wie der "Heute"-Header der Listenansicht
            if (isToday)
            {
                border = Color.FromRgb(230, 126, 34);
                if (!hasExam) bg = Color.FromRgb(255, 237, 213);
                fg = Color.FromRgb(180, 70, 10);
            }

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = d.Day.ToString(),
                FontSize = 15,
                FontWeight = isToday ? FontWeight.ExtraBold : FontWeight.Bold,
                Foreground = new SolidColorBrush(fg)
            });
            if (isToday)
                stack.Children.Add(new TextBlock { Text = "heute", FontSize = 10, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(fg) });
            if (inMonth && noSchool)
                stack.Children.Add(new TextBlock { Text = "schulfrei", FontSize = 10, Foreground = new SolidColorBrush(fg) });

            string? tooltip = null;
            if (inMonth && hasExam)
            {
                const int maxLines = 4;
                foreach (var e in exams!.Take(maxLines))
                    stack.Children.Add(new TextBlock
                    {
                        Text = $"{e.ClassNames}: {e.SubjectName}" +
                               (string.IsNullOrEmpty(e.ExamType) ? "" : $" ({e.ExamType})"),
                        FontSize = 10,
                        FontWeight = markMine && IsMine(e) ? FontWeight.Bold : FontWeight.Normal,
                        Foreground = new SolidColorBrush(markMine && IsMine(e) ? MineColor(past) : fg),
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                if (exams!.Count > maxLines)
                    stack.Children.Add(new TextBlock { Text = $"+{exams.Count - maxLines} weitere", FontSize = 10, Foreground = new SolidColorBrush(fg) });
                tooltip = $"{d.ToString("dddd, dd.MM.yyyy", De)}\n\n" + string.Join("\n", exams.Select(e =>
                    (markMine && IsMine(e) ? "★ " : "") +
                    $"{e.ClassNames}: {e.SubjectName}" +
                    (string.IsNullOrEmpty(e.ExamType) ? "" : $" – {e.ExamType}") +
                    (e.StartTime > 0 ? $", {e.ParsedStart:hh\\:mm}–{e.ParsedEnd:hh\\:mm}" : "") +
                    (string.IsNullOrEmpty(e.TeacherNames) ? "" : $" ({e.TeacherNames})")));
            }

            var cell = new Border
            {
                Background = new SolidColorBrush(bg),
                BorderBrush = new SolidColorBrush(border),
                BorderThickness = new Thickness(isToday ? 2 : 1),
                CornerRadius = new CornerRadius(6),
                Margin = new Thickness(2),
                Padding = new Thickness(6, 4, 6, 4),
                Child = stack,
                MinHeight = 84
            };
            ToolTip.SetTip(cell, tooltip);
            if (inMonth)
            {
                cell.Cursor = new Cursor(StandardCursorType.Hand);
                cell.PointerReleased += (_, e) => { if (e.InitialPressMouseButton == MouseButton.Left) ShowDayInList(d); };
            }
            return cell;
        }

        private static Border CreateDateHeader(DateTime date, CultureInfo culture)
        {
            bool isToday = date == DateTime.Today;
            bool isTomorrow = date == DateTime.Today.AddDays(1);
            bool isPast = date < DateTime.Today;

            var dayName = date.ToString("dddd, dd. MMMM yyyy", culture);
            if (isToday) dayName = "Heute — " + dayName;
            else if (isTomorrow) dayName = "Morgen — " + dayName;

            var bg = isToday
                ? Color.FromRgb(255, 237, 213)
                : isPast
                    ? Color.FromRgb(235, 235, 238)
                    : Color.FromRgb(235, 241, 252);

            var fg = isToday
                ? Color.FromRgb(180, 70, 10)
                : isPast
                    ? Color.FromRgb(120, 120, 130)
                    : Color.FromRgb(30, 42, 74);

            return new Border
            {
                Background = new SolidColorBrush(bg),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 10, 0, 4),
                Child = new TextBlock
                {
                    Text = dayName,
                    FontSize = 12,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = new SolidColorBrush(fg)
                }
            };
        }

        // Eigene Prüfungen im Modus "Alle": dunkelrot (vergangene blasser)
        private static Color MineColor(bool past) =>
            past ? Color.FromRgb(170, 110, 110) : Color.FromRgb(139, 0, 0);

        private static Border CreateExamCard(ExamInfo exam, bool markMine)
        {
            bool isPast = exam.Date.Date < DateTime.Today;

            // Color by exam type
            var typeColor = exam.ExamType.ToLowerInvariant() switch
            {
                var t when t.Contains("schularbeit") => Color.FromRgb(192, 57, 43),
                var t when t.Contains("test") => Color.FromRgb(230, 126, 34),
                var t when t.Contains("prüfung") || t.Contains("pruefung") => Color.FromRgb(142, 68, 173),
                _ => Color.FromRgb(79, 142, 247)
            };

            if (isPast)
                typeColor = Color.FromRgb(150, 155, 165);

            var cardBg = Color.FromArgb(18, typeColor.R, typeColor.G, typeColor.B);

            var outer = new Border
            {
                CornerRadius = new CornerRadius(8),
                Margin = new Thickness(0, 3, 0, 3),
                Background = new SolidColorBrush(cardBg),
                BorderBrush = new SolidColorBrush(Color.FromArgb(45, typeColor.R, typeColor.G, typeColor.B)),
                BorderThickness = new Thickness(1)
            };

            // Layout: colored stripe | content grid
            var ig = new Grid();
            ig.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
            ig.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var stripe = new Border
            {
                Background = new SolidColorBrush(typeColor),
                CornerRadius = new CornerRadius(8, 0, 0, 8)
            };
            Grid.SetColumn(stripe, 0);
            ig.Children.Add(stripe);

            // Content: two columns (info | type badge)
            var content = new Grid { Margin = new Thickness(12, 10, 12, 10) };
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(content, 1);
            ig.Children.Add(content);

            // Left: subject, classes, time+count
            var leftStack = new StackPanel();
            Grid.SetColumn(leftStack, 0);
            content.Children.Add(leftStack);

            var fgMain = new SolidColorBrush(isPast ? Color.FromRgb(120, 120, 130) : Color.FromRgb(20, 30, 60));
            var fgSub  = new SolidColorBrush(isPast ? Color.FromRgb(150, 155, 165) : Color.FromRgb(60, 80, 120));
            var fgMeta = new SolidColorBrush(isPast ? Color.FromRgb(160, 165, 175) : Color.FromRgb(100, 120, 160));

            leftStack.Children.Add(new TextBlock
            {
                Text = (markMine ? "★ " : "") + (string.IsNullOrEmpty(exam.SubjectName) ? "—" : exam.SubjectName),
                FontSize = 15,
                FontWeight = FontWeight.Bold,
                Foreground = markMine ? new SolidColorBrush(MineColor(isPast)) : fgMain
            });

            if (!string.IsNullOrEmpty(exam.ClassNames))
                leftStack.Children.Add(new TextBlock
                {
                    Text = exam.ClassNames,
                    FontSize = 13,
                    Foreground = fgSub,
                    Margin = new Thickness(0, 2, 0, 0)
                });

            var parts = new List<string>();
            if (exam.StartTime > 0)
                parts.Add($"{exam.ParsedStart:hh\\:mm} – {exam.ParsedEnd:hh\\:mm}");
            if (!string.IsNullOrEmpty(exam.TeacherNames))
                parts.Add(exam.TeacherNames);
            if (parts.Count > 0)
                leftStack.Children.Add(new TextBlock
                {
                    Text = string.Join("  ·  ", parts),
                    FontSize = 11,
                    Foreground = fgMeta,
                    Margin = new Thickness(0, 4, 0, 0)
                });

            // Remaining lessons before exam
            if (!isPast && exam.LessonsBeforeExam >= 0)
            {
                string lessonText;
                Color lessonColor;
                if (exam.LessonsBeforeExam == 0)
                {
                    lessonText  = "Nächste Einheit ist die Prüfung!";
                    lessonColor = Color.FromRgb(192, 57, 43);
                }
                else if (exam.LessonsBeforeExam == 1)
                {
                    lessonText  = "Noch 1 UE vor der Prüfung";
                    lessonColor = Color.FromRgb(211, 84, 0);
                }
                else
                {
                    lessonText  = $"Noch {exam.LessonsBeforeExam} UE vor der Prüfung";
                    lessonColor = exam.LessonsBeforeExam <= 3
                        ? Color.FromRgb(230, 126, 34)
                        : Color.FromRgb(39, 174, 96);
                }
                leftStack.Children.Add(new TextBlock
                {
                    Text       = "📚 " + lessonText,
                    FontSize   = 11,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = new SolidColorBrush(lessonColor),
                    Margin     = new Thickness(0, 5, 0, 0)
                });
            }

            // Right: exam type badge
            if (!string.IsNullOrEmpty(exam.ExamType))
            {
                var typeBadge = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(
                        isPast ? (byte)90 : (byte)210,
                        typeColor.R, typeColor.G, typeColor.B)),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(8, 3, 8, 3),
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(10, 0, 0, 0),
                    Child = new TextBlock
                    {
                        Text = exam.ExamType,
                        FontSize = 10,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = Brushes.White
                    }
                };
                Grid.SetColumn(typeBadge, 1);
                content.Children.Add(typeBadge);
            }

            outer.Child = ig;
            return outer;
        }
    }
}
