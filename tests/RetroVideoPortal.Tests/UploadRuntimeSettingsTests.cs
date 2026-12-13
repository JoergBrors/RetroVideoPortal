using System.ComponentModel.DataAnnotations;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Persistence;
using RetroVideoPortal.Infrastructure.Storage;
using Xunit;

namespace RetroVideoPortal.Tests;

public sealed class UploadRuntimeSettingsTests
{
    [Fact]
    public void DefaultsKeepProgressAtTwentyOrFewerReportsPerMinute()
    {
        var settings = new UploadRuntimeSettings();
        Assert.Equal(3000, settings.ProgressReportIntervalMs);
        Assert.True(settings.ProgressReportIntervalMs >= 3000);
        Assert.Equal(5, settings.MaxRetryAttempts);
        Assert.Equal(30000, settings.RetryMaxDelayMs);
        Assert.Empty(ValidationErrors(settings));
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(3000, 11)]
    public void RejectsInvalidProgressAndRetryLimits(int progressIntervalMs, int retryAttempts)
    {
        var settings = new UploadRuntimeSettings
        {
            ProgressReportIntervalMs = progressIntervalMs,
            MaxRetryAttempts = retryAttempts
        };
        Assert.NotEmpty(ValidationErrors(settings));
    }

    [Fact]
    public void UploadSecurityAndFinalizationMetadataSurviveTableEntityConversion()
    {
        var started = DateTimeOffset.Parse("2026-12-13T10:00:00Z");
        var sasExpires = started.AddMinutes(30);
        var record = new UploadSessionRecord("upload", "owner", "owner/temp.mp4", "sample.mp4", "Sample", "",
            1024, started.AddMinutes(-1), started.AddHours(1), UploadStatus.Verifying,
            VerificationStartedUtc: started, SasExpiresUtc: sasExpires, SourceETag: "source-etag",
            FinalizedETag: "final-etag", ActualFileSize: 1024, VideoVersionId: "video-version",
            FailureReasonCode: "", CopyOperationId: "copy-id", FinalizedBlobName: "video/version.mp4");

        var roundTrip = UploadSessionEntity.From(record).ToModel();

        Assert.Equal(UploadStatus.Verifying, roundTrip.Status);
        Assert.Equal(started, roundTrip.VerificationStartedUtc);
        Assert.Equal(sasExpires, roundTrip.SasExpiresUtc);
        Assert.Equal("source-etag", roundTrip.SourceETag);
        Assert.Equal("final-etag", roundTrip.FinalizedETag);
        Assert.Equal("copy-id", roundTrip.CopyOperationId);
        Assert.Equal("video/version.mp4", roundTrip.FinalizedBlobName);
    }

    private static IReadOnlyList<ValidationResult> ValidationErrors(object value)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(value, new ValidationContext(value), results, validateAllProperties: true);
        return results;
    }
}
