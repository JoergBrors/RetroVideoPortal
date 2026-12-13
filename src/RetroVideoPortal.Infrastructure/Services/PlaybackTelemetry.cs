using RetroVideoPortal.Core;

namespace RetroVideoPortal.Infrastructure.Services;

public static class PlaybackTelemetry
{
    public const int MaximumRanges = 100;

    public static (IReadOnlyList<MediaTimeRange> Ranges, double UniqueSeconds, double Percent) NormalizePlayedRanges(
        IReadOnlyList<MediaTimeRange>? input, double durationSeconds)
    {
        if (!double.IsFinite(durationSeconds) || durationSeconds <= 0 || durationSeconds > 24 * 60 * 60)
            return ([], 0, 0);
        if (input is null || input.Count == 0) return ([], 0, 0);
        if (input.Count > MaximumRanges) throw new InvalidDataException("Zu viele Player-Zeitbereiche.");

        var ranges = new List<MediaTimeRange>(input.Count);
        foreach (var range in input)
        {
            if (!double.IsFinite(range.Start) || !double.IsFinite(range.End) || range.Start < 0 || range.End <= range.Start)
                throw new InvalidDataException("Ungültiger Player-Zeitbereich.");
            var start = Math.Clamp(range.Start, 0, durationSeconds);
            var end = Math.Clamp(range.End, 0, durationSeconds);
            if (end > start) ranges.Add(new MediaTimeRange(start, end));
        }

        var merged = new List<MediaTimeRange>();
        foreach (var range in ranges.OrderBy(x => x.Start).ThenBy(x => x.End))
        {
            if (merged.Count == 0 || range.Start > merged[^1].End)
            {
                merged.Add(range);
                continue;
            }
            merged[^1] = merged[^1] with { End = Math.Max(merged[^1].End, range.End) };
        }
        var unique = merged.Sum(x => x.End - x.Start);
        return (merged, unique, Math.Clamp(unique / durationSeconds * 100, 0, 100));
    }

    public static TransferStatus TransferFor(PlaybackStatus state) => state switch
    {
        PlaybackStatus.Created or PlaybackStatus.Authorized => TransferStatus.AccessGranted,
        PlaybackStatus.Loading or PlaybackStatus.Ready or PlaybackStatus.Buffering => TransferStatus.Loading,
        PlaybackStatus.Playing or PlaybackStatus.Paused or PlaybackStatus.Seeking => TransferStatus.Transferring,
        PlaybackStatus.Interrupted => TransferStatus.Interrupted,
        PlaybackStatus.Error => TransferStatus.Failed,
        _ => TransferStatus.Unknown
    };

    public static PlaybackStatus InactiveStatus(PlaybackSessionRecord session, DateTimeOffset now, TimeSpan timeout)
    {
        if (session.ExpiresUtc <= now) return PlaybackStatus.Expired;
        if (session.Status is PlaybackStatus.Ended or PlaybackStatus.Error or PlaybackStatus.Revoked) return session.Status;
        if (session.LastHeartbeatUtc is null || now - session.LastHeartbeatUtc > timeout)
            return PlaybackStatus.Interrupted;
        return session.Status;
    }
}
