using System;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Tockpit
{
    // Kleiner Dialog zur Auswahl des Zeitraums für den CSV-Export des Prüfungskalenders.
    public partial class ExportRangeWindow : Window
    {
        public DateTime From { get; private set; }
        public DateTime To { get; private set; }

        public ExportRangeWindow(DateTime from, DateTime to)
        {
            InitializeComponent();
            FromPicker.SelectedDate = from;
            ToPicker.SelectedDate = to;
        }

        private async void OkBtn_Click(object? sender, RoutedEventArgs e)
        {
            if (FromPicker.SelectedDate is not { } fromOffset || ToPicker.SelectedDate is not { } toOffset)
            {
                await DialogHelper.ShowMessageAsync(this, "Bitte Von- und Bis-Datum auswählen.", "Hinweis", DialogIcon.Warning);
                return;
            }
            var from = fromOffset.DateTime;
            var to = toOffset.DateTime;
            if (from > to)
            {
                await DialogHelper.ShowMessageAsync(this, "Das Von-Datum muss vor dem Bis-Datum liegen.", "Hinweis", DialogIcon.Warning);
                return;
            }
            From = from;
            To = to;
            Close(true);
        }

        private void CancelBtn_Click(object? sender, RoutedEventArgs e) => Close(false);
    }
}
