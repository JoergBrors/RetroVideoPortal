using Azure.Storage.Blobs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using RetroVideoPortal.Infrastructure.Storage;
using Xunit;

namespace RetroVideoPortal.Tests;

public sealed class BlobVideoStorageSasTests
{
    [Fact]
    public void UploadSasIsBlobScopedWriteOnlyHttpsAndShortLived()
    {
        var storage = CreateStorage(uploadMinutes: 30, maxMinutes: 120, https: true);
        var now = DateTimeOffset.UtcNow;
        var uri = storage.CreateWriteSas("random-upload-id/source.mp4", now, now, out var expires);
        var query = Query(uri);

        Assert.EndsWith("/video-uploads/random-upload-id/source.mp4", uri.AbsolutePath, StringComparison.Ordinal);
        Assert.Equal("b", query["sr"]);
        Assert.Equal("cw", query["sp"]);
        Assert.Equal("https", query["spr"]);
        Assert.InRange((expires - now).TotalMinutes, 29, 31);
        Assert.DoesNotContain("r", query["sp"]!);
        Assert.DoesNotContain("d", query["sp"]!);
        Assert.DoesNotContain("l", query["sp"]!);
    }

    [Fact]
    public void UploadSasRenewalCannotExceedMaximumLifetimeFromSessionCreation()
    {
        var storage = CreateStorage(uploadMinutes: 30, maxMinutes: 120);
        var created = DateTimeOffset.UtcNow.AddMinutes(-90);
        var now = DateTimeOffset.UtcNow;

        _ = storage.CreateWriteSas("id/source.mp4", now, created, out var expires);
        Assert.InRange((expires - created).TotalMinutes, 119, 121);
        Assert.Throws<InvalidOperationException>(() =>
            storage.CreateWriteSas("id/source.mp4", created.AddMinutes(121), created, out _));
    }

    [Fact]
    public void PlaybackAndDownloadSasAreReadOnlyForFinalizedBlob()
    {
        var storage = CreateStorage();
        var expiry = DateTimeOffset.UtcNow.AddHours(1);
        var playback = Query(storage.CreateReadSas("id/version-001.mp4", expiry, out _));
        var download = Query(storage.CreateDownloadSas("id/version-001.mp4", expiry, out _));

        Assert.Equal("b", playback["sr"]);
        Assert.Equal("r", playback["sp"]);
        Assert.Equal("https", playback["spr"]);
        Assert.Equal("b", download["sr"]);
        Assert.Equal("r", download["sp"]);
        Assert.Equal("attachment", download["rscd"]);
    }

    private static BlobVideoStorage CreateStorage(int uploadMinutes = 30, int maxMinutes = 120, bool https = true)
    {
        var values = new Dictionary<string, string?>
        {
            ["Storage:Containers:Uploads"] = "video-uploads",
            ["Storage:Containers:Finalized"] = "video-finalized",
            ["Storage:Sas:UploadLifetimeMinutes"] = uploadMinutes.ToString(),
            ["Storage:Sas:UploadMaximumLifetimeMinutes"] = maxMinutes.ToString(),
            ["Storage:Sas:RequireHttps"] = https.ToString()
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var service = new BlobServiceClient("UseDevelopmentStorage=true");
        return new BlobVideoStorage(service, configuration, NullLogger<BlobVideoStorage>.Instance);
    }

    private static Dictionary<string, string> Query(Uri uri) => uri.Query.TrimStart('?').Split('&')
        .Select(pair => pair.Split('=', 2))
        .ToDictionary(parts => Uri.UnescapeDataString(parts[0]), parts => Uri.UnescapeDataString(parts.Length > 1 ? parts[1] : ""),
            StringComparer.OrdinalIgnoreCase);
}
