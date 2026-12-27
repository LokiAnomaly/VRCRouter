using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace VRCRouter;

public enum RouterState { Stopped, WaitingForVRChat, Running, Failed }

/// <summary>
/// Owns the config, routes, forwarder and started apps. Has no UI types. Call it from one thread;
/// only <see cref="Logged"/> can be raised from another one.
/// </summary>
public sealed class RouterController : IDisposable
{
    private readonly string _configPath;
    private readonly RouteStore _store;
    private readonly Func<bool> _isVRChatRunning;
    private Forwarder? _forwarder;
    private CancellationTokenSource? _starting;
    private bool _appsStarted;

    public RouterConfig Config { get; private set; } = new();
    public List<Route> Routes { get; private set; } = new();
    public AppLauncher Apps { get; }
    public RouterState State { get; private set; } = RouterState.Stopped;
    public string? Error { get; private set; }
    /// <summary>Files that could not be read at startup.</summary>
    public List<string> Problems { get; } = new();
    public bool ConfigDamaged { get; private set; }
    public Forwarder? Forwarder => _forwarder;

    public event Action<string>? Logged;

    public RouterController(string folder, Func<bool>? isVRChatRunning = null)
    {
        _configPath = Path.Combine(folder, "vrcrouter.json");
        _store = new RouteStore(Path.Combine(folder, "routes"));
        _isVRChatRunning = isVRChatRunning ?? VRChatIsRunning;
        Apps = new AppLauncher(folder, Log);

        if (File.Exists(_configPath))
        {
            try
            {
                Config = JsonFile.Read<RouterConfig>(_configPath);
                Config.ReceiveAddress ??= "";
            }
            catch (InvalidDataException e)
            {
                ConfigDamaged = true;
                Problems.Add(e.Message + " Default settings are used; the file is only replaced if you save settings.");
            }
        }
        var (routes, problems) = _store.Load();
        Routes = routes;
        Problems.AddRange(problems);
    }

    private static bool VRChatIsRunning()
    {
        var found = Process.GetProcessesByName("VRChat");
        foreach (var p in found) p.Dispose();
        return found.Length > 0;
    }

    private void Log(string message) => Logged?.Invoke(message);

    /// <summary>Waits for VRChat if configured, starts the apps (once), then forwards.</summary>
    public async Task StartAsync(bool skipWait = false)
    {
        Stop();
        var cancel = _starting = new CancellationTokenSource();
        Error = null;

        if (Config.WaitForVRChat && !skipWait && !_isVRChatRunning())
        {
            State = RouterState.WaitingForVRChat;
            Log("Waiting for VRChat to start");
            try
            {
                while (!_isVRChatRunning()) await Task.Delay(1000, cancel.Token);
            }
            catch (OperationCanceledException) { return; }
            Log("VRChat found");
        }
        if (cancel.IsCancellationRequested) return;

        var problems = Config.Validate();
        if (problems.Count > 0) { Fail(string.Join(" ", problems)); return; }
        try
        {
            _forwarder = new Forwarder(new IPEndPoint(IPAddress.Parse(Config.ReceiveAddress), Config.ReceivePort));
        }
        catch (SocketException e)
        {
            Fail(e.SocketErrorCode == SocketError.AddressAlreadyInUse
                ? $"Port {Config.ReceivePort} is already in use. Close other OSC programs (also the old VRCRouter), then press Start."
                : $"Could not listen on {Config.ReceiveAddress}:{Config.ReceivePort}. {e.Message}");
            return;
        }
        _forwarder.Error += Log;

        if (!_appsStarted)
        {
            _appsStarted = true;
            foreach (var route in Routes.Where(r => r.Enabled)) Apps.Launch(route);
        }
        _forwarder.Start(BuildTargets());
        State = RouterState.Running;
        Log($"Routing from {Config.ReceiveAddress}:{Config.ReceivePort} to {_forwarder.Targets.Count} target(s)");
    }

    public void Stop()
    {
        _starting?.Cancel();
        _starting = null;
        _forwarder?.Dispose();
        _forwarder = null;
        State = RouterState.Stopped;
    }

    private void Fail(string message)
    {
        Error = message;
        State = RouterState.Failed;
        Log(message);
    }

    private IEnumerable<Forwarder.Target> BuildTargets()
    {
        var old = _forwarder?.Targets ?? [];
        foreach (var route in Routes.Where(r => r.Enabled && r.RoutingEnabled))
        {
            var errors = route.Validate(Config);
            if (errors.Count > 0) { Log($"{route.Name}: {string.Join(" ", errors)}"); continue; }
            var endpoint = new IPEndPoint(IPAddress.Parse(route.OutputAddress), route.OutputPort);
            // Keep the packet count of a target that did not change.
            yield return old.FirstOrDefault(t => t.Name == route.Name && t.EndPoint.Equals(endpoint))
                         ?? new Forwarder.Target(route.Name, endpoint);
        }
    }

    private void RoutesChanged() => _forwarder?.SetTargets(BuildTargets().ToArray());

    /// <summary>Adds a route under a free name, on a port no other route uses.</summary>
    public Route Add(Route template)
    {
        var route = template.Clone();
        var baseName = string.IsNullOrWhiteSpace(route.Name) ? "New route" : route.Name;
        route.Name = baseName;
        for (var i = 2; _store.CheckNewName(route.Name) != null; i++)
        {
            if (i > 1000) throw new IOException("No free route name.");
            route.Name = $"{baseName} {i}";
        }
        while (Routes.Any(r => r.OutputPort == route.OutputPort) || route.OutputPort == Config.ReceivePort) route.OutputPort++;
        _store.Save(route);
        Routes.Add(route);
        RoutesChanged();
        return route;
    }

    /// <summary>Saves an edited copy over a route, renaming its file if the name changed. Returns problems.</summary>
    public IReadOnlyList<string> Update(Route current, Route edited)
    {
        var errors = edited.Validate(Config).ToList();
        if (edited.Name != current.Name && !edited.Name.Equals(current.Name, StringComparison.OrdinalIgnoreCase)
            && _store.CheckNewName(edited.Name) is { } nameError) errors.Add(nameError);
        if (errors.Count > 0) return errors;

        var index = Routes.IndexOf(current);
        if (edited.Name != current.Name) _store.Rename(current, edited.Name);
        _store.Save(edited);
        Routes[index] = edited;
        RoutesChanged();
        return errors;
    }

    public void Delete(Route route)
    {
        _store.Delete(route);
        Routes.Remove(route);
        RoutesChanged();
    }

    /// <summary>Validates and saves settings. A running router is restarted if the address or port changed.</summary>
    public async Task<IReadOnlyList<string>> ApplyAsync(RouterConfig incoming)
    {
        var errors = incoming.Validate();
        if (errors.Count > 0) return errors;
        var restart = State == RouterState.Failed
            || (State == RouterState.Running && (incoming.ReceiveAddress != Config.ReceiveAddress || incoming.ReceivePort != Config.ReceivePort));
        Config = incoming;
        SaveConfig();
        if (restart) await StartAsync(skipWait: true);
        return errors;
    }

    public void SaveConfig() => JsonFile.Write(_configPath, Config);

    /// <summary>Stops routing and closes the apps, for when the router exits.</summary>
    public void Shutdown()
    {
        var wasStarted = _appsStarted;
        Stop();
        // Do not close apps that a router which never got going had nothing to do with.
        if (wasStarted) Apps.CloseAll(Routes);
        _appsStarted = false;
    }

    public void Dispose() => Stop();
}
