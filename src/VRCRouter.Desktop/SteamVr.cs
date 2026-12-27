using System.IO;
using System.Text;
using System.Text.Json;
using Valve.VR;

namespace VRCRouter.Desktop;

/// <summary>SteamVR autostart, and noticing when SteamVR closes.</summary>
public sealed class SteamVr : IDisposable
{
    private const string AppKey = "lokianomaly.vrcrouter";
    private const string OriginalAppKey = "valuefactory.lvrcoscr";

    private CVRSystem? _system;

    private static string ManifestPath => Path.Combine(AppContext.BaseDirectory, "manifest.vrmanifest");

    public bool Connected => _system != null;

    public static bool Installed
    {
        get
        {
            try { return OpenVR.IsRuntimeInstalled(); }
            catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException) { return false; }
        }
    }

    /// <summary>Attaches to SteamVR if it is running. This never starts SteamVR.</summary>
    public void TryConnect()
    {
        if (_system != null || !Installed) return;
        var error = EVRInitError.None;
        var system = OpenVR.Init(ref error, EVRApplicationType.VRApplication_Background);
        if (error == EVRInitError.None) _system = system;
    }

    /// <summary>True once SteamVR asks applications to quit.</summary>
    public bool QuitRequested()
    {
        if (_system == null) return false;
        var ev = new VREvent_t();
        var size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<VREvent_t>();
        while (_system.PollNextEvent(ref ev, size))
            if (ev.eventType == (uint)EVREventType.VREvent_Quit)
            {
                _system.AcknowledgeQuit_Exiting();
                return true;
            }
        return false;
    }

    private T WithApplications<T>(Func<CVRApplications, T> use)
    {
        if (_system != null) return use(OpenVR.Applications);
        var error = EVRInitError.None;
        OpenVR.Init(ref error, EVRApplicationType.VRApplication_Utility);
        if (error != EVRInitError.None) throw new InvalidOperationException("SteamVR: " + OpenVR.GetStringForHmdError(error));
        try { return use(OpenVR.Applications); }
        finally { OpenVR.Shutdown(); }
    }

    public bool AutostartEnabled() =>
        WithApplications(apps => apps.IsApplicationInstalled(AppKey) && apps.GetApplicationAutoLaunch(AppKey));

    /// <summary>Returns a message for the user. Throws InvalidOperationException if SteamVR refuses.</summary>
    public string SetAutostart(bool enabled) => WithApplications(apps =>
    {
        if (!enabled)
        {
            if (apps.IsApplicationInstalled(AppKey)) Check(apps.SetApplicationAutoLaunch(AppKey, false));
            return "VRCRouter no longer starts with SteamVR.";
        }

        Register(apps);
        Check(apps.SetApplicationAutoLaunch(AppKey, true));
        // Two routers would fight over the same port.
        if (apps.IsApplicationInstalled(OriginalAppKey) && apps.GetApplicationAutoLaunch(OriginalAppKey))
        {
            Check(apps.SetApplicationAutoLaunch(OriginalAppKey, false));
            return "VRCRouter now starts with SteamVR. Autostart of the old VRCRouter was turned off.";
        }
        return "VRCRouter now starts with SteamVR.";
    });

    /// <summary>If the program was moved, points SteamVR at the new place.</summary>
    public void FollowMovedProgram()
    {
        if (_system == null) return;
        var apps = OpenVR.Applications;
        if (!apps.IsApplicationInstalled(AppKey)) return;
        var error = EVRApplicationError.None;
        var path = new StringBuilder(1024);
        apps.GetApplicationPropertyString(AppKey, EVRApplicationProperty.BinaryPath_String, path, 1024, ref error);
        if (error != EVRApplicationError.None || path.ToString().Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return;

        var autostart = apps.GetApplicationAutoLaunch(AppKey);
        var folder = Path.GetDirectoryName(path.ToString());
        if (folder != null) apps.RemoveApplicationManifest(Path.Combine(folder, "manifest.vrmanifest"));
        Register(apps);
        Check(apps.SetApplicationAutoLaunch(AppKey, autostart));
    }

    private static void Register(CVRApplications apps)
    {
        var manifest = new
        {
            source = "builtin",
            applications = new[]
            {
                new
                {
                    app_key = AppKey,
                    launch_type = "binary",
                    binary_path_windows = Path.GetFileName(Environment.ProcessPath),
                    arguments = "--steamvr",
                    is_dashboard_overlay = true,
                    strings = new { en_us = new { name = "VRCRouter", description = "OSC router for VRChat" } },
                },
            },
        };
        File.WriteAllText(ManifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
        Check(apps.AddApplicationManifest(ManifestPath, false));
    }

    private static void Check(EVRApplicationError error)
    {
        if (error != EVRApplicationError.None) throw new InvalidOperationException("SteamVR: " + error);
    }

    public void Dispose()
    {
        if (_system == null) return;
        _system = null;
        OpenVR.Shutdown();
    }
}
