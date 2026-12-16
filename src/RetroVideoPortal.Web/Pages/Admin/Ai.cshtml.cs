using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Ai.Analysis;

namespace RetroVideoPortal.Web.Pages.Admin;

public sealed record ProviderRow(IVideoAiProvider Provider, AiProviderCapabilities Capabilities, AiPrice? Price, int Active, int Waiting);

public sealed class AiModel(AiAnalysisService analysis, AiSettingsStore settings, AiPriceCatalog prices, AiBudget budget, AiProviderConfiguration providerConfiguration, IPortalStore store) : PageModel
{
    public Dictionary<string, VideoVersion?> Videos { get; } = [];
    /// <summary>Die Analyseseite zeigt nur eigene Videos; nur dorthin wird verlinkt.</summary>
    public bool IsOwn(string ownerId) => ownerId == User.FindFirstValue(ClaimTypes.NameIdentifier);
    public AiProviderConfiguration ProviderConfiguration => providerConfiguration;
    public AiAnalysisSettings Settings => settings.Current;
    public IReadOnlyList<ProviderRow> Providers { get; private set; } = [];
    public IReadOnlyList<AiAnalysisJob> Jobs { get; private set; } = [];
    public BudgetLedger Ledger { get; private set; } = null!;
    public string PriceJson { get; private set; } = "";

    public async Task OnGetAsync(CancellationToken ct)
    {
        Jobs = await analysis.ListAsync(ct);
        foreach (var id in Jobs.Take(100).Select(j => j.VideoVersionId).Distinct())
            Videos[id] = await store.GetVideoByIdAsync(id, ct);
        Ledger = await budget.CurrentAsync(ct);
        PriceJson = prices.Export();
        var rows = new List<ProviderRow>();
        foreach (var p in analysis.Providers)
        {
            if (p is AppleAgentProvider apple) await apple.RefreshAsync(ct);
            var own = Jobs.Where(j => j.ProviderId == p.ProviderId && !j.IsFinished).ToList();
            rows.Add(new(p, await p.GetCapabilitiesAsync(ct),
                prices.Find(p.ProviderId, p.Target.Model, p.Target.ExecutionMode, DateOnly.FromDateTime(DateTime.UtcNow)),
                own.Count(j => j.DataSent), own.Count(j => !j.DataSent)));
        }
        Providers = rows;
    }

    public IActionResult OnPostSettings([FromForm] AiAnalysisSettings input, [FromForm] string[] providers)
    {
        try { settings.Save(input with { EnabledProviders = providers, QualityRanking = settings.Current.QualityRanking }); TempData["AiAdmin"] = "Gespeichert."; }
        catch (InvalidDataException e) { TempData["AiAdmin"] = e.Message; }
        return RedirectToPage();
    }

    /// <summary>Der Schlüssel wird nur entgegengenommen, nie zurückgegeben.</summary>
    public IActionResult OnPostProvider(string provider, string? apiKey, bool removeKey)
    {
        try
        {
            var fields = AiProviderConfiguration.Fields.GetValueOrDefault(provider ?? "") ?? [];
            providerConfiguration.Save(provider ?? "", fields.ToDictionary(f => f, f => (string?)Request.Form[f].ToString()), apiKey, removeKey);
            TempData["AiAdmin"] = "Anbieter gespeichert. Bei neuem Modell bitte den Preiskatalog ergänzen.";
        }
        catch (InvalidDataException e) { TempData["AiAdmin"] = e.Message; }
        return RedirectToPage();
    }

    public IActionResult OnPostPrices(string json)
    {
        try { prices.Save(json ?? ""); TempData["AiAdmin"] = "Preiskatalog gespeichert."; }
        catch (Exception e) when (e is InvalidDataException or System.Text.Json.JsonException) { TempData["AiAdmin"] = "Preiskatalog nicht gespeichert: " + e.Message; }
        return RedirectToPage();
    }

    /// <summary>Kostenfrei: nur Metadatenabfrage beim Anbieter.</summary>
    public async Task<IActionResult> OnPostHealthAsync(string provider, CancellationToken ct)
    {
        if (analysis.Providers.FirstOrDefault(p => p.ProviderId == provider) is { } found)
        {
            var health = await found.CheckHealthAsync(ct);
            TempData["AiAdmin"] = $"{found.DisplayName}: {health.Message} ({health.CheckedUtc:u})";
        }
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostCancelAsync(string jobId, CancellationToken ct) { await analysis.CancelAsync(jobId, ct); return RedirectToPage(); }
    public async Task<IActionResult> OnPostResubmitAsync(string jobId, CancellationToken ct) { await analysis.ResubmitAsync(jobId, ct); return RedirectToPage(); }
    public async Task<IActionResult> OnPostRateAsync(string jobId, int rating, CancellationToken ct) { await analysis.RateAsync(jobId, rating, ct); return RedirectToPage(); }

    /// <summary>Messwerte aller Analysen zum Vergleich. Ohne Beschreibungen und Dateinamen.</summary>
    public async Task<IActionResult> OnGetExportAsync(string format, CancellationToken ct)
    {
        var rows = (await analysis.ListAsync(ct)).Select(j => new
        {
            j.JobId, j.VideoVersionId, j.ProviderId, j.Model, Profile = j.Profile.ToString(), State = j.State.ToString(), j.FrameCount, j.InputBytes,
            SourceBytesRead = j.Extraction?.SourceBytesRead, RangeRequests = j.Extraction?.RangeRequestCount, ExtractionSeconds = j.Extraction?.DurationSeconds,
            ExtractionCpuSeconds = j.Extraction?.CpuSeconds, j.InputTokens, j.OutputTokens, j.EstimatedUsd, j.CalculatedUsd,
            TotalSeconds = (j.CompletedUtc - j.CreatedUtc)?.TotalSeconds, ValidResult = j.ResultBlob.Length > 0, j.ManualRating
        }).ToList();
        if (format != "csv") return new JsonResult(rows);
        var properties = rows.GetType().GetGenericArguments()[0].GetProperties();
        static string Cell(object? value)
        {
            var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
            // Keine Formeln in Tabellenprogrammen.
            if (text.Length > 0 && text[0] is '=' or '+' or '-' or '@') text = "'" + text;
            return "\"" + text.Replace("\"", "\"\"") + "\"";
        }
        var csv = string.Join(',', properties.Select(p => p.Name)) + "\n" +
            string.Concat(rows.Select(r => string.Join(',', properties.Select(p => Cell(p.GetValue(r)))) + "\n"));
        return File(Encoding.UTF8.GetBytes(csv), "text/csv", "ai-analysen.csv");
    }
}
