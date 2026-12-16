using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace RetroVideoPortal.Transcoder;

/// <summary>Macht "rvp-worker" für den aktuellen Benutzer aufrufbar: Windows über den Benutzer-PATH, sonst über einen Link in ~/.local/bin.</summary>
public static class CommandLine
{
    /// <summary>Hängt das Verzeichnis an bzw. entfernt es; alle anderen Einträge bleiben unverändert.</summary>
    public static string Edit(string path, string directory, bool add)
    {
        var others = path.Split(';').Where(p => !p.TrimEnd('\\').Equals(directory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)).ToList();
        while (others.Count > 0 && others[^1].Length == 0) others.RemoveAt(others.Count - 1);
        if (add) others.Add(directory);
        return string.Join(';', others);
    }

    public static void Add(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            ChangeUserPath(directory, add: true);
            Console.WriteLine("rvp-worker ist in neu geöffneten Konsolenfenstern verfügbar.");
            return;
        }
        var link = LinkPath();
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        if (File.Exists(link) && new FileInfo(link).LinkTarget is null) { Console.WriteLine($"{link} existiert bereits und wird nicht überschrieben."); return; }
        File.Delete(link);
        File.CreateSymbolicLink(link, Path.Combine(directory, "rvp-worker"));
        Console.WriteLine($"Link angelegt: {link}. Falls der Befehl nicht gefunden wird, ~/.local/bin in den PATH aufnehmen.");
    }

    public static void Remove(string directory)
    {
        if (OperatingSystem.IsWindows()) { ChangeUserPath(directory, add: false); return; }
        var link = LinkPath();
        if (new FileInfo(link).LinkTarget == Path.Combine(directory, "rvp-worker")) File.Delete(link);
    }

    private static string LinkPath() => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "rvp-worker");

    // Direkt über die Registry, damit Platzhalter wie %USERPROFILE% in fremden Einträgen erhalten bleiben.
    [SupportedOSPlatform("windows")]
    private static void ChangeUserPath(string directory, bool add)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey("Environment");
        var current = key.GetValue("Path", "", Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
        var kind = key.GetValueNames().Contains("Path", StringComparer.OrdinalIgnoreCase) ? key.GetValueKind("Path") : Microsoft.Win32.RegistryValueKind.ExpandString;
        var next = Edit(current, directory, add);
        if (next == current) return;
        key.SetValue("Path", next, kind);
        // Neue Fenster sollen die Änderung ohne erneute Anmeldung sehen.
        SendMessageTimeout(0xFFFF, 0x001A, 0, "Environment", 2, 3000, out _);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeout(nint window, uint message, nint wParam, string lParam, uint flags, uint timeout, out nint result);
}
