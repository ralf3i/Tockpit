using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace Tockpit;

/// <summary>
/// Zentrale Ersatz-APIs fuer WPF's MessageBox/OpenFileDialog/SaveFileDialog/OpenFolderDialog,
/// die es unter Avalonia nicht gibt (dort ist alles async ueber IStorageProvider/eigene Fenster).
/// Jede neue Datei-/Ordnerauswahl oder Hinweis-Box sollte hierueber laufen statt eigenen Code zu bauen.
/// </summary>
public static class DialogHelper
{
    public static Task ShowMessageAsync(Window owner, string text, string title = "Hinweis", DialogIcon icon = DialogIcon.Info)
        => MessageDialogWindow.ShowMessageAsync(owner, text, title, icon);

    public static Task ShowErrorAsync(Window owner, string text, string title = "Fehler")
        => MessageDialogWindow.ShowMessageAsync(owner, text, title, DialogIcon.Error);

    public static Task<bool> ShowConfirmAsync(Window owner, string text, string title = "Bestätigen", DialogIcon icon = DialogIcon.Question)
        => MessageDialogWindow.ShowYesNoAsync(owner, text, title, icon);

    public static Task<bool> ShowOkCancelAsync(Window owner, string text, string title, DialogIcon icon = DialogIcon.Warning)
        => MessageDialogWindow.ShowTwoButtonAsync(owner, text, title, icon, "OK", "Abbrechen");

    /// <summary>Fenster mit einem oder mehreren QR-Codes (je mit Beschriftung und Text darunter).</summary>
    public static async Task ShowQrAsync(Window owner, string title, string intro,
        IReadOnlyList<(string Label, string Text)> codes, string footer)
    {
        var panel = new StackPanel { Margin = new Avalonia.Thickness(20), Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = intro, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 20,
                                   HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center };
        foreach (var (label, text) in codes)
        {
            var png = new QRCoder.PngByteQRCode(new QRCoder.QRCodeGenerator().CreateQrCode(text, QRCoder.QRCodeGenerator.ECCLevel.M)).GetGraphic(10);
            row.Children.Add(new StackPanel
            {
                Width = 220, Spacing = 4,
                Children =
                {
                    new TextBlock { Text = label, FontWeight = Avalonia.Media.FontWeight.SemiBold, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    new Image { Source = new Avalonia.Media.Imaging.Bitmap(new MemoryStream(png)), Width = 200, Height = 200 },
                    new SelectableTextBlock { Text = text, FontSize = 10, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                }
            });
        }
        panel.Children.Add(row);
        if (!string.IsNullOrEmpty(footer))
            panel.Children.Add(new TextBlock { Text = footer, FontSize = 11, Opacity = 0.75, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        var close = new Button { Content = "Schließen", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, IsDefault = true, IsCancel = true };
        panel.Children.Add(close);
        var win = new Window
        {
            Title = title, Width = Math.Max(420, codes.Count * 240 + 40), SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = panel,
        };
        close.Click += (_, _) => win.Close();
        await win.ShowDialog(owner);
    }

    /// <summary>Einzeilige Texteingabe; null bei Abbrechen/Esc.</summary>
    public static async Task<string?> ShowInputAsync(Window owner, string prompt, string title)
    {
        var box = new TextBox { Margin = new Avalonia.Thickness(0, 8, 0, 12) };
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80, Margin = new Avalonia.Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Abbrechen", IsCancel = true, MinWidth = 80 };
        var win = new Window
        {
            Title = title, Width = 360, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(16),
                Children =
                {
                    new TextBlock { Text = prompt },
                    box,
                    new StackPanel
                    {
                        Orientation = Avalonia.Layout.Orientation.Horizontal,
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                        Children = { ok, cancel }
                    }
                }
            }
        };
        ok.Click += (_, _) => win.Close(box.Text);
        cancel.Click += (_, _) => win.Close(null);
        win.Opened += (_, _) => box.Focus();
        return await win.ShowDialog<string?>(owner);
    }

    /// <summary>Mehrzeilige Texteingabe mit Vorgabetext; null bei Abbrechen/Esc. Enter = neue Zeile.</summary>
    public static async Task<string?> ShowMultilineInputAsync(Window owner, string prompt, string title, string initial)
    {
        var box = new TextBox
        {
            Text = initial, AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            MinHeight = 120, MaxHeight = 300, Margin = new Avalonia.Thickness(0, 8, 0, 12),
        };
        var ok = new Button { Content = "Speichern", MinWidth = 80, Margin = new Avalonia.Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Abbrechen", IsCancel = true, MinWidth = 80 };
        var win = new Window
        {
            Title = title, Width = 420, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(16),
                Children =
                {
                    new TextBlock { Text = prompt, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    box,
                    new StackPanel
                    {
                        Orientation = Avalonia.Layout.Orientation.Horizontal,
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                        Children = { ok, cancel }
                    }
                }
            }
        };
        ok.Click += (_, _) => win.Close(box.Text ?? "");
        cancel.Click += (_, _) => win.Close(null);
        win.Opened += (_, _) => { box.Focus(); box.CaretIndex = box.Text?.Length ?? 0; };
        return await win.ShowDialog<string?>(owner);
    }

    /// <param name="filters">Je Eintrag: Anzeigename + Dateiendungen ohne Punkt, z.B. ("Excel-Dateien", "xlsx")</param>
    public static async Task<string?> PickOpenFileAsync(Window owner, string title, params (string Name, string[] Patterns)[] filters)
    {
        var result = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = BuildFilters(filters),
        });
        return result.Count > 0 ? result[0].TryGetLocalPath() : null;
    }

    public static async Task<string?> PickSaveFileAsync(Window owner, string title, string? suggestedFileName, params (string Name, string[] Patterns)[] filters)
    {
        var result = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedFileName,
            FileTypeChoices = BuildFilters(filters),
        });
        return result?.TryGetLocalPath();
    }

    public static async Task<string?> PickFolderAsync(Window owner, string title, string? startLocation = null)
    {
        IStorageFolder? start = null;
        if (!string.IsNullOrEmpty(startLocation) && Directory.Exists(startLocation))
            start = await owner.StorageProvider.TryGetFolderFromPathAsync(startLocation);

        var result = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            SuggestedStartLocation = start,
        });
        return result.Count > 0 ? result[0].TryGetLocalPath() : null;
    }

    private static List<FilePickerFileType> BuildFilters((string Name, string[] Patterns)[] filters)
    {
        var list = new List<FilePickerFileType>();
        foreach (var (name, patterns) in filters)
            list.Add(new FilePickerFileType(name) { Patterns = patterns.Select(p => $"*.{p}").ToList() });
        return list;
    }

    /// <summary>Oeffnet eine Datei oder einen Ordner mit dem OS-Standardprogramm (Explorer/Finder/xdg-open).</summary>
    public static void OpenPath(string path)
    {
        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                Process.Start("open", $"\"{path}\"");
            else
                Process.Start("xdg-open", $"\"{path}\"");
        }
        catch
        {
            // Oeffnen ist best-effort (kein Standardprogramm o.ae.) - Datei/Ordner wurde trotzdem erzeugt.
        }
    }

    /// <summary>
    /// Oeffnet den Dateimanager mit der Datei bereits markiert/ausgewaehlt (wie WPFs
    /// "explorer.exe /select,..."). Windows/macOS unterstuetzen das direkt; unter Linux gibt es
    /// keinen plattformweiten Standard dafuer, daher Fallback auf "enthaltenden Ordner oeffnen".
    /// </summary>
    public static void RevealInFileManager(string filePath)
    {
        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\""));
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                Process.Start("open", $"-R \"{filePath}\"");
            else
            {
                var dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir)) OpenPath(dir);
            }
        }
        catch
        {
            // Best-effort, siehe OpenPath.
        }
    }
}
