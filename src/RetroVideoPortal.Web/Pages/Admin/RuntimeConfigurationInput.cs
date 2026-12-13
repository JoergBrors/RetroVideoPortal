using System.ComponentModel.DataAnnotations;
using RetroVideoPortal.Infrastructure.Storage;
using RetroVideoPortal.Web.Diagnostics;

namespace RetroVideoPortal.Web.Pages.Admin;

public sealed class RuntimeConfigurationInput
{
    public UploadsInput Uploads { get; set; } = new();
    public StorageInput Storage { get; set; } = new();
    public UploadRuntimeSettings Upload { get; set; } = new();
    public PlaybackInput Playback { get; set; } = new();
    public RetentionInput Retention { get; set; } = new();
    public RateLimitSettings RateLimiting { get; set; } = new();
    public PortalInput Portal { get; set; } = new();
    public MailInput Mail { get; set; } = new();
    public LoggingInput Logging { get; set; } = new();
    [Required, StringLength(2048)] public string AllowedHosts { get; set; } = "*";

    public sealed class UploadsInput
    {
        [Range(1, 168)] public int SessionHours { get; set; } = 24;
        [Range(1, 50)] public int MaxActiveSessionsPerUser { get; set; } = 5;
        [Range(16, 1099511627776)] public long MaxBytesPerUser { get; set; } = 10L * 1024 * 1024 * 1024;
        [Range(1048576, 67108864)] public int BlockSizeBytes { get; set; } = 8 * 1024 * 1024;
        [Range(1, 16)] public int Parallelism { get; set; } = 4;
        [Range(0, 10)] public int MaxRetries { get; set; } = 5;
        [Range(100, 60000)] public int RetryBackoffMs { get; set; } = 1000;
        [Range(1000, 600000)] public int UploadTimeoutMs { get; set; } = 120000;
        [Range(250, 60000)] public int ProgressIntervalMs { get; set; } = 3000;
    }

    public sealed class StorageInput
    {
        [Required] public ContainersInput Containers { get; set; } = new();
        [Required] public SasInput Sas { get; set; } = new();
        [Required] public CleanupInput Cleanup { get; set; } = new();
        [Required, Url, StringLength(512)] public string PublicBlobEndpoint { get; set; } = "http://localhost:10000";
    }
    public sealed class ContainersInput
    {
        [Required, StringLength(63)] public string Uploads { get; set; } = "video-temp";
        [Required, StringLength(63)] public string Finalized { get; set; } = "videos-private";
    }
    public sealed class SasInput
    {
        [Range(5, 120)] public int UploadLifetimeMinutes { get; set; } = 30;
        [Range(5, 1440)] public int UploadMaximumLifetimeMinutes { get; set; } = 120;
        [Range(10, 720)] public int CopySourceLifetimeMinutes { get; set; } = 120;
        [Range(1, 120)] public int PlaybackLifetimeMinutes { get; set; } = 15;
        [Range(1, 120)] public int DownloadLifetimeMinutes { get; set; } = 15;
        public bool RequireHttps { get; set; } = true;
    }
    public sealed class CleanupInput
    {
        public bool Enabled { get; set; } = true;
        [Range(5, 1440)] public int IntervalMinutes { get; set; } = 60;
        [Range(1, 720)] public int ExpiredUploadRetentionHours { get; set; } = 24;
    }

    public sealed class PlaybackInput
    {
        [Range(1, 120)] public int SasMinutes { get; set; } = 15;
        [Range(1, 1440)] public int SessionLifetimeMinutes { get; set; } = 60;
        [Range(1, 60)] public int HeartbeatSeconds { get; set; } = 10;
        [Range(5, 120)] public int RenewalLeadSeconds { get; set; } = 60;
    }

    public sealed class RetentionInput
    {
        [Range(1, 365)] public int UploadSessionDays { get; set; } = 30;
        [Range(1, 365)] public int PlaybackSessionDays { get; set; } = 90;
    }

    public sealed class PortalInput
    {
        [Required, Url, StringLength(512)] public string BaseUrl { get; set; } = "http://localhost:8080";
        [Required, Url, StringLength(512)] public string PublicOrigin { get; set; } = "http://localhost:8080";
    }

    public sealed class MailInput
    {
        [Required, StringLength(255)] public string Host { get; set; } = "localhost";
        [Range(1, 65535)] public int Port { get; set; } = 1025;
        [Required, StringLength(254)] public string From { get; set; } = "retroVideoPortal@localhost.test";
    }

    public sealed class LoggingInput
    {
        [Required] public string Default { get; set; } = "Information";
        [Required] public string MicrosoftAspNetCore { get; set; } = "Warning";
    }
}
