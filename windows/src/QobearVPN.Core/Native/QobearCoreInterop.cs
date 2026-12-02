using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using QobearVPN.Core.Storage;

namespace QobearVPN.Core.Native;

public static unsafe class QobearCoreInterop
{
    private const string DllName = "QobearCore";

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate void EventCallback(IntPtr ctx, IntPtr namePtr, int isError);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate void LogCallback(IntPtr ctx, IntPtr linePtr);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate void TrafficCallback(IntPtr ctx, long bytesOut, long bytesIn);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate void TunnelReadyCallback(
        IntPtr ctx,
        uint ifIndex,
        ulong ifLuid,
        IntPtr vpnIpv4Ptr,
        IntPtr vpnIpv6Ptr,
        int mtu);

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeCallbacks
    {
        public IntPtr Ctx;
        public IntPtr OnEvent;
        public IntPtr OnLog;
        public IntPtr OnTraffic;
        public IntPtr OnTunnelReady;
    }

    private static readonly object LoadGate = new();
    private static bool _resolverRegistered;
    private static bool _availableChecked;
    private static bool _available;
    private static string? _lastLoadError;

    public static string? LastLoadError => _lastLoadError;

    static QobearCoreInterop()
    {
        EnsureResolver();
    }

    private static void EnsureResolver()
    {
        lock (LoadGate)
        {
            if (_resolverRegistered) return;
            _resolverRegistered = true;
            NativeLibrary.SetDllImportResolver(typeof(QobearCoreInterop).Assembly, ResolveNativeLibrary);
        }
    }

    private static IntPtr ResolveNativeLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!string.Equals(libraryName, DllName, StringComparison.OrdinalIgnoreCase))
            return IntPtr.Zero;

        var candidates = new[]
        {
            AppContext.BaseDirectory,
            Path.Combine(AppContext.BaseDirectory, "native"),
            Path.Combine(Directory.GetCurrentDirectory(), "native"),
            Path.Combine(Directory.GetCurrentDirectory(), "build", "win-native", "Release"),
            Path.Combine(Directory.GetCurrentDirectory(), "build", "win-native"),
        };

        foreach (var dir in candidates)
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            var corePath = Path.Combine(dir, "QobearCore.dll");
            if (!File.Exists(corePath)) continue;

            var wintunPath = Path.Combine(dir, "wintun.dll");
            if (File.Exists(wintunPath))
            {
                NativeLibrary.TryLoad(wintunPath, out _);
            }
            if (NativeLibrary.TryLoad(corePath, out var handle))
                return handle;
        }

        return IntPtr.Zero;
    }

    public static bool IsAvailable()
    {
        if (_availableChecked) return _available;
        lock (LoadGate)
        {
            if (_availableChecked) return _available;
            try
            {
                _available = qobear_api_version() == 2;
                if (!_available) _lastLoadError = "Unexpected QobearCore API version";
            }
            catch (Exception ex)
            {
                _available = false;
                _lastLoadError = ex.Message;
                ConnectionLogStore.Append("Native", $"Failed loading QobearCore.dll: {ex.Message}", isError: true);
            }
            _availableChecked = true;
            return _available;
        }
    }

    public static void ResetAvailabilityCheck()
    {
        lock (LoadGate)
        {
            _availableChecked = false;
            _available = false;
        }
    }

    public static string Evaluate(string ovpnConfig)
    {
        if (!IsAvailable()) return "CORE_UNAVAILABLE";
        var errBuf = stackalloc byte[256];
        var bytes = Encoding.UTF8.GetBytes(ovpnConfig + "\0");
        fixed (byte* cfgPtr = bytes)
        {
            int rc = qobear_evaluate_config(cfgPtr, errBuf, 256);
            if (rc == 0) return string.Empty;
            return Marshal.PtrToStringUTF8((IntPtr)errBuf) ?? "PROFILE_UNSUPPORTED";
        }
    }

    public static long CreateClient() => IsAvailable() ? qobear_client_create() : 0L;

    public static void StopClient(long handle)
    {
        if (handle != 0 && IsAvailable()) qobear_client_stop(handle);
    }

    public static void ReleaseClient(long handle)
    {
        if (handle != 0 && IsAvailable()) qobear_client_release(handle);
    }

    public static string ConnectClient(
        long handle,
        string ovpnConfig,
        string username,
        string password,
        bool proxyMode,
        uint physIfIndex,
        Action<string, bool> onEvent,
        Action<string> onLog,
        Action<long, long> onTraffic,
        Action<uint, ulong, string, string, int> onTunnelReady)
    {
        if (!IsAvailable()) return "CORE_UNAVAILABLE";

        EventCallback evDelegate = (_, namePtr, isErr) =>
        {
            var name = Marshal.PtrToStringUTF8(namePtr) ?? string.Empty;
            if (!string.IsNullOrEmpty(name)) onEvent(name, isErr != 0);
        };
        LogCallback logDelegate = (_, linePtr) =>
        {
            var line = Marshal.PtrToStringUTF8(linePtr) ?? string.Empty;
            if (!string.IsNullOrEmpty(line)) onLog(line);
        };
        TrafficCallback trafficDelegate = (_, bytesOut, bytesIn) => onTraffic(bytesOut, bytesIn);
        TunnelReadyCallback readyDelegate = (_, ifIndex, ifLuid, ip4Ptr, ip6Ptr, mtu) =>
        {
            var ip4 = Marshal.PtrToStringUTF8(ip4Ptr) ?? string.Empty;
            var ip6 = Marshal.PtrToStringUTF8(ip6Ptr) ?? string.Empty;
            onTunnelReady(ifIndex, ifLuid, ip4, ip6, mtu);
        };

        var callbacks = new NativeCallbacks
        {
            Ctx = IntPtr.Zero,
            OnEvent = Marshal.GetFunctionPointerForDelegate(evDelegate),
            OnLog = Marshal.GetFunctionPointerForDelegate(logDelegate),
            OnTraffic = Marshal.GetFunctionPointerForDelegate(trafficDelegate),
            OnTunnelReady = Marshal.GetFunctionPointerForDelegate(readyDelegate),
        };

        var cfgBytes = Encoding.UTF8.GetBytes(ovpnConfig + "\0");
        var userBytes = Encoding.UTF8.GetBytes((username ?? string.Empty) + "\0");
        var passBytes = Encoding.UTF8.GetBytes((password ?? string.Empty) + "\0");
        var errBuf = stackalloc byte[256];

        try
        {
            fixed (byte* cfgPtr = cfgBytes)
            fixed (byte* userPtr = userBytes)
            fixed (byte* passPtr = passBytes)
            {
                int rc = qobear_client_connect(
                    handle,
                    cfgPtr,
                    userPtr,
                    passPtr,
                    proxyMode ? 1 : 0,
                    physIfIndex,
                    &callbacks,
                    errBuf,
                    256);

                return rc == 0 ? string.Empty : (Marshal.PtrToStringUTF8((IntPtr)errBuf) ?? "CONNECTION_FAILED");
            }
        }
        finally
        {
            GC.KeepAlive(evDelegate);
            GC.KeepAlive(logDelegate);
            GC.KeepAlive(trafficDelegate);
            GC.KeepAlive(readyDelegate);
        }
    }

    public static string ProbeHandshake(long handle, string ovpnConfig, int timeoutSec)
    {
        if (!IsAvailable()) return "CORE_UNAVAILABLE";
        var cfgBytes = Encoding.UTF8.GetBytes(ovpnConfig + "\0");
        var outBuf = stackalloc byte[256];
        fixed (byte* cfgPtr = cfgBytes)
        {
            qobear_client_probe_handshake(handle, cfgPtr, timeoutSec, outBuf, 256);
            return Marshal.PtrToStringUTF8((IntPtr)outBuf) ?? "NO_RESPONSE";
        }
    }

    public static string VerifyCredentials(long handle, string ovpnConfig, string username, string password, int timeoutSec)
    {
        if (!IsAvailable()) return "NETWORK_ERROR:CORE_UNAVAILABLE";
        var cfgBytes = Encoding.UTF8.GetBytes(ovpnConfig + "\0");
        var userBytes = Encoding.UTF8.GetBytes((username ?? string.Empty) + "\0");
        var passBytes = Encoding.UTF8.GetBytes((password ?? string.Empty) + "\0");
        var outBuf = stackalloc byte[256];
        fixed (byte* cfgPtr = cfgBytes)
        fixed (byte* userPtr = userBytes)
        fixed (byte* passPtr = passBytes)
        {
            qobear_client_verify_creds(handle, cfgPtr, userPtr, passPtr, timeoutSec, outBuf, 256);
            return Marshal.PtrToStringUTF8((IntPtr)outBuf) ?? "NETWORK_ERROR:TIMEOUT";
        }
    }

    public static (uint IfIndex, ulong IfLuid, string NextHopV4, string LocalIpV4)? GetPhysicalRoute()
    {
        if (!IsAvailable()) return null;
        uint ifIdx = 0;
        ulong luid = 0;
        var hopBuf = stackalloc byte[64];
        var ipBuf = stackalloc byte[64];
        if (qobear_get_physical_route(&ifIdx, &luid, hopBuf, 64, ipBuf, 64) != 0)
            return null;
        return (
            ifIdx,
            luid,
            Marshal.PtrToStringUTF8((IntPtr)hopBuf) ?? string.Empty,
            Marshal.PtrToStringUTF8((IntPtr)ipBuf) ?? string.Empty);
    }

    public static bool ConfigureTunnel(ulong tunLuid, uint metric, bool proxyMode)
    {
        if (!IsAvailable() || tunLuid == 0) return false;
        return qobear_net_configure_tunnel(tunLuid, metric, proxyMode ? 1 : 0) == 0;
    }

    public static int InstallBypassRoutes(ulong physLuid, string nextHopV4, IEnumerable<string> cidrs)
    {
        if (!IsAvailable() || physLuid == 0) return 0;
        var joined = string.Join('\n', cidrs);
        if (string.IsNullOrEmpty(joined)) return 0;
        var hopBytes = Encoding.UTF8.GetBytes((nextHopV4 ?? string.Empty) + "\0");
        var cidrBytes = Encoding.UTF8.GetBytes(joined + "\0");
        fixed (byte* hopPtr = hopBytes)
        fixed (byte* cidrPtr = cidrBytes)
        {
            return qobear_net_install_bypass_routes(physLuid, hopPtr, cidrPtr);
        }
    }

    public static void ClearManagedRoutes()
    {
        if (IsAvailable()) qobear_net_clear_routes();
    }

    public static void FlushDnsCache()
    {
        if (IsAvailable()) qobear_net_flush_dns();
    }

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern int qobear_api_version();

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern int qobear_evaluate_config(byte* ovpnUtf8, byte* errBuf, int errCap);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern long qobear_client_create();

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void qobear_client_stop(long handle);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void qobear_client_release(long handle);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern int qobear_client_connect(
        long handle,
        byte* ovpnUtf8,
        byte* usernameUtf8,
        byte* passwordUtf8,
        int proxyMode,
        uint physIfIndex,
        NativeCallbacks* callbacks,
        byte* errBuf,
        int errCap);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern int qobear_client_probe_handshake(
        long handle,
        byte* ovpnUtf8,
        int timeoutSec,
        byte* outBuf,
        int outCap);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern int qobear_client_verify_creds(
        long handle,
        byte* ovpnUtf8,
        byte* usernameUtf8,
        byte* passwordUtf8,
        int timeoutSec,
        byte* outBuf,
        int outCap);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern int qobear_get_physical_route(
        uint* outIfIndex,
        ulong* outIfLuid,
        byte* outNextHopV4,
        int hopCap,
        byte* outLocalIpV4,
        int ipCap);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern int qobear_net_configure_tunnel(ulong tunLuid, uint metric, int proxyMode);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern int qobear_net_install_bypass_routes(ulong physLuid, byte* nextHopV4, byte* newlineCidrs);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void qobear_net_clear_routes();

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void qobear_net_flush_dns();
}
