using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;

namespace RetroVideoPortal.Web;

/// <summary>
/// In der Oberfläche gepflegte Modelle, Ziele und Schlüssel. Sie haben Vorrang vor der Umgebung; ein leeres Feld fällt auf
/// sie zurück. Schlüssel liegen verschlüsselt (Data Protection) auf dem Datenvolume und werden nie wieder ausgegeben.
/// </summary>
public sealed partial class AiProviderConfiguration
{
    public static readonly IReadOnlyDictionary<string, string[]> Fields = new Dictionary<string, string[]>
    {
        ["gemini"] = ["Model"],
        ["openai"] = ["Model"],
        ["xai"] = ["Model"],
        ["azure"] = ["Endpoint", "Deployment", "Model", "UseEntra", "DeploymentType", "DataZone"]
    };
    private static readonly Dictionary<string, string> Section = new() { ["gemini"] = "Gemini", ["openai"] = "OpenAI", ["xai"] = "Xai", ["azure"] = "Azure" };

    private readonly string _file;
    private readonly IDataProtector _protector;
    private readonly Overlay _overlay = new();
    private readonly object _gate = new();
    private Dictionary<string, string> _stored = [];

    public AiProviderConfiguration(IConfiguration environment, string file, IDataProtectionProvider protection)
    {
        _file = file;
        _protector = protection.CreateProtector("RetroVideoPortal.AiProviderKeys.v1");
        Configuration = new ConfigurationBuilder().AddConfiguration(environment).Add(_overlay).Build();
        if (File.Exists(file))
            // Unlesbar: nur die Umgebung gilt.
            try { _stored = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file)) ?? []; }
            catch (JsonException) { }
        Apply();
    }

    /// <summary>Wirksame Konfiguration für die Anbieter; Änderungen gelten ohne Neustart.</summary>
    public IConfiguration Configuration { get; }

    private static string Key(string provider, string field) => $"AiProviders:{Section[provider]}:{field}";

    /// <summary>Gespeicherter Wert aus der Oberfläche; Schlüssel werden hierüber nie herausgegeben.</summary>
    public string Stored(string provider, string field) => field == "ApiKey" ? "" : _stored.GetValueOrDefault(Key(provider, field), "");

    public string Effective(string provider, string field) => field == "ApiKey" ? "" : Configuration[Key(provider, field)] ?? "";

    public string KeySource(string provider) =>
        _stored.ContainsKey(Key(provider, "ApiKey")) && !string.IsNullOrEmpty(Configuration[Key(provider, "ApiKey")]) ? "in der Oberfläche gespeichert"
        : !string.IsNullOrWhiteSpace(Configuration[Key(provider, "ApiKey")]) || provider == "openai" && !string.IsNullOrWhiteSpace(Configuration["AiDescription:ApiKey"]) ? "aus der Umgebung"
        : "keiner";

    public void Save(string provider, IReadOnlyDictionary<string, string?> values, string? apiKey, bool removeKey)
    {
        if (!Fields.TryGetValue(provider, out var fields)) throw new InvalidDataException("Unbekannter Anbieter.");
        lock (_gate)
        {
            var next = new Dictionary<string, string>(_stored);
            var endpointChanged = false;
            foreach (var field in fields)
            {
                var value = values.GetValueOrDefault(field)?.Trim() ?? "";
                if (value.Length > 0 && !Valid(field, value)) throw new InvalidDataException($"Ungültiger Wert für {field}.");
                if (field == "Endpoint") endpointChanged = value != _stored.GetValueOrDefault(Key(provider, field), "");
                if (value.Length == 0) next.Remove(Key(provider, field)); else next[Key(provider, field)] = value;
            }
            apiKey = apiKey?.Trim() ?? "";
            if (apiKey.Length > 0)
            {
                if (apiKey.Length > 500 || apiKey.Any(c => c is <= ' ' or > '~')) throw new InvalidDataException("Ungültiger Schlüssel.");
                next[Key(provider, "ApiKey")] = _protector.Protect(apiKey);
            }
            // Ein gespeicherter Schlüssel geht nie ungefragt an ein neues Ziel.
            else if (removeKey || endpointChanged) next.Remove(Key(provider, "ApiKey"));

            File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(next));
            File.Move(_file + ".tmp", _file, overwrite: true);
            _stored = next;
            Apply();
        }
    }

    private static bool Valid(string field, string value) => field switch
    {
        "Endpoint" => Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.UserInfo.Length == 0 &&
            new[] { ".openai.azure.com", ".services.ai.azure.com", ".cognitiveservices.azure.com" }.Any(s => uri.Host.EndsWith(s, StringComparison.OrdinalIgnoreCase)),
        "UseEntra" => value is "true" or "false",
        "DeploymentType" => value is "GlobalBatch" or "DataZoneBatch",
        "DataZone" => value is "EU" or "US",
        _ => Name().IsMatch(value)
    };

    private void Apply()
    {
        var data = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in _stored)
        {
            if (!key.EndsWith(":ApiKey", StringComparison.Ordinal)) { data[key] = value; continue; }
            try { data[key] = _protector.Unprotect(value); }
            catch (CryptographicException) { }
        }
        _overlay.Replace(data);
    }

    private sealed class Overlay : ConfigurationProvider, IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => this;
        public void Replace(Dictionary<string, string?> data) { Data = data; OnReload(); }
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._:-]{0,99}$")]
    private static partial Regex Name();
}
