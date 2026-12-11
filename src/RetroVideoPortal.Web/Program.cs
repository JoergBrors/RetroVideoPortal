using System.Security.Claims;
using System.Text;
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
using RetroVideoPortal.Infrastructure.Email;
using RetroVideoPortal.Infrastructure.Persistence;
using RetroVideoPortal.Infrastructure.Security;
using RetroVideoPortal.Infrastructure.Services;
using RetroVideoPortal.Infrastructure.Storage;
using RetroVideoPortal.Web.Diagnostics;
using RetroVideoPortal.Web.Identity;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
var dataDirectory = builder.Configuration["DataDirectory"] ?? Path.Combine(builder.Environment.ContentRootPath, "data");
Directory.CreateDirectory(dataDirectory);
var sqlitePath = builder.Configuration["Database:Path"] ?? Path.Combine(dataDirectory, "portal.db");
Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(sqlitePath))!);

builder.Services.AddDbContext<PortalDbContext>(options => options.UseSqlite($"Data Source={sqlitePath};Cache=Shared;Foreign Keys=True"));
var storageConnection = builder.Configuration["Storage:ConnectionString"] ?? "UseDevelopmentStorage=true";
builder.Services.AddSingleton(_ => new BlobServiceClient(storageConnection,
    new Azure.Storage.Blobs.BlobClientOptions(Azure.Storage.Blobs.BlobClientOptions.ServiceVersion.V2025_11_05)));
builder.Services.AddSingleton(_ => new TableServiceClient(storageConnection));
builder.Services.AddSingleton<TablePortalStore>();
builder.Services.AddSingleton<IPortalStore>(sp => sp.GetRequiredService<TablePortalStore>());
builder.Services.AddSingleton<BlobVideoStorage>();
builder.Services.AddScoped<UploadCoordinator>();
builder.Services.AddSingleton<IPortalMailSender, SmtpPortalMailSender>();
builder.Services.AddSingleton(sp => new PortalSecrets(sp.GetRequiredService<IConfiguration>(), builder.Environment.ContentRootPath));
builder.Services.AddScoped<ShareWorkflow>();
builder.Services.AddHostedService<UploadCleanupService>();

builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDirectory, "protection-keys")))
    .SetApplicationName("retroVideoPortal");
builder.Services.AddDefaultIdentity<PortalUser>(options =>
    {
        options.SignIn.RequireConfirmedAccount = false;
        options.Password.RequiredLength = 12;
        options.Password.RequireDigit = true;
        options.Password.RequireLowercase = true;
        options.Password.RequireUppercase = true;
        options.Password.RequireNonAlphanumeric = true;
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
builder.Services.AddRazorPages(options =>
{
    options.Conventions.AuthorizeFolder("/Admin", "Administrator");
    options.Conventions.AuthorizeFolder("/Upload", "Uploader");
    options.Conventions.AuthorizeFolder("/Videos", "Uploader");
    options.Conventions.AuthorizeFolder("/Shares", "Uploader");
    options.Conventions.AllowAnonymousToPage("/Index");
});
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("Administrator", policy => policy.RequireRole("Admin"));
    options.AddPolicy("Uploader", policy => policy.RequireRole("Uploader", "Admin"));
});
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("recipient-code", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 60, Window = TimeSpan.FromMinutes(10), QueueLimit = 0, AutoReplenishment = true }));
    options.AddPolicy("upload-api", context => RateLimitPartition.GetFixedWindowLimiter(
        context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true }));
    options.AddPolicy("watch-video", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 1200, Window = TimeSpan.FromMinutes(5), QueueLimit = 0, AutoReplenishment = true }));
});
builder.Services.AddHealthChecks().AddCheck<PortalDatabaseHealthCheck>("sqlite");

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
app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = check => check.Tags.Count == 0 || check.Tags.Contains("ready") });
app.MapRazorPages();

app.MapPost("/api/uploads/start", async (HttpContext http, IAntiforgery antiforgery, UserManager<PortalUser> users,
    UploadCoordinator uploads, UploadStartRequest request, CancellationToken ct) =>
{
    if (!await IsUploaderAsync(http, users)) return Results.Forbid();
    if (!await ValidateAntiforgeryAsync(http, antiforgery)) return Results.BadRequest(new { error = "Sitzung abgelaufen. Bitte Seite neu laden." });
    try { return Results.Ok(await uploads.StartAsync(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!, request, ct)); }
    catch (Exception e) when (e is InvalidDataException or InvalidOperationException or KeyNotFoundException)
    { return Results.BadRequest(new { error = e.Message }); }
}).RequireAuthorization("Uploader").RequireRateLimiting("upload-api");

app.MapPost("/api/uploads/{id}/complete", async (string id, HttpContext http, IAntiforgery antiforgery,
    UserManager<PortalUser> users, UploadCoordinator uploads, CancellationToken ct) =>
{
    if (!await IsUploaderAsync(http, users)) return Results.Forbid();
    if (!await ValidateAntiforgeryAsync(http, antiforgery)) return Results.BadRequest(new { error = "Sitzung abgelaufen. Bitte Seite neu laden." });
    try { return Results.Ok(await uploads.CompleteAsync(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!, id, ct)); }
    catch (Exception e) when (e is InvalidDataException or InvalidOperationException or KeyNotFoundException or IOException)
    { return Results.BadRequest(new { error = e.Message }); }
}).RequireAuthorization("Uploader").RequireRateLimiting("upload-api");

app.MapDelete("/api/uploads/{id}", async (string id, HttpContext http, IAntiforgery antiforgery,
    UserManager<PortalUser> users, UploadCoordinator uploads, CancellationToken ct) =>
{
    if (!await IsUploaderAsync(http, users)) return Results.Forbid();
    if (!await ValidateAntiforgeryAsync(http, antiforgery)) return Results.BadRequest(new { error = "Sitzung abgelaufen. Bitte Seite neu laden." });
    try { await uploads.CancelAsync(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!, id, ct); return Results.NoContent(); }
    catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException)
    { return Results.BadRequest(new { error = e.Message }); }
}).RequireAuthorization("Uploader").RequireRateLimiting("upload-api");

app.MapGet("/watch/{shareId}", async (string shareId, HttpContext http, ShareWorkflow workflow,
    IPortalStore store, BlobVideoStorage blobs, CancellationToken ct) =>
{
    http.Response.Headers.CacheControl = "private, no-store, no-cache, max-age=0";
    http.Response.Headers.Pragma = "no-cache";
    var ticket = workflow.ReadAccessTicket(http.Request.Cookies["rvp-recipient"] ?? http.Request.Query["ticket"].ToString());
    if (ticket is null || ticket.Value.ShareId != shareId) return Results.Unauthorized();
    var share = await store.GetShareAsync(shareId, ct);
    if (share is null || share.Status != ShareStatus.Active) return Results.StatusCode(StatusCodes.Status410Gone);
    var video = await store.GetVideoByIdAsync(share.VideoVersionId, ct);
    if (video is null) return Results.NotFound();
    try
    {
        var stream = await blobs.OpenReadAsync(video.BlobName, ct);
        return Results.File(stream, "video/mp4", enableRangeProcessing: true, lastModified: video.CreatedUtc,
            entityTag: new Microsoft.Net.Http.Headers.EntityTagHeaderValue("\"" + video.Sha256 + "\""));
    }
    catch (Azure.RequestFailedException) { return Results.NotFound(); }
}).AllowAnonymous().RequireRateLimiting("watch-video");

app.Run();

static async Task<bool> IsUploaderAsync(HttpContext context, UserManager<PortalUser> users)
{
    var user = await users.GetUserAsync(context.User);
    return user is { IsDisabled: false } && (context.User.IsInRole("Admin") || context.User.IsInRole("Uploader"));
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
    Console.Write("Neues Kennwort (mind. 12 Zeichen, Groß-/Kleinbuchstabe, Zahl, Sonderzeichen): ");
    var password = ReadSecret();
    Console.WriteLine();
    Console.Write("Kennwort wiederholen: ");
    var confirmation = ReadSecret();
    Console.WriteLine();
    if (password.Length < 12 || password != confirmation) throw new InvalidOperationException("Kennwort ist zu kurz oder stimmt nicht überein.");
    if (!password.Any(char.IsUpper) || !password.Any(char.IsLower) || !password.Any(char.IsDigit) || !password.Any(c => !char.IsLetterOrDigit(c)))
        throw new InvalidOperationException("Kennwort benötigt mindestens einen Großbuchstaben, Kleinbuchstaben, eine Zahl und ein Sonderzeichen.");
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
