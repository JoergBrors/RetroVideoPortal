using Azure;
using Microsoft.Extensions.Configuration;

namespace RetroVideoPortal.Infrastructure.Storage;

public enum HlsState { Disabled, Pending, Ready, Failed }

/// <summary>Lesezugriff des Portals auf die HLS-Ablage. Derzeit nur für den lokalen Storage.</summary>
public sealed class HlsService(BlobVideoStorage blobs, IConfiguration configuration)
{
    public bool Enabled { get; } = configuration.GetValue("Hls:Enabled", false) &&
        !string.Equals(configuration["Storage:AuthMode"], "Entra", StringComparison.OrdinalIgnoreCase);

    public async Task<HlsState> GetStateAsync(string videoBlobName, CancellationToken ct = default)
    {
        if (!Enabled) return HlsState.Disabled;
        var container = blobs.GetContainer(HlsLayout.ContainerFor(videoBlobName));
        if (await container.GetBlobClient(HlsLayout.MasterPlaylist).ExistsAsync(ct)) return HlsState.Ready;
        return await container.GetBlobClient(HlsLayout.FailedMarker).ExistsAsync(ct) ? HlsState.Failed : HlsState.Pending;
    }

    /// <summary>
    /// Playlist für den Player. Die Container-SAS ist nur lesend, gilt für genau diesen Film und läuft
    /// nach Videolänge plus Reserve ab, spätestens mit der Freigabe. Ein Widerruf wirkt nicht rückwirkend auf sie.
    /// </summary>
    public async Task<string?> ReadPlaylistAsync(string videoBlobName, string path, DateTimeOffset shareExpiresUtc, CancellationToken ct = default)
    {
        if (!Enabled || !HlsLayout.IsPlaylistPath(path)) return null;
        var name = HlsLayout.ContainerFor(videoBlobName);
        var container = blobs.GetContainer(name);
        try
        {
            var text = (await container.GetBlobClient(path).DownloadContentAsync(ct)).Value.Content.ToString();
            if (path == HlsLayout.MasterPlaylist) return text;
            var now = DateTimeOffset.UtcNow;
            var lifetime = TimeSpan.FromTicks(Math.Min((HlsLayout.Duration(text) * 1.5 + TimeSpan.FromMinutes(15)).Ticks, TimeSpan.FromHours(6).Ticks));
            var expires = new[] { now + lifetime, shareExpiresUtc }.Min();
            if (expires <= now) return null;
            return HlsLayout.SignVariant(text, path[..path.IndexOf('/')], blobs.CreateContainerReadSas(name, expires));
        }
        catch (RequestFailedException e) when (e.Status == 404) { return null; }
    }
}
