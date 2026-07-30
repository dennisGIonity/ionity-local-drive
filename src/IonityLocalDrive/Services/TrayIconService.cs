using System.Runtime.InteropServices;
using System.Text;
using IonityLocalDrive.Api;

namespace IonityLocalDrive.Services;

/// <summary>
/// Windows system-tray icon for the host — pure Win32, no WinForms/WPF payload.
///
///   Tooltip          : live pairing code + address
///   Double-click     : open the drive in the browser
///   Right-click menu : pairing code (click to copy), open drive, hide/show console, exit
///
/// The console window can be minimised to the tray and restored at any time.
/// No-ops on Linux/macOS and when no interactive window station is available.
/// </summary>
public sealed class TrayIconService : IHostedService
{
    private readonly PairingService _pairing;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ILogger<TrayIconService> _log;
    private Thread? _thread;
    private nint _hwnd;
    private nint _menu;
    private string _code = "";
    private bool _consoleHidden;

    private const int WM_APP_TRAY = 0x8000 + 1;
    private const int WM_COMMAND = 0x0111;
    private const int WM_DESTROY = 0x0002;
    private const int WM_TIMER = 0x0113;
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_RBUTTONUP = 0x0205;
    private const int ID_OPEN = 101, ID_CODE = 102, ID_CONSOLE = 103, ID_EXIT = 104;

    public TrayIconService(PairingService pairing, IHostApplicationLifetime lifetime, ILogger<TrayIconService> log)
    {
        _pairing = pairing;
        _lifetime = lifetime;
        _log = log;
    }

    public Task StartAsync(CancellationToken _)
    {
        if (!OperatingSystem.IsWindows() || GetConsoleWindow() == 0) return Task.CompletedTask;
        _thread = new Thread(RunMessageLoop) { IsBackground = true, Name = "IonityTray" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken _)
    {
        if (_hwnd != 0) PostMessage(_hwnd, WM_DESTROY, 0, 0);
        return Task.CompletedTask;
    }

    // ------------------------------------------------------------ tray core

    private void RunMessageLoop()
    {
        try
        {
            var wndClass = new WNDCLASS
            {
                lpfnWndProc = WndProc,
                lpszClassName = "IonityTrayWnd",
                hInstance = GetModuleHandle(null)
            };
            RegisterClass(ref wndClass);
            _hwnd = CreateWindowEx(0, wndClass.lpszClassName, "Ionity", 0, 0, 0, 0, 0, 0, 0, wndClass.hInstance, 0);
            if (_hwnd == 0) return;

            AddTrayIcon();
            SetTimer(_hwnd, 1, 2000, 0); // refresh tooltip as the code cycles

            while (GetMessage(out var msg, 0, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }
        catch (Exception e) { _log.LogWarning("Tray icon unavailable: {Message}", e.Message); }
    }

    private nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case WM_APP_TRAY:
                switch ((int)lParam & 0xFFFF)
                {
                    case WM_LBUTTONDBLCLK: OpenDrive(); break;
                    case WM_RBUTTONUP: ShowMenu(); break;
                }
                return 0;

            case WM_TIMER:
                RefreshTip();
                return 0;

            case WM_COMMAND:
                switch ((int)wParam & 0xFFFF)
                {
                    case ID_OPEN: OpenDrive(); break;
                    case ID_CODE: CopyCode(); break;
                    case ID_CONSOLE: ToggleConsole(); break;
                    case ID_EXIT:
                        RemoveTrayIcon();
                        _lifetime.StopApplication();
                        PostQuitMessage(0);
                        break;
                }
                return 0;

            case WM_DESTROY:
                RemoveTrayIcon();
                PostQuitMessage(0);
                return 0;
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private void AddTrayIcon()
    {
        var data = MakeData();
        data.uFlags = 0x1 | 0x2 | 0x4; // NIF_MESSAGE | NIF_ICON | NIF_TIP
        data.uCallbackMessage = WM_APP_TRAY;
        data.hIcon = LoadAppIcon();
        data.szTip = BuildTip();
        Shell_NotifyIcon(0 /* NIM_ADD */, ref data);
    }

    private void RefreshTip()
    {
        var data = MakeData();
        data.uFlags = 0x4; // NIF_TIP
        data.szTip = BuildTip();
        Shell_NotifyIcon(1 /* NIM_MODIFY */, ref data);
    }

    private void RemoveTrayIcon()
    {
        var data = MakeData();
        Shell_NotifyIcon(2 /* NIM_DELETE */, ref data);
    }

    private NOTIFYICONDATA MakeData() => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _hwnd,
        uID = 1
    };

    private string BuildTip()
    {
        var (code, secondsLeft) = _pairing.CurrentCode();
        _code = code;
        var url = ActualPorts.Http == 80 ? "" : ":" + ActualPorts.Http;
        return $"Ionity Local Drive\nPairing code: {code[..3]} {code[3..]}  ({secondsLeft}s)\nhttp://{CertificateService.GetPrimaryLanIp()}{url}";
    }

    private void ShowMenu()
    {
        if (_menu != 0) DestroyMenu(_menu);
        _menu = CreatePopupMenu();
        var (code, secondsLeft) = _pairing.CurrentCode();
        _code = code;
        AppendMenu(_menu, 0, ID_CODE, $"Pairing code:  {code[..3]} {code[3..]}   ({secondsLeft}s left) — click to copy");
        AppendMenu(_menu, 0x800 /* MF_SEPARATOR */, 0, null);
        AppendMenu(_menu, 0, ID_OPEN, "Open Ionity Drive");
        AppendMenu(_menu, 0, ID_CONSOLE, _consoleHidden ? "Show console window" : "Minimize console to tray");
        AppendMenu(_menu, 0x800, 0, null);
        AppendMenu(_menu, 0, ID_EXIT, "Exit Ionity Local Drive");

        GetCursorPos(out var pt);
        SetForegroundWindow(_hwnd); // required so the menu dismisses correctly
        TrackPopupMenu(_menu, 0, pt.X, pt.Y, 0, _hwnd, 0);
    }

    private void OpenDrive() =>
        ProtocolService.OpenInBrowser(ActualPorts.Http == 80 ? "http://127.0.0.1/" : $"http://127.0.0.1:{ActualPorts.Http}/");

    private void CopyCode()
    {
        try
        {
            if (!OpenClipboard(_hwnd)) return;
            EmptyClipboard();
            var bytes = Encoding.Unicode.GetBytes(_code + "\0");
            var hMem = GlobalAlloc(0x2000 /* GMEM_MOVEABLE */, (nuint)bytes.Length);
            var ptr = GlobalLock(hMem);
            Marshal.Copy(bytes, 0, ptr, bytes.Length);
            GlobalUnlock(hMem);
            SetClipboardData(13 /* CF_UNICODETEXT */, hMem);
            CloseClipboard();
        }
        catch { /* clipboard busy — non-fatal */ }
    }

    private void ToggleConsole()
    {
        var console = GetConsoleWindow();
        if (console == 0) return;
        _consoleHidden = !_consoleHidden;
        ShowWindow(console, _consoleHidden ? 0 /* SW_HIDE */ : 9 /* SW_RESTORE */);
    }

    private nint LoadAppIcon()
    {
        var exe = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(exe))
        {
            var icon = ExtractIcon(GetModuleHandle(null), exe, 0);
            if (icon > 1) return icon;
        }
        return LoadIcon(0, 32512 /* IDI_APPLICATION */);
    }

    // ------------------------------------------------------------ interop

    private delegate nint WndProcDelegate(nint hwnd, uint msg, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASS
    {
        public uint style;
        public WndProcDelegate lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public nint hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public nint hWnd;
        public int uID;
        public int uFlags;
        public int uCallbackMessage;
        public nint hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public int dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public int uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public nint hwnd; public uint message; public nint wParam, lParam; public uint time; public POINT pt; }

    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern ushort RegisterClass(ref WNDCLASS wc);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern nint CreateWindowEx(int ex, string cls, string name, int style, int x, int y, int w, int h, nint parent, nint menu, nint inst, nint param);
    [DllImport("user32")] private static extern nint DefWindowProc(nint hwnd, uint msg, nint wp, nint lp);
    [DllImport("user32")] private static extern int GetMessage(out MSG msg, nint hwnd, uint min, uint max);
    [DllImport("user32")] private static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32")] private static extern nint DispatchMessage(ref MSG msg);
    [DllImport("user32")] private static extern void PostQuitMessage(int code);
    [DllImport("user32")] private static extern bool PostMessage(nint hwnd, uint msg, nint wp, nint lp);
    [DllImport("user32")] private static extern nint SetTimer(nint hwnd, nint id, uint ms, nint proc);
    [DllImport("user32")] private static extern nint CreatePopupMenu();
    [DllImport("user32")] private static extern bool DestroyMenu(nint menu);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(nint menu, uint flags, nint id, string? text);
    [DllImport("user32")] private static extern bool TrackPopupMenu(nint menu, uint flags, int x, int y, int r, nint hwnd, nint rect);
    [DllImport("user32")] private static extern bool GetCursorPos(out POINT pt);
    [DllImport("user32")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32")] private static extern nint LoadIcon(nint inst, nint name);
    [DllImport("user32")] private static extern bool ShowWindow(nint hwnd, int cmd);
    [DllImport("user32")] private static extern bool OpenClipboard(nint owner);
    [DllImport("user32")] private static extern bool EmptyClipboard();
    [DllImport("user32")] private static extern nint SetClipboardData(uint fmt, nint mem);
    [DllImport("user32")] private static extern bool CloseClipboard();
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
    [DllImport("kernel32")] private static extern nint GetConsoleWindow();
    [DllImport("kernel32")] private static extern nint GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32")] private static extern nint GlobalLock(nint mem);
    [DllImport("kernel32")] private static extern bool GlobalUnlock(nint mem);
    [DllImport("shell32", CharSet = CharSet.Unicode)] private static extern int Shell_NotifyIcon(int msg, ref NOTIFYICONDATA data);
    [DllImport("shell32", CharSet = CharSet.Unicode)] private static extern nint ExtractIcon(nint inst, string file, int index);
}
