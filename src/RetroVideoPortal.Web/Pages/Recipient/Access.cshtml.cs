using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Services;

namespace RetroVideoPortal.Web.Pages.Recipient;

[EnableRateLimiting("recipient-code")]
public sealed class AccessModel(ShareWorkflow workflow, IPortalStore store, IConfiguration configuration) : PageModel
{
    [BindProperty] public CodeInput Input { get; set; } = new();
    [FromRoute] public string Token { get; set; } = "";
    public ShareRecord? Share { get; private set; }
    public string VideoTitle { get; private set; } = "";
    public string? Notice { get; private set; }
    public bool Authorized { get; private set; }
    public bool CodeWasRequested { get; private set; }
    public string? ExternalPlayerUrl { get; private set; }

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
            var origin = (configuration["Portal:PublicOrigin"] ?? $"{Request.Scheme}://{Request.Host}").TrimEnd('/');
            var playerTicket = workflow.CreateAccessTicket(Share!.Id, Share.ExpiresUtc);
            ExternalPlayerUrl = $"{origin}/watch/{Uri.EscapeDataString(Share.Id)}?ticket={Uri.EscapeDataString(playerTicket)}";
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
                Response.Cookies.Append("rvp-recipient", workflow.CreateAccessTicket(share.Id, share.ExpiresUtc), new CookieOptions
                {
                    HttpOnly = true, Secure = Request.IsHttps, SameSite = SameSiteMode.Strict,
                    Expires = DateTimeOffset.UtcNow.AddMinutes(5), IsEssential = true, Path = "/"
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
        var video = await store.GetVideoByIdAsync(Share.VideoVersionId, HttpContext.RequestAborted);
        if (video is null) { Share = null; return; }
        VideoTitle = video.Title;
    }

    public sealed class CodeInput { [Required, RegularExpression("^[0-9]{6}$")] public string Code { get; set; } = ""; }
}
