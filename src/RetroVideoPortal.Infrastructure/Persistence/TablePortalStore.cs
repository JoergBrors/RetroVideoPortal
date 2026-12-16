using Azure;
using Azure.Data.Tables;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Services;

namespace RetroVideoPortal.Infrastructure.Persistence;

public sealed class TablePortalStore(TableServiceClient service) : IPortalStore
{
    private readonly TableClient _videos = service.GetTableClient("Videos");
    private readonly TableClient _shares = service.GetTableClient("Shares");
    private readonly TableClient _playbacks = service.GetTableClient("PlaybackSessions");
    private readonly TableClient _uploads = service.GetTableClient("UploadSessions");

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await _videos.CreateIfNotExistsAsync(ct);
        await _shares.CreateIfNotExistsAsync(ct);
        await _playbacks.CreateIfNotExistsAsync(ct);
        await _uploads.CreateIfNotExistsAsync(ct);
    }

    public async Task<IReadOnlyList<UploadSessionRecord>> ListUploadSessionsAsync(string ownerId, CancellationToken ct = default)
    {
        var result = new List<UploadSessionRecord>();
        await foreach (var e in _uploads.QueryAsync<UploadSessionEntity>(x => x.PartitionKey == ownerId, cancellationToken: ct)) result.Add(e.ToModel());
        return result;
    }

    public async Task<bool> UploadSessionExistsAsync(string uploadId, CancellationToken ct = default)
    {
        await foreach (var _ in _uploads.QueryAsync<UploadSessionEntity>(
            x => x.RowKey == uploadId, maxPerPage: 1, cancellationToken: ct))
            return true;
        return false;
    }

    public async Task<IReadOnlyList<UploadSessionRecord>> ListExpiredUploadSessionsAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        var result = new List<UploadSessionRecord>();
        await foreach (var e in _uploads.QueryAsync<UploadSessionEntity>(x => x.ExpiresUtc <= now, cancellationToken: ct)) result.Add(e.ToModel());
        return result;
    }

    public async Task<IReadOnlyList<UploadSessionRecord>> ListStaleVerifyingUploadSessionsAsync(
        DateTimeOffset staleBeforeUtc, int maxCount = 10, CancellationToken ct = default)
    {
        var filter = TableClient.CreateQueryFilter(
            $"(Status eq {nameof(UploadStatus.Verifying)} or Status eq {nameof(UploadStatus.Finalizing)})");
        var result = new List<UploadSessionRecord>();
        var boundedCount = Math.Clamp(maxCount, 1, 100);
        await foreach (var e in _uploads.QueryAsync<UploadSessionEntity>(filter, maxPerPage: boundedCount, cancellationToken: ct))
        {
            // Azure Table Storage kennt keinen Vergleich mit null; der Zeitstempel wird deshalb hier geprüft.
            if (e.ToModel().VerificationStartedUtc is { } started && started > staleBeforeUtc) continue;
            result.Add(e.ToModel());
            if (result.Count >= boundedCount) break;
        }
        return result;
    }

    public async Task<UploadSessionRecord?> GetUploadSessionAsync(string ownerId, string uploadId, CancellationToken ct = default)
    {
        try { return (await _uploads.GetEntityAsync<UploadSessionEntity>(ownerId, uploadId, cancellationToken: ct)).Value.ToModel(); }
        catch (RequestFailedException e) when (e.Status == 404) { return null; }
    }

    public async Task<UploadSessionRecord> AddUploadSessionAsync(UploadSessionRecord session, CancellationToken ct = default)
    {
        await _uploads.AddEntityAsync(UploadSessionEntity.From(session), ct);
        return session;
    }

    public async Task<bool> UpdateUploadSessionAsync(UploadSessionRecord current, UploadSessionRecord next, CancellationToken ct = default)
    {
        try
        {
            await _uploads.UpdateEntityAsync(UploadSessionEntity.From(next), new ETag(current.ETag), TableUpdateMode.Replace, ct);
            return true;
        }
        catch (RequestFailedException e) when (e.Status is 404 or 412) { return false; }
    }

    public async Task PurgeExpiredUploadSessionsAsync(DateTimeOffset expiredBeforeUtc, CancellationToken ct = default)
    {
        await foreach (var e in _uploads.QueryAsync<UploadSessionEntity>(x => x.ExpiresUtc <= expiredBeforeUtc, cancellationToken: ct))
        {
            if (Enum.TryParse<UploadStatus>(e.Status, out var status) &&
                status is UploadStatus.Verifying or UploadStatus.Finalizing or UploadStatus.Validating) continue;
            await _uploads.DeleteEntityAsync(e.PartitionKey, e.RowKey, e.ETag, ct);
        }
    }

    public async Task<IReadOnlyList<VideoVersion>> ListVideosAsync(string ownerId, bool includeArchived = false, CancellationToken ct = default)
    {
        var result = new List<VideoVersion>();
        await foreach (var e in _videos.QueryAsync<VideoEntity>(x => x.PartitionKey == ownerId, cancellationToken: ct))
            if (includeArchived || !e.Archived) result.Add(e.ToModel());
        return result.OrderByDescending(x => x.CreatedUtc).ToArray();
    }

    public async Task<VideoVersion?> GetVideoAsync(string ownerId, string videoId, CancellationToken ct = default)
    {
        try { return (await _videos.GetEntityAsync<VideoEntity>(ownerId, videoId, cancellationToken: ct)).Value.ToModel(); }
        catch (RequestFailedException e) when (e.Status == 404) { return null; }
    }

    public async Task<VideoVersion?> GetVideoByIdAsync(string videoId, CancellationToken ct = default)
    {
        var row = Escape(videoId);
        await foreach (var e in _videos.QueryAsync<VideoEntity>($"RowKey eq '{row}'", cancellationToken: ct)) return e.ToModel();
        return null;
    }

    public async Task<VideoVersion> AddVideoAsync(VideoVersion video, CancellationToken ct = default)
    {
        await _videos.AddEntityAsync(VideoEntity.From(video), ct);
        return video;
    }

    public async Task DeleteVideoAsync(string ownerId, string videoId, CancellationToken ct = default)
    {
        try { await _videos.DeleteEntityAsync(ownerId, videoId, cancellationToken: ct); }
        catch (RequestFailedException e) when (e.Status == 404) { }
    }

    public async Task SetVideoArchivedAsync(string ownerId, string videoId, bool archived, CancellationToken ct = default)
    {
        var entity = (await _videos.GetEntityAsync<VideoEntity>(ownerId, videoId, cancellationToken: ct)).Value;
        entity.Archived = archived;
        await _videos.UpdateEntityAsync(entity, entity.ETag, TableUpdateMode.Replace, ct);
    }

    public async Task SetVideoDescriptionAsync(string ownerId, string videoId, string description, CancellationToken ct = default)
    {
        var entity = (await _videos.GetEntityAsync<VideoEntity>(ownerId, videoId, cancellationToken: ct)).Value;
        entity.Description = description;
        await _videos.UpdateEntityAsync(entity, entity.ETag, TableUpdateMode.Replace, ct);
    }

    public async Task<ShareRecord> AddShareAsync(ShareRecord share, CancellationToken ct = default)
    {
        await _shares.AddEntityAsync(ShareEntity.From(share), ct);
        return share;
    }

    public async Task<ShareRecord?> GetShareAsync(string shareId, CancellationToken ct = default)
    {
        try { return (await _shares.GetEntityAsync<ShareEntity>(shareId, "share", cancellationToken: ct)).Value.ToModel(); }
        catch (RequestFailedException e) when (e.Status == 404) { return null; }
    }

    public async Task<ShareRecord?> FindShareByTokenDigestAsync(string tokenDigest, CancellationToken ct = default)
    {
        var digest = Escape(tokenDigest);
        await foreach (var e in _shares.QueryAsync<ShareEntity>($"RowKey eq 'share' and AccessTokenDigest eq '{digest}'", cancellationToken: ct)) return e.ToModel();
        return null;
    }

    public async Task<IReadOnlyList<ShareRecord>> ListSharesAsync(string ownerId, CancellationToken ct = default)
    {
        var owner = Escape(ownerId);
        var result = new List<ShareRecord>();
        await foreach (var e in _shares.QueryAsync<ShareEntity>($"RowKey eq 'share' and OwnerId eq '{owner}'", cancellationToken: ct)) result.Add(e.ToModel());
        return result.OrderByDescending(x => x.CreatedUtc).ToArray();
    }

    public async Task RevokeShareAsync(string shareId, CancellationToken ct = default)
    {
        var entity = (await _shares.GetEntityAsync<ShareEntity>(shareId, "share", cancellationToken: ct)).Value;
        entity.Revoked = true;
        await _shares.UpdateEntityAsync(entity, entity.ETag, TableUpdateMode.Replace, ct);
    }

    public async Task DeleteShareAsync(string shareId, CancellationToken ct = default)
    {
        await foreach (var e in _shares.QueryAsync<TableEntity>(x => x.PartitionKey == shareId, cancellationToken: ct))
            await _shares.DeleteEntityAsync(e.PartitionKey, e.RowKey, e.ETag, ct);
        await foreach (var e in _playbacks.QueryAsync<PlaybackSessionEntity>(x => x.PartitionKey == shareId, cancellationToken: ct))
            await _playbacks.DeleteEntityAsync(e.PartitionKey, e.RowKey, e.ETag, ct);
    }

    public async Task<bool> TryConsumeOneTimeLinkAsync(string shareId, DateTimeOffset consumedUtc, CancellationToken ct = default)
    {
        try
        {
            var entity = (await _shares.GetEntityAsync<ShareEntity>(shareId, "share", cancellationToken: ct)).Value;
            if (!entity.OneTime || entity.LinkConsumedUtc.HasValue || entity.Revoked || entity.ExpiresUtc <= DateTimeOffset.UtcNow) return false;
            entity.LinkConsumedUtc = consumedUtc;
            await _shares.UpdateEntityAsync(entity, entity.ETag, TableUpdateMode.Replace, ct);
            return true;
        }
        catch (RequestFailedException e) when (e.Status is 404 or 412) { return false; }
    }

    public async Task<ChallengeRecord?> GetChallengeAsync(string shareId, CancellationToken ct = default)
    {
        try { return (await _shares.GetEntityAsync<ChallengeEntity>(shareId, "challenge", cancellationToken: ct)).Value.ToModel(); }
        catch (RequestFailedException e) when (e.Status == 404) { return null; }
    }

    public async Task SetChallengeAsync(ChallengeRecord challenge, CancellationToken ct = default) =>
        await _shares.UpsertEntityAsync(ChallengeEntity.From(challenge), TableUpdateMode.Replace, ct);

    public async Task<bool> UpdateChallengeIfCurrentAsync(ChallengeRecord current, ChallengeRecord next, CancellationToken ct = default)
    {
        try
        {
            var stored = (await _shares.GetEntityAsync<ChallengeEntity>(current.ShareId, "challenge", cancellationToken: ct)).Value;
            if (stored.CodeDigest != current.CodeDigest || stored.Attempts != current.Attempts || stored.ConsumedUtc != current.ConsumedUtc) return false;
            await _shares.UpdateEntityAsync(ChallengeEntity.From(next), stored.ETag, TableUpdateMode.Replace, ct);
            return true;
        }
        catch (RequestFailedException e) when (e.Status is 404 or 412) { return false; }
    }

    public async Task<bool> TryAcknowledgeAsync(string shareId, AcknowledgmentRecord ack, CancellationToken ct = default)
    {
        try
        {
            var share = (await _shares.GetEntityAsync<ShareEntity>(shareId, "share", cancellationToken: ct)).Value;
            if (share.AcknowledgedUtc.HasValue) return false;
            share.AcknowledgedUtc = ack.AcknowledgedUtc;
            share.AcknowledgedEmail = ack.RecipientEmail;
            var acknowledgement = AckEntity.From(ack);
            await _shares.SubmitTransactionAsync([
                new TableTransactionAction(TableTransactionActionType.UpdateReplace, share, share.ETag),
                new TableTransactionAction(TableTransactionActionType.Add, acknowledgement)
            ], ct);
            return true;
        }
        catch (RequestFailedException e) when (e.Status is 409 or 412) { return false; }
    }

    public async Task RecordMailEventAsync(MailEventRecord item, CancellationToken ct = default) =>
        await _shares.AddEntityAsync(MailEventEntity.From(item), ct);

    public async Task SetMailStatusAsync(string shareId, MailStatus status, bool simulated, CancellationToken ct = default)
    {
        var entity = (await _shares.GetEntityAsync<ShareEntity>(shareId, "share", cancellationToken: ct)).Value;
        entity.MailStatus = status.ToString();
        entity.SimulatedDelivery = simulated;
        await _shares.UpdateEntityAsync(entity, entity.ETag, TableUpdateMode.Replace, ct);
    }

    public async Task<IReadOnlyList<MailEventRecord>> ListMailEventsAsync(string shareId, CancellationToken ct = default)
    {
        var result = new List<MailEventRecord>();
        var partition = Escape(shareId);
        await foreach (var e in _shares.QueryAsync<MailEventEntity>($"PartitionKey eq '{partition}' and RowKey ge 'event-' and RowKey lt 'event.'", cancellationToken: ct)) result.Add(e.ToModel());
        return result.OrderBy(x => x.EventUtc).ToArray();
    }

    public async Task<PlaybackSessionRecord> AddPlaybackSessionAsync(PlaybackSessionRecord session, CancellationToken ct = default)
    {
        await _playbacks.AddEntityAsync(PlaybackSessionEntity.From(session), ct);
        return session;
    }

    public async Task<PlaybackSessionRecord?> GetPlaybackSessionAsync(string shareId, string playbackSessionId, CancellationToken ct = default)
    {
        try { return (await _playbacks.GetEntityAsync<PlaybackSessionEntity>(shareId, playbackSessionId, cancellationToken: ct)).Value.ToModel(); }
        catch (RequestFailedException e) when (e.Status == 404) { return null; }
    }

    public async Task<bool> UpdatePlaybackSessionAsync(PlaybackSessionRecord current, PlaybackSessionRecord next, CancellationToken ct = default)
    {
        try
        {
            var entity = PlaybackSessionEntity.From(next);
            await _playbacks.UpdateEntityAsync(entity, new ETag(current.ETag), TableUpdateMode.Replace, ct);
            return true;
        }
        catch (RequestFailedException e) when (e.Status is 404 or 412) { return false; }
    }

    public async Task<IReadOnlyList<PlaybackSessionRecord>> ListPlaybackSessionsAsync(string shareId, CancellationToken ct = default)
    {
        var result = new List<PlaybackSessionRecord>();
        await foreach (var e in _playbacks.QueryAsync<PlaybackSessionEntity>(x => x.PartitionKey == shareId, cancellationToken: ct))
            result.Add(e.ToModel());
        return result.OrderByDescending(x => x.CreatedUtc).ToArray();
    }

    public async Task PurgeExpiredPlaybackSessionsAsync(DateTimeOffset expiredBeforeUtc, CancellationToken ct = default)
    {
        await foreach (var e in _playbacks.QueryAsync<PlaybackSessionEntity>(x => x.ExpiresUtc <= expiredBeforeUtc, cancellationToken: ct))
            await _playbacks.DeleteEntityAsync(e.PartitionKey, e.RowKey, e.ETag, ct);
    }

    private static string Escape(string value) => value.Replace("'", "''", StringComparison.Ordinal);
}

public sealed class UploadSessionEntity : ITableEntity
{
    public string PartitionKey { get; set; } = "";
    public string RowKey { get; set; } = "";
    public DateTimeOffset? Timestamp { get; set; }
    public ETag ETag { get; set; }
    public string TempBlobName { get; set; } = "";
    public string FileName { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public long SizeBytes { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset ExpiresUtc { get; set; }
    public string Status { get; set; } = nameof(UploadStatus.Created);
    public long ClientReportedBytes { get; set; }
    public DateTimeOffset? ProgressReportedUtc { get; set; }
    public DateTimeOffset? VerificationStartedUtc { get; set; }
    public DateTimeOffset? SasExpiresUtc { get; set; }
    public DateTimeOffset? TransferCompletedUtc { get; set; }
    public DateTimeOffset? VerificationCompletedUtc { get; set; }
    public string SourceETag { get; set; } = "";
    public string FinalizedETag { get; set; } = "";
    public long? ActualFileSize { get; set; }
    public string VideoVersionId { get; set; } = "";
    public string FailureReasonCode { get; set; } = "";
    public string CopyOperationId { get; set; } = "";
    public string FinalizedBlobName { get; set; } = "";
    public UploadSessionRecord ToModel() => new(RowKey, PartitionKey, TempBlobName, FileName, Title, Description,
        SizeBytes, CreatedUtc, ExpiresUtc, Enum.Parse<UploadStatus>(Status), ETag.ToString(), ClientReportedBytes,
        ProgressReportedUtc, VerificationStartedUtc, SasExpiresUtc, TransferCompletedUtc, VerificationCompletedUtc,
        SourceETag, FinalizedETag, ActualFileSize, VideoVersionId, FailureReasonCode, CopyOperationId, FinalizedBlobName);
    public static UploadSessionEntity From(UploadSessionRecord u) => new()
    {
        PartitionKey = u.OwnerId, RowKey = u.Id, TempBlobName = u.TempBlobName, FileName = u.FileName,
        Title = u.Title, Description = u.Description, SizeBytes = u.SizeBytes, CreatedUtc = u.CreatedUtc,
        ExpiresUtc = u.ExpiresUtc, Status = u.Status.ToString(), ClientReportedBytes = u.ClientReportedBytes,
        ProgressReportedUtc = u.ProgressReportedUtc, VerificationStartedUtc = u.VerificationStartedUtc,
        SasExpiresUtc = u.SasExpiresUtc, TransferCompletedUtc = u.TransferCompletedUtc,
        VerificationCompletedUtc = u.VerificationCompletedUtc, SourceETag = u.SourceETag,
        FinalizedETag = u.FinalizedETag, ActualFileSize = u.ActualFileSize,
        VideoVersionId = u.VideoVersionId, FailureReasonCode = u.FailureReasonCode,
        CopyOperationId = u.CopyOperationId, FinalizedBlobName = u.FinalizedBlobName
    };
}

public sealed class PlaybackSessionEntity : ITableEntity
{
    public string PartitionKey { get; set; } = "";
    public string RowKey { get; set; } = "";
    public DateTimeOffset? Timestamp { get; set; }
    public ETag ETag { get; set; }
    public string VideoVersionId { get; set; } = "";
    public string Status { get; set; } = nameof(PlaybackStatus.Created);
    public string TransferStatus { get; set; } = global::RetroVideoPortal.Core.TransferStatus.NotStarted.ToString();
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset ExpiresUtc { get; set; }
    public DateTimeOffset? LastHeartbeatUtc { get; set; }
    public DateTimeOffset? PlaybackStartedUtc { get; set; }
    public DateTimeOffset? EndedUtc { get; set; }
    public double CurrentPositionSeconds { get; set; }
    public double DurationSeconds { get; set; }
    public double UniquePlayedSeconds { get; set; }
    public double PlaybackProgressPercent { get; set; }
    public string PlayedRangesJson { get; set; } = "[]";
    public string BufferedRangesJson { get; set; } = "[]";
    public double PlaybackRate { get; set; } = 1;
    public long LastSequenceNumber { get; set; }
    public string MeasurementSource { get; set; } = global::RetroVideoPortal.Core.MeasurementSource.Unknown.ToString();
    public long? ReportedBytes { get; set; }

    public PlaybackSessionRecord ToModel() => new(RowKey, PartitionKey, VideoVersionId,
        Enum.Parse<PlaybackStatus>(Status), Enum.Parse<TransferStatus>(TransferStatus), CreatedUtc, ExpiresUtc,
        LastHeartbeatUtc, PlaybackStartedUtc, EndedUtc, CurrentPositionSeconds, DurationSeconds,
        UniquePlayedSeconds, PlaybackProgressPercent,
        System.Text.Json.JsonSerializer.Deserialize<MediaTimeRange[]>(PlayedRangesJson) ?? [],
        System.Text.Json.JsonSerializer.Deserialize<MediaTimeRange[]>(BufferedRangesJson) ?? [],
        PlaybackRate, LastSequenceNumber, Enum.Parse<MeasurementSource>(MeasurementSource), ReportedBytes, ETag.ToString());

    public static PlaybackSessionEntity From(PlaybackSessionRecord session) => new()
    {
        PartitionKey = session.ShareId, RowKey = session.Id, VideoVersionId = session.VideoVersionId,
        Status = session.Status.ToString(), TransferStatus = session.TransferStatus.ToString(),
        CreatedUtc = session.CreatedUtc, ExpiresUtc = session.ExpiresUtc, LastHeartbeatUtc = session.LastHeartbeatUtc,
        PlaybackStartedUtc = session.PlaybackStartedUtc, EndedUtc = session.EndedUtc,
        CurrentPositionSeconds = session.CurrentPositionSeconds, DurationSeconds = session.DurationSeconds,
        UniquePlayedSeconds = session.UniquePlayedSeconds, PlaybackProgressPercent = session.PlaybackProgressPercent,
        PlayedRangesJson = System.Text.Json.JsonSerializer.Serialize(session.PlayedRanges.Take(PlaybackTelemetry.MaximumRanges)),
        BufferedRangesJson = System.Text.Json.JsonSerializer.Serialize(session.BufferedRanges.Take(PlaybackTelemetry.MaximumRanges)),
        PlaybackRate = session.PlaybackRate, LastSequenceNumber = session.LastSequenceNumber,
        MeasurementSource = session.MeasurementSource.ToString(), ReportedBytes = session.ReportedBytes
    };
}

public sealed class VideoEntity : ITableEntity
{
    public string PartitionKey { get; set; } = ""; public string RowKey { get; set; } = "";
    public DateTimeOffset? Timestamp { get; set; } public ETag ETag { get; set; }
    public string OwnerId { get; set; } = ""; public string Title { get; set; } = "";
    public string Description { get; set; } = ""; public string BlobName { get; set; } = "";
    public string FileName { get; set; } = ""; public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = ""; public string ETagValue { get; set; } = "";
    public string ContentType { get; set; } = "video/mp4"; public int Version { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } public bool Archived { get; set; }
    public VideoVersion ToModel() => new(RowKey, OwnerId, Title, Description, BlobName, FileName, SizeBytes, Sha256, Version, CreatedUtc, Archived, ETagValue, ContentType);
    public static VideoEntity From(VideoVersion v) => new() { PartitionKey = v.OwnerId, RowKey = v.Id, OwnerId = v.OwnerId, Title = v.Title, Description = v.Description, BlobName = v.BlobName, FileName = v.FileName, SizeBytes = v.SizeBytes, Sha256 = v.Sha256, ETagValue = v.ETag, ContentType = v.ContentType, Version = v.Version, CreatedUtc = v.CreatedUtc, Archived = v.Archived };
}

public sealed class ShareEntity : ITableEntity
{
    public string PartitionKey { get; set; } = ""; public string RowKey { get; set; } = "share";
    public DateTimeOffset? Timestamp { get; set; } public ETag ETag { get; set; }
    public string OwnerId { get; set; } = ""; public string VideoId { get; set; } = ""; public string VideoVersionId { get; set; } = "";
    public string RecipientEmail { get; set; } = ""; public string Message { get; set; } = ""; public string Mode { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; } public DateTimeOffset ExpiresUtc { get; set; }
    public string AccessTokenDigest { get; set; } = ""; public bool Revoked { get; set; }
    public string MailStatus { get; set; } = "Created"; public bool SimulatedDelivery { get; set; }
    public DateTimeOffset? AcknowledgedUtc { get; set; } public string? AcknowledgedEmail { get; set; }
    public bool OneTime { get; set; } public DateTimeOffset? LinkConsumedUtc { get; set; }
    public ShareRecord ToModel() => new(PartitionKey, OwnerId, VideoId, VideoVersionId, RecipientEmail, Message, Enum.Parse<ShareMode>(Mode), CreatedUtc, ExpiresUtc, AccessTokenDigest, Revoked, Enum.Parse<MailStatus>(MailStatus), SimulatedDelivery, AcknowledgedUtc, OneTime, LinkConsumedUtc);
    public static ShareEntity From(ShareRecord s) => new() { PartitionKey = s.Id, RowKey = "share", OwnerId = s.OwnerId, VideoId = s.VideoId, VideoVersionId = s.VideoVersionId, RecipientEmail = s.RecipientEmail, Message = s.Message, Mode = s.Mode.ToString(), CreatedUtc = s.CreatedUtc, ExpiresUtc = s.ExpiresUtc, AccessTokenDigest = s.AccessTokenDigest, Revoked = s.Revoked, MailStatus = s.MailStatus.ToString(), SimulatedDelivery = s.SimulatedDelivery, AcknowledgedUtc = s.AcknowledgedUtc, OneTime = s.OneTime, LinkConsumedUtc = s.LinkConsumedUtc };
}

public sealed class ChallengeEntity : ITableEntity
{
    public string PartitionKey { get; set; } = ""; public string RowKey { get; set; } = "challenge";
    public DateTimeOffset? Timestamp { get; set; } public ETag ETag { get; set; }
    public string CodeDigest { get; set; } = ""; public DateTimeOffset ExpiresUtc { get; set; }
    public int Attempts { get; set; } public DateTimeOffset LastSentUtc { get; set; } public DateTimeOffset? ConsumedUtc { get; set; }
    public ChallengeRecord ToModel() => new(PartitionKey, CodeDigest, ExpiresUtc, Attempts, LastSentUtc, ConsumedUtc);
    public static ChallengeEntity From(ChallengeRecord c) => new() { PartitionKey = c.ShareId, RowKey = "challenge", CodeDigest = c.CodeDigest, ExpiresUtc = c.ExpiresUtc, Attempts = c.Attempts, LastSentUtc = c.LastSentUtc, ConsumedUtc = c.ConsumedUtc };
}

public sealed class AckEntity : ITableEntity
{
    public string PartitionKey { get; set; } = ""; public string RowKey { get; set; } = "ack";
    public DateTimeOffset? Timestamp { get; set; } public ETag ETag { get; set; }
    public string RecipientEmail { get; set; } = ""; public string VideoVersionId { get; set; } = ""; public DateTimeOffset AcknowledgedUtc { get; set; }
    public static AckEntity From(AcknowledgmentRecord a) => new() { PartitionKey = a.ShareId, RowKey = "ack", RecipientEmail = a.RecipientEmail, VideoVersionId = a.VideoVersionId, AcknowledgedUtc = a.AcknowledgedUtc };
}

public sealed class MailEventEntity : ITableEntity
{
    public string PartitionKey { get; set; } = ""; public string RowKey { get; set; } = "";
    public DateTimeOffset? Timestamp { get; set; } public ETag ETag { get; set; }
    public string Status { get; set; } = ""; public DateTimeOffset EventUtc { get; set; }
    public bool IsSimulation { get; set; } public string Description { get; set; } = "";
    public MailEventRecord ToModel() => new(RowKey, PartitionKey, Enum.Parse<MailStatus>(Status), EventUtc, IsSimulation, Description);
    public static MailEventEntity From(MailEventRecord m) => new() { PartitionKey = m.ShareId, RowKey = "event-" + m.Id, Status = m.Status.ToString(), EventUtc = m.EventUtc, IsSimulation = m.IsSimulation, Description = m.Description };
}
