using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using RetroVideoPortal.Infrastructure.Persistence;
using RetroVideoPortal.Infrastructure.Security;

using RetroVideoPortal.Infrastructure.Storage;

namespace RetroVideoPortal.Web.Pages.Admin;

public sealed class IndexModel(UserManager<PortalUser> users, RoleManager<IdentityRole> roles,
    HealthCheckService health, IConfiguration configuration, IWebHostEnvironment environment,
    IHostApplicationLifetime lifetime, AzureStorageIdentityService azureIdentity, BlobVideoStorage videoStorage) : PageModel
{
    [BindProperty, ValidateNever] public CreateInput Input { get; set; } = new();
    public List<UserRow> Users { get; private set; } = [];
    public string? Notice { get; private set; }
    public string? TemporaryPassword { get; private set; }
    public string HealthStatus { get; private set; } = "unknown";
    public IEnumerable<string> AzureErrors => ModelState
        .Where(entry => !entry.Key.StartsWith("Input.", StringComparison.OrdinalIgnoreCase) && !entry.Key.StartsWith("Settings.", StringComparison.OrdinalIgnoreCase))
        .SelectMany(entry => entry.Value?.Errors ?? [])
        .Select(error => string.IsNullOrWhiteSpace(error.ErrorMessage) ? error.Exception?.GetBaseException().Message ?? "Eingabe konnte nicht verarbeitet werden." : error.ErrorMessage)
        .Where(message => !string.IsNullOrWhiteSpace(message));
    public string StorageAuthMode => configuration["Storage:AuthMode"] ?? "ConnectionString";
    [BindProperty] public RuntimeConfigurationInput Settings { get; set; } = new();
    [BindProperty] public AzureInput Azure { get; set; } = new();
    public AzureIdentityStatus AzureStatus { get; private set; } = new("", "", "", "", "", "", false, null);
    public IReadOnlyList<AzureStorageAccountOption> StorageAccounts { get; private set; } = [];
    public AzureStoragePermissionReport? PermissionReport { get; private set; }

    public async Task OnGetAsync() { Settings = ReadRuntimeConfiguration(); await LoadAsync(); }

    public async Task<IActionResult> OnPostCreateAsync()
    {
        if (string.IsNullOrWhiteSpace(Input.Email) || Input.Email.Length > 254 || !new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(Input.Email))
            ModelState.AddModelError("Input.Email", "Bitte geben Sie eine gültige E-Mail-Adresse ein.");
        if (Input.Role is not ("Admin" or "Uploader")) ModelState.AddModelError("Input.Role", "Bitte wählen Sie eine gültige Rolle.");
        if (!ModelState.IsValid) { await LoadAsync(); return Page(); }
        var existing = await users.FindByEmailAsync(Input.Email.Trim());
        if (existing is not null) { ModelState.AddModelError("Input.Email", "Diese E-Mail-Adresse ist bereits vorhanden."); await LoadAsync(); return Page(); }
        var roleName = Input.Role == "Admin" ? "Admin" : "Uploader";
        if (!await roles.RoleExistsAsync(roleName)) { ModelState.AddModelError("Input.Role", "Unbekannte Rolle."); await LoadAsync(); return Page(); }
        TemporaryPassword = CreatePassword();
        var user = new PortalUser { Email = Input.Email.Trim(), UserName = Input.Email.Trim(), EmailConfirmed = true, MustChangePassword = true, CreatedUtc = DateTimeOffset.UtcNow };
        var result = await users.CreateAsync(user, TemporaryPassword);
        if (result.Succeeded) result = await users.AddToRoleAsync(user, roleName);
        if (!result.Succeeded)
        {
            foreach (var error in result.Errors) ModelState.AddModelError(string.Empty, error.Description);
            TemporaryPassword = null;
        }
        else Notice = $"Benutzer {user.Email} mit Rolle {roleName} wurde angelegt.";
        Input = new();
        await LoadAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostSaveConfigurationAsync()
    {
        foreach (var key in ModelState.Keys.Where(k => k.StartsWith("Input.", StringComparison.Ordinal)).ToArray()) ModelState.Remove(key);
        if (Settings.Upload.RetryMaxDelayMs < Settings.Upload.RetryBaseDelayMs)
            ModelState.AddModelError("Settings.Upload.RetryMaxDelayMs", "Die maximale Wartezeit muss mindestens so groß wie die Basiswartezeit sein.");
        if (Settings.Storage.Sas.UploadMaximumLifetimeMinutes < Settings.Storage.Sas.UploadLifetimeMinutes)
            ModelState.AddModelError("Settings.Storage.Sas.UploadMaximumLifetimeMinutes", "Die maximale Upload-Linkdauer muss mindestens so groß wie die Standarddauer sein.");
        if (!Settings.RateLimiting.AreWindowsValid())
            ModelState.AddModelError("Settings.RateLimiting", "Bitte prüfen Sie die Grenzwerte der Rate Limits.");
        if (!ModelState.IsValid) { Notice = "Konfiguration wurde nicht gespeichert."; await LoadAsync(); return Page(); }

        var dataDirectory = configuration["DataDirectory"] ?? Path.Combine(environment.ContentRootPath, "data");
        Directory.CreateDirectory(dataDirectory);
        var target = Path.Combine(dataDirectory, "admin-settings.json");
        var temporary = target + ".tmp";
        var saved = BuildSettingsDocument(target);
        await System.IO.File.WriteAllTextAsync(temporary, saved.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        System.IO.File.Move(temporary, target, overwrite: true);
        Notice = "Konfiguration gespeichert. Der Dienst startet nach dem Speichern neu, damit alle Komponenten die neuen Werte übernehmen.";
        await LoadAsync();
        Response.OnCompleted(() => { lifetime.StopApplication(); return Task.CompletedTask; });
        return Page();
    }

    public async Task<IActionResult> OnPostUseManagedIdentityAsync()
    {
        ModelState.Clear();
        azureIdentity.ConfigureManagedIdentity(Azure.ClientId);
        Notice = "Managed Identity eingestellt. Dieser Schritt aktiviert eine echte Azure Managed Identity am Azure-Host; eine Zertifikatsdatei wird dafür nicht verwendet. Testen Sie den Token und wählen Sie danach ein Storage-Konto.";
        Response.OnCompleted(() => { lifetime.StopApplication(); return Task.CompletedTask; });
        return await PageAfterLoadAsync();
    }

    public async Task<IActionResult> OnPostGenerateAzureCertificateAsync()
    {
        ModelState.Clear();
        try
        {
            var thumbprint = azureIdentity.GenerateCertificate(Azure.TenantId, Azure.ClientId, Azure.PfxPassword);
            Notice = $"Zertifikat erzeugt (Thumbprint {thumbprint}). Laden Sie die .cer-Datei herunter und hinterlegen Sie sie in der Entra-App unter Zertifikate. Den PFX-Private-Key können Sie genau einmal herunterladen; das Kennwort kennen nur Sie.";
            Response.OnCompleted(() => { lifetime.StopApplication(); return Task.CompletedTask; });
        }
        catch (Exception e) when (e is InvalidOperationException or CryptographicException)
        { ModelState.AddModelError(string.Empty, e.Message); }
        return await PageAfterLoadAsync();
    }

    public IActionResult OnGetDownloadAzurePublicCertificate()
    {
        try { return File(azureIdentity.DownloadPublicCertificate(), "application/pkix-cert", "retroVideoPortal-azure-public.cer"); }
        catch (InvalidOperationException) { return NotFound(); }
    }

    public IActionResult OnPostDownloadAzurePrivateCertificate()
    {
        try
        {
            Response.Headers.CacheControl = "no-store, no-cache, max-age=0";
            Response.Headers.Pragma = "no-cache";
            return File(azureIdentity.DownloadPrivateCertificateOnce(), "application/x-pkcs12", "retroVideoPortal-azure-private-once.pfx");
        }
        catch (InvalidOperationException) { return NotFound(); }
    }

    public async Task<IActionResult> OnPostTestAzureIdentityAsync(CancellationToken ct)
    {
        ModelState.Clear();
        try
        {
            var discovery = await azureIdentity.TestIdentityAndListAccountsAsync(Azure.SubscriptionId, ct);
            StorageAccounts = discovery.Accounts;
            Notice = discovery.Message;
        }
        catch (Exception e) when (e is InvalidOperationException or global::Azure.RequestFailedException or global::Azure.Identity.AuthenticationFailedException or HttpRequestException)
        { ModelState.AddModelError(string.Empty, e.Message); }
        AzureStatus = azureIdentity.GetStatus();
        await LoadAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostSelectAzureStorageAsync(string accountName, string resourceGroup, CancellationToken ct)
    {
        ModelState.Clear();
        try
        {
            var discovery = await azureIdentity.TestIdentityAndListAccountsAsync(Azure.SubscriptionId, ct);
            var account = discovery.Accounts.FirstOrDefault(x => x.Name == accountName && x.ResourceGroup == resourceGroup)
                ?? throw new InvalidOperationException("Storage-Konto nicht in der Subscription gefunden.");
            await azureIdentity.SelectStorageAsync(Azure.SubscriptionId, account, ct);
            Notice = $"Storage-Konto {account.Name} gespeichert. Der Dienst startet nach dem Speichern neu, damit Blob- und Table-Verbindungen auf Entra-Token wechseln."
                + await SetAzureCorsAsync(account.BlobEndpoint, ct);
            Response.OnCompleted(() => { lifetime.StopApplication(); return Task.CompletedTask; });
        }
        catch (Exception e) when (e is InvalidOperationException or global::Azure.RequestFailedException or global::Azure.Identity.AuthenticationFailedException or HttpRequestException)
        { ModelState.AddModelError(string.Empty, e.Message); }
        return await PageAfterLoadAsync();
    }

    public async Task<IActionResult> OnPostSelectManualAzureStorageAsync(CancellationToken ct)
    {
        ModelState.Clear();
        try
        {
            var discovery = await azureIdentity.TestIdentityAndListAccountsAsync(Azure.SubscriptionId, ct);
            var name = Azure.AccountName.Trim();
            var blob = string.IsNullOrWhiteSpace(Azure.BlobEndpoint) ? $"https://{name}.blob.core.windows.net/" : Azure.BlobEndpoint.Trim();
            var table = string.IsNullOrWhiteSpace(Azure.TableEndpoint) ? $"https://{name}.table.core.windows.net/" : Azure.TableEndpoint.Trim();
            var account = new AzureStorageAccountOption(name, Azure.ResourceGroup.Trim(), blob, table);
            await azureIdentity.SelectStorageAsync(Azure.SubscriptionId, account, ct, allowUnlisted: !discovery.CanList);
            Notice = $"Storage-Konto {account.Name} verbunden und Datenzugriff geprüft. Der Dienst startet neu, um die Entra-Verbindung zu übernehmen."
                + await SetAzureCorsAsync(account.BlobEndpoint, ct);
            Response.OnCompleted(() => { lifetime.StopApplication(); return Task.CompletedTask; });
        }
        catch (Exception e) when (e is InvalidOperationException or global::Azure.RequestFailedException or global::Azure.Identity.AuthenticationFailedException or HttpRequestException)
        { ModelState.AddModelError(string.Empty, e.Message); }
        return await PageAfterLoadAsync();
    }

    public async Task<IActionResult> OnPostRevokeAzureSasAsync(CancellationToken ct)
    {
        ModelState.Clear();
        try
        {
            await azureIdentity.RotateStorageKeysAndRevokeSasAsync(ct);
            Notice = "Azure hat alle User Delegation Keys widerrufen und beide Account Keys rotiert. Damit werden User-Delegation-, Service- und Account-SAS ungültig. Azure kann eine kurze Verteilungsverzögerung haben; externe Anwendungen mit Account Keys müssen aktualisiert werden.";
        }
        catch (Exception e) when (e is InvalidOperationException or global::Azure.RequestFailedException or global::Azure.Identity.AuthenticationFailedException or HttpRequestException)
        { ModelState.AddModelError(string.Empty, e.Message); }
        return await PageAfterLoadAsync();
    }

    public async Task<IActionResult> OnPostRefreshAndCheckStorageAsync(CancellationToken ct)
    {
        ModelState.Clear();
        try
        {
            PermissionReport = await azureIdentity.TestEffectiveStoragePermissionsAsync(ct);
            Notice = "Neuer Storage-Zugriffstoken erstellt. Die folgenden Prüfungen zeigen, welche Datenoperationen die Identität aktuell tatsächlich ausführen darf.";
        }
        catch (Exception e) when (e is InvalidOperationException or global::Azure.RequestFailedException or global::Azure.Identity.AuthenticationFailedException or HttpRequestException)
        { ModelState.AddModelError(string.Empty, e.Message); }
        return await PageAfterLoadAsync();
    }

    public async Task<IActionResult> OnPostUseLocalDevStorageAsync(CancellationToken ct)
    {
        ModelState.Clear();
        try
        {
            await azureIdentity.SetStorageModeAsync("ConnectionString", ct);
            Notice = "Lokaler Dev-Storage (Azurite) ausgewählt. Die Änderung wird nach dem Neustart des Portal-Containers wirksam.";
            Response.OnCompleted(() => { lifetime.StopApplication(); return Task.CompletedTask; });
        }
        catch (InvalidOperationException e) { ModelState.AddModelError(string.Empty, e.Message); }
        return await PageAfterLoadAsync();
    }

    public async Task<IActionResult> OnPostUseAzureStorageAsync(CancellationToken ct)
    {
        ModelState.Clear();
        try
        {
            await azureIdentity.SetStorageModeAsync("Entra", ct);
            Notice = "Azure Entra-Storage ausgewählt. Die Änderung wird nach dem Neustart des Portal-Containers wirksam."
                + await SetAzureCorsAsync(configuration["Storage:BlobEndpoint"], ct);
            Response.OnCompleted(() => { lifetime.StopApplication(); return Task.CompletedTask; });
        }
        catch (InvalidOperationException e) { ModelState.AddModelError(string.Empty, e.Message); }
        return await PageAfterLoadAsync();
    }

    // Ein CORS-Fehler verhindert das Umschalten nicht; der Admin erfährt, was manuell zu tun ist.
    private async Task<string> SetAzureCorsAsync(string? blobEndpoint, CancellationToken ct)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(blobEndpoint)) return " CORS nicht gesetzt: Blob-Endpunkt fehlt.";
            var client = new global::Azure.Storage.Blobs.BlobServiceClient(new Uri(blobEndpoint), azureIdentity.CreateCredential());
            await videoStorage.ApplyCorsAsync(client, ct);
            return " Die Blob-CORS-Regel für das Portal wurde gesetzt.";
        }
        catch (Exception e) when (e is InvalidOperationException or global::Azure.RequestFailedException or global::Azure.Identity.AuthenticationFailedException or HttpRequestException)
        {
            var reason = e is global::Azure.RequestFailedException failed ? $"HTTP {failed.Status}" : e.GetType().Name;
            return $" CORS konnte nicht gesetzt werden ({reason}). Bitte die Regel im Azure-Portal eintragen.";
        }
    }

    private async Task<IActionResult> PageAfterLoadAsync()
    {
        AzureStatus = azureIdentity.GetStatus();
        await LoadAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostToggleDisabledAsync(string userId)
    {
        var target = await users.FindByIdAsync(userId);
        if (target is null) return NotFound();
        if (target.Id == users.GetUserId(User)) { Notice = "Das eigene Konto kann hier nicht deaktiviert werden."; await LoadAsync(); return Page(); }
        if (!target.IsDisabled && await users.IsInRoleAsync(target, "Admin") && (await users.GetUsersInRoleAsync("Admin")).Count <= 1)
        { Notice = "Der letzte Administrator kann nicht deaktiviert werden."; await LoadAsync(); return Page(); }
        target.IsDisabled = !target.IsDisabled;
        await users.UpdateSecurityStampAsync(target);
        await users.UpdateAsync(target);
        Notice = target.IsDisabled ? "Benutzer deaktiviert." : "Benutzer aktiviert.";
        await LoadAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostToggleUploaderAsync(string userId)
    {
        var target = await users.FindByIdAsync(userId);
        if (target is null) return NotFound();
        if (await users.IsInRoleAsync(target, "Uploader")) await users.RemoveFromRoleAsync(target, "Uploader");
        else await users.AddToRoleAsync(target, "Uploader");
        await users.UpdateSecurityStampAsync(target);
        Notice = "Uploader-Rolle aktualisiert.";
        await LoadAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostToggleAdminAsync(string userId)
    {
        var target = await users.FindByIdAsync(userId);
        if (target is null) return NotFound();
        if (target.Id == users.GetUserId(User)) { Notice = "Das eigene Admin-Recht kann hier nicht entfernt werden."; await LoadAsync(); return Page(); }
        if (await users.IsInRoleAsync(target, "Admin"))
        {
            if ((await users.GetUsersInRoleAsync("Admin")).Count <= 1) { Notice = "Der letzte Administrator kann nicht entfernt werden."; await LoadAsync(); return Page(); }
            await users.RemoveFromRoleAsync(target, "Admin");
        }
        else await users.AddToRoleAsync(target, "Admin");
        await users.UpdateSecurityStampAsync(target);
        Notice = "Admin-Rolle aktualisiert.";
        await LoadAsync();
        return Page();
    }

    private async Task LoadAsync()
    {
        if (!Request.HasFormContentType || !Request.Form.ContainsKey("Settings.Uploads.SessionHours"))
            Settings = ReadRuntimeConfiguration();
        AzureStatus = azureIdentity.GetStatus();
        if (string.IsNullOrEmpty(Azure.TenantId)) Azure.TenantId = AzureStatus.TenantId;
        if (string.IsNullOrEmpty(Azure.ClientId)) Azure.ClientId = AzureStatus.ClientId;
        if (string.IsNullOrEmpty(Azure.SubscriptionId)) Azure.SubscriptionId = AzureStatus.SubscriptionId;
        Users.Clear();
        var current = users.GetUserId(User);
        foreach (var user in await users.Users.OrderBy(x => x.Email).ToListAsync())
            Users.Add(new UserRow(user.Id, user.Email ?? "", await users.GetRolesAsync(user), user.IsDisabled, user.Id == current));
        var report = await health.CheckHealthAsync();
        HealthStatus = report.Status.ToString();
    }

    private RuntimeConfigurationInput ReadRuntimeConfiguration()
    {
        var value = new RuntimeConfigurationInput();
        configuration.GetSection("Uploads").Bind(value.Uploads);
        configuration.GetSection("Storage:Containers").Bind(value.Storage.Containers);
        configuration.GetSection("Storage:Sas").Bind(value.Storage.Sas);
        configuration.GetSection("Storage:Cleanup").Bind(value.Storage.Cleanup);
        value.Storage.PublicBlobEndpoint = configuration["Storage:PublicBlobEndpoint"] ?? value.Storage.PublicBlobEndpoint;
        configuration.GetSection("Upload").Bind(value.Upload);
        configuration.GetSection("Playback").Bind(value.Playback);
        configuration.GetSection("Retention").Bind(value.Retention);
        configuration.GetSection("RateLimiting").Bind(value.RateLimiting);
        configuration.GetSection("Portal").Bind(value.Portal);
        configuration.GetSection("Mail").Bind(value.Mail);
        value.Logging.Default = configuration["Logging:LogLevel:Default"] ?? value.Logging.Default;
        value.Logging.MicrosoftAspNetCore = configuration["Logging:LogLevel:Microsoft.AspNetCore"] ?? value.Logging.MicrosoftAspNetCore;
        value.AllowedHosts = configuration["AllowedHosts"] ?? value.AllowedHosts;
        return value;
    }

    private JsonObject BuildSettingsDocument(string path)
    {
        var root = System.IO.File.Exists(path) ? JsonNode.Parse(System.IO.File.ReadAllText(path)) as JsonObject ?? new() : new();
        var oldStorage = root["Storage"] as JsonObject;
        var storage = JsonSerializer.SerializeToNode(Settings.Storage)!.AsObject();
        if (oldStorage is not null)
            foreach (var key in new[] { "AuthMode", "AccountName", "BlobEndpoint", "TableEndpoint" })
                if (oldStorage[key] is { } node) storage[key] = node.DeepClone();
        root["Uploads"] = JsonSerializer.SerializeToNode(Settings.Uploads);
        root["Storage"] = storage;
        root["Upload"] = JsonSerializer.SerializeToNode(Settings.Upload);
        root["Playback"] = JsonSerializer.SerializeToNode(Settings.Playback);
        root["Retention"] = JsonSerializer.SerializeToNode(Settings.Retention);
        root["RateLimiting"] = JsonSerializer.SerializeToNode(Settings.RateLimiting);
        root["Portal"] = JsonSerializer.SerializeToNode(Settings.Portal);
        root["Mail"] = JsonSerializer.SerializeToNode(Settings.Mail);
        root["Logging"] = new JsonObject { ["LogLevel"] = new JsonObject { ["Default"] = Settings.Logging.Default, ["Microsoft.AspNetCore"] = Settings.Logging.MicrosoftAspNetCore } };
        root["AllowedHosts"] = Settings.AllowedHosts;
        return root;
    }

    private static string CreatePassword()
    {
        const string upper = "ABCDEFGHJKLMNPQRSTUVWXYZ";
        const string lower = "abcdefghijkmnopqrstuvwxyz";
        const string digits = "23456789";
        const string symbols = "!@$%*-_+?";
        const string alphabet = upper + lower + digits + symbols;
        var chars = new List<char> { Pick(upper), Pick(lower), Pick(digits), Pick(symbols) };
        while (chars.Count < 24) chars.Add(Pick(alphabet));
        return string.Concat(chars.OrderBy(_ => RandomNumberGenerator.GetInt32(int.MaxValue)));
        static char Pick(string source) => source[RandomNumberGenerator.GetInt32(source.Length)];
    }

    public sealed class CreateInput { public string Email { get; set; } = ""; public string Role { get; set; } = "Uploader"; }
    public sealed class AzureInput
    {
        public string Mode { get; set; } = "Certificate";
        public string TenantId { get; set; } = "";
        public string ClientId { get; set; } = "";
        public string SubscriptionId { get; set; } = "";
        public string PfxPassword { get; set; } = "";
        public string ResourceGroup { get; set; } = "";
        public string AccountName { get; set; } = "";
        public string BlobEndpoint { get; set; } = "";
        public string TableEndpoint { get; set; } = "";
    }
    public sealed record UserRow(string Id, string Email, IList<string> Roles, bool Disabled, bool IsCurrent);
}
