using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace VRCRouter.Desktop;

/// <summary>
/// Entry point. When started in the background, the router runs with only a tray icon, and the window
/// parts of .NET are not loaded until the window is asked for. That is why the code that touches them
/// is kept in methods of its own, which are not inlined.
/// </summary>
public static class Program
{
    public static bool SmokeTest { get; private set; }

    [STAThread]
    private static int Main(string[] args)
    {
        FreeConsole(); // closes the console window if started through "dotnet VRCRouter.dll"
        SmokeTest = args.Contains("--smoke-test");
        var fromSteamVR = args.Contains("--steamvr");
        var fromWatcher = args.Contains("--watcher");

        using var single = new Mutex(true, @"Local\LokiAnomaly.VRCRouter", out var first);
        if (!first && !SmokeTest)
        {
            if (!fromSteamVR && !fromWatcher)
                Message("VRCRouter is already running. Look for its icon in the notification area.", 0x40);
            return 0;
        }

        // Usage: VRCRouter [--data <folder>]
        var folder = AppContext.BaseDirectory;
        var i = Array.IndexOf(args, "--data");
        if (i >= 0 && i + 1 < args.Length) folder = Path.GetFullPath(args[i + 1]);

        Engine engine;
        try { engine = new Engine(folder, exitWithVRChat: fromWatcher); }
        catch (Exception e) when (!SmokeTest && e is IOException or UnauthorizedAccessException)
        {
            Message(e.Message, 0x10);
            return 1;
        }

        using (engine)
        {
            var minimized = false;
            var background = fromWatcher || (fromSteamVR && engine.Router.Config.MinimizeToTray);
            // Problems need to be seen, so they open the window straight away.
            if (background && !SmokeTest && engine.Router.Problems.Count == 0)
            {
                switch (TrayHost.Run(engine))
                {
                    case TrayHost.Result.Exit: return 0;
                    case TrayHost.Result.NoTray: minimized = true; break;
                }
            }
            return ShowWindow(engine, minimized);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int ShowWindow(Engine engine, bool minimized)
    {
        var app = new App();
        app.InitializeComponent();
        var window = new MainWindow(engine);
        if (minimized) window.WindowState = System.Windows.WindowState.Minimized;
        return app.Run(window);
    }

    private static void Message(string text, int icon) => MessageBox(IntPtr.Zero, text, "VRCRouter", icon);

    [DllImport("kernel32.dll")] private static extern bool FreeConsole();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "MessageBoxW")]
    private static extern int MessageBox(IntPtr window, string text, string caption, int type);
}
