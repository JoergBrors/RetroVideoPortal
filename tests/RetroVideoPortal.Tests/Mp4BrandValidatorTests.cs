using System.Buffers.Binary;
using System.Text;
using RetroVideoPortal.Infrastructure.Storage;
using Xunit;

namespace RetroVideoPortal.Tests;

public sealed class Mp4BrandValidatorTests
{
    [Theory]
    [InlineData("isom")]
    [InlineData("iso2")]
    [InlineData("mp41")]
    [InlineData("mp42")]
    [InlineData("avc1")]
    public void AcceptsSupportedMp4Brands(string brand) =>
        Assert.Equal(brand, Mp4BrandValidator.Validate(Ftyp(brand)));

    [Theory]
    [InlineData("qt  ")]
    [InlineData("3gp4")]
    public void RejectsQuickTimeAndUnknownBrands(string brand) =>
        Assert.Throws<InvalidDataException>(() => Mp4BrandValidator.Validate(Ftyp(brand)));

    [Fact]
    public void RejectsMissingOrTruncatedFileTypeBox()
    {
        Assert.Throws<InvalidDataException>(() => Mp4BrandValidator.Validate([]));
        Assert.Throws<InvalidDataException>(() => Mp4BrandValidator.Validate(Encoding.ASCII.GetBytes("\0\0\0\x10ftyp")));
    }

    [Fact]
    public void FindsFileTypeBoxAfterAValidLeadingBox()
    {
        var firstBox = new byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(firstBox, 8);
        Encoding.ASCII.GetBytes("free").CopyTo(firstBox, 4);
        Assert.Equal("mp42", Mp4BrandValidator.Validate(firstBox.Concat(Ftyp("mp42")).ToArray()));
    }

    private static byte[] Ftyp(string brand)
    {
        var data = new byte[16];
        BinaryPrimitives.WriteUInt32BigEndian(data, 16);
        Encoding.ASCII.GetBytes("ftyp").CopyTo(data, 4);
        Encoding.ASCII.GetBytes(brand).CopyTo(data, 8);
        Encoding.ASCII.GetBytes("isom").CopyTo(data, 12);
        return data;
    }
}
