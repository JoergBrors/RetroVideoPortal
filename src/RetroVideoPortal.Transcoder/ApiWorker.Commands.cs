using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Workers;

namespace RetroVideoPortal.Transcoder;

public sealed partial class ApiWorker : IRemoteTarget
{
    private sealed record CommandRequest(string Id, string Kind, int MaxJobs, int Seconds);
    private sealed record HeartbeatReply(CommandRequest? Command);
    private static readonly JsonSerializerOptions PortalJson = new(JsonSerializerDefaults.Web);
    private int _commandRunning;

    private void StartCommand(HeartbeatReply? reply, CancellationToken ct)
    {
        if (reply?.Command is not { } command || command.Id.Length != 32 || !command.Id.All(Uri.IsHexDigit)) return;
        if (Interlocked.Exchange(ref _commandRunning, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                // Nur exakte Namen aus der festen Liste; Zahlen oder Sonstiges werden nicht als Befehl gedeutet.
                var known = Enum.GetNames<WorkerCommandKind>().Contains(command.Kind, StringComparer.Ordinal);
                var output = known ? await new RemoteCommands(this).RunAsync(Enum.Parse<WorkerCommandKind>(command.Kind), command.MaxJobs, command.Seconds, ct)
                    : "Unbekannter Befehl; nichts ausgeführt.";
                using var _ = await SendAsync($"commands/{command.Id}/output", new { output, done = true }, ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                Console.Error.WriteLine($"Worker.CommandFailed {e.GetType().Name}");
                try { using var _ = await SendAsync($"commands/{command.Id}/output", new { output = $"Fehler: {e.GetType().Name}", done = true }, ct); }
                catch (HttpRequestException) { }
            }
            finally { Interlocked.Exchange(ref _commandRunning, 0); }
        }, ct);
    }

    // Prüft den laufenden Worker selbst (Verzeichnis, Identität, Portal), nicht die Konfigurationsdatei eines externen Agents;
    // so gilt dieselbe Prüfung für den Docker-Worker, den Dienst und das Tray.
    async Task IRemoteTarget.DoctorAsync(TextWriter output)
    {
        var problems = 0;
        void Check(string name, bool ok, string text) { output.WriteLine($"{(ok ? "OK    " : "FEHLER")} {name}: {text}"); if (!ok) problems++; }
        output.WriteLine($"rvp-worker {BuildInfo.Version}");
        foreach (var (name, path) in new[] { ("ffmpeg", Tools.Ffmpeg), ("ffprobe", Tools.Ffprobe) })
            try
            {
                var start = new ProcessStartInfo(path, "-version") { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                using var process = Process.Start(start)!;
                var first = await process.StandardOutput.ReadLineAsync() ?? "";
                await process.WaitForExitAsync();
                Check(name, process.ExitCode == 0, first);
            }
            catch (System.ComponentModel.Win32Exception) { Check(name, false, "nicht gefunden (rvp-worker tools install oder FFMPEG_PATH/FFPROBE_PATH)"); }
        if (problems == 0)
        {
            var working = await Conversion.DetectEncodersAsync(_vaapiDevice, CancellationToken.None);
            Check("Encoder (echter Probelauf)", working.Count > 0, string.Join(", ", working) + (working.Count == 1 ? " – keine Hardware-Beschleunigung nutzbar" : ""));
        }
        try
        {
            var free = FreeBytes();
            var probe = Path.Combine(workDirectory, "doctor.tmp");
            await File.WriteAllTextAsync(probe, "");
            File.Delete(probe);
            Check("Arbeitsverzeichnis", free >= _minFreeBytes, $"{workDirectory}, {free / (1024 * 1024 * 1024)} GB frei, beschreibbar");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Check("Arbeitsverzeichnis", false, e.Message); }
        Check("Registrierung", _identity is not null, _identity is not null ? "angemeldet" : "nicht angemeldet");
        using var response = await SendAsync("configuration", null, CancellationToken.None);
        Check("Portal", response?.IsSuccessStatusCode == true, $"{portal} – HTTP {(response is null ? "–" : ((int)response.StatusCode).ToString())}");
        output.WriteLine(problems == 0 ? "\nAlles in Ordnung." : $"\n{problems} Problem(e) gefunden.");
    }

    void IRemoteTarget.WriteStatus(TextWriter output)
    {
        var state = Activity.Snapshot();
        output.WriteLine($"{state.Headline}\nFertig {state.Completed}, fehlgeschlagen {state.Failed}\nEncoder {state.Encoders}\nZuletzt: {state.LastEvent}");
        foreach (var job in state.Jobs) output.WriteLine($"{WorkerSnapshot.Describe(job)}\n  {job.Detail}");
    }

    async Task IRemoteTarget.BenchmarkAsync(int[] levels, int seconds, TextWriter output, CancellationToken ct)
    {
        if (Volatile.Read(ref _active) > 0) { output.WriteLine("Nicht gestartet: Es läuft gerade ein Auftrag."); return; }
        var paused = Activity.Paused;
        Activity.Paused = true;   // während der Messung keine neuen Aufträge
        try
        {
            var results = await Benchmark.RunAsync(levels, seconds, output, ct);
            if (results.Count == 0) return;
            using var response = await SendAsync("benchmark", new { score = Math.Round(results.Max(r => r.Throughput), 2) }, ct);
            output.WriteLine(response?.IsSuccessStatusCode == true ? "Bestwert an das Portal gemeldet." : "Bestwert wurde nicht angenommen.");
        }
        finally { Activity.Paused = paused; }
    }

    async Task IRemoteTarget.DetectEncodersAsync(TextWriter output, CancellationToken ct)
    {
        _working = await Conversion.DetectEncodersAsync(_vaapiDevice, ct);
        Activity.Environment(string.Join(',', _working), _problem);
        output.WriteLine($"Nutzbar (echter Probelauf): {string.Join(", ", _working)}\nGewählt: {Encoders.Choose(_requestedEncoder, _working)}");
    }

    void IRemoteTarget.ClearCache(TextWriter output)
    {
        if (Volatile.Read(ref _active) > 0) { output.WriteLine("Nicht geleert: Es läuft gerade ein Auftrag."); return; }
        var removed = 0;
        foreach (var file in Directory.EnumerateFiles(Path.Combine(workDirectory, "cache")))
            try { File.Delete(file); removed++; }
            catch (IOException) { }
        output.WriteLine($"{removed} Datei(en) aus dem Quell-Cache entfernt.");
    }

    void IRemoteTarget.SetPaused(bool paused) => Activity.Paused = paused;
}
