using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Workers;
using Xunit;

namespace RetroVideoPortal.Tests;

public sealed class EncodingPlanTests
{
    private static readonly HlsProfile Profile = HlsProfile.Legacy;

    [Fact]
    public void NeverUpscalesAndKeepsLargestFirst()
    {
        var rungs = FfmpegArgs.SelectRungs(new(1280, 720, 60, true), Profile);
        Assert.Equal(["r720", "r480", "r360", "r240"], rungs.Select(r => r.Name));
        var tiny = FfmpegArgs.SelectRungs(new(320, 200, 5, true), Profile);
        Assert.Equal(["r240"], tiny.Select(r => r.Name));
        Assert.Equal(200, tiny[0].ScaledShortSide);
    }

    [Fact]
    public void PortraitSourcesScaleTheWidth()
    {
        var probe = new MediaProbe(720, 1280, 10, true);
        Assert.Equal("scale=360:-2", FfmpegArgs.Scale(probe, 360));
        Assert.Equal(["r720", "r480", "r360", "r240"], FfmpegArgs.SelectRungs(probe, Profile).Select(r => r.Name));
        Assert.Equal("scale=-2:360", FfmpegArgs.Scale(new(1280, 720, 10, true), 360));
    }

    [Fact]
    public void MultiRenditionDecodesOnceAndMapsEveryRung()
    {
        var probe = new MediaProbe(1920, 1080, 60, true);
        var rungs = FfmpegArgs.SelectRungs(probe, Profile);
        var args = FfmpegArgs.MultiRendition("in.mp4", probe, rungs, Profile, Encoders.Cpu, "/dev/dri/renderD128");
        Assert.Equal(1, args.Count(a => a == "-i"));
        var filter = args[Array.IndexOf(args, "-filter_complex") + 1];
        Assert.StartsWith("[0:V:0]split=5", filter);
        Assert.Equal(5, args.Count(a => a.StartsWith("[o")));
        Assert.Equal(5, args.Count(a => a == "0:a:0"));
        Assert.Equal("v:0,a:0,name:r1080 v:1,a:1,name:r720 v:2,a:2,name:r480 v:3,a:3,name:r360 v:4,a:4,name:r240", args[Array.IndexOf(args, "-var_stream_map") + 1]);
        Assert.Contains("-b:v:0", args);
        Assert.Equal("5000k", args[Array.IndexOf(args, "-b:v:0") + 1]);
        Assert.Equal("%v/index.m3u8", args[^1]);
    }

    [Fact]
    public void SourceWithoutAudioGetsNoAudioMapping()
    {
        var probe = new MediaProbe(1280, 720, 10, false);
        var args = FfmpegArgs.MultiRendition("in.mp4", probe, FfmpegArgs.SelectRungs(probe, Profile), Profile, Encoders.Cpu, "x");
        Assert.DoesNotContain("0:a:0", args);
        Assert.DoesNotContain("-c:a", args);
        Assert.DoesNotContain(",a:", args[Array.IndexOf(args, "-var_stream_map") + 1]);
    }

    [Fact]
    public void SingleRungSkipsTheSplitFilter()
    {
        var probe = new MediaProbe(320, 200, 10, true);
        var args = FfmpegArgs.MultiRendition("in.mp4", probe, FfmpegArgs.SelectRungs(probe, Profile), Profile, Encoders.Cpu, "x");
        Assert.DoesNotContain("split", args[Array.IndexOf(args, "-filter_complex") + 1]);
    }

    [Fact]
    public void HardwareEncodersUploadFramesAndInitialiseTheirDevice()
    {
        var probe = new MediaProbe(1280, 720, 10, true);
        var rungs = FfmpegArgs.SelectRungs(probe, Profile);
        var vaapi = FfmpegArgs.MultiRendition("in.mp4", probe, rungs, Profile, "h264_vaapi", "/dev/dri/renderD129");
        Assert.Contains("vaapi=va:/dev/dri/renderD129", vaapi);
        Assert.Contains("hwupload", vaapi[Array.IndexOf(vaapi, "-filter_complex") + 1]);
        var nvenc = FfmpegArgs.MultiRendition("in.mp4", probe, rungs, Profile, "h264_nvenc", "x");
        Assert.DoesNotContain("-init_hw_device", nvenc);
        Assert.DoesNotContain("hwupload", nvenc[Array.IndexOf(nvenc, "-filter_complex") + 1]);
        Assert.Contains("h264_nvenc", FfmpegArgs.TestEncode("h264_nvenc", "x"));
    }

    [Theory]
    [InlineData("auto", "h264_nvenc,h264_qsv", "h264_nvenc")]
    [InlineData("auto", "h264_amf,h264_vaapi", "h264_vaapi")]
    [InlineData("auto", "", "libx264")]
    [InlineData("h264_qsv", "h264_nvenc", "libx264")]
    [InlineData("h264_qsv", "h264_qsv", "h264_qsv")]
    [InlineData("libx264", "h264_nvenc", "libx264")]
    [InlineData("rm -rf", "h264_nvenc", "libx264")]
    [InlineData(null, "h264_videotoolbox", "h264_videotoolbox")]
    public void ChoiceFallsBackToCpuUnlessTheEncoderPassedItsTest(string? requested, string working, string expected) =>
        Assert.Equal(expected, Encoders.Choose(requested, working.Split(',', StringSplitOptions.RemoveEmptyEntries)));

    [Fact]
    public void ListedEncodersAreParsedFromFfmpegOutput()
    {
        const string output = """
            Encoders:
             V..... = Video
             ------
             V....D libx264              libx264 H.264 (codec h264)
             V....D h264_nvenc           NVIDIA NVENC H.264 encoder (codec h264)
             A....D aac                  AAC (Advanced Audio Coding)
            """;
        var listed = Encoders.Listed(output);
        Assert.Contains("h264_nvenc", listed);
        Assert.Contains("libx264", listed);
        Assert.DoesNotContain("aac", listed);
    }
}
