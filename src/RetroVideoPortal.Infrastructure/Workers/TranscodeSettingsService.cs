using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using RetroVideoPortal.Core;

namespace RetroVideoPortal.Infrastructure.Workers;

/// <summary>
/// Konvertierungseinstellungen in <c>transcode-settings.json</c> im Datenverzeichnis. Änderungen gelten ohne Neustart.
/// Reihenfolge: Deployment-Grenzen (Konfiguration/Umgebung) vor globaler Einstellung vor Standardwerten.
/// </summary>
public sealed class TranscodeSettingsService(IConfiguration config)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private readonly string _path = Path.Combine(config["DataDirectory"] ?? "data", "transcode-settings.json");
    private readonly object _gate = new();
    private TranscodeSettings? _cached;
    private DateTime _stamp = DateTime.MinValue;
    private long _checkedAt;

    private TranscodeSettings Defaults => new(Mode: WorkerModes.Parse(config["Workers:Mode"]));

    public TranscodeSettings Current
    {
        get
        {
            lock (_gate)
            {
                // Höchstens alle zwei Sekunden nach einer geänderten Datei sehen.
                if (_cached is not null && Environment.TickCount64 - _checkedAt < 2000) return _cached;
                _checkedAt = Environment.TickCount64;
                var stamp = File.Exists(_path) ? File.GetLastWriteTimeUtc(_path) : DateTime.MinValue;
                if (_cached is null || stamp != _stamp) { _cached = Read(); _stamp = stamp; }
                return _cached;
            }
        }
    }

    private TranscodeSettings Read()
    {
        try
        {
            if (File.Exists(_path) && JsonSerializer.Deserialize<TranscodeSettings>(File.ReadAllText(_path), Json) is { } stored
                && TranscodeProfiles.Validate(stored).Count == 0) return stored;
        }
        catch (Exception e) when (e is JsonException or IOException) { }
        // Eine unlesbare oder ungültige Datei darf die Konvertierung nicht blockieren.
        return Defaults;
    }

    /// <summary>Wirksamer Wert: ein Deployment-Limit (Umgebung) kann die globale Einstellung nur verkleinern.</summary>
    public int EffectiveJobTimeoutMinutes()
    {
        var limit = config.GetValue("Workers:JobTimeoutMinutes", int.MaxValue);
        return Math.Min(Current.JobTimeoutMinutes, limit < 5 ? int.MaxValue : limit);
    }

    /// <summary>Profil und Versionsnummer für einen neuen Auftrag.</summary>
    public (string Snapshot, int Version) Snapshot()
    {
        var current = Current;
        return (JsonSerializer.Serialize(TranscodeProfiles.Resolve(current)), current.Version);
    }

    /// <summary>Prüft, erhöht die Version und schreibt atomar. Liefert die Fehlerliste; leer heißt gespeichert.</summary>
    public IReadOnlyList<string> Save(Func<TranscodeSettings, TranscodeSettings> change)
    {
        lock (_gate)
        {
            var current = Current;
            var next = change(current) with { Version = current.Version + 1 };
            var errors = TranscodeProfiles.Validate(next);
            if (errors.Count > 0) return errors;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            var temporary = _path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(next, Json));
            File.Move(temporary, _path, overwrite: true);
            (_cached, _stamp, _checkedAt) = (next, File.GetLastWriteTimeUtc(_path), Environment.TickCount64);
            return [];
        }
    }
}

public sealed record TranscodeStatistics(
    int Queued, int Active, int Failed, int Completed, int CompletedLast24Hours, TimeSpan? OldestQueuedAge,
    IReadOnlyDictionary<string, TimeSpan> AverageRuntimeByType, int WorkersOnline, int WorkersTotal)
{
    public static readonly TimeSpan OnlineWithin = TimeSpan.FromSeconds(60);

    /// <summary>Nur aus vorhandenen Aufträgen berechnete Werte; ohne Daten bleibt ein Wert leer.</summary>
    public static TranscodeStatistics From(IReadOnlyCollection<TranscodeJob> jobs, IReadOnlyCollection<WorkerRecord> workers, DateTimeOffset now)
    {
        var queued = jobs.Where(j => j.State == TranscodeJobState.Queued).ToList();
        var done = jobs.Where(j => j.State == TranscodeJobState.Completed && j.StartedUtc is not null && j.CompletedUtc is not null).ToList();
        return new(queued.Count, jobs.Count(j => j.IsActive), jobs.Count(j => j.State == TranscodeJobState.Failed),
            jobs.Count(j => j.State == TranscodeJobState.Completed), done.Count(j => j.CompletedUtc > now.AddHours(-24)),
            queued.Count == 0 ? null : now - queued.Min(j => j.CreatedUtc),
            done.GroupBy(j => j.JobType).ToDictionary(g => g.Key, g => TimeSpan.FromSeconds(g.Average(j => (j.CompletedUtc!.Value - j.StartedUtc!.Value).TotalSeconds))),
            workers.Count(w => IsOnline(w, now)), workers.Count(w => !w.Revoked));
    }

    public static bool IsOnline(WorkerRecord w, DateTimeOffset now) =>
        w is { Revoked: false, Enabled: true } && w.LastHeartbeatUtc > now - OnlineWithin;
}

public static class TranscodeDiagnostics
{
    /// <summary>Konkrete Hinweise auf die häufigsten Gründe, warum nichts konvertiert wird.</summary>
    public static IReadOnlyList<string> Hints(bool apiEnabled, TranscodeSettings settings, IReadOnlyCollection<TranscodeJob> jobs,
        IReadOnlyCollection<WorkerRecord> workers, DateTimeOffset now)
    {
        var hints = new List<string>();
        if (!apiEnabled) { hints.Add("Die Worker-API ist ausgeschaltet (Workers:ApiEnabled). Es werden keine Aufträge angelegt."); return hints; }
        if (settings.Paused) hints.Add("Die Warteschlange ist angehalten: Es werden keine neuen Aufträge vergeben.");
        var online = workers.Where(w => TranscodeStatistics.IsOnline(w, now) && !w.Draining).ToList();
        var eligible = online.Where(w => WorkerModes.Allows(settings.Mode, w.IsLocal)).ToList();
        if (eligible.Count == 0)
            hints.Add(settings.Mode switch
            {
                WorkerMode.Local => "Kein lokaler Worker ist erreichbar (Betriebsart Lokal). Prüfen Sie den Container „transcoder“.",
                WorkerMode.RemoteOnly => "Kein externer Worker ist erreichbar (Betriebsart Nur extern).",
                _ => "Kein Worker ist erreichbar."
            });
        var waiting = jobs.Where(j => j.State == TranscodeJobState.Queued && now - j.CreatedUtc > TimeSpan.FromMinutes(10)).ToList();
        if (waiting.Count > 0 && eligible.Count > 0 && !settings.Paused) hints.Add($"{waiting.Count} Auftrag/Aufträge warten seit über 10 Minuten, obwohl ein Worker erreichbar ist.");
        var failed = jobs.Count(j => j.State == TranscodeJobState.Failed);
        if (failed > 0) hints.Add($"{failed} Auftrag/Aufträge sind fehlgeschlagen; siehe Job-Warteschlange.");
        if (hints.Count == 0) hints.Add("Keine Auffälligkeiten.");
        return hints;
    }
}
