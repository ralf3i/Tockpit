using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Tockpit;

/// <summary>
/// Eigene kleine Zertifizierungsstelle (CA) für die verschlüsselte Handy-Verbindung (https):
/// Die CA wird einmal erzeugt und im Datenordner abgelegt (mobile_ca.pfx, nur für den eigenen Benutzer lesbar).
/// Ihr Zertifikat (ohne Schlüssel) installiert man einmal am iPhone und vertraut ihm.
/// Das Server-Zertifikat stellt Tockpit bei jedem Start des Webservers neu aus – für den Bonjour-Namen
/// (Name.local) und die aktuellen IP-Adressen.
/// </summary>
public static class MobileCertificates
{
    private static string CaFile(string dataDir) => Path.Combine(dataDir, "mobile_ca.pfx");

    public static X509Certificate2 LoadOrCreateCa(string dataDir)
    {
        var file = CaFile(dataDir);
        if (File.Exists(file))
        {
            try { return X509CertificateLoader.LoadPkcs12FromFile(file, null, X509KeyStorageFlags.Exportable); }
            catch { /* beschädigt → neu erzeugen (iPhone muss dann neu eingerichtet werden) */ }
        }

        using var key = RSA.Create(2048);
        var name = $"Tockpit {Environment.MachineName} ({DateTime.Now:yyyy-MM-dd})";
        var req = new CertificateRequest($"CN={name}, O=Tockpit", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign | X509KeyUsageFlags.DigitalSignature, true));
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, false));
        using var ca = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));

        Directory.CreateDirectory(dataDir);
        File.WriteAllBytes(file, ca.Export(X509ContentType.Pkcs12));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        return X509CertificateLoader.LoadPkcs12FromFile(file, null, X509KeyStorageFlags.Exportable);
    }

    /// <summary>CA-Zertifikat ohne Schlüssel (DER) – das wird am iPhone installiert.</summary>
    public static byte[] CaCertificateDer(string dataDir)
    {
        using var ca = LoadOrCreateCa(dataDir);
        return ca.Export(X509ContentType.Cert);
    }

    /// <summary>
    /// iOS-Konfigurationsprofil mit dem CA-Zertifikat. Ein nacktes .crt bricht Safari am iPhone oft mit
    /// "Download abgebrochen" ab; ein .mobileconfig erkennt iOS zuverlässig als installierbares Profil.
    /// Die UUIDs leiten sich vom Zertifikat ab, damit eine erneute Installation das alte Profil ersetzt.
    /// </summary>
    public static string MobileConfig(string dataDir)
    {
        var der = CaCertificateDer(dataDir);
        var hash = SHA256.HashData(der);
        var certUuid = new Guid(hash[..16]).ToString().ToUpperInvariant();
        var profileUuid = new Guid(hash[16..32]).ToString().ToUpperInvariant();
        return $$"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
              <key>PayloadContent</key>
              <array>
                <dict>
                  <key>PayloadCertificateFileName</key><string>Tockpit.cer</string>
                  <key>PayloadContent</key><data>{{Convert.ToBase64String(der)}}</data>
                  <key>PayloadDescription</key><string>Zertifikat für die verschlüsselte Verbindung zu Tockpit am Laptop</string>
                  <key>PayloadDisplayName</key><string>Tockpit {{Environment.MachineName}}</string>
                  <key>PayloadIdentifier</key><string>tockpit.ca.{{certUuid}}</string>
                  <key>PayloadType</key><string>com.apple.security.root</string>
                  <key>PayloadUUID</key><string>{{certUuid}}</string>
                  <key>PayloadVersion</key><integer>1</integer>
                </dict>
              </array>
              <key>PayloadDescription</key><string>Erlaubt die verschlüsselte Verbindung (https) zur Mitarbeit in Tockpit.</string>
              <key>PayloadDisplayName</key><string>Tockpit Handy-Zugriff</string>
              <key>PayloadIdentifier</key><string>tockpit.profile.{{profileUuid}}</string>
              <key>PayloadRemovalDisallowed</key><false/>
              <key>PayloadType</key><string>Configuration</string>
              <key>PayloadUUID</key><string>{{profileUuid}}</string>
              <key>PayloadVersion</key><integer>1</integer>
            </dict>
            </plist>
            """;
    }

    /// <summary>Server-Zertifikat für die angegebenen Namen und IP-Adressen, signiert von der CA.</summary>
    public static X509Certificate2 CreateServerCertificate(string dataDir, IEnumerable<string> dnsNames, IEnumerable<IPAddress> ips)
    {
        using var ca = LoadOrCreateCa(dataDir);
        using var key = RSA.Create(2048);
        var names = dnsNames.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var req = new CertificateRequest($"CN={names.FirstOrDefault() ?? "Tockpit"}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") /* Serverauthentifizierung */ }, false));
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, false));
        req.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(ca, true, false));
        var san = new SubjectAlternativeNameBuilder();
        foreach (var n in names) san.AddDnsName(n);
        foreach (var ip in ips.Distinct()) san.AddIpAddress(ip);
        req.CertificateExtensions.Add(san.Build());

        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7F;   // positiv
        // iOS akzeptiert Server-Zertifikate nur mit max. 825 Tagen Laufzeit
        using var cert = req.Create(ca, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(365), serial);
        using var withKey = cert.CopyWithPrivateKey(key);
        // über PKCS#12 neu laden: unter macOS braucht SslStream einen importierten (nicht flüchtigen) Schlüssel
        return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12), null);
    }
}
