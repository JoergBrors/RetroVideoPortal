namespace RetroVideoPortal.Core;

public enum ShareMode { DeliveryOnly, AcknowledgmentRequired }
public enum MailStatus { Created, Sent, Delivered, Failed }
public enum ShareStatus { Active, Expired, Revoked }
public enum AcknowledgmentStatus { NotRequired, Pending, Confirmed }
public enum UploadStatus { Created, Uploading, Uploaded, Validating, Finalized, Failed, Cancelled, Expired }

public sealed record VideoVersion(
    string Id, string OwnerId, string Title, string Description, string BlobName,
    string FileName, long SizeBytes, string Sha256, int Version, DateTimeOffset CreatedUtc,
    bool Archived = false);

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
    int BlockSizeBytes, int Parallelism, IReadOnlyList<string> UploadedBlockIds);

public interface IPortalStore
{
    Task<IReadOnlyList<VideoVersion>> ListVideosAsync(string ownerId, bool includeArchived = false, CancellationToken ct = default);
    Task<VideoVersion?> GetVideoAsync(string ownerId, string videoId, CancellationToken ct = default);
    Task<VideoVersion?> GetVideoByIdAsync(string videoId, CancellationToken ct = default);
    Task<VideoVersion> AddVideoAsync(VideoVersion video, CancellationToken ct = default);
    Task SetVideoArchivedAsync(string ownerId, string videoId, bool archived, CancellationToken ct = default);
    Task<ShareRecord> AddShareAsync(ShareRecord share, CancellationToken ct = default);
    Task<ShareRecord?> GetShareAsync(string shareId, CancellationToken ct = default);
    Task<ShareRecord?> FindShareByTokenDigestAsync(string tokenDigest, CancellationToken ct = default);
    Task<IReadOnlyList<ShareRecord>> ListSharesAsync(string ownerId, CancellationToken ct = default);
    Task RevokeShareAsync(string shareId, CancellationToken ct = default);
    Task<bool> TryConsumeOneTimeLinkAsync(string shareId, DateTimeOffset consumedUtc, CancellationToken ct = default);
    Task<ChallengeRecord?> GetChallengeAsync(string shareId, CancellationToken ct = default);
    Task SetChallengeAsync(ChallengeRecord challenge, CancellationToken ct = default);
    Task<bool> UpdateChallengeIfCurrentAsync(ChallengeRecord current, ChallengeRecord next, CancellationToken ct = default);
    Task<bool> TryAcknowledgeAsync(string shareId, AcknowledgmentRecord acknowledgment, CancellationToken ct = default);
    Task RecordMailEventAsync(MailEventRecord mailEvent, CancellationToken ct = default);
    Task SetMailStatusAsync(string shareId, MailStatus status, bool simulated, CancellationToken ct = default);
    Task<IReadOnlyList<MailEventRecord>> ListMailEventsAsync(string shareId, CancellationToken ct = default);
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
