using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Services;
using Xunit;

namespace RetroVideoPortal.Tests;

public sealed class PlaybackTelemetryTests
{
    [Fact]
    public void MergesOverlappingPlayedRangesAndClampsToDuration()
    {
        var result = PlaybackTelemetry.NormalizePlayedRanges(
            [new(0, 30), new(20, 50), new(80, 120)], 100);

        Assert.Equal(70, result.UniqueSeconds);
        Assert.Equal(70, result.Percent);
        Assert.Equal([new MediaTimeRange(0, 50), new MediaTimeRange(80, 100)], result.Ranges);
    }

    [Fact]
    public void EndedPlaybackDoesNotClaimTransferCompletion()
    {
        Assert.Equal(TransferStatus.Unknown, PlaybackTelemetry.TransferFor(PlaybackStatus.Ended));
    }

    [Fact]
    public void RejectsExcessiveOrInvalidRanges()
    {
        Assert.Throws<InvalidDataException>(() => PlaybackTelemetry.NormalizePlayedRanges(
            Enumerable.Repeat(new MediaTimeRange(0, 1), PlaybackTelemetry.MaximumRanges + 1).ToArray(), 100));
        Assert.Throws<InvalidDataException>(() => PlaybackTelemetry.NormalizePlayedRanges([new(5, 1)], 100));
    }
}
