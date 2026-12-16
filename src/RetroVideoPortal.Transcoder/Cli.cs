using System.Diagnostics;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Workers;

namespace RetroVideoPortal.Transcoder;

/// <summary>Kommandozeile des Workers: rvp-worker register | run | doctor | benchmark | status | version | unregister.</summary>
public static class Cli
{
    private const string Usage = """
        rvp-worker <Befehl>
          setup [--portal … --worker-id …] [--remove]   Geführte Einrichtung im Benutzerkontext (Registrierung, ffmpeg, Tray, Autostart)
          register --portal <https-Adresse> --worker-id <ID> [--code <Code>] [--name <Name>] [--ffmpeg <Pfad>] [--ffprobe <Pfad>] [--work-dir <Pfad>]
                   Der Code kann auch über RVP_REGISTRATION_CODE oder die Eingabeaufforderung kommen (nicht im Shell-Verlauf).
          run [--notify]   Aufträge abholen und konvertieren; --notify meldet Ereignisse als Desktop-Benachrichtigung (Linux, macOS)
          status   Konfiguration und Erreichbarkeit des Portals
          doctor   Voraussetzungen prüfen (FFmpeg, Encoder, Portal, Speicher); bei fehlendem FFmpeg: rvp-worker tools install
          benchmark [--jobs 1,2,4] [--seconds 20] [--report]   Durchsatz mit synthetischen Daten messen
          tools install   ffmpeg/ffprobe (BtbN-Build, GPL, mit libx264) in das Worker-Verzeichnis laden, SHA-256 geprüft; ändert nichts am System
          unregister   Beim Portal abmelden und lokale Daten löschen
          version
        """;

    public static async Task<int> RunAsync(string[] args)
    {
        var options = Parse(args[1..]);
        var configPath = Path.Combine(Environment.GetEnvironmentVariable("RVP_WORKER_HOME") ?? WorkerConfig.Home, "worker.json");
        try
        {
            switch (args[0])
            {
                case "version": Console.WriteLine($"rvp-worker {Version()} ({System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier})"); return 0;
                case "setup": return await Setup.RunAsync(options, configPath, RegisterAsync);
                case "register": return await RegisterAsync(options, configPath);
                case "run": return await RunWorkerAsync(configPath, options.ContainsKey("notify"));
                case "status": return await StatusAsync(configPath);
                case "doctor": return await DoctorAsync(configPath);
                case "benchmark": return await BenchmarkAsync(options, configPath);
                case "tools": return await ToolsInstaller.RunAsync(args.Skip(1).FirstOrDefault());
                case "unregister": return await UnregisterAsync(configPath);
                default: Console.WriteLine(Usage); return args[0] is "help" or "--help" ? 0 : 2;
            }
        }
        catch (Exception e) when (e is HttpRequestException or InvalidOperationException or IOException or JsonException)
        {
            Console.Error.WriteLine($"Fehler: {e.Message}");
            return 1;
        }
    }

    public static string Version() => Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "0";

    private static Dictionary<string, string> Parse(string[] args)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
            if (args[i].StartsWith("--", StringComparison.Ordinal))
                values[args[i][2..]] = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[++i] : "true";
        return values;
    }

    /// <summary>Das Portal muss über HTTPS erreichbar sein; Klartext nur zu Testzwecken auf dem eigenen Rechner.</summary>
    public static bool IsAcceptablePortal(Uri uri, bool allowInsecureLocalhost) =>
        uri.Scheme == Uri.UriSchemeHttps || (allowInsecureLocalhost && uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback);

    private static void UseTools(WorkerConfig config)
    {
        if (config.FfmpegPath is { Length: > 0 } ffmpeg) Tools.Ffmpeg = ffmpeg;
        if (config.FfprobePath is { Length: > 0 } ffprobe) Tools.Ffprobe = ffprobe;
    }

    private static async Task<int> RegisterAsync(Dictionary<string, string> options, string configPath)
    {
        if (!options.TryGetValue("portal", out var portal) || !options.TryGetValue("worker-id", out var workerId)) { Console.Error.WriteLine(Usage); return 2; }
        if (!Uri.TryCreate(portal, UriKind.Absolute, out var uri) || !IsAcceptablePortal(uri, options.ContainsKey("allow-insecure-localhost")))
        { Console.Error.WriteLine("Die Portal-Adresse muss mit https:// beginnen (http nur mit --allow-insecure-localhost und nur für localhost)."); return 2; }
        var code = options.GetValueOrDefault("code") ?? Environment.GetEnvironmentVariable("RVP_REGISTRATION_CODE");
        if (string.IsNullOrWhiteSpace(code))
        {
            Console.Write("Registrierungscode: ");
            code = Console.ReadLine();
        }
        using var http = new HttpClient { BaseAddress = new Uri(uri.GetLeftPart(UriPartial.Authority) + "/"), Timeout = TimeSpan.FromSeconds(30) };
        using var response = await http.PostAsJsonAsync("api/workers/v1/register", new { workerId, code = code?.Trim() });
        if (!response.IsSuccessStatusCode)
        { Console.Error.WriteLine($"Registrierung abgelehnt (HTTP {(int)response.StatusCode}). Der Code ist einmalig und läuft nach 30 Minuten ab."); return 1; }
        var identity = (await response.Content.ReadFromJsonAsync<WorkerIdentity>())!;
        var config = new WorkerConfig(http.BaseAddress.ToString(), identity.WorkerId, options.GetValueOrDefault("name") ?? Environment.MachineName,
            options.GetValueOrDefault("ffmpeg"), options.GetValueOrDefault("ffprobe"), options.GetValueOrDefault("work-dir"));
        var secrets = SecretStores.Create(WorkerConfig.Home);
        secrets.Set(identity.WorkerId, identity.Secret);
        config.Write(configPath);
        Console.WriteLine($"Registriert als {identity.WorkerId}. Schlüsselspeicher: {secrets.Name}. Konfiguration: {configPath}");
        Console.WriteLine("Der Schlüssel wird nicht angezeigt. Starten mit: rvp-worker run");
        return 0;
    }

    private static (WorkerConfig Config, IIdentityStore Identity)? Load(string configPath)
    {
        if (WorkerConfig.Read(configPath) is not { } config) { Console.Error.WriteLine("Nicht registriert. Zuerst: rvp-worker register"); return null; }
        UseTools(config);
        return (config, new ExternalIdentityStore(configPath, SecretStores.Create(WorkerConfig.Home)));
    }

    public static IIdentityStore Identities(WorkerConfig config) =>
        new ExternalIdentityStore(Path.Combine(WorkerConfig.Home, "worker.json"), SecretStores.Create(WorkerConfig.Home));

    private static HttpClient Authenticated(WorkerConfig config, WorkerIdentity identity)
    {
        var http = new HttpClient { BaseAddress = new Uri(config.PortalUrl), Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.Add("X-Worker-Id", identity.WorkerId);
        http.DefaultRequestHeaders.Add("X-Worker-Key", identity.Secret);
        return http;
    }

    private static async Task<int> RunWorkerAsync(string configPath, bool notify)
    {
        using var instance = InstanceLock.TryAcquire();
        if (instance is null) { Console.Error.WriteLine("Es läuft bereits ein Worker dieses Benutzers (Tray oder Dienst)."); return 1; }
        var activity = new WorkerActivity();
        if (notify) activity.Notify += Notifications.Show;
        if (Load(configPath) is not var (config, identities)) return 1;
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
        using var term = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM, c => { c.Cancel = true; stop.Cancel(); });
        Console.WriteLine($"Worker {config.Name} ({config.WorkerId}) → {config.PortalUrl}");
        await WorkerRunner.RunAsync(config, activity, stop.Token);
        return 0;
    }

    private static async Task<int> StatusAsync(string configPath)
    {
        if (Load(configPath) is not var (config, identities)) return 1;
        Console.WriteLine($"Version        {BuildInfo.Version}\nSHA-256        {BuildInfo.Sha256}\nPortal         {config.PortalUrl}\nWorker         {config.Name} ({config.WorkerId})\nKonfiguration  {configPath}");
        if (WorkerActivity.Read(WorkerActivity.StatusPath) is { } live && live.UpdatedUtc > DateTimeOffset.UtcNow.AddSeconds(-10))
        {
            Console.WriteLine($"Läuft          {live.Headline}; fertig {live.Completed}, fehlgeschlagen {live.Failed}");
            foreach (var line in live.Statistics(DateTimeOffset.UtcNow)) Console.WriteLine($"  {line}");
            foreach (var job in live.Jobs) Console.WriteLine($"  {WorkerSnapshot.Describe(job)}\n    {job.Detail}");
        }
        else Console.WriteLine("Läuft          nein");
        var identity = identities.Load();
        Console.WriteLine($"Schlüssel      {(identity is null ? "fehlt im Schlüsselspeicher" : "vorhanden (wird nicht angezeigt)")}");
        if (identity is null) return 1;
        using var http = Authenticated(config, identity);
        try
        {
            using var response = await http.GetAsync("api/workers/v1/configuration");
            if (!response.IsSuccessStatusCode) { Console.WriteLine($"Portal         HTTP {(int)response.StatusCode} – Schlüssel evtl. widerrufen"); return 1; }
            var portal = await response.Content.ReadFromJsonAsync<JsonElement>();
            Console.WriteLine($"Portal         erreichbar, Betriebsart {portal.GetProperty("mode").GetString()}, {(portal.GetProperty("paused").GetBoolean() ? "angehalten" : "aktiv")}");
        }
        catch (HttpRequestException e) { Console.WriteLine($"Portal         nicht erreichbar ({e.Message})"); return 1; }
        return 0;
    }

    internal static async Task<int> DoctorAsync(string configPath, TextWriter? writer = null)
    {
        var output = writer ?? Console.Out;
        var problems = 0;
        void Check(string name, bool ok, string detail) { output.WriteLine($"{(ok ? "OK    " : "FEHLER")} {name}: {detail}"); if (!ok) problems++; }
        var config = WorkerConfig.Read(configPath);
        if (config is not null) UseTools(config);
        foreach (var (name, path) in new[] { ("ffmpeg", Tools.Ffmpeg), ("ffprobe", Tools.Ffprobe) })
            try
            {
                var info = new ProcessStartInfo(path, "-version") { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                using var process = Process.Start(info)!;
                var first = (await process.StandardOutput.ReadLineAsync()) ?? "";
                await process.WaitForExitAsync();
                Check(name, process.ExitCode == 0, first);
            }
            catch (System.ComponentModel.Win32Exception) { Check(name, false, $"nicht gefunden ({path}); Pfad mit --ffmpeg/--ffprobe oder FFMPEG_PATH/FFPROBE_PATH setzen"); }
        if (problems == 0)
        {
            var working = await Conversion.DetectEncodersAsync(Environment.GetEnvironmentVariable("WORKER_VAAPI_DEVICE") ?? "/dev/dri/renderD128", CancellationToken.None);
            Check("Encoder (echter Probelauf)", working.Count > 0, string.Join(", ", working) + (working.Count == 1 ? " – keine Hardware-Beschleunigung nutzbar" : ""));
        }
        var work = config?.WorkDirectory ?? Path.Combine(WorkerConfig.Home, "work");
        try { Directory.CreateDirectory(work); var free = new DriveInfo(Path.GetFullPath(work)).AvailableFreeSpace / (1024 * 1024 * 1024); Check("Arbeitsverzeichnis", free >= 5, $"{work}, {free} GB frei"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Check("Arbeitsverzeichnis", false, e.Message); }
        if (config is null) Check("Registrierung", false, "nicht registriert (rvp-worker register)");
        else
        {
            Check("Portal-Adresse", IsAcceptablePortal(new Uri(config.PortalUrl), true), config.PortalUrl);
            var identity = new ExternalIdentityStore(configPath, SecretStores.Create(WorkerConfig.Home)).Load();
            Check("Schlüssel", identity is not null, identity is null ? "fehlt im Schlüsselspeicher" : "vorhanden");
            if (identity is not null)
                try
                {
                    using var http = Authenticated(config, identity);
                    using var response = await http.GetAsync("api/workers/v1/configuration");
                    Check("Portal", response.IsSuccessStatusCode, $"HTTP {(int)response.StatusCode}");
                }
                catch (HttpRequestException e) { Check("Portal", false, e.Message); }
        }
        output.WriteLine(problems == 0 ? "\nAlles in Ordnung." : $"\n{problems} Problem(e) gefunden.");
        return problems == 0 ? 0 : 1;
    }

    private static async Task<int> BenchmarkAsync(Dictionary<string, string> options, string configPath)
    {
        var config = WorkerConfig.Read(configPath);
        if (config is not null) UseTools(config);
        var levels = (options.GetValueOrDefault("jobs") ?? "1,2,4").Split(',').Select(x => int.TryParse(x, out var n) ? Math.Clamp(n, 1, 16) : 1).Distinct().ToArray();
        var seconds = int.TryParse(options.GetValueOrDefault("seconds"), out var s) ? Math.Clamp(s, 5, 120) : 20;
        var results = await Benchmark.RunAsync(levels, seconds, Console.Out, CancellationToken.None);
        if (options.ContainsKey("report") && config is not null && new ExternalIdentityStore(configPath, SecretStores.Create(WorkerConfig.Home)).Load() is { } identity && results.Count > 0)
        {
            using var http = Authenticated(config, identity);
            using var response = await http.PostAsJsonAsync("api/workers/v1/benchmark", new { score = Math.Round(results.Max(r => r.Throughput), 2) });
            Console.WriteLine(response.IsSuccessStatusCode ? "Bestwert an das Portal gemeldet." : $"Meldung abgelehnt (HTTP {(int)response.StatusCode}).");
        }
        return results.Count > 0 ? 0 : 1;
    }

    private static async Task<int> UnregisterAsync(string configPath)
    {
        if (Load(configPath) is not var (config, identities)) return 1;
        if (identities.Load() is { } identity)
            try
            {
                using var http = Authenticated(config, identity);
                using var response = await http.PostAsync("api/workers/v1/unregister", null);
                Console.WriteLine(response.IsSuccessStatusCode ? "Beim Portal abgemeldet; der Schlüssel ist ungültig." : $"Portal lehnte die Abmeldung ab (HTTP {(int)response.StatusCode}); lokal wird trotzdem gelöscht.");
            }
            catch (HttpRequestException e) { Console.WriteLine($"Portal nicht erreichbar ({e.Message}); lokal wird trotzdem gelöscht. Den Worker im Portal bitte widerrufen."); }
        identities.Delete();
        File.Delete(configPath);
        Console.WriteLine("Lokale Konfiguration und Schlüssel gelöscht.");
        return 0;
    }
}
