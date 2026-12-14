using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Services;
using RetroVideoPortal.Infrastructure.Storage;

namespace RetroVideoPortal.Web.Pages.Recipient;

[EnableRateLimiting("recipient-code")]
public sealed class AccessModel(ShareWorkflow workflow, PlaybackSessionService playback, IPortalStore store, IConfiguration configuration, IWebHostEnvironment environment, HlsService hls) : PageModel
{
    [BindProperty] public CodeInput Input { get; set; } = new();
    [FromRoute] public string Token { get; set; } = "";
    public ShareRecord? Share { get; private set; }
    public string VideoTitle { get; private set; } = "";
    public string VideoDescription { get; private set; } = "";
    public string? Notice { get; private set; }
    public bool Authorized { get; private set; }
    public bool CodeWasRequested { get; private set; }
    public string? ExternalPlayerUrl { get; private set; }
    public string? PlaybackSessionId { get; private set; }
    public string? HlsUrl { get; private set; }
    public DateTimeOffset PlaybackSasExpiresUtc { get; private set; }
    public int HeartbeatIntervalSeconds { get; } = configuration.GetValue("Playback:HeartbeatSeconds", 10);
    public int RenewalLeadSeconds { get; } = configuration.GetValue("Playback:RenewalLeadSeconds", 60);

    public async Task<IActionResult> OnGetAsync(string token)
    {
        Token = token;
        await LoadAsync();
        if (Share is null) return Page();
        var ticket = workflow.ReadAccessTicket(Request.Cookies["rvp-recipient"]);
        Authorized = ticket?.ShareId == Share.Id && Share.Status == ShareStatus.Active;
        if (Share.OneTime && Share.LinkConsumedUtc.HasValue && !Authorized) Share = null;
        if (Authorized && ticket.HasValue)
        {
            var video = await store.GetVideoAsync(Share!.OwnerId, Share.VideoVersionId, HttpContext.RequestAborted);
            if (video is not null)
            {
                try
                {
                    var state = await hls.GetStateAsync(video.BlobName, HttpContext.RequestAborted);
                    if (MediaFormats.IsWmv(video.BlobName) && !await hls.HasPlayableCopyAsync(video.BlobName, HttpContext.RequestAborted))
                        throw new InvalidOperationException(state == HlsState.Failed
                            ? "Dieses WMV-Video konnte nicht konvertiert werden. Es steht nur als Download zur Verfügung."
                            : "Dieses Video wird noch für die Wiedergabe konvertiert. Bitte später erneut öffnen.");
                    var created = await playback.StartAsync(Share, video, HttpContext.RequestAborted);
                    PlaybackSessionId = created.Session.Id;
                    PlaybackSasExpiresUtc = created.SasExpiresUtc;
                    ExternalPlayerUrl = created.SasUri.ToString();
                    if (state == HlsState.Ready)
                        HlsUrl = $"/hls/{Share.Id}/{HlsLayout.MasterPlaylist}";
                }
                catch (InvalidOperationException e) { Notice = e.Message; }
            }
        }
        return Page();
    }

    public async Task<IActionResult> OnPostRequestCodeAsync(string token)
    {
        Token = token;
        try
        {
            await workflow.RequestCodeAsync(Token, HttpContext.RequestAborted);
            Notice = "Einmalcode an die hinterlegte .test-Adresse gesendet. Bitte Mailpit öffnen.";
            CodeWasRequested = true;
        }
        catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException)
        { Notice = e.Message; }
        await LoadAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostVerifyCodeAsync(string token)
    {
        Token = token;
        if (!ModelState.IsValid) { CodeWasRequested = true; await LoadAsync(); return Page(); }
        try
        {
            if (await workflow.VerifyCodeAsync(Token, Input.Code, HttpContext.RequestAborted))
            {
                var share = await workflow.FindByRawTokenAsync(Token, HttpContext.RequestAborted);
                if (share is null) return NotFound();
                var playbackLifetime = TimeSpan.FromMinutes(configuration.GetValue("Playback:SessionLifetimeMinutes", 60));
                Response.Cookies.Append("rvp-recipient", workflow.CreateAccessTicket(share.Id, share.ExpiresUtc, playbackLifetime), new CookieOptions
                {
                    HttpOnly = true, Secure = !environment.IsDevelopment() || Request.IsHttps, SameSite = SameSiteMode.Strict,
                    Expires = DateTimeOffset.UtcNow.Add(playbackLifetime), IsEssential = true, Path = "/"
                });
                return RedirectToPage("/Recipient/Access", new { token = Token });
            }
            Notice = "Code ist falsch, abgelaufen, verbraucht oder die Freigabe wurde widerrufen. Maximal fünf Fehlversuche.";
            CodeWasRequested = true;
        }
        catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException)
        { Notice = e.Message; }
        await LoadAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostAcknowledgeAsync(string token)
    {
        Token = token;
        await LoadAsync();
        if (Share is null) return NotFound();
        var ticket = workflow.ReadAccessTicket(Request.Cookies["rvp-recipient"]);
        if (ticket?.ShareId != Share.Id) return Forbid();
        var success = await workflow.AcknowledgeAsync(Share.Id, HttpContext.RequestAborted);
        Notice = success ? "Kenntnisnahme wurde gespeichert." : "Kenntnisnahme konnte nicht gespeichert werden.";
        Authorized = success || Share.AcknowledgedUtc.HasValue;
        if (success) Share = await store.GetShareAsync(Share.Id, HttpContext.RequestAborted);
        return Page();
    }

    private async Task LoadAsync()
    {
        Share = await workflow.FindByRawTokenAsync(Token, HttpContext.RequestAborted);
        if (Share is null || Share.Status != ShareStatus.Active) { Share = null; return; }
        var video = await store.GetVideoAsync(Share.OwnerId, Share.VideoVersionId, HttpContext.RequestAborted);
        if (video is null) { Share = null; return; }
        VideoTitle = video.Title;
        VideoDescription = video.Description;
    }

    public sealed class CodeInput { [Required, RegularExpression("^[0-9]{6}$")] public string Code { get; set; } = ""; }
}
