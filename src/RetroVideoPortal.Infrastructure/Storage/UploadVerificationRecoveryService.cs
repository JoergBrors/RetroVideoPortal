using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RetroVideoPortal.Core;

namespace RetroVideoPortal.Infrastructure.Storage;

public sealed class UploadVerificationRecoveryService(IServiceScopeFactory scopeFactory,
    ILogger<UploadVerificationRecoveryService> logger, IOptions<UploadRuntimeSettings> settings) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var store = scope.ServiceProvider.GetRequiredService<IPortalStore>();
                var uploads = scope.ServiceProvider.GetRequiredService<UploadCoordinator>();
                var cutoff = DateTimeOffset.UtcNow.AddSeconds(-settings.Value.VerificationRecoverySeconds);
                var stale = await store.ListStaleVerifyingUploadSessionsAsync(cutoff, 10, stoppingToken);
                foreach (var session in stale)
                {
                    try
                    {
                        logger.LogInformation("Upload.VerificationRecoveryRequested UploadId {UploadId} PreviousStartedUtc {PreviousStartedUtc}",
                            session.Id, session.VerificationStartedUtc);
                        await uploads.CompleteAsync(session.OwnerId, session.Id, stoppingToken);
                    }
                    catch (UploadVerificationInProgressException)
                    {
                        // Another process or the browser won the ETag-protected claim.
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        logger.LogWarning("Upload.VerificationRecoveryDeferred UploadId {UploadId} ErrorType {ErrorType}",
                            session.Id, e.GetType().Name);
                    }
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogWarning("Upload.VerificationRecoveryScanFailed ErrorType {ErrorType}", e.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        }
    }
}
