using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Services;

namespace RetroVideoPortal.Web.Pages.Shares;

public sealed class IndexModel(IPortalStore store) : PageModel
{
    public List<ShareRow> Rows { get; private set; } = [];

    public async Task OnGetAsync()
    {
        var owner = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var shares = await store.ListSharesAsync(owner);
        var videos = (await store.ListVideosAsync(owner, includeArchived: true)).ToDictionary(x => x.Id);
        var playbackTasks = shares.ToDictionary(s => s.Id, s => store.ListPlaybackSessionsAsync(s.Id));
        await Task.WhenAll(playbackTasks.Values);
        var now = DateTimeOffset.UtcNow;
        Rows = [];
        foreach (var s in shares)
        {
            var latest = playbackTasks[s.Id].Result.OrderByDescending(x => x.CreatedUtc).FirstOrDefault();
            if (latest is not null)
            {
                var inactive = PlaybackTelemetry.InactiveStatus(latest, now, TimeSpan.FromMinutes(2));
                if (inactive == PlaybackStatus.Interrupted && latest.Status is not (PlaybackStatus.Ended or PlaybackStatus.Error or PlaybackStatus.Revoked or PlaybackStatus.Expired))
                {
                    var interrupted = latest with { Status = PlaybackStatus.Interrupted, TransferStatus = TransferStatus.Interrupted };
                    if (await store.UpdatePlaybackSessionAsync(latest, interrupted)) latest = interrupted;
                }
            }
            var playbackStatus = latest is null ? "Keine Sitzung" : latest.Status.ToString();
            var transferStatus = latest?.TransferStatus.ToString() ?? "Unknown";
            var progress = latest is null ? "—" : $"{latest.PlaybackProgressPercent:0.#}%";
            var source = latest?.MeasurementSource.ToString() ?? "Unknown";
            Rows.Add(new ShareRow(s.Id, videos.GetValueOrDefault(s.VideoVersionId)?.Title ?? "Video entfernt",
                videos.GetValueOrDefault(s.VideoVersionId)?.Version ?? 1, s.RecipientEmail, s.MailStatus.ToString(), s.SimulatedDelivery,
                s.Status switch { ShareStatus.Active => "Aktiv", ShareStatus.Expired => "Abgelaufen", _ => "Widerrufen" },
                s.AcknowledgmentStatus switch { AcknowledgmentStatus.NotRequired => "Nicht erforderlich", AcknowledgmentStatus.Confirmed => "Bestätigt", _ => "Ausstehend" },
                s.ExpiresUtc, s.OneTime, s.LinkConsumedUtc.HasValue, playbackStatus, transferStatus, progress, source,
                latest?.LastHeartbeatUtc));
        }
    }

    public async Task<IActionResult> OnPostRevokeAsync(string shareId)
    {
        var share = await store.GetShareAsync(shareId);
        if (share is null || share.OwnerId != User.FindFirstValue(ClaimTypes.NameIdentifier)) return NotFound();
        await store.RevokeShareAsync(shareId);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDeleteAsync(string shareId, CancellationToken ct)
    {
        var share = await store.GetShareAsync(shareId, ct);
        if (share is null || share.OwnerId != User.FindFirstValue(ClaimTypes.NameIdentifier)) return NotFound();
        await store.DeleteShareAsync(shareId, ct);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostSimulateDeliveryAsync(string shareId)
    {
        var share = await store.GetShareAsync(shareId);
        if (share is null || share.OwnerId != User.FindFirstValue(ClaimTypes.NameIdentifier) || share.MailStatus != MailStatus.Sent) return NotFound();
        var at = DateTimeOffset.UtcNow;
        await store.SetMailStatusAsync(shareId, MailStatus.Delivered, true);
        await store.RecordMailEventAsync(new MailEventRecord(Guid.NewGuid().ToString("N"), shareId, MailStatus.Delivered, at, true,
            "Von einem Admin manuell als lokales Testereignis simuliert; Mailpit meldet keine externe Zustellung."));
        return RedirectToPage();
    }

    public sealed record ShareRow(string ShareId, string VideoTitle, int Version, string Email, string MailStatus,
        bool Simulated, string Status, string Acknowledgment, DateTimeOffset ExpiresUtc, bool OneTime, bool Consumed,
        string PlaybackStatus, string TransferStatus, string Progress, string MeasurementSource, DateTimeOffset? LastHeartbeatUtc);
}
