// Marked One GPS — Linux port of Stalker Vodka GPS
// Original project: https://github.com/Razzmatazzz/stalker-gps — © Razzmatazzz, GPL-2.0
// Linux port: implemented by Mistral Large 4 (Mistral AI) — © 2026 the Marked One GPS contributors,
// GNU GPL-2.0 (see LICENSE at the repo root)
// Changes (2026-12-13): console UI, game memory read via /proc/<pid>/mem.
using System.Diagnostics;
using System.Runtime.InteropServices;
using StalkerGPS.Localization;
using StalkerGPS.Services;

namespace StalkerGPS;

/// <summary>
/// Marked One GPS: the Linux (console) port of Stalker Vodka GPS. Runs exactly the same trackers as
/// the Windows app (position, doors, spawns, stashes, artifacts, quests, barricades) and serves them
/// to the online map stalker.vodka/map over ws://localhost:&lt;port&gt;. The only differences are the
/// game memory access, done via /proc/&lt;pid&gt;/mem (see Memory/LinuxProcessMemory.cs), and the console
/// UI instead of the WPF window (and its Windows-only overlay).
/// </summary>
internal static class Program
{
    private static readonly Lock ConsoleLock = new();
    private static Localizer _localizer = null!;
    private static PositionTracker _tracker = null!;
    private static WorldStateTracker _world = null!;
    private static PositionServer _server = null!;
    private static SettingsStore? _settings;
    private static TrackerStatus _lastStatus = TrackerStatus.Stopped;
    private static DateTime _lastPositionPrint = DateTime.MinValue;

    private static int Main(string[] args)
    {
        var options = Options.Parse(args);
        if (options.Error is { } error)
        {
            Console.Error.WriteLine(error);
            PrintHelp();
            return 2;
        }
        if (options.ShowHelp)
        {
            PrintHelp();
            return 0;
        }

        var settings = new SettingsStore();
        // Command-line options override the settings for this run only.
        ApplyOverrides(settings, options);

        _localizer = new Localizer(settings);
        _tracker = new PositionTracker(settings);
        _world = new WorldStateTracker(settings, _tracker);
        var artifacts = new ArtifactTracker(settings, _tracker);
        var quests = new QuestTracker(settings, _tracker, _world);
        var barricades = new BarricadeTracker(settings, _tracker);
        _server = new PositionServer(_tracker, _world, artifacts, quests, barricades, settings, _localizer);

        _tracker.Changed += OnTrackerChanged;
        _world.Changed += OnWorldChanged;
        artifacts.Changed += () => PrintLine($"artifacts: {artifacts.Artifacts.Count}");
        quests.Changed += () => PrintLine($"objectives: {quests.Objectives.Count}, targets: {quests.Targets.Count}");
        barricades.Changed += () => PrintLine($"barricades: {barricades.Barricades.Count}");
        _server.Changed += OnServerChanged;

        // Tracking and the server run for the app's whole lifetime; tracking waits for the game on its own.
        _tracker.Start();
        _world.Start();
        artifacts.Start();
        quests.Start();
        barricades.Start();
        _server.Start();

        PrintBanner(settings, options);

        if (options.OpenMap)
            TryOpenBrowser(MapUrl(settings));

        // Wait for Ctrl+C, SIGINT or SIGTERM.
        var done = new TaskCompletionSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; done.TrySetResult(); };
        using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, c => { c.Cancel = true; done.TrySetResult(); });
        using var sigint = PosixSignalRegistration.Create(PosixSignal.SIGINT, c => { c.Cancel = true; done.TrySetResult(); });
        done.Task.Wait();

        _tracker.StopAsync().GetAwaiter().GetResult();
        _server.Dispose();
        artifacts.Dispose();
        quests.Dispose();
        barricades.Dispose();
        _world.Dispose();
        return 0;
    }

    private static string MapUrl(SettingsStore settings) =>
        MapSite.BrowserUrl(_server.Port ?? settings.Current.WebSocketPort, _localizer.Code);

    private static void PrintBanner(SettingsStore settings, Options options)
    {
        var version = typeof(Program).Assembly.GetName().Version;
        PrintLine($"Marked One GPS {version} (Linux) — Linux port of Stalker Vodka GPS (Razzmatazzz, GPL-2.0)");
        PrintLine($"Settings: {settings.FilePath}");
        if (_server.Error is { } error)
            PrintLine(error(_localizer.T));
        else if (_server.Port is { } port)
            PrintLine($"WebSocket: ws://localhost:{port}  ({_server.ClientCount} client(s))");
        PrintLine($"Map: {MapUrl(settings)}");
        if (!options.OpenMap)
            PrintLine("Open this address in your browser to see your position on the map.");
        PrintLine("Ctrl+C to quit.");
        PrintLine("");
        OnTrackerChanged();
        OnServerChanged();
    }

    private static void OnTrackerChanged()
    {
        var status = _tracker.Status;
        var t = _localizer.T;
        if (status != _lastStatus)
        {
            _lastStatus = status;
            string label = status switch
            {
                TrackerStatus.Attached => t.StatusTracking,
                TrackerStatus.WaitingForGame => t.StatusWaitingForGame,
                TrackerStatus.Locating => t.StatusLocating,
                TrackerStatus.PointerInvalid => t.StatusNoPlayer,
                TrackerStatus.Error => t.StatusError,
                _ => t.StatusStarting,
            };
            PrintLine($"[{label}] {(_tracker.Message ?? "")}".TrimEnd());
        }

        // The position changes on every poll (50 ms); only print it once a second.
        if (status == TrackerStatus.Attached && _tracker.Position is { } p
            && DateTime.UtcNow - _lastPositionPrint > TimeSpan.FromSeconds(1))
        {
            _lastPositionPrint = DateTime.UtcNow;
            string yaw = p.Yaw is { } y ? $", {t.Heading} {y:N1}°" : "";
            PrintLine($"X {_localizer.Number(p.X, "N2")}  Y {_localizer.Number(p.Y, "N2")}  Z {_localizer.Number(p.Z, "N2")}{yaw}");
        }
    }

    private static void OnWorldChanged()
    {
        var t = _localizer.T;
        if (_world.Message is { } message)
        {
            PrintLine(message(t));
            return;
        }
        int locked = _world.Doors.Count(kv => kv.Value.HasFlag(Game.ObjectState.Locked));
        int collected = _world.Spawns.Count(kv => kv.Value.HasFlag(Game.ObjectState.Collected));
        int marked = _world.Stashes.Count(kv => kv.Value.HasFlag(Game.ObjectState.Marked));
        int looted = _world.Stashes.Count(kv => kv.Value.HasFlag(Game.ObjectState.Looted));
        PrintLine(string.Format(t.WorldLoaded, _world.Doors.Count, locked, _world.Spawns.Count, collected, _world.Stashes.Count, marked, looted));
    }

    private static void OnServerChanged()
    {
        if (_server.Error is { } error)
            PrintLine(error(_localizer.T));
        else if (_server.Port is { } port)
            PrintLine($"WebSocket: ws://localhost:{port}  ({_server.ClientCount} client(s)) — map: {MapUrl(_settings!)}");
    }

    private static void ApplyOverrides(SettingsStore settings, Options options)
    {
        _settings = settings;
        if (options.Port is { } port)
            settings.Current.WebSocketPort = port;
        if (options.Language is { } language)
            settings.Current.Language = language;
        if (options.ProcessNames is { } names)
            settings.Current.ProcessNames = names;
        if (options.PollIntervalMs is { } poll)
            settings.Current.PollIntervalMs = poll;
        if (options.GameCheckIntervalSeconds is { } check)
            settings.Current.GameCheckIntervalSeconds = check;
    }

    private static void TryOpenBrowser(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo("xdg-open", url) { UseShellExecute = false });
        }
        catch
        {
            PrintLine($"Could not open a browser automatically; open this address manually: {url}");
        }
    }

    private static void PrintLine(string text)
    {
        lock (ConsoleLock)
            Console.WriteLine($"{DateTime.Now:HH:mm:ss}  {text}");
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
            Marked One GPS (Linux) — shows your position in S.T.A.L.K.E.R. 2
            on the online map at https://stalker.vodka/map

            Usage: marked-one-gps [options]

            Options:
              --port N          Local WebSocket port for the map (default: 41347)
              --lang CODE       App and map language (e.g. en, fr, de, uk...; default: system language)
              --process NAMES   Game process names, comma-separated, without .exe
                                (default: Stalker2-Win64-Shipping,Stalker2-WinGDK-Shipping)
              --poll MS         How often to read the position while the game is running, in ms (default: 50)
              --check S         How often to look for the game while it isn't running, in s (default: 5)
              --open            Opens the map in the browser at startup (xdg-open)
              --help            Shows this help

            The map connects to ws://localhost:PORT — open https://stalker.vodka/map
            (or the URL printed at startup) in your browser.

            Reading the game's memory on Linux requires ptrace access:
            run 'sudo sysctl -w kernel.yama.ptrace_scope=0' once, or start this app with sudo.

            Persistent settings: ~/.local/share/StalkerGPS/settings.json
            """);
    }

    private sealed class Options
    {
        public bool ShowHelp;
        public string? Error;
        public int? Port;
        public string? Language;
        public List<string>? ProcessNames;
        public int? PollIntervalMs;
        public int? GameCheckIntervalSeconds;
        public bool OpenMap;

        public static Options Parse(string[] args)
        {
            var o = new Options();
            for (int i = 0; i < args.Length; i++)
            {
                string? Next() => i + 1 < args.Length ? args[++i] : null;
                switch (args[i])
                {
                    case "--help" or "-h":
                        o.ShowHelp = true;
                        break;
                    case "--open":
                        o.OpenMap = true;
                        break;
                    case "--port" when Next() is { } p && int.TryParse(p, out var port) && port is > 0 and < 65536:
                        o.Port = port;
                        break;
                    case "--lang" when Next() is { } lang:
                        o.Language = lang;
                        break;
                    case "--process" when Next() is { } names:
                        o.ProcessNames = [.. names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
                        break;
                    case "--poll" when Next() is { } poll && int.TryParse(poll, out var ms):
                        o.PollIntervalMs = ms;
                        break;
                    case "--check" when Next() is { } check && int.TryParse(check, out var s):
                        o.GameCheckIntervalSeconds = s;
                        break;
                    default:
                        o.Error = $"Unknown or invalid option: {args[i]}";
                        return o;
                }
            }
            return o;
        }
    }
}
