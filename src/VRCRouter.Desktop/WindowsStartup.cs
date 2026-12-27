using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace VRCRouter.Desktop;

/// <summary>Registers the watcher to start when the user signs in to Windows.</summary>
public static class WindowsStartup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "VRCRouterWatcher";
    private const string WindowClass = "LokiAnomaly.VRCRouter.Watcher"; // see watcher.c

    private static string WatcherPath => Path.Combine(AppContext.BaseDirectory, "VRCRouterWatcher.exe");
    private static string Command => $"\"{WatcherPath}\"";

    public static bool Available => File.Exists(WatcherPath);

    public static bool Enabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) != null;
        }
    }

    /// <summary>Also starts or stops the watcher right away.</summary>
    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
        {
            key.SetValue(ValueName, Command);
            using var watcher = Process.Start(new ProcessStartInfo(WatcherPath) { UseShellExecute = true });
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
            var window = FindWindow(WindowClass, null);
            if (window != IntPtr.Zero) PostMessage(window, 0x10, IntPtr.Zero, IntPtr.Zero); // WM_CLOSE
        }
    }

    /// <summary>If the program was moved, points the entry at the new place.</summary>
    public static void FollowMovedProgram()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (key?.GetValue(ValueName) is string value && value != Command && Available) key.SetValue(ValueName, Command);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "FindWindowW")]
    private static extern IntPtr FindWindow(string className, string? title);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
}
