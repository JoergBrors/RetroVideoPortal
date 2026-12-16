using System.ComponentModel.DataAnnotations;

namespace RetroVideoPortal.Web.Diagnostics;

public sealed class RateLimitSettings
{
    public bool Enabled { get; set; } = true;
    [Required] public RateWindow Login { get; set; } = new() { PermitLimit = 5 };
    [Required] public RateWindow OtpVerification { get; set; } = new() { PermitLimit = 5 };
    [Required] public RateWindow EmailSending { get; set; } = new() { PermitLimit = 5 };
    [Required] public RateWindow SasCreation { get; set; } = new() { PermitLimit = 20 };
    [Required] public RateWindow UploadInitialization { get; set; } = new() { PermitLimit = 10 };
    [Required] public RateWindow UploadProgress { get; set; } = new() { PermitLimit = 60 };
    [Required] public RateWindow UploadStatus { get; set; } = new() { PermitLimit = 60 };
    [Required] public RateWindow UploadFinalize { get; set; } = new() { PermitLimit = 10 };
    [Required] public RateWindow PlaybackTelemetry { get; set; } = new() { PermitLimit = 30 };
    [Required] public RateWindow GeneralApi { get; set; } = new() { PermitLimit = 120 };
    [Required] public RateWindow AiDescription { get; set; } = new() { PermitLimit = 6 };
    [Range(60, 10000)] public int GlobalPermitLimit { get; set; } = 1200;
    [Range(1, 3600)] public int GlobalWindowSeconds { get; set; } = 60;

    public bool AreWindowsValid() => Login is not null && OtpVerification is not null && EmailSending is not null &&
        SasCreation is not null && UploadInitialization is not null && UploadProgress is not null &&
        UploadStatus is not null && UploadFinalize is not null && PlaybackTelemetry is not null && GeneralApi is not null && AiDescription is not null &&
        new[] { Login, OtpVerification, EmailSending, SasCreation, UploadInitialization,
        UploadProgress, UploadStatus, UploadFinalize, PlaybackTelemetry, GeneralApi, AiDescription }
        .All(window => window.PermitLimit is >= 1 and <= 10000 && window.WindowSeconds is >= 1 and <= 3600);
}

public sealed class RateWindow
{
    [Range(1, 10000)] public int PermitLimit { get; set; } = 120;
    [Range(1, 3600)] public int WindowSeconds { get; set; } = 60;
}
