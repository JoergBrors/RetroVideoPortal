using Microsoft.Extensions.Diagnostics.HealthChecks;
using RetroVideoPortal.Infrastructure.Persistence;
using Azure.Data.Tables;
using Azure.Storage.Blobs;

namespace RetroVideoPortal.Web.Diagnostics;

public sealed class PortalDatabaseHealthCheck(PortalDbContext db, BlobServiceClient blobs, TableServiceClient tables) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            if (!await db.Database.CanConnectAsync(cancellationToken)) return HealthCheckResult.Unhealthy("SQLite nicht erreichbar");
            await blobs.GetPropertiesAsync(cancellationToken: cancellationToken);
            await tables.GetPropertiesAsync(cancellationToken);
            return HealthCheckResult.Healthy("SQLite, Blob und Table Storage erreichbar");
        }
        catch { return HealthCheckResult.Unhealthy("SQLite oder Storage nicht erreichbar"); }
    }
}
