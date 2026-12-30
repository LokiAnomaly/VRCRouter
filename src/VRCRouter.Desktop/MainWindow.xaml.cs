using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace VRCRouter.Desktop;

public partial class MainWindow : Window
{
    private readonly Engine _engine;
    private readonly RouterController _router;
    private readonly SteamVr _steam;
    private TrayIcon? _tray;
    private Route? _editing;
    private bool _fillingList;
    private Action? _confirmed;
    private WindowState _restoreState = WindowState.Normal;
    private readonly bool _startInTray;

    public MainWindow() : this(
        Program.Engine ?? throw new InvalidOperationException("The router engine has not been initialized."),
        Program.StartInTray) { }

    public MainWindow(Engine engine, bool startInTray)
    {
        _engine = engine;
        _router = engine.Router;
        _steam = engine.Steam;
        _startInTray = startInTray;
        InitializeComponent();
        LogList.ItemsSource = engine.Log;
        DataPath.Text = engine.DataFolder;
        PresetList.ItemsSource = Presets.All();
        PresetList.SelectedIndex = 0;
        VersionText.Text = $"VRCRouter {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}";
        Nav.SelectedIndex = 0;
        Loaded += OnLoaded;
        PropertyChanged += (_, e) =>
        {
            if (e.Property == Window.WindowStateProperty) OnStateChanged(this, EventArgs.Empty);
        };
        Activated += (_, _) => Classes.Set("inactive", false);
        Deactivated += (_, _) => Classes.Set("inactive", true);
        Closing += OnClosing;
        Closed += OnClosed;
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        _tray = new TrayIcon("VRCRouter", RestoreWindow, TrayMenu, e =>
        {
            _engine.AddLog(e.Message);
            ShowError("Notification area: " + e.Message);
        });
        FillSettings();
        FillList(null);
        if (_router.Problems.Count > 0) ShowError(string.Join("\n", _router.Problems));
        _engine.Ticked += OnTick;
        _engine.CloseRequested += OnCloseRequested;

        if (Program.SmokeTest) { RunSmokeTest(); return; }
        _engine.Start(); // does nothing if the router was already running in the tray
        if (!_startInTray) AskAboutSteamVr();
        Refresh();
        if (_startInTray && _router.Problems.Count == 0)
        {
            if (_tray.Show()) Hide();
            else WindowState = WindowState.Minimized;
        }
        else if (WindowState == WindowState.Minimized)
        {
            OnStateChanged(this, EventArgs.Empty);
        }
    }

    private void OnTick()
    {
        if (IsVisible) Dispatcher.UIThread.Post(Refresh);
    }

    /// <summary>Lays out every page and the editor once, so that a broken style or binding shows up.</summary>
    private void RunSmokeTest()
    {
        var route = _router.Add(new Route { Name = "Smoke test" });
        FillList(route);
        Licenses.IsExpanded = true;
        for (var i = 0; i < Nav.Items.Count; i++)
        {
            Nav.SelectedIndex = i;
            UpdateLayout();
        }
        Refresh();
        ShowInfo("Smoke test", "success");
        Ask("Smoke test", "Smoke test", "OK", () => { });
        UpdateLayout();
        _tray!.Show();
        _tray.Hide();
        _ = SteamVr.Installed; // loads openvr_api.dll
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown(0);
    }

    private void OnClosing(object? sender, CancelEventArgs e) => SaveEdits();

    private void OnClosed(object? sender, EventArgs e)
    {
        _engine.Ticked -= OnTick;
        _engine.CloseRequested -= OnCloseRequested;
        _tray?.Dispose();
        _engine.Dispose();
    }

    private void OnCloseRequested() => Dispatcher.UIThread.Post(Close);

    // ---- router page ----

    private void Refresh()
    {
        var state = _router.State;
        var forwarder = _router.Forwarder;
        var age = forwarder?.LastReceived is { } last ? DateTimeOffset.UtcNow - last : (TimeSpan?)null;

        var (title, note, status) = state switch
        {
            RouterState.WaitingForVRChat => ("Waiting for VRChat", "Apps and routing start when VRChat does.", "warning"),
            RouterState.Failed => ("Not running", _router.Error ?? "", "error"),
            RouterState.Stopped => ("Stopped", "Nothing is being forwarded.", "neutral"),
            _ when age is { TotalSeconds: < 30 } => ("Routing", "VRChat data is being forwarded.", "success"),
            _ => ("Ready", "No data from VRChat right now. Is OSC enabled in the action menu?", "warning"),
        };
        StatusTitle.Text = title;
        StatusNote.Text = note;
        StatusDot.Classes.Set("success", status == "success");
        StatusDot.Classes.Set("warning", status == "warning");
        StatusDot.Classes.Set("error", status == "error");
        StatusDot.Classes.Set("neutral", status == "neutral");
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
        var start = _router.StartAsync(skipWait: _router.State == RouterState.WaitingForVRChat);
        Refresh();
        await start;
        Refresh();
    }

    private void OnStop(object sender, RoutedEventArgs e)
    {
        _router.Stop();
        Refresh();
    }

    // ---- routes page ----

    private void FillList(Route? select)
    {
        _fillingList = true;
        RouteList.Items.Clear();
        foreach (var route in _router.Routes)
        {
            var item = new ListBoxItem { Content = route.Enabled ? route.Name : route.Name + "  (disabled)", Tag = route };
            RouteList.Items.Add(item);
            // Select through the list, so that SelectionChanged fires now, while _fillingList is set,
            // and not later when the item is laid out.
            if (route == select) RouteList.SelectedItem = item;
        }
        _fillingList = false;
        NoRoutes.IsVisible = RouteList.Items.Count == 0;
        RouteListCard.IsVisible = !NoRoutes.IsVisible;
        ShowRoute(select);
    }

    private void ShowRoute(Route? route)
    {
        _editing = route;
        Editor.IsVisible = route != null;
        if (route == null) return;
        RouteName.Text = route.Name;
        RouteEnabled.IsChecked = route.Enabled;
        RouteForward.IsChecked = route.RoutingEnabled;
        RouteAddress.Text = route.OutputAddress;
        RoutePort.Text = route.OutputPort.ToString();
        RoutePath.Text = route.AutostartPath;
        RouteArgs.Text = route.AutostartArgs;
        RouteClose.Text = route.AutocloseName;
        RouteWarnings.Text = string.Join("\n", route.Warnings(_router.Routes));
    }

    private Route Edited()
    {
        var route = _editing!.Clone();
        route.Name = (RouteName.Text ?? "").Trim();
        route.Enabled = RouteEnabled.IsChecked == true;
        route.RoutingEnabled = RouteForward.IsChecked == true;
        route.OutputAddress = (RouteAddress.Text ?? "").Trim();
        route.OutputPort = int.TryParse(RoutePort.Text ?? "", out var port) ? port : -1;
        route.AutostartPath = (RoutePath.Text ?? "").Trim().Trim('"');
        route.AutostartArgs = RouteArgs.Text ?? "";
        route.AutocloseName = (RouteClose.Text ?? "").Trim();
        return route;
    }

    /// <summary>Saves the editor if it differs from the route. False if that was not possible.</summary>
    private bool SaveEdits()
    {
        if (_editing == null) return true;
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
        if (route == _editing) return; // rebuilding the list for the shown route would repeat forever
        SaveEdits(); // switching routes keeps what was typed
        Dispatcher.UIThread.Post(() => FillList(route));
    }

    private void OnSaveRoute(object sender, RoutedEventArgs e)
    {
        InfoBar.IsVisible = false;
        if (!SaveEdits()) return;
        FillList(_editing);
        ShowInfo("Route saved.", "success");
    }

    private void AddRoute(Route template)
    {
        InfoBar.IsVisible = false;
        SaveEdits();
        try { FillList(_router.Add(template)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ShowError("Could not add the route: " + e.Message); }
    }

    private void OnNewRoute(object sender, RoutedEventArgs e) => AddRoute(new Route());

    private void OnAddPreset(object sender, RoutedEventArgs e)
    {
        if (PresetList.SelectedItem is Route preset) AddRoute(preset);
    }

    private async void OnBrowse(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose the app to start",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Programs") { Patterns = ["*.exe", "*.bat", "*.cmd", "*.lnk"] },
                new FilePickerFileType("All files") { Patterns = ["*"] },
            ],
        });
        if (files.Count == 0) return;
        var fileName = files[0].Path.LocalPath;
        // A path inside the router's folder is kept relative, so the folder can be moved.
        var relative = System.IO.Path.GetRelativePath(_engine.DataFolder, fileName);
        RoutePath.Text = relative.StartsWith("..") || System.IO.Path.IsPathRooted(relative) ? fileName : relative;
    }

    private void OnLaunch(object sender, RoutedEventArgs e)
    {
        if (!SaveEdits() || _editing == null) return;
        if (!_router.Apps.Launch(_editing)) ShowError("No app was started. See the Activity page.");
    }

    private void OnCloseApp(object sender, RoutedEventArgs e)
    {
        if (!SaveEdits() || _editing == null) return;
        if (_router.Apps.CloseByName(_editing.AutocloseName) == 0)
            ShowError("Nothing was closed. Enter the file name of a running app under \"Also close on exit\".");
    }

    private void OnAskDelete(object sender, RoutedEventArgs e)
    {
        if (_editing is not { } route) return;
        Ask("Delete this route?", $"\"{route.Name}\" is removed. This cannot be undone.", "Delete", () =>
        {
            try { _router.Delete(route); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowError("Could not delete: " + ex.Message); }
            FillList(null);
        });
    }

    // ---- settings ----

    private void FillSettings()
    {
        var c = _router.Config;
        ReceiveAddress.Text = c.ReceiveAddress;
        ReceivePort.Text = c.ReceivePort.ToString();
        WaitForVrc.IsChecked = c.WaitForVRChat;
        ToTray.IsChecked = c.MinimizeToTray;
    }

    private async void OnSaveSettings(object sender, RoutedEventArgs e)
    {
        var incoming = _router.Config.Clone();
        incoming.ReceiveAddress = (ReceiveAddress.Text ?? "").Trim();
        incoming.ReceivePort = int.TryParse(ReceivePort.Text ?? "", out var port) ? port : -1;
        incoming.WaitForVRChat = WaitForVrc.IsChecked == true;
        incoming.MinimizeToTray = ToTray.IsChecked == true;
        InfoBar.IsVisible = false;
        try
        {
            var errors = await _router.ApplyAsync(incoming);
            if (errors.Count > 0) ShowError(string.Join("\n", errors));
            else ShowInfo("Settings saved.", "success");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowError("Could not save: " + ex.Message); }
        Refresh();
    }

    // ---- SteamVR ----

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
        _engine.TrySteam(() => { on = _steam.AutostartEnabled(); known = true; });
        SteamNote.Text = !known ? "SteamVR could not be asked. See the Activity page."
            : on ? "VRCRouter starts together with SteamVR." : "VRCRouter does not start with SteamVR.";
        SteamOn.IsEnabled = !on;
        SteamOff.IsEnabled = on || !known;
    }

    private void SetSteam(bool enabled)
    {
        InfoBar.IsVisible = false;
        try { ShowInfo(_steam.SetAutostart(enabled), "success"); }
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
        if (!_router.Config.FirstLaunch || _router.ConfigDamaged || !SteamVr.Installed) return;
        _router.Config.FirstLaunch = false;
        try { _router.SaveConfig(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _engine.AddLog("Could not save: " + e.Message); }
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
        if (_router.Config.MinimizeToTray && _tray?.Show() == true)
        {
            Hide();
            Engine.TrimMemorySoon(() => !IsVisible);
        }
    }

    private void RestoreWindow()
    {
        Show();
        WindowState = _restoreState;
        Refresh();
        if (_startInTray) AskAboutSteamVr();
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
        Dialog.IsVisible = true;
        DialogCancel.UpdateLayout();
        DialogCancel.Focus();
    }

    private void CloseDialog()
    {
        _confirmed = null;
        Dialog.IsVisible = false;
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

    private void ShowError(string message) => ShowInfo(message, "error");

    private void ShowInfo(string message, string level)
    {
        InfoText.Text = message;
        InfoBar.Classes.Set("success", level == "success");
        InfoBar.Classes.Set("warning", level == "warning");
        InfoBar.Classes.Set("error", level == "error");
        InfoBar.IsVisible = true;
    }

    private void OnDismiss(object? sender, RoutedEventArgs e) => InfoBar.IsVisible = false;

    private void OnNavigate(object sender, SelectionChangedEventArgs e)
    {
        if (sender != Nav) return;
        SaveEdits();
        Control[] pages = [RouterPage, RoutesPage, SettingsPage, ActivityPage, AboutPage];
        for (var i = 0; i < pages.Length; i++)
            pages[i].IsVisible = i == Nav.SelectedIndex;
        if (Scroller != null) Scroller.Offset = new Vector(0, 0);
        if (Nav.SelectedIndex == 1 && _router != null) FillList(_editing);
        if (Nav.SelectedIndex == 4 && LicenseText.ItemsSource == null)
            LicenseText.ItemsSource = $"Notices\n\n{ReadText("NOTICE.txt")}\n\n{ReadText("LICENSE")}\n\n{ReadText("THIRD-PARTY-LICENSES.txt")}"
                .ReplaceLineEndings("\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
        if (Nav.SelectedIndex == 2)
        {
            ShowStartupState();
            if (!Program.SmokeTest) ShowSteamState();
        }
    }

    private static string ReadText(string name)
    {
        using var reader = new StreamReader(typeof(MainWindow).Assembly.GetManifestResourceStream(name)!);
        return reader.ReadToEnd();
    }

    private void OnOpenOriginal(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("https://github.com/valuef/VRCRouter") { UseShellExecute = true });

    private void OnOpenProject(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("https://github.com/LokiAnomaly/VRCRouter") { UseShellExecute = true });

    private void OnOpenData(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo(_engine.DataFolder) { UseShellExecute = true });
}
