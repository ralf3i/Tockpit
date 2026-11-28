using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Tockpit
{
    // Gemeinsame CSV-Hilfsfunktionen für Prüfungskalender- und Stundenplan-Export
    // (Semikolon-getrennt, UTF-8 mit BOM, damit Excel Umlaute korrekt anzeigt).
    internal static class CsvUtil
    {
        public static string Row(params string?[] fields) => string.Join(";", fields.Select(Field));

        private static string Field(string? value)
        {
            value ??= "";
            if (value.Contains(';') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
                return "\"" + value.Replace("\"", "\"\"") + "\"";
            return value;
        }

        public static void WriteFile(string path, IEnumerable<string> rows)
        {
            var sb = new StringBuilder();
            foreach (var row in rows) sb.AppendLine(row);
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        }

        // Liest eine CSV-Datei (Semikolon-getrennt, mit/ohne BOM) für Import-Zwecke
        // (z.B. WerkstaetteDirectory). Leere Zeilen werden übersprungen.
        public static List<string[]> ReadFile(string path)
        {
            var result = new List<string[]>();
            foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
                if (line.Trim().Length > 0)
                    result.Add(ParseLine(line));
            return result;
        }

        private static string[] ParseLine(string line)
        {
            var fields = new List<string>();
            var sb = new StringBuilder();
            bool inQuotes = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (inQuotes)
                {
                    if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                    else if (c == '"') inQuotes = false;
                    else sb.Append(c);
                }
                else if (c == '"') inQuotes = true;
                else if (c == ';') { fields.Add(sb.ToString()); sb.Clear(); }
                else sb.Append(c);
            }
            fields.Add(sb.ToString());
            return fields.ToArray();
        }
    }
}
