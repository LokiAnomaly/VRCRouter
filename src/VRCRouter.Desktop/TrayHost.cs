using System.Windows.Threading;

namespace VRCRouter.Desktop;

/// <summary>Runs the router with only a tray icon, until the window is wanted or it is time to quit.</summary>
public static class TrayHost
{
    public enum Result { Open, Exit, NoTray }

    public static Result Run(Engine engine)
    {
        var frame = new DispatcherFrame();
        var result = Result.Exit;
        void Leave(Result why) { result = why; frame.Continue = false; }
        void Open() => Leave(Result.Open);
        void Exit() => Leave(Result.Exit);
        void Check() { if (engine.Router.State == RouterState.Failed) Open(); } // for example, the port is taken

        using var tray = new TrayIcon("VRCRouter", Open,
            () => [new("Open VRCRouter", Open), new("Exit and close apps", Exit)]);
        if (!tray.Show()) return Result.NoTray;

        // There is no window to report a fault in, so open one; the Activity page shows it.
        void Failed(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            engine.AddLog(e.Exception.Message);
            e.Handled = true;
            Open();
        }

        engine.CloseRequested += Exit;
        engine.Ticked += Check;
        Dispatcher.CurrentDispatcher.UnhandledException += Failed;
        Dispatcher.CurrentDispatcher.BeginInvoke(() =>
        {
            engine.Start();
            Engine.TrimMemorySoon(() => frame.Continue);
        });
        Dispatcher.PushFrame(frame);
        engine.CloseRequested -= Exit;
        engine.Ticked -= Check;
        Dispatcher.CurrentDispatcher.UnhandledException -= Failed;
        return result;
    }
}
