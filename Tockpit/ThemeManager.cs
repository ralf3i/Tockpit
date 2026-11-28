using Avalonia;
using Avalonia.Media;

namespace Tockpit
{
    /// <summary>Applies light or dark theme by updating Application-level resources.</summary>
    public static class ThemeManager
    {
        /// <summary>
        /// Wird nach jedem Theme-Wechsel gefeuert, damit Fenster mit
        /// code-seitig erstellten Controls (z.B. SeatingWindow) neu bauen koennen.
        /// </summary>
        public static event Action? ThemeChanged;

        public static void Apply(string theme)
        {
            var r = Application.Current!.Resources;
            bool dark = theme == "Dark";

            // MainWindow / SettingsWindow / DebugWindow
            r["WindowBg"] = Brush(dark ? "#1A1A2E" : "#F4F6FB");
            r["SectionBg"] = Brush(dark ? "#16213E" : "#FFFFFF");
            r["InputBg"] = Brush(dark ? "#0F3460" : "#FFFFFF");
            r["PanelBg"] = Brush(dark ? "#16213E" : "#FFFFFF");
            r["HeaderBg"] = Brush(dark ? "#0D2137" : "#3A5FA0");
            r["CardBg"] = Brush(dark ? "#1A2744" : "#FFFFFF");

            r["TitleFg"] = Brush(dark ? "#E8EAF6" : "#1A2340");
            r["LabelFg"] = Brush(dark ? "#B0BEC5" : "#3A4A6B");
            r["InputFg"] = Brush(dark ? "#E8EAF6" : "#1A2340");
            r["HintFg"] = Brush(dark ? "#607D8B" : "#8090A8");
            r["BtnFg"] = Brush(dark ? "#E8EAF6" : "#FFFFFF");

            r["InputBorder"] = Brush(dark ? "#2E75B6" : "#C8D0E0");
            r["BtnBg"] = Brush(dark ? "#2E75B6" : "#3A5FA0");
            r["CancelBg"] = Brush(dark ? "#37474F" : "#8090A8");
            r["AccentBlue"] = Brush(dark ? "#4F8EF7" : "#3A5FA0");

            r["LoginCardBg"] = Brush(dark ? "#16213E" : "#FFFFFF");
            r["LoginFg"] = Brush(dark ? "#B0BEC5" : "#4A5A7B");

            // SeatingWindow
            r["SW_WindowBg"] = Brush(dark ? "#1A1A2E" : "#F0F4FA");
            r["SW_ToolbarBg"] = Brush(dark ? "#16213E" : "#1E2A4A");
            r["SW_ExcelBarBg"] = Brush(dark ? "#0D1820" : "#2A3A50");
            r["SW_CanvasBg"] = Brush(dark ? "#1A1A2E" : "#DDE6F5");

            r["SW_CardBg"] = Brush(dark ? "#16213E" : "#FFFFFF");
            r["SW_CardBorder"] = Brush(dark ? "#2E75B6" : "#4F8EF7");
            r["SW_PhotoBg"] = Brush(dark ? "#243050" : "#E8EEF8");
            r["SW_InitialsFg"] = Brush(dark ? "#90CAF9" : "#4F8EF7");
            r["SW_NameFg"] = Brush(dark ? "#FFFFFF" : "#1E2A4A");

            r["SW_PlusBg"] = Brush(dark ? "#1B5E20" : "#2E7D32");
            r["SW_MinusBg"] = Brush(dark ? "#B71C1C" : "#C62828");

            r["SW_ExcelInputBg"] = Brush(dark ? "#1A2A3A" : "#FFFFFF");
            r["SW_ExcelInputFg"] = Brush(dark ? "#E0E0E0" : "#1A2340");
            r["SW_ExcelBorder"] = Brush(dark ? "#2E75B6" : "#A0B4D0");
            r["SW_LabelFg"] = Brush(dark ? "#90CAF9" : "#AAC4FF");

            ThemeChanged?.Invoke();
        }

        private static SolidColorBrush Brush(string hex) => new(Color.Parse(hex));
    }
}
