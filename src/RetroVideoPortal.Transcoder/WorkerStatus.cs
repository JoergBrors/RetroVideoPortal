using System.Diagnostics;
using System.Text.Json;

namespace RetroVideoPortal.Transcoder;

public sealed record JobStatus(string JobId, string Type, string Phase, int Percent, string Detail, int RuntimeSeconds, int? RemainingSeconds, double? Speed);

/// <summary>Lokaler Zustand des Workers. Enthält keine Schlüssel, SAS oder Dateinamen und wird nur ins Worker-Verzeichnis geschrieben.</summary>
public sealed record WorkerSnapshot(string Name, string Portal, bool Connected, string Problem, bool Paused, string Encoders,
    int Completed, int Failed, string LastEvent, IReadOnlyList<JobStatus> Jobs, DateTimeOffset UpdatedUtc)
{
    public DateTimeOffset StartedUtc { get; init; }
    public double JobSeconds { get; init; }
    public double VideoSeconds { get; init; }
    public IReadOnlyList<string> Recent { get; init; } = [];
    public RetroVideoPortal.Core.WorkerMetrics? Metrics { get; init; }

    /// <summary>Zeilen für die Statistik im Tray und in "status"; nur gemessene Werte.</summary>
    public IReadOnlyList<string> Statistics(DateTimeOffset now)
    {
        var lines = new List<string> { $"Läuft seit {Format((int)(now - StartedUtc).TotalSeconds)}", $"Aufträge: {Completed} fertig, {Failed} fehlgeschlagen" };
        if (Completed + Failed > 0) lines.Add($"Arbeitszeit {Format((int)JobSeconds)}, im Mittel {Format((int)(JobSeconds / (Completed + Failed)))} je Auftrag");
        if (VideoSeconds > 0 && JobSeconds > 0) lines.Add($"Verarbeitet {Format((int)VideoSeconds)} Video, {VideoSeconds / JobSeconds:0.0}× Echtzeit über den ganzen Auftrag");
        if (Metrics is { } m)
        {
            lines.Add($"CPU {(m.CpuPercent is { } cpu ? $"{cpu:0} %" : "n/v")} ({m.Cores} Kerne)");
            if (m is { MemoryTotalMb: { } total, MemoryAvailableMb: { } free }) lines.Add($"RAM {(total - free) / 1024.0:0.0} von {total / 1024.0:0.0} GB belegt");
            if (m.DiskFreeGb is { } disk) lines.Add($"Platte frei {disk} GB, Cache {(m.CacheMb is { } cache ? $"{cache:0} MB" : "n/v")}");
        }
        return lines;
    }

    public string Headline => !Connected ? "Keine Verbindung zum Portal" : Problem.Length > 0 ? $"Problem: {Problem}"
        : Jobs.Count > 0 ? $"Konvertiert {Jobs.Count} Auftrag/Aufträge" : Paused ? "Angehalten" : "Bereit, wartet auf Aufträge";

    public static string Describe(JobStatus job)
    {
        var parts = new List<string> { $"{job.Type}: {TranscodePhase.Label(job.Phase)} {job.Percent} %" };
        if (job.Speed is { } speed) parts.Add($"{speed:0.0}× Echtzeit");
        parts.Add($"Laufzeit {Format(job.RuntimeSeconds)}");
        if (job.RemainingSeconds is { } rest) parts.Add($"geschätzt noch {Format(rest)}");
        return string.Join(" · ", parts);
    }

    private static string Format(int seconds) => seconds >= 3600 ? $"{seconds / 3600} h {seconds % 3600 / 60} min" : seconds >= 60 ? $"{seconds / 60} min {seconds % 60} s" : $"{seconds} s";
}

public static class TranscodePhase
{
    public static string Label(string phase) => RetroVideoPortal.Infrastructure.Workers.TranscodeStatusInfo.Label(phase);
}

/// <summary>Threadsicherer Sammelpunkt für Status und Ereignisse; Grundlage für Statusdatei, Tray und Benachrichtigungen.</summary>
public sealed class WorkerActivity
{
    private sealed class Running
    {
        public required string Type;
        public string Phase = "Downloading", Detail = "";
        public int Percent;
        public double? Duration;
        public readonly long Started = Stopwatch.GetTimestamp();
        public long? EncodingStarted;
    }

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Running> _jobs = [];
    private string _name = "", _portal = "", _problem = "", _encoders = "", _last = "";
    private bool _connected;
    private readonly DateTimeOffset _startedUtc = DateTimeOffset.UtcNow;
    private double _jobSeconds, _videoSeconds;
    private readonly List<string> _recent = [];
    private RetroVideoPortal.Core.WorkerMetrics? _sample;
    private int _completed, _failed;
    private volatile bool _paused;

    /// <summary>Titel und Text für eine Desktop-Benachrichtigung.</summary>
    public event Action<string, string>? Notify;

    public bool Paused { get => _paused; set => _paused = value; }

    public void Configure(string name, string portal) { lock (_gate) { _name = name; _portal = portal; } }
    public void Environment(string encoders, string? problem) { lock (_gate) { _encoders = encoders; _problem = problem ?? ""; } }

    public void Connection(bool connected)
    {
        bool changed;
        lock (_gate) { changed = _connected != connected; _connected = connected; }
        if (changed) Notify?.Invoke("retroVideoPortal Worker", connected ? "Mit dem Portal verbunden." : "Verbindung zum Portal verloren oder abgelehnt.");
    }

    public void Sampled(RetroVideoPortal.Core.WorkerMetrics? metrics) { lock (_gate) _sample = metrics; }

    public void JobStarted(string id, string type) { lock (_gate) _jobs[id] = new Running { Type = type }; }

    public void JobUpdate(string id, string phase, int percent, string detail, double? durationSeconds)
    {
        lock (_gate)
        {
            if (!_jobs.TryGetValue(id, out var job)) return;
            if (job.EncodingStarted is null && phase is "EncodingHls" or "CreatingPlayableMp4") job.EncodingStarted = Stopwatch.GetTimestamp();
            (job.Phase, job.Percent, job.Detail, job.Duration) = (phase, percent, detail, durationSeconds ?? job.Duration);
        }
    }

    public void JobFinished(string id, bool success, string message)
    {
        lock (_gate)
        {
            if (_jobs.Remove(id, out var job))
            {
                _jobSeconds += Stopwatch.GetElapsedTime(job.Started).TotalSeconds;
                if (success) _videoSeconds += job.Duration ?? 0;
            }
            _recent.Insert(0, $"{DateTime.Now:HH:mm} {(success ? "✓" : "✗")} {message}");
            if (_recent.Count > 5) _recent.RemoveAt(5);
            if (success) _completed++; else _failed++;
            _last = message;
        }
        Notify?.Invoke(success ? "Konvertierung fertig" : "Konvertierung fehlgeschlagen", message);
    }

    /// <summary>Geschwindigkeit und Restzeit aus gemessenem Fortschritt; ohne ausreichende Messung null.</summary>
    public static (double? Speed, int? Remaining) Estimate(int percent, double? durationSeconds, TimeSpan encoding)
    {
        if (percent < 5 || encoding < TimeSpan.FromSeconds(5)) return (null, null);
        double? speed = durationSeconds is > 0 and var d ? Math.Round(d * percent / 100 / encoding.TotalSeconds, 2) : null;
        return (speed, (int)(encoding.TotalSeconds * (100 - percent) / percent));
    }

    public WorkerSnapshot Snapshot()
    {
        lock (_gate)
        {
            var jobs = _jobs.Select(x =>
            {
                var encoding = x.Value.Phase is "EncodingHls" or "CreatingPlayableMp4" && x.Value.EncodingStarted is { } start;
                var (speed, rest) = encoding ? Estimate(x.Value.Percent, x.Value.Duration, Stopwatch.GetElapsedTime(x.Value.EncodingStarted!.Value)) : (null, null);
                return new JobStatus(x.Key, x.Value.Type, x.Value.Phase, x.Value.Percent, x.Value.Detail, (int)Stopwatch.GetElapsedTime(x.Value.Started).TotalSeconds, rest, speed);
            }).ToList();
            return new(_name, _portal, _connected, _problem, _paused, _encoders, _completed, _failed, _last, jobs, DateTimeOffset.UtcNow)
                { StartedUtc = _startedUtc, JobSeconds = _jobSeconds, VideoSeconds = _videoSeconds, Recent = [.. _recent], Metrics = _sample };
        }
    }

    public static string StatusPath => Path.Combine(WorkerConfig.Home, "status.json");

    /// <summary>Schreibt den Zustand alle zwei Sekunden atomar, bis abgebrochen wird.</summary>
    public async Task PublishAsync(string path, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await File.WriteAllTextAsync(path + ".tmp", JsonSerializer.Serialize(Snapshot()), ct);
                File.Move(path + ".tmp", path, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            try { await Task.Delay(TimeSpan.FromSeconds(2), ct); } catch (OperationCanceledException) { }
        }
    }

    public static WorkerSnapshot? Read(string path)
    {
        try { return JsonSerializer.Deserialize<WorkerSnapshot>(File.ReadAllText(path)); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }
}
