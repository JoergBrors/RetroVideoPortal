using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using RetroVideoPortal.Infrastructure.Storage;

namespace RetroVideoPortal.Web.Pages.Upload;

public sealed class IndexModel(IConfiguration configuration, UploadCoordinator uploads) : PageModel
{
    public string UserQuotaText { get; private set; } = "10 GiB";

    public void OnGet()
    {
        var bytes = configuration.GetValue<long>("Uploads:MaxBytesPerUser", 10L * 1024 * 1024 * 1024);
        UserQuotaText = bytes >= 1024L * 1024 * 1024
            ? $"{bytes / (1024d * 1024 * 1024):0.##} GiB" : $"{bytes / (1024d * 1024):0.##} MiB";
    }

    public async Task<IActionResult> OnPostClearCacheAsync(CancellationToken ct)
    {
        var owner = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (owner is null) return Challenge();
        var count = await uploads.ClearTemporaryCacheAsync(owner, ct);
        TempData["UploadCacheMessage"] = count == 0
            ? "Keine abgelaufenen oder abgeschlossenen Uploadreste zum Leeren gefunden. Uploads mit noch gültiger SAS-Berechtigung bleiben geschützt."
            : $"{count} temporäre Uploaddatei(en) gelöscht. Uploads mit noch gültiger SAS-Berechtigung bleiben geschützt.";
        return RedirectToPage();
    }
}
