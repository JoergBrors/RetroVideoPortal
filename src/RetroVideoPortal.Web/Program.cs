using RetroVideoPortal.Infrastructure.Workers;
using RetroVideoPortal.Web;
using System.Security.Claims;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Azure.Data.Tables;
using Azure.Storage.Blobs;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Ai;
using RetroVideoPortal.Infrastructure.Ai.Analysis;
using RetroVideoPortal.Infrastructure.Email;
using RetroVideoPortal.Infrastructure.Persistence;
using RetroVideoPortal.Infrastructure.Security;
using RetroVideoPortal.Infrastructure.Services;
using RetroVideoPortal.Infrastructure.Storage;
using RetroVideoPortal.Web.Diagnostics;
using RetroVideoPortal.Web.Identity;

var builder = WebApplication.CreateBuilder(args);
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
var dataDirectory = builder.Configuration["DataDirectory"] ?? Path.Combine(builder.Environment.ContentRootPath, "data");
Directory.CreateDirectory(dataDirectory);
// Admin-managed, non-secret runtime parameters live on the persistent data volume.
// The provider is added after environment variables so the admin screen is the source
// of truth for editable runtime settings while secrets remain in environment/secret stores.
var environmentPublicEndpoint = builder.Configuration["Storage:PublicBlobEndpoint"];
builder.Configuration.AddJsonFile(Path.Combine(dataDirectory, "admin-settings.json"), optional: true, reloadOnChange: false);
builder.Configuration.AddInMemoryCollection(StorageModeConfiguration.Overrides(builder.Configuration, environmentPublicEndpoint));
var sqlitePath = builder.Configuration["Database:Path"] ?? Path.Combine(dataDirectory, "portal.db");
Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(sqlitePath))!);

builder.Services.AddDbContext<PortalDbContext>(options => options.UseSqlite($"Data Source={sqlitePath};Cache=Shared;Foreign Keys=True"));
var storageConnection = builder.Configuration["Storage:ConnectionString"] ?? "UseDevelopmentStorage=true";
builder.Services.AddSingleton<AzureStorageIdentityService>();
builder.Services.AddSingleton(_ =>
{
    var blobOptions = new Azure.Storage.Blobs.BlobClientOptions(Azure.Storage.Blobs.BlobClientOptions.ServiceVersion.V2025_11_05);
    blobOptions.Diagnostics.IsLoggingEnabled = false;
    blobOptions.Diagnostics.IsLoggingContentEnabled = false;
    blobOptions.Diagnostics.IsDistributedTracingEnabled = false;
    var config = _.GetRequiredService<IConfiguration>();
    if (string.Equals(config["Storage:AuthMode"], "Entra", StringComparison.OrdinalIgnoreCase))
        return new BlobServiceClient(new Uri(config["Storage:BlobEndpoint"] ?? throw new InvalidOperationException("Azure BlobEndpoint ist nicht konfiguriert.")), _.GetRequiredService<AzureStorageIdentityService>().CreateCredential(), blobOptions);
    return new BlobServiceClient(storageConnection, blobOptions);
});
builder.Services.AddSingleton(sp =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    if (string.Equals(config["Storage:AuthMode"], "Entra", StringComparison.OrdinalIgnoreCase))
        return new TableServiceClient(new Uri(config["Storage:TableEndpoint"] ?? throw new InvalidOperationException("Azure TableEndpoint ist nicht konfiguriert.")), sp.GetRequiredService<AzureStorageIdentityService>().CreateCredential());
    return new TableServiceClient(storageConnection);
});
builder.Services.AddSingleton<TablePortalStore>();
builder.Services.AddSingleton<IPortalStore>(sp => sp.GetRequiredService<TablePortalStore>());
builder.Services.AddSingleton<BlobVideoStorage>();
builder.Services.AddSingleton<HlsService>();
// Worker-API (Paket P1): Jobwarteschlange und Maschinenidentitäten in der Table-Infrastruktur.
var workerApiEnabled = builder.Configuration.GetValue("Workers:ApiEnabled", false);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IDocumentStore<TranscodeJob>>(sp => new TableDocumentStore<TranscodeJob>(sp.GetRequiredService<TableServiceClient>(), "TranscodeJobs"));
builder.Services.AddSingleton<IDocumentStore<WorkerRecord>>(sp => new TableDocumentStore<WorkerRecord>(sp.GetRequiredService<TableServiceClient>(), "TranscodeWorkers"));
builder.Services.AddSingleton<TranscodeJobQueue>();
builder.Services.AddSingleton<WorkerRegistry>();
builder.Services.AddSingleton(new AgentDownloads(builder.Configuration["Workers:AgentDirectory"] ?? Path.Combine(AppContext.BaseDirectory, "agents")));
builder.Services.AddSingleton<TranscodeSettingsService>();
if (workerApiEnabled)
{
    builder.Services.AddSingleton<TranscodePublisher>();
    builder.Services.AddHostedService<TranscodeMaintenanceService>();
}
builder.Services.AddScoped<UploadCoordinator>();
builder.Services.AddSingleton<IPortalMailSender, SmtpPortalMailSender>();
builder.Services.AddSingleton(sp => new PortalSecrets(sp.GetRequiredService<IConfiguration>(), builder.Environment.ContentRootPath));
builder.Services.AddScoped<ShareWorkflow>();
builder.Services.AddScoped<PlaybackSessionService>();
builder.Services.AddHostedService<UploadCleanupService>();
builder.Services.AddHostedService<UploadVerificationRecoveryService>();

builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDirectory, "protection-keys")))
    .SetApplicationName("retroVideoPortal");
builder.Services.AddDefaultIdentity<PortalUser>(options =>
    {
        options.SignIn.RequireConfirmedAccount = false;
        options.Password.RequiredLength = 6;
        options.Password.RequireDigit = false;
        options.Password.RequireLowercase = false;
        options.Password.RequireUppercase = false;
        options.Password.RequireNonAlphanumeric = false;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        options.User.RequireUniqueEmail = true;
    })
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<PortalDbContext>()
    .AddDefaultUI();
builder.Services.AddScoped<IUserClaimsPrincipalFactory<PortalUser>, PortalClaimsFactory>();
builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.Name = ".RetroVideoPortal.Auth";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
    options.LoginPath = "/";
    options.AccessDeniedPath = "/Identity/Account/AccessDenied";
    options.SlidingExpiration = true;
    options.ExpireTimeSpan = TimeSpan.FromHours(8);
});

builder.Services.AddAntiforgery(options => options.HeaderName = "X-CSRF-TOKEN");
builder.Services.AddOptions<RateLimitSettings>()
    .Bind(builder.Configuration.GetSection("RateLimiting"))
    .ValidateDataAnnotations()
    .Validate(settings => settings.AreWindowsValid(), "Every RateLimiting policy must have finite positive limits and windows.")
    .Validate(settings => settings.Enabled, "Rate limiting must remain enabled; use separate finite policy limits.")
    .ValidateOnStart();
builder.Services.AddOptions<UploadRuntimeSettings>()
    .Bind(builder.Configuration.GetSection("Upload"))
    .ValidateDataAnnotations()
    .Validate(settings => settings.MaxPollIntervalMs >= settings.VerificationPollIntervalMs,
        "Upload:MaxPollIntervalMs must be at least Upload:VerificationPollIntervalMs.")
    .ValidateOnStart();
builder.Services.AddOptions<AiDescriptionSettings>()
    .Bind(builder.Configuration.GetSection("AiDescription"))
    .ValidateDataAnnotations()
    .Validate(settings => !settings.Enabled || settings.IsExternal || settings.IsEndpointAllowed(),
        "AiDescription:Endpoint muss für Ollama auf einen lokalen, in AllowedHosts erlaubten Host zeigen.")
    .Validate(settings => !settings.Enabled || !settings.IsExternal || !string.IsNullOrWhiteSpace(settings.ApiKey),
        "AiDescription:ApiKey fehlt für den Anbieter OpenAI.")
    .Validate(settings => !settings.Enabled || !settings.IsExternal || settings.IsWithinBudget(),
        "AiDescription überschreitet MaxCostPerImageEur (Preise, MaxOutputTokens oder Modell prüfen).")
    .ValidateOnStart();
if (builder.Configuration["AiDescription:Provider"] == "OpenAI")
    builder.Services.AddHttpClient<IImageDescriptionProvider, OpenAiImageDescriptionProvider>((sp, client) =>
        {
            var settings = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<AiDescriptionSettings>>().Value;
            client.BaseAddress = OpenAiImageDescriptionProvider.BaseAddress;
            client.Timeout = TimeSpan.FromSeconds(settings.TimeoutSeconds);
            if (!string.IsNullOrWhiteSpace(settings.ApiKey))
                client.DefaultRequestHeaders.Authorization = new("Bearer", settings.ApiKey.Trim());
        })
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
else
    builder.Services.AddHttpClient<IImageDescriptionProvider, OllamaImageDescriptionProvider>((sp, client) =>
    {
        var settings = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<AiDescriptionSettings>>().Value;
        if (settings.IsEndpointAllowed()) client.BaseAddress = new Uri(settings.Endpoint.TrimEnd('/') + "/");
        client.Timeout = TimeSpan.FromSeconds(settings.TimeoutSeconds);
    })
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
builder.Services.AddScoped<ImageDescriptionService>();
builder.Services.AddHttpClient(DescriptionBatchService.HttpClientName, (sp, client) =>
    {
        var settings = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<AiDescriptionSettings>>().Value;
        client.BaseAddress = OpenAiImageDescriptionProvider.BaseAddress;
        client.Timeout = TimeSpan.FromSeconds(settings.TimeoutSeconds);
        if (!string.IsNullOrWhiteSpace(settings.ApiKey))
            client.DefaultRequestHeaders.Authorization = new("Bearer", settings.ApiKey.Trim());
    })
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
builder.Services.AddSingleton(sp => new DescriptionBatchService(sp.GetRequiredService<IHttpClientFactory>(),
    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<AiDescriptionSettings>>(), Path.Combine(dataDirectory, "ai-batch"),
    sp.GetRequiredService<ILogger<DescriptionBatchService>>()));
builder.Services.AddHostedService<DescriptionBatchWorker>();
builder.AddVideoAnalysis(dataDirectory, workerApiEnabled);
builder.Services.AddRazorPages(options =>
{
    options.Conventions.AuthorizeFolder("/Admin", "Administrator");
    options.Conventions.AuthorizeFolder("/Upload", "Uploader");
    options.Conventions.AuthorizeFolder("/Videos", "Uploader");
    options.Conventions.AuthorizeFolder("/Shares", "Uploader");
    options.Conventions.AllowAnonymousToPage("/Index");
    options.Conventions.AddAreaPageApplicationModelConvention("Identity", "/Account/Login",
        model => model.EndpointMetadata.Add(new EnableRateLimitingAttribute("login")));
});
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("Administrator", policy => policy.RequireRole("Admin"));
    options.AddPolicy("Uploader", policy => policy.RequireRole("Uploader", "Admin"));
});
var rateLimits = builder.Configuration.GetSection("RateLimiting").Get<RateLimitSettings>() ?? new RateLimitSettings();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        RateLimitPartition.GetFixedWindowLimiter(ClientIp(context), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = rateLimits.GlobalPermitLimit, Window = TimeSpan.FromSeconds(rateLimits.GlobalWindowSeconds),
            QueueLimit = 0, AutoReplenishment = true
        }));
    options.OnRejected = async (rejection, cancellationToken) =>
    {
        var context = rejection.HttpContext;
        var endpoint = context.GetEndpoint();
        var policy = context.Items.TryGetValue("RateLimitEffectivePolicy", out var effectivePolicy)
            ? effectivePolicy?.ToString() ?? "global-ip"
            : endpoint?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName ?? "global-ip";
        var route = (endpoint as RouteEndpoint)?.RoutePattern.RawText ?? context.Request.Path.Value ?? "unknown";
        var retrySeconds = rejection.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
            ? Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)) : 1;
        context.Response.Headers.RetryAfter = retrySeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        context.Response.Headers["X-RateLimit-Policy"] = policy;
        var rawUploadId = context.Request.RouteValues.TryGetValue("id", out var routeId) ? routeId?.ToString() : null;
        var uploadId = rawUploadId is { Length: 32 } && rawUploadId.All(Uri.IsHexDigit) ? rawUploadId : null;
        context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("RateLimiting")
            .LogWarning("RateLimit.RequestRejected Utc {Utc} Method {Method} Route {Route} Policy {Policy} CorrelationId {CorrelationId} UploadId {UploadId} RetryAfterSeconds {RetryAfterSeconds} Component {Component}",
                DateTimeOffset.UtcNow, context.Request.Method, route, policy, context.TraceIdentifier, uploadId, retrySeconds, "Portal.AspNetCore");
        context.Response.ContentType = "application/problem+json";
        await context.Response.WriteAsJsonAsync(new { title = "Anfragen vorübergehend begrenzt", status = 429, retryAfterSeconds = retrySeconds }, cancellationToken);
    };
    options.AddPolicy("login", context => IsLoginSubmission(context)
        ? ByIp(context, rateLimits.Login, "login", "LoginPolicy")
        : ByIp(context, rateLimits.GeneralApi, "login-page", "GeneralApiPolicy"));
    options.AddPolicy("recipient-code", context =>
    {
        var handler = context.Request.Query["handler"].ToString();
        if (HttpMethods.IsPost(context.Request.Method) && handler.Equals("RequestCode", StringComparison.OrdinalIgnoreCase))
            return ByIp(context, rateLimits.EmailSending, "recipient-email", "EmailSendingPolicy");
        if (HttpMethods.IsPost(context.Request.Method) && handler.Equals("VerifyCode", StringComparison.OrdinalIgnoreCase))
            return ByIp(context, rateLimits.OtpVerification, "recipient-otp", "OtpVerificationPolicy");
        return ByIp(context, rateLimits.GeneralApi, "recipient-general", "GeneralApiPolicy");
    });
    options.AddPolicy("email-sending", context => HttpMethods.IsPost(context.Request.Method)
        ? ByUser(context, rateLimits.EmailSending, "email-send", "EmailSendingPolicy")
        : ByUser(context, rateLimits.GeneralApi, "email-page", "GeneralApiPolicy"));
    options.AddPolicy("sas-creation", context => ByUser(context, rateLimits.SasCreation));
    options.AddPolicy("upload-initialization", context => ByUser(context, rateLimits.UploadInitialization));
    options.AddPolicy("upload-progress", context => ByUser(context, rateLimits.UploadProgress));
    options.AddPolicy("upload-status", context => ByUser(context, rateLimits.UploadStatus));
    options.AddPolicy("upload-finalize", context => ByUser(context, rateLimits.UploadFinalize));
    options.AddPolicy("playback-telemetry", context => ByIp(context, rateLimits.PlaybackTelemetry));
    options.AddPolicy("general-api", context => ByUser(context, rateLimits.GeneralApi));
    options.AddPolicy("ai-describe", context => ByUser(context, rateLimits.AiDescription));
});
builder.Services.AddHealthChecks().AddCheck<PortalDatabaseHealthCheck>("portal-dependencies");

var app = builder.Build();
await InitializeApplicationAsync(app);
if (args.Contains("--init-admin", StringComparer.Ordinal))
{
    await InitializeAdministratorAsync(app.Services);
    return;
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}
app.Use(async (context, next) =>
{
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    // Clickjacking/injection hardening that cannot break existing pages; a full script CSP needs a browser test first.
    context.Response.Headers["Content-Security-Policy"] = "frame-ancestors 'none'; base-uri 'self'; object-src 'none'";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    if (context.Request.Path.StartsWithSegments("/r"))
    {
        context.Response.Headers.CacheControl = "no-store, no-cache, max-age=0";
        context.Response.Headers.Pragma = "no-cache";
    }
    await next();
});
app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();
app.Use(async (context, next) =>
{
    if (context.User.Identity?.IsAuthenticated == true)
    {
        var users = context.RequestServices.GetRequiredService<UserManager<PortalUser>>();
        var user = await users.GetUserAsync(context.User);
        if (user is null || user.IsDisabled)
        {
            await context.SignOutAsync(IdentityConstants.ApplicationScheme);
            context.Response.Redirect("/Identity/Account/Login");
            return;
        }
        var path = context.Request.Path;
        var changeRoute = path.StartsWithSegments("/Identity/Account/ChangeTemporaryPassword");
        var logoutRoute = path.StartsWithSegments("/Identity/Account/Logout");
        if (user.MustChangePassword && !changeRoute && !logoutRoute)
        {
            context.Response.Redirect("/Identity/Account/ChangeTemporaryPassword");
            return;
        }
    }
    await next();
});
app.UseRateLimiter();
app.UseAuthorization();
app.MapHealthChecks("/health", new HealthCheckOptions
{
    Predicate = check => check.Tags.Count == 0 || check.Tags.Contains("ready"),
    ResponseWriter = async (context, report) =>
    {
        context.Response.ContentType = "application/json; charset=utf-8";
        await context.Response.WriteAsJsonAsync(new
        {
            status = report.Status.ToString(),
            duration = report.TotalDuration,
            checks = report.Entries.Select(entry => new
            {
                name = entry.Key,
                status = entry.Value.Status.ToString(),
                description = entry.Value.Description
            })
        });
    }
});
app.MapRazorPages();
if (workerApiEnabled)
{
    app.MapWorkerApi(allowHttp: app.Environment.IsDevelopment());
    app.MapAiAgentApi(allowHttp: app.Environment.IsDevelopment());
}

// Gemeinsame Uploader-API: Uploader-Rolle, aktiver Benutzer und (für schreibende Methoden)
// CSRF-Prüfung gelten einheitlich für alle Endpunkte der Gruppen. Rate-Limit-Policies bleiben
// bewusst pro Endpunkt getrennt (Start, SAS, Fortschritt, Status, Finalisierung).
RouteGroupBuilder UploaderGroup(string prefix) => app.MapGroup(prefix)
    .RequireAuthorization("Uploader")
    .AddEndpointFilter(async (EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
    {
        var http = context.HttpContext;
        if (!await IsUploaderAsync(http, http.RequestServices.GetRequiredService<UserManager<PortalUser>>()))
            return (object?)Results.Forbid();
        if (!HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method) &&
            !await ValidateAntiforgeryAsync(http, http.RequestServices.GetRequiredService<IAntiforgery>()))
            return (object?)Results.BadRequest(new { error = "Sitzung abgelaufen. Bitte Seite neu laden." });
        return await next(context);
    });
var uploadApi = UploaderGroup("/api/uploads");
static bool TryDecodeImages(DescribeImagesRequest request, out List<byte[]> images)
{
    images = [];
    if (request.Images is null || request.Images.Count > 12) return false;
    foreach (var encoded in request.Images)
    {
        if (encoded is null || encoded.Length > 360_000) return false;
        try { images.Add(Convert.FromBase64String(encoded)); }
        catch (FormatException) { return false; }
    }
    return true;
}
var videosApi = UploaderGroup("/api/videos");

// Stand der Konvertierung für die eigene Videobibliothek.
videosApi.MapGet("/conversion", async (HttpContext http, IPortalStore store, HlsService hls, TranscodeJobQueue queue, WorkerRegistry registry, CancellationToken ct) =>
{
    var result = new List<object>();
    var jobs = hls.Enabled ? TranscodeStatusView.ForVideos(await queue.ListAsync(ct), await registry.ListAsync(ct), DateTimeOffset.UtcNow) : [];
    if (hls.Enabled)
        foreach (var video in await store.ListVideosAsync(OwnerId(http), includeArchived: true, ct))
        {
            var status = await hls.GetConversionAsync(video.BlobName, ct);
            // Auftragsdaten (Worker, Phase, Geschwindigkeit) ergänzen den Dateistatus, ersetzen ihn nie: Bereit gilt erst nach Veröffentlichung.
            if (!status.Final && jobs.TryGetValue(video.BlobName, out var info))
                status = status with { Text = info.Text, Percent = info.Percent ?? status.Percent };
            result.Add(new { id = video.Id, status.Text, status.Percent, status.Final });
        }
    http.Response.Headers.CacheControl = "no-store";
    return Results.Ok(result);
}).RequireRateLimiting("general-api");

// Vorschaubilder: kleine, vom Browser erzeugte JPEGs (keine Videodaten), nur für den Besitzer.
// KI-Beschreibung einzelner Standbilder: standardmäßig aus; lokal (Ollama) oder OpenAI mit Einwilligung je Aufruf. Ergebnis ist ein unverifizierter Vorschlag.
var describeApi = UploaderGroup("/api/describe");
describeApi.MapGet("/status", (ImageDescriptionService ai) => Results.Ok(ai.Status)).RequireRateLimiting("general-api");
// Batch: Auftrag je Video einreihen (halber Preis, Ergebnis bis 24 h in der Videobibliothek).
describeApi.MapGet("/batch", async (HttpContext http, DescriptionBatchService batches, CancellationToken ct) =>
    Results.Ok(await batches.ListAsync(OwnerId(http), ct))).RequireRateLimiting("general-api");
describeApi.MapPost("/batch/{videoId}", async (string videoId, DescribeImagesRequest request, HttpContext http,
    IPortalStore store, DescriptionBatchService batches, CancellationToken ct) =>
{
    if (await store.GetVideoAsync(OwnerId(http), videoId, ct) is null) return Results.NotFound();
    if (!TryDecodeImages(request, out var images)) return Results.BadRequest(new { error = "Ungültige oder zu große Bilddaten.", code = "INVALID_IMAGE" });
    try { return Results.Accepted("/api/describe/batch", await batches.EnqueueAsync(OwnerId(http), videoId, images, request.ExternalConsent, ct)); }
    catch (AiDescriptionDisabledException) { return Results.Json(new { error = "Die Batch-Beschreibung ist nicht aktiviert.", code = "AI_DISABLED" }, statusCode: StatusCodes.Status503ServiceUnavailable); }
    catch (AiDescriptionConsentException e) { return Results.BadRequest(new { error = e.Message, code = "AI_CONSENT_REQUIRED" }); }
    catch (InvalidDataException e) { return Results.BadRequest(new { error = e.Message, code = "INVALID_IMAGE" }); }
}).RequireRateLimiting("ai-describe");

describeApi.MapPost("", async (DescribeImagesRequest request, HttpContext http, ImageDescriptionService ai, CancellationToken ct) =>
{
    if (!TryDecodeImages(request, out var images)) return Results.BadRequest(new { error = "Ungültige oder zu große Bilddaten.", code = "INVALID_IMAGE" });
    try { return Results.Ok(await ai.DescribeAsync(images, ct, request.ExternalConsent)); }
    catch (AiDescriptionConsentException e) { return Results.BadRequest(new { error = e.Message, code = "AI_CONSENT_REQUIRED" }); }
    catch (AiDescriptionDisabledException) { return Results.Json(new { error = "Die KI-Beschreibung ist nicht aktiviert.", code = "AI_DISABLED" }, statusCode: StatusCodes.Status503ServiceUnavailable); }
    catch (AiDescriptionBusyException)
    {
        http.Response.Headers.RetryAfter = "5";
        return Results.Json(new { error = "Es läuft bereits eine Beschreibung. Bitte gleich erneut versuchen.", code = "AI_BUSY" }, statusCode: StatusCodes.Status503ServiceUnavailable);
    }
    catch (InvalidDataException e) { return Results.BadRequest(new { error = e.Message, code = "INVALID_IMAGE" }); }
    catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
    { return Results.Json(new { error = "Das Bildmodell ist nicht erreichbar, zu langsam oder hat abgelehnt.", code = "AI_UNAVAILABLE" }, statusCode: StatusCodes.Status502BadGateway); }
}).RequireRateLimiting("ai-describe");

videosApi.MapPost("/{id}/thumbnail", async (string id, HttpContext http, IPortalStore store, BlobVideoStorage blobs, CancellationToken ct) =>
{
    if (!string.Equals(http.Request.ContentType?.Split(';')[0].Trim(), "image/jpeg", StringComparison.OrdinalIgnoreCase))
        return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
    if (http.Request.ContentLength is > VideoThumbnails.MaxBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
    var video = await store.GetVideoAsync(OwnerId(http), id, ct);
    if (video is null) return Results.NotFound();
    using var buffer = new MemoryStream();
    var chunk = new byte[16 * 1024];
    int read;
    while ((read = await http.Request.Body.ReadAsync(chunk, ct)) > 0)
    {
        if (buffer.Length + read > VideoThumbnails.MaxBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        buffer.Write(chunk, 0, read);
    }
    var data = buffer.ToArray();
    if (!VideoThumbnails.IsJpeg(data)) return Results.BadRequest(new { error = "Das Vorschaubild ist kein gültiges JPEG." });
    await blobs.SaveThumbnailAsync(video.BlobName, data, ct);
    return Results.NoContent();
}).RequireRateLimiting("general-api");

videosApi.MapGet("/{id}/thumbnail", async (string id, HttpContext http, IPortalStore store, BlobVideoStorage blobs, CancellationToken ct) =>
{
    var video = await store.GetVideoAsync(OwnerId(http), id, ct);
    if (video is null) return Results.NotFound();
    var data = await blobs.ReadThumbnailAsync(video.BlobName, ct);
    if (data is null) return Results.NotFound();
    http.Response.Headers.CacheControl = "private, max-age=3600";
    return Results.File(data, "image/jpeg");
}).RequireRateLimiting("general-api");

uploadApi.MapPost("/start", async (HttpContext http, UploadCoordinator uploads, UploadStartRequest request, CancellationToken ct) =>
{
    try { return Results.Ok(await uploads.StartAsync(OwnerId(http), request, ct)); }
    catch (Exception e) when (e is InvalidDataException or InvalidOperationException or KeyNotFoundException)
    { return Results.BadRequest(new { error = e.Message }); }
}).RequireRateLimiting("upload-initialization");

uploadApi.MapPost("/{id}/sas", async (string id, HttpContext http, UploadCoordinator uploads, CancellationToken ct) =>
{
    try { return Results.Ok(await uploads.CreateUploadSasAsync(OwnerId(http), id, ct)); }
    catch (KeyNotFoundException) { return Results.NotFound(); }
    catch (InvalidOperationException e) { return Results.BadRequest(new { error = e.Message }); }
}).RequireRateLimiting("sas-creation");

uploadApi.MapPost("/{id}/progress", async (string id, HttpContext http, UploadCoordinator uploads, UploadProgressRequest request, CancellationToken ct) =>
{
    try { return Results.Ok(await uploads.ReportProgressAsync(OwnerId(http), id, request, ct)); }
    catch (KeyNotFoundException) { return Results.NotFound(); }
    catch (Exception e) when (e is InvalidDataException or InvalidOperationException) { return Results.BadRequest(new { error = e.Message }); }
}).RequireRateLimiting("upload-progress");

uploadApi.MapPost("/{id}/complete", async (string id, HttpContext http, UploadCoordinator uploads, CancellationToken ct) =>
{
    app.Logger.LogInformation("Upload.FinalizeRequested UploadId {UploadId} CorrelationId {CorrelationId}", id, http.TraceIdentifier);
    app.Logger.LogInformation("Upload.TransferCompleted UploadId {UploadId} Source {Source}", id, "ClientCommitReported");
    try
    {
        var completed = await uploads.CompleteAsync(OwnerId(http), id, ct);
        await http.RequestServices.GetRequiredService<AiAutoStart>().AfterUploadAsync(OwnerId(http), id, ct);
        return Results.Ok(completed);
    }
    catch (UploadVerificationInProgressException e)
    {
        var state = await uploads.GetProgressAsync(OwnerId(http), id, ct);
        return Results.Accepted($"/api/uploads/{id}/status", new { uploadId = id, status = state.Status.ToString(), message = e.Message });
    }
    catch (Azure.RequestFailedException e)
    {
        app.Logger.LogError("Upload.VerificationFailed UploadId {UploadId} Status {Status} ErrorCode {ErrorCode} Component {Component}", id, e.Status, e.ErrorCode, "AzureBlobStorage");
        if (e.Status == StatusCodes.Status429TooManyRequests)
        {
            var rawResponse = e.GetRawResponse();
            if (rawResponse?.Headers.TryGetValue("Retry-After", out var retryAfter) == true)
                http.Response.Headers.RetryAfter = retryAfter;
            http.Response.Headers["X-RateLimit-Component"] = "AzureBlobStorage";
            app.Logger.LogWarning("RateLimit.RequestRejected Utc {Utc} Method {Method} Route {Route} Policy {Policy} CorrelationId {CorrelationId} UploadId {UploadId} RetryAfter {RetryAfter} Component {Component}",
                DateTimeOffset.UtcNow, http.Request.Method, "/api/uploads/{id}/complete", "storage-retry", http.TraceIdentifier,
                id, http.Response.Headers.RetryAfter.ToString(), "AzureBlobStorage");
            return Results.Problem("Storage begrenzt die Verifizierungsanfrage vorübergehend. Der Upload bleibt gespeichert und die Finalisierung kann wiederholt werden.",
                statusCode: StatusCodes.Status429TooManyRequests);
        }
        if (e.ErrorCode == "APINotImplemented")
            return Results.Problem("Der Storage-Server unterstützt die benötigte serverseitige Kopieroperation nicht (APINotImplemented). Die Datei wurde nicht freigegeben; bitte Azurite aktualisieren oder Azure Blob Storage verwenden.", statusCode: StatusCodes.Status502BadGateway);
        return Results.Problem("Die Videoprüfung konnte Storage-seitig nicht abgeschlossen werden. Bitte Fortsetzen wählen; die bestätigten Upload-Blöcke bleiben erhalten.", statusCode: StatusCodes.Status502BadGateway);
    }
    // Only a definitive content/size check failure lets the browser discard the session.
    // Concurrency, state or transient storage-consistency errors keep the upload resumable.
    catch (InvalidDataException e)
    { return Results.BadRequest(new { error = e.Message, code = "VALIDATION_FAILED" }); }
    catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException or IOException)
    { return Results.BadRequest(new { error = e.Message, code = "FINALIZATION_NOT_POSSIBLE" }); }
}).RequireRateLimiting("upload-finalize");

uploadApi.MapGet("/{id}/status", async (string id, HttpContext http, UploadCoordinator uploads, CancellationToken ct) =>
{
    try { return Results.Ok(await uploads.GetProgressAsync(OwnerId(http), id, ct)); }
    catch (KeyNotFoundException) { return Results.NotFound(); }
}).RequireRateLimiting("upload-status");

uploadApi.MapDelete("/{id}", async (string id, HttpContext http, UploadCoordinator uploads, CancellationToken ct) =>
{
    try { await uploads.CancelAsync(OwnerId(http), id, ct); return Results.NoContent(); }
    catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException)
    { return Results.BadRequest(new { error = e.Message }); }
}).RequireRateLimiting("general-api");

app.MapGet("/watch/{shareId}", async (string shareId, HttpContext http, ShareWorkflow workflow,
    IPortalStore store, BlobVideoStorage blobs, CancellationToken ct) =>
{
    http.Response.Headers.CacheControl = "private, no-store, no-cache, max-age=0";
    http.Response.Headers.Pragma = "no-cache";
    var ticket = workflow.ReadAccessTicket(http.Request.Cookies["rvp-recipient"] ?? http.Request.Query["ticket"].ToString());
    if (ticket is null || ticket.Value.ShareId != shareId) return Results.Unauthorized();
    var share = await store.GetShareAsync(shareId, ct);
    if (share is null || share.Status != ShareStatus.Active) return Results.StatusCode(StatusCodes.Status410Gone);
    var video = await store.GetVideoAsync(share.OwnerId, share.VideoVersionId, ct);
    if (video is null) return Results.NotFound();
    var target = await blobs.CreateReadSasAsync(video.BlobName, share.ExpiresUtc, _ => { }, ct);
    return Results.Redirect(target.ToString(), permanent: false, preserveMethod: false);
}).AllowAnonymous().RequireRateLimiting("general-api");

// HLS: nur die kleinen Playlists laufen über das Portal; Segmente lädt der Browser direkt aus dem Storage.
app.MapGet("/hls/{shareId}/{**path}", async (string shareId, string path, HttpContext http, ShareWorkflow workflow,
    IPortalStore store, HlsService hls, CancellationToken ct) =>
{
    http.Response.Headers.CacheControl = "private, no-store";
    var ticket = workflow.ReadAccessTicket(http.Request.Cookies["rvp-recipient"]);
    if (ticket is null || ticket.Value.ShareId != shareId) return Results.Unauthorized();
    var share = await store.GetShareAsync(shareId, ct);
    if (share is null || share.Status != ShareStatus.Active) return Results.StatusCode(StatusCodes.Status410Gone);
    var video = await store.GetVideoAsync(share.OwnerId, share.VideoVersionId, ct);
    if (video is null || video.Id != share.VideoVersionId) return Results.NotFound();
    var playlist = await hls.ReadPlaylistAsync(video.BlobName, path, share.ExpiresUtc, ct);
    return playlist is null ? Results.NotFound() : Results.Text(playlist, "application/vnd.apple.mpegurl");
}).AllowAnonymous().RequireRateLimiting("general-api");

app.MapGet("/watch/{shareId}/download", async (string shareId, HttpContext http, ShareWorkflow workflow,
    IPortalStore store, BlobVideoStorage blobs, CancellationToken ct) =>
{
    http.Response.Headers.CacheControl = "private, no-store, no-cache, max-age=0";
    http.Response.Headers.Pragma = "no-cache";
    var ticket = workflow.ReadAccessTicket(http.Request.Cookies["rvp-recipient"] ?? http.Request.Query["ticket"].ToString());
    if (ticket is null || ticket.Value.ShareId != shareId) return Results.Unauthorized();
    var share = await store.GetShareAsync(shareId, ct);
    if (share is null || share.Status != ShareStatus.Active) return Results.StatusCode(StatusCodes.Status410Gone);
    var video = await store.GetVideoAsync(share.OwnerId, share.VideoVersionId, ct);
    if (video is null || video.Id != share.VideoVersionId) return Results.NotFound();
    var target = await blobs.CreateDownloadSasAsync(video.BlobName, share.ExpiresUtc, _ => { }, ct, video.FileName);
    return Results.Redirect(target.ToString(), permanent: false, preserveMethod: false);
}).AllowAnonymous().RequireRateLimiting("general-api");

app.MapPost("/api/playback/{shareId}/{sessionId}/heartbeat", async (string shareId, string sessionId,
    HttpContext http, IAntiforgery antiforgery, PlaybackSessionService playback,
    PlaybackHeartbeatRequest request, CancellationToken ct) =>
{
    if (!await ValidateAntiforgeryAsync(http, antiforgery)) return Results.BadRequest(new { error = "Sitzung abgelaufen. Bitte Seite neu laden." });
    try { return Results.Ok(await playback.HeartbeatAsync(shareId, sessionId, http.Request.Cookies["rvp-recipient"], request, ct)); }
    catch (KeyNotFoundException) { return Results.StatusCode(StatusCodes.Status410Gone); }
    catch (InvalidDataException e) { return Results.BadRequest(new { error = e.Message }); }
}).AllowAnonymous().RequireRateLimiting("playback-telemetry");

app.MapPost("/api/playback/{shareId}/{sessionId}/renew", async (string shareId, string sessionId,
    HttpContext http, IAntiforgery antiforgery, PlaybackSessionService playback, CancellationToken ct) =>
{
    if (!await ValidateAntiforgeryAsync(http, antiforgery)) return Results.BadRequest(new { error = "Sitzung abgelaufen. Bitte Seite neu laden." });
    try
    {
        var (sasUri, expiry) = await playback.RenewAsync(shareId, sessionId, http.Request.Cookies["rvp-recipient"], ct);
        http.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new { sasUrl = sasUri.ToString(), expiresUtc = expiry, renewalLeadTimeSeconds = 60 });
    }
    catch (KeyNotFoundException) { return Results.StatusCode(StatusCodes.Status410Gone); }
    catch (InvalidOperationException) { return Results.StatusCode(StatusCodes.Status410Gone); }
}).AllowAnonymous().RequireRateLimiting("playback-telemetry");

// Prüfsummen der Agent-Dateien schon beim Start im Hintergrund berechnen, damit die Workerseite nicht darauf wartet.
_ = Task.Run(() =>
{
    try { app.Services.GetRequiredService<AgentDownloads>().List(); }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { app.Logger.LogWarning("Agent-Dateien nicht lesbar: {ErrorType}", e.GetType().Name); }
});

app.Run();

static async Task<bool> IsUploaderAsync(HttpContext context, UserManager<PortalUser> users)
{
    var user = await users.GetUserAsync(context.User);
    return user is { IsDisabled: false } && (context.User.IsInRole("Admin") || context.User.IsInRole("Uploader"));
}

static string OwnerId(HttpContext context) => context.User.FindFirstValue(ClaimTypes.NameIdentifier)!;

static string ClientIp(HttpContext context) => context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

static bool IsLoginSubmission(HttpContext context) => HttpMethods.IsPost(context.Request.Method) &&
    (context.Request.Query["handler"].ToString().Equals("Login", StringComparison.OrdinalIgnoreCase) ||
     context.Request.Path.StartsWithSegments("/Identity/Account/Login", StringComparison.OrdinalIgnoreCase));

static RateLimitPartition<string> ByIp(HttpContext context, RateWindow window, string scope = "ip", string? policyName = null)
{
    if (policyName is not null) context.Items["RateLimitEffectivePolicy"] = policyName;
    return RateLimitPartition.GetFixedWindowLimiter(scope + ":" + ClientIp(context), _ => new FixedWindowRateLimiterOptions
    {
        PermitLimit = window.PermitLimit, Window = TimeSpan.FromSeconds(window.WindowSeconds),
        QueueLimit = 0, AutoReplenishment = true
    });
}

static RateLimitPartition<string> ByUser(HttpContext context, RateWindow window, string scope = "user", string? policyName = null)
{
    if (policyName is not null) context.Items["RateLimitEffectivePolicy"] = policyName;
    var key = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
    return RateLimitPartition.GetFixedWindowLimiter(scope + ":" + (key ?? ClientIp(context)), _ => new FixedWindowRateLimiterOptions
    {
        PermitLimit = window.PermitLimit, Window = TimeSpan.FromSeconds(window.WindowSeconds),
        QueueLimit = 0, AutoReplenishment = true
    });
}

static async Task<bool> ValidateAntiforgeryAsync(HttpContext context, IAntiforgery antiforgery)
{
    try { await antiforgery.ValidateRequestAsync(context); return true; }
    catch (AntiforgeryValidationException) { return false; }
}

static async Task InitializeApplicationAsync(WebApplication app)
{
    using var scope = app.Services.CreateScope();
    var services = scope.ServiceProvider;
    var db = services.GetRequiredService<PortalDbContext>();
    await db.Database.EnsureCreatedAsync();
    var roleManager = services.GetRequiredService<RoleManager<IdentityRole>>();
    foreach (var role in new[] { "Admin", "Uploader" })
        if (!await roleManager.RoleExistsAsync(role)) await roleManager.CreateAsync(new IdentityRole(role));
    var store = services.GetRequiredService<TablePortalStore>();
    var blobs = services.GetRequiredService<BlobVideoStorage>();
    Exception? lastError = null;
    for (var attempt = 1; attempt <= 20; attempt++)
    {
        try { await store.InitializeAsync(); await blobs.InitializeAsync(); return; }
        catch (Exception e) when (e is Azure.RequestFailedException or InvalidOperationException or HttpRequestException)
        {
            lastError = e;
            app.Logger.LogWarning("Storage-Initialisierung Versuch {Attempt}/20 fehlgeschlagen: {ErrorType}", attempt, e.GetType().Name);
            await Task.Delay(TimeSpan.FromSeconds(Math.Min(attempt, 5)));
        }
    }
    throw new InvalidOperationException("Azure Storage/Azurite konnte nicht initialisiert werden. Dienste und Connection-String prüfen.", lastError);
}

static async Task InitializeAdministratorAsync(IServiceProvider services)
{
    using var scope = services.CreateScope();
    var users = scope.ServiceProvider.GetRequiredService<UserManager<PortalUser>>();
    if ((await users.GetUsersInRoleAsync("Admin")).Count > 0)
    { Console.WriteLine("Ein Administrator ist bereits eingerichtet."); return; }
    Console.Write("Administrator-E-Mail: ");
    var email = Console.ReadLine()?.Trim();
    if (string.IsNullOrWhiteSpace(email) || !email.Contains('@')) throw new InvalidOperationException("Ungültige E-Mail-Adresse.");
    Console.Write("Neues Kennwort (mindestens 6 Zeichen): ");
    var password = ReadSecret();
    Console.WriteLine();
    Console.Write("Kennwort wiederholen: ");
    var confirmation = ReadSecret();
    Console.WriteLine();
    if (password.Length < 6 || password != confirmation) throw new InvalidOperationException("Kennwort muss mindestens 6 Zeichen lang sein und mit der Wiederholung übereinstimmen.");
    var user = new PortalUser { UserName = email, Email = email, EmailConfirmed = true, CreatedUtc = DateTimeOffset.UtcNow };
    var result = await users.CreateAsync(user, password);
    if (!result.Succeeded) throw new InvalidOperationException(string.Join("; ", result.Errors.Select(x => x.Description)));
    await users.AddToRoleAsync(user, "Admin");
    Console.WriteLine("Administrator eingerichtet. Kennwort wurde nicht ausgegeben oder protokolliert.");
}

static string ReadSecret()
{
    var value = new StringBuilder();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter) break;
        if (key.Key == ConsoleKey.Backspace && value.Length > 0) { value.Length--; continue; }
        if (!char.IsControl(key.KeyChar)) value.Append(key.KeyChar);
    }
    return value.ToString();
}

public partial class Program { }
