using System.Diagnostics;

namespace MultiVRC.Core;

public enum LaunchMode
{
    Normal,

    Desktop,
}

public sealed class GameRunner(Library library, IIsolation isolation, bool simulate = false, IGameStarter? starter = null) : IDisposable
{
    private static readonly TimeSpan SimulatedSession = TimeSpan.FromSeconds(20);

    private static readonly string[] GameProcessNames = ["VRChat", "VRChatML", "start_protected_game"];

    /// <summary>
    /// What every official instance starts through, always: VRChat's own launcher, which brings the
    /// game up under Easy Anti-Cheat. Never start_protected_game.exe directly, and never VRChat.exe.
    /// </summary>
    public const string OfficialExecutable = "launch.exe";

    /// <summary>Executables that start the game under Easy Anti-Cheat (Proton needs its EAC runtime for these).</summary>
    public static bool StartsAntiCheat(string exe) =>
        Path.GetFileName(exe) is var name
        && (name.Equals(OfficialExecutable, StringComparison.OrdinalIgnoreCase)
            || name.Equals("start_protected_game.exe", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// How long a session may go without the game appearing before it counts as over. launch.exe
    /// hands off to Easy Anti-Cheat and exits, and the game only starts once EAC is up (longer on
    /// a first run, when EAC installs its service).
    /// </summary>
    private static readonly TimeSpan StartupGrace = TimeSpan.FromMinutes(3);

    /// <summary>Programs in a game folder that start or follow the game but aren't it.</summary>
    private static readonly HashSet<string> NotTheGame =
        new(["launch", "start_protected_game", "install", "UnityCrashHandler64", "UnityCrashHandler32"], StringComparer.OrdinalIgnoreCase);

    private Timer? _watch;
    private DateTimeOffset _startedAt;
    private string? _extraProcessName;
    private string[] _gameNames = [];
    private bool _gameSeen;
    private Process? _launched;
    private readonly IGameStarter _starter = starter ?? new WindowsStarter();

    public Instance? Running { get; private set; }

    public event Action? Changed;

    private IEnumerable<string> Names => GameProcessNames.Concat(_gameNames).Append(_extraProcessName).OfType<string>();

    public bool AnyGameRunning() => !simulate && (_launched is { HasExited: false } || GameProcesses.Find(Names).Any());

    public string? RecoverAfterCrash()
    {
        if (simulate || isolation.Current is not { } swap) return null;
        if (AnyGameRunning())
        {
            if (library.FindInstance(swap.InstanceId) is not { } instance) return null;
            Running = instance;
            _startedAt = swap.StartedAt;
            _extraProcessName = Path.GetFileNameWithoutExtension(ExecutableOf(instance));
            _gameNames = GameNamesOf(instance);
            _gameSeen = true;
            _watch = new Timer(_ => Check(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
            return $"{instance.Name} is still running; its data goes back when it closes.";
        }
        var id = isolation.Recover(AnyGameRunning);
        return id is null ? null : $"The last session ({library.FindInstance(id)?.Name ?? id}) ended while the launcher was closed; your own VRChat data is back in place.";
    }

    public void Launch(Instance instance, LaunchMode mode = LaunchMode.Normal, TemplatePlayMode? play = null)
    {
        var official = instance.Kind == InstanceKind.Official;
        if (!official) mode = LaunchMode.Normal;
        if (official && play?.Executable is { Length: > 0 })
            throw new InvalidOperationException($"\"{play.Label}\" starts another program, which an official instance never does (it always starts through Easy Anti-Cheat).");
        if (Running is not null) throw new InvalidOperationException($"{Running.Name} is already running. One instance at a time.");
        if (AnyGameRunning())
            throw new InvalidOperationException("VRChat is already running outside the launcher. Close it first: an instance's data cannot be swapped in while it runs.");
        if (simulate)
        {
            Running = instance;
            _startedAt = DateTimeOffset.UtcNow;
            _watch = new Timer(_ => End(), null, SimulatedSession, Timeout.InfiniteTimeSpan);
            Changed?.Invoke();
            return;
        }

        var game = library.Paths.InstanceGame(instance.Id);
        var exe = play?.Executable is { Length: > 0 } other && !official
            ? Path.GetRelativePath(game, Library.InsideGame(game, other))
            : ExecutableOf(instance);
        var options = Core.LaunchOptions.Parse(instance.LaunchOptions);
        var arguments = instance.Arguments.ToList();
        foreach (var argument in play?.Arguments ?? [])
            if (!arguments.Contains(argument, StringComparer.OrdinalIgnoreCase)) arguments.Add(argument);
        if (mode == LaunchMode.Desktop && !arguments.Contains("--no-vr", StringComparer.OrdinalIgnoreCase)) arguments.Add("--no-vr");
        arguments.AddRange(options.Arguments);
        var path = Path.Combine(game, exe);
        if (!File.Exists(path)) throw new InvalidOperationException($"{exe} is missing from the instance's game folder.");

        isolation.Apply(instance);
        try
        {
            _launched = _starter.Start(instance, game, exe, arguments, antiCheat: StartsAntiCheat(exe), options);
        }
        catch
        {
            isolation.Restore();
            throw;
        }

        Running = instance;
        _startedAt = DateTimeOffset.UtcNow;
        instance.LastLaunchMode = mode;
        instance.LastPlayMode = play is null ? null : PlayModeKey(play);
        library.SaveInstance(instance);
        _extraProcessName = Path.GetFileNameWithoutExtension(exe);
        _gameNames = GameNamesOf(instance);
        _gameSeen = false;
        _watch = new Timer(_ => Check(), null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(2));
        Changed?.Invoke();
    }

    public static string PlayModeKey(TemplatePlayMode play) => play.Id is { Length: > 0 } id ? id : play.Label;

    /// <summary>SteamVR is up (its server or monitor is running): someone means to play in VR.</summary>
    public static bool SteamVRRunning() => GameProcesses.Find(["vrserver", "vrmonitor"]).Any();

    /// <summary>
    /// How a one-click Play (the tray's) starts an instance. With SteamVR running: in VR, keeping the
    /// last play mode unless it is a desktop one (--no-vr). Otherwise exactly as it was last started.
    /// </summary>
    public static (LaunchMode Mode, TemplatePlayMode? Play) QuickChoice(Instance instance, IReadOnlyList<TemplatePlayMode> playModes, bool steamVR)
    {
        var play = instance.LastPlayMode is { } key ? playModes.FirstOrDefault(p => PlayModeKey(p) == key) : null;
        if (!steamVR) return (instance.LastLaunchMode, play);
        var desktopPlay = play?.Arguments.Contains("--no-vr", StringComparer.OrdinalIgnoreCase) == true;
        return (LaunchMode.Normal, desktopPlay ? null : play);
    }

    /// <summary>
    /// The program an instance starts. Official: always <see cref="OfficialExecutable"/>. Modded:
    /// its template's executable as the template says it now (an instance made before the server
    /// changed it would otherwise keep the old one), else the one it was made with.
    /// </summary>
    public string ExecutableOf(Instance instance)
    {
        if (instance.Kind == InstanceKind.Official) return OfficialExecutable;
        var game = library.Paths.InstanceGame(instance.Id);
        var named = instance.TemplateId is { } id && library.FindTemplate(id) is { Executable.Length: > 0 } template
            ? template.Executable
            : instance.Executable;
        return Path.GetRelativePath(game, Library.InsideGame(game, named));
    }

    /// <summary>
    /// The names the game itself can run under: every program in the instance's game folder (a
    /// server's renamed exe, VRChat.exe under EAC) except launchers and helpers.
    /// </summary>
    public string[] GameNamesOf(Instance instance)
    {
        var game = library.Paths.InstanceGame(instance.Id);
        var names = Directory.Exists(game)
            ? Directory.EnumerateFiles(game, "*.exe").Select(Path.GetFileNameWithoutExtension).OfType<string>()
            : [];
        return [.. names.Concat(["VRChat", "VRChatML"]).Where(n => !NotTheGame.Contains(n)).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    private void Check()
    {
        if (Running is null) return;
        // The game itself: once it has been seen, the session ends when it's gone.
        if (GameProcesses.Find(_gameNames).Any())
        {
            _gameSeen = true;
            return;
        }
        // Still starting: launch.exe / EAC running, or the game not up yet. Data stays swapped in.
        if (AnyGameRunning()) return;
        if (!_gameSeen && DateTimeOffset.UtcNow - _startedAt < StartupGrace) return;
        End();
    }

    private void End()
    {
        if (Running is not { } instance) return;
        _watch?.Dispose();
        _watch = null;
        _launched?.Dispose();
        _launched = null;
        try
        {
            if (!simulate) isolation.Restore();
        }
        finally
        {
            if (library.FindInstance(instance.Id) is { } saved)
            {
                // Last played is when the session ended, as in Steam (it was the start).
                var ended = DateTimeOffset.UtcNow;
                saved.TotalPlayed += ended - _startedAt;
                saved.LastPlayedAt = ended;
                library.SaveInstance(saved);
            }
            Running = null;
            _extraProcessName = null;
            Changed?.Invoke();
        }
    }

    public void Stop()
    {
        if (simulate) { End(); return; }
        foreach (var pid in GameProcesses.Find(Names).ToList()) GameProcesses.Close(pid);
    }

    public void Dispose() => _watch?.Dispose();
}
