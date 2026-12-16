using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RetroVideoPortal.Transcoder;

public sealed record WorkerIdentity(string WorkerId, string Secret);

public interface IIdentityStore
{
    WorkerIdentity? Load();
    void Save(WorkerIdentity identity);
    void Delete();
}

/// <summary>Docker-Worker: Datei in einem eigenen, nur diesem Container zugänglichen Volume (Modus 0600).</summary>
public sealed class FileIdentityStore(string directory) : IIdentityStore
{
    private string Path => System.IO.Path.Combine(directory, "worker.json");
    public WorkerIdentity? Load() => File.Exists(Path) ? JsonSerializer.Deserialize<WorkerIdentity>(File.ReadAllText(Path)) : null;

    public void Save(WorkerIdentity identity)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path, JsonSerializer.Serialize(identity));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    public void Delete() => File.Delete(Path);
}

/// <summary>Ablage eines Geheimnisses im Schlüsselspeicher des Betriebssystems.</summary>
public interface ISecretStore
{
    string Name { get; }
    string? Get(string key);
    void Set(string key, string value);
    void Delete(string key);
}

public static class SecretStores
{
    /// <summary>Windows: DPAPI (an den Benutzer gebunden). macOS: Schlüsselbund. Linux: libsecret, sonst Datei mit Modus 0600.</summary>
    public static ISecretStore Create(string home)
    {
        if (OperatingSystem.IsWindows()) return new DpapiSecretStore(home);
        if (OperatingSystem.IsMacOS()) return new KeychainSecretStore();
        return LibSecretStore.Available() ? new LibSecretStore() : new ProtectedFileSecretStore(home);
    }
}

/// <summary>Verschlüsselt mit DPAPI für den aktuellen Windows-Benutzer; die Datei ist ohne dessen Anmeldung wertlos.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class DpapiSecretStore(string home) : ISecretStore
{
    public string Name => "Windows DPAPI";
    private string PathFor(string key) => Path.Combine(home, $"secret-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16]}.bin");

    public string? Get(string key)
    {
        if (!File.Exists(PathFor(key))) return null;
        return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(PathFor(key)), null, DataProtectionScope.CurrentUser));
    }

    public void Set(string key, string value)
    {
        Directory.CreateDirectory(home);
        File.WriteAllBytes(PathFor(key), ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser));
    }

    public void Delete(string key) => File.Delete(PathFor(key));
}

/// <summary>Schlüsselbund über das Systemwerkzeug <c>security</c>. Der Wert geht über stdin, nie als Argument (sonst in der Prozessliste sichtbar).</summary>
public sealed class KeychainSecretStore : ISecretStore
{
    public string Name => "macOS-Schlüsselbund";
    private const string Service = "rvp-worker";

    public string? Get(string key)
    {
        var (code, output) = Run(["find-generic-password", "-a", key, "-s", Service, "-w"], null);
        return code == 0 ? output.TrimEnd('\n') : null;
    }

    public void Set(string key, string value)
    {
        // Interaktiver Modus von "security": Befehl und Wert kommen über stdin.
        var (code, _) = Run(["-i"], $"add-generic-password -U -a \"{key}\" -s {Service} -w \"{value}\"\n");
        if (code != 0) throw new InvalidOperationException("Der Schlüsselbund hat das Geheimnis nicht angenommen.");
    }

    public void Delete(string key) => Run(["delete-generic-password", "-a", key, "-s", Service], null);

    private static (int, string) Run(string[] args, string? stdin)
    {
        var info = new ProcessStartInfo("security") { RedirectStandardOutput = true, RedirectStandardInput = stdin is not null, RedirectStandardError = true };
        foreach (var a in args) info.ArgumentList.Add(a);
        using var process = Process.Start(info)!;
        if (stdin is not null) { process.StandardInput.Write(stdin); process.StandardInput.Close(); }
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }
}

/// <summary>Linux mit Secret Service (<c>secret-tool</c>); Wert über stdin.</summary>
public sealed class LibSecretStore : ISecretStore
{
    public string Name => "libsecret (Secret Service)";
    public static bool Available()
    {
        try { using var p = Process.Start(new ProcessStartInfo("secret-tool", "--version") { RedirectStandardOutput = true, RedirectStandardError = true })!; p.WaitForExit(3000); return p.ExitCode == 0; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    public string? Get(string key) => Run(["lookup", "service", "rvp-worker", "account", key], null) is (0, var output) && output.Length > 0 ? output : null;
    public void Set(string key, string value) { if (Run(["store", "--label=rvp-worker", "service", "rvp-worker", "account", key], value).Item1 != 0) throw new InvalidOperationException("Secret Service nicht erreichbar."); }
    public void Delete(string key) => Run(["clear", "service", "rvp-worker", "account", key], null);

    private static (int, string) Run(string[] args, string? stdin)
    {
        var info = new ProcessStartInfo("secret-tool") { RedirectStandardOutput = true, RedirectStandardInput = stdin is not null, RedirectStandardError = true };
        foreach (var a in args) info.ArgumentList.Add(a);
        using var process = Process.Start(info)!;
        if (stdin is not null) { process.StandardInput.Write(stdin); process.StandardInput.Close(); }
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }
}

/// <summary>Rückfall ohne Schlüsselspeicher (z. B. Server ohne Desktop): Datei, nur für den Besitzer lesbar.</summary>
public sealed class ProtectedFileSecretStore(string home) : ISecretStore
{
    public string Name => "Datei (Modus 0600)";
    private string PathFor(string key) => Path.Combine(home, $"secret-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16]}.txt");
    public string? Get(string key) => File.Exists(PathFor(key)) ? File.ReadAllText(PathFor(key)) : null;

    public void Set(string key, string value)
    {
        Directory.CreateDirectory(home);
        File.WriteAllText(PathFor(key), value);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(PathFor(key), UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    public void Delete(string key) => File.Delete(PathFor(key));
}

/// <summary>Kennung in der Konfigurationsdatei, Schlüssel im Schlüsselspeicher: so liegt kein Klartext-Geheimnis in einer Datei.</summary>
public sealed class ExternalIdentityStore(string configPath, ISecretStore secrets) : IIdentityStore
{
    public WorkerIdentity? Load()
    {
        var config = WorkerConfig.Read(configPath);
        return config is null || secrets.Get(config.WorkerId) is not { } secret ? null : new(config.WorkerId, secret);
    }

    public void Save(WorkerIdentity identity) => secrets.Set(identity.WorkerId, identity.Secret);
    public void Delete() { if (WorkerConfig.Read(configPath) is { } config) secrets.Delete(config.WorkerId); }
}

/// <summary>Nicht geheime Einstellungen eines externen Workers (worker.json im Heimatverzeichnis).</summary>
public sealed record WorkerConfig(string PortalUrl, string WorkerId, string Name, string? FfmpegPath = null, string? FfprobePath = null, string? WorkDirectory = null)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string Home => Environment.GetEnvironmentVariable("RVP_WORKER_HOME") is { Length: > 0 } custom ? custom
        : OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "rvp-worker")
        : OperatingSystem.IsMacOS() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Personal), "Library", "Application Support", "rvp-worker")
        : Path.Combine(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg ? xdg : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Personal), ".config"), "rvp-worker");

    public static string DefaultPath => Path.Combine(Home, "worker.json");
    public static WorkerConfig? Read(string path) => File.Exists(path) ? JsonSerializer.Deserialize<WorkerConfig>(File.ReadAllText(path)) : null;
    public void Write(string path) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, JsonSerializer.Serialize(this, Json)); }
}

public static class Tools
{
    // Reihenfolge: Umgebungsvariable, dann ein mit "rvp-worker tools install" abgelegtes Programm im Worker-Verzeichnis, dann der Suchpfad.
    public static string Ffmpeg { get; set; } = Resolve("FFMPEG_PATH", "ffmpeg");
    public static string Ffprobe { get; set; } = Resolve("FFPROBE_PATH", "ffprobe");
    public static string ToolsDirectory => Path.Combine(WorkerConfig.Home, "tools");

    private static string Resolve(string variable, string name)
    {
        if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } fromEnvironment) return fromEnvironment;
        var local = Path.Combine(ToolsDirectory, OperatingSystem.IsWindows() ? name + ".exe" : name);
        return File.Exists(local) ? local : name;
    }
}
