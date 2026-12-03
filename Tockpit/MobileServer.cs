using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using Avalonia.Threading;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Tockpit;

/// <summary>Was die Handy-Seite vom gerade offenen Sitzplan braucht (läuft im UI-Thread).</summary>
public interface IMobileSession
{
    object GetMobileState();
    object MobileRate(int studentId, int delta, string reason);
}

/// <summary>
/// Kleiner Webserver im lokalen Netz, über den das Handy im gerade offenen Sitzplan Mitarbeit vergibt.
/// Zugriff nur mit dem Zugangscode in der URL (http://&lt;Laptop&gt;:&lt;Port&gt;/m/&lt;Code&gt;).
/// Die Bewertungen laufen über dieselben Funktionen wie die Klicks im Sitzplan-Fenster.
/// </summary>
public static class MobileServer
{
    private static WebApplication? _app;
    public static int Port { get; private set; }
    public static string Token { get; private set; } = "";
    public static string? Error { get; private set; }
    public static bool IsRunning => _app != null;

    /// <summary>Der gerade offene Sitzplan (null = keiner offen).</summary>
    public static IMobileSession? Current { get; set; }

    public static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();

    public static async Task StartAsync(int port, string token)
    {
        await StopAsync();
        Port = port;
        Token = token;
        Error = null;
        try
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls($"http://*:{port}");   // IPv4 + IPv6 (".local" löst am iPhone oft zu IPv6 auf)
            var app = builder.Build();

            app.MapGet("/m/{token}", (string token) =>
                token != Token ? Results.NotFound() : Results.Content(PageHtml.Value, "text/html; charset=utf-8"));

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

            await app.StartAsync();
            _app = app;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            _app = null;
        }
    }

    public static async Task StopAsync()
    {
        var app = _app;
        _app = null;
        if (app == null) return;
        try { await app.StopAsync(); await app.DisposeAsync(); } catch { }
    }

    public record RateRequest(int Id, int Delta, string? Reason);

    private static readonly Lazy<string> PageHtml = new(() =>
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Tockpit.mobile.html")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    /// <summary>IPv4-Adresse im lokalen Netz (WLAN/LAN mit Gateway), sonst die erste aktive.</summary>
    public static string? LocalIPv4()
    {
        try
        {
            var candidates = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .Select(n => (Props: n.GetIPProperties(), Nic: n))
                .SelectMany(x => x.Props.UnicastAddresses
                    .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                    .Select(a => (Addr: a.Address.ToString(), HasGateway: x.Props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))))
                .ToList();
            return candidates.FirstOrDefault(c => c.HasGateway).Addr ?? candidates.FirstOrDefault().Addr;
        }
        catch { return null; }
    }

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

    public static string UrlFor(string host) => $"http://{host}:{Port}/m/{Token}";
}
