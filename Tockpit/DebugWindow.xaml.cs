using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Tockpit
{
    public partial class DebugWindow : Window
    {
        private readonly string _fullText;

        public DebugWindow(string title, string output)
        {
            InitializeComponent();
            TitleLabel.Text = title;
            OutputBox.Text = output;
            _fullText = output;
        }

        private async void CopyBtn_Click(object? sender, RoutedEventArgs e)
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard != null) await clipboard.SetTextAsync(_fullText);
            CopyBtn.Content = "Kopiert!";
            var timer = new DispatcherTimer { Interval = System.TimeSpan.FromSeconds(2) };
            timer.Tick += (s, _) => { CopyBtn.Content = "In Zwischenablage kopieren"; timer.Stop(); };
            timer.Start();
        }

        private void Close_Click(object? sender, RoutedEventArgs e) => Close();
    }
}
