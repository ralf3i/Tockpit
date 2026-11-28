using System.Text.RegularExpressions;

namespace Tockpit
{
    // Erzeugt den Excel-Pfad eines Sitzplans aus der Namensmaske in den Einstellungen,
    // z. B. "/Users/ralf/HTL/Klassen/2026_27/<Class>/Tockpit.xlsx".
    //
    // Platzhalter (Groß-/Kleinschreibung egal, deutsche Namen gehen auch):
    //   <Class>   / <Klasse>  Klasse(n), z. B. 2AHEL (mehrere: 2AHEL-2BHEL)
    //   <Day>     / <Tag>     Wochentag, z. B. TUESDAY
    //   <Subject> / <Fach>    Fach, z. B. FSST
    public static class ExcelPathMask
    {
        public const string Help =
            "Platzhalter: <Class> (z. B. 2AHEL), <Day> (z. B. TUESDAY), <Subject> (z. B. FSST). " +
            "Auch <Klasse>, <Tag>, <Fach>. Beispiel: /Users/ralf/HTL/Klassen/2026_27/<Class>/Tockpit.xlsx";

        private static readonly Regex Placeholder = new("<([^<>]+)>", RegexOptions.Compiled);

        /// <summary>Liefert den Pfad, oder null + Fehlermeldung, wenn die Maske nicht passt.</summary>
        public static string? Expand(string mask, string className, string day, string subject, out string error)
        {
            error = "";
            if (string.IsNullOrWhiteSpace(mask))
            {
                error = "In den Einstellungen ist noch keine Namensmaske für Sitzplan-Dateien festgelegt.";
                return null;
            }

            var unknown = new List<string>();
            var result = Placeholder.Replace(mask.Trim(), m =>
            {
                switch (m.Groups[1].Value.Trim().ToLowerInvariant())
                {
                    case "class": case "klasse": return Clean(className);
                    case "day": case "tag": return Clean(day);
                    case "subject": case "fach": return Clean(subject);
                    default: unknown.Add(m.Value); return m.Value;
                }
            });
            if (unknown.Count > 0)
            {
                error = $"Unbekannte Platzhalter in der Namensmaske: {string.Join(", ", unknown.Distinct())}\n\n{Help}";
                return null;
            }

            if (result.StartsWith("~/"))
                result = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), result[2..]);
            result = SettingsWindow.ResolvePath(result);
            if (!result.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)) result += ".xlsx";
            return result;
        }

        // Platzhalter-Werte dürfen keine Pfadtrenner oder ungültigen Zeichen enthalten.
        private static string Clean(string value) =>
            string.Concat(value.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
    }
}
