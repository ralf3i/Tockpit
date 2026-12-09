using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Avalonia.Threading;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Tockpit;

/// <summary>Was die Handy-Seite vom gerade offenen Sitzplan braucht (läuft im UI-Thread).</summary>
public interface IMobileSession
{
    object GetMobileState();
    object MobileRate(int studentId, int delta, string reason);
    string? GetMobilePhotoPath(int studentId);
}

/// <summary>
/// Kleiner Webserver im lokalen Netz, über den das Handy im gerade offenen Sitzplan Mitarbeit vergibt.
/// Zugriff nur mit dem Zugangscode in der URL (http://&lt;Laptop&gt;:&lt;Port&gt;/m/&lt;Code&gt;).
/// Optional zusätzlich verschlüsselt (https) mit eigenem Zertifikat, siehe MobileCertificates.
/// Die Bewertungen laufen über dieselben Funktionen wie die Klicks im Sitzplan-Fenster.
/// </summary>
public static class MobileServer
{
    public record Options(int Port, string Token, bool Https, int HttpsPort, string DataDir);

    private static WebApplication? _app;
    private static Options? _options;
    private static HashSet<string> _certIps = new();
    public static int Port => _options?.Port ?? 0;
    public static string Token => _options?.Token ?? "";
    public static bool HttpsActive { get; private set; }
    public static string? Error { get; private set; }
    public static bool IsRunning => _app != null;

    /// <summary>Der gerade offene Sitzplan (null = keiner offen).</summary>
    public static IMobileSession? Current { get; set; }

    public static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();

    public static async Task StartAsync(Options options)
    {
        await StopAsync();
        _options = options;
        HttpsActive = false;
        Error = null;
        try
        {
            X509Certificate2? cert = null;
            if (options.Https)
            {
                var ips = LocalIPv4s().Select(IPAddress.Parse).Append(IPAddress.Loopback).ToList();
                var names = new[] { BonjourName(), "localhost" }.Where(n => n != null).Select(n => n!);
                cert = MobileCertificates.CreateServerCertificate(options.DataDir, names, ips);
                _certIps = ips.Select(i => i.ToString()).ToHashSet();
            }

            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(k =>
            {
                // ListenAnyIP: IPv4 + IPv6 (".local" löst am iPhone oft zu IPv6 auf)
                k.ListenAnyIP(options.Port);
                if (cert != null) k.ListenAnyIP(options.HttpsPort, l => l.UseHttps(cert));
            });
            var app = builder.Build();

            // ohne Zugangscode: nur das CA-Zertifikat (öffentlich, ohne Schlüssel) und die Icons
            // als iOS-Profil, ohne "attachment" (sonst bricht Safari den Download ab)
            app.MapGet("/tockpit.mobileconfig", () => Results.Text(MobileCertificates.MobileConfig(options.DataDir),
                "application/x-apple-aspen-config", System.Text.Encoding.UTF8));
            foreach (var size in new[] { 180, 192, 512 })
                app.MapGet($"/icon-{size}.png", () => Results.File(Resource($"Tockpit.icon-{size}.png"), "image/png"));

            app.MapGet("/m/{token}/manifest.json", (string token) => token != Token ? Results.NotFound() : Results.Json(new
            {
                name = "Tockpit Mitarbeit",
                short_name = "Tockpit",
                start_url = $"/m/{Token}",
                scope = "/",
                display = "standalone",
                background_color = "#1F2A3A",
                theme_color = "#1F2A3A",
                icons = new[]
                {
                    new { src = "/icon-192.png", sizes = "192x192", type = "image/png" },
                    new { src = "/icon-512.png", sizes = "512x512", type = "image/png" },
                },
            }, contentType: "application/manifest+json"));

            app.MapGet("/m/{token}", (string token) =>
                token != Token ? Results.NotFound() : Results.Content(PageHtml.Value.Replace("{{TOKEN}}", Token), "text/html; charset=utf-8"));

            app.MapGet("/api/{token}/state", async (string token) =>
            {
                if (token != Token) return Results.NotFound();
                var s = Current;
                if (s == null) return Results.Json(new { open = false });
                return Results.Json(await Dispatcher.UIThread.InvokeAsync(s.GetMobileState));
            });

            app.MapPost("/api/{token}/rate", async (string token, RateRequest req) =>
            {
                if (token != Token) return Results.NotFound();
                var s = Current;
                if (s == null) return Results.Json(new { open = false });
                var reason = (req.Reason ?? "").Trim();
                if (reason.Length > 100) reason = reason[..100];
                return Results.Json(await Dispatcher.UIThread.InvokeAsync(() => s.MobileRate(req.Id, req.Delta, reason)));
            });

            app.MapGet("/api/{token}/photo/{id:int}", async (HttpContext ctx, string token, int id) =>
            {
                if (token != Token) return Results.NotFound();
                var s = Current;
                if (s == null) return Results.NotFound();
                var path = await Dispatcher.UIThread.InvokeAsync(() => s.GetMobilePhotoPath(id));
                var png = path == null ? null : await Task.Run(() => PhotoPng(path));
                if (png == null) return Results.NotFound();
                ctx.Response.Headers.CacheControl = "private, max-age=600";   // beim Neuzeichnen der Liste nicht neu laden
                return Results.File(png, "image/png");
            });

            await app.StartAsync();
            _app = app;
            HttpsActive = cert != null;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            _app = null;
        }
    }

    /// <summary>Hat sich die IP-Adresse seit dem Start geändert, passt das https-Zertifikat nicht mehr → neu starten.</summary>
    public static async Task EnsureCertificateCurrentAsync()
    {
        if (!HttpsActive || _options == null) return;
        if (LocalIPv4s().All(_certIps.Contains)) return;
        await StartAsync(_options);
    }

    public static async Task StopAsync()
    {
        var app = _app;
        _app = null;
        if (app == null) return;
        try { await app.StopAsync(); await app.DisposeAsync(); } catch { }
    }

    // Fotos verkleinert ausliefern (Originale haben oft mehrere MB); Zwischenspeicher je Datei + Änderungszeit
    private static readonly Dictionary<(string, DateTime), byte[]> _photoCache = new();

    private static byte[]? PhotoPng(string path)
    {
        try
        {
            var key = (path, File.GetLastWriteTimeUtc(path));
            lock (_photoCache)
                if (_photoCache.TryGetValue(key, out var cached)) return cached;
            using var input = new MemoryStream(File.ReadAllBytes(path));
            using var bmp = Avalonia.Media.Imaging.Bitmap.DecodeToWidth(input, 360);
            using var output = new MemoryStream();
            bmp.Save(output);
            var bytes = output.ToArray();
            lock (_photoCache)
            {
                if (_photoCache.Count > 200) _photoCache.Clear();
                _photoCache[key] = bytes;
            }
            return bytes;
        }
        catch { return null; }
    }

    public record RateRequest(int Id, int Delta, string? Reason);

    private static readonly Lazy<string> PageHtml = new(() => System.Text.Encoding.UTF8.GetString(Resource("Tockpit.mobile.html")));

    private static byte[] Resource(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)!;
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>IPv4-Adressen im lokalen Netz; zuerst die von Netzwerken mit Gateway (WLAN/LAN).</summary>
    public static List<string> LocalIPv4s()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .Select(n => n.GetIPProperties())
                .SelectMany(p => p.UnicastAddresses
                    .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                    .Select(a => (Addr: a.Address.ToString(),
                                  HasGateway: p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))))
                .OrderByDescending(x => x.HasGateway)
                .Select(x => x.Addr)
                .Distinct()
                .ToList();
        }
        catch { return new(); }
    }

    public static string? LocalIPv4() => LocalIPv4s().FirstOrDefault();

    /// <summary>Bonjour-Name des Macs ("Name.local"), unter dem das iPhone ihn im selben Netz findet.</summary>
    public static string? BonjourName()
    {
        if (!OperatingSystem.IsMacOS()) return null;
        try
        {
            using var p = Process.Start(new ProcessStartInfo("/usr/sbin/scutil", "--get LocalHostName")
            { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
            var name = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit(2000);
            return string.IsNullOrEmpty(name) ? null : name + ".local";
        }
        catch { return null; }
    }

    /// <summary>Adresse der Handy-Seite (https, wenn aktiv).</summary>
    public static string UrlFor(string host) => HttpsActive
        ? $"https://{host}:{_options!.HttpsPort}/m/{Token}"
        : $"http://{host}:{Port}/m/{Token}";

    /// <summary>Download-Adresse des CA-Zertifikats (immer über http, damit das iPhone es vor dem Vertrauen laden kann).</summary>
    public static string CaUrlFor(string host) => $"http://{host}:{Port}/tockpit.mobileconfig";
}
