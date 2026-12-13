using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;

namespace RetroVideoPortal.Web.Pages.Upload;

public sealed class IndexModel(IConfiguration configuration) : PageModel
{
    public string UserQuotaText { get; private set; } = "10 GiB";

    public void OnGet()
    {
        var bytes = configuration.GetValue<long>("Uploads:MaxBytesPerUser", 10L * 1024 * 1024 * 1024);
        UserQuotaText = bytes >= 1024L * 1024 * 1024
            ? $"{bytes / (1024d * 1024 * 1024):0.##} GiB" : $"{bytes / (1024d * 1024):0.##} MiB";
    }
}
