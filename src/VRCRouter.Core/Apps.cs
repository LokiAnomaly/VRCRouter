using System.ComponentModel;
using System.Diagnostics;

namespace VRCRouter;

/// <summary>Starts the apps of routes and closes them again, including their child processes.</summary>
public sealed class AppLauncher
{
    private readonly List<Process> _started = new();
    private readonly string _baseFolder;
    private readonly Action<string> _log;

    public AppLauncher(string baseFolder, Action<string> log) { _baseFolder = baseFolder; _log = log; }

    /// <summary>A relative autostart path is relative to the router's folder.</summary>
    public string FullPath(string path) => Path.GetFullPath(path, _baseFolder);

    public bool Launch(Route route)
    {
        if (string.IsNullOrWhiteSpace(route.AutostartPath)) return false;
        try
        {
            var path = FullPath(route.AutostartPath);
            var process = Process.Start(new ProcessStartInfo(path)
            {
                Arguments = route.FormatArgs(),
                WorkingDirectory = Path.GetDirectoryName(path) ?? _baseFolder,
                UseShellExecute = true,
            });
            if (process != null) _started.Add(process);
            _log($"Started {Path.GetFileName(path)} for {route.Name}");
            return true;
        }
        catch (Exception e) when (e is Win32Exception or IOException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            _log($"Could not start the app of {route.Name}: {e.Message}");
            return false;
        }
    }

    // Closing these would break the desktop, VR or the router itself.
    private static readonly string[] Protected = ["explorer", "vrchat", "vrserver", "vrmonitor", "steam", "svchost", "csrss", "winlogon", "dwm"];

    public static bool IsProtected(string processName) => Protected.Contains(processName, StringComparer.OrdinalIgnoreCase);

    /// <summary>Closes every process with this executable name. Returns how many were closed.</summary>
    public int CloseByName(string executableName)
    {
        var name = executableName.Trim();
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        if (name.Length == 0) return 0;
        if (IsProtected(name)) { _log($"Not closing {name}: it is needed by Windows, Steam or VRChat."); return 0; }
        var closed = 0;
        foreach (var process in Process.GetProcessesByName(name))
            using (process)
                if (process.Id != Environment.ProcessId && Kill(process)) closed++;
        if (closed > 0) _log($"Closed {executableName}");
        return closed;
    }

    /// <summary>Closes the autoclose apps of the enabled routes and everything this router started.</summary>
    public void CloseAll(IEnumerable<Route> routes)
    {
        foreach (var route in routes.Where(r => r.Enabled)) CloseByName(route.AutocloseName);
        foreach (var process in _started)
            using (process)
            {
                try { if (!IsProtected(process.ProcessName)) Kill(process); }
                catch (InvalidOperationException) { } // already gone
            }
        _started.Clear();
    }

    private bool Kill(Process process)
    {
        try
        {
            if (process.HasExited) return false;
            process.Kill(entireProcessTree: true);
            return true;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException or AggregateException)
        {
            _log("Could not close an app: " + e.Message);
            return false;
        }
    }
}
