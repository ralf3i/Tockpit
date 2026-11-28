# Tockpit

Ein Desktop-Werkzeug für Lehrkräfte, das Daten aus **WebUntis** und **Moodle** an einem Ort zusammenführt: Stundenplan, Klassen, Schülerlisten, Sitzpläne, Prüfungen und Moodle-Abgaben.

Gebaut mit [.NET](https://dotnet.microsoft.com/) und [Avalonia UI](https://avaloniaui.net/), damit es plattformübergreifend läuft (Windows, macOS, Linux).

> **Hinweis:** Tockpit ist ein inoffizielles, privates Projekt. Es steht in keiner Verbindung zu Untis GmbH oder Moodle Pty Ltd. „WebUntis“ und „Moodle“ sind Marken ihrer jeweiligen Inhaber.

## Funktionen

- **Stundenplan:** Wochenansicht des eigenen WebUntis-Stundenplans, Navigation zwischen Wochen
- **Stundenpläne:** Stundenpläne anderer Klassen und Lehrkräfte durchsuchen
- **Vergleich:** Stundenpläne von Lehrkräften und Klassen überlagern
- **Prüfungskalender:** Überblick über die geplanten Prüfungen
- **Schülerlisten:** Schülerinnen und Schüler einer Stunde bzw. Klasse, inklusive Fotos
- **Sitzplan:** Sitzpläne erstellen und als Excel speichern
- **Lehrstoff:** Lehrstoff pro Stunde erfassen
- **Moodle:** Abgaben und Tests aus Moodle-Kursen anzeigen und herunterladen
- **Export:** Jahresexport und CSV-/Excel-Export

## Voraussetzungen

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- Ein Zugang zu WebUntis (und optional zu Moodle) der eigenen Schule

## Bauen und Starten

```bash
git clone https://github.com/ralf3i/Tockpit.git
cd Tockpit
dotnet run --project Tockpit
```

Release-Build:

```bash
dotnet publish Tockpit -c Release
```

## Konfiguration

Beim ersten Start in **Einstellungen** die WebUntis-Schule/den Server, optional die Moodle-URL und den Datenordner eintragen.

Einstellungen und Caches liegen im Benutzerprofil:

| System  | Ort                                         |
|---------|---------------------------------------------|
| Windows | `%AppData%\Tockpit`                         |
| macOS   | `~/Library/Application Support/Tockpit`     |
| Linux   | `~/.config/Tockpit`                         |

Ältere Daten aus `WebUntisViewer` (dem früheren Namen) werden beim ersten Start automatisch übernommen.

## Datenschutz und Sicherheit

- Tockpit verarbeitet personenbezogene Daten von Schülerinnen und Schülern (Namen, Fotos, Abgaben). Diese bleiben lokal auf dem eigenen Rechner. Bitte die Datenschutzvorgaben der eigenen Schule beachten.
- Wird **„Passwort merken“** aktiviert, landet das Passwort im Passwortspeicher des Betriebssystems, nicht in `settings.json`:
  - macOS: Schlüsselbund
  - Windows: mit DPAPI an das Windows-Konto gebunden verschlüsselt (`password.bin` im Datenordner)
  - Linux: Secret Service / GNOME-Schlüsselbund über `secret-tool` (falls nicht installiert, wird das Passwort nicht gespeichert)
- Mit gemerktem Passwort meldet sich Tockpit beim Start automatisch an. Wer beim Start die **Umschalttaste** gedrückt hält, wird nicht automatisch angemeldet (macOS, Windows).
- Bitte niemals `settings.json`, Caches, Fotos oder exportierte Listen in ein Repository einchecken.

## Lizenz

Der Quellcode von Tockpit steht unter der [MIT-Lizenz](LICENSE).

Verwendete Bibliotheken haben eigene Lizenzen. Insbesondere **EPPlus** (Excel-Export) steht ab Version 5 unter der [Polyform Noncommercial License](https://polyformproject.org/licenses/noncommercial/1.0.0/) und darf ohne kommerzielle EPPlus-Lizenz nur **nicht-kommerziell** genutzt werden.
