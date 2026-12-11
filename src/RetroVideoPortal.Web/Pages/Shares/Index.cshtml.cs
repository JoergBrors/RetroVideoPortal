using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using RetroVideoPortal.Core;

namespace RetroVideoPortal.Web.Pages.Shares;

public sealed class IndexModel(IPortalStore store) : PageModel
{
    public List<ShareRow> Rows { get; private set; } = [];

    public async Task OnGetAsync()
    {
        var owner = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var shares = await store.ListSharesAsync(owner);
        var videos = (await store.ListVideosAsync(owner, includeArchived: true)).ToDictionary(x => x.Id);
        Rows = shares.Select(s => new ShareRow(s.Id, videos.GetValueOrDefault(s.VideoVersionId)?.Title ?? "Video entfernt",
            videos.GetValueOrDefault(s.VideoVersionId)?.Version ?? 1, s.RecipientEmail, s.MailStatus.ToString(), s.SimulatedDelivery,
            s.Status switch { ShareStatus.Active => "Aktiv", ShareStatus.Expired => "Abgelaufen", _ => "Widerrufen" },
            s.AcknowledgmentStatus switch { AcknowledgmentStatus.NotRequired => "Nicht erforderlich", AcknowledgmentStatus.Confirmed => "Bestätigt", _ => "Ausstehend" },
            s.ExpiresUtc, s.OneTime, s.LinkConsumedUtc.HasValue)).ToList();
    }

    public async Task<IActionResult> OnPostRevokeAsync(string shareId)
    {
        var share = await store.GetShareAsync(shareId);
        if (share is null || share.OwnerId != User.FindFirstValue(ClaimTypes.NameIdentifier)) return NotFound();
        await store.RevokeShareAsync(shareId);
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
        bool Simulated, string Status, string Acknowledgment, DateTimeOffset ExpiresUtc, bool OneTime, bool Consumed);
}
