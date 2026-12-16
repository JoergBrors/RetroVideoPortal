using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace RetroVideoPortal.Transcoder;

/// <summary>
/// Lädt ffmpeg und ffprobe als fertigen Build (BtbN/FFmpeg-Builds, GPL-Variante wegen libx264) in das Worker-Verzeichnis.
/// Nur nach ausdrücklichem Aufruf; nichts wird systemweit installiert, nichts am PATH geändert. Die SHA-256-Prüfsumme kommt aus
/// derselben Veröffentlichung und schützt vor beschädigten Downloads, nicht vor einem kompromittierten Anbieter.
/// </summary>
public static class ToolsInstaller
{
    private const string Release = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/";

    public static async Task<int> RunAsync(string? action)
    {
        if (action != "install") { Console.Error.WriteLine("Verwendung: rvp-worker tools install"); return 2; }
        var arm = RuntimeInformation.OSArchitecture == Architecture.Arm64;
        var asset = OperatingSystem.IsWindows() && !arm ? "ffmpeg-master-latest-win64-gpl.zip"
            : OperatingSystem.IsLinux() ? (arm ? "ffmpeg-master-latest-linuxarm64-gpl.tar.xz" : "ffmpeg-master-latest-linux64-gpl.tar.xz")
            : null;
        if (asset is null)
        {
            Console.Error.WriteLine("Für dieses System gibt es keinen automatischen Download (macOS und Windows ARM64: ffmpeg selbst bereitstellen und mit register --ffmpeg/--ffprobe oder FFMPEG_PATH angeben).");
            return 2;
        }
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("rvp-worker");
        Console.WriteLine("Prüfsumme wird geladen …");
        var sums = await http.GetStringAsync(Release + "checksums.sha256");
        var expected = sums.Split('\n').Select(l => l.Split("  ", 2)).FirstOrDefault(p => p.Length == 2 && p[1].Trim() == asset)?[0].Trim().ToLowerInvariant();
        if (expected is not { Length: 64 }) { Console.Error.WriteLine("Keine Prüfsumme für den Build gefunden; Abbruch."); return 1; }

        Directory.CreateDirectory(Tools.ToolsDirectory);
        var archive = Path.Combine(Tools.ToolsDirectory, asset + ".part");
        Console.WriteLine($"Lade {asset} …");
        using (var response = await http.GetAsync(Release + asset, HttpCompletionOption.ResponseHeadersRead))
        {
            response.EnsureSuccessStatusCode();
            await using var target = File.Create(archive);
            await response.Content.CopyToAsync(target);
        }
        string actual;
        await using (var stream = File.OpenRead(archive)) actual = Convert.ToHexString(await SHA256.HashDataAsync(stream)).ToLowerInvariant();
        if (actual != expected) { File.Delete(archive); Console.Error.WriteLine("SHA-256 stimmt nicht überein; die Datei wurde verworfen."); return 1; }
        Console.WriteLine("SHA-256 geprüft.");

        var extension = OperatingSystem.IsWindows() ? ".exe" : "";
        var staging = Path.Combine(Tools.ToolsDirectory, "extract");
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        Directory.CreateDirectory(staging);
        if (asset.EndsWith(".zip", StringComparison.Ordinal)) ZipFile.ExtractToDirectory(archive, staging);
        else
        {
            using var tar = Process.Start(new ProcessStartInfo("tar", ["-xf", archive, "-C", staging]) { UseShellExecute = false })
                ?? throw new InvalidOperationException("tar konnte nicht gestartet werden.");
            await tar.WaitForExitAsync();
            if (tar.ExitCode != 0) { Console.Error.WriteLine("Entpacken fehlgeschlagen (tar mit xz-Unterstützung nötig)."); return 1; }
        }
        foreach (var name in new[] { "ffmpeg", "ffprobe" })
        {
            var found = Directory.EnumerateFiles(staging, name + extension, SearchOption.AllDirectories).FirstOrDefault()
                ?? throw new InvalidOperationException($"{name} fehlt im Archiv.");
            File.Move(found, Path.Combine(Tools.ToolsDirectory, name + extension), overwrite: true);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Path.Combine(Tools.ToolsDirectory, name), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        Directory.Delete(staging, recursive: true);
        File.Delete(archive);
        Console.WriteLine($"Installiert in {Tools.ToolsDirectory}. Der Worker findet die Programme automatisch; prüfen mit: rvp-worker doctor");
        return 0;
    }
}
