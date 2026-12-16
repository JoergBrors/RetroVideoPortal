using System.Security.Cryptography;
using System.Text;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Storage;

namespace RetroVideoPortal.Infrastructure.Workers;

public sealed record RegistrationTicket(string WorkerId, string Code, DateTimeOffset ExpiresUtc);
public sealed record WorkerCredential(string WorkerId, string Secret);

public static class WorkerStorage
{
    public static string Identity(Microsoft.Extensions.Configuration.IConfiguration config) =>
        string.Equals(config["Storage:AuthMode"], "Entra", StringComparison.OrdinalIgnoreCase) ? "azure:" + config["Storage:AccountName"] : "local";
}

/// <summary>Registrierung mit Einmalcode und individuellen Schlüsseln. Klartextwerte werden nie gespeichert.</summary>
public sealed class WorkerRegistry(IDocumentStore<WorkerRecord> store, TimeProvider time)
{
    private static string NewSecret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    // Code und Schlüssel sind zufällige 256-Bit-Werte; ein schneller Hash genügt.
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static bool Matches(string hash, string value) =>
        hash.Length > 0 && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(Hash(value)));

    public async Task<RegistrationTicket> CreateAsync(string name, TimeSpan validFor, CancellationToken ct = default, bool isLocal = false)
    {
        name = (name ?? "").Trim();
        if (name.Length is < 1 or > 60) throw new InvalidDataException("Der Workername muss 1 bis 60 Zeichen lang sein.");
        var id = Guid.NewGuid().ToString("N");
        var code = NewSecret();
        var now = time.GetUtcNow();
        await store.AddAsync(id, new WorkerRecord(id, name, now, Hash(code), now + validFor, IsLocal: isLocal), ct);
        return new(id, code, now + validFor);
    }

    public static readonly string LocalWorkerId = Hash("local-default")[..32].ToLowerInvariant();

    /// <summary>
    /// Einmalcode für den mitgelieferten Docker-Worker, wenn er keinen braucht: null. Ein bestehender Schlüssel
    /// bleibt gültig, bis der neue Code eingelöst wird. Gesperrte oder widerrufene Worker bleiben gesperrt.
    /// </summary>
    public async Task<RegistrationTicket?> EnsureLocalAsync(string name, bool codeStillAvailable, TimeSpan validFor, CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        var found = await store.GetAsync(LocalWorkerId, ct);
        if (found?.Value is { } worker && (worker.Revoked || !worker.Enabled ||
            (worker.SecretHash.Length > 0 && worker.LastHeartbeatUtc > now.AddMinutes(-2)) ||
            (codeStillAvailable && worker.RegistrationExpiresUtc > now.AddMinutes(1)))) return null;
        var code = NewSecret();
        var next = (found?.Value ?? new WorkerRecord(LocalWorkerId, name, now, IsLocal: true))
            with { RegistrationCodeHash = Hash(code), RegistrationExpiresUtc = now + validFor };
        if (found is null) await store.AddAsync(LocalWorkerId, next, ct);
        else if (!await store.TryUpdateAsync(LocalWorkerId, next, found.ETag, ct)) return null;
        return new(LocalWorkerId, code, now + validFor);
    }

    /// <summary>Verbraucht den Code atomar; ein zweiter Versuch schlägt fehl.</summary>
    public async Task<WorkerCredential?> RegisterAsync(string workerId, string code, CancellationToken ct = default)
    {
        if (!IsId(workerId) || string.IsNullOrEmpty(code)) return null;
        var found = await store.GetAsync(workerId, ct);
        if (found is null || found.Value.Revoked || found.Value.RegistrationExpiresUtc <= time.GetUtcNow() || !Matches(found.Value.RegistrationCodeHash, code))
            return null;
        var secret = NewSecret();
        var updated = found.Value with { RegistrationCodeHash = "", RegistrationExpiresUtc = null, SecretHash = Hash(secret) };
        return await store.TryUpdateAsync(workerId, updated, found.ETag, ct) ? new(workerId, secret) : null;
    }

    /// <summary>Bei jedem Aufruf neu gelesen: Widerruf und Sperre wirken sofort.</summary>
    public async Task<WorkerRecord?> AuthenticateAsync(string workerId, string secret, CancellationToken ct = default)
    {
        if (!IsId(workerId) || string.IsNullOrEmpty(secret)) return null;
        var worker = (await store.GetAsync(workerId, ct))?.Value;
        return worker is { Revoked: false, Enabled: true } && Matches(worker.SecretHash, secret) ? worker : null;
    }

    public async Task<IReadOnlyList<WorkerRecord>> ListAsync(CancellationToken ct = default) =>
        (await store.ListAsync(ct)).Select(x => x.Value).OrderBy(x => x.Name).ThenBy(x => x.CreatedUtc).ToList();

    public Task<bool> SetEnabledAsync(string workerId, bool enabled, CancellationToken ct = default) => ChangeAsync(workerId, x => x with { Enabled = enabled }, ct);
    public Task<bool> SetDrainingAsync(string workerId, bool draining, CancellationToken ct = default) => ChangeAsync(workerId, x => x with { Draining = draining }, ct);

    public Task<bool> RevokeAsync(string workerId, CancellationToken ct = default) =>
        ChangeAsync(workerId, x => x with { Revoked = true, SecretHash = "", RegistrationCodeHash = "" }, ct);

    /// <summary>
    /// Entfernt einen widerrufenen externen Worker endgültig. Der mitgelieferte Docker-Worker bleibt: nach dem Löschen würde er sich
    /// selbst neu registrieren und den Widerruf damit aufheben.
    /// </summary>
    public async Task<bool> DeleteRevokedAsync(string workerId, CancellationToken ct = default)
    {
        if (!IsId(workerId) || (await store.GetAsync(workerId, ct))?.Value is not { Revoked: true, IsLocal: false }) return false;
        await store.DeleteAsync(workerId, ct);
        return true;
    }

    /// <summary>Stellt einen Befehl ein; ein noch laufender wird nicht überschrieben (außer er ist veraltet).</summary>
    public async Task<bool> QueueCommandAsync(string workerId, WorkerCommandKind kind, int maxJobs, int seconds, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(kind)) return false;
        var queued = false;
        var now = time.GetUtcNow();
        await ChangeAsync(workerId, x =>
        {
            queued = !x.Revoked && (x.Command is null || x.Command.State == WorkerCommandState.Done || now - x.Command.CreatedUtc > WorkerCommand.Lifetime);
            return queued ? x with { Command = WorkerCommand.Create(kind, maxJobs, seconds, now) } : x;
        }, ct);
        return queued;
    }

    /// <summary>Übergibt einen wartenden Befehl genau einmal an den Worker.</summary>
    public async Task<WorkerCommand?> TakeCommandAsync(string workerId, CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        if ((await store.GetAsync(workerId, ct)) is not { } found || found.Value.Command is not { State: WorkerCommandState.Pending } command
            || now - command.CreatedUtc > WorkerCommand.Lifetime) return null;
        return await store.TryUpdateAsync(workerId, found.Value with { Command = command with { State = WorkerCommandState.Running } }, found.ETag, ct) ? command : null;
    }

    public async Task<bool> ReportCommandAsync(string workerId, string commandId, string? output, bool done, CancellationToken ct = default)
    {
        var accepted = false;
        await ChangeAsync(workerId, x =>
        {
            accepted = x.Command is { State: WorkerCommandState.Running } c && c.Id == commandId;
            return accepted ? x with { Command = x.Command! with { Output = WorkerCommand.Clean(output), State = done ? WorkerCommandState.Done : WorkerCommandState.Running, FinishedUtc = done ? time.GetUtcNow() : null } } : x;
        }, ct);
        return accepted;
    }

    public Task<bool> SetBenchmarkAsync(string workerId, double score, CancellationToken ct = default) =>
        ChangeAsync(workerId, x => x with { BenchmarkScore = double.IsFinite(score) ? Math.Clamp(score, 0, 1000) : 0 }, ct);

    public Task<bool> HeartbeatAsync(string workerId, string platform, string version, string encoders, CancellationToken ct = default, string? name = null, WorkerMetrics? metrics = null) =>
        ChangeAsync(workerId, x => x with { Metrics = metrics?.Sanitize(time.GetUtcNow()) ?? x.Metrics, Name = name is { Length: > 0 and <= 60 } ? name : x.Name, Platform = Cut(platform), Version = Cut(version), Encoders = Cut(encoders), LastHeartbeatUtc = time.GetUtcNow() }, ct);

    public async Task<bool> ChangeAsync(string workerId, Func<WorkerRecord, WorkerRecord> change, CancellationToken ct = default)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var found = await store.GetAsync(workerId, ct);
            if (found is null) return false;
            if (await store.TryUpdateAsync(workerId, change(found.Value), found.ETag, ct)) return true;
        }
        return false;
    }

    private static string Cut(string? value) => value is null ? "" : value.Length > 200 ? value[..200] : value;
    private static bool IsId(string value) => value is { Length: 32 } && value.All(Uri.IsHexDigit);
}

/// <summary>Zentrale Warteschlange. Gleichzeitige Übernahmen entscheidet das ETag.</summary>
public sealed class TranscodeJobQueue(IDocumentStore<TranscodeJob> store, TimeProvider time)
{
    public static readonly TimeSpan Lease = TimeSpan.FromSeconds(90);
    public const int MaxAttempts = 5;

    /// <summary>Je Quellversion (Blob und ETag) und Jobart entsteht höchstens ein Job.</summary>
    public async Task<TranscodeJob> EnqueueAsync(string videoVersionId, string ownerId, string sourceBlob, string sourceETag,
        string storageIdentity, CancellationToken ct = default, string configurationSnapshot = "", string? jobType = null, int configurationVersion = 0, string reprocess = "")
    {
        jobType ??= MediaFormats.IsWmv(sourceBlob) ? "mp4" : "hls";
        sourceETag = sourceETag.Trim('"');
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{storageIdentity}\n{sourceBlob}\n{sourceETag}\n{jobType}\n{reprocess}")))[..32].ToLowerInvariant();
        if (await store.GetAsync(id, ct) is { } existing) return existing.Value;
        // Die schnelle MP4 geht vor: sie macht den Film erst abspielbar.
        var job = new TranscodeJob(id, videoVersionId, ownerId, sourceBlob, sourceETag, storageIdentity, time.GetUtcNow(),
            Priority: jobType == "mp4" ? 1 : jobType == "frames" ? 2 : 0, ConfigurationSnapshot: configurationSnapshot, JobType: jobType, ConfigurationVersion: configurationVersion);
        await store.AddAsync(id, job, ct);
        return job;
    }

    public async Task<TranscodeJob?> ClaimAsync(string workerId, string storageIdentity, CancellationToken ct = default, IReadOnlyCollection<string>? jobTypes = null, Func<TranscodeJob, bool>? allowed = null)
    {
        var now = time.GetUtcNow();
        var candidates = (await store.ListAsync(ct))
            .Where(x => x.Value.StorageIdentity == storageIdentity && x.Value.IsClaimable(now) && (jobTypes is not { Count: > 0 } || jobTypes.Contains(x.Value.JobType)) && (allowed is null || allowed(x.Value)))
            .OrderByDescending(x => x.Value.JobType == "frames").ThenByDescending(x => x.Value.Priority).ThenBy(x => x.Value.CreatedUtc);
        foreach (var candidate in candidates)
        {
            var next = TranscodeJobTransitions.Claim(candidate.Value, workerId, now, Lease, MaxAttempts);
            if (next is null || !await store.TryUpdateAsync(next.JobId, next, candidate.ETag, ct)) continue;
            if (next.State == TranscodeJobState.Assigned) return next;
        }
        return null;
    }

    public async Task<IReadOnlyList<TranscodeJob>> ListAsync(CancellationToken ct = default) =>
        (await store.ListAsync(ct)).Select(x => x.Value).OrderByDescending(x => x.CreatedUtc).ToList();

    public Task<TranscodeJob?> CancelAsync(string jobId, CancellationToken ct = default) => ApplyAsync(jobId, job => TranscodeJobTransitions.Cancel(job, time.GetUtcNow()), ct);
    /// <summary>Legt einen noch nicht laufenden Auftrag auf einen Worker fest; leer hebt die Festlegung auf.</summary>
    public Task<TranscodeJob?> PinAsync(string jobId, string workerId, CancellationToken ct = default) =>
        ApplyAsync(jobId, job => job.State == TranscodeJobState.Queued ? job with { PinnedWorkerId = workerId } : null, ct);

    public Task<TranscodeJob?> RetryAsync(string jobId, CancellationToken ct = default) => ApplyAsync(jobId, TranscodeJobTransitions.Retry, ct);

    /// <summary>Liefert den Job nur dem Worker, der ihn mit gültiger Lease hält.</summary>
    public async Task<TranscodeJob?> GetHeldAsync(string jobId, string workerId, long token, CancellationToken ct = default) =>
        IsJobId(jobId) && (await store.GetAsync(jobId, ct))?.Value is { } job && TranscodeJobTransitions.Holds(job, workerId, token, time.GetUtcNow()) ? job : null;

    public Task<TranscodeJob?> StartAsync(string jobId, string workerId, long token, CancellationToken ct = default) =>
        ApplyAsync(jobId, job => TranscodeJobTransitions.Start(job, workerId, token, time.GetUtcNow(), Lease), ct);
    public Task<TranscodeJob?> RenewAsync(string jobId, string workerId, long token, CancellationToken ct = default) =>
        ApplyAsync(jobId, job => TranscodeJobTransitions.Renew(job, workerId, token, time.GetUtcNow(), Lease), ct);
    public Task<TranscodeJob?> ReportAsync(string jobId, string workerId, long token, string stage, int progress, CancellationToken ct = default, string phase = "", string detail = "") =>
        ApplyAsync(jobId, job => TranscodeJobTransitions.Report(job, workerId, token, time.GetUtcNow(), Lease, stage, progress, phase, detail), ct);
    public Task<TranscodeJob?> CompleteAsync(string jobId, string workerId, long token, CancellationToken ct = default) =>
        ApplyAsync(jobId, job => TranscodeJobTransitions.Complete(job, workerId, token, time.GetUtcNow()), ct);
    public Task<TranscodeJob?> FailAsync(string jobId, string workerId, long token, string error, bool retry, CancellationToken ct = default) =>
        ApplyAsync(jobId, job => TranscodeJobTransitions.Fail(job, workerId, token, time.GetUtcNow(), error, retry, MaxAttempts), ct);

    private static bool IsJobId(string value) => value is { Length: 32 } && value.All(Uri.IsHexDigit);

    private async Task<TranscodeJob?> ApplyAsync(string jobId, Func<TranscodeJob, TranscodeJob?> change, CancellationToken ct)
    {
        if (!IsJobId(jobId)) return null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var found = await store.GetAsync(jobId, ct);
            if (found is null || change(found.Value) is not { } next) return null;
            if (await store.TryUpdateAsync(jobId, next, found.ETag, ct)) return next;
        }
        return null;
    }
}
