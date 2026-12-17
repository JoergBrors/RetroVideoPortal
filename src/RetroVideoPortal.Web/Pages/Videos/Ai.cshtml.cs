using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Ai.Analysis;

namespace RetroVideoPortal.Web.Pages.Videos;

/// <summary>Analyse eines eigenen Videos. Fremde Videos sind wie nicht vorhanden.</summary>
public sealed class AiModel(IPortalStore store, AiAnalysisService analysis) : PageModel
{
    public VideoVersion Video { get; private set; } = null!;
    public VideoAiState State { get; private set; } = null!;
    public AiAnalysisSettings Settings => analysis.Settings;
    public IReadOnlyList<AiAnalysisJob> Jobs { get; private set; } = [];
    public AiAnalysisJob? Current { get; private set; }
    public VideoAnalysisResult? Result { get; private set; }
    public string Progress { get; private set; } = "";
    public IReadOnlyList<IVideoAiProvider> Candidates { get; private set; } = [];

    private async Task<VideoVersion?> OwnVideoAsync(string id, CancellationToken ct) =>
        await store.GetVideoAsync(User.FindFirstValue(ClaimTypes.NameIdentifier)!, id, ct);

    public async Task<IActionResult> OnGetAsync(string id, string? job, CancellationToken ct)
    {
        if (await OwnVideoAsync(id, ct) is not { } video) return NotFound();
        Video = video;
        State = await analysis.StateAsync(video, ct);
        Jobs = (await analysis.ListAsync(ct)).Where(j => j.VideoVersionId == video.Id).ToList();
        Current = Jobs.FirstOrDefault(j => j.JobId == job) ?? Jobs.FirstOrDefault();
        if (Current is not null) Result = await analysis.ResultAsync(Current, ct);
        if (Current is { IsFinished: false }) Progress = await analysis.ProgressAsync(Current, ct);
        // Manuelle Auswahl zeigt alle zulässigen, unabhängig von der Strategie-Reihenfolge.
        Candidates = analysis.Providers.Where(p => p.IsConfigured && Settings.EnabledProviders.Contains(p.ProviderId) &&
            PrivacyRules.Allows(State.Privacy, p.Target.IsLocal, p.Target.IsEuRegion, Settings.AllowCloudProcessing)).ToList();
        return Page();
    }

    private async Task<IActionResult> ActAsync(string id, Func<VideoVersion, Task> action, CancellationToken ct)
    {
        if (await OwnVideoAsync(id, ct) is not { } video) return NotFound();
        try { await action(video); }
        catch (Exception e) when (e is InvalidOperationException or InvalidDataException) { TempData["AiMessage"] = e.Message; }
        return RedirectToPage(new { id });
    }

    private async Task<bool> OwnJobAsync(VideoVersion video, string jobId, CancellationToken ct) =>
        (await analysis.ListAsync(ct)).Any(j => j.JobId == jobId && j.VideoVersionId == video.Id);

    public Task<IActionResult> OnPostStartAsync(string id, AnalysisProfile profile, string? provider, bool again, CancellationToken ct) =>
        ActAsync(id, v => analysis.StartAsync(v, profile, provider ?? "", again, ct), ct);

    public Task<IActionResult> OnPostPrivacyAsync(string id, PrivacyProfile privacy, CancellationToken ct) =>
        ActAsync(id, v => Enum.IsDefined(privacy) ? analysis.SetPrivacyAsync(v, privacy, ct) : Task.CompletedTask, ct);

    public Task<IActionResult> OnPostCheckAsync(string id, string jobId, CancellationToken ct) =>
        // Ohne Abbruch durch den Browser: die Abfrage sortiert gegebenenfalls Ergebnisse ein.
        ActAsync(id, async v => { if (await OwnJobAsync(v, jobId, ct)) TempData["AiMessage"] = await analysis.CheckNowAsync(jobId, CancellationToken.None); }, ct);

    public Task<IActionResult> OnPostCancelAsync(string id, string jobId, CancellationToken ct) =>
        ActAsync(id, async v => { if (await OwnJobAsync(v, jobId, ct)) await analysis.CancelAsync(jobId, ct); }, ct);

    public Task<IActionResult> OnPostDiscardAsync(string id, string jobId, CancellationToken ct) =>
        ActAsync(id, async v => { if (await OwnJobAsync(v, jobId, ct)) await analysis.DiscardAsync(jobId, ct); }, ct);

    /// <summary>Übernimmt genau die angekreuzten, ggf. bearbeiteten Felder.</summary>
    public Task<IActionResult> OnPostAcceptAsync(string id, bool useDescription, string? description, bool useShort, string? shortDescription,
        bool useKeywords, string? keywords, CancellationToken ct) =>
        ActAsync(id, async v =>
        {
            await analysis.AcceptAsync(v, useDescription ? description ?? "" : null, useShort ? shortDescription ?? "" : null,
                useKeywords ? (keywords ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : null, ct);
            TempData["AiMessage"] = "Ausgewählte Angaben übernommen.";
        }, ct);
}
