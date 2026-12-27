/*
 * VRCRouter watcher: a tray icon that waits for VRChat and then starts VRCRouter.
 * Plain Win32, so that it needs next to no memory while waiting. No .NET involved.
 *
 * Copyright (C) 2026 Loki (LokiAnomaly). GPL-3.0-or-later.
 */
#include <windows.h>
#include <shellapi.h>
#include <tlhelp32.h>
#include <wchar.h>

#define CLASS_NAME     L"LokiAnomaly.VRCRouter.Watcher"
#define WATCHER_MUTEX  L"Local\\LokiAnomaly.VRCRouter.Watcher"
#define ROUTER_MUTEX   L"Local\\LokiAnomaly.VRCRouter"  /* held by the router, see App.xaml.cs */
#define ROUTER_EXE     L"VRCRouter.exe"
#define TRAY_MESSAGE   (WM_APP + 1)
#define POLL_TIMER     1
#define MENU_OPEN      1
#define MENU_EXIT      2
#define PATH_CHARS     2048

static NOTIFYICONDATAW icon;
static BOOL icon_shown;
static BOOL vrchat_was_running;
static UINT taskbar_created;

static BOOL process_running(const wchar_t *name) {
    HANDLE snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (snapshot == INVALID_HANDLE_VALUE) return FALSE;
    PROCESSENTRY32W entry = { .dwSize = sizeof(entry) };
    BOOL found = FALSE;
    for (BOOL more = Process32FirstW(snapshot, &entry); more && !found; more = Process32NextW(snapshot, &entry))
        found = _wcsicmp(entry.szExeFile, name) == 0;
    CloseHandle(snapshot);
    return found;
}

static BOOL router_running(void) {
    HANDLE mutex = OpenMutexW(SYNCHRONIZE, FALSE, ROUTER_MUTEX);
    if (!mutex) return FALSE;
    CloseHandle(mutex);
    return TRUE;
}

static void trim_memory(void) {
    SetProcessWorkingSetSize(GetCurrentProcess(), (SIZE_T)-1, (SIZE_T)-1);
}

/* Starts the router that lies next to this program. */
static BOOL start_router(const wchar_t *arguments) {
    wchar_t folder[PATH_CHARS];
    DWORD length = GetModuleFileNameW(NULL, folder, PATH_CHARS);
    if (length == 0 || length >= PATH_CHARS) return FALSE;
    wchar_t *slash = wcsrchr(folder, L'\\');
    if (!slash) return FALSE;
    *slash = 0;

    wchar_t command[PATH_CHARS + 64];
    if (_snwprintf(command, PATH_CHARS + 64, L"\"%ls\\%ls\"%ls", folder, ROUTER_EXE, arguments) < 0) return FALSE;
    command[PATH_CHARS + 63] = 0;

    STARTUPINFOW startup = { .cb = sizeof(startup) };
    PROCESS_INFORMATION process;
    if (!CreateProcessW(NULL, command, NULL, NULL, FALSE, 0, NULL, folder, &startup, &process)) return FALSE;
    CloseHandle(process.hThread);
    CloseHandle(process.hProcess);
    return TRUE;
}

/* The icon is hidden while the router runs, so that there is only ever one. */
static void show_icon(BOOL show) {
    if (show == icon_shown) return;
    if (show) icon_shown = Shell_NotifyIconW(NIM_ADD, &icon);
    else { Shell_NotifyIconW(NIM_DELETE, &icon); icon_shown = FALSE; }
}

static void poll(void) {
    BOOL vrchat = process_running(L"VRChat.exe");
    BOOL router = router_running();
    /* Only when VRChat appears: closing the router by hand must not bring it back. */
    if (vrchat && !vrchat_was_running && !router) router = start_router(L" --watcher");
    vrchat_was_running = vrchat;
    show_icon(!router);
}

static void open_router(HWND window) {
    if (!router_running() && !start_router(L""))
        MessageBoxW(window, L"VRCRouter.exe was not found next to the watcher.", L"VRCRouter", MB_ICONWARNING);
}

static void show_menu(HWND window) {
    HMENU menu = CreatePopupMenu();
    AppendMenuW(menu, MF_STRING, MENU_OPEN, L"Open VRCRouter");
    AppendMenuW(menu, MF_STRING, MENU_EXIT, L"Stop waiting for VRChat");
    POINT at;
    GetCursorPos(&at);
    SetForegroundWindow(window);
    int chosen = TrackPopupMenu(menu, TPM_RETURNCMD | TPM_NONOTIFY | TPM_RIGHTBUTTON, at.x, at.y, 0, window, NULL);
    PostMessageW(window, WM_NULL, 0, 0);
    DestroyMenu(menu);
    if (chosen == MENU_OPEN) open_router(window);
    if (chosen == MENU_EXIT) DestroyWindow(window);
    trim_memory();
}

static LRESULT CALLBACK window_proc(HWND window, UINT message, WPARAM wparam, LPARAM lparam) {
    if (message == taskbar_created && icon_shown) { Shell_NotifyIconW(NIM_ADD, &icon); return 0; }
    switch (message) {
    case WM_TIMER:
        poll();
        return 0;
    case TRAY_MESSAGE:
        if (LOWORD(lparam) == WM_LBUTTONUP) open_router(window);
        else if (LOWORD(lparam) == WM_RBUTTONUP) show_menu(window);
        return 0;
    case WM_DESTROY:
        show_icon(FALSE);
        PostQuitMessage(0);
        return 0;
    }
    return DefWindowProcW(window, message, wparam, lparam);
}

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE previous, PWSTR command_line, int show) {
    (void)previous; (void)command_line; (void)show;
    CreateMutexW(NULL, TRUE, WATCHER_MUTEX);
    if (GetLastError() == ERROR_ALREADY_EXISTS) return 0;

    WNDCLASSW window_class = { .lpfnWndProc = window_proc, .hInstance = instance, .lpszClassName = CLASS_NAME };
    RegisterClassW(&window_class);
    /* A hidden top-level window: message-only windows do not hear that Explorer restarted. */
    HWND window = CreateWindowExW(0, CLASS_NAME, L"VRCRouter watcher", 0, 0, 0, 0, 0, NULL, NULL, instance, NULL);
    if (!window) return 1;
    taskbar_created = RegisterWindowMessageW(L"TaskbarCreated");

    icon.cbSize = sizeof(icon);
    icon.hWnd = window;
    icon.uID = 1;
    icon.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
    icon.uCallbackMessage = TRAY_MESSAGE;
    icon.hIcon = (HICON)LoadImageW(instance, MAKEINTRESOURCEW(1), IMAGE_ICON,
                                   GetSystemMetrics(SM_CXSMICON), GetSystemMetrics(SM_CYSMICON), 0);
    if (!icon.hIcon) icon.hIcon = LoadIconW(NULL, (LPCWSTR)IDI_APPLICATION);
    wcscpy(icon.szTip, L"VRCRouter: waiting for VRChat");

    poll();
    SetTimer(window, POLL_TIMER, 2000, NULL);
    trim_memory();

    MSG message;
    while (GetMessageW(&message, NULL, 0, 0) > 0) {
        TranslateMessage(&message);
        DispatchMessageW(&message);
    }
    return 0;
}
