using Azure;
using Azure.Data.Tables;
using RetroVideoPortal.Core;

namespace RetroVideoPortal.Infrastructure.Persistence;

public sealed class TablePortalStore(TableServiceClient service) : IPortalStore
{
    private readonly TableClient _videos = service.GetTableClient("Videos");
    private readonly TableClient _shares = service.GetTableClient("Shares");

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await _videos.CreateIfNotExistsAsync(ct);
        await _shares.CreateIfNotExistsAsync(ct);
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

    public async Task SetVideoArchivedAsync(string ownerId, string videoId, bool archived, CancellationToken ct = default)
    {
        var entity = (await _videos.GetEntityAsync<VideoEntity>(ownerId, videoId, cancellationToken: ct)).Value;
        entity.Archived = archived;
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

    private static string Escape(string value) => value.Replace("'", "''", StringComparison.Ordinal);
}

public sealed class VideoEntity : ITableEntity
{
    public string PartitionKey { get; set; } = ""; public string RowKey { get; set; } = "";
    public DateTimeOffset? Timestamp { get; set; } public ETag ETag { get; set; }
    public string OwnerId { get; set; } = ""; public string Title { get; set; } = "";
    public string Description { get; set; } = ""; public string BlobName { get; set; } = "";
    public string FileName { get; set; } = ""; public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = ""; public int Version { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } public bool Archived { get; set; }
    public VideoVersion ToModel() => new(RowKey, OwnerId, Title, Description, BlobName, FileName, SizeBytes, Sha256, Version, CreatedUtc, Archived);
    public static VideoEntity From(VideoVersion v) => new() { PartitionKey = v.OwnerId, RowKey = v.Id, OwnerId = v.OwnerId, Title = v.Title, Description = v.Description, BlobName = v.BlobName, FileName = v.FileName, SizeBytes = v.SizeBytes, Sha256 = v.Sha256, Version = v.Version, CreatedUtc = v.CreatedUtc, Archived = v.Archived };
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
