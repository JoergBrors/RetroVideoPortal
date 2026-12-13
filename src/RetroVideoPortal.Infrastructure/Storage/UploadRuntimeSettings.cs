using System.ComponentModel.DataAnnotations;

namespace RetroVideoPortal.Infrastructure.Storage;

public sealed class UploadRuntimeSettings
{
    [Range(1000, 60000)] public int ProgressReportIntervalMs { get; set; } = 3000;
    [Range(1000, 60000)] public int StatusPollIntervalMs { get; set; } = 5000;
    [Range(500, 60000)] public int VerificationPollIntervalMs { get; set; } = 2000;
    [Range(2000, 120000)] public int MaxPollIntervalMs { get; set; } = 15000;
    [Range(0, 10)] public int MaxRetryAttempts { get; set; } = 5;
    [Range(100, 10000)] public int RetryBaseDelayMs { get; set; } = 1000;
    [Range(1000, 120000)] public int RetryMaxDelayMs { get; set; } = 30000;
    [Range(60, 86400)] public int VerificationRecoverySeconds { get; set; } = 900;
}
