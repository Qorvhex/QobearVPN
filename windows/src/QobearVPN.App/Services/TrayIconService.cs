using System.Runtime.InteropServices;
using System.Windows.Interop;
using QobearVPN.Core.Localization;
using QobearVPN.Core.Models;

namespace QobearVPN.App.Services;

/// <summary>
/// Pure Win32 Shell_NotifyIconW + CreatePopupMenu system tray service with dynamic
/// status badge icon and native context menu (zero System.Windows.Forms dependency).
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private const int WmUser = 0x0400;
    private const int TrayCallbackMsg = WmUser + 0x42;
    private const int WmLButtonDblClk = 0x0203;
    private const int WmRButtonUp = 0x0205;

    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;
    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;

    private const uint MfString = 0x00000000;
    private const uint MfSeparator = 0x00000800;
    private const uint MfChecked = 0x00000008;
    private const uint MfPopup = 0x00000010;
    private const uint TpmReturnCmd = 0x0100;
    private const uint TpmRightButton = 0x0002;

    private const uint IdOpen = 1001;
    private const uint IdQuickConnect = 1002;
    private const uint IdDisconnect = 1003;
    private const uint IdExit = 1004;
    private const uint IdRegionBase = 1100;

    private readonly Action _onOpenWindow;
    private readonly Action _onQuickConnect;
    private readonly Action _onDisconnect;
    private readonly Action<BypassRegion> _onSelectRegion;
    private readonly Action _onExit;

    private readonly HwndSource _msgSource;
    private IntPtr _currentIcon;
    private ConnectionPhase _lastPhase = (ConnectionPhase)(-1);
    private OpenVpnConnection _lastConn = new();
    private bool _lastFa = true;
    private BypassRegion _lastRegion = BypassRegion.Iran;
    private bool _added;
    private bool _disposed;

    public TrayIconService(
        Action onOpenWindow,
        Action onQuickConnect,
        Action onDisconnect,
        Action<BypassRegion> onSelectRegion,
        Action onExit)
    {
        _onOpenWindow = onOpenWindow;
        _onQuickConnect = onQuickConnect;
        _onDisconnect = onDisconnect;
        _onSelectRegion = onSelectRegion;
        _onExit = onExit;

        var p = new HwndSourceParameters("QobearTrayMsgWindow")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0,
        };
        _msgSource = new HwndSource(p);
        _msgSource.AddHook(WndProc);

        Update(new OpenVpnConnection(), AppLanguage.Fa, BypassRegion.Iran);
    }

    public void Update(OpenVpnConnection conn, AppLanguage lang, BypassRegion region)
    {
        if (_disposed) return;
        _lastConn = conn;
        _lastFa = lang == AppLanguage.Fa;
        _lastRegion = region;

        var statusSuffix = conn.Phase switch
        {
            ConnectionPhase.Connected => _lastFa ? "متصل" : "Connected",
            ConnectionPhase.Connecting or ConnectionPhase.Reconnecting => _lastFa ? "در حال اتصال..." : "Connecting...",
            ConnectionPhase.Disconnecting => _lastFa ? "در حال قطع..." : "Disconnecting...",
            ConnectionPhase.Error => _lastFa ? "خطا" : "Error",
            _ => _lastFa ? "قطع" : "Disconnected",
        };
        var tip = !string.IsNullOrEmpty(conn.ExitIp) && conn.Phase == ConnectionPhase.Connected
            ? $"QobearVPN · {conn.ExitIp}"
            : $"QobearVPN · {statusSuffix}";
        if (tip.Length > 127) tip = tip[..127];

        if (_lastPhase != conn.Phase || _currentIcon == IntPtr.Zero)
        {
            var old = _currentIcon;
            _currentIcon = CreateStatusIcon(conn.Phase);
            if (old != IntPtr.Zero) DestroyIcon(old);
            _lastPhase = conn.Phase;
        }

        var nid = new NotifyIconData
        {
            cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
            hWnd = _msgSource.Handle,
            uID = 1,
            uFlags = NifMessage | NifIcon | NifTip,
            uCallbackMessage = TrayCallbackMsg,
            hIcon = _currentIcon,
            szTip = tip,
        };

        if (!_added)
        {
            _added = Shell_NotifyIconW(NimAdd, ref nid);
        }
        else
        {
            Shell_NotifyIconW(NimModify, ref nid);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == TrayCallbackMsg)
        {
            int mouseMsg = lParam.ToInt32() & 0xFFFF;
            if (mouseMsg == WmLButtonDblClk)
            {
                _onOpenWindow();
                handled = true;
            }
            else if (mouseMsg == WmRButtonUp)
            {
                ShowContextMenu();
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    private void ShowContextMenu()
    {
        IntPtr menu = CreatePopupMenu();
        IntPtr subMenu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;

        try
        {
            bool fa = _lastFa;
            var strings = new QobearStrings(fa);

            AppendMenuW(menu, MfString, IdOpen, fa ? "نمایش QobearVPN" : "Open QobearVPN");
            AppendMenuW(menu, MfSeparator, 0, null);

            if (_lastConn.Active)
                AppendMenuW(menu, MfString, IdDisconnect, fa ? "قطع اتصال" : "Disconnect");
            else
                AppendMenuW(menu, MfString, IdQuickConnect, fa ? "اتصال سریع (بهترین سرور)" : "Quick Connect (Fastest)");

            if (subMenu != IntPtr.Zero)
            {
                var regions = Enum.GetValues<BypassRegion>();
                for (int i = 0; i < regions.Length; i++)
                {
                    var r = regions[i];
                    uint flags = MfString | (r == _lastRegion ? MfChecked : 0);
                    AppendMenuW(subMenu, flags, (uint)(IdRegionBase + i), $"{r.Flag()} {strings.RegionTitle(r)}");
                }
                AppendMenuW(menu, MfPopup, (nuint)(nint)subMenu, fa ? "منطقه Geo-Bypass" : "Geo-Bypass Region");
            }

            AppendMenuW(menu, MfSeparator, 0, null);
            AppendMenuW(menu, MfString, IdExit, fa ? "خروج کامل" : "Exit");

            GetCursorPos(out var pt);
            SetForegroundWindow(_msgSource.Handle);
            uint cmd = TrackPopupMenuEx(menu, TpmReturnCmd | TpmRightButton, pt.X, pt.Y, _msgSource.Handle, IntPtr.Zero);

            if (cmd == IdOpen) _onOpenWindow();
            else if (cmd == IdQuickConnect) _onQuickConnect();
            else if (cmd == IdDisconnect) _onDisconnect();
            else if (cmd == IdExit) _onExit();
            else if (cmd >= IdRegionBase)
            {
                var regions = Enum.GetValues<BypassRegion>();
                int idx = (int)(cmd - IdRegionBase);
                if (idx >= 0 && idx < regions.Length) _onSelectRegion(regions[idx]);
            }
        }
        finally
        {
            if (subMenu != IntPtr.Zero) DestroyMenu(subMenu);
            DestroyMenu(menu);
        }
    }

    private static IntPtr CreateStatusIcon(ConnectionPhase phase)
    {
        const int size = 32;
        var pixels = new uint[size * size];

        uint ringColor = phase switch
        {
            ConnectionPhase.Connected => 0xFF22C55Eu,
            ConnectionPhase.Connecting or ConnectionPhase.Reconnecting or ConnectionPhase.Disconnecting => 0xFFF59E0Bu,
            ConnectionPhase.Error => 0xFFD71921u,
            _ => 0xFFA1A1AAu,
        };
        uint coreColor = phase == ConnectionPhase.Connected ? 0xFF22C55Eu : 0xFFD71921u;
        const uint bgColor = 0xFF0E0E10u;

        double c = (size - 1) / 2.0;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                double dx = x - c;
                double dy = y - c;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                if (dist <= 6.0) pixels[y * size + x] = coreColor;
                else if (dist <= 11.5) pixels[y * size + x] = bgColor;
                else if (dist <= 14.5) pixels[y * size + x] = ringColor;
                else pixels[y * size + x] = 0x00000000u;
            }
        }

        IntPtr hbmColor = CreateBitmap(size, size, 1, 32, pixels);
        var maskBits = new byte[(size * size) / 8];
        IntPtr hbmMask = CreateBitmap(size, size, 1, 1, maskBits);

        var ii = new IconInfo
        {
            fIcon = true,
            hbmMask = hbmMask,
            hbmColor = hbmColor,
        };
        IntPtr hIcon = CreateIconIndirect(ref ii);
        if (hbmColor != IntPtr.Zero) DeleteObject(hbmColor);
        if (hbmMask != IntPtr.Zero) DeleteObject(hbmMask);
        return hIcon;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_added)
        {
            var nid = new NotifyIconData
            {
                cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
                hWnd = _msgSource.Handle,
                uID = 1,
            };
            Shell_NotifyIconW(NimDelete, ref nid);
            _added = false;
        }
        if (_currentIcon != IntPtr.Zero)
        {
            DestroyIcon(_currentIcon);
            _currentIcon = IntPtr.Zero;
        }
        _msgSource.RemoveHook(WndProc);
        _msgSource.Dispose();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointStruct
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NotifyIconData lpData);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, nuint uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(IntPtr hmenu, uint fuFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out PointStruct lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr CreateIconIndirect(ref IconInfo piconinfo);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateBitmap(int nWidth, int nHeight, uint nPlanes, uint nBitCount, uint[] lpBits);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateBitmap(int nWidth, int nHeight, uint nPlanes, uint nBitCount, byte[] lpBits);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr ho);
}
