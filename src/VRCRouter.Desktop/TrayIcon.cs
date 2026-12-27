using System.Runtime.InteropServices;
using System.Runtime.ExceptionServices;
using System.Windows.Threading;

namespace VRCRouter.Desktop;

/// <summary>
/// A notification area icon with a small menu, using the Windows API directly. It has a hidden window
/// of its own, so that it works without any of the .NET window parts.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    public sealed record Item(string Text, Action Run);

    private const int CallbackMessage = 0x8001; // WM_APP + 1
    private const int LeftButtonUp = 0x202, RightButtonUp = 0x205;
    private const int Add = 0, Delete = 2;

    private readonly Action _open;
    private readonly Func<IReadOnlyList<Item>> _menu;
    private readonly WndProc _proc; // kept here so that it is not collected while Windows uses it
    private readonly string _className = "LokiAnomaly.VRCRouter.Tray." + Guid.NewGuid().ToString("N");
    private readonly IntPtr _window;
    private readonly int _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private NotifyIconData _data;
    private bool _visible;

    public TrayIcon(string tooltip, Action open, Func<IReadOnlyList<Item>> menu)
    {
        _open = open;
        _menu = menu;
        _proc = Handle;
        var instance = GetModuleHandle(null);
        var type = new WindowClass { Proc = _proc, Instance = instance, ClassName = _className };
        RegisterClass(ref type);
        // A hidden top-level window: message-only windows do not hear that Explorer restarted.
        _window = CreateWindowEx(0, _className, "VRCRouter tray", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);

        var icons = new IntPtr[1];
        ExtractIconEx(Environment.ProcessPath!, 0, null, icons, 1); // the small icon of the .exe
        _data = new NotifyIconData
        {
            Size = Marshal.SizeOf<NotifyIconData>(),
            Window = _window,
            Id = 1,
            Flags = 1 | 2 | 4, // message, icon, tooltip
            CallbackMessage = CallbackMessage,
            Icon = icons[0] != IntPtr.Zero ? icons[0] : LoadIcon(IntPtr.Zero, (IntPtr)32512),
            Tip = tooltip,
            Info = "",
            InfoTitle = "",
        };
    }

    /// <summary>False if Windows did not accept the icon.</summary>
    public bool Show() => _visible = _visible || (_window != IntPtr.Zero && ShellNotifyIcon(Add, ref _data));

    public void Hide()
    {
        if (_visible) ShellNotifyIcon(Delete, ref _data);
        _visible = false;
    }

    public void Dispose()
    {
        Hide();
        DestroyWindow(_window);
        UnregisterClass(_className, GetModuleHandle(null));
    }

    private IntPtr Handle(IntPtr window, int message, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (message == CallbackMessage)
            {
                var mouse = (int)(lParam.ToInt64() & 0xFFFF);
                if (mouse == LeftButtonUp) _open();
                else if (mouse == RightButtonUp) ShowMenu(window);
                return IntPtr.Zero;
            }
            if (message == _taskbarCreated && _visible) ShellNotifyIcon(Add, ref _data); // Explorer restarted
        }
        catch (Exception e)
        {
            // Must not travel back into Windows; raise it again where it can be handled.
            var caught = ExceptionDispatchInfo.Capture(e);
            Dispatcher.CurrentDispatcher.BeginInvoke(() => caught.Throw());
        }
        return DefWindowProc(window, message, wParam, lParam);
    }

    private void ShowMenu(IntPtr window)
    {
        var items = _menu();
        var menu = CreatePopupMenu();
        for (var i = 0; i < items.Count; i++) AppendMenu(menu, 0, i + 1, items[i].Text);
        GetCursorPos(out var at);
        SetForegroundWindow(window); // so that the menu closes when clicking elsewhere
        var chosen = TrackPopupMenu(menu, 0x100 | 0x80 | 0x2, at.X, at.Y, 0, window, IntPtr.Zero);
        PostMessage(window, 0, IntPtr.Zero, IntPtr.Zero);
        DestroyMenu(menu);
        if (chosen > 0 && chosen <= items.Count) items[chosen - 1].Run();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int Size;
        public IntPtr Window;
        public int Id;
        public int Flags;
        public int CallbackMessage;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public int State;
        public int StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public int Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public int InfoFlags;
        public Guid Item_;
        public IntPtr BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point_ { public int X; public int Y; }

    private delegate IntPtr WndProc(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public int Style;
        public WndProc Proc;
        public int ClassExtra;
        public int WindowExtra;
        public IntPtr Instance;
        public IntPtr Icon;
        public IntPtr Cursor;
        public IntPtr Background;
        public string? MenuName;
        public string ClassName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetModuleHandleW")]
    private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterClassW")]
    private static extern ushort RegisterClass(ref WindowClass type);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "UnregisterClassW")]
    private static extern bool UnregisterClass(string className, IntPtr instance);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateWindowExW")]
    private static extern IntPtr CreateWindowEx(int exStyle, string className, string title, int style, int x, int y,
        int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr window);
    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static extern IntPtr DefWindowProc(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW")]
    private static extern bool ShellNotifyIcon(int message, ref NotifyIconData data);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "ExtractIconExW")]
    private static extern int ExtractIconEx(string file, int index, IntPtr[]? large, IntPtr[] small, int count);
    [DllImport("user32.dll", EntryPoint = "LoadIconW")]
    private static extern IntPtr LoadIcon(IntPtr instance, IntPtr name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterWindowMessageW")]
    private static extern int RegisterWindowMessage(string name);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "AppendMenuW")]
    private static extern bool AppendMenu(IntPtr menu, int flags, nint id, string text);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point_ point);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")]
    private static extern int TrackPopupMenu(IntPtr menu, int flags, int x, int y, int reserved, IntPtr window, IntPtr rect);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
}
