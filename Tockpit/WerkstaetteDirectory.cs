using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Tockpit
{
    // Lädt die in den Einstellungen gewählte CSV-Liste (Kurzzeichen -> Werkstätte ja/nein),
    // z.B. aus "Liste_MU.xlsx" nach CSV umgewandelt (Spalten: Kurzzeichen;Nachname;Vorname;
    // Kategorie;Werkstaette). Nur die Spalten Kurzzeichen und Werkstaette sind für die
    // Zuordnung zwingend, Kategorie wird für die Anzeige übernommen, falls vorhanden.
    // Verwendet, um pro Stunde/Lehrer (anhand des WebUntis-Kurzzeichens, WebUntisLesson.
    // Teachers[].Name) zu erkennen, ob es sich um Werkstätten- oder Theorieunterricht
    // handelt — in Auswertungen (Jahresexport, Stundenplan-Browser) angezeigt.
    public class WerkstaetteDirectory
    {
        private readonly Dictionary<string, (string Category, bool IsWerkstaette)> _byShort;

        public static readonly WerkstaetteDirectory Empty = new(new());
        public bool HasData => _byShort.Count > 0;

        private WerkstaetteDirectory(Dictionary<string, (string, bool)> map) => _byShort = map;

        public static WerkstaetteDirectory LoadFromCsv(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return Empty;
            try
            {
                var rows = CsvUtil.ReadFile(path);
                if (rows.Count == 0) return Empty;

                // Spalten per Header-Zeile finden (case-insensitive), damit auch leicht
                // abweichende Spaltenreihenfolgen funktionieren.
                var header = rows[0].Select(h => h.Trim().ToLowerInvariant()).ToList();
                int shortIdx = header.FindIndex(h => h.Contains("kurzz"));
                int catIdx = header.FindIndex(h => h.Contains("kategorie"));
                int wsIdx = header.FindIndex(h => h.Contains("werkst"));
                if (shortIdx < 0 || wsIdx < 0) return Empty;

                var map = new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase);
                foreach (var row in rows.Skip(1))
                {
                    if (row.Length <= Math.Max(shortIdx, wsIdx)) continue;
                    var kurzz = row[shortIdx].Trim();
                    if (kurzz.Length == 0) continue;
                    var wsVal = row[wsIdx].Trim();
                    bool isWs = wsVal.Equals("Ja", StringComparison.OrdinalIgnoreCase)
                             || wsVal.Equals("true", StringComparison.OrdinalIgnoreCase)
                             || wsVal == "1";
                    var cat = catIdx >= 0 && catIdx < row.Length ? row[catIdx].Trim() : (isWs ? "Werkstätte" : "Theorie");
                    map[kurzz] = (cat, isWs);
                }
                return new WerkstaetteDirectory(map);
            }
            catch { return Empty; }
        }

        // Werkstätten-Status einer Stunde: "Ja", wenn mind. ein beteiligter Lehrer laut
        // Liste Werkstätte unterrichtet, "Nein" wenn alle bekannten Lehrer Theorie sind,
        // null wenn keiner der Lehrer-Kurzzeichen in der Liste gefunden wurde.
        public bool? IsWerkstaette(IEnumerable<string> teacherShortNames)
        {
            bool anyKnown = false, anyWs = false;
            foreach (var name in teacherShortNames)
            {
                if (!_byShort.TryGetValue(name, out var entry)) continue;
                anyKnown = true;
                if (entry.IsWerkstaette) anyWs = true;
            }
            return anyKnown ? anyWs : (bool?)null;
        }

        public string Label(IEnumerable<string> teacherShortNames) => IsWerkstaette(teacherShortNames) switch
        {
            true => "Werkstätte",
            false => "Theorie",
            null => ""
        };

        public string? CategoryFor(string teacherShortName) =>
            _byShort.TryGetValue(teacherShortName, out var entry) ? entry.Category : null;
    }
}
