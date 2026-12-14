using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Core;
using Azure.Identity;
using Microsoft.AspNetCore.DataProtection;

namespace RetroVideoPortal.Infrastructure.Security;

public sealed class AzureStorageIdentityService(IConfiguration configuration, IDataProtectionProvider protection)
{
    private readonly string _dataDirectory = configuration["DataDirectory"] ?? Path.Combine(AppContext.BaseDirectory, "data");
    private readonly IDataProtector _protector = protection.CreateProtector("retroVideoPortal.AzureStorageIdentity.v1");
    private readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public AzureIdentityStatus GetStatus()
    {
        var state = ReadState();
        return new(state.Mode, state.TenantId, state.ClientId, state.SubscriptionId, state.AccountName,
            state.Thumbprint, state.PrivateDownloadAvailable, state.LastTokenTestUtc);
    }

    public void ConfigureManagedIdentity(string? clientId)
    {
        var state = ReadState() with { Mode = "ManagedIdentity", ClientId = clientId?.Trim() ?? "", TenantId = "", ProtectedPfx = "", Thumbprint = "", PrivateDownloadAvailable = false, LastTokenTestUtc = null };
        WriteState(state);
    }

    public string GenerateCertificate(string tenantId, string clientId, string pfxPassword)
    {
        if (!Guid.TryParse(tenantId, out _) || !Guid.TryParse(clientId, out _))
            throw new InvalidOperationException("Tenant-ID und Client-ID müssen gültige GUIDs sein.");
        if (pfxPassword.Length < 12 || pfxPassword.Any(char.IsControl)) throw new InvalidOperationException("Das PFX-Kennwort muss mindestens 12 Zeichen lang sein und darf keine Steuerzeichen enthalten.");
        using var key = RSA.Create(3072);
        var request = new CertificateRequest("CN=retroVideoPortal Storage", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(2));
        var pfx = certificate.Export(X509ContentType.Pfx, pfxPassword);
        var state = ReadState() with
        {
            Mode = "Certificate", TenantId = tenantId.Trim(), ClientId = clientId.Trim(),
            PublicCertificate = Convert.ToBase64String(certificate.Export(X509ContentType.Cert)),
            ProtectedPfx = _protector.Protect(Convert.ToBase64String(pfx) + "\n" + pfxPassword),
            Thumbprint = certificate.Thumbprint ?? "", PrivateDownloadAvailable = true, LastTokenTestUtc = null
        };
        WriteState(state);
        return state.Thumbprint;
    }

    public byte[] DownloadPublicCertificate()
    {
        var state = ReadState();
        if (string.IsNullOrEmpty(state.PublicCertificate)) throw new InvalidOperationException("Es wurde noch kein Zertifikat erzeugt.");
        return Convert.FromBase64String(state.PublicCertificate);
    }

    public byte[] DownloadPrivateCertificateOnce()
    {
        var state = ReadState();
        if (!state.PrivateDownloadAvailable || string.IsNullOrEmpty(state.ProtectedPfx))
            throw new InvalidOperationException("Der einmalige Download des Private-Key-Zertifikats wurde bereits verwendet oder es gibt kein Zertifikat.");
        var parts = _protector.Unprotect(state.ProtectedPfx).Split('\n', 2);
        if (parts.Length != 2) throw new InvalidOperationException("Das gespeicherte Zertifikat ist ungültig.");
        WriteState(state with { PrivateDownloadAvailable = false });
        return Convert.FromBase64String(parts[0]);
    }

    public TokenCredential CreateCredential()
    {
        var state = ReadState();
        if (state.Mode == "ManagedIdentity")
        {
#pragma warning disable CS0618 // Azure.Identity 1.21's managed identity constructors expose these as obsolete in favor of a not-yet-resolved overload.
            if (string.IsNullOrWhiteSpace(state.ClientId)) return new ManagedIdentityCredential();
            return new ManagedIdentityCredential(state.ClientId);
#pragma warning restore CS0618
        }
        if (state.Mode != "Certificate" || string.IsNullOrEmpty(state.ProtectedPfx))
            throw new InvalidOperationException("Die Azure-Identität wurde noch nicht eingerichtet.");
        var parts = _protector.Unprotect(state.ProtectedPfx).Split('\n', 2);
        var cert = X509CertificateLoader.LoadPkcs12(Convert.FromBase64String(parts[0]), parts[1], X509KeyStorageFlags.EphemeralKeySet);
        return new ClientCertificateCredential(state.TenantId, state.ClientId, cert);
    }

    public async Task<AzureStorageDiscoveryResult> TestIdentityAndListAccountsAsync(string subscriptionId, CancellationToken ct)
    {
        if (!Guid.TryParse(subscriptionId, out _)) throw new InvalidOperationException("Bitte eine gültige Azure-Subscription-ID angeben.");
        var credential = CreateCredential();
        var token = await credential.GetTokenAsync(new TokenRequestContext(["https://management.azure.com/.default"]), ct);
        WriteState(ReadState() with { SubscriptionId = subscriptionId, LastTokenTestUtc = DateTimeOffset.UtcNow });
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://management.azure.com/subscriptions/{Uri.EscapeDataString(subscriptionId)}/providers/Microsoft.Storage/storageAccounts?api-version=2023-05-01");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        using var response = await client.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (response.StatusCode == System.Net.HttpStatusCode.Forbidden)
            return new(true, false, [], "Token erfolgreich erstellt. Azure verweigert nur das Auflisten der Konten (403); für die Liste braucht die Identität Reader auf der Subscription. Sie können das Konto unten manuell eintragen.");
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Token wurde erstellt, aber die Storage-Konten konnten nicht geladen werden (HTTP {(int)response.StatusCode}).");
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        var results = new List<AzureStorageAccountOption>();
        foreach (var item in root.GetProperty("value").EnumerateArray())
        {
            var id = item.GetProperty("id").GetString() ?? "";
            var name = item.GetProperty("name").GetString() ?? "";
            var parts = id.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var rgIndex = Array.FindIndex(parts, x => x.Equals("resourceGroups", StringComparison.OrdinalIgnoreCase));
            var resourceGroup = rgIndex >= 0 && rgIndex + 1 < parts.Length ? parts[rgIndex + 1] : "";
            var endpoints = item.TryGetProperty("properties", out var props) && props.TryGetProperty("primaryEndpoints", out var p) ? p : default;
            var blob = endpoints.ValueKind == JsonValueKind.Object && endpoints.TryGetProperty("blob", out var b) ? b.GetString() ?? "" : "";
            var table = endpoints.ValueKind == JsonValueKind.Object && endpoints.TryGetProperty("table", out var t) ? t.GetString() ?? "" : "";
            if (name.Length > 0 && blob.Length > 0 && table.Length > 0) results.Add(new(name, resourceGroup, blob, table));
        }
        return new(true, true, results, $"Token erfolgreich erstellt; {results.Count} Storage-Konto/Konten gefunden.");
    }

    public async Task<AzureStoragePermissionReport> TestEffectiveStoragePermissionsAsync(CancellationToken ct)
    {
        var state = ReadState();
        if (string.IsNullOrWhiteSpace(state.AccountName))
            throw new InvalidOperationException("Wählen Sie zuerst das Azure-Storage-Konto aus.");
        var settingsPath = Path.Combine(_dataDirectory, "admin-settings.json");
        var settings = File.Exists(settingsPath) ? JsonNode.Parse(await File.ReadAllTextAsync(settingsPath, ct)) as JsonObject : null;
        var storage = settings?["Storage"] as JsonObject;
        var blobEndpoint = storage?["BlobEndpoint"]?.GetValue<string>();
        var tableEndpoint = storage?["TableEndpoint"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(blobEndpoint) || string.IsNullOrWhiteSpace(tableEndpoint))
            throw new InvalidOperationException("Blob- oder Table-Endpunkt fehlt in der Storage-Konfiguration.");

        // A new credential instance obtains a fresh short-lived access token. Client-credential
        // and managed-identity flows do not issue a user refresh token.
        var credential = CreateCredential();
        var token = await credential.GetTokenAsync(new TokenRequestContext(["https://storage.azure.com/.default"]), ct);
        var claims = ReadSafeTokenClaims(token.Token);
        string? blobResult = null, delegationResult = null, tableReadResult = null, tableWriteResult = null;
        var blobRead = false; var blobDelegation = false; var tableRead = false; var tableWrite = false;
        try
        {
            var blob = new Azure.Storage.Blobs.BlobServiceClient(new Uri(blobEndpoint), credential);
            var container = blob.GetBlobContainerClient(configuration["Storage:Containers:Uploads"] ?? "video-temp");
            var exists = await container.ExistsAsync(ct);
            if (!exists.Value) blobResult = "Upload-Container nicht gefunden";
            else
            {
                await foreach (var _ in container.GetBlobsAsync(cancellationToken: ct).AsPages(pageSizeHint: 1)) break;
                blobRead = true;
                blobResult = "Container-Lesen erfolgreich";
            }
        }
        catch (Exception e) when (e is global::Azure.RequestFailedException or global::Azure.Identity.AuthenticationFailedException or HttpRequestException)
        { blobResult = FormatAzureFailure(e); }
        try
        {
            var blob = new Azure.Storage.Blobs.BlobServiceClient(new Uri(blobEndpoint), credential);
            await blob.GetUserDelegationKeyAsync(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(5), ct);
            blobDelegation = true;
            delegationResult = "User-Delegation-Key darf angefordert werden";
        }
        catch (Exception e) when (e is global::Azure.RequestFailedException or global::Azure.Identity.AuthenticationFailedException or HttpRequestException)
        { delegationResult = FormatAzureFailure(e); }

        var tables = new Azure.Data.Tables.TableServiceClient(new Uri(tableEndpoint), credential);
        try
        {
            await foreach (var _ in tables.GetTableClient("Videos").QueryAsync<Azure.Data.Tables.TableEntity>(maxPerPage: 1, cancellationToken: ct)) break;
            tableRead = true;
            tableReadResult = "Videos-Tabelle lesen erfolgreich";
        }
        catch (Exception e) when (e is global::Azure.RequestFailedException or global::Azure.Identity.AuthenticationFailedException or HttpRequestException)
        { tableReadResult = FormatAzureFailure(e); }
        try
        {
            var probeTable = tables.GetTableClient("Videos");
            var probe = new Azure.Data.Tables.TableEntity("portal-health", Guid.NewGuid().ToString("N")) { ["CreatedUtc"] = DateTimeOffset.UtcNow };
            await probeTable.AddEntityAsync(probe, ct);
            await probeTable.DeleteEntityAsync(probe.PartitionKey, probe.RowKey, cancellationToken: ct);
            tableWrite = true;
            tableWriteResult = "Testeintrag anlegen/löschen erfolgreich";
        }
        catch (Exception e) when (e is global::Azure.RequestFailedException or global::Azure.Identity.AuthenticationFailedException or HttpRequestException)
        { tableWriteResult = FormatAzureFailure(e); }

        WriteState(ReadState() with { LastTokenTestUtc = DateTimeOffset.UtcNow });
        return new(state.AccountName, claims.TenantId, claims.ClientId, claims.ObjectId, token.ExpiresOn,
            blobRead, blobResult ?? "nicht geprüft", blobDelegation, delegationResult ?? "nicht geprüft",
            tableRead, tableReadResult ?? "nicht geprüft", tableWrite, tableWriteResult ?? "nicht geprüft");
    }

    public async Task SetStorageModeAsync(string mode, CancellationToken ct)
    {
        if (mode == "Entra")
        {
            var state = ReadState();
            if (string.IsNullOrWhiteSpace(state.AccountName) || state.Mode is not ("Certificate" or "ManagedIdentity"))
                throw new InvalidOperationException("Richten Sie zuerst eine Azure-Identität ein und verbinden Sie ein Storage-Konto.");
            _ = CreateCredential();
        }
        else if (mode != "ConnectionString") throw new InvalidOperationException("Unbekannter Storage-Modus.");
        var path = Path.Combine(_dataDirectory, "admin-settings.json");
        var root = File.Exists(path) ? JsonNode.Parse(await File.ReadAllTextAsync(path, ct)) as JsonObject : new JsonObject();
        root ??= new JsonObject();
        var storage = root["Storage"] as JsonObject ?? new JsonObject();
        root["Storage"] = storage;
        storage["AuthMode"] = mode;
        // Der browsersichtbare Endpunkt gehört zum Speicher: in Azure der Blob-Endpunkt des Kontos, lokal
        // wieder der Wert aus der Umgebung (die Admin-Datei würde ihn sonst überschreiben).
        if (mode == "Entra" && storage["BlobEndpoint"]?.GetValue<string>() is { Length: > 0 } blobEndpoint)
            storage["PublicBlobEndpoint"] = blobEndpoint;
        else if (mode == "ConnectionString" && Uri.TryCreate(storage["PublicBlobEndpoint"]?.GetValue<string>(), UriKind.Absolute, out var current) &&
                 current.Host.Contains(".blob.core.", StringComparison.OrdinalIgnoreCase))
            storage.Remove("PublicBlobEndpoint");
        await WriteSettingsAsync(path, root, ct);
    }

    private static (string TenantId, string ClientId, string ObjectId) ReadSafeTokenClaims(string token)
    {
        try
        {
            var parts = token.Split('.');
            var payload = parts.Length > 1 ? parts[1] : "";
            payload = payload.Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
            using var claims = JsonDocument.Parse(Convert.FromBase64String(payload));
            string Claim(params string[] names)
            {
                foreach (var name in names)
                    if (claims.RootElement.TryGetProperty(name, out var value)) return value.GetString() ?? "";
                return "";
            }
            return (Claim("tid"), Claim("appid", "azp"), Claim("oid"));
        }
        catch (Exception e) when (e is FormatException or JsonException) { return ("", "", ""); }
    }

    private static string FormatAzureFailure(Exception exception) => exception is Azure.RequestFailedException requestFailed
        ? $"HTTP {requestFailed.Status} / {requestFailed.ErrorCode ?? "Azure-Fehler"}"
        : exception.GetType().Name;

    public async Task SelectStorageAsync(string subscriptionId, AzureStorageAccountOption account, CancellationToken ct, bool allowUnlisted = false)
    {
        var available = await TestIdentityAndListAccountsAsync(subscriptionId, ct);
        if (available.CanList && !available.Accounts.Any(x => x.Name == account.Name && x.ResourceGroup == account.ResourceGroup))
            throw new InvalidOperationException("Das gewählte Storage-Konto ist in der aktuellen Subscription nicht verfügbar.");
        if (!available.CanList && !allowUnlisted)
            throw new InvalidOperationException("Storage-Konten können nicht aufgelistet werden. Verwenden Sie die manuelle Auswahl.");
        ValidateManualSelection(account);
        var credential = CreateCredential();
        var blobService = new Azure.Storage.Blobs.BlobServiceClient(new Uri(account.BlobEndpoint), credential);
        var now = DateTimeOffset.UtcNow;
        await blobService.GetUserDelegationKeyAsync(now.AddMinutes(-1), now.AddMinutes(15), ct);
        var tableService = new Azure.Data.Tables.TableServiceClient(new Uri(account.TableEndpoint), credential);
        await tableService.GetTableClient("Videos").CreateIfNotExistsAsync(ct);
        var state = ReadState() with { SubscriptionId = subscriptionId, AccountName = account.Name, ResourceGroup = account.ResourceGroup };
        WriteState(state);
        var path = Path.Combine(_dataDirectory, "admin-settings.json");
        var root = File.Exists(path) ? JsonNode.Parse(await File.ReadAllTextAsync(path, ct)) as JsonObject : new JsonObject();
        root ??= new JsonObject();
        var storage = root["Storage"] as JsonObject ?? new JsonObject();
        root["Storage"] = storage;
        storage["AuthMode"] = "Entra";
        storage["AccountName"] = account.Name;
        storage["BlobEndpoint"] = account.BlobEndpoint;
        storage["PublicBlobEndpoint"] = account.BlobEndpoint;
        storage["TableEndpoint"] = account.TableEndpoint;
        var azure = root["Azure"] as JsonObject ?? new JsonObject();
        root["Azure"] = azure;
        azure["Mode"] = state.Mode;
        azure["TenantId"] = state.TenantId;
        azure["ClientId"] = state.ClientId;
        azure["SubscriptionId"] = subscriptionId;
        azure["ResourceGroup"] = account.ResourceGroup;
        await WriteSettingsAsync(path, root, ct);
    }

    private static void ValidateManualSelection(AzureStorageAccountOption account)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(account.Name, "^[a-z0-9]{3,24}$") || string.IsNullOrWhiteSpace(account.ResourceGroup) || account.ResourceGroup.Contains('/'))
            throw new InvalidOperationException("Storage-Kontoname oder Resource Group ist ungültig.");
        if (!Uri.TryCreate(account.BlobEndpoint, UriKind.Absolute, out var blob) || blob.Scheme != Uri.UriSchemeHttps ||
            !Uri.TryCreate(account.TableEndpoint, UriKind.Absolute, out var table) || table.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Blob- und Table-Endpunkt müssen gültige HTTPS-Adressen sein.");
    }

    public async Task RotateStorageKeysAndRevokeSasAsync(CancellationToken ct)
    {
        var state = ReadState();
        if (string.IsNullOrEmpty(state.SubscriptionId) || string.IsNullOrEmpty(state.ResourceGroup) || string.IsNullOrEmpty(state.AccountName))
            throw new InvalidOperationException("Wählen Sie zuerst ein Azure-Storage-Konto aus.");
        var token = await CreateCredential().GetTokenAsync(new TokenRequestContext(["https://management.azure.com/.default"]), ct);
        using var client = new HttpClient();
        var baseUrl = $"https://management.azure.com/subscriptions/{Uri.EscapeDataString(state.SubscriptionId)}/resourceGroups/{Uri.EscapeDataString(state.ResourceGroup)}/providers/Microsoft.Storage/storageAccounts/{Uri.EscapeDataString(state.AccountName)}";
        using (var revoke = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/revokeUserDelegationKeys?api-version=2023-05-01"))
        {
            revoke.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
            using var response = await client.SendAsync(revoke, ct);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"Azure hat den Widerruf der User Delegation Keys abgelehnt (HTTP {(int)response.StatusCode}). Benötigt wird Microsoft.Storage/storageAccounts/revokeUserDelegationKeys/action.");
        }
        foreach (var keyName in new[] { "key1", "key2" })
        {
            using var rotate = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/regenerateKey?api-version=2023-05-01")
            {
                Content = System.Net.Http.Json.JsonContent.Create(new { keyName })
            };
            rotate.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
            using var response = await client.SendAsync(rotate, ct);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"Azure hat die Rotation von {keyName} abgelehnt (HTTP {(int)response.StatusCode}). Bereits ausgeführte Widerrufe/Rotationen bleiben wirksam. Benötigt wird Microsoft.Storage/storageAccounts/regeneratekey/action.");
        }
    }

    private AzureIdentityState ReadState()
    {
        var path = Path.Combine(_dataDirectory, "azure-storage-identity.json");
        return File.Exists(path) ? JsonSerializer.Deserialize<AzureIdentityState>(File.ReadAllText(path), _json) ?? new() : new();
    }

    private void WriteState(AzureIdentityState state)
    {
        Directory.CreateDirectory(_dataDirectory);
        File.WriteAllText(Path.Combine(_dataDirectory, "azure-storage-identity.json"), JsonSerializer.Serialize(state, _json));
    }

    private static async Task WriteSettingsAsync(string path, JsonObject root, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        await File.WriteAllTextAsync(temporary, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), ct);
        File.Move(temporary, path, overwrite: true);
    }

    private sealed record AzureIdentityState(string Mode = "", string TenantId = "", string ClientId = "",
        string SubscriptionId = "", string ResourceGroup = "", string AccountName = "", string Thumbprint = "",
        string ProtectedPfx = "", string PublicCertificate = "", bool PrivateDownloadAvailable = false,
        DateTimeOffset? LastTokenTestUtc = null);
}

public sealed record AzureIdentityStatus(string Mode, string TenantId, string ClientId, string SubscriptionId,
    string AccountName, string Thumbprint, bool PrivateDownloadAvailable, DateTimeOffset? LastTokenTestUtc);
public sealed record AzureStorageAccountOption(string Name, string ResourceGroup, string BlobEndpoint, string TableEndpoint);
public sealed record AzureStorageDiscoveryResult(bool TokenCreated, bool CanList, IReadOnlyList<AzureStorageAccountOption> Accounts, string Message);
public sealed record AzureStoragePermissionReport(string AccountName, string TenantId, string ClientId, string ObjectId,
    DateTimeOffset ExpiresOn, bool BlobRead, string BlobReadResult, bool BlobDelegation, string BlobDelegationResult,
    bool TableRead, string TableReadResult, bool TableWrite, string TableWriteResult);
