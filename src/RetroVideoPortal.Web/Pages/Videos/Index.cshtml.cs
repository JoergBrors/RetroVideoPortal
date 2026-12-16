using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Ai;
using RetroVideoPortal.Infrastructure.Storage;

namespace RetroVideoPortal.Web.Pages.Videos;

public sealed class IndexModel(IPortalStore store, BlobVideoStorage blobs, DescriptionBatchService batches, IConfiguration configuration, HlsService hls, RetroVideoPortal.Infrastructure.Workers.TranscodeJobQueue queue, RetroVideoPortal.Infrastructure.Workers.WorkerRegistry registry) : PageModel
{
    public string StorageLocation => string.Equals(configuration["Storage:AuthMode"], "Entra", StringComparison.OrdinalIgnoreCase)
        ? $"Azure Storage ({configuration["Storage:AccountName"]})"
        : "Lokaler Storage (Azurite bzw. Connection-String)";
    public IReadOnlyList<VideoVersion> Videos { get; private set; } = [];
    public IReadOnlyDictionary<string, DescriptionJobView> Descriptions { get; private set; } = new Dictionary<string, DescriptionJobView>();
    public Dictionary<string, ConversionStatus> Conversions { get; } = [];
    public async Task OnGetAsync()
    {
        var owner = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        Videos = await store.ListVideosAsync(owner, includeArchived: true);
        if (hls.Enabled)
        {
            var jobs = RetroVideoPortal.Infrastructure.Workers.TranscodeStatusView.ForVideos(
                await queue.ListAsync(HttpContext.RequestAborted), await registry.ListAsync(HttpContext.RequestAborted), DateTimeOffset.UtcNow);
            foreach (var video in Videos)
            {
                var status = await hls.GetConversionAsync(video.BlobName, HttpContext.RequestAborted);
                if (!status.Final && jobs.TryGetValue(video.BlobName, out var info)) status = status with { Text = info.Text, Percent = info.Percent ?? status.Percent };
                Conversions[video.Id] = status;
            }
        }
        Descriptions = (await batches.ListAsync(owner, HttpContext.RequestAborted)).ToDictionary(job => job.VideoId);
    }
    public async Task<IActionResult> OnPostApplyDescriptionAsync(string videoId, CancellationToken ct)
    {
        var owner = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var job = (await batches.ListAsync(owner, ct)).FirstOrDefault(x => x.VideoId == videoId && x.Status == "Completed");
        if (job is null || await store.GetVideoAsync(owner, videoId, ct) is null) return NotFound();
        await store.SetVideoDescriptionAsync(owner, videoId, job.Description, ct);
        await batches.RemoveAsync(owner, videoId, ct);
        await HttpContext.RequestServices.GetRequiredService<RetroVideoPortal.Infrastructure.Ai.Analysis.AiAnalysisService>().DeleteForVideoAsync(videoId, ct);
        TempData["VideoMessage"] = "KI-Vorschlag als Beschreibung übernommen.";
        return RedirectToPage();
    }
    public async Task<IActionResult> OnPostArchiveAsync(string videoId)
    {
        await store.SetVideoArchivedAsync(User.FindFirstValue(ClaimTypes.NameIdentifier)!, videoId, true);
        return RedirectToPage();
    }
    public async Task<IActionResult> OnPostDeleteAsync(string videoId, CancellationToken ct)
    {
        var owner = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var video = await store.GetVideoAsync(owner, videoId, ct);
        if (video is null) return NotFound();
        foreach (var share in await store.ListSharesAsync(owner, ct))
            if (share.VideoVersionId == videoId && !share.Revoked)
                await store.RevokeShareAsync(share.Id, ct);
        await blobs.DeleteAsync(blobs.VideoContainerName, video.BlobName, ct);
        await blobs.DeleteThumbnailAsync(video.BlobName, ct);
        await batches.RemoveAsync(owner, videoId, ct);
        await store.DeleteVideoAsync(owner, videoId, ct);
        TempData["VideoMessage"] = "Video und zugehörige aktive Freigaben wurden gelöscht.";
        return RedirectToPage();
    }
    public string Size(long bytes) => bytes >= 1024L * 1024 * 1024 ? $"{bytes / (1024d * 1024 * 1024):0.##} GiB" : $"{bytes / (1024d * 1024):0.##} MiB";
}
