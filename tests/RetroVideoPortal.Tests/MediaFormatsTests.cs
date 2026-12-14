using RetroVideoPortal.Infrastructure.Storage;
using Xunit;

namespace RetroVideoPortal.Tests;

public sealed class MediaFormatsTests
{
    [Fact]
    public void WmvNeedsTheAsfSignature()
    {
        byte[] asf = [0x30, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11, 0xA6, 0xD9, 0x00, 0xAA, 0x00, 0x62, 0xCE, 0x6C];
        Assert.Equal("asf ", MediaFormats.Validate("film.WMV", asf));
        Assert.Throws<InvalidDataException>(() => MediaFormats.Validate("film.wmv", new byte[32]));
        Assert.Equal("video/x-ms-wmv", MediaFormats.ContentType("id/version-001.wmv"));
        Assert.Equal("video/mp4", MediaFormats.ContentType("id/version-001.mp4"));
    }
}
