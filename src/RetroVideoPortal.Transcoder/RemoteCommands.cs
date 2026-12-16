using RetroVideoPortal.Core;

namespace RetroVideoPortal.Transcoder;

/// <summary>
/// Führt ausschließlich die in <see cref="WorkerCommandKind"/> festgelegten Befehle aus, jeden als eigene Methode des Workers.
/// Unbekannte Werte werden abgelehnt; es wird nie eine Shell gestartet. Mit WORKER_REMOTE_COMMANDS=off ist die Funktion abgeschaltet.
/// </summary>
public sealed class RemoteCommands(IRemoteTarget target)
{
    public static bool Enabled => !string.Equals(Environment.GetEnvironmentVariable("WORKER_REMOTE_COMMANDS"), "off", StringComparison.OrdinalIgnoreCase);

    public async Task<string> RunAsync(WorkerCommandKind kind, int maxJobs, int seconds, CancellationToken ct)
    {
        if (!Enabled) return "Befehle aus dem Portal sind auf diesem Worker abgeschaltet (WORKER_REMOTE_COMMANDS=off).";
        var output = new StringWriter();
        switch (kind)
        {
            case WorkerCommandKind.Doctor: await target.DoctorAsync(output); break;
            case WorkerCommandKind.Status: target.WriteStatus(output); break;
            case WorkerCommandKind.Benchmark:
                await target.BenchmarkAsync(maxJobs >= 4 ? [1, 2, 4] : maxJobs >= 2 ? [1, 2] : [1], Math.Clamp(seconds, 5, 30), output, ct);
                break;
            case WorkerCommandKind.DetectEncoders: await target.DetectEncodersAsync(output, ct); break;
            case WorkerCommandKind.ClearCache: target.ClearCache(output); break;
            case WorkerCommandKind.Pause: target.SetPaused(true); output.WriteLine("Angehalten: keine neuen Aufträge."); break;
            case WorkerCommandKind.Resume: target.SetPaused(false); output.WriteLine("Fortgesetzt."); break;
            default: output.WriteLine("Unbekannter Befehl; nichts ausgeführt."); break;
        }
        return WorkerCommand.Clean(output.ToString().Replace("\r", ""));
    }
}

public interface IRemoteTarget
{
    Task DoctorAsync(TextWriter output);
    void WriteStatus(TextWriter output);
    Task BenchmarkAsync(int[] levels, int seconds, TextWriter output, CancellationToken ct);
    Task DetectEncodersAsync(TextWriter output, CancellationToken ct);
    void ClearCache(TextWriter output);
    void SetPaused(bool paused);
}
