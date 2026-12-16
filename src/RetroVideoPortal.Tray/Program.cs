using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using RetroVideoPortal.Transcoder;

namespace RetroVideoPortal.Tray;

/// <summary>
/// Tray- bzw. Menüleistenprogramm des Workers. Läuft als normaler Benutzerprozess und führt den Worker selbst aus. Läuft schon ein Worker
/// dieses Benutzers (Dienst), zeigt es nur dessen Status. Ohne grafische Oberfläche (Linux-Server) arbeitet es wie "rvp-worker run --notify".
/// </summary>
internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Mit Befehl (z. B. "run") ohne Symbol und ohne Konsolenfenster arbeiten.
        if (args.Length > 0) return Cli.RunAsync(args).GetAwaiter().GetResult();
        if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("DISPLAY") is not { Length: > 0 }
            && Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") is not { Length: > 0 })
            return Cli.RunAsync(["run", "--notify"]).GetAwaiter().GetResult();
        return AppBuilder.Configure<TrayApp>().UsePlatformDetect()
            .With(new MacOSPlatformOptions { ShowInDock = false })
            .StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }
}

internal sealed class TrayApp : Application
{
    private const int JobLines = 4;
    private readonly WorkerActivity _activity = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly NativeMenuItem _headline = Info(), _totals = Info(), _last = Info(), _machine = Info(), _sha = Info();
    private readonly NativeMenuItem _statistics = new("Statistik") { Menu = new NativeMenu() };
    private readonly NativeMenuItem[] _lines = [.. Enumerable.Range(0, 14).Select(_ => Info())];
    private readonly NativeMenuItem[] _jobs = [.. Enumerable.Range(0, JobLines).Select(_ => Info())];
    private readonly NativeMenuItem _pause = new("Anhalten (keine neuen Aufträge)");
    private readonly Dictionary<uint, WindowIcon> _icons = [];
    private FileStream? _instance;
    private Task _worker = Task.CompletedTask;
    private TrayIcon? _tray;
    private string _portal = "";

    private static NativeMenuItem Info() => new(" ") { IsEnabled = false };

    // Ohne Design zeichnet Avalonia unter Windows kein Kontextmenü am Tray-Symbol.
    public override void Initialize() => Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        var menu = new NativeMenu();
        menu.Items.Add(_headline);
        foreach (var job in _jobs) menu.Items.Add(job);
        menu.Items.Add(_totals);
        menu.Items.Add(_last);
        foreach (var line in _lines) _statistics.Menu!.Items.Add(line);
        menu.Items.Add(_statistics);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(_machine);
        menu.Items.Add(_sha);
        menu.Items.Add(Action("SHA-256 kopieren", () => _ = CopyHashAsync()));
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(_pause);
        menu.Items.Add(Action("Portal öffnen", () => Open(_portal)));
        menu.Items.Add(Action("Worker-Ordner öffnen", () => Open(WorkerConfig.Home)));
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(Action("Beenden", () => _ = QuitAsync()));

        _tray = new TrayIcon { Menu = menu, Icon = Icon(0xFF808080), ToolTipText = "rvp-worker", IsVisible = true };
        TrayIcon.SetIcons(this, [_tray]);
        _activity.Notify += Notifications.Show;
        _pause.Click += (_, _) => _activity.Paused = !_activity.Paused;
        Start();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) => Refresh();
        timer.Start();
        Refresh();
        base.OnFrameworkInitializationCompleted();
    }

    private string? _startProblem;

    private void Start()
    {
        _instance = InstanceLock.TryAcquire();
        var configPath = Path.Combine(WorkerConfig.Home, "worker.json");
        if (WorkerConfig.Read(configPath) is not { } config) { _startProblem = "Nicht registriert: zuerst 'rvp-worker register' ausführen."; return; }
        _portal = config.PortalUrl;
        if (_instance is null) return;   // nur anzeigen
        _worker = Task.Run(async () =>
        {
            // Die Ausführung samt Statusdatei liegt in der Worker-Bibliothek; Anhalten steuert dieses Menü.
            try { await WorkerRunner.RunAsync(config, _activity, _stop.Token); }
            catch (OperationCanceledException) { }
            catch (Exception e) { _startProblem = $"Worker beendet: {e.GetType().Name}"; }
        });
    }

    private void Refresh()
    {
        var monitoring = _instance is null;
        var state = monitoring ? WorkerActivity.Read(WorkerActivity.StatusPath) : _activity.Snapshot();
        var fresh = state is not null && state.UpdatedUtc > DateTimeOffset.UtcNow.AddSeconds(-10);
        _headline.Header = _startProblem ?? (!fresh ? "Kein laufender Worker gefunden" : (monitoring ? "Dienst: " : "") + state!.Headline);
        for (var i = 0; i < JobLines; i++)
        {
            var job = fresh && i < state!.Jobs.Count ? state.Jobs[i] : null;
            _jobs[i].IsVisible = job is not null;
            if (job is not null) _jobs[i].Header = WorkerSnapshot.Describe(job) + (job.Detail.Length > 0 ? $" — {job.Detail}" : "");
        }
        _totals.Header = fresh ? $"Fertig: {state!.Completed} · Fehlgeschlagen: {state.Failed} · Encoder: {state.Encoders}" : " ";
        _last.IsVisible = fresh && state!.LastEvent.Length > 0;
        if (_last.IsVisible) _last.Header = $"Zuletzt: {state!.LastEvent}";
        _machine.Header = $"Version {BuildInfo.Version} · Speicher {Process.GetCurrentProcess().WorkingSet64 / 1048576} MB";
        _sha.Header = BuildInfo.Sha256.Length > 0 ? $"SHA-256 {BuildInfo.Sha256[..16]}…" : "SHA-256 nicht verfügbar";
        var lines = fresh ? state!.Statistics(DateTimeOffset.UtcNow).Concat(state.Recent).ToList() : [];
        for (var i = 0; i < _lines.Length; i++)
        {
            _lines[i].IsVisible = i < lines.Count;
            if (i < lines.Count) _lines[i].Header = lines[i];
        }
        _pause.IsEnabled = !monitoring && _startProblem is null;
        _pause.Header = _activity.Paused ? "Fortsetzen" : "Anhalten (keine neuen Aufträge)";

        var color = _startProblem is not null || !fresh || !state!.Connected || state.Problem.Length > 0 ? 0xFFC0392B
            : state.Jobs.Count > 0 ? 0xFF2E6BD6 : state.Paused ? 0xFFE0A100 : 0xFF2E9D4E;
        _tray!.Icon = Icon(color);
        var tip = _headline.Header + (fresh && state!.Jobs.Count > 0 ? $" ({state.Jobs[0].Percent} %)" : "");
        _tray.ToolTipText = tip.Length > 120 ? tip[..120] : tip;
    }

    // Einfaches Symbol zur Laufzeit: farbiger Kreis mit weißem Wiedergabedreieck. Farbe: grün bereit, blau arbeitet, gelb angehalten, rot Problem.
    private WindowIcon Icon(uint argb)
    {
        if (_icons.TryGetValue(argb, out var cached)) return cached;
        const int size = 32;
        var pixels = new int[size * size];
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                var (dx, dy) = (x - 15.5, y - 15.5);
                if (dx * dx + dy * dy > 15 * 15) continue;
                var triangle = x is >= 12 and <= 23 && Math.Abs(dy) <= (23 - x) * 0.65;
                pixels[y * size + x] = triangle ? -1 : unchecked((int)argb);
            }
        using var bitmap = new WriteableBitmap(new PixelSize(size, size), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        using (var buffer = bitmap.Lock())
            for (var y = 0; y < size; y++)
                System.Runtime.InteropServices.Marshal.Copy(pixels, y * size, buffer.Address + y * buffer.RowBytes, size);
        using var png = new MemoryStream();
        bitmap.Save(png);
        png.Position = 0;
        return _icons[argb] = new WindowIcon(png);
    }

    // Die Zwischenablage braucht in Avalonia ein Fenster; ein unsichtbar kleines genügt für den Moment.
    private static async Task CopyHashAsync()
    {
        var window = new Window { Width = 1, Height = 1, ShowInTaskbar = false, SystemDecorations = SystemDecorations.None, Opacity = 0 };
        window.Show();
        if (window.Clipboard is { } clipboard) await clipboard.SetTextAsync(BuildInfo.Sha256);
        window.Close();
    }

    private static NativeMenuItem Action(string text, Action run)
    {
        var item = new NativeMenuItem(text);
        item.Click += (_, _) => run();
        return item;
    }

    private static void Open(string target)
    {
        var allowed = target == WorkerConfig.Home || Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";
        if (!allowed) return;
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { }
    }

    private async Task QuitAsync()
    {
        await _stop.CancelAsync();
        await Task.WhenAny(_worker, Task.Delay(TimeSpan.FromSeconds(10)));
        _instance?.Dispose();
        (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
    }
}
