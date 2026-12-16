using Microsoft.Extensions.Configuration;

namespace RetroVideoPortal.Infrastructure.Storage;

/// <summary>
/// Der gewählte Speichermodus gilt für alle davon abhängigen Werte. Werte, die die Admin-Datei noch
/// aus dem jeweils anderen Modus enthält, werden beim Start überstimmt.
/// </summary>
public static class StorageModeConfiguration
{
    /// <param name="effective">Gesamte Konfiguration einschließlich Admin-Datei.</param>
    /// <param name="environmentPublicEndpoint">Öffentlicher Endpunkt ohne Admin-Datei (Umgebung, appsettings).</param>
    public static Dictionary<string, string?> Overrides(IConfiguration effective, string? environmentPublicEndpoint)
    {
        var values = new Dictionary<string, string?>();
        var endpoint = effective["Storage:PublicBlobEndpoint"];
        if (string.Equals(effective["Storage:AuthMode"], "Entra", StringComparison.OrdinalIgnoreCase))
        {
            if (effective["Storage:BlobEndpoint"] is { Length: > 0 } blob) values["Storage:PublicBlobEndpoint"] = blob;
            values["Storage:Sas:RequireHttps"] = "true";
            return values;
        }
        var connection = effective["Storage:ConnectionString"] ?? "UseDevelopmentStorage=true";
        if (connection.Contains("UseDevelopmentStorage=true", StringComparison.OrdinalIgnoreCase) &&
            IsAzureBlobHost(endpoint) && !IsAzureBlobHost(environmentPublicEndpoint))
            values["Storage:PublicBlobEndpoint"] = endpoint = environmentPublicEndpoint;
        // Azurite spricht HTTP; eine aus dem Azure-Betrieb gespeicherte HTTPS-Pflicht würde jede SAS unbrauchbar machen.
        if (endpoint is null || endpoint.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            values["Storage:Sas:RequireHttps"] = "false";
        return values;
    }

    private static bool IsAzureBlobHost(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Host.Contains(".blob.core.", StringComparison.OrdinalIgnoreCase);
}
