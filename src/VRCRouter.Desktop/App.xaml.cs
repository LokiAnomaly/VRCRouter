using System.Runtime.InteropServices;
using System.Windows;

namespace VRCRouter.Desktop;

public partial class App : System.Windows.Application
{
    [DllImport("kernel32.dll")]
    private static extern bool FreeConsole();

    private Mutex? _single;

    public static bool SmokeTest { get; private set; }
    /// <summary>True if SteamVR started the router.</summary>
    public static bool FromSteamVR { get; private set; }

    /// <summary>True if the watcher started the router because VRChat appeared.</summary>
    public static bool FromWatcher { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        FreeConsole();
        SmokeTest = e.Args.Contains("--smoke-test");
        FromSteamVR = e.Args.Contains("--steamvr");
        FromWatcher = e.Args.Contains("--watcher");
        DispatcherUnhandledException += (_, args) =>
        {
            if (SmokeTest)
            {
                Console.Error.WriteLine(args.Exception);
                Environment.Exit(1);
            }
            MessageBox.Show(args.Exception.Message, "VRCRouter", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        _single = new Mutex(true, @"Local\LokiAnomaly.VRCRouter", out var first);
        if (!first && !SmokeTest)
        {
            if (!FromSteamVR && !FromWatcher)
                MessageBox.Show("VRCRouter is already running. Look for its icon in the notification area.", "VRCRouter",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            Environment.Exit(0);
        }
        base.OnStartup(e);
    }
}
