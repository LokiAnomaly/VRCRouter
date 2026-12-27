using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace VRCRouter.Desktop;

/// <summary>A notification area icon with a small menu, using the Windows shell API directly.</summary>
public sealed class TrayIcon : IDisposable
{
    public sealed record Item(string Text, Action Run);

    private const int CallbackMessage = 0x8001; // WM_APP + 1
    private const int LeftButtonUp = 0x202, RightButtonUp = 0x205;
    private const int Add = 0, Delete = 2;

    private readonly Action _open;
    private readonly Func<IReadOnlyList<Item>> _menu;
    private readonly HwndSource _source;
    private readonly int _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private NotifyIconData _data;
    private bool _visible;

    public TrayIcon(Window window, string tooltip, Action open, Func<IReadOnlyList<Item>> menu)
    {
        _open = open;
        _menu = menu;
        var handle = new WindowInteropHelper(window).EnsureHandle();
        _source = HwndSource.FromHwnd(handle)!;
        _source.AddHook(Hook);

        var icons = new IntPtr[1];
        ExtractIconEx(Environment.ProcessPath!, 0, null, icons, 1); // the small icon of the .exe
        _data = new NotifyIconData
        {
            Size = Marshal.SizeOf<NotifyIconData>(),
            Window = handle,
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
    public bool Show() => _visible = _visible || ShellNotifyIcon(Add, ref _data);

    public void Hide()
    {
        if (_visible) ShellNotifyIcon(Delete, ref _data);
        _visible = false;
    }

    public void Dispose()
    {
        Hide();
        _source.RemoveHook(Hook);
    }

    private IntPtr Hook(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == CallbackMessage)
        {
            var mouse = (int)(lParam.ToInt64() & 0xFFFF);
            if (mouse == LeftButtonUp) _open();
            else if (mouse == RightButtonUp) ShowMenu(window);
            handled = true;
        }
        else if (message == _taskbarCreated && _visible) // Explorer restarted
        {
            ShellNotifyIcon(Add, ref _data);
        }
        return IntPtr.Zero;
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
