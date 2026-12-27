using System.Net;
using System.Text.Json.Serialization;

namespace VRCRouter;

/// <summary>vrcrouter.json. The first five keys are those of the original VRCRouter.</summary>
public sealed class RouterConfig
{
    [JsonPropertyName("version")] public int Version { get; set; } = 1;
    [JsonPropertyName("receive_address")] public string ReceiveAddress { get; set; } = "127.0.0.1";
    [JsonPropertyName("receive_port")] public int ReceivePort { get; set; } = 9001;
    [JsonPropertyName("wait_for_vrchat")] public bool WaitForVRChat { get; set; } = true;
    [JsonPropertyName("config_first_launch")] public bool FirstLaunch { get; set; } = true;
    [JsonPropertyName("minimize_to_tray")] public bool MinimizeToTray { get; set; } = true;

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (!IPAddress.TryParse(ReceiveAddress, out _)) errors.Add($"'{ReceiveAddress}' is not a valid receive IP address.");
        if (ReceivePort is < 1 or > 65535) errors.Add("Receive port must be 1-65535.");
        return errors;
    }

    public RouterConfig Clone() => (RouterConfig)MemberwiseClone();
}

/// <summary>One file in the routes folder. The file name is the route's name.</summary>
public sealed class Route
{
    [JsonPropertyName("version")] public int Version { get; set; } = 1;
    [JsonIgnore] public string Name { get; set; } = "";
    [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;
    [JsonPropertyName("routing_enabled")] public bool RoutingEnabled { get; set; } = true;
    [JsonPropertyName("output-address")] public string OutputAddress { get; set; } = "127.0.0.1";
    [JsonPropertyName("output-port")] public int OutputPort { get; set; } = 9002;
    [JsonPropertyName("autostart-path")] public string AutostartPath { get; set; } = "";
    [JsonPropertyName("autostart-args")] public string AutostartArgs { get; set; } = "";
    [JsonPropertyName("autoclose-executable-name")] public string AutocloseName { get; set; } = "";

    public Route Clone() => (Route)MemberwiseClone();

    /// <summary>Replaces {output-address} and {output-port}. Other braces are left as they are.</summary>
    public string FormatArgs() => (AutostartArgs ?? "")
        .Replace("{output-address}", OutputAddress)
        .Replace("{output-port}", OutputPort.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public IReadOnlyList<string> Validate(RouterConfig config)
    {
        var errors = new List<string>();
        if (!RoutingEnabled) return errors;
        if (!IPAddress.TryParse(OutputAddress, out var ip)) errors.Add($"'{OutputAddress}' is not a valid IP address.");
        if (OutputPort is < 1 or > 65535) errors.Add("Port must be 1-65535.");
        else if (ip != null && SendsToItself(ip, config))
            errors.Add($"Port {OutputPort} is where the router itself listens. Forwarding there would loop forever.");
        return errors;
    }

    private bool SendsToItself(IPAddress target, RouterConfig config)
    {
        if (OutputPort != config.ReceivePort || !IPAddress.TryParse(config.ReceiveAddress, out var listen)) return false;
        return target.Equals(listen) || (IPAddress.IsLoopback(target) && (IPAddress.IsLoopback(listen) || listen.Equals(IPAddress.Any)));
    }

    /// <summary>Settings that work but are probably a mistake.</summary>
    public IReadOnlyList<string> Warnings(IEnumerable<Route> others)
    {
        var warnings = new List<string>();
        if (!RoutingEnabled) return warnings;
        if (OutputPort == 9000) warnings.Add("Port 9000 is where VRChat receives data. Use another port unless you changed VRChat's ports.");
        if (OutputPort == 9001) warnings.Add("Port 9001 is where VRChat sends data. Use another port unless you changed VRChat's ports.");
        var clash = others.FirstOrDefault(o => o.Enabled && o.RoutingEnabled && o.OutputPort == OutputPort
            && o.OutputAddress == OutputAddress && !o.Name.Equals(Name, StringComparison.OrdinalIgnoreCase));
        if (clash != null) warnings.Add($"Route \"{clash.Name}\" already sends to this address and port.");
        return warnings;
    }
}

/// <summary>Ready-made routes, taken from the presets of the original VRCRouter.</summary>
public static class Presets
{
    private const string Explorer = @"C:\windows\explorer.exe";

    public static IReadOnlyList<Route> All() => new Route[]
    {
        new() { Name = "Boop Counter", OutputPort = 9002 },
        new() { Name = "VRCFaceTracking 5.2.3.0", OutputPort = 9023, AutostartPath = Explorer, AutocloseName = "VRCFaceTracking.exe",
                AutostartArgs = @"shell:appsFolder\96ba052f-0948-44d8-86c4-a0212e4ae047_4s4k90pjvq32p!App" },
        new() { Name = "VRCFaceTracking 5.1.1.0", OutputPort = 9023, AutostartPath = Explorer, AutocloseName = "VRCFaceTracking.exe",
                AutostartArgs = @"shell:appsFolder\96ba052f-0948-44d8-86c4-a0212e4ae047_d7rcq4vxghz0r!App" },
    };
}
