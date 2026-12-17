using Azure.Data.Tables;
using Microsoft.AspNetCore.DataProtection;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Ai.Analysis;
using RetroVideoPortal.Infrastructure.Security;
using RetroVideoPortal.Infrastructure.Workers;

namespace RetroVideoPortal.Web;

public sealed record AgentClaimRequest(string? Capabilities, string? Version);
public sealed record AgentResultRequest(string BatchId, IReadOnlyList<AgentResult> Results);

/// <summary>Startet nach einem abgeschlossenen Upload die Analyse, wenn das eingestellt ist. Ein Fehler hier stört den Upload nie.</summary>
public sealed class AiAutoStart(AiAnalysisService analysis, IPortalStore store, ILogger<AiAutoStart> logger)
{
    public async Task AfterUploadAsync(string ownerId, string uploadId, CancellationToken ct)
    {
        if (!analysis.Settings.Enabled || !analysis.Settings.AutoAnalyze) return;
        try
        {
            if (await store.GetUploadSessionAsync(ownerId, uploadId, ct) is { VideoVersionId.Length: > 0 } session &&
                await store.GetVideoAsync(ownerId, session.VideoVersionId, ct) is { } video)
                await analysis.StartAsync(video, null, "", again: false, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested) { logger.LogWarning("AiAnalysis.AutoStartFailed ErrorType {ErrorType}", e.GetType().Name); }
    }
}

public static class VideoAnalysisWeb
{
    public static void AddVideoAnalysis(this WebApplicationBuilder builder, string dataDirectory, bool workerApiEnabled)
    {
        var services = builder.Services;
        var configuration = builder.Configuration;
        var defaults = configuration.GetSection("AiAnalysis").Get<AiAnalysisSettings>() ?? new AiAnalysisSettings();
        services.AddSingleton(new AiSettingsStore(Path.Combine(dataDirectory, "ai-analysis.json"), defaults));
        services.AddSingleton(new AiPriceCatalog(Path.Combine(dataDirectory, "ai-prices.json")));
        services.AddSingleton<IDocumentStore<AiAnalysisJob>>(sp => new TableDocumentStore<AiAnalysisJob>(sp.GetRequiredService<TableServiceClient>(), "VideoAnalysisJobs"));
        services.AddSingleton<IDocumentStore<VideoAiState>>(sp => new TableDocumentStore<VideoAiState>(sp.GetRequiredService<TableServiceClient>(), "VideoAiStates"));
        services.AddSingleton<IDocumentStore<BudgetLedger>>(sp => new TableDocumentStore<BudgetLedger>(sp.GetRequiredService<TableServiceClient>(), "AiBudget"));
        services.AddSingleton<AiBudget>();
        services.AddSingleton<IAnalysisFiles, BlobAnalysisFiles>();

        // Feste Ziele, keine Weiterleitungen: Schlüssel und Bilder gehen nirgendwo anders hin.
        HttpClient Client() => new(new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromMinutes(5) };
        services.AddSingleton(sp => new AiProviderConfiguration(configuration, Path.Combine(dataDirectory, "ai-providers.json"), sp.GetRequiredService<IDataProtectionProvider>()));
        static IConfiguration Effective(IServiceProvider sp) => sp.GetRequiredService<AiProviderConfiguration>().Configuration;
        services.AddSingleton<IVideoAiProvider>(sp => new GeminiBatchProvider(Client(), Effective(sp)));
        services.AddSingleton<IVideoAiProvider>(sp => new XaiBatchProvider(Client(), Effective(sp)));
        services.AddSingleton<IVideoAiProvider>(sp => new OpenAiBatchProvider(Client(), Effective(sp)));
        services.AddSingleton<IVideoAiProvider>(sp => new AzureFoundryBatchProvider(Client(), Effective(sp), () => sp.GetRequiredService<AzureStorageIdentityService>().CreateCredential()));
        services.AddSingleton<AppleAgentProvider>();
        services.AddSingleton<IVideoAiProvider>(sp => sp.GetRequiredService<AppleAgentProvider>());
        if (configuration.GetValue("AiProviders:Mock:Enabled", false)) services.AddSingleton<IVideoAiProvider>(new MockAiProvider());

        services.AddSingleton(sp => ActivatorUtilities.CreateInstance<AiAnalysisService>(sp).ForStorage(WorkerStorage.Identity(configuration)));
        services.AddSingleton<AiAutoStart>();
        // Ohne Worker-API gibt es keine Bildextraktion.
        if (workerApiEnabled) services.AddHostedService<AiAnalysisWorker>();
    }

    /// <summary>Abholschnittstelle des macOS-Agenten; Anmeldung wie bei Konvertierungs-Workern.</summary>
    public static void MapAiAgentApi(this WebApplication app, bool allowHttp)
    {
        var api = app.MapGroup("/api/ai-agents/v1").AllowAnonymous().RequireRateLimiting("general-api")
            .AddEndpointFilter(async (context, next) => allowHttp || context.HttpContext.Request.IsHttps
                ? await next(context) : Results.StatusCode(StatusCodes.Status403Forbidden));

        static Task<WorkerRecord?> Authenticate(HttpContext http, WorkerRegistry registry, CancellationToken ct) =>
            registry.AuthenticateAsync(http.Request.Headers["X-Worker-Id"].ToString(), http.Request.Headers["X-Worker-Key"].ToString(), ct);

        api.MapPost("/claim", async (AgentClaimRequest request, HttpContext http, WorkerRegistry registry, AppleAgentProvider apple, AiAnalysisService analysis, CancellationToken ct) =>
        {
            if (await Authenticate(http, registry, ct) is not { } worker) return Results.Unauthorized();
            await registry.HeartbeatAsync(worker.WorkerId, AppleAgentProvider.Platform, request.Version ?? "", request.Capabilities ?? "", ct);
            if (!analysis.Settings.Enabled || worker.Draining || !analysis.Settings.EnabledProviders.Contains("apple")) return Results.NoContent();
            return await apple.ClaimAsync(worker.WorkerId, ct) is { } batch ? Results.Ok(batch) : Results.NoContent();
        });

        api.MapPost("/results", async (AgentResultRequest request, HttpContext http, WorkerRegistry registry, AppleAgentProvider apple, CancellationToken ct) =>
            await Authenticate(http, registry, ct) is not { } worker ? Results.Unauthorized()
            : await apple.CompleteAsync(worker.WorkerId, request.BatchId, request.Results ?? [], ct) ? Results.Ok() : Results.Conflict());
    }
}
