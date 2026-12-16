using System.Diagnostics;

namespace RetroVideoPortal.Transcoder;

/// <summary>Desktop-Benachrichtigungen ohne Zusatzpakete: Linux über notify-send, macOS über osascript; sonst nur das Protokoll.</summary>
public static class Notifications
{
    public static void Show(string title, string message)
    {
        ProcessStartInfo? start = null;
        if (OperatingSystem.IsLinux() && (Environment.GetEnvironmentVariable("DISPLAY") is { Length: > 0 } || Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS") is { Length: > 0 }))
            start = new("notify-send", ["--app-name=rvp-worker", "--", title, message]);
        else if (OperatingSystem.IsMacOS())
            // Texte als Argumente übergeben, nie in das Skript einsetzen.
            start = new("osascript", ["-e", "on run argv", "-e", "display notification (item 2 of argv) with title (item 1 of argv)", "-e", "end run", title, message]);
        if (start is null) return;
        start.UseShellExecute = false;
        start.RedirectStandardError = true;
        try { Process.Start(start)?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { }
    }
}

/// <summary>Verhindert, dass zwei Worker desselben Benutzers gleichzeitig mit derselben Identität laufen.</summary>
public static class InstanceLock
{
    public static FileStream? TryAcquire()
    {
        Directory.CreateDirectory(WorkerConfig.Home);
        try { return new FileStream(Path.Combine(WorkerConfig.Home, "worker.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return null; }
    }
}
