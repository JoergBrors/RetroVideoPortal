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
                var expired = await UploadSessionQueries.GetExpiredAsync(db, DateTimeOffset.UtcNow, stoppingToken);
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

public static class UploadSessionQueries
{
    public static async Task<long> SumActiveBytesAsync(PortalDbContext db, string ownerId, DateTimeOffset now, CancellationToken ct = default)
    {
        // SQLite cannot translate ordering/comparison operators for DateTimeOffset. Load only this owner's
        // sessions, then evaluate expiry and enum status in .NET.
        var sessions = await db.UploadSessions.AsNoTracking().Where(x => x.OwnerId == ownerId).ToListAsync(ct);
        return sessions.Where(x => x.ExpiresUtc > now && x.Status != UploadStatus.Finalized)
            .Sum(x => x.SizeBytes);
    }

    public static async Task<List<UploadSessionEntity>> GetExpiredAsync(PortalDbContext db, DateTimeOffset now, CancellationToken ct = default)
    {
        // Keep DateTimeOffset and enum comparisons out of the SQLite expression tree.
        var sessions = await db.UploadSessions.ToListAsync(ct);
        return sessions.Where(x => x.ExpiresUtc <= now && x.Status is not (UploadStatus.Finalized or UploadStatus.Expired)).ToList();
    }
}
