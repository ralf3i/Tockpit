using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Tockpit;

public enum DialogIcon { Info, Warning, Error, Question }

public partial class MessageDialogWindow : Window
{
    public MessageDialogWindow()
    {
        InitializeComponent();
    }

    private void YesButton_Click(object? sender, RoutedEventArgs e) => Close(true);
    private void NoButton_Click(object? sender, RoutedEventArgs e) => Close(false);

    private static string IconGlyph(DialogIcon icon) => icon switch
    {
        DialogIcon.Warning => "⚠️",
        DialogIcon.Error => "⛔",
        DialogIcon.Question => "❓",
        _ => "ℹ️",
    };

    public static Task ShowMessageAsync(Window owner, string text, string title, DialogIcon icon = DialogIcon.Info)
    {
        var dlg = Build(text, title, icon, showNo: false, okText: "OK");
        return dlg.ShowDialog(owner);
    }

    public static async Task<bool> ShowYesNoAsync(Window owner, string text, string title, DialogIcon icon = DialogIcon.Question)
    {
        var dlg = Build(text, title, icon, showNo: true, okText: "Ja", noText: "Nein");
        var result = await dlg.ShowDialog<bool?>(owner);
        return result == true;
    }

    /// <summary>Allgemeine Variante mit frei wählbaren Button-Texten (z.B. "OK"/"Abbrechen").</summary>
    public static async Task<bool> ShowTwoButtonAsync(Window owner, string text, string title, DialogIcon icon, string okText, string cancelText)
    {
        var dlg = Build(text, title, icon, showNo: true, okText: okText, noText: cancelText);
        var result = await dlg.ShowDialog<bool?>(owner);
        return result == true;
    }

    private static MessageDialogWindow Build(string text, string title, DialogIcon icon, bool showNo, string okText, string noText = "Nein")
    {
        var dlg = new MessageDialogWindow();
        dlg.Title = title;
        dlg.TitleText.Text = title;
        dlg.MessageText.Text = text;
        dlg.IconText.Text = IconGlyph(icon);
        dlg.YesButton.Content = okText;
        dlg.NoButton.Content = noText;
        dlg.NoButton.IsVisible = showNo;
        return dlg;
    }
}
