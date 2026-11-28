using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Tockpit
{
    // Auswahl von Klassen/Lehrern, deren belegte Zeiten hinter dem eigenen Stundenplan
    // eingeblendet werden. Ergebnis in Selected (nur wenn der Dialog mit true beendet wurde).
    public partial class OverlayWindow : Window
    {
        private readonly List<UntisElement> _all;
        private readonly HashSet<(int, int)> _selected;

        public List<UntisElement> Selected =>
            _all.Where(e => _selected.Contains((e.Type, e.Id))).ToList();

        public OverlayWindow(List<UntisElement> candidates, IEnumerable<UntisElement> current)
        {
            InitializeComponent();
            _all = candidates;
            _selected = current.Select(e => (e.Type, e.Id)).ToHashSet();
            Fill();
        }

        private void Fill()
        {
            FillList(ClassList, 1, ClassSearch.Text ?? "");
            FillList(TeacherList, 2, TeacherSearch.Text ?? "");
            UpdateLabels();
        }

        private void UpdateLabels()
        {
            var sel = Selected;
            ClassHeader.Text = $"Klassen ({sel.Count(e => e.Type == 1)} gewählt)";
            TeacherHeader.Text = $"Lehrer ({sel.Count(e => e.Type == 2)} gewählt)";
            SelectionLabel.Text = sel.Count == 0 ? "Nichts ausgewählt – Überlagerung aus" : string.Join(", ", sel.Select(e => e.Name));
        }

        // Ausgewählte stehen oben, damit sie auch bei langer Liste sichtbar sind.
        private void FillList(ListBox list, int type, string filter)
        {
            list.Items.Clear();
            var f = filter.Trim();
            var items = _all.Where(e => e.Type == type)
                .Where(e => f.Length == 0 || e.Display.Contains(f, System.StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => _selected.Contains((e.Type, e.Id)) ? 0 : 1).ThenBy(e => e.Name);
            foreach (var el in items)
            {
                var cb = new CheckBox
                {
                    Content = el.Display,
                    IsChecked = _selected.Contains((el.Type, el.Id)),
                    Margin = new Thickness(2, 3, 2, 3)
                };
                var captured = el;
                cb.Click += (_, _) =>
                {
                    if (cb.IsChecked == true) _selected.Add((captured.Type, captured.Id));
                    else _selected.Remove((captured.Type, captured.Id));
                    UpdateLabels();
                };
                list.Items.Add(cb);
            }
        }

        private void Search_TextChanged(object? sender, TextChangedEventArgs e) => Fill();

        private void ClearBtn_Click(object? sender, RoutedEventArgs e)
        {
            _selected.Clear();
            Fill();
        }

        private void OkBtn_Click(object? sender, RoutedEventArgs e) => Close(true);
    }
}
