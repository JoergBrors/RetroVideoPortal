using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Security;

namespace RetroVideoPortal.Infrastructure.Services;

public sealed class ShareWorkflow(IPortalStore store, IPortalMailSender mail, PortalSecrets secrets,
    IDataProtectionProvider protection, IConfiguration configuration)
{
    private readonly IDataProtector _accessProtector = protection.CreateProtector("retroVideoPortal.recipient-access.v1");
    private readonly string _baseUrl = (configuration["Portal:BaseUrl"] ?? "http://localhost:8080").TrimEnd('/');

    public async Task<ShareRecord> CreateShareAsync(string ownerId, VideoVersion video, string recipient,
        string message, ShareMode mode, DateTimeOffset expiresUtc, bool oneTime, CancellationToken ct)
    {
        if (!string.Equals(video.OwnerId, ownerId, StringComparison.Ordinal)) throw new UnauthorizedAccessException();
        var upload = await store.GetUploadSessionAsync(ownerId, video.Id, ct);
        if (upload is not null && upload.Status is not (UploadStatus.Completed or UploadStatus.Finalized))
            throw new InvalidOperationException("Diese Videoversion ist erst nach abgeschlossener Upload-Finalisierung freigabefähig.");
        if (!recipient.Contains('@') || !recipient.Split('@').Last().EndsWith(".test", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Lokale E-Mail-Freigaben sind auf synthetische .test-Adressen beschränkt.");
        if (expiresUtc <= DateTimeOffset.UtcNow || expiresUtc > DateTimeOffset.UtcNow.AddDays(30))
            throw new InvalidDataException("Die Gültigkeit muss zwischen jetzt und 30 Tagen liegen.");
        if (message.Length > 2000) throw new InvalidDataException("Der Nachrichtentext ist zu lang.");

        var token = secrets.NewAccessToken();
        var share = new ShareRecord(Guid.NewGuid().ToString("N"), ownerId, video.Id, video.Id, recipient.Trim(), message.Trim(),
            mode, DateTimeOffset.UtcNow, expiresUtc, secrets.HashAccessToken(token), false, MailStatus.Created, false, null, oneTime);
        await store.AddShareAsync(share, ct);
        var link = $"{_baseUrl}/r/{Uri.EscapeDataString(token)}";
        try
        {
            await mail.SendShareLinkAsync(share.RecipientEmail, video.Title, share.Message, link, ct);
            await store.SetMailStatusAsync(share.Id, MailStatus.Sent, false, ct);
            await store.RecordMailEventAsync(new MailEventRecord(Guid.NewGuid().ToString("N"), share.Id, MailStatus.Sent, DateTimeOffset.UtcNow, false, "Von Mailpit/SMTP angenommen (lokaler Testversand)."), ct);
        }
        catch
        {
            await store.SetMailStatusAsync(share.Id, MailStatus.Failed, false, ct);
            await store.RecordMailEventAsync(new MailEventRecord(Guid.NewGuid().ToString("N"), share.Id, MailStatus.Failed, DateTimeOffset.UtcNow, false, "Lokaler SMTP-Versand fehlgeschlagen."), ct);
            throw;
        }
        return share;
    }

    public Task<ShareRecord?> FindByRawTokenAsync(string token, CancellationToken ct) =>
        store.FindShareByTokenDigestAsync(secrets.HashAccessToken(token), ct);

    public async Task<DateTimeOffset> RequestCodeAsync(string rawToken, CancellationToken ct)
    {
        var share = await FindByRawTokenAsync(rawToken, ct) ?? throw new KeyNotFoundException("Freigabe nicht gefunden.");
        EnsureActive(share);
        if (share.OneTime && share.LinkConsumedUtc.HasValue) throw new InvalidOperationException("Dieser einmalige Freigabelink wurde bereits verwendet.");
        var challenge = await store.GetChallengeAsync(share.Id, ct);
        var now = DateTimeOffset.UtcNow;
        if (challenge is not null && challenge.LastSentUtc > now.AddMinutes(-1))
            throw new InvalidOperationException("Bitte warten Sie mindestens eine Minute, bevor ein neuer Code angefordert wird.");
        var code = secrets.NewCode();
        var next = new ChallengeRecord(share.Id, secrets.HashCode(code), now.AddMinutes(10), 0, now, null);
        await store.SetChallengeAsync(next, ct);
        try { await mail.SendAccessCodeAsync(share.RecipientEmail, (await store.GetVideoByIdAsync(share.VideoVersionId, ct))?.Title ?? "Video", code, ct); }
        catch { throw new InvalidOperationException("Der Einmalcode konnte nicht über Mailpit zugestellt werden."); }
        return next.ExpiresUtc;
    }

    public async Task<bool> VerifyCodeAsync(string rawToken, string suppliedCode, CancellationToken ct)
    {
        var share = await FindByRawTokenAsync(rawToken, ct) ?? throw new KeyNotFoundException("Freigabe nicht gefunden.");
        EnsureActive(share);
        if (share.OneTime && share.LinkConsumedUtc.HasValue) return false;
        var challenge = await store.GetChallengeAsync(share.Id, ct);
        if (challenge is null || challenge.ConsumedUtc.HasValue || challenge.ExpiresUtc <= DateTimeOffset.UtcNow || challenge.Attempts >= 5)
            return false;
        var candidate = Convert.FromHexString(secrets.HashCode(suppliedCode));
        var expected = Convert.FromHexString(challenge.CodeDigest);
        var correct = candidate.Length == expected.Length && CryptographicOperations.FixedTimeEquals(candidate, expected);
        var next = correct
            ? challenge with { ConsumedUtc = DateTimeOffset.UtcNow }
            : challenge with { Attempts = challenge.Attempts + 1 };
        if (!await store.UpdateChallengeIfCurrentAsync(challenge, next, ct)) return false;
        if (correct && share.OneTime && !await store.TryConsumeOneTimeLinkAsync(share.Id, DateTimeOffset.UtcNow, ct)) return false;
        return correct;
    }

    public string CreateAccessTicket(string shareId, DateTimeOffset expiry, TimeSpan? lifetime = null)
    {
        var expires = DateTimeOffset.UtcNow.Add(lifetime ?? TimeSpan.FromMinutes(5));
        if (expiry < expires) expires = expiry;
        return _accessProtector.Protect(shareId + "|" + expires.ToUnixTimeSeconds());
    }

    public (string ShareId, DateTimeOffset ExpiresUtc)? ReadAccessTicket(string? protectedTicket)
    {
        if (string.IsNullOrWhiteSpace(protectedTicket)) return null;
        try
        {
            var value = _accessProtector.Unprotect(protectedTicket).Split('|');
            if (value.Length != 2 || !long.TryParse(value[1], out var unix)) return null;
            var expires = DateTimeOffset.FromUnixTimeSeconds(unix);
            return expires > DateTimeOffset.UtcNow ? (value[0], expires) : null;
        }
        catch (CryptographicException) { return null; }
    }

    public async Task<bool> AcknowledgeAsync(string shareId, CancellationToken ct)
    {
        var share = await store.GetShareAsync(shareId, ct);
        if (share is null || share.Mode != ShareMode.AcknowledgmentRequired || share.Status != ShareStatus.Active) return false;
        return await store.TryAcknowledgeAsync(shareId,
            new AcknowledgmentRecord(share.RecipientEmail, share.Id, share.VideoVersionId, DateTimeOffset.UtcNow), ct);
    }

    public static void EnsureActive(ShareRecord share)
    {
        if (share.Status != ShareStatus.Active) throw new InvalidOperationException("Diese Freigabe ist abgelaufen oder widerrufen.");
    }
}
