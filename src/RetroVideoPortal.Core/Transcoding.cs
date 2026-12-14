namespace RetroVideoPortal.Core;

public enum TranscodeJobState { Queued, Assigned, Running, Completed, Failed, Cancelled }

/// <summary>Ein Konvertierungsauftrag für genau eine unveränderliche Videoversion.</summary>
public sealed record TranscodeJob(
    string JobId, string VideoVersionId, string OwnerId, string SourceBlob, string SourceETag, string StorageIdentity,
    DateTimeOffset CreatedUtc, int Priority = 0, TranscodeJobState State = TranscodeJobState.Queued,
    string AssignedWorkerId = "", int Attempt = 0, DateTimeOffset? LeaseExpiresUtc = null, long FencingToken = 0,
    string ConfigurationSnapshot = "", int Progress = 0, string Stage = "",
    DateTimeOffset? StartedUtc = null, DateTimeOffset? CompletedUtc = null, string LastError = "", string OutputGeneration = "")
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
            LeaseExpiresUtc = now + lease, Progress = 0, Stage = "", StartedUtc = now, LastError = "",
            OutputGeneration = $"{job.JobId}-{token}"
        };
    }

    public static bool Holds(TranscodeJob job, string workerId, long fencingToken, DateTimeOffset now) =>
        job.IsActive && job.AssignedWorkerId == workerId && job.FencingToken == fencingToken && job.LeaseExpiresUtc > now;

    public static TranscodeJob? Report(TranscodeJob job, string workerId, long token, DateTimeOffset now, TimeSpan lease, string stage, int progress) =>
        !Holds(job, workerId, token, now) ? null : job with
        {
            State = TranscodeJobState.Running, Stage = stage, Progress = Math.Clamp(progress, 0, 99), LeaseExpiresUtc = now + lease
        };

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
    string Platform = "", string Version = "", string Encoders = "", DateTimeOffset? LastHeartbeatUtc = null);
