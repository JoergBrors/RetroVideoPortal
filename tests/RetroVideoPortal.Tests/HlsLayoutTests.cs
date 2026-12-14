using RetroVideoPortal.Infrastructure.Storage;
using Xunit;

namespace RetroVideoPortal.Tests;

public sealed class HlsLayoutTests
{
    [Fact]
    public void VariantEntriesGetAbsoluteSignedUrls()
    {
        var signed = HlsLayout.SignVariant("#EXTM3U\n#EXT-X-MAP:URI=\"init.mp4\"\n#EXTINF:4.000000,\nseg00000.m4s\n", "r720",
            new Uri("http://localhost:11000/devstoreaccount1/hls-abc?sig=test"));
        Assert.Contains("URI=\"http://localhost:11000/devstoreaccount1/hls-abc/r720/init.mp4?sig=test\"", signed);
        Assert.Contains("\nhttp://localhost:11000/devstoreaccount1/hls-abc/r720/seg00000.m4s?sig=test", signed);
    }

    [Fact]
    public void ForeignEntriesAndPathsAreRejected()
    {
        Assert.Throws<InvalidDataException>(() => HlsLayout.SignVariant("https://evil.example/x.m4s", "r720", new Uri("http://localhost/c?sig=1")));
        Assert.False(HlsLayout.IsPlaylistPath("../secrets"));
        Assert.False(HlsLayout.IsPlaylistPath("r720/seg00000.m4s"));
        Assert.True(HlsLayout.IsPlaylistPath("r720/index.m3u8"));
    }

    [Fact]
    public void ContainerNameIsValidAndDurationIsSummed()
    {
        Assert.Matches("^hls-[0-9a-f]{32}$", HlsLayout.ContainerFor("abc/version-001.mp4"));
        Assert.Equal(TimeSpan.FromSeconds(6.5), HlsLayout.Duration("#EXTINF:4.0,\na\n#EXTINF:2.5,\nb"));
    }
}
