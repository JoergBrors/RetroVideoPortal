using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using RetroVideoPortal.Infrastructure.Storage;

namespace RetroVideoPortal.Web.Pages.Upload;

public sealed class IndexModel(IConfiguration configuration, UploadCoordinator uploads) : PageModel
{
    public string UserQuotaText { get; private set; } = "10 GiB";
    public bool IsEntraStorage => string.Equals(configuration["Storage:AuthMode"], "Entra", StringComparison.OrdinalIgnoreCase);
    public string ConfiguredPortalOrigin => configuration["Portal:PublicOrigin"] ?? "http://localhost:8080";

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
        var count = await uploads.ClearTemporaryCacheAsync(owner, ct, cancelIncomplete: true);
        TempData["UploadCacheMessage"] = count == 0
            ? "Keine löschbaren temporären Uploadreste gefunden. Uploads, deren serverseitige Prüfung läuft, bleiben geschützt."
            : $"{count} temporäre Uploaddatei(en) gelöscht und unvollständige Uploads abgebrochen. Uploads, deren serverseitige Prüfung läuft, bleiben geschützt.";
        return RedirectToPage();
    }
}
