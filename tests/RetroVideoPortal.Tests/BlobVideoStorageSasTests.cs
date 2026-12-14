using Azure.Storage.Blobs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using RetroVideoPortal.Infrastructure.Storage;
using Xunit;

namespace RetroVideoPortal.Tests;

public sealed class BlobVideoStorageSasTests
{
    [Fact]
    public async Task UploadSasIsBlobScopedWriteOnlyHttpsAndShortLived()
    {
        var storage = CreateStorage(uploadMinutes: 30, maxMinutes: 120, https: true);
        var now = DateTimeOffset.UtcNow;
        var expires = DateTimeOffset.MinValue;
        var uri = await storage.CreateWriteSasAsync("random-upload-id/source.mp4", now, now, value => expires = value);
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
    public async Task UploadSasRenewalCannotExceedMaximumLifetimeFromSessionCreation()
    {
        var storage = CreateStorage(uploadMinutes: 30, maxMinutes: 120);
        var created = DateTimeOffset.UtcNow.AddMinutes(-90);
        var now = DateTimeOffset.UtcNow;
        var expires = DateTimeOffset.MinValue;

        _ = await storage.CreateWriteSasAsync("id/source.mp4", now, created, value => expires = value);
        Assert.InRange((expires - created).TotalMinutes, 119, 121);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            storage.CreateWriteSasAsync("id/source.mp4", created.AddMinutes(121), created, _ => { }));
    }

    [Fact]
    public async Task PlaybackAndDownloadSasAreReadOnlyForFinalizedBlob()
    {
        var storage = CreateStorage();
        var expiry = DateTimeOffset.UtcNow.AddHours(1);
        var playback = Query(await storage.CreateReadSasAsync("id/version-001.mp4", expiry, _ => { }));
        var download = Query(await storage.CreateDownloadSasAsync("id/version-001.mp4", expiry, _ => { }));

        Assert.Equal("b", playback["sr"]);
        Assert.Equal("r", playback["sp"]);
        Assert.Equal("https", playback["spr"]);
        Assert.Equal("b", download["sr"]);
        Assert.Equal("r", download["sp"]);
        Assert.Equal("attachment", download["rscd"]);
    }

    [Fact]
    public async Task DownloadSasCarriesOriginalFileNameInSignedContentDisposition()
    {
        var storage = CreateStorage();
        var expiry = DateTimeOffset.UtcNow.AddHours(1);
        var download = Query(await storage.CreateDownloadSasAsync("id/version-001.mp4", expiry, _ => { }, default, "Urlaub \"Ölberg\".mp4"));

        Assert.Equal("attachment; filename=\"Urlaub _lberg.mp4\"; filename*=UTF-8''Urlaub%20%C3%96lberg.mp4", download["rscd"]);
    }

    [Theory]
    [InlineData(null, "attachment")]
    [InlineData("", "attachment")]
    [InlineData("../\u0001", "attachment")]
    [InlineData("it's (1).mp4", "attachment; filename=\"it's (1).mp4\"; filename*=UTF-8''it%27s%20%281%29.mp4")]
    public void AttachmentDispositionIsSanitized(string? fileName, string expected)
        => Assert.Equal(expected, BlobVideoStorage.AttachmentDisposition(fileName));

    [Fact]
    public async Task MinimumReadSasLifetimeStillProducesAValidSas()
    {
        var storage = CreateStorage(extra: new() { ["Storage:Sas:PlaybackLifetimeMinutes"] = "1", ["Storage:Sas:DownloadLifetimeMinutes"] = "1" });
        var expiry = DateTimeOffset.UtcNow.AddHours(1);
        var expires = DateTimeOffset.MinValue;
        _ = await storage.CreateReadSasAsync("id/version-001.mp4", expiry, value => expires = value);
        Assert.True(expires > DateTimeOffset.UtcNow);
        _ = await storage.CreateDownloadSasAsync("id/version-001.mp4", expiry, _ => { });
    }

    [Fact]
    public async Task AzurePublicEndpointWithLocalSigningIsRejectedInsteadOfIssuingAnUnusableSas()
    {
        var storage = CreateStorage(extra: new() { ["Storage:PublicBlobEndpoint"] = "https://account.blob.core.windows.net/" });
        var now = DateTimeOffset.UtcNow;
        await Assert.ThrowsAsync<InvalidOperationException>(() => storage.CreateWriteSasAsync("id/source.mp4", now, now, _ => { }));
        var local = CreateStorage(extra: new() { ["Storage:PublicBlobEndpoint"] = "http://localhost:11000" });
        Assert.Equal(11000, (await local.CreateWriteSasAsync("id/source.mp4", now, now, _ => { })).Port);
    }

    private static BlobVideoStorage CreateStorage(int uploadMinutes = 30, int maxMinutes = 120, bool https = true, Dictionary<string, string?>? extra = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["Storage:Containers:Uploads"] = "video-uploads",
            ["Storage:Containers:Finalized"] = "video-finalized",
            ["Storage:Sas:UploadLifetimeMinutes"] = uploadMinutes.ToString(),
            ["Storage:Sas:UploadMaximumLifetimeMinutes"] = maxMinutes.ToString(),
            ["Storage:Sas:RequireHttps"] = https.ToString()
        };
        foreach (var (key, value) in extra ?? []) values[key] = value;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var service = new BlobServiceClient("UseDevelopmentStorage=true");
        return new BlobVideoStorage(service, configuration, NullLogger<BlobVideoStorage>.Instance);
    }

    private static Dictionary<string, string> Query(Uri uri) => uri.Query.TrimStart('?').Split('&')
        .Select(pair => pair.Split('=', 2))
        .ToDictionary(parts => Uri.UnescapeDataString(parts[0]), parts => Uri.UnescapeDataString(parts.Length > 1 ? parts[1].Replace('+', ' ') : ""),
            StringComparer.OrdinalIgnoreCase);
}

public sealed class VideoThumbnailTests
{
    [Theory]
    [InlineData("id/version-001.mp4", "id/version-001.thumb.jpg")]
    [InlineData("owner/video.mp4", "owner/video.thumb.jpg")]
    [InlineData("a.b/noext", "a.b/noext.thumb.jpg")]
    public void BlobNameIsDerivedFromVideoBlob(string video, string expected)
        => Assert.Equal(expected, RetroVideoPortal.Infrastructure.Storage.VideoThumbnails.BlobNameFor(video));

    [Fact]
    public void OnlyBoundedJpegSignaturesAreAccepted()
    {
        var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 0xFF, 0xD9 };
        Assert.True(RetroVideoPortal.Infrastructure.Storage.VideoThumbnails.IsJpeg(jpeg));
        Assert.False(RetroVideoPortal.Infrastructure.Storage.VideoThumbnails.IsJpeg(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0, 0 }));
        Assert.False(RetroVideoPortal.Infrastructure.Storage.VideoThumbnails.IsJpeg(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }));
        Assert.False(RetroVideoPortal.Infrastructure.Storage.VideoThumbnails.IsJpeg(new byte[RetroVideoPortal.Infrastructure.Storage.VideoThumbnails.MaxBytes + 1]));
        Assert.False(RetroVideoPortal.Infrastructure.Storage.VideoThumbnails.IsJpeg([]));
    }
}
