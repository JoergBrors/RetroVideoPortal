using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Persistence;

namespace RetroVideoPortal.Infrastructure.Storage;

public sealed class UploadCleanupService(IServiceScopeFactory scopeFactory, ILogger<UploadCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<PortalDbContext>();
                var blobs = scope.ServiceProvider.GetRequiredService<BlobVideoStorage>();
                var expired = await db.UploadSessions.Where(x => x.ExpiresUtc <= DateTimeOffset.UtcNow &&
                        x.Status != UploadStatus.Finalized && x.Status != UploadStatus.Expired)
                    .ToListAsync(stoppingToken);
                foreach (var session in expired)
                {
                    try
                    {
                        await blobs.DeleteAsync(blobs.TemporaryContainerName, session.TempBlobName, stoppingToken);
                        session.Status = UploadStatus.Expired;
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    { logger.LogWarning("Bereinigung einer abgelaufenen Upload-Sitzung fehlgeschlagen ({ErrorType}).", e.GetType().Name); }
                }
                await db.SaveChangesAsync(stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            { logger.LogError("Uploadbereinigung fehlgeschlagen ({ErrorType}).", e.GetType().Name); }
            await Task.Delay(TimeSpan.FromHours(6), stoppingToken);
        }
    }
}
