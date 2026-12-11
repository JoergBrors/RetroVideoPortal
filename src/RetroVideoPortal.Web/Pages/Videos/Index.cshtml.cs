using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using RetroVideoPortal.Core;

namespace RetroVideoPortal.Web.Pages.Videos;

public sealed class IndexModel(IPortalStore store) : PageModel
{
    public IReadOnlyList<VideoVersion> Videos { get; private set; } = [];
    public async Task OnGetAsync() => Videos = await store.ListVideosAsync(User.FindFirstValue(ClaimTypes.NameIdentifier)!, includeArchived: true);
    public async Task<IActionResult> OnPostArchiveAsync(string videoId)
    {
        await store.SetVideoArchivedAsync(User.FindFirstValue(ClaimTypes.NameIdentifier)!, videoId, true);
        return RedirectToPage();
    }
    public string Size(long bytes) => bytes >= 1024L * 1024 * 1024 ? $"{bytes / (1024d * 1024 * 1024):0.##} GiB" : $"{bytes / (1024d * 1024):0.##} MiB";
}
