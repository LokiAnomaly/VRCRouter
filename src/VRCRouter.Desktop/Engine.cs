using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace VRCRouter.Desktop;

/// <summary>
/// Everything that runs with or without a window: the router, SteamVR and the activity log.
/// Uses no window types. Create and use it on the main thread.
/// </summary>
public sealed class Engine : IDisposable
{
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly bool _exitWithVRChat;
    private ExitWithVRChat? _exit;
    private int _ticks;
    private bool _started;

    public string DataFolder { get; }
    public RouterController Router { get; }
    public SteamVr Steam { get; } = new();
    public ObservableCollection<string> Log { get; } = new();

    public event Action? Ticked;
    /// <summary>SteamVR or (if the watcher started us) VRChat has closed.</summary>
    public event Action? CloseRequested;

    public Engine(string folder, bool exitWithVRChat)
    {
        DataFolder = folder;
        _exitWithVRChat = exitWithVRChat;
        Router = new RouterController(folder);
        Router.Logged += message => _dispatcher.BeginInvoke(() => AddLog(message));
        foreach (var problem in Router.Problems) AddLog(problem);
        _timer.Tick += (_, _) => Tick();
    }

    /// <summary>Starts routing and the apps. Must be called while the dispatcher runs; later calls do nothing.</summary>
    public async void Start()
    {
        if (_started) return;
        _started = true;
        ConnectSteam();
        try { WindowsStartup.FollowMovedProgram(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AddLog("Windows startup: " + e.Message);
        }
        if (_exitWithVRChat) _exit = new ExitWithVRChat(DateTimeOffset.UtcNow);
        _timer.Start();
        await Router.StartAsync();
    }

    private void Tick()
    {
        // Every 10 s look for SteamVR, in case it was started after the router.
        if (++_ticks % 20 == 0 && !Steam.Connected) ConnectSteam();
        var quit = false;
        TrySteam(() => quit = Steam.QuitRequested());
        if (!quit && _exit != null && _ticks % 4 == 0)
            quit = _exit.ShouldExit(RouterController.VRChatIsRunning(), DateTimeOffset.UtcNow);
        if (quit) { CloseRequested?.Invoke(); return; }
        Ticked?.Invoke();
    }

    private void ConnectSteam() => TrySteam(() => { Steam.TryConnect(); Steam.FollowMovedProgram(); });

    public void TrySteam(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException
                                      or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            AddLog(e.Message);
        }
    }

    public void AddLog(string message)
    {
        Log.Insert(0, $"{DateTime.Now:HH:mm:ss}  {message}");
        while (Log.Count > 200) Log.RemoveAt(Log.Count - 1);
    }

    /// <summary>
    /// Gives memory that is not being used back to Windows. Worth doing only when there is nothing on
    /// screen; whatever is needed again comes back by itself.
    /// </summary>
    public static void TrimMemory()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1);
    }

    /// <summary>Trims once things have settled, if <paramref name="stillHidden"/> still says so.</summary>
    public static void TrimMemorySoon(Func<bool> stillHidden)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        timer.Tick += (_, _) => { timer.Stop(); if (stillHidden()) TrimMemory(); };
        timer.Start();
    }

    public void Dispose()
    {
        _timer.Stop();
        if (!Program.SmokeTest) Router.Shutdown();
        Steam.Dispose();
    }

    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern bool SetProcessWorkingSetSize(IntPtr process, nint min, nint max);
}
