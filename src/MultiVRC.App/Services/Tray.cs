#if WINDOWS
using System.Runtime.InteropServices;
using MultiVRC.Core;
using Forms = System.Windows.Forms;
#endif

namespace MultiVRC.App.Services;

public enum NotifyKind
{
    UpdateAvailable,
    UpdateStarted,
    UpdateFinished,
    UpdateFailed,
    LauncherUpdate,
    Info,
    Test,
}

#if WINDOWS
/// <summary>MultiVRC's icon by the clock: it keeps the launcher reachable while the window is closed, and shows its notifications.</summary>
public sealed class Tray : IDisposable
{
    public static bool Supported => true;

    private readonly LauncherState _state;
    private readonly ManualResetEventSlim _ready = new();
    private Forms.Control? _ui;
    private Forms.NotifyIcon? _icon;
    private string? _clickTarget;

    /// <summary>The window should come back, at this page if one is given.</summary>
    public event Action<string?>? OpenRequested;

    public event Action? CheckRequested;

    /// <summary>An instance picked from the tray: start it the quick way (<see cref="GameRunner.QuickChoice"/>).</summary>
    public event Action<string>? PlayRequested;

    public Tray(LauncherState state)
    {
        _state = state;
        var thread = new Thread(Run) { IsBackground = true, Name = "MultiVRC tray" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(5));
    }

    private void Run()
    {
        // Menus follow the system's light/dark app theme, as Explorer's do (set before any window).
        NativeMenu.FollowSystemTheme();
        _ui = new Forms.Control();
        _ = _ui.Handle;
        NativeMenu.AllowDark(_ui.Handle);
        var iconFile = Path.Combine(AppContext.BaseDirectory, "icon", "MultiVRC.ico");
        _icon = new Forms.NotifyIcon
        {
            Icon = File.Exists(iconFile) ? new System.Drawing.Icon(iconFile) : System.Drawing.SystemIcons.Application,
            Text = _state.Demo ? "MultiVRC (demo)" : "MultiVRC",
            Visible = true,
        };
        _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) Open(null); };
        _icon.MouseUp += (_, e) => { if (e.Button == Forms.MouseButtons.Right) ShowMenu(); };
        _icon.BalloonTipClicked += (_, _) => Open(_clickTarget);
        _ready.Set();
        Forms.Application.Run();
    }

    private const int Open_ = 1, Check = 2, Quit = 3, FirstRecent = 100;

    /// <summary>
    /// Windows' own popup menu (rounded and themed on Windows 11, like other tray icons'): the last
    /// three instances played, then the launcher's own items.
    /// </summary>
    private void ShowMenu()
    {
        if (_ui is null) return;
        var recent = _state.Library.Instances()
            .Where(i => i.LastPlayedAt is not null)
            .OrderByDescending(i => i.LastPlayedAt)
            .Take(3)
            .ToList();
        var busy = _state.Runner.Running is not null;
        using var menu = new NativeMenu();
        for (var i = 0; i < recent.Count; i++)
            // One game at a time: while one runs, the others can't start.
            menu.Add(FirstRecent + i, recent[i].Name.Replace("&", "&&"), enabled: !busy);
        if (recent.Count > 0) menu.Separator();
        menu.Add(Open_, "Open MultiVRC");
        menu.Add(Check, "Check for updates");
        menu.Separator();
        menu.Add(Quit, "Quit MultiVRC");

        switch (menu.Show(_ui.Handle))
        {
            case >= FirstRecent and var pick when pick - FirstRecent < recent.Count: PlayRequested?.Invoke(recent[pick - FirstRecent].Id); break;
            case Open_: Open(null); break;
            case Check: CheckRequested?.Invoke(); break;
            case Quit: WindowActions.Quit(); break;
        }
    }

    private void Open(string? target)
    {
        WindowActions.BringToFront();
        OpenRequested?.Invoke(target);
    }

    public static bool Wants(NotificationSettings settings, NotifyKind kind) => kind switch
    {
        NotifyKind.Test => true,
        _ when !settings.Enabled => false,
        NotifyKind.UpdateAvailable => settings.UpdateAvailable,
        NotifyKind.UpdateStarted => settings.UpdateStarted,
        NotifyKind.UpdateFinished => settings.UpdateFinished,
        NotifyKind.UpdateFailed => settings.UpdateFailed,
        NotifyKind.LauncherUpdate => settings.LauncherUpdate,
        _ => true,
    };

    /// <param name="target">The page to show when the notification is clicked.</param>
    public void Notify(NotifyKind kind, string title, string text, string? target = null)
    {
        var settings = _state.Settings.Notifications;
        if (!Wants(settings, kind)) return;
        // While the window is open MultiVRC is "live": its own messages are enough.
        if (kind != NotifyKind.Test && WindowActions.IsOpen) return;
        Post(() =>
        {
            _clickTarget = target;
            _icon?.ShowBalloonTip(6000, title, text, kind == NotifyKind.UpdateFailed ? Forms.ToolTipIcon.Error : Forms.ToolTipIcon.None);
        });
    }

    public void SetStatus(string? status) =>
        Post(() => { if (_icon is not null) _icon.Text = Trim(status is null ? "MultiVRC" : $"MultiVRC · {status}"); });

    private static string Trim(string text) => text.Length <= 63 ? text : text[..62] + "…";

    private void Post(Action action)
    {
        if (_ui is { IsHandleCreated: true, IsDisposed: false } ui)
        {
            try { ui.BeginInvoke(action); }
            catch (InvalidOperationException) { }
        }
    }

    public void Dispose()
    {
        if (_ui is not { IsHandleCreated: true } ui) return;
        try
        {
            ui.Invoke(() =>
            {
                if (_icon is not null) { _icon.Visible = false; _icon.Dispose(); }
                Forms.Application.ExitThread();
            });
        }
        catch (InvalidOperationException) { }
    }
}
#else
/// <summary>
/// No tray icon off Windows yet: the window closes normally and nothing is notified. Same shape as the Windows one so
/// callers needn't care.
/// </summary>
public sealed class Tray(LauncherState state) : IDisposable
{
    public static bool Supported => false;

#pragma warning disable CS0067 // Never raised without a tray icon.
    public event Action<string?>? OpenRequested;

    public event Action? CheckRequested;

    public event Action<string>? PlayRequested;
#pragma warning restore CS0067

    public LauncherState State => state;

    public void Notify(NotifyKind kind, string title, string text, string? target = null) { }

    public void SetStatus(string? status) { }

    public void Dispose() { }
}
#endif

#if WINDOWS
/// <summary>A Win32 popup menu (HMENU), shown with TrackPopupMenuEx.</summary>
internal sealed class NativeMenu : IDisposable
{
    private readonly IntPtr _menu = CreatePopupMenu();

    public void Add(int id, string text, bool enabled = true) =>
        AppendMenuW(_menu, enabled ? 0u : MF_GRAYED, (UIntPtr)id, text);

    public void Separator() => AppendMenuW(_menu, MF_SEPARATOR, UIntPtr.Zero, null);

    /// <returns>The chosen item's id, or 0.</returns>
    public int Show(IntPtr owner)
    {
        GetCursorPos(out var at);
        // Without the owner in front, the menu wouldn't close when clicking elsewhere.
        SetForegroundWindow(owner);
        Flush();
        var chosen = TrackPopupMenuEx(_menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_NONOTIFY, at.X, at.Y, owner, IntPtr.Zero);
        PostMessageW(owner, 0 /* WM_NULL */, IntPtr.Zero, IntPtr.Zero);
        return chosen;
    }

    public void Dispose() => DestroyMenu(_menu);

    // uxtheme's unnamed exports (Windows 10 1903+), which Explorer-style apps use to theme their
    // menus dark. Mode 1 (AllowDark) follows the system's app theme.
    public static void FollowSystemTheme() => Safely(() => SetPreferredAppMode(1));

    public static void AllowDark(IntPtr window) => Safely(() => AllowDarkModeForWindow(window, true));

    /// <summary>Re-reads the theme, so a light/dark switch while MultiVRC runs reaches the next menu.</summary>
    private static void Flush() => Safely(FlushMenuThemes);

    private static void Safely(Action call)
    {
        try { call(); }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException) { }
    }

    private const uint MF_GRAYED = 0x1, MF_SEPARATOR = 0x800;
    private const uint TPM_RIGHTBUTTON = 0x2, TPM_NONOTIFY = 0x80, TPM_RETURNCMD = 0x100;

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AppendMenuW(IntPtr menu, uint flags, UIntPtr id, string? text);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr owner, IntPtr parameters);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostMessageW(IntPtr window, uint message, IntPtr w, IntPtr l);
    [DllImport("uxtheme.dll", EntryPoint = "#135")] private static extern int SetPreferredAppMode(int mode);
    [DllImport("uxtheme.dll", EntryPoint = "#133")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool AllowDarkModeForWindow(IntPtr window, [MarshalAs(UnmanagedType.Bool)] bool allow);
    [DllImport("uxtheme.dll", EntryPoint = "#136")] private static extern void FlushMenuThemes();
}
#endif
