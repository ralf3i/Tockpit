using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Tockpit
{
    // Menü „👤 SH ▾“ ganz rechts in der Kopfleiste: Anmeldeinfo, Einstellungen, Abmelden.
    // Vor der Anmeldung steht dort stattdessen der Button „⚙ Einstellungen“.
    public partial class MainWindow
    {
        private void SetSignedIn(bool signedIn)
        {
            _isLoggedIn = signedIn;
            LoginPanel.IsVisible = !signedIn;
            TimetablePanel.IsVisible = signedIn;
            SettingsBtn.IsVisible = !signedIn;
            UserMenuBtn.IsVisible = signedIn;
            if (signedIn) BuildUserMenu();
        }

        private void BuildUserMenu()
        {
            if (UserMenuBtn.Flyout is not MenuFlyout menu) return;
            var code = _service.TeacherShortName;
            var name = !string.IsNullOrWhiteSpace(code) ? code.Trim()
                     : !string.IsNullOrWhiteSpace(_settings.Username) ? _settings.Username.Trim()
                     : "Konto";
            UserMenuBtn.Content = $"\U0001F464 {name} ▾";

            var settings = new MenuItem { Header = "⚙ Einstellungen …" };
            settings.Click += (_, _) => MainBrowseFolderBtn_Click(this, new RoutedEventArgs());
            var logout = new MenuItem { Header = "\U0001F6AA Abmelden" };
            logout.Click += async (_, _) => await LogoutAsync();

            menu.Items.Clear();
            menu.Items.Add(new MenuItem
            {
                Header = $"Angemeldet: {_settings.Username} ({_service.GetUserInfo()})",
                IsEnabled = false,
            });
            menu.Items.Add(new Separator());
            menu.Items.Add(settings);
            menu.Items.Add(new Separator());
            menu.Items.Add(logout);
        }

        // Zurück zum Anmeldebildschirm. Ein gemerktes Passwort bleibt gespeichert,
        // sonst wird das Passwortfeld geleert.
        private async Task LogoutAsync()
        {
            CloseSidePanel();
            await _service.LogoutAsync();
            if (string.IsNullOrEmpty(_settings.Password)) PasswordBox.Text = "";
            StatusText.Text = "";
            SetSignedIn(false);
        }
    }
}
