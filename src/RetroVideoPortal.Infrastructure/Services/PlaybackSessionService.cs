using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Storage;

namespace RetroVideoPortal.Infrastructure.Services;

public sealed class PlaybackSessionService(IPortalStore store, BlobVideoStorage blobs, ShareWorkflow workflow, IConfiguration configuration)
{
    private readonly int _sessionLifetimeMinutes = configuration.GetValue("Playback:SessionLifetimeMinutes", 60);

    public async Task<(PlaybackSessionRecord Session, Uri SasUri, DateTimeOffset SasExpiresUtc)> StartAsync(
        ShareRecord share, VideoVersion video, CancellationToken ct = default)
    {
        ShareWorkflow.EnsureActive(share);
        if (video.Id != share.VideoVersionId || video.OwnerId != share.OwnerId)
            throw new InvalidOperationException("Die Freigabe verweist nicht auf diese Videoversion.");
        if (share.OneTime && share.LinkConsumedUtc is null)
            throw new InvalidOperationException("Der einmalige Freigabelink wurde noch nicht eingelöst.");
        var now = DateTimeOffset.UtcNow;
        var session = new PlaybackSessionRecord(Guid.NewGuid().ToString("N"), share.Id, video.Id,
            PlaybackStatus.Authorized, TransferStatus.AccessGranted, now,
            new[] { now.AddMinutes(_sessionLifetimeMinutes), share.ExpiresUtc }.Min(), null, null, null,
            0, 0, 0, 0, [], [], 1, 0, MeasurementSource.ServerVerified, null);
        await store.AddPlaybackSessionAsync(session, ct);
        var expiresUtc = DateTimeOffset.MinValue;
        var sasUri = await blobs.CreateReadSasAsync(video.BlobName, share.ExpiresUtc, value => expiresUtc = value, ct);
        return (session, sasUri, expiresUtc);
    }

    public async Task<PlaybackHeartbeatResponse> HeartbeatAsync(string shareId, string sessionId,
        string? accessTicket, PlaybackHeartbeatRequest request, CancellationToken ct = default)
    {
        var session = await store.GetPlaybackSessionAsync(shareId, sessionId, ct);
        if (session is null || !TicketMatches(accessTicket, shareId))
            throw new KeyNotFoundException("Die Wiedergabesitzung ist nicht verfügbar.");
        var share = await store.GetShareAsync(shareId, ct);
        if (share is not null && session.VideoVersionId != share.VideoVersionId)
            throw new KeyNotFoundException("Die Wiedergabesitzung gehört nicht zur freigegebenen Videoversion.");
        if (share is null || share.Status != ShareStatus.Active || session.ExpiresUtc <= DateTimeOffset.UtcNow)
        {
            if (session.Status != PlaybackStatus.Revoked)
            {
                var revoked = session with { Status = share?.Status == ShareStatus.Revoked ? PlaybackStatus.Revoked : PlaybackStatus.Expired,
                    TransferStatus = TransferStatus.Unknown, EndedUtc = DateTimeOffset.UtcNow };
                await store.UpdatePlaybackSessionAsync(session, revoked, ct);
            }
            var inactiveStatus = share is null || share.Status == ShareStatus.Expired || session.ExpiresUtc <= DateTimeOffset.UtcNow ? "Expired" : "Revoked";
            return new(false, inactiveStatus == "Revoked", inactiveStatus, "Unknown", session.CurrentPositionSeconds,
                session.PlaybackProgressPercent, null, MeasurementSource.ServerVerified.ToString(), "Die Freigabe ist nicht mehr aktiv.");
        }
        if (session.Status is PlaybackStatus.Revoked or PlaybackStatus.Expired)
            return ToResponse(session, accepted: false, "Die Wiedergabesitzung ist nicht mehr aktiv.");
        ValidateRequest(request);
        if (request.SequenceNumber <= session.LastSequenceNumber)
            return ToResponse(session, accepted: false, "Doppelte oder verspätete Meldung wurde ignoriert.");

        var duration = request.DurationSeconds;
        var position = duration > 0 ? Math.Clamp(request.CurrentPositionSeconds, 0, duration) : 0;
        var played = PlaybackTelemetry.NormalizePlayedRanges(request.PlayedRanges, duration);
        var buffered = PlaybackTelemetry.NormalizePlayedRanges(request.BufferedRanges, duration).Ranges;
        var now = DateTimeOffset.UtcNow;
        var state = request.PlayerState;
        var next = session with
        {
            Status = state,
            TransferStatus = PlaybackTelemetry.TransferFor(state),
            LastHeartbeatUtc = now,
            PlaybackStartedUtc = state == PlaybackStatus.Playing ? session.PlaybackStartedUtc ?? now : session.PlaybackStartedUtc,
            EndedUtc = state == PlaybackStatus.Ended ? session.EndedUtc ?? now : session.EndedUtc,
            CurrentPositionSeconds = position,
            DurationSeconds = duration,
            UniquePlayedSeconds = played.UniqueSeconds,
            PlaybackProgressPercent = played.Percent,
            PlayedRanges = played.Ranges,
            BufferedRanges = buffered,
            PlaybackRate = request.PlaybackRate,
            LastSequenceNumber = request.SequenceNumber,
            MeasurementSource = MeasurementSource.ClientReported,
            ReportedBytes = null
        };
        if (!await store.UpdatePlaybackSessionAsync(session, next, ct))
        {
            var latest = await store.GetPlaybackSessionAsync(shareId, sessionId, ct) ?? session;
            return ToResponse(latest, accepted: false, "Eine neuere Statusmeldung liegt bereits vor.");
        }
        return ToResponse(next, accepted: true);
    }

    public async Task<(Uri SasUri, DateTimeOffset ExpiresUtc)> RenewAsync(string shareId, string sessionId,
        string? accessTicket, CancellationToken ct = default)
    {
        if (!TicketMatches(accessTicket, shareId)) throw new KeyNotFoundException("Die Empfängersitzung ist abgelaufen.");
        var share = await store.GetShareAsync(shareId, ct);
        var session = await store.GetPlaybackSessionAsync(shareId, sessionId, ct);
        if (share is null || share.Status != ShareStatus.Active || session is null ||
            session.ExpiresUtc <= DateTimeOffset.UtcNow || session.Status is PlaybackStatus.Revoked or PlaybackStatus.Expired ||
            session.Status == PlaybackStatus.Ended || session.VideoVersionId != share.VideoVersionId)
            throw new InvalidOperationException("Die Freigabe oder Wiedergabesitzung ist nicht mehr aktiv.");
        var video = await store.GetVideoAsync(share.OwnerId, share.VideoVersionId, ct);
        if (video is null) throw new KeyNotFoundException("Die freigegebene Videoversion wurde nicht gefunden.");
        var expiry = DateTimeOffset.MinValue;
        var sasUri = await blobs.CreateReadSasAsync(video.BlobName, share.ExpiresUtc, value => expiry = value, ct);
        return (sasUri, expiry);
    }

    private bool TicketMatches(string? protectedTicket, string shareId)
    {
        var ticket = workflow.ReadAccessTicket(protectedTicket);
        return ticket?.ShareId == shareId && ticket.Value.ExpiresUtc > DateTimeOffset.UtcNow;
    }

    private static void ValidateRequest(PlaybackHeartbeatRequest request)
    {
        if (request.SequenceNumber < 1) throw new InvalidDataException("Ungültige Heartbeat-Sequenznummer.");
        if (!double.IsFinite(request.CurrentPositionSeconds) || request.CurrentPositionSeconds < 0 ||
            !double.IsFinite(request.DurationSeconds) || request.DurationSeconds < 0 || request.DurationSeconds > 86400)
            throw new InvalidDataException("Ungültige Player-Zeitangabe.");
        if (!double.IsFinite(request.PlaybackRate) || request.PlaybackRate < 0.25 || request.PlaybackRate > 4)
            throw new InvalidDataException("Ungültige Wiedergabegeschwindigkeit.");
        if (request.PlayerState is PlaybackStatus.Created or PlaybackStatus.Revoked or PlaybackStatus.Expired or PlaybackStatus.Unknown or PlaybackStatus.Interrupted)
            throw new InvalidDataException("Ungültiger Player-Status.");
    }

    private static PlaybackHeartbeatResponse ToResponse(PlaybackSessionRecord session, bool accepted, string? message = null) =>
        new(accepted, session.Status == PlaybackStatus.Revoked, session.Status.ToString(), session.TransferStatus.ToString(),
            session.CurrentPositionSeconds, session.PlaybackProgressPercent, null, session.MeasurementSource.ToString(), message);
}
