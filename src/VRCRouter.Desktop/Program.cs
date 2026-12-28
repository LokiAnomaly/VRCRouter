using System.IO;
using System.Runtime.InteropServices;
using Avalonia;

namespace VRCRouter.Desktop;

public static class Program
{
    public static bool SmokeTest { get; private set; }
    public static bool StartInTray { get; private set; }
    public static string DataFolder { get; private set; } = AppContext.BaseDirectory;
    public static Engine? Engine { get; set; }

    [STAThread]
    private static int Main(string[] args)
    {
        FreeConsole();
        SmokeTest = args.Contains("--smoke-test");
        var fromSteamVR = args.Contains("--steamvr");
        var fromWatcher = args.Contains("--watcher");

        using var single = new Mutex(true, @"Local\LokiAnomaly.VRCRouter", out var first);
        if (!first && !SmokeTest)
        {
            if (!fromSteamVR && !fromWatcher)
                MessageBox(IntPtr.Zero, "VRCRouter is already running. Look for its icon in the notification area.", "VRCRouter", 0x40);
            return 0;
        }

        var i = Array.IndexOf(args, "--data");
        if (i >= 0 && i + 1 < args.Length) DataFolder = Path.GetFullPath(args[i + 1]);
        StartInTray = !SmokeTest && (fromWatcher || fromSteamVR);
        App.ExitWithVRChat = fromWatcher;
        App.CheckSteamVrMinimize = fromSteamVR;
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect();

    public static void ShowError(string text) => MessageBox(IntPtr.Zero, text, "VRCRouter", 0x10);

    [DllImport("kernel32.dll")] private static extern bool FreeConsole();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "MessageBoxW")]
    private static extern int MessageBox(IntPtr window, string text, string caption, int type);
}
