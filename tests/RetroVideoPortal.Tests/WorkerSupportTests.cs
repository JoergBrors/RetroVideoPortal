using RetroVideoPortal.Infrastructure.Workers;
using Xunit;

namespace RetroVideoPortal.Tests;

public sealed class WorkerSupportTests
{
    [Fact]
    public void ProbeIgnoresCoverArtAndDetectsAudio()
    {
        var probe = MediaProbe.Parse("""
            {"streams":[{"codec_type":"video","width":500,"height":500,"disposition":{"attached_pic":1}},
                        {"codec_type":"video","width":640,"height":480,"disposition":{"attached_pic":0}},
                        {"codec_type":"audio"}],"format":{"duration":"12.5"}}
            """);
        Assert.Equal((640, 480, 12.5, true), (probe.Width, probe.Height, probe.DurationSeconds, probe.HasAudio));
    }

    [Fact]
    public void ProbeWithoutVideoIsRejectedAsBrokenFile()
    {
        Assert.Throws<InvalidDataException>(() => MediaProbe.Parse("""{"streams":[{"codec_type":"audio"}],"format":{}}"""));
        Assert.False(MediaProbe.Parse("""{"streams":[{"codec_type":"video","width":2,"height":2}],"format":{}}""").HasAudio);
    }

    [Fact]
    public void CacheKeyIgnoresSasAndQuoting()
    {
        var plain = SourceCache.Key(new Uri("http://azurite:10000/acc/videos/a.mp4?sig=1&se=2"), "\"0x1\"");
        Assert.Equal(plain, SourceCache.Key(new Uri("http://azurite:10000/acc/videos/a.mp4?sig=other"), "0x1"));
        Assert.NotEqual(plain, SourceCache.Key(new Uri("http://azurite:10000/acc/videos/a.mp4"), "0x2"));
        Assert.NotEqual(plain, SourceCache.Key(new Uri("http://azurite:10000/acc/videos/b.mp4"), "0x1"));
    }

    [Fact]
    public async Task CacheDownloadsOnceAndEvictsOldestUnusedFirst()
    {
        var directory = Directory.CreateTempSubdirectory("cache-test-").FullName;
        try
        {
            var cache = new SourceCache(directory, maxBytes: 150, TimeSpan.FromDays(1));
            var downloads = 0;
            Task Download(string path) { downloads++; return File.WriteAllBytesAsync(path, new byte[100]); }

            using (var first = await cache.AcquireAsync("a", ".mp4", Download, default)) Assert.False(first.WasCached);
            using (var again = await cache.AcquireAsync("a", ".mp4", Download, default)) Assert.True(again.WasCached);
            Assert.Equal(1, downloads);

            File.SetLastWriteTimeUtc(Path.Combine(directory, "a.mp4"), DateTime.UtcNow.AddHours(-1));
            using var busy = await cache.AcquireAsync("b", ".mp4", Download, default);
            Assert.False(File.Exists(Path.Combine(directory, "a.mp4")));
            Assert.True(File.Exists(busy.Path));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task FailedDownloadLeavesNoPartialFileAndCanBeRetried()
    {
        var directory = Directory.CreateTempSubdirectory("cache-test-").FullName;
        try
        {
            var cache = new SourceCache(directory, 1000, TimeSpan.FromDays(1));
            await Assert.ThrowsAsync<IOException>(() => cache.AcquireAsync("a", ".mp4", async path => { await File.WriteAllBytesAsync(path, [1]); throw new IOException(); }, default));
            Assert.Empty(Directory.GetFiles(directory));
            using var ok = await cache.AcquireAsync("a", ".mp4", path => File.WriteAllBytesAsync(path, [1, 2]), default);
            Assert.False(ok.WasCached);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
