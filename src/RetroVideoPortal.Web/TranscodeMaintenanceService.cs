using System.Text.Json;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Storage;
using RetroVideoPortal.Infrastructure.Workers;

namespace RetroVideoPortal.Web;

/// <summary>
/// Registrierungscode für den mitgelieferten Worker, Nachholen fehlender Jobs (Recovery) und Entfernen
/// der HLS-Container gelöschter Videos.
/// </summary>
public sealed class TranscodeMaintenanceService(WorkerRegistry registry, TranscodeJobQueue queue, TranscodePublisher publisher,
    BlobVideoStorage blobs, TranscodeSettingsService settings, BlobServiceClient service, IConfiguration config, ILogger<TranscodeMaintenanceService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        do
        {
            await RunSafelyAsync("Bootstrap", BootstrapAsync, stoppingToken);
            await RunSafelyAsync("Recovery", ScanAsync, stoppingToken);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RunSafelyAsync(string step, Func<CancellationToken, Task> action, CancellationToken ct)
    {
        try { await action(ct); }
        catch (Exception e) when (!ct.IsCancellationRequested) { logger.LogWarning("Transcode.MaintenanceFailed Step {Step} Error {Error}", step, e.GetType().Name); }
    }

    private async Task BootstrapAsync(CancellationToken ct)
    {
        if (config["Workers:BootstrapFile"] is not { Length: > 0 } path) return;
        var ticket = await registry.EnsureLocalAsync("Docker-Worker", File.Exists(path), TimeSpan.FromMinutes(30), ct);
        if (ticket is null) return;
        var temporary = path + ".tmp";
        await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(new { ticket.WorkerId, ticket.Code }), ct);
        // Portal und Worker laufen im Container unter derselben unprivilegierten Benutzerkennung.
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(temporary, path, overwrite: true);
        logger.LogInformation("Transcode.BootstrapCodeIssued");
    }

    private async Task ScanAsync(CancellationToken ct)
    {
        var source = blobs.GetContainer(blobs.VideoContainerName);
        // Ohne Quellcontainer wird nichts angelegt oder gelöscht.
        if (!await source.ExistsAsync(ct)) return;
        var identity = WorkerStorage.Identity(config);
        var wanted = new HashSet<string>(StringComparer.Ordinal);
        await foreach (var blob in source.GetBlobsAsync(cancellationToken: ct))
        {
            var wmv = MediaFormats.IsWmv(blob.Name);
            if (!wmv && !blob.Name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) continue;
            var name = HlsLayout.ContainerFor(blob.Name);
            wanted.Add(name);
            var output = blobs.GetContainer(await blobs.ResolveHlsContainerAsync(blob.Name, HlsLayout.CurrentPointer, ct));
            if (await output.GetBlobClient(HlsLayout.MasterPlaylist).ExistsAsync(ct) ||
                await blobs.GetContainer(name).GetBlobClient(HlsLayout.FailedMarker).ExistsAsync(ct)) continue;
            var type = wmv && !await blobs.GetContainer(await blobs.ResolveHlsContainerAsync(blob.Name, HlsLayout.PlayablePointer, ct))
                .GetBlobClient(MediaFormats.PlayableCopy).ExistsAsync(ct) ? "mp4" : "hls";
            var etag = (await source.GetBlobClient(blob.Name).GetPropertiesAsync(cancellationToken: ct)).Value.ETag.ToString();
            var (snapshot, version) = settings.Snapshot();
            var job = await queue.EnqueueAsync("", "", blob.Name, etag, identity, ct, snapshot, type, version);
            if (job.State == TranscodeJobState.Failed)
            {
                await blobs.GetContainer(name).CreateIfNotExistsAsync(PublicAccessType.None,
                    new Dictionary<string, string> { [HlsLayout.SourceMetadata] = Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(blob.Name)) }, ct);
                await publisher.MarkFailedAsync(blob.Name, ct);
            }
        }
        // Gelöschte Videos: nur selbst erzeugte Container (Präfix und Kennzeichnung) entfernen.
        await foreach (var item in service.GetBlobContainersAsync(BlobContainerTraits.Metadata, BlobContainerStates.None, HlsLayout.ContainerPrefix, ct))
        {
            if (item.Properties.Metadata?.TryGetValue(HlsLayout.SourceMetadata, out var hex) != true) continue;
            var sourceBlob = System.Text.Encoding.UTF8.GetString(Convert.FromHexString(hex!));
            if (wanted.Contains(HlsLayout.ContainerFor(sourceBlob))) continue;
            await service.DeleteBlobContainerAsync(item.Name, cancellationToken: ct);
            logger.LogInformation("Hls.Removed {Container}", item.Name);
        }
    }
}
