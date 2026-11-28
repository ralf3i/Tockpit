using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Tockpit
{
    // Speichert das gemerkte Passwort im Passwortspeicher des Betriebssystems statt im
    // Klartext in settings.json:
    //   macOS   – Schlüsselbund (über /usr/bin/security)
    //   Windows – DPAPI, an das Windows-Konto gebunden (Datei password.bin im Datenordner)
    //   Linux   – Secret Service / GNOME-Schlüsselbund (über secret-tool, falls installiert)
    // Das Passwort wird Base64-kodiert abgelegt, damit Sonderzeichen/Umlaute beim Weiterreichen
    // an die Kommandozeilen-Werkzeuge kein Escaping brauchen. Es wird nie als Programm-Argument
    // übergeben (sonst wäre es kurz in der Prozessliste sichtbar), sondern über stdin.
    public static class SecretStore
    {
        private const string Service = "Tockpit";
        private const string Account = "WebUntis/Moodle";

        private static readonly string WindowsFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Tockpit", "password.bin");

        /// <summary>Gibt das gespeicherte Passwort zurück, oder "" wenn keines gespeichert ist.</summary>
        public static string Load()
        {
            try
            {
                string? encoded = null;
                if (OperatingSystem.IsMacOS())
                {
                    var (rc, output) = Run("/usr/bin/security",
                        new[] { "find-generic-password", "-s", Service, "-a", Account, "-w" }, null);
                    if (rc == 0) encoded = output.Trim();
                }
                else if (OperatingSystem.IsWindows())
                {
                    if (File.Exists(WindowsFile))
                    {
                        var plain = ProtectedData.Unprotect(File.ReadAllBytes(WindowsFile), null,
                            DataProtectionScope.CurrentUser);
                        return Encoding.UTF8.GetString(plain);
                    }
                }
                else if (OperatingSystem.IsLinux())
                {
                    var (rc, output) = Run("secret-tool",
                        new[] { "lookup", "service", Service, "account", Account }, null);
                    if (rc == 0) encoded = output.Trim();
                }
                return string.IsNullOrEmpty(encoded) ? "" : Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
            }
            catch
            {
                return "";
            }
        }

        /// <summary>Speichert das Passwort. Liefert false, wenn auf diesem System kein sicherer Speicher verfügbar ist.</summary>
        public static bool Save(string password)
        {
            if (string.IsNullOrEmpty(password)) { Delete(); return true; }
            try
            {
                var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(password));
                if (OperatingSystem.IsMacOS())
                {
                    // "security -i" liest Befehle von stdin; -U aktualisiert einen vorhandenen Eintrag.
                    var cmd = $"add-generic-password -U -s \"{Service}\" -a \"{Account}\" -l \"Tockpit\" -w \"{encoded}\"\n";
                    var (rc, _) = Run("/usr/bin/security", new[] { "-i" }, cmd);
                    return rc == 0 && Load() == password;
                }
                if (OperatingSystem.IsWindows())
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(WindowsFile)!);
                    var cipher = ProtectedData.Protect(Encoding.UTF8.GetBytes(password), null,
                        DataProtectionScope.CurrentUser);
                    File.WriteAllBytes(WindowsFile, cipher);
                    return true;
                }
                if (OperatingSystem.IsLinux())
                {
                    var (rc, _) = Run("secret-tool",
                        new[] { "store", "--label=Tockpit", "service", Service, "account", Account }, encoded);
                    return rc == 0;
                }
            }
            catch { }
            return false;
        }

        /// <summary>Entfernt ein gespeichertes Passwort (falls vorhanden).</summary>
        public static void Delete()
        {
            try
            {
                if (OperatingSystem.IsMacOS())
                    Run("/usr/bin/security", new[] { "delete-generic-password", "-s", Service, "-a", Account }, null);
                else if (OperatingSystem.IsWindows())
                {
                    if (File.Exists(WindowsFile)) File.Delete(WindowsFile);
                }
                else if (OperatingSystem.IsLinux())
                    Run("secret-tool", new[] { "clear", "service", Service, "account", Account }, null);
            }
            catch { }
        }

        private static (int ExitCode, string Output) Run(string file, string[] args, string? stdin)
        {
            var psi = new ProcessStartInfo(file)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            if (stdin != null) p.StandardInput.Write(stdin);
            p.StandardInput.Close();
            var output = p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            if (!p.WaitForExit(10000)) { try { p.Kill(); } catch { } return (-1, ""); }
            return (p.ExitCode, output);
        }
    }
}
