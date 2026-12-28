using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace VRCRouter.Desktop;

public partial class App : Application
{
    public static bool ExitWithVRChat { get; set; }
    public static bool CheckSteamVrMinimize { get; set; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        Dispatcher.UIThread.UnhandledException += (_, args) =>
        {
            if (Program.SmokeTest)
            {
                Console.Error.WriteLine(args.Exception);
                Environment.Exit(1);
            }

            Program.ShowError(args.Exception.Message);
            args.Handled = true;
        };

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            try
            {
                var engine = new Engine(Program.DataFolder, ExitWithVRChat);
                Program.Engine = engine;
                var startInTray = Program.StartInTray
                    && (!CheckSteamVrMinimize || engine.Router.Config.MinimizeToTray)
                    && engine.Router.Problems.Count == 0;
                desktop.MainWindow = new MainWindow(engine, startInTray);
            }
            catch (Exception e) when (!Program.SmokeTest && e is IOException or UnauthorizedAccessException)
            {
                Program.ShowError(e.Message);
                desktop.Shutdown(1);
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
