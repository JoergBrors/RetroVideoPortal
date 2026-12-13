using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RetroVideoPortal.Core;

namespace RetroVideoPortal.Infrastructure.Storage;

public sealed class UploadCleanupService(IServiceScopeFactory scopeFactory, ILogger<UploadCleanupService> logger, IConfiguration configuration) : BackgroundService
{
    private readonly int _uploadRetentionDays = configuration.GetValue("Retention:UploadSessionDays", 30);
    private readonly int _playbackRetentionDays = configuration.GetValue("Retention:PlaybackSessionDays", 90);
    private readonly bool _enabled = configuration.GetValue("Storage:Cleanup:Enabled", true);
    private readonly int _intervalMinutes = Math.Clamp(configuration.GetValue("Storage:Cleanup:IntervalMinutes", 60), 5, 1440);
    private readonly int _uploadRetentionHours = Math.Clamp(configuration.GetValue("Storage:Cleanup:ExpiredUploadRetentionHours", 24), 1, 720);
    private readonly int _maxUploadSasLifetimeMinutes = Math.Clamp(configuration.GetValue("Storage:Sas:UploadMaximumLifetimeMinutes", 120), 5, 1440);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_enabled) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            var deletedSessionBlobs = 0;
            var deletedOrphanBlobs = 0;
            try
            {
                using var scope = scopeFactory.CreateScope();
                var store = scope.ServiceProvider.GetRequiredService<IPortalStore>();
                var blobs = scope.ServiceProvider.GetRequiredService<BlobVideoStorage>();
                var expired = await store.ListExpiredUploadSessionsAsync(DateTimeOffset.UtcNow, stoppingToken);
                foreach (var session in expired)
                {
                    // Never delete a source while verification or a storage copy may still be running.
                    if (session.Status is UploadStatus.Verifying or UploadStatus.Finalizing or UploadStatus.Validating) continue;
                    try
                    {
                        var now = DateTimeOffset.UtcNow;
                        var terminal = session.Status is UploadStatus.Completed or UploadStatus.Finalized or UploadStatus.Cancelled or UploadStatus.Failed or UploadStatus.Expired;
                        if (!terminal)
                        {
                            var marked = session with { Status = UploadStatus.Expired, FailureReasonCode = "SESSION_EXPIRED" };
                            if (!await store.UpdateUploadSessionAsync(session, marked, stoppingToken)) continue;
                        }
                        // Existing SAS grants cannot be revoked. Keep the staging path until the
                        // latest issued SAS and an additional retention window have elapsed; then
                        // repeat deletion periodically in case an old SAS recreated the blob.
                        var noEarlierThan = Max(session.ExpiresUtc, session.SasExpiresUtc ?? session.ExpiresUtc)
                            .AddHours(_uploadRetentionHours);
                        if (now >= noEarlierThan)
                        {
                            await blobs.DeleteAsync(blobs.TemporaryContainerName, session.TempBlobName, stoppingToken);
                            deletedSessionBlobs++;
                            logger.LogInformation("Upload.StagingBlobDeleted UploadId {UploadId} Status {Status}", session.Id, session.Status);
                        }
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    { logger.LogWarning("Bereinigung einer abgelaufenen Upload-Sitzung fehlgeschlagen ({ErrorType}).", e.GetType().Name); }
                }
                var orphanCutoff = DateTimeOffset.UtcNow.AddHours(-_uploadRetentionHours).AddMinutes(-_maxUploadSasLifetimeMinutes);
                var orphanBlobs = await blobs.ListStaleStagingBlobsAsync(orphanCutoff, 100, stoppingToken);
                foreach (var orphan in orphanBlobs)
                {
                    if (!TryGetUploadId(orphan.Name, out var uploadId) ||
                        await store.UploadSessionExistsAsync(uploadId, stoppingToken)) continue;
                    await blobs.DeleteAsync(blobs.TemporaryContainerName, orphan.Name, stoppingToken);
                    deletedOrphanBlobs++;
                    logger.LogInformation("Upload.OrphanStagingBlobDeleted UploadId {UploadId} LastModifiedUtc {LastModifiedUtc}",
                        uploadId, orphan.LastModifiedUtc);
                }
                await store.PurgeExpiredUploadSessionsAsync(DateTimeOffset.UtcNow.AddDays(-_uploadRetentionDays), stoppingToken);
                await store.PurgeExpiredPlaybackSessionsAsync(DateTimeOffset.UtcNow.AddDays(-_playbackRetentionDays), stoppingToken);
                logger.LogInformation("Upload.CleanupCompleted SessionBlobsDeleted {SessionBlobsDeleted} OrphanBlobsDeleted {OrphanBlobsDeleted}",
                    deletedSessionBlobs, deletedOrphanBlobs);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            { logger.LogError("Uploadbereinigung fehlgeschlagen ({ErrorType}).", e.GetType().Name); }
            await Task.Delay(TimeSpan.FromMinutes(_intervalMinutes), stoppingToken);
        }
    }

    private static DateTimeOffset Max(DateTimeOffset first, DateTimeOffset second) => first >= second ? first : second;

    private static bool TryGetUploadId(string blobName, out string uploadId)
    {
        var firstSegment = blobName.Split('/', 2)[0];
        if (firstSegment.Length == 32 && firstSegment.All(Uri.IsHexDigit))
        {
            uploadId = firstSegment;
            return true;
        }
        var fileSegment = Path.GetFileNameWithoutExtension(blobName);
        if (fileSegment.Length == 32 && fileSegment.All(Uri.IsHexDigit))
        {
            uploadId = fileSegment;
            return true;
        }
        uploadId = "";
        return false;
    }
}
