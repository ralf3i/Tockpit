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
- **Sitzplan:** Sitzpläne erstellen, Mitarbeit mit +/− und Grund bewerten, alles in einer Excel-Datei je Klasse und Fach; ein „intelligenter Würfel“ wählt bevorzugt Schüler mit wenigen Bewertungen
- **Handy-Version:** Im Sitzplan zeigt 📱 einen QR-Code – damit öffnet sich am Handy eine Liste der Klasse, und man kann die Mitarbeit mitschreiben, während man durch die Klasse geht. Läuft im WLAN direkt über Tockpit am Laptop (keine Cloud, kein Konto), optional verschlüsselt (https) und als Icon am Home-Bildschirm
- **Lehrstoff:** Lehrstoff pro Stunde erfassen
- **Moodle:** Abgaben und Tests aus Moodle-Kursen anzeigen und herunterladen
- **Export:** Jahresexport und CSV-/Excel-Export

## Download

Fertige Versionen gibt es unter [**Releases**](https://github.com/ralf3i/Tockpit/releases) – dafür muss **kein .NET installiert** sein:

- **macOS** (Apple Silicon, M1 oder neuer): `Tockpit-macOS-arm64.zip` entpacken, `Tockpit.app` in den Programme-Ordner ziehen. Beim ersten Start: Systemeinstellungen → Datenschutz & Sicherheit → „Dennoch öffnen“ (die App ist nicht von Apple notarisiert).
- **Windows** (experimentell): `Tockpit.exe` herunterladen und starten; bei der SmartScreen-Warnung „Weitere Informationen → Trotzdem ausführen“.

Die Releases werden nicht bei jeder Änderung neu erstellt und sind daher eventuell nicht auf dem allerneuesten Stand. Wer die aktuelle Version will, baut Tockpit selbst (siehe unten).

Voraussetzung in jedem Fall: ein Zugang zu WebUntis (und optional zu Moodle) der eigenen Schule.

## Selbst bauen und starten

Nur dafür wird das [.NET 10 SDK](https://dotnet.microsoft.com/download) benötigt.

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
- **Handy-Version:** Standardmäßig läuft die Verbindung zwischen Handy und Laptop **unverschlüsselt** (http), geschützt nur durch den Zugangscode im QR-Code. Das ist kein Problem, wenn der Laptop am **Hotspot des eigenen Handys** hängt. In einem öffentlichen oder von vielen genutzten WLAN sollte man **https einrichten** (Einstellungen → Misc → Handy-Zugriff): Tockpit erzeugt dafür ein eigenes Zertifikat, das man einmal am Handy installiert. Das ist für **iPhone mit Mac** umgesetzt; für Windows und Android ist dort eventuell noch Arbeit nötig.
- Bitte niemals `settings.json`, Caches, Fotos oder exportierte Listen in ein Repository einchecken.

## Lizenz

Der Quellcode von Tockpit steht unter der [MIT-Lizenz](LICENSE).

Verwendete Bibliotheken haben eigene Lizenzen. Insbesondere **EPPlus** (Excel-Export) steht ab Version 5 unter der [Polyform Noncommercial License](https://polyformproject.org/licenses/noncommercial/1.0.0/) und darf ohne kommerzielle EPPlus-Lizenz nur **nicht-kommerziell** genutzt werden.
