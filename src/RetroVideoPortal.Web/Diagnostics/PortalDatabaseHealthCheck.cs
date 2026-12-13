using Microsoft.Extensions.Diagnostics.HealthChecks;
using RetroVideoPortal.Infrastructure.Persistence;
using Azure.Data.Tables;
using Azure.Storage.Blobs;

namespace RetroVideoPortal.Web.Diagnostics;

public sealed class PortalDatabaseHealthCheck(PortalDbContext db, BlobServiceClient blobs, TableServiceClient tables, IConfiguration configuration) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var dependency = "Datenbank";
        try
        {
            if (!await db.Database.CanConnectAsync(cancellationToken)) return HealthCheckResult.Unhealthy("SQLite nicht erreichbar");
            if (string.Equals(configuration["Storage:AuthMode"], "Entra", StringComparison.OrdinalIgnoreCase))
            {
                dependency = "Azure Blob Storage";
                var uploadContainer = configuration["Storage:Containers:Uploads"] ?? "video-temp";
                if (!(await blobs.GetBlobContainerClient(uploadContainer).ExistsAsync(cancellationToken)).Value)
                    return HealthCheckResult.Unhealthy("Upload-Container nicht erreichbar");
                dependency = "Azure Table Storage";
                await foreach (var _ in tables.GetTableClient("Videos").QueryAsync<Azure.Data.Tables.TableEntity>(maxPerPage: 1, cancellationToken: cancellationToken)) break;
            }
            else
            {
                dependency = "Azurite Blob Storage";
                await blobs.GetPropertiesAsync(cancellationToken: cancellationToken);
                dependency = "Azurite Table Storage";
                await tables.GetPropertiesAsync(cancellationToken);
            }
            return HealthCheckResult.Healthy("SQLite, Blob und Table Storage erreichbar");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            var kind = exception is Azure.RequestFailedException requestFailed
                ? $"HTTP {requestFailed.Status} / {requestFailed.ErrorCode ?? "Azure-Fehler"}"
                : exception.GetType().Name;
            return HealthCheckResult.Unhealthy($"{dependency} nicht erreichbar ({kind}). Zugangsdaten, Berechtigungen und Netzwerk prüfen.");
        }
    }
}
