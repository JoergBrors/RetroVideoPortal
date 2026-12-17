using System.Text.Json;
using System.Text.Json.Serialization;
using RetroVideoPortal.Core;

namespace RetroVideoPortal.Infrastructure.Ai.Analysis;

/// <summary>Laufzeiteinstellungen ohne Geheimnisse. Standard: aus, keine Cloud.</summary>
public sealed record AiAnalysisSettings
{
    public bool Enabled { get; init; }
    public ProviderStrategy Strategy { get; init; } = ProviderStrategy.LocalFirst;
    public bool AllowCloudProcessing { get; init; }
    public bool AllowCloudFallback { get; init; }
    public bool AutoAnalyze { get; init; }
    public string[] EnabledProviders { get; init; } = [];
    /// <summary>Reihenfolge für „BestQuality“.</summary>
    public string[] QualityRanking { get; init; } = ["azure", "openai", "gemini", "xai", "apple", "mock"];
    public string Language { get; init; } = "de-DE";
    public AnalysisProfile Profile { get; init; } = AnalysisProfile.Standard;
    public int MaxFrames { get; init; } = 480;
    public int MaxImageDimension { get; init; } = 640;
    public int JpegQuality { get; init; } = 75;
    public bool AllowFullDownload { get; init; }
    public int MaxSourceMegabytes { get; init; } = 512;
    public decimal MonthlyLimitUsd { get; init; } = 10m;
    public decimal PerVideoLimitUsd { get; init; } = 0.05m;
    public bool AllowUnknownPricing { get; init; }
    public int WarningThresholdPercent { get; init; } = 80;
    public int CollectionIntervalSeconds { get; init; } = 300;
    public int MaxVideosPerBatch { get; init; } = 20;
    public int MaxConcurrentBatches { get; init; } = 2;
    public int PollSeconds { get; init; } = 60;
    public int MaxRetries { get; init; } = 3;
    public int MaxJobAgeHours { get; init; } = 48;
    public int MaxOutputTokens { get; init; } = 4000;

    public AiAnalysisSettings Validated()
    {
        if (MaxFrames is < 1 or > 2000 || MaxImageDimension is < 160 or > 2048 || JpegQuality is < 30 or > 95 || MaxSourceMegabytes is < 16 or > 65536 ||
            MonthlyLimitUsd < 0 || PerVideoLimitUsd < 0 || CollectionIntervalSeconds is < 0 or > 86400 || MaxVideosPerBatch is < 1 or > 500 ||
            MaxConcurrentBatches is < 1 or > 20 || PollSeconds is < 5 or > 3600 || MaxRetries is < 0 or > 10 || MaxJobAgeHours is < 1 or > 720 ||
            MaxOutputTokens is < 200 or > 8000 || Language is not ("de-DE" or "en-US"))
            throw new InvalidDataException("Ein Wert liegt außerhalb des erlaubten Bereichs.");
        return this;
    }
}

public sealed class AiSettingsStore(string? file, AiAnalysisSettings defaults)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private AiAnalysisSettings? _current;

    public AiAnalysisSettings Current => _current ??= Load();

    private AiAnalysisSettings Load()
    {
        if (file is null || !File.Exists(file)) return defaults;
        try { return JsonSerializer.Deserialize<AiAnalysisSettings>(File.ReadAllText(file), Json)!.Validated(); }
        // Unlesbar heißt aus, nicht „irgendwelche Werte“.
        catch (Exception e) when (e is JsonException or InvalidDataException) { return new(); }
    }

    public void Save(AiAnalysisSettings settings)
    {
        settings.Validated();
        if (file is not null)
        {
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(settings, Json));
            File.Move(file + ".tmp", file, overwrite: true);
        }
        _current = settings;
    }
}
