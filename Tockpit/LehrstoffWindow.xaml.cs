using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace Tockpit
{
    public partial class LehrstoffWindow : Window
    {
        private readonly WebUntisService _service;

        public LehrstoffWindow(string subjectName, string classNames, List<ClassRegTopic> history, WebUntisService service)
        {
            InitializeComponent();
            _service = service;
            TitleLabel.Text = string.IsNullOrEmpty(subjectName) ? "Lehrstoff" : subjectName;
            SubtitleLabel.Text = classNames;

            var missingCount = history.Count(t => !t.HasTopic);
            var countText = $"{history.Count} {(history.Count == 1 ? "Eintrag" : "Einträge")}";
            if (missingCount > 0)
                countText += $" · {missingCount} fehlend";
            CountLabel.Text = countText;

            if (history.Count == 0)
            {
                NoTopicsPanel.IsVisible = true;
                return;
            }

            var de = new CultureInfo("de-AT");
            foreach (var entry in history.OrderByDescending(t => t.Date).ThenByDescending(t => t.StartTime))
                TopicList.Children.Add(CreateTopicCard(entry, de));
        }

        private void OpenInUntis_Click(object? sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.Tag is not ClassRegTopic topic) return;
            _ = OpenInUntisAsync(topic);
        }

        private async System.Threading.Tasks.Task OpenInUntisAsync(ClassRegTopic topic)
        {
            try
            {
                DialogHelper.OpenPath(_service.GetLessonDetailsUrl(topic));
            }
            catch (Exception ex)
            {
                await DialogHelper.ShowMessageAsync(this, $"Untis konnte nicht geöffnet werden:\n{ex.Message}", "Fehler", DialogIcon.Warning);
            }
        }

        private Border CreateTopicCard(ClassRegTopic topic, CultureInfo culture)
        {
            bool missing = !topic.HasTopic;
            var accent = missing ? Color.FromRgb(192, 57, 43) : Color.FromRgb(52, 152, 219);

            var outer = new Border
            {
                CornerRadius = new CornerRadius(8),
                Margin = new Thickness(0, 3, 0, 3),
                Background = new SolidColorBrush(Color.FromArgb(18, accent.R, accent.G, accent.B)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(45, accent.R, accent.G, accent.B)),
                BorderThickness = new Thickness(1)
            };

            if (missing)
            {
                outer.Cursor = new Cursor(StandardCursorType.Hand);
                ToolTip.SetTip(outer, "Klicken, um die Stunde in Untis zu öffnen");
                outer.PointerReleased += (s, e) =>
                {
                    if (e.InitialPressMouseButton == MouseButton.Left) _ = OpenInUntisAsync(topic);
                };
            }

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var stripe = new Border
            {
                Background = new SolidColorBrush(accent),
                CornerRadius = new CornerRadius(8, 0, 0, 8)
            };
            Grid.SetColumn(stripe, 0);
            grid.Children.Add(stripe);

            var content = new StackPanel { Margin = new Thickness(12, 10, 12, 10) };
            Grid.SetColumn(content, 1);
            grid.Children.Add(content);

            var headerText = $"{topic.Date.ToString("dddd, dd. MMMM yyyy", culture)}  ·  {topic.ParsedStart:hh\\:mm}–{topic.ParsedEnd:hh\\:mm}";
            if (topic.PeriodCount > 1)
                headerText += $"  ·  {topic.PeriodCount}h";

            content.Children.Add(new TextBlock
            {
                Text = headerText,
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(60, 80, 120))
            });

            content.Children.Add(new TextBlock
            {
                Text = missing ? "⚠ Kein Lehrstoff eingetragen" : topic.Topic,
                FontSize = 14,
                FontWeight = missing ? FontWeight.SemiBold : FontWeight.Normal,
                Foreground = new SolidColorBrush(missing ? accent : Color.FromRgb(20, 30, 60)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            });

            if (missing)
            {
                var openBtn = new Button
                {
                    Content = "In Untis eingeben →",
                    Tag = topic,
                    FontSize = 12,
                    FontWeight = FontWeight.SemiBold,
                    Padding = new Thickness(8, 3, 8, 3),
                    Margin = new Thickness(0, 8, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Background = new SolidColorBrush(accent),
                    Foreground = Brushes.White,
                    BorderThickness = new Thickness(0),
                    Cursor = new Cursor(StandardCursorType.Hand)
                };
                openBtn.Click += OpenInUntis_Click;
                content.Children.Add(openBtn);
            }

            outer.Child = grid;
            return outer;
        }
    }
}
