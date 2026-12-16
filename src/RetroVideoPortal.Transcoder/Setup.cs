using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security;
using System.Text;

namespace RetroVideoPortal.Transcoder;

public enum AgentMode { Tray, Background }

/// <summary>Zielorte der Installation im Profil des angemeldeten Benutzers; nichts davon braucht erhöhte Rechte.</summary>
public sealed record InstallPaths(string BinDirectory, string AutostartFile)
{
    public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static InstallPaths For(AgentMode mode)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
            return new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "rvp-worker", "bin"), "");
        if (OperatingSystem.IsMacOS())
            return new(Path.Combine(home, "Library", "Application Support", "rvp-worker", "bin"), Path.Combine(home, "Library", "LaunchAgents", Autostart.MacLabel + ".plist"));
        var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } c ? c : Path.Combine(home, ".config");
        var data = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } d ? d : Path.Combine(home, ".local", "share");
        return new(Path.Combine(data, "rvp-worker", "bin"), mode == AgentMode.Tray
            ? Path.Combine(config, "autostart", "rvp-worker-tray.desktop") : Path.Combine(config, "systemd", "user", "rvp-worker.service"));
    }
}

/// <summary>Inhalte der Autostart-Einträge; als reine Funktionen prüfbar. Pfade werden je Format maskiert.</summary>
public static class Autostart
{
    public const string MacLabel = "net.retrovideoportal.worker";

    public static string[] Arguments(AgentMode mode) => mode == AgentMode.Tray ? [] : ["run", "--notify"];

    public static string WindowsCommand(string program, AgentMode mode) => string.Join(' ', Arguments(mode).Prepend($"\"{program}\""));

    public static string LaunchAgent(string program, AgentMode mode)
    {
        var arguments = string.Concat(Arguments(mode).Prepend(program).Select(a => $"<string>{SecurityElement.Escape(a)}</string>"));
        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0"><dict>
              <key>Label</key><string>{MacLabel}</string>
              <key>ProgramArguments</key><array>{arguments}</array>
              <key>RunAtLoad</key><true/>
              <key>ProcessType</key><string>{(mode == AgentMode.Tray ? "Interactive" : "Background")}</string>
            </dict></plist>
            """;
    }

    private static string Quote(string program) => "\"" + program.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("%", "%%") + "\"";

    public static string DesktopEntry(string program) => $"[Desktop Entry]\nType=Application\nName=rvp-worker\nExec={Quote(program)}\nTerminal=false\n";

    public static string SystemdUnit(string program) =>
        $"[Unit]\nDescription=retroVideoPortal Transcoder-Worker\nAfter=network-online.target\n\n[Service]\nExecStart={Quote(program)} run --notify\nRestart=on-failure\nRestartSec=10\nNoNewPrivileges=true\n\n[Install]\nWantedBy=default.target\n";
}

/// <summary>Geführte Einrichtung: "rvp-worker setup". Fragt alles ab und ändert nur Dateien und Autostart des aktuellen Benutzers.</summary>
public static class Setup
{
    public static async Task<int> RunAsync(Dictionary<string, string> options, string configPath, Func<Dictionary<string, string>, string, Task<int>> register)
    {
        if (Environment.IsPrivilegedProcess)
        {
            Console.Error.WriteLine("Bitte ohne Administrator- bzw. root-Rechte starten: Der Worker gehört in den Benutzerkontext.");
            return 1;
        }
        if (Console.IsInputRedirected) { Console.Error.WriteLine("Die Einrichtung braucht eine interaktive Eingabe."); return 2; }
        if (options.ContainsKey("remove")) return Remove();

        Console.WriteLine($"retroVideoPortal Worker – Einrichtung für den Benutzer {Environment.UserName}\n");
        var existing = WorkerConfig.Read(configPath);
        if (existing is null || !Ask($"Bereits registriert bei {existing.PortalUrl}. Registrierung beibehalten?", true))
        {
            var values = new Dictionary<string, string>(options, StringComparer.OrdinalIgnoreCase);
            if (!values.ContainsKey("portal")) values["portal"] = Prompt("Adresse des Portals (https://…)");
            if (!values.ContainsKey("worker-id")) values["worker-id"] = Prompt("Worker-ID (Adminseite → Worker)");
            if (!values.ContainsKey("code")) values["code"] = Secret("Einmaliger Registrierungscode");
            if (Uri.TryCreate(values["portal"], UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)
            {
                if (!Ask("Das Portal läuft unverschlüsselt auf diesem Rechner. Für diesen Test zulassen?", false)) return 1;
                values["allow-insecure-localhost"] = "true";
            }
            var result = await register(values, configPath);
            if (result != 0) return result;
        }

        if (!File.Exists(Tools.Ffmpeg) && !OnPath(Tools.Ffmpeg))
        {
            if (Ask("ffmpeg fehlt. Jetzt in das Worker-Verzeichnis laden (ca. 150 MB, Prüfsumme wird geprüft)?", true))
                await ToolsInstaller.RunAsync("install");
            else Console.WriteLine("Später: rvp-worker tools install");
        }

        var mode = Ask(OperatingSystem.IsMacOS() ? "Als Programm in der Menüleiste betreiben?" : "Als Symbol im Infobereich (Tray) betreiben?", true)
            ? AgentMode.Tray : AgentMode.Background;
        var paths = InstallPaths.For(mode);
        StopRunning();
        var program = Install(mode, paths.BinDirectory);
        if (program is null) return 1;

        if (Ask("Den Befehl rvp-worker in der Kommandozeile dieses Benutzers verfügbar machen?", true))
            CommandLine.Add(paths.BinDirectory);

        var autostart = Ask("Bei jeder Anmeldung automatisch starten?", true);
        Unregister();   // höchstens ein Autostart-Eintrag
        if (autostart) Register(mode, program);
        Console.WriteLine(autostart ? "Autostart für diesen Benutzer eingerichtet." : "Kein Autostart.");

        if (Ask("Jetzt starten?", true)) Start(mode, program, autostart);
        Console.WriteLine($"\nFertig. Programm: {program}\nEntfernen: rvp-worker setup --remove");
        return 0;
    }

    public static bool IsWorkerProcess(string name) => name.StartsWith("rvp-worker", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Beendet laufende Worker und Trays dieses Benutzers samt ihrer ffmpeg-Prozesse, damit die Dateien ersetzt werden können.
    /// Fremde Prozesse kann ein Programm ohne erhöhte Rechte nicht beenden; ein abgebrochener Auftrag wird vom Portal neu vergeben.
    /// </summary>
    private static void StopRunning()
    {
        var session = Process.GetCurrentProcess().SessionId;
        foreach (var process in Process.GetProcesses())
            using (process)
                try
                {
                    if (process.Id == Environment.ProcessId || !IsWorkerProcess(process.ProcessName) || (OperatingSystem.IsWindows() && process.SessionId != session)) continue;
                    var name = process.ProcessName;
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(10_000);
                    Console.WriteLine($"Laufenden Prozess beendet: {name}");
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException or AggregateException) { }
    }

    private static string? Install(AgentMode mode, string directory)
    {
        var suffix = OperatingSystem.IsWindows() ? ".exe" : "";
        var running = Environment.ProcessPath!;
        if (Path.GetFileNameWithoutExtension(running).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        { Console.Error.WriteLine("Die Einrichtung braucht die eigenständige Programmdatei, nicht 'dotnet run'."); return null; }
        Directory.CreateDirectory(directory);
        // Die Kommandozeile wird immer mit installiert (doctor, status, tools).
        var cli = Path.Combine(directory, "rvp-worker" + suffix);
        Copy(running, cli);
        var target = Path.Combine(directory, "rvp-worker-tray" + suffix);
        // Paket: das Tray ist in dieser Datei enthalten. Ohne Einbettung (eigener Build) wird es daneben gesucht.
        using (var embedded = typeof(Setup).Assembly.GetManifestResourceStream("rvp-worker-tray"))
            if (embedded is not null)
            {
                try
                {
                    using var file = File.Create(target);
                    embedded.CopyTo(file);
                }
                catch (IOException) { throw new IOException($"{target} ist in Benutzung. Das Tray beenden und erneut versuchen."); }
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                return Launcher(mode, target, cli);
            }
        var tray = FindTray(Path.GetDirectoryName(running)!, suffix);
        if (tray is null && mode == AgentMode.Background) return cli;
        while (tray is null)
        {
            var path = Prompt("Tray-Datei nicht gefunden. Im Portal „Tray/Menüleiste“ herunterladen und Pfad angeben (leer = abbrechen)").Trim('"');
            if (path.Length == 0) return null;
            if (File.Exists(path)) tray = path; else Console.WriteLine("Datei nicht gefunden.");
        }
        Copy(tray, target);
        return Launcher(mode, target, cli);
    }

    // Windows: auch der Hintergrundbetrieb startet über das Tray-Programm ("run"), weil es kein Konsolenfenster öffnet.
    private static string Launcher(AgentMode mode, string tray, string cli) => mode == AgentMode.Tray || OperatingSystem.IsWindows() ? tray : cli;

    /// <summary>Sucht neben dem laufenden Programm, auch unter dem Downloadnamen (rvp-worker-tray-win-x64.exe, "… (1).exe").</summary>
    public static string? FindTray(string directory, string suffix) =>
        Directory.EnumerateFiles(directory, "rvp-worker-tray*" + suffix)
            .Where(f => suffix.Length > 0 || Path.GetExtension(f).Length == 0)
            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();

    private static void Copy(string source, string target)
    {
        if (Path.GetFullPath(source) == Path.GetFullPath(target)) return;
        try { File.Copy(source, target, overwrite: true); }
        catch (IOException) { throw new IOException($"{target} ist in Benutzung. Laufenden Worker bzw. das Tray beenden und erneut versuchen."); }
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static void Register(AgentMode mode, string program)
    {
        if (OperatingSystem.IsWindows()) { SetRunKey(Autostart.WindowsCommand(program, mode)); return; }
        var file = InstallPaths.For(mode).AutostartFile;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, OperatingSystem.IsMacOS() ? Autostart.LaunchAgent(program, mode)
            : mode == AgentMode.Tray ? Autostart.DesktopEntry(program) : Autostart.SystemdUnit(program), new UTF8Encoding(false));
        if (OperatingSystem.IsLinux() && mode == AgentMode.Background) { Command("systemctl", "--user", "daemon-reload"); Command("systemctl", "--user", "enable", "rvp-worker.service"); }
    }

    private static void Unregister()
    {
        if (OperatingSystem.IsWindows()) { SetRunKey(null); return; }
        if (OperatingSystem.IsLinux() && File.Exists(InstallPaths.For(AgentMode.Background).AutostartFile)) Command("systemctl", "--user", "disable", "--now", "rvp-worker.service");
        foreach (var mode in new[] { AgentMode.Tray, AgentMode.Background }) File.Delete(InstallPaths.For(mode).AutostartFile);
    }

    [SupportedOSPlatform("windows")]
    private static void SetRunKey(string? command)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(InstallPaths.RunKey);
        if (command is null) key.DeleteValue("rvp-worker", throwOnMissingValue: false);
        else key.SetValue("rvp-worker", command);
    }

    private static void Start(AgentMode mode, string program, bool autostart)
    {
        if (OperatingSystem.IsLinux() && mode == AgentMode.Background && autostart) { Command("systemctl", "--user", "start", "rvp-worker.service"); return; }
        var start = new ProcessStartInfo(program) { UseShellExecute = OperatingSystem.IsWindows() };
        foreach (var argument in Autostart.Arguments(mode)) start.ArgumentList.Add(argument);
        Process.Start(start)?.Dispose();
        Console.WriteLine("Gestartet.");
    }

    private static int Remove()
    {
        if (!Ask("Autostart und installierte Programme dieses Benutzers entfernen?", false)) return 0;
        StopRunning();
        Unregister();
        CommandLine.Remove(InstallPaths.For(AgentMode.Tray).BinDirectory);
        var directory = InstallPaths.For(AgentMode.Tray).BinDirectory;
        foreach (var file in Directory.Exists(directory) ? Directory.GetFiles(directory, "rvp-worker*") : [])
            try { File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine($"Noch in Benutzung, bitte beenden und von Hand löschen: {file}"); }
        Console.WriteLine("Entfernt. Registrierung und Schlüssel bleiben; zum Abmelden: rvp-worker unregister");
        return 0;
    }

    private static void Command(string program, params string[] arguments)
    {
        try { using var process = Process.Start(new ProcessStartInfo(program, arguments) { UseShellExecute = false }); process?.WaitForExit(15_000); }
        catch (System.ComponentModel.Win32Exception) { Console.WriteLine($"{program} ist nicht verfügbar; Autostart bitte prüfen."); }
    }

    private static bool OnPath(string program) => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
        .Any(d => d.Length > 0 && File.Exists(Path.Combine(d, OperatingSystem.IsWindows() ? program + ".exe" : program)));

    public static bool ParseAnswer(string? answer, bool fallback) => answer?.Trim().ToLowerInvariant() switch
    {
        "j" or "ja" or "y" or "yes" => true,
        "n" or "nein" or "no" => false,
        _ => fallback
    };

    private static bool Ask(string question, bool fallback)
    {
        Console.Write($"{question} [{(fallback ? "J/n" : "j/N")}] ");
        return ParseAnswer(Console.ReadLine(), fallback);
    }

    private static string Prompt(string question)
    {
        Console.Write($"{question}: ");
        return Console.ReadLine()?.Trim() ?? "";
    }

    private static string Secret(string question)
    {
        Console.Write($"{question} (Eingabe bleibt unsichtbar): ");
        var value = new StringBuilder();
        for (var key = Console.ReadKey(true); key.Key != ConsoleKey.Enter; key = Console.ReadKey(true))
            if (key.Key == ConsoleKey.Backspace) { if (value.Length > 0) value.Length--; }
            else if (!char.IsControl(key.KeyChar)) value.Append(key.KeyChar);
        Console.WriteLine();
        return value.ToString().Trim();
    }
}
