using System.Reflection;
using System.Security.Cryptography;

namespace RetroVideoPortal.Transcoder;

/// <summary>Version samt Commit und die Prüfsumme des installierten Pakets, damit sie sich mit der Downloadliste im Portal vergleichen lässt.</summary>
public static class BuildInfo
{
    public static string Version { get; } = Short(typeof(BuildInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0");

    private static readonly Lazy<string> Hash = new(() =>
    {
        var running = Environment.ProcessPath;
        if (running is null) return "";
        // Im Container läuft "dotnet rvp-worker.dll": dann ist die DLL die maßgebliche Datei.
        if (Path.GetFileNameWithoutExtension(running).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            running = Path.Combine(AppContext.BaseDirectory, "rvp-worker.dll");
        // Das Tray ist im Paket enthalten; maßgeblich ist die daneben installierte Paketdatei.
        var package = Path.Combine(Path.GetDirectoryName(running)!, OperatingSystem.IsWindows() ? "rvp-worker.exe" : "rvp-worker");
        try
        {
            using var stream = File.OpenRead(File.Exists(package) ? package : running);
            return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    });

    public static string Sha256 => Hash.Value;

    /// <summary>Form für die Meldung an das Portal: "1.1.0+abc1234 sha256:…".</summary>
    public static string Report => Sha256.Length > 0 ? $"{Version} sha256:{Sha256}" : Version;

    public static string Short(string informational)
    {
        var plus = informational.IndexOf('+');
        return plus < 0 || informational.Length <= plus + 8 ? informational : informational[..(plus + 8)];
    }
}
