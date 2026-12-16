using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Workers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace RetroVideoPortal.Infrastructure.Storage;

public sealed class UploadCoordinator(BlobVideoStorage blobs, IPortalStore store, IConfiguration config,
    ILogger<UploadCoordinator> logger, IOptions<UploadRuntimeSettings> runtimeOptions,
    TranscodeJobQueue? transcodeJobs = null, TranscodeSettingsService? transcodeSettings = null)
{
    private readonly UploadRuntimeSettings _runtime = runtimeOptions.Value;
    private readonly long _ownerQuota = config.GetValue<long>("Uploads:MaxBytesPerUser", 10L * 1024 * 1024 * 1024);
    private readonly int _blockSize = Math.Clamp(config.GetValue("Uploads:BlockSizeBytes", 8 * 1024 * 1024), 1 * 1024 * 1024, 64 * 1024 * 1024);
    private readonly int _parallelism = Math.Clamp(config.GetValue("Uploads:Parallelism", 4), 1, 16);
    private readonly int _sessionHours = Math.Clamp(config.GetValue("Uploads:SessionHours", 24), 1, 168);
    private readonly int _maxActiveSessions = Math.Clamp(config.GetValue("Uploads:MaxActiveSessionsPerUser", 5), 1, 50);
    private readonly int _uploadTimeoutMs = Math.Clamp(config.GetValue("Uploads:UploadTimeoutMs", 120000), 1000, 600000);
    private readonly int _verificationRecoverySeconds = Math.Clamp(runtimeOptions.Value.VerificationRecoverySeconds, 60, 86400);

    public async Task<UploadStartResponse> StartAsync(string ownerId, UploadStartRequest request, CancellationToken ct)
    {
        var fileName = Path.GetFileName(request.FileName ?? "").Trim();
        if (string.IsNullOrWhiteSpace(fileName) || !(fileName.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) || MediaFormats.IsWmv(fileName)))
            throw new InvalidDataException("Es sind nur MP4- und WMV-Dateien zulässig.");
        if (MediaFormats.IsWmv(fileName) && !config.GetValue("Hls:Enabled", false))
            throw new InvalidDataException("WMV braucht den Konverter; er ist in dieser Umgebung nicht aktiviert.");
        if (request.SizeBytes < 16)
            throw new InvalidDataException("Die Datei muss mindestens 16 Byte groß sein.");
        var title = (request.Title ?? "").Trim();
        if (title.Length is < 1 or > 120) throw new InvalidDataException("Der Titel muss 1 bis 120 Zeichen lang sein.");
        if (request.Description?.Length > 2000) throw new InvalidDataException("Die Beschreibung darf höchstens 2000 Zeichen umfassen.");

        UploadSessionRecord session;
        var isNew = string.IsNullOrWhiteSpace(request.ExistingUploadId);
        if (!isNew)
        {
            session = await store.GetUploadSessionAsync(ownerId, request.ExistingUploadId!, ct)
                ?? throw new KeyNotFoundException("Die Upload-Sitzung wurde nicht gefunden.");
            if (session.ExpiresUtc <= DateTimeOffset.UtcNow || session.Status is UploadStatus.Cancelled or UploadStatus.Expired)
                throw new InvalidOperationException("Die Upload-Sitzung ist abgelaufen oder geschlossen.");
            if (session.SizeBytes != request.SizeBytes || !string.Equals(session.FileName, fileName, StringComparison.Ordinal))
                throw new InvalidDataException("Die ausgewählte Datei stimmt nicht mit der gespeicherten Upload-Sitzung überein.");
        }
        else
        {
            // Drop old temporary blobs whose upload SAS has expired before measuring
            // the user's quota, so deleted/failed uploads do not reserve space forever.
            await ClearTemporaryCacheAsync(ownerId, ct);
            var videos = await store.ListVideosAsync(ownerId, includeArchived: true, ct);
            var sessions = await store.ListUploadSessionsAsync(ownerId, ct);
            var now = DateTimeOffset.UtcNow;
            var activeSessions = sessions
                .Where(x => x.ExpiresUtc > DateTimeOffset.UtcNow && x.Status is not (UploadStatus.Completed or UploadStatus.Finalized or UploadStatus.Cancelled or UploadStatus.Expired))
                .ToArray();
            if (activeSessions.Length >= _maxActiveSessions)
                throw new InvalidDataException("Das Limit für gleichzeitig aktive Upload-Sitzungen wurde erreicht.");
            var reserved = sessions.Where(x => x.Status is not (UploadStatus.Completed or UploadStatus.Finalized) &&
                    (x.Status is UploadStatus.Created or UploadStatus.Authorized or UploadStatus.Uploading or UploadStatus.TransferCompleted or UploadStatus.Verifying or UploadStatus.Finalizing or UploadStatus.Uploaded or UploadStatus.Validating ||
                     x.SasExpiresUtc > now))
                .Sum(x => x.SizeBytes);
            var videoBytes = videos.Sum(x => x.SizeBytes);
            if (videoBytes + reserved + request.SizeBytes > _ownerQuota)
                throw new InvalidDataException($"Das konfigurierte Speicherlimit für diesen Benutzer würde überschritten. Belegt: Videos {FormatQuota(videoBytes)}, nicht abgeschlossene Uploads {FormatQuota(reserved)}; ausgewählt {FormatQuota(request.SizeBytes)}; Kontingent {_ownerQuota / (1024d * 1024 * 1024):0.##} GiB. Unvollständige Uploads können Sie unten über „Upload-Cache leeren“ abbrechen und entfernen.");
            var id = Guid.NewGuid().ToString("N");
            session = new UploadSessionRecord(id, ownerId, id + "/source" + MediaFormats.Extension(fileName), fileName, title,
                request.Description?.Trim() ?? "", request.SizeBytes, DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow.AddHours(_sessionHours), UploadStatus.Uploading);
            await store.AddUploadSessionAsync(session, ct);
            logger.LogInformation("Upload.StatusPersisted UploadId {UploadId} Status {Status}", id, session.Status);
        }
        if (!isNew && session.Status is not (UploadStatus.Completed or UploadStatus.Finalized or UploadStatus.TransferCompleted or UploadStatus.Verifying or UploadStatus.Finalizing or UploadStatus.Failed))
        {
            var uploading = session with { Status = UploadStatus.Uploading };
            if (!await store.UpdateUploadSessionAsync(session, uploading, ct)) throw new InvalidOperationException("Upload-Sitzung wurde parallel geändert. Bitte erneut versuchen.");
            session = uploading;
        }
        return new UploadStartResponse(session.Id, "", session.ExpiresUtc, _blockSize, _parallelism, [],
            _runtime.MaxRetryAttempts, _runtime.RetryBaseDelayMs, _uploadTimeoutMs, _runtime.ProgressReportIntervalMs,
            session.Status, _runtime.RetryMaxDelayMs, _runtime.StatusPollIntervalMs,
            _runtime.VerificationPollIntervalMs, _runtime.MaxPollIntervalMs, _runtime.VerificationRecoverySeconds);
    }

    public async Task<UploadSasResponse> CreateUploadSasAsync(string ownerId, string uploadId, CancellationToken ct)
    {
        // Progress reports update the same session row while blocks are transferred.
        // Persist the SAS expiry with a short optimistic retry so a concurrent progress
        // report cannot make an SAS renewal fail and abort the running upload.
        for (var attempt = 0; ; attempt++)
        {
            var session = await store.GetUploadSessionAsync(ownerId, uploadId, ct)
                ?? throw new KeyNotFoundException("Die Upload-Sitzung wurde nicht gefunden.");
            if (session.ExpiresUtc <= DateTimeOffset.UtcNow || session.Status != UploadStatus.Uploading)
                throw new InvalidOperationException("Für diese Upload-Sitzung kann keine Upload-SAS ausgestellt werden.");
            var now = DateTimeOffset.UtcNow;
            var expires = DateTimeOffset.MinValue;
            var sas = await blobs.CreateWriteSasAsync(session.TempBlobName, now, session.CreatedUtc, value => expires = value, ct);
            // Never shorten the recorded expiry of an SAS that was already handed out.
            var recordedExpiry = session.SasExpiresUtc is { } previous && previous > expires ? previous : expires;
            if (!await store.UpdateUploadSessionAsync(session, session with { SasExpiresUtc = recordedExpiry }, ct))
            {
                if (attempt < 4) continue;
                throw new InvalidOperationException("Die Upload-Sitzung wurde parallel geändert. Bitte SAS erneut anfordern.");
            }
            var uploaded = await blobs.ListUncommittedBlockIdsAsync(session.TempBlobName, ct);
            logger.LogInformation("Upload.SasIssued UploadId {UploadId} ExpiresUtc {ExpiresUtc}", session.Id, expires);
            return new UploadSasResponse(sas.ToString(), expires, uploaded);
        }
    }

    public async Task<VideoVersion> CompleteAsync(string ownerId, string uploadId, CancellationToken ct)
    {
        var session = await store.GetUploadSessionAsync(ownerId, uploadId, ct)
            ?? throw new KeyNotFoundException("Die Upload-Sitzung wurde nicht gefunden.");
        if (session.ExpiresUtc <= DateTimeOffset.UtcNow) throw new InvalidOperationException("Die Upload-Sitzung ist abgelaufen.");
        if (session.Status is UploadStatus.Completed or UploadStatus.Finalized)
            return await store.GetVideoAsync(ownerId, session.Id, ct) ?? throw new InvalidOperationException("Der abgeschlossene Upload besitzt keinen gespeicherten Videodatensatz.");
        if (session.Status is UploadStatus.Verifying or UploadStatus.Finalizing or UploadStatus.Validating)
        {
            var started = session.VerificationStartedUtc ?? session.ProgressReportedUtc ?? session.CreatedUtc;
            if (started > DateTimeOffset.UtcNow.AddSeconds(-_verificationRecoverySeconds))
                throw new UploadVerificationInProgressException("Die serverseitige Prüfung läuft bereits.");
            var reset = session with { Status = UploadStatus.TransferCompleted, VerificationStartedUtc = null };
            if (!await store.UpdateUploadSessionAsync(session, reset, ct))
            {
                var latest = await store.GetUploadSessionAsync(ownerId, uploadId, ct);
                if (latest?.Status is UploadStatus.Completed or UploadStatus.Finalized)
                    return await store.GetVideoAsync(ownerId, uploadId, ct) ?? throw new InvalidOperationException("Der abgeschlossene Upload besitzt keinen gespeicherten Videodatensatz.");
                throw new UploadVerificationInProgressException("Die serverseitige Prüfung läuft bereits.");
            }
            session = reset;
            logger.LogWarning("Upload.VerificationRecoveryClaimed UploadId {UploadId} PreviousStartedUtc {PreviousStartedUtc}", uploadId, started);
        }
        if (session.Status is not (UploadStatus.Uploading or UploadStatus.TransferCompleted or UploadStatus.Failed or UploadStatus.Uploaded))
            throw new InvalidOperationException("Der Upload kann in diesem Status nicht geprüft werden.");
        var verificationStarted = DateTimeOffset.UtcNow;
        var verifying = session with
        {
            Status = UploadStatus.Verifying,
            TransferCompletedUtc = session.TransferCompletedUtc ?? DateTimeOffset.UtcNow,
            VerificationStartedUtc = verificationStarted
        };
        var claimed = false;
        for (var attempt = 0; attempt < 3 && !claimed; attempt++)
        {
            claimed = await store.UpdateUploadSessionAsync(session, verifying, ct);
            if (claimed) break;
            var latest = await store.GetUploadSessionAsync(ownerId, uploadId, ct);
            if (latest?.Status is UploadStatus.Completed or UploadStatus.Finalized)
                return await store.GetVideoAsync(ownerId, uploadId, ct) ?? throw new InvalidOperationException("Der abgeschlossene Upload besitzt keinen gespeicherten Videodatensatz.");
            if (latest?.Status is UploadStatus.Verifying or UploadStatus.Finalizing or UploadStatus.Validating)
                throw new UploadVerificationInProgressException("Die serverseitige Prüfung läuft bereits.");
            if (latest is null || latest.Status is not (UploadStatus.Uploading or UploadStatus.TransferCompleted or UploadStatus.Failed or UploadStatus.Uploaded))
                throw new InvalidOperationException("Die Upload-Sitzung wurde parallel geändert.");
            session = latest;
            verifying = session with
            {
                Status = UploadStatus.Verifying,
                TransferCompletedUtc = session.TransferCompletedUtc ?? DateTimeOffset.UtcNow,
                VerificationStartedUtc = verificationStarted
            };
        }
        if (!claimed) throw new InvalidOperationException("Die Upload-Sitzung wurde mehrfach parallel geändert.");
        logger.LogInformation("Upload.StatusPersisted UploadId {UploadId} Status {Status}", uploadId, UploadStatus.Verifying);
        logger.LogInformation("Upload.VerificationStarted UploadId {UploadId}", uploadId);
        try
        {
            var videoId = session.Id;
            var legacyBlobName = session.TempBlobName.StartsWith(ownerId + "/", StringComparison.Ordinal)
                ? ownerId + "/" + videoId + ".mp4"
                : videoId + "/version-001" + MediaFormats.Extension(session.FileName);
            var finalBlobName = session.FinalizedBlobName.Length > 0 ? session.FinalizedBlobName : legacyBlobName;
            var verified = await blobs.ValidateAndPromoteAsync(uploadId, session.TempBlobName, finalBlobName, session.SizeBytes, async (sourceEtag, actualSize, token) =>
            {
                var latest = await store.GetUploadSessionAsync(ownerId, uploadId, token)
                    ?? throw new KeyNotFoundException("Upload-Sitzung wurde während der Finalisierung entfernt.");
                if (latest.Status != UploadStatus.Verifying || latest.VerificationStartedUtc != verificationStarted)
                    throw new UploadVerificationInProgressException("Die Finalisierung wurde von einem parallelen Lauf übernommen.");
                if (!await store.UpdateUploadSessionAsync(latest, latest with
                    {
                        Status = UploadStatus.Finalizing, SourceETag = sourceEtag,
                        ActualFileSize = actualSize, FinalizedBlobName = finalBlobName
                    }, token))
                    throw new UploadVerificationInProgressException("Der Finalisierungsstatus konnte wegen eines parallelen Updates nicht übernommen werden.");
            }, async (copyId, token) =>
            {
                var latest = await store.GetUploadSessionAsync(ownerId, uploadId, token)
                    ?? throw new KeyNotFoundException("Upload-Sitzung wurde während der Kopie entfernt.");
                if (latest.Status == UploadStatus.Finalizing)
                    await store.UpdateUploadSessionAsync(latest, latest with { CopyOperationId = copyId }, token);
            }, ct);
            logger.LogInformation("Upload.SizeVerificationPassed UploadId {UploadId} ExpectedBytes {ExpectedBytes} ActualBytes {ActualBytes} ETag {ETag}", uploadId, session.SizeBytes, verified.Size, verified.ETag);
            var video = new VideoVersion(videoId, ownerId, session.Title, session.Description, finalBlobName,
                session.FileName, verified.Size, "", 1, DateTimeOffset.UtcNow, false, verified.ETag, verified.ContentType);
            var storedVideo = await store.GetVideoAsync(ownerId, videoId, ct) ?? await store.AddVideoAsync(video, ct);
            var current = await store.GetUploadSessionAsync(ownerId, uploadId, ct) ?? throw new KeyNotFoundException("Upload-Sitzung wurde während der Prüfung entfernt.");
            if (current.Status == UploadStatus.Completed) return storedVideo;
            if (current.Status != UploadStatus.Finalizing || current.VerificationStartedUtc != verificationStarted)
                throw new UploadVerificationInProgressException("Die Verifizierung wurde von einem neueren Wiederherstellungslauf übernommen.");
            if (!await store.UpdateUploadSessionAsync(current, current with { Status = UploadStatus.Completed,
                    VerificationStartedUtc = null, VerificationCompletedUtc = DateTimeOffset.UtcNow,
                    SourceETag = verified.SourceETag, FinalizedETag = verified.ETag,
                    ActualFileSize = verified.Size, VideoVersionId = videoId, FinalizedBlobName = finalBlobName,
                    CopyOperationId = string.IsNullOrEmpty(verified.CopyOperationId) ? current.CopyOperationId : verified.CopyOperationId,
                    FailureReasonCode = "" }, ct))
            {
                var latest = await store.GetUploadSessionAsync(ownerId, uploadId, ct);
                if (latest?.Status != UploadStatus.Completed)
                    throw new UploadVerificationInProgressException("Der Abschluss wird von einem parallelen Wiederherstellungslauf gespeichert.");
            }
            logger.LogInformation("Upload.Completed UploadId {UploadId} VerificationDurationMs {VerificationDurationMs}", uploadId, (DateTimeOffset.UtcNow - verificationStarted).TotalMilliseconds);
            logger.LogInformation("Upload.StatusPersisted UploadId {UploadId} Status {Status}", uploadId, UploadStatus.Completed);
            await EnqueueTranscodeAsync(storedVideo, finalBlobName, verified.ETag);
            return storedVideo;
        }
        catch (UploadVerificationInProgressException)
        {
            throw;
        }
        catch
        {
            var latest = await store.GetUploadSessionAsync(ownerId, uploadId, CancellationToken.None);
            if (latest is not null && (latest.Status is UploadStatus.Verifying or UploadStatus.Finalizing) && latest.VerificationStartedUtc == verificationStarted)
                await store.UpdateUploadSessionAsync(latest, latest with { Status = UploadStatus.Failed, VerificationStartedUtc = null, FailureReasonCode = "FINALIZATION_FAILED" }, CancellationToken.None);
            logger.LogError("Upload.VerificationFailed UploadId {UploadId}", uploadId);
            throw;
        }
    }

    /// <summary>Der Upload ist zu diesem Zeitpunkt abgeschlossen; ein Fehler beim Anlegen des Jobs darf ihn nicht kippen.</summary>
    private async Task EnqueueTranscodeAsync(VideoVersion video, string blobName, string etag)
    {
        if (transcodeJobs is null || !config.GetValue("Workers:ApiEnabled", false)) return;
        try
        {
            var (snapshot, version) = transcodeSettings?.Snapshot() ?? (System.Text.Json.JsonSerializer.Serialize(HlsProfile.Legacy), 0);
            await transcodeJobs.EnqueueAsync(video.Id, video.OwnerId, blobName, etag, WorkerStorage.Identity(config),
                CancellationToken.None, snapshot, configurationVersion: version);
        }
        catch (Exception exception)
        {
            logger.LogError("Transcode.EnqueueFailed VideoId {VideoId} Error {Error}", video.Id, exception.GetType().Name);
        }
    }

    public async Task<UploadProgressResponse> GetProgressAsync(string ownerId, string uploadId, CancellationToken ct = default)
    {
        var session = await store.GetUploadSessionAsync(ownerId, uploadId, ct) ?? throw new KeyNotFoundException("Die Upload-Sitzung wurde nicht gefunden.");
        var message = session.Status switch
        {
            UploadStatus.Uploading => "Dateiblöcke werden direkt in Storage übertragen.",
            UploadStatus.TransferCompleted or UploadStatus.Uploaded => "Übertragung wurde clientseitig gemeldet; Storage-Prüfung steht aus.",
            UploadStatus.Verifying or UploadStatus.Validating => "Storage und MP4-Container werden serverseitig überprüft.",
            UploadStatus.Finalizing => "MP4 geprüft; storage-interne Videoversion wird finalisiert.",
            UploadStatus.Completed or UploadStatus.Finalized => "MP4 geprüft und Version gespeichert.",
            UploadStatus.Failed => "Die Prüfung ist fehlgeschlagen. Die Sitzung kann fortgesetzt werden.",
            UploadStatus.Cancelled => "Upload wurde abgebrochen.",
            UploadStatus.Expired => "Upload-Sitzung ist abgelaufen.",
            _ => "Upload-Sitzung ist bereit."
        };
        return ProgressResponse(session, message);
    }

    public async Task<UploadProgressResponse> ReportProgressAsync(string ownerId, string uploadId, UploadProgressRequest request, CancellationToken ct = default)
    {
        var session = await store.GetUploadSessionAsync(ownerId, uploadId, ct) ?? throw new KeyNotFoundException("Die Upload-Sitzung wurde nicht gefunden.");
        if (session.ExpiresUtc <= DateTimeOffset.UtcNow) throw new InvalidOperationException("Die Upload-Sitzung ist abgelaufen.");
        if (request.TotalBytes != session.SizeBytes || request.BytesTransferred < 0 || request.BytesTransferred > session.SizeBytes)
            throw new InvalidDataException("Die gemeldeten Fortschrittswerte passen nicht zur Upload-Sitzung.");
        if (session.Status is UploadStatus.Completed or UploadStatus.Finalized or UploadStatus.Cancelled or UploadStatus.Expired)
            return ProgressResponse(session, "Der Upload ist geschlossen.");
        if (session.Status is UploadStatus.Verifying or UploadStatus.Finalizing or UploadStatus.Validating)
            return ProgressResponse(session, "Serverseitige Prüfung läuft; Clientfortschritt ändert den Prüfstatus nicht.");
        var now = DateTimeOffset.UtcNow;
        var transferDone = string.Equals(request.Status, "TRANSFER_COMPLETED", StringComparison.OrdinalIgnoreCase);
        if (!transferDone && session.ProgressReportedUtc is { } reported && (now - reported).TotalMilliseconds < _runtime.ProgressReportIntervalMs)
            return ProgressResponse(session, "Fortschritt clientgemeldet; Statusupdates werden begrenzt gespeichert.");
        var next = session with
        {
            ClientReportedBytes = Math.Max(session.ClientReportedBytes, request.BytesTransferred),
            ProgressReportedUtc = now,
            Status = transferDone ? UploadStatus.TransferCompleted : session.Status,
            TransferCompletedUtc = transferDone ? now : session.TransferCompletedUtc
        };
        if (!await store.UpdateUploadSessionAsync(session, next, ct))
        {
            var latest = await store.GetUploadSessionAsync(ownerId, uploadId, ct) ?? throw new KeyNotFoundException("Upload-Sitzung wurde entfernt.");
            return ProgressResponse(latest, "Fortschritt clientgemeldet; paralleles Update erkannt.");
        }
        logger.LogInformation("Upload.ProgressReported UploadId {UploadId} Bytes {BytesTransferred} TotalBytes {TotalBytes} TransferCompleted {TransferCompleted}", uploadId, next.ClientReportedBytes, next.SizeBytes, transferDone);
        logger.LogInformation("Upload.StatusPersisted UploadId {UploadId} Status {Status}", uploadId, next.Status);
        if (transferDone) logger.LogInformation("Upload.TransferCompleted UploadId {UploadId} Source {Source}", uploadId, "ClientReportedAfterBlobCommit");
        return ProgressResponse(next, transferDone ? "Übertragung clientseitig beendet gemeldet; Storage-Prüfung ausstehend." : "Fortschritt clientgemeldet; nicht serverseitig verifiziert.");
    }

    private UploadProgressResponse ProgressResponse(UploadSessionRecord session, string? message) =>
        new(session.Id, session.Status, session.SizeBytes, session.ExpiresUtc, message, session.ClientReportedBytes,
            session.SizeBytes == 0 ? 0 : Math.Round(session.ClientReportedBytes * 100d / session.SizeBytes, 2), MeasurementSource.ClientReported,
            session.VerificationStartedUtc, _runtime.ProgressReportIntervalMs, _runtime.MaxRetryAttempts,
            _runtime.RetryBaseDelayMs, _runtime.RetryMaxDelayMs, _runtime.StatusPollIntervalMs,
            _runtime.VerificationPollIntervalMs, _runtime.MaxPollIntervalMs, _runtime.VerificationRecoverySeconds);

    public async Task CancelAsync(string ownerId, string uploadId, CancellationToken ct)
    {
        var session = await store.GetUploadSessionAsync(ownerId, uploadId, ct) ?? throw new KeyNotFoundException("Die Upload-Sitzung wurde nicht gefunden.");
        if (session.Status is UploadStatus.Completed or UploadStatus.Finalized or UploadStatus.Verifying or UploadStatus.Finalizing or UploadStatus.Validating)
            throw new InvalidOperationException("Eine abgeschlossene oder gerade geprüfte Version kann nicht als Upload abgebrochen werden.");
        if (!await store.UpdateUploadSessionAsync(session, session with { Status = UploadStatus.Cancelled }, ct))
            throw new InvalidOperationException("Die Upload-Sitzung wurde parallel geändert.");
    }

    public async Task<int> ClearTemporaryCacheAsync(string ownerId, CancellationToken ct, bool cancelIncomplete = false)
    {
        var now = DateTimeOffset.UtcNow;
        var sessions = await store.ListUploadSessionsAsync(ownerId, ct);
        var deleted = 0;
        foreach (var session in sessions)
        {
            if (session.Status is UploadStatus.Verifying or UploadStatus.Finalizing or UploadStatus.Validating) continue;
            var terminal = session.Status is UploadStatus.Completed or UploadStatus.Finalized or UploadStatus.Cancelled or UploadStatus.Expired or UploadStatus.Failed;
            if (!cancelIncomplete)
            {
                // Automatic housekeeping before a new upload only closes expired sessions.
                // Staging blobs are deleted exclusively by UploadCleanupService after the
                // last upload SAS plus retention. FAILED sessions stay resumable: deleting
                // their staging blob here would break "Fortsetzen" for the finalization.
                if (!terminal && session.ExpiresUtc <= now)
                    await store.UpdateUploadSessionAsync(session, session with
                        { Status = UploadStatus.Expired, FailureReasonCode = "SESSION_EXPIRED" }, ct);
                continue;
            }
            if (!terminal && !await store.UpdateUploadSessionAsync(session, session with
                { Status = cancelIncomplete ? UploadStatus.Cancelled : UploadStatus.Expired,
                    FailureReasonCode = cancelIncomplete ? "USER_CLEARED_CACHE" : "SESSION_EXPIRED" }, ct)) continue;
            await blobs.DeleteAsync(blobs.TemporaryContainerName, session.TempBlobName, ct);
            deleted++;
        }
        return deleted;
    }

    private static string FormatQuota(long bytes) => bytes >= 1024L * 1024 * 1024
        ? $"{bytes / (1024d * 1024 * 1024):0.##} GiB" : $"{bytes / (1024d * 1024):0.##} MiB";
}
