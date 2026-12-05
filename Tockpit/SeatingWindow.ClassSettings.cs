using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;

namespace Tockpit
{
    // ⚙ → Klasseneinstellungen: Excel-Datei dieser Stunde (✨ aus der Namensmaske, 📄 Datei wählen)
    public partial class SeatingWindow
    {
        private async void ClassSettings_Click(object? sender, RoutedEventArgs e)
        {
            var pathBox = new TextBox
            {
                Text = ExcelFilePath, Width = 520, FontSize = 11, FontFamily = new Avalonia.Media.FontFamily("Consolas"),
                Watermark = "Pfad zur Excel-Datei", VerticalAlignment = VerticalAlignment.Center,
            };
            var autoBtn = new Button { Content = "✨", Margin = new Thickness(6, 0, 0, 0),
                                       [ToolTip.TipProperty] = "Dateiname aus der Namensmaske in den Einstellungen erzeugen" };
            var browseBtn = new Button { Content = "📄 Datei", Margin = new Thickness(4, 0, 0, 0),
                                         [ToolTip.TipProperty] = "Bestehende oder neue Excel-Datei wählen" };
            var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
            var cancel = new Button { Content = "Abbrechen", IsCancel = true, MinWidth = 90 };

            var win = new Window
            {
                Title = $"Klasseneinstellungen – {TitleLabel.Text}",
                SizeToContent = SizeToContent.WidthAndHeight, CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = new StackPanel
                {
                    Margin = new Thickness(20), Spacing = 8,
                    Children =
                    {
                        new TextBlock { Text = "📊 Excel-Datei für die Mitarbeit dieser Stunde", FontWeight = Avalonia.Media.FontWeight.SemiBold },
                        new StackPanel { Orientation = Orientation.Horizontal, Children = { pathBox, autoBtn, browseBtn } },
                        new TextBlock
                        {
                            Text = "✨ erzeugt den Namen aus der Namensmaske (⚙ Einstellungen → Files/Pfade).",
                            FontSize = 11, Opacity = 0.7,
                        },
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                            Margin = new Thickness(0, 10, 0, 0), Children = { ok, cancel },
                        },
                    }
                }
            };

            autoBtn.Click += async (_, _) =>
            {
                var classes = string.Join("-", _lesson.Classes.Select(c => c.Name));
                var subj = string.Join("-", _lesson.Subjects.Select(s => s.Name));
                var day = _lesson.ParsedDate.DayOfWeek.ToString().ToUpperInvariant();
                var path = ExcelPathMask.Expand(_excelPathMask?.Invoke() ?? "", classes, day, subj, out var error);
                if (path == null) await DialogHelper.ShowMessageAsync(win, error, "Namensmaske", DialogIcon.Warning);
                else pathBox.Text = path;
            };
            browseBtn.Click += async (_, _) =>
            {
                var current = (pathBox.Text ?? "").Trim();
                var file = await DialogHelper.PickSaveFileAsync(win, $"Excel-Datei für {_lessonKey} wählen",
                    string.IsNullOrEmpty(current) ? null : Path.GetFileName(current), ("Excel-Dateien", new[] { "xlsx" }));
                if (file != null) pathBox.Text = file;
            };
            ok.Click += (_, _) => win.Close(true);
            cancel.Click += (_, _) => win.Close(false);

            if (!await win.ShowDialog<bool>(this)) return;
            ExcelFilePath = pathBox.Text ?? "";
            try { File.WriteAllText(ExcelPathFile, ExcelFilePath); } catch { }
        }
    }
}
