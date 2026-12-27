using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace VRCRouter.Desktop;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<string> _log = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly SteamVr _steam = new();
    private RouterController? _router;
    private TrayIcon? _tray;
    private Route? _editing;
    private bool _fillingList;
    private Action? _confirmed;
    private WindowState _restoreState = WindowState.Normal;
    private int _ticks;
    private ExitWithVRChat? _exitWithVRChat;
    private string _dataFolder = AppContext.BaseDirectory;

    public MainWindow()
    {
        InitializeComponent();
        LogList.ItemsSource = _log;
        PresetList.ItemsSource = Presets.All();
        PresetList.SelectedIndex = 0;
        VersionText.Text = $"VRCRouter {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}";
        Nav.SelectedIndex = 0;
        Loaded += OnLoaded;
        StateChanged += OnStateChanged;
        Closing += OnClosing;
        Closed += OnClosed;
        if (App.FromWatcher)
        {
            // Go straight to the tray, without a window flashing up over VRChat.
            WindowState = WindowState.Minimized;
            ShowInTaskbar = false;
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Usage: VRCRouter [--data <folder>]
        var args = Environment.GetCommandLineArgs();
        var i = Array.IndexOf(args, "--data");
        if (i >= 0 && i + 1 < args.Length) _dataFolder = System.IO.Path.GetFullPath(args[i + 1]);
        DataPath.Text = _dataFolder;

        try { _router = new RouterController(_dataFolder); }
        catch (Exception ex) when (!App.SmokeTest && ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, "VRCRouter", MessageBoxButton.OK, MessageBoxImage.Error);
            Close();
            return;
        }

        _router.Logged += message => Dispatcher.BeginInvoke(() => AddLog(message));
        _tray = new TrayIcon(this, "VRCRouter", RestoreWindow, TrayMenu);
        FillSettings();
        FillList(null);
        if (_router.Problems.Count > 0) ShowError(string.Join("\n", _router.Problems));
        foreach (var problem in _router.Problems) AddLog(problem);

        if (!App.SmokeTest)
        {
            Steam(() => { _steam.TryConnect(); _steam.FollowMovedProgram(); });
            AskAboutSteamVr();
        }
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        if (App.FromSteamVR && _router.Config.MinimizeToTray) WindowState = WindowState.Minimized;
        if (App.FromWatcher)
        {
            if (_tray.Show()) Hide(); // without a tray icon, stay in the taskbar
            ShowInTaskbar = true;
            _exitWithVRChat = new ExitWithVRChat(DateTimeOffset.UtcNow);
        }
        if (!App.SmokeTest) Startup(WindowsStartup.FollowMovedProgram);

        if (App.SmokeTest) { RunSmokeTest(); return; }
        var start = _router.StartAsync();
        Refresh();
        await start;
        Refresh();
    }

    /// <summary>Lays out every page and the editor once, so that a broken style or binding shows up.</summary>
    private void RunSmokeTest()
    {
        var route = _router!.Add(new Route { Name = "Smoke test" });
        FillList(route);
        for (var i = 0; i < Nav.Items.Count; i++)
        {
            Nav.SelectedIndex = i;
            UpdateLayout();
        }
        Refresh();
        ShowInfo("Smoke test", "SystemFillColorSuccessBackgroundBrush");
        Ask("Smoke test", "Smoke test", "OK", () => { });
        UpdateLayout();
        _tray!.Show();
        _tray.Hide();
        _ = SteamVr.Installed; // loads openvr_api.dll
        Application.Current.Shutdown(0);
    }

    private void OnClosing(object? sender, CancelEventArgs e) => SaveEdits();

    private void OnClosed(object? sender, EventArgs e)
    {
        _timer.Stop();
        _tray?.Dispose();
        if (!App.SmokeTest) _router?.Shutdown();
        _steam.Dispose();
    }

    private void Tick()
    {
        // Every 10 s look for SteamVR, in case it was started after the router.
        if (++_ticks % 20 == 0 && !_steam.Connected) Steam(() => { _steam.TryConnect(); _steam.FollowMovedProgram(); });
        var quit = false;
        Steam(() => quit = _steam.QuitRequested());
        if (quit) { Close(); return; }
        if (_exitWithVRChat != null && _ticks % 4 == 0
            && _exitWithVRChat.ShouldExit(RouterController.VRChatIsRunning(), DateTimeOffset.UtcNow)) { Close(); return; }
        Refresh();
    }

    private void AddLog(string message)
    {
        _log.Insert(0, $"{DateTime.Now:HH:mm:ss}  {message}");
        while (_log.Count > 200) _log.RemoveAt(_log.Count - 1);
    }

    // ---- router page ----

    private void Refresh()
    {
        if (_router == null) return;
        var state = _router.State;
        var forwarder = _router.Forwarder;
        var age = forwarder?.LastReceived is { } last ? DateTimeOffset.UtcNow - last : (TimeSpan?)null;

        var (title, note, brush) = state switch
        {
            RouterState.WaitingForVRChat => ("Waiting for VRChat", "Apps and routing start when VRChat does.", "SystemFillColorCautionBrush"),
            RouterState.Failed => ("Not running", _router.Error ?? "", "SystemFillColorCriticalBrush"),
            RouterState.Stopped => ("Stopped", "Nothing is being forwarded.", "SystemFillColorNeutralBrush"),
            _ when age is { TotalSeconds: < 30 } => ("Routing", "VRChat data is being forwarded.", "SystemFillColorSuccessBrush"),
            _ => ("Ready", "No data from VRChat right now. Is OSC enabled in the action menu?", "SystemFillColorCautionBrush"),
        };
        StatusTitle.Text = title;
        StatusNote.Text = note;
        StatusDot.SetResourceReference(Shape.FillProperty, brush);
        StartButton.Content = state == RouterState.WaitingForVRChat ? "Start now" : "Start";
        StartButton.IsEnabled = state != RouterState.Running;
        StopButton.IsEnabled = state is RouterState.Running or RouterState.WaitingForVRChat;

        Received.Text = (forwarder?.PacketsReceived ?? 0).ToString("N0");
        var targets = forwarder?.Targets ?? [];
        Targets.Text = targets.Count == 0
            ? (state == RouterState.Running ? "No enabled routes. Add one on the Routes page." : "Not forwarding.")
            : string.Join("\n", targets.Select(t =>
                $"{t.Name}  →  {t.EndPoint}   {t.PacketsSent:N0} sent{(t.LastError == null ? "" : "   (error: " + t.LastError + ")")}"));
        SteamStatus.Text = _steam.Connected ? "Connected to SteamVR. The router closes when SteamVR does." : "";
    }

    private async void OnStart(object sender, RoutedEventArgs e)
    {
        if (_router == null) return;
        var start = _router.StartAsync(skipWait: _router.State == RouterState.WaitingForVRChat);
        Refresh();
        await start;
        Refresh();
    }

    private void OnStop(object sender, RoutedEventArgs e)
    {
        _router?.Stop();
        Refresh();
    }

    // ---- routes page ----

    private void FillList(Route? select)
    {
        _fillingList = true;
        RouteList.Items.Clear();
        foreach (var route in _router!.Routes)
        {
            var item = new ListBoxItem { Content = route.Enabled ? route.Name : route.Name + "  (disabled)", Tag = route };
            RouteList.Items.Add(item);
            if (route == select) item.IsSelected = true;
        }
        _fillingList = false;
        NoRoutes.Visibility = RouteList.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowRoute(select);
    }

    private void ShowRoute(Route? route)
    {
        _editing = route;
        Editor.Visibility = route == null ? Visibility.Collapsed : Visibility.Visible;
        if (route == null) return;
        RouteName.Text = route.Name;
        RouteEnabled.IsChecked = route.Enabled;
        RouteForward.IsChecked = route.RoutingEnabled;
        RouteAddress.Text = route.OutputAddress;
        RoutePort.Text = route.OutputPort.ToString();
        RoutePath.Text = route.AutostartPath;
        RouteArgs.Text = route.AutostartArgs;
        RouteClose.Text = route.AutocloseName;
        RouteWarnings.Text = string.Join("\n", route.Warnings(_router!.Routes));
    }

    private Route Edited()
    {
        var route = _editing!.Clone();
        route.Name = RouteName.Text.Trim();
        route.Enabled = RouteEnabled.IsChecked == true;
        route.RoutingEnabled = RouteForward.IsChecked == true;
        route.OutputAddress = RouteAddress.Text.Trim();
        route.OutputPort = int.TryParse(RoutePort.Text.Trim(), out var port) ? port : -1;
        route.AutostartPath = RoutePath.Text.Trim().Trim('"');
        route.AutostartArgs = RouteArgs.Text;
        route.AutocloseName = RouteClose.Text.Trim();
        return route;
    }

    /// <summary>Saves the editor if it differs from the route. False if that was not possible.</summary>
    private bool SaveEdits()
    {
        if (_router == null || _editing == null) return true;
        var edited = Edited();
        if (Same(edited, _editing)) return true;
        try
        {
            var errors = _router.Update(_editing, edited);
            if (errors.Count > 0) { ShowError($"\"{_editing.Name}\" was not saved. {string.Join(" ", errors)}"); return false; }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ShowError("Could not save: " + e.Message);
            return false;
        }
        _editing = edited;
        return true;
    }

    private static bool Same(Route a, Route b) =>
        (a.Name, a.Enabled, a.RoutingEnabled, a.OutputAddress, a.OutputPort, a.AutostartPath, a.AutostartArgs, a.AutocloseName) ==
        (b.Name, b.Enabled, b.RoutingEnabled, b.OutputAddress, b.OutputPort, b.AutostartPath, b.AutostartArgs, b.AutocloseName);

    private void OnRouteSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingList || RouteList.SelectedItem is not ListBoxItem { Tag: Route route }) return;
        SaveEdits(); // switching routes keeps what was typed
        Dispatcher.BeginInvoke(() => FillList(route)); // not while the list is still changing its selection
    }

    private void OnSaveRoute(object sender, RoutedEventArgs e)
    {
        InfoBar.Visibility = Visibility.Collapsed;
        if (!SaveEdits()) return;
        FillList(_editing);
        ShowInfo("Route saved.", "SystemFillColorSuccessBackgroundBrush");
    }

    private void AddRoute(Route template)
    {
        if (_router == null) return;
        InfoBar.Visibility = Visibility.Collapsed;
        SaveEdits();
        try { FillList(_router.Add(template)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ShowError("Could not add the route: " + e.Message); }
    }

    private void OnNewRoute(object sender, RoutedEventArgs e) => AddRoute(new Route());

    private void OnAddPreset(object sender, RoutedEventArgs e)
    {
        if (PresetList.SelectedItem is Route preset) AddRoute(preset);
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Choose the app to start", Filter = "Programs|*.exe;*.bat;*.cmd;*.lnk|All files|*.*" };
        if (dialog.ShowDialog(this) != true) return;
        // A path inside the router's folder is kept relative, so the folder can be moved.
        var relative = System.IO.Path.GetRelativePath(_dataFolder, dialog.FileName);
        RoutePath.Text = relative.StartsWith("..") || System.IO.Path.IsPathRooted(relative) ? dialog.FileName : relative;
    }

    private void OnLaunch(object sender, RoutedEventArgs e)
    {
        if (_router == null || !SaveEdits() || _editing == null) return;
        if (!_router.Apps.Launch(_editing)) ShowError("No app was started. See the Activity page.");
    }

    private void OnCloseApp(object sender, RoutedEventArgs e)
    {
        if (_router == null || !SaveEdits() || _editing == null) return;
        if (_router.Apps.CloseByName(_editing.AutocloseName) == 0)
            ShowError("Nothing was closed. Enter the file name of a running app under \"Also close on exit\".");
    }

    private void OnAskDelete(object sender, RoutedEventArgs e)
    {
        if (_editing is not { } route) return;
        Ask("Delete this route?", $"\"{route.Name}\" is removed. This cannot be undone.", "Delete", () =>
        {
            try { _router!.Delete(route); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowError("Could not delete: " + ex.Message); }
            FillList(null);
        });
    }

    // ---- settings ----

    private void FillSettings()
    {
        var c = _router!.Config;
        ReceiveAddress.Text = c.ReceiveAddress;
        ReceivePort.Text = c.ReceivePort.ToString();
        WaitForVrc.IsChecked = c.WaitForVRChat;
        ToTray.IsChecked = c.MinimizeToTray;
    }

    private async void OnSaveSettings(object sender, RoutedEventArgs e)
    {
        if (_router == null) return;
        var incoming = _router.Config.Clone();
        incoming.ReceiveAddress = ReceiveAddress.Text.Trim();
        incoming.ReceivePort = int.TryParse(ReceivePort.Text.Trim(), out var port) ? port : -1;
        incoming.WaitForVRChat = WaitForVrc.IsChecked == true;
        incoming.MinimizeToTray = ToTray.IsChecked == true;
        InfoBar.Visibility = Visibility.Collapsed;
        try
        {
            var errors = await _router.ApplyAsync(incoming);
            if (errors.Count > 0) ShowError(string.Join("\n", errors));
            else ShowInfo("Settings saved.", "SystemFillColorSuccessBackgroundBrush");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowError("Could not save: " + ex.Message); }
        Refresh();
    }

    // ---- SteamVR ----

    private void Steam(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException
                                      or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            AddLog(e.Message);
        }
    }

    private void ShowSteamState()
    {
        if (!SteamVr.Installed)
        {
            SteamNote.Text = "SteamVR is not installed.";
            SteamOn.IsEnabled = SteamOff.IsEnabled = false;
            return;
        }
        var on = false;
        var known = false;
        Steam(() => { on = _steam.AutostartEnabled(); known = true; });
        SteamNote.Text = !known ? "SteamVR could not be asked. See the Activity page."
            : on ? "VRCRouter starts together with SteamVR." : "VRCRouter does not start with SteamVR.";
        SteamOn.IsEnabled = !on;
        SteamOff.IsEnabled = on || !known;
    }

    private void SetSteam(bool enabled)
    {
        InfoBar.Visibility = Visibility.Collapsed;
        try { ShowInfo(_steam.SetAutostart(enabled), "SystemFillColorSuccessBackgroundBrush"); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or DllNotFoundException)
        {
            ShowError(e.Message);
        }
        ShowSteamState();
    }

    private void OnSteamOn(object sender, RoutedEventArgs e) => SetSteam(true);
    private void OnSteamOff(object sender, RoutedEventArgs e) => SetSteam(false);

    private void AskAboutSteamVr()
    {
        if (_router is not { } router || !router.Config.FirstLaunch || router.ConfigDamaged || !SteamVr.Installed) return;
        router.Config.FirstLaunch = false;
        try { router.SaveConfig(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AddLog("Could not save: " + e.Message); }
        Ask("Start with SteamVR?", "VRCRouter can start by itself whenever SteamVR starts. You can change this under Settings.",
            "Yes", () => SetSteam(true));
    }

    // ---- Windows startup ----

    private void Startup(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException
                                      or Win32Exception)
        {
            ShowError("Windows startup: " + e.Message);
        }
    }

    private void ShowStartupState() => Startup(() =>
    {
        WithWindows.IsChecked = WindowsStartup.Enabled;
        WithWindows.IsEnabled = WindowsStartup.Available || WindowsStartup.Enabled;
        WithWindowsNote.Text = WindowsStartup.Available
            ? "A small tray program waits for VRChat, then starts VRCRouter. It closes again when VRChat does."
            : "VRCRouterWatcher.exe is not next to VRCRouter.exe, so this is not available.";
    });

    private void OnWithWindows(object sender, RoutedEventArgs e)
    {
        Startup(() => WindowsStartup.Set(WithWindows.IsChecked == true));
        ShowStartupState();
    }

    // ---- tray ----

    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (WindowState != WindowState.Minimized) { _restoreState = WindowState; return; }
        if (_router?.Config.MinimizeToTray == true && _tray?.Show() == true) Hide();
    }

    private void RestoreWindow()
    {
        Show();
        WindowState = _restoreState;
        Activate();
        _tray?.Hide();
    }

    private IReadOnlyList<TrayIcon.Item> TrayMenu() =>
    [
        new("Open VRCRouter", RestoreWindow),
        new("Exit and close apps", Close),
    ];

    // ---- shared ----

    private void Ask(string title, string text, string confirm, Action action)
    {
        DialogTitle.Text = title;
        DialogText.Text = text;
        DialogConfirm.Content = confirm;
        _confirmed = action;
        Shell.IsEnabled = false;
        Dialog.Visibility = Visibility.Visible;
        DialogCancel.UpdateLayout();
        DialogCancel.Focus();
    }

    private void CloseDialog()
    {
        _confirmed = null;
        Dialog.Visibility = Visibility.Collapsed;
        Shell.IsEnabled = true;
    }

    private void OnDialogCancel(object sender, RoutedEventArgs e) => CloseDialog();

    private void OnDialogConfirm(object sender, RoutedEventArgs e)
    {
        var action = _confirmed;
        CloseDialog();
        action?.Invoke();
        Refresh();
    }

    private void ShowError(string message) => ShowInfo(message, "SystemFillColorCriticalBackgroundBrush");

    private void ShowInfo(string message, string background)
    {
        InfoText.Text = message;
        InfoBar.SetResourceReference(Border.BackgroundProperty, background);
        InfoBar.Visibility = Visibility.Visible;
    }

    private void OnDismiss(object sender, RoutedEventArgs e) => InfoBar.Visibility = Visibility.Collapsed;

    private void OnNavigate(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource != Nav) return;
        SaveEdits();
        UIElement[] pages = [RouterPage, RoutesPage, SettingsPage, ActivityPage, AboutPage];
        for (var i = 0; i < pages.Length; i++)
            pages[i].Visibility = i == Nav.SelectedIndex ? Visibility.Visible : Visibility.Collapsed;
        Scroller?.ScrollToTop();
        if (Nav.SelectedIndex == 1 && _router != null) FillList(_editing);
        if (Nav.SelectedIndex == 2)
        {
            ShowStartupState();
            if (!App.SmokeTest) ShowSteamState();
        }
    }

    private void OnOpenOriginal(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("https://github.com/valuef/VRCRouter") { UseShellExecute = true });

    private void OnOpenProject(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("https://github.com/LokiAnomaly/VRCRouter") { UseShellExecute = true });

    private void OnOpenData(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo(_dataFolder) { UseShellExecute = true });
}
