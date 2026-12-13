using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Services;

namespace RetroVideoPortal.Web.Pages.Shares;

[EnableRateLimiting("email-sending")]
public sealed class CreateModel(IPortalStore store, ShareWorkflow workflow) : PageModel
{
    [BindProperty] public ShareInput Input { get; set; } = new();
    public IReadOnlyList<VideoVersion> Videos { get; private set; } = [];
    public async Task OnGetAsync() => await LoadAsync();

    public async Task<IActionResult> OnPostAsync()
    {
        await LoadAsync();
        if (!ModelState.IsValid) return Page();
        var ownerId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var video = await store.GetVideoAsync(ownerId, Input.VideoId);
        if (video is null) { ModelState.AddModelError(string.Empty, "Videoversion wurde nicht gefunden."); return Page(); }
        try
        {
            var mode = Enum.Parse<ShareMode>(Input.Mode);
            await workflow.CreateShareAsync(ownerId, video, Input.Recipient, Input.Message ?? "", mode,
                DateTimeOffset.UtcNow.AddHours(Input.DurationHours), Input.OneTime, HttpContext.RequestAborted);
            return RedirectToPage("/Shares/Index");
        }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException)
        { ModelState.AddModelError(string.Empty, e.Message); return Page(); }
    }

    private async Task LoadAsync() => Videos = await store.ListVideosAsync(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    public sealed class ShareInput
    {
        [Required] public string VideoId { get; set; } = "";
        [Required, EmailAddress, StringLength(254)] public string Recipient { get; set; } = "";
        [Range(1, 720)] public int DurationHours { get; set; } = 24;
        [StringLength(2000)] public string? Message { get; set; }
        public string Mode { get; set; } = nameof(ShareMode.DeliveryOnly);
        public bool OneTime { get; set; }
    }
}
