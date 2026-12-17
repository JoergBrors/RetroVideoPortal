using System.Text.Json;
using RetroVideoPortal.Infrastructure.Workers;

namespace RetroVideoPortal.Infrastructure.Ai.Analysis;

/// <summary>Preis je 1 Mio. Tokens. Fehlt ein Eintrag, ist der Preis unbekannt – nie „kostenlos“.</summary>
public sealed record AiPrice(string ProviderId, string ModelId, string ExecutionMode, decimal InputPerMillion, decimal OutputPerMillion,
    DateOnly ValidFrom, DateOnly LastVerified, string SourceUrl, string Currency = "USD")
{
    public decimal Cost(long inputTokens, long outputTokens) => (inputTokens * InputPerMillion + outputTokens * OutputPerMillion) / 1_000_000m;
}

public sealed class AiPriceCatalog(string? file)
{
    private static readonly DateOnly Verified = new(2026, 12, 16);
    public static IReadOnlyList<AiPrice> Seed { get; } =
    [
        new("openai", "gpt-6-luna", "Batch", 0.05m, 0.25m, Verified, Verified, "https://developers.openai.com/api/docs/pricing"),
        new("gemini", "gemini-3.1-flash-lite", "Batch", 0.125m, 0.75m, Verified, Verified, "https://ai.google.dev/gemini-api/docs/pricing"),
        new("xai", "grok-4.7", "Batch", 1.60m, 4.80m, Verified, Verified, "https://docs.grok.com/developers/pricing"),
        new("mock", "mock-1", "Batch", 0m, 0m, Verified, Verified, "intern")
    ];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public IReadOnlyList<AiPrice> List()
    {
        if (file is not null && File.Exists(file))
            try { return JsonSerializer.Deserialize<List<AiPrice>>(File.ReadAllText(file), Json) ?? []; }
            // Beschädigter Katalog: lieber alles unbekannt als mit falschen Preisen rechnen.
            catch (JsonException) { return []; }
        return Seed;
    }

    public AiPrice? Find(string providerId, string model, string mode, DateOnly today) =>
        List().Where(p => p.ProviderId == providerId && p.ModelId == model && p.ExecutionMode == mode && p.ValidFrom <= today)
            .OrderByDescending(p => p.ValidFrom).FirstOrDefault();

    public string Export() => JsonSerializer.Serialize(List(), Json);

    public void Save(string json)
    {
        var prices = JsonSerializer.Deserialize<List<AiPrice>>(json, Json) ?? throw new InvalidDataException("Leerer Preiskatalog.");
        if (prices.Any(p => string.IsNullOrWhiteSpace(p.ProviderId) || string.IsNullOrWhiteSpace(p.ModelId) || p.InputPerMillion < 0 || p.OutputPerMillion < 0 || p.Currency != "USD"))
            throw new InvalidDataException("Jeder Eintrag braucht Anbieter, Modell, Preise ≥ 0 und Währung USD.");
        if (file is null) return;
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(prices, Json));
        File.Move(file + ".tmp", file, overwrite: true);
    }
}

/// <summary>Stand eines Monats in einem Dokument, damit Reservierungen per ETag atomar sind.</summary>
public sealed record BudgetLedger(string Month, IReadOnlyDictionary<string, decimal> Reserved, IReadOnlyDictionary<string, decimal> Spent)
{
    public decimal Committed => Reserved.Values.Sum() + Spent.Values.Sum();
}

public sealed class AiBudget(IDocumentStore<BudgetLedger> store, TimeProvider time)
{
    private string Month => time.GetUtcNow().ToString("yyyy-MM");

    public async Task<BudgetLedger> CurrentAsync(CancellationToken ct) => (await LoadAsync(Month, ct)).Value;

    private async Task<Versioned<BudgetLedger>> LoadAsync(string month, CancellationToken ct)
    {
        if (await store.GetAsync(month, ct) is { } found) return found;
        try { await store.AddAsync(month, new(month, new Dictionary<string, decimal>(), new Dictionary<string, decimal>()), ct); }
        catch (Exception e) when (e is InvalidOperationException or Azure.RequestFailedException { Status: 409 }) { }
        return (await store.GetAsync(month, ct))!;
    }

    private async Task<bool> ChangeAsync(string month, Func<Dictionary<string, decimal>, Dictionary<string, decimal>, bool> change, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var current = await LoadAsync(month, ct);
            var reserved = new Dictionary<string, decimal>(current.Value.Reserved);
            var spent = new Dictionary<string, decimal>(current.Value.Spent);
            if (!change(reserved, spent)) return false;
            if (await store.TryUpdateAsync(month, new(month, reserved, spent), current.ETag, ct)) return true;
        }
        throw new InvalidOperationException("Budgetreservierung wiederholt kollidiert.");
    }

    /// <returns>false, wenn die Reservierung das Monatslimit überschreiten würde.</returns>
    public Task<bool> ReserveAsync(string jobId, decimal amount, decimal monthlyLimit, CancellationToken ct) =>
        ChangeAsync(Month, (reserved, spent) =>
        {
            var others = reserved.Where(x => x.Key != jobId).Sum(x => x.Value) + spent.Values.Sum();
            if (others + amount > monthlyLimit) return false;
            reserved[jobId] = amount;
            return true;
        }, ct);

    /// <summary>Löst die Reservierung auf und bucht die aus dem Verbrauch berechneten Kosten (keine Abrechnung des Anbieters).</summary>
    public Task SettleAsync(string jobId, DateTimeOffset reservedAt, decimal actual, CancellationToken ct) =>
        ChangeAsync(reservedAt.ToString("yyyy-MM"), (reserved, spent) =>
        {
            reserved.Remove(jobId);
            if (actual > 0) spent[jobId] = spent.GetValueOrDefault(jobId) + actual;
            return true;
        }, ct);
}
