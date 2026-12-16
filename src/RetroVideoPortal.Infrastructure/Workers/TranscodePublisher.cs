using System.Text;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Storage;

namespace RetroVideoPortal.Infrastructure.Workers;

public sealed record TranscodeCredentials(Uri SourceUrl, Uri OutputUrl, DateTimeOffset ExpiresUtc);

/// <summary>Portalseite eines Auftrags: eng begrenzte SAS ausgeben, Ausgabe prüfen und erst dann veröffentlichen.</summary>
public sealed class TranscodePublisher(TranscodeJobQueue queue, BlobVideoStorage blobs, TranscodeSettingsService settings, IConfiguration configuration, ILogger<TranscodePublisher> logger)
{
    private static string OutputContainer(TranscodeJob job) => HlsLayout.GenerationContainerFor(job.SourceBlob, job.OutputGeneration);

    public async Task<TranscodeCredentials?> CredentialsAsync(string jobId, WorkerRecord worker, long token, CancellationToken ct)
    {
        if (await queue.GetHeldAsync(jobId, worker.WorkerId, token, ct) is not { } job) return null;
        var azure = job.StorageIdentity.StartsWith("azure:", StringComparison.Ordinal);
        // Der lokale Emulator ist von außen nur über einen eigens eingetragenen Übertragungsendpunkt erreichbar;
        // docker-interne und Loopback-Adressen gehen nie an externe Worker.
        Uri? transfer = null;
        if (!azure && !worker.IsLocal && (transfer = TransferEndpoint(configuration, settings.Current)) is null) return null;
        if (!await blobs.GetVideoClient(job.SourceBlob).ExistsAsync(ct))
        {
            await queue.FailAsync(jobId, worker.WorkerId, token, "SourceMissing", retry: false, ct);
            return null;
        }
        var metadata = new Dictionary<string, string> { [HlsLayout.SourceMetadata] = Convert.ToHexString(Encoding.UTF8.GetBytes(job.SourceBlob)) };
        foreach (var name in new[] { HlsLayout.ContainerFor(job.SourceBlob), OutputContainer(job) })
            await blobs.GetContainer(name).CreateIfNotExistsAsync(PublicAccessType.None, metadata, ct);
        var expires = DateTimeOffset.UtcNow.AddMinutes(settings.EffectiveJobTimeoutMinutes() + 15);
        var (source, output) = await blobs.CreateTranscodeSasAsync(job.SourceBlob, OutputContainer(job), expires, transfer, ct);
        return new(source, output, expires);
    }

    /// <summary>Die Einstellung aus der Oberfläche hat Vorrang vor der Umgebung (Workers:TransferEndpoint).</summary>
    public static Uri? TransferEndpoint(IConfiguration configuration, TranscodeSettings settings) =>
        TransferAddress.Parse(settings.TransferEndpoint is { Length: > 0 } custom ? custom : configuration["Workers:TransferEndpoint"]);

    public async Task WriteStatusAsync(TranscodeJob job, CancellationToken ct)
    {
        if (job.Stage is not ("mp4" or "hls")) return;
        try { await WriteAsync(job.SourceBlob, HlsLayout.StatusBlob, $"{job.Stage} {job.Progress}", ct); }
        catch (RequestFailedException e) { logger.LogWarning("Transcode.StatusNotWritten Status {Status}", e.Status); }
    }

    /// <summary>Entfernt die Fehlermarke, damit ein erneuter Versuch nicht sofort wieder als fehlgeschlagen gilt.</summary>
    public Task ClearFailedAsync(string sourceBlob, CancellationToken ct) =>
        blobs.GetContainer(HlsLayout.ContainerFor(sourceBlob)).GetBlobClient(HlsLayout.FailedMarker).DeleteIfExistsAsync(cancellationToken: ct);

    public Task MarkFailedAsync(string sourceBlob, CancellationToken ct) => WriteAsync(sourceBlob, HlsLayout.FailedMarker, "JobFailed", ct);

    /// <summary>Prüft die Ausgabe vollständig und schaltet erst danach den Zeiger um.</summary>
    public async Task<bool> PublishAsync(TranscodeJob job, CancellationToken ct)
    {
        var name = OutputContainer(job);
        var output = blobs.GetContainer(name);
        var found = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            await foreach (var blob in output.GetBlobsAsync(cancellationToken: ct))
                if (blob.Properties.ContentLength > 0) found.Add(blob.Name);
            // Einzelbilder werden nicht veröffentlicht: die KI-Analyse holt sie aus dem privaten Ausgabecontainer.
            if (job.JobType == "frames") return found.Contains("manifest.json");
            if (job.JobType == "mp4")
            {
                if (!found.Contains(MediaFormats.PlayableCopy)) return false;
                await CopyThumbnailAsync(job, output, found, ct);
                await WriteAsync(job.SourceBlob, HlsLayout.PlayablePointer, name, ct);
                // Danach folgen die Qualitätsstufen.
                await queue.EnqueueAsync(job.VideoVersionId, job.OwnerId, job.SourceBlob, job.SourceETag, job.StorageIdentity, ct, job.ConfigurationSnapshot, "hls", job.ConfigurationVersion);
            }
            else
            {
                if (!await IsCompleteAsync(output, found, ct)) return false;
                await CopyThumbnailAsync(job, output, found, ct);
                await WriteAsync(job.SourceBlob, HlsLayout.CurrentPointer, name, ct);
            }
        }
        catch (RequestFailedException e) when (e.Status == 404) { return false; }
        logger.LogInformation("Transcode.Published JobId {JobId} JobType {JobType} Attempt {Attempt}", job.JobId, job.JobType, job.Attempt);
        return true;
    }

    private static async Task<bool> IsCompleteAsync(BlobContainerClient output, HashSet<string> found, CancellationToken ct)
    {
        if (!found.Contains(HlsLayout.MasterPlaylist)) return false;
        var variants = Entries(await ReadAsync(output, HlsLayout.MasterPlaylist, ct)).ToList();
        if (variants.Count == 0) return false;
        foreach (var variant in variants)
        {
            if (!HlsLayout.IsPlaylistPath(variant) || !found.Contains(variant)) return false;
            var folder = variant[..(variant.IndexOf('/') + 1)];
            var segments = Entries(await ReadAsync(output, variant, ct)).ToList();
            if (segments.Count == 0 || !found.Contains(folder + "init.mp4") || segments.Any(x => !found.Contains(folder + x))) return false;
        }
        return true;
    }

    private static IEnumerable<string> Entries(string playlist) =>
        playlist.ReplaceLineEndings("\n").Split('\n').Where(line => line.Length > 0 && line[0] != '#');

    private static async Task<string> ReadAsync(BlobContainerClient container, string name, CancellationToken ct) =>
        (await container.GetBlobClient(name).DownloadContentAsync(ct)).Value.Content.ToString();

    // Der Worker darf nicht in den Videocontainer schreiben; das Portal übernimmt das kleine, geprüfte Vorschaubild.
    private async Task CopyThumbnailAsync(TranscodeJob job, BlobContainerClient output, HashSet<string> found, CancellationToken ct)
    {
        if (!found.Contains(HlsLayout.Thumbnail) || await blobs.ReadThumbnailAsync(job.SourceBlob, ct) is not null) return;
        var blob = output.GetBlobClient(HlsLayout.Thumbnail);
        if ((await blob.GetPropertiesAsync(cancellationToken: ct)).Value.ContentLength > 1024 * 1024) return;
        var bytes = (await blob.DownloadContentAsync(ct)).Value.Content.ToArray();
        if (VideoThumbnails.IsJpeg(bytes)) await blobs.SaveThumbnailAsync(job.SourceBlob, bytes, ct);
    }

    private Task WriteAsync(string sourceBlob, string name, string content, CancellationToken ct) =>
        blobs.GetContainer(HlsLayout.ContainerFor(sourceBlob)).GetBlobClient(name).UploadAsync(BinaryData.FromString(content),
            new BlobUploadOptions { HttpHeaders = new BlobHttpHeaders { ContentType = "text/plain" } }, ct);
}
