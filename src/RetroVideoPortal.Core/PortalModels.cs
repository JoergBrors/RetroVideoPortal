namespace RetroVideoPortal.Core;

public enum ShareMode { DeliveryOnly, AcknowledgmentRequired }
public enum MailStatus { Created, Sent, Delivered, Failed }
public enum ShareStatus { Active, Expired, Revoked }
public enum AcknowledgmentStatus { NotRequired, Pending, Confirmed }
public enum UploadStatus { Created, Authorized, Uploading, TransferCompleted, Verifying, Finalizing, Completed, Failed, Cancelled, Expired, Uploaded, Validating, Finalized }
public enum PlaybackStatus { Created, Authorized, Loading, Ready, Playing, Paused, Buffering, Seeking, Ended, Interrupted, Error, Expired, Revoked, Unknown }
public enum TransferStatus { NotStarted, AccessGranted, Loading, Transferring, Buffered, Completed, Interrupted, Failed, Unknown }
public enum MeasurementSource { ClientReported, ServerVerified, StorageObserved, Simulated, Unknown }

public sealed record VideoVersion(
    string Id, string OwnerId, string Title, string Description, string BlobName,
    string FileName, long SizeBytes, string Sha256, int Version, DateTimeOffset CreatedUtc,
    bool Archived = false, string ETag = "", string ContentType = "video/mp4");

public sealed record MediaTimeRange(double Start, double End);

public sealed record PlaybackSessionRecord(
    string Id, string ShareId, string VideoVersionId, PlaybackStatus Status, TransferStatus TransferStatus,
    DateTimeOffset CreatedUtc, DateTimeOffset ExpiresUtc, DateTimeOffset? LastHeartbeatUtc,
    DateTimeOffset? PlaybackStartedUtc, DateTimeOffset? EndedUtc, double CurrentPositionSeconds,
    double DurationSeconds, double UniquePlayedSeconds, double PlaybackProgressPercent,
    IReadOnlyList<MediaTimeRange> PlayedRanges, IReadOnlyList<MediaTimeRange> BufferedRanges,
    double PlaybackRate, long LastSequenceNumber, MeasurementSource MeasurementSource,
    long? ReportedBytes, string ETag = "");

public sealed record PlaybackHeartbeatRequest(
    long SequenceNumber, double CurrentPositionSeconds, double DurationSeconds,
    IReadOnlyList<MediaTimeRange>? PlayedRanges, IReadOnlyList<MediaTimeRange>? BufferedRanges,
    double PlaybackRate, PlaybackStatus PlayerState, DateTimeOffset? ClientReportedTimestamp,
    long? ReportedBytes = null);

public sealed record PlaybackHeartbeatResponse(
    bool Accepted, bool Revoked, string Status, string TransferStatus,
    double CurrentPositionSeconds, double PlaybackProgressPercent, long? ReportedBytes,
    string MeasurementSource, string? Message = null);

public sealed record ShareRecord(
    string Id, string OwnerId, string VideoId, string VideoVersionId, string RecipientEmail,
    string Message, ShareMode Mode, DateTimeOffset CreatedUtc, DateTimeOffset ExpiresUtc,
    string AccessTokenDigest, bool Revoked, MailStatus MailStatus, bool SimulatedDelivery,
    DateTimeOffset? AcknowledgedUtc = null, bool OneTime = false, DateTimeOffset? LinkConsumedUtc = null)
{
    public ShareStatus Status => Revoked ? ShareStatus.Revoked :
        ExpiresUtc <= DateTimeOffset.UtcNow ? ShareStatus.Expired : ShareStatus.Active;

    public AcknowledgmentStatus AcknowledgmentStatus => Mode == ShareMode.DeliveryOnly
        ? AcknowledgmentStatus.NotRequired
        : AcknowledgedUtc.HasValue ? AcknowledgmentStatus.Confirmed : AcknowledgmentStatus.Pending;
}

public sealed record ChallengeRecord(string ShareId, string CodeDigest, DateTimeOffset ExpiresUtc,
    int Attempts, DateTimeOffset LastSentUtc, DateTimeOffset? ConsumedUtc);

public sealed record AcknowledgmentRecord(string RecipientEmail, string ShareId,
    string VideoVersionId, DateTimeOffset AcknowledgedUtc);

public sealed record MailEventRecord(string Id, string ShareId, MailStatus Status,
    DateTimeOffset EventUtc, bool IsSimulation, string Description);

public sealed record UploadStartRequest(string FileName, long SizeBytes, string Title, string Description,
    string? ExistingUploadId = null);

public sealed record UploadStartResponse(string UploadId, string SasUrl, DateTimeOffset ExpiresUtc,
    int BlockSizeBytes, int Parallelism, IReadOnlyList<string> UploadedBlockIds,
    int MaxRetries = 5, int RetryBackoffMs = 500, int UploadTimeoutMs = 120000,
    int ProgressIntervalMs = 3000, UploadStatus Status = UploadStatus.Uploading,
    int RetryMaxDelayMs = 30000, int StatusPollIntervalMs = 5000,
    int VerificationPollIntervalMs = 2000, int MaxPollIntervalMs = 15000,
    int VerificationRecoverySeconds = 900);
public sealed record UploadSasResponse(string SasUrl, DateTimeOffset ExpiresUtc,
    IReadOnlyList<string> UploadedBlockIds);

public sealed record UploadProgressRequest(long BytesTransferred, long TotalBytes, string Status);

public sealed record UploadProgressResponse(string UploadId, UploadStatus Status, long ExpectedBytes,
    DateTimeOffset ExpiresUtc, string? Message, long ClientReportedBytes = 0,
    double ClientReportedPercent = 0, MeasurementSource MeasurementSource = MeasurementSource.ClientReported,
    DateTimeOffset? VerificationStartedUtc = null, int ProgressIntervalMs = 3000,
    int MaxRetryAttempts = 5, int RetryBaseDelayMs = 1000, int RetryMaxDelayMs = 30000,
    int StatusPollIntervalMs = 5000, int VerificationPollIntervalMs = 2000,
    int MaxPollIntervalMs = 15000, int VerificationRecoverySeconds = 900);
public sealed class UploadVerificationInProgressException(string message) : InvalidOperationException(message);
public sealed record UploadSessionRecord(string Id, string OwnerId, string TempBlobName, string FileName,
    string Title, string Description, long SizeBytes, DateTimeOffset CreatedUtc,
    DateTimeOffset ExpiresUtc, UploadStatus Status, string ETag = "",
    long ClientReportedBytes = 0, DateTimeOffset? ProgressReportedUtc = null,
    DateTimeOffset? VerificationStartedUtc = null, DateTimeOffset? SasExpiresUtc = null,
    DateTimeOffset? TransferCompletedUtc = null, DateTimeOffset? VerificationCompletedUtc = null,
    string SourceETag = "", string FinalizedETag = "", long? ActualFileSize = null,
    string VideoVersionId = "", string FailureReasonCode = "", string CopyOperationId = "",
    string FinalizedBlobName = "");

public interface IPortalStore
{
    Task<IReadOnlyList<VideoVersion>> ListVideosAsync(string ownerId, bool includeArchived = false, CancellationToken ct = default);
    Task<IReadOnlyList<UploadSessionRecord>> ListUploadSessionsAsync(string ownerId, CancellationToken ct = default);
    Task<bool> UploadSessionExistsAsync(string uploadId, CancellationToken ct = default);
    Task<IReadOnlyList<UploadSessionRecord>> ListExpiredUploadSessionsAsync(DateTimeOffset now, CancellationToken ct = default);
    Task<IReadOnlyList<UploadSessionRecord>> ListStaleVerifyingUploadSessionsAsync(DateTimeOffset staleBeforeUtc, int maxCount = 10, CancellationToken ct = default);
    Task<UploadSessionRecord?> GetUploadSessionAsync(string ownerId, string uploadId, CancellationToken ct = default);
    Task<UploadSessionRecord> AddUploadSessionAsync(UploadSessionRecord session, CancellationToken ct = default);
    Task<bool> UpdateUploadSessionAsync(UploadSessionRecord current, UploadSessionRecord next, CancellationToken ct = default);
    Task PurgeExpiredUploadSessionsAsync(DateTimeOffset expiredBeforeUtc, CancellationToken ct = default);
    Task<VideoVersion?> GetVideoAsync(string ownerId, string videoId, CancellationToken ct = default);
    Task<VideoVersion?> GetVideoByIdAsync(string videoId, CancellationToken ct = default);
    Task<VideoVersion> AddVideoAsync(VideoVersion video, CancellationToken ct = default);
    Task DeleteVideoAsync(string ownerId, string videoId, CancellationToken ct = default);
    Task SetVideoArchivedAsync(string ownerId, string videoId, bool archived, CancellationToken ct = default);
    Task SetVideoDescriptionAsync(string ownerId, string videoId, string description, CancellationToken ct = default);
    Task<ShareRecord> AddShareAsync(ShareRecord share, CancellationToken ct = default);
    Task<ShareRecord?> GetShareAsync(string shareId, CancellationToken ct = default);
    Task<ShareRecord?> FindShareByTokenDigestAsync(string tokenDigest, CancellationToken ct = default);
    Task<IReadOnlyList<ShareRecord>> ListSharesAsync(string ownerId, CancellationToken ct = default);
    Task RevokeShareAsync(string shareId, CancellationToken ct = default);
    Task DeleteShareAsync(string shareId, CancellationToken ct = default);
    Task<bool> TryConsumeOneTimeLinkAsync(string shareId, DateTimeOffset consumedUtc, CancellationToken ct = default);
    Task<ChallengeRecord?> GetChallengeAsync(string shareId, CancellationToken ct = default);
    Task SetChallengeAsync(ChallengeRecord challenge, CancellationToken ct = default);
    Task<bool> UpdateChallengeIfCurrentAsync(ChallengeRecord current, ChallengeRecord next, CancellationToken ct = default);
    Task<bool> TryAcknowledgeAsync(string shareId, AcknowledgmentRecord acknowledgment, CancellationToken ct = default);
    Task RecordMailEventAsync(MailEventRecord mailEvent, CancellationToken ct = default);
    Task SetMailStatusAsync(string shareId, MailStatus status, bool simulated, CancellationToken ct = default);
    Task<IReadOnlyList<MailEventRecord>> ListMailEventsAsync(string shareId, CancellationToken ct = default);
    Task<PlaybackSessionRecord> AddPlaybackSessionAsync(PlaybackSessionRecord session, CancellationToken ct = default);
    Task<PlaybackSessionRecord?> GetPlaybackSessionAsync(string shareId, string playbackSessionId, CancellationToken ct = default);
    Task<bool> UpdatePlaybackSessionAsync(PlaybackSessionRecord current, PlaybackSessionRecord next, CancellationToken ct = default);
    Task<IReadOnlyList<PlaybackSessionRecord>> ListPlaybackSessionsAsync(string shareId, CancellationToken ct = default);
    Task PurgeExpiredPlaybackSessionsAsync(DateTimeOffset expiredBeforeUtc, CancellationToken ct = default);
}

public interface IPortalMailSender
{
    Task SendShareLinkAsync(string recipient, string title, string message, string link, CancellationToken ct = default);
    Task SendAccessCodeAsync(string recipient, string title, string code, CancellationToken ct = default);
}

public interface IVideoContainerValidator
{
    Task<ContainerValidationResult> ValidateMp4Async(Stream stream, CancellationToken ct = default);
}

public sealed record ContainerValidationResult(bool IsValid, string? Brand, string? Error);
