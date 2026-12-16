namespace RetroVideoPortal.Core;

public enum TranscodeJobState { Queued, Assigned, Running, Completed, Failed, Cancelled }

/// <summary>Ein Konvertierungsauftrag für genau eine unveränderliche Videoversion.</summary>
public sealed record TranscodeJob(
    string JobId, string VideoVersionId, string OwnerId, string SourceBlob, string SourceETag, string StorageIdentity,
    DateTimeOffset CreatedUtc, int Priority = 0, TranscodeJobState State = TranscodeJobState.Queued,
    string AssignedWorkerId = "", int Attempt = 0, DateTimeOffset? LeaseExpiresUtc = null, long FencingToken = 0,
    string ConfigurationSnapshot = "", int Progress = 0, string Stage = "",
    DateTimeOffset? StartedUtc = null, DateTimeOffset? CompletedUtc = null, string LastError = "", string OutputGeneration = "",
    string JobType = "hls", int ConfigurationVersion = 0, string PinnedWorkerId = "", string Detail = "", string Phase = "")
{
    public bool IsActive => State is TranscodeJobState.Assigned or TranscodeJobState.Running;
    public bool IsClaimable(DateTimeOffset now) =>
        State == TranscodeJobState.Queued || (IsActive && LeaseExpiresUtc <= now);
}

/// <summary>
/// Zustandsübergänge ohne Seiteneffekte. Jede Übernahme erhöht den Fencing Token; Meldungen mit altem
/// Token oder abgelaufener Lease werden abgelehnt, damit ein abgehängter Worker nichts veröffentlicht.
/// </summary>
public static class TranscodeJobTransitions
{
    public static TranscodeJob? Claim(TranscodeJob job, string workerId, DateTimeOffset now, TimeSpan lease, int maxAttempts)
    {
        if (!job.IsClaimable(now)) return null;
        if (job.Attempt >= maxAttempts)
            return job with { State = TranscodeJobState.Failed, AssignedWorkerId = "", LeaseExpiresUtc = null, CompletedUtc = now, LastError = "MaxAttemptsExceeded" };
        var token = job.FencingToken + 1;
        return job with
        {
            State = TranscodeJobState.Assigned, AssignedWorkerId = workerId, Attempt = job.Attempt + 1, FencingToken = token,
            LeaseExpiresUtc = now + lease, Progress = 0, Stage = "", Phase = "", Detail = "", StartedUtc = now, LastError = "",
            OutputGeneration = $"{job.JobId}-{token}"
        };
    }

    public static bool Holds(TranscodeJob job, string workerId, long fencingToken, DateTimeOffset now) =>
        job.IsActive && job.AssignedWorkerId == workerId && job.FencingToken == fencingToken && job.LeaseExpiresUtc > now;

    /// <summary>Abbruch durch einen Administrator. Der Worker erfährt es beim nächsten Fortschrittsaufruf (409).</summary>
    public static TranscodeJob? Cancel(TranscodeJob job, DateTimeOffset now) =>
        job.State is TranscodeJobState.Completed or TranscodeJobState.Cancelled ? null
        : job with { State = TranscodeJobState.Cancelled, AssignedWorkerId = "", LeaseExpiresUtc = null, CompletedUtc = now, LastError = "Cancelled" };

    /// <summary>Gescheiterte oder abgebrochene Aufträge starten von vorn; der Fencing Token läuft weiter.</summary>
    public static TranscodeJob? Retry(TranscodeJob job) =>
        job.State is not (TranscodeJobState.Failed or TranscodeJobState.Cancelled) ? null
        : job with { State = TranscodeJobState.Queued, Attempt = 0, Progress = 0, Stage = "", CompletedUtc = null, LastError = "" };

    public static TranscodeJob? Start(TranscodeJob job, string workerId, long token, DateTimeOffset now, TimeSpan lease) =>
        !Holds(job, workerId, token, now) ? null : job with { State = TranscodeJobState.Running, LeaseExpiresUtc = now + lease };

    /// <summary>Verlängert nur die Lease; Stufe und Fortschritt bleiben unverändert.</summary>
    public static TranscodeJob? Renew(TranscodeJob job, string workerId, long token, DateTimeOffset now, TimeSpan lease) =>
        !Holds(job, workerId, token, now) ? null : job with { LeaseExpiresUtc = now + lease };

    public static TranscodeJob? Report(TranscodeJob job, string workerId, long token, DateTimeOffset now, TimeSpan lease, string stage, int progress, string phase = "", string detail = "") =>
        !Holds(job, workerId, token, now) ? null : job with
        {
            State = TranscodeJobState.Running, Stage = stage.Length > 50 ? stage[..50] : stage, Progress = Math.Clamp(progress, 0, 99), LeaseExpiresUtc = now + lease,
            Phase = Clip(phase, 40), Detail = Clip(detail, 200)
        };

    private static string Clip(string value, int max) => new string(value.Where(c => !char.IsControl(c)).Take(max).ToArray());

    public static TranscodeJob? Complete(TranscodeJob job, string workerId, long token, DateTimeOffset now) =>
        !Holds(job, workerId, token, now) ? null : job with
        {
            State = TranscodeJobState.Completed, Progress = 100, LeaseExpiresUtc = null, CompletedUtc = now
        };

    public static TranscodeJob? Fail(TranscodeJob job, string workerId, long token, DateTimeOffset now, string error, bool retry, int maxAttempts)
    {
        if (!Holds(job, workerId, token, now)) return null;
        var again = retry && job.Attempt < maxAttempts;
        return job with
        {
            State = again ? TranscodeJobState.Queued : TranscodeJobState.Failed, AssignedWorkerId = "", LeaseExpiresUtc = null,
            CompletedUtc = again ? null : now, LastError = error.Length > 200 ? error[..200] : error
        };
    }
}

/// <summary>Maschinenidentität eines Workers. Gespeichert werden nur Hashes von Code und Schlüssel.</summary>
public sealed record WorkerRecord(
    string WorkerId, string Name, DateTimeOffset CreatedUtc, string RegistrationCodeHash = "", DateTimeOffset? RegistrationExpiresUtc = null,
    string SecretHash = "", bool Enabled = true, bool Draining = false, bool Revoked = false,
    string Platform = "", string Version = "", string Encoders = "", DateTimeOffset? LastHeartbeatUtc = null, bool IsLocal = false, double BenchmarkScore = 0, WorkerMetrics? Metrics = null, WorkerCommand? Command = null);

/// <summary>Vom Worker gemessene Betriebswerte; null heißt „auf dieser Plattform nicht messbar“, nie „0“.</summary>
public sealed record WorkerMetrics(int Cores, double? CpuPercent, long? MemoryTotalMb, long? MemoryAvailableMb, long? DiskFreeGb, int ActiveJobs, int MaxJobs, long UptimeSeconds, double? CacheMb, DateTimeOffset? SampledUtc = null, string? Problem = null)
{
    /// <summary>Begrenzt auf plausible Werte, damit ein fehlerhafter Worker die Anzeige nicht verfälscht.</summary>
    public WorkerMetrics Sanitize(DateTimeOffset now) => new(Math.Clamp(Cores, 0, 4096), Pct(CpuPercent), Pos(MemoryTotalMb), Pos(MemoryAvailableMb), Pos(DiskFreeGb),
        Math.Clamp(ActiveJobs, 0, 1000), Math.Clamp(MaxJobs, 0, 1000), Math.Max(0, UptimeSeconds), CacheMb is { } c and >= 0 ? c : null, now,
        Problem is { Length: > 0 } p ? new string(p.Where(ch => !char.IsControl(ch)).Take(100).ToArray()) : null);
    private static double? Pct(double? v) => v is { } x && !double.IsNaN(x) ? Math.Clamp(x, 0, 100) : null;
    private static long? Pos(long? v) => v is >= 0 ? v : null;
}

/// <summary>Wer innerhalb der erlaubten Worker einen wartenden Auftrag übernehmen darf.</summary>
public enum SchedulingStrategy { Balanced, LocalOnly, RemoteOnly, HardwareFirst, Fastest, Manual }

/// <summary>Reine Entscheidung, ob ein Worker einen Auftrag jetzt übernehmen darf. Bei Abfrage-Verfahren fragt jeder Worker selbst.</summary>
public static class Scheduling
{
    /// <summary>So lange hat der bevorzugte Worker Vorrang, bevor ein anderer einspringt.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(60);

    public static bool HasHardware(WorkerRecord worker) =>
        worker.Encoders.Split(',', StringSplitOptions.RemoveEmptyEntries).Any(e => e.Trim() is not ("libx264" or ""));

    public static bool MayClaim(SchedulingStrategy strategy, WorkerRecord claimant, IReadOnlyCollection<WorkerRecord> online, TranscodeJob job, DateTimeOffset now)
    {
        var others = online.Where(w => w.WorkerId != claimant.WorkerId).ToList();
        // Ein festgelegter Worker hat Vorrang, solange er erreichbar ist.
        if (job.PinnedWorkerId.Length > 0 && (job.PinnedWorkerId == claimant.WorkerId || others.All(w => w.WorkerId != job.PinnedWorkerId)))
            return strategy != SchedulingStrategy.Manual || job.PinnedWorkerId == claimant.WorkerId;
        if (job.PinnedWorkerId.Length > 0) return false;
        var waited = now - job.CreatedUtc;
        return strategy switch
        {
            SchedulingStrategy.LocalOnly => claimant.IsLocal,
            SchedulingStrategy.RemoteOnly => !claimant.IsLocal,
            SchedulingStrategy.Manual => false,
            SchedulingStrategy.HardwareFirst => HasHardware(claimant) || !others.Any(HasHardware) || waited > Grace,
            SchedulingStrategy.Fastest => claimant.BenchmarkScore >= others.Select(w => w.BenchmarkScore).DefaultIfEmpty(0).Max() || waited > Grace,
            _ => true
        };
    }
}

/// <summary>Betriebsart: Welche Worker dürfen Jobs übernehmen. Unbekannte Werte gelten als Local.</summary>
public enum WorkerMode { Local, Hybrid, RemoteOnly }

public static class WorkerModes
{
    public static WorkerMode Parse(string? value) =>
        Enum.TryParse<WorkerMode>(value, true, out var mode) && Enum.IsDefined(mode) ? mode : WorkerMode.Local;

    public static bool Allows(WorkerMode mode, bool isLocal) => mode switch
    {
        WorkerMode.Hybrid => true,
        WorkerMode.RemoteOnly => !isLocal,
        _ => isLocal
    };
}

public sealed record HlsRendition(int Height, int VideoKbps, int AudioKbps);

/// <summary>Beim Anlegen in den Job kopiert; spätere Änderungen wirken nur auf neue Jobs.</summary>
public sealed record HlsProfile(string Name, string Preset, int SegmentSeconds, IReadOnlyList<HlsRendition> Renditions)
{
    /// <summary>Entspricht dem bisherigen Konverter.</summary>
    public static HlsProfile Legacy { get; } = new("Legacy", "veryfast", 4,
        [new(1080, 5000, 128), new(720, 2800, 128), new(480, 1400, 128), new(360, 800, 128), new(240, 350, 64)]);
}
