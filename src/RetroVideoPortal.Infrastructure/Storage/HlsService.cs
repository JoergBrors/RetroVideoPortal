using Azure;
using Microsoft.Extensions.Configuration;

namespace RetroVideoPortal.Infrastructure.Storage;

public enum HlsState { Disabled, Pending, Ready, Failed }

/// <param name="Final">Es ändert sich nichts mehr (fertig oder fehlgeschlagen).</param>
public sealed record ConversionStatus(string Text, int? Percent, bool Final);

/// <summary>Lesezugriff des Portals auf die HLS-Ablage im gewählten Storage.</summary>
public sealed class HlsService(BlobVideoStorage blobs, IConfiguration configuration)
{
    public bool Enabled { get; } = configuration.GetValue("Hls:Enabled", false);

    public async Task<HlsState> GetStateAsync(string videoBlobName, CancellationToken ct = default)
    {
        if (!Enabled) return HlsState.Disabled;
        var output = blobs.GetContainer(await blobs.ResolveHlsContainerAsync(videoBlobName, HlsLayout.CurrentPointer, ct));
        if (await output.GetBlobClient(HlsLayout.MasterPlaylist).ExistsAsync(ct)) return HlsState.Ready;
        var container = blobs.GetContainer(HlsLayout.ContainerFor(videoBlobName));
        return await container.GetBlobClient(HlsLayout.FailedMarker).ExistsAsync(ct) ? HlsState.Failed : HlsState.Pending;
    }

    public async Task<ConversionStatus> GetConversionAsync(string videoBlobName, CancellationToken ct = default)
    {
        var state = await GetStateAsync(videoBlobName, ct);
        var wmv = MediaFormats.IsWmv(videoBlobName);
        if (state == HlsState.Ready) return new("Adaptives Streaming bereit", null, true);
        var playable = !wmv || await HasPlayableCopyAsync(videoBlobName, ct);
        if (state == HlsState.Failed) return new(playable ? "Konvertierung fehlgeschlagen (nur MP4)" : "Konvertierung fehlgeschlagen (nur Download)", null, true);
        string? status = null;
        var age = TimeSpan.MaxValue;
        try
        {
            var content = (await blobs.GetContainer(HlsLayout.ContainerFor(videoBlobName)).GetBlobClient(HlsLayout.StatusBlob).DownloadContentAsync(ct)).Value;
            status = content.Content.ToString();
            age = DateTimeOffset.UtcNow - content.Details.LastModified;
        }
        catch (RequestFailedException e) when (e.Status == 404) { }
        var (text, percent) = HlsLayout.DescribeProgress(status, age, playable);
        return new(text, percent, false);
    }

    /// <summary>Ob die schnell erzeugte MP4 eines WMV-Films schon abspielbar ist.</summary>
    public async Task<bool> HasPlayableCopyAsync(string videoBlobName, CancellationToken ct = default) =>
        Enabled && await blobs.GetContainer(await blobs.ResolveHlsContainerAsync(videoBlobName, HlsLayout.PlayablePointer, ct)).GetBlobClient(MediaFormats.PlayableCopy).ExistsAsync(ct);

    /// <summary>
    /// Playlist für den Player. Die Container-SAS ist nur lesend, gilt für genau diesen Film und läuft
    /// nach Videolänge plus Reserve ab, spätestens mit der Freigabe. Ein Widerruf wirkt nicht rückwirkend auf sie.
    /// </summary>
    public async Task<string?> ReadPlaylistAsync(string videoBlobName, string path, DateTimeOffset shareExpiresUtc, CancellationToken ct = default)
    {
        if (!Enabled || !HlsLayout.IsPlaylistPath(path)) return null;
        var name = await blobs.ResolveHlsContainerAsync(videoBlobName, HlsLayout.CurrentPointer, ct);
        var container = blobs.GetContainer(name);
        try
        {
            var text = (await container.GetBlobClient(path).DownloadContentAsync(ct)).Value.Content.ToString();
            if (path == HlsLayout.MasterPlaylist) return text;
            var now = DateTimeOffset.UtcNow;
            var lifetime = TimeSpan.FromTicks(Math.Min((HlsLayout.Duration(text) * 1.5 + TimeSpan.FromMinutes(15)).Ticks, TimeSpan.FromHours(6).Ticks));
            var expires = new[] { now + lifetime, shareExpiresUtc }.Min();
            if (expires <= now) return null;
            return HlsLayout.SignVariant(text, path[..path.IndexOf('/')], await blobs.CreateContainerReadSasAsync(name, expires, ct));
        }
        catch (RequestFailedException e) when (e.Status == 404) { return null; }
    }
}
