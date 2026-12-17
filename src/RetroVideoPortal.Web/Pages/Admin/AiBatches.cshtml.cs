using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Ai.Analysis;

namespace RetroVideoPortal.Web.Pages.Admin;

public sealed class AiBatchesModel(AiAnalysisService analysis, IPortalStore store) : PageModel
{
    public IReadOnlyList<AiBatch> Batches { get; private set; } = [];
    public IReadOnlyDictionary<string, AiAnalysisJob> Jobs { get; private set; } = null!;
    public Dictionary<string, string> Titles { get; } = [];
    public HashSet<string> OwnVideos { get; } = [];
    public IReadOnlyList<AiAnalysisJob> Waiting { get; private set; } = [];
    public AiAnalysisSettings Settings => analysis.Settings;

    public async Task OnGetAsync(CancellationToken ct)
    {
        var jobs = await analysis.ListAsync(ct);
        Jobs = jobs.ToDictionary(j => j.JobId);
        Batches = await analysis.BatchesAsync(ct);
        Waiting = jobs.Where(j => !j.IsFinished && !j.DataSent).ToList();
        foreach (var id in Batches.SelectMany(b => b.Items).Select(i => i.VideoVersionId).Concat(Waiting.Select(j => j.VideoVersionId)).Distinct())
        {
            var video = await store.GetVideoByIdAsync(id, ct);
            Titles[id] = video?.Title ?? "(gelöscht)";
            // Die Analyseseite zeigt nur eigene Videos.
            if (video is not null && video.OwnerId == User.FindFirstValue(ClaimTypes.NameIdentifier)) OwnVideos.Add(id);
        }
    }

    public async Task<IActionResult> OnPostSendNowAsync()
    {
        // Ohne Abbruch durch den Browser: eine unterbrochene Übermittlung wäre unklar.
        await analysis.SendNowAsync(CancellationToken.None);
        TempData["AiBatch"] = "Bereite Aufträge wurden gesendet, soweit Freigaben, Budget und Batch-Grenze es zulassen.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostCheckAsync(string jobId)
    {
        TempData["AiBatch"] = await analysis.CheckNowAsync(jobId ?? "", CancellationToken.None);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostLinkAsync(string key, string providerBatchId, CancellationToken ct)
    {
        TempData["AiBatch"] = await analysis.LinkBatchAsync(key ?? "", providerBatchId ?? "", ct);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnGetBatchAsync(string key, CancellationToken ct) =>
        await analysis.BatchExportAsync(key ?? "", ct) is { } json ? File(Encoding.UTF8.GetBytes(json), "application/json", $"batch-{key}.json") : NotFound();

    public async Task<IActionResult> OnGetResultAsync(string jobId, CancellationToken ct) =>
        (await analysis.ListAsync(ct)).FirstOrDefault(j => j.JobId == jobId) is { } job && await analysis.ResultAsync(job, ct) is { } result
            ? File(JsonSerializer.SerializeToUtf8Bytes(result, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }), "application/json", $"ergebnis-{job.JobId}.json")
            : NotFound();
}
