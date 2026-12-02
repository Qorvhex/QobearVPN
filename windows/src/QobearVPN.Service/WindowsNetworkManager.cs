using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
using QobearVPN.Core.Native;
using QobearVPN.Core.Storage;

namespace QobearVPN.Service;

public sealed class WindowsNetworkManager
{
    private const string Tag = "WinNet";
    private const string NrptBaseKey = @"SYSTEM\CurrentControlSet\Services\Dnscache\Parameters\DnsPolicyConfig";
    private const string NrptRuleName = "QobearVPN_TunnelDNS";
    private const string InternetSettingsPath = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";

    private sealed class RecoveryJournal
    {
        public bool NrptApplied { get; set; }
        public bool RoutesApplied { get; set; }
    }

    private readonly string _journalPath = Path.Combine(AppPaths.ServiceDataDir(), "service_recovery.json");
    private readonly object _gate = new();

    public void RecoverFromPreviousCrashIfNeeded()
    {
        lock (_gate)
        {
            if (!File.Exists(_journalPath)) return;
            try
            {
                var journal = JsonSerializer.Deserialize<RecoveryJournal>(File.ReadAllText(_journalPath));
                if (journal != null)
                {
                    if (journal.NrptApplied) RemoveNrptRule();
                    if (journal.RoutesApplied) QobearCoreInterop.ClearManagedRoutes();
                    QobearCoreInterop.FlushDnsCache();
                    ConnectionLogStore.Append(Tag, "Cleaned up leftover network/DNS policies from prior session");
                }
            }
            catch (Exception ex)
            {
                ConnectionLogStore.Append(Tag, $"Recovery cleanup warning: {ex.Message}");
            }
            finally
            {
                try { File.Delete(_journalPath); } catch { }
            }
        }
    }

    public void ApplyTunnelPolicies(
        ulong tunLuid,
        bool proxyMode,
        IReadOnlyList<string> dnsServers,
        ulong physLuid,
        string physNextHopV4,
        IReadOnlyList<string> bypassCidrs)
    {
        lock (_gate)
        {
            WriteJournal(nrpt: !proxyMode && dnsServers.Count > 0, routes: true);

            if (tunLuid != 0)
            {
                QobearCoreInterop.ConfigureTunnel(tunLuid, metric: 3, proxyMode: proxyMode);
            }

            if (!proxyMode && physLuid != 0 && bypassCidrs.Count > 0)
            {
                int installed = QobearCoreInterop.InstallBypassRoutes(physLuid, physNextHopV4, bypassCidrs);
                ConnectionLogStore.Append(Tag, $"Installed {installed} Geo-Bypass / LAN route(s)");
            }

            if (!proxyMode && dnsServers.Count > 0)
            {
                ApplyNrptRule(dnsServers);
            }

            QobearCoreInterop.FlushDnsCache();
        }
    }

    public void CleanupTunnelPolicies()
    {
        lock (_gate)
        {
            try { QobearCoreInterop.ClearManagedRoutes(); } catch { }
            try { RemoveNrptRule(); } catch { }
            try { QobearCoreInterop.FlushDnsCache(); } catch { }
            try { if (File.Exists(_journalPath)) File.Delete(_journalPath); } catch { }
        }
    }

    private static void ApplyNrptRule(IReadOnlyList<string> dnsServers)
    {
        try
        {
            using var baseKey = Registry.LocalMachine.CreateSubKey(NrptBaseKey, writable: true);
            using var ruleKey = baseKey?.CreateSubKey(NrptRuleName, writable: true);
            if (ruleKey == null) return;

            ruleKey.SetValue("Version", 2, RegistryValueKind.DWord);
            ruleKey.SetValue("Name", new[] { "." }, RegistryValueKind.MultiString);
            ruleKey.SetValue("GenericDNSServers", string.Join(';', dnsServers), RegistryValueKind.String);
            ruleKey.SetValue("ConfigOptions", 0x00000008, RegistryValueKind.DWord); // Generic DNS servers active
            ConnectionLogStore.Append(Tag, $"NRPT DNS leak guard active ({string.Join(", ", dnsServers)})");
        }
        catch (Exception ex)
        {
            ConnectionLogStore.Append(Tag, $"NRPT DNS policy skipped: {ex.Message}");
        }
    }

    private static void RemoveNrptRule()
    {
        try
        {
            using var baseKey = Registry.LocalMachine.OpenSubKey(NrptBaseKey, writable: true);
            baseKey?.DeleteSubKeyTree(NrptRuleName, throwOnMissingSubKey: false);
        }
        catch
        {
        }
    }

    private void WriteJournal(bool nrpt, bool routes)
    {
        try
        {
            var dir = Path.GetDirectoryName(_journalPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(_journalPath, JsonSerializer.Serialize(new RecoveryJournal
            {
                NrptApplied = nrpt,
                RoutesApplied = routes,
            }));
        }
        catch { }
    }

    public static bool SetCurrentUserSystemProxy(bool enabled, string? hostPort)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(InternetSettingsPath, writable: true);
            if (key == null) return false;
            key.SetValue("ProxyEnable", enabled ? 1 : 0, RegistryValueKind.DWord);
            if (enabled && !string.IsNullOrWhiteSpace(hostPort))
            {
                key.SetValue("ProxyServer", hostPort, RegistryValueKind.String);
                key.SetValue("ProxyOverride", "localhost;127.*;10.*;172.16.*;192.168.*;<local>", RegistryValueKind.String);
            }
            InternetSetOption(IntPtr.Zero, 39 /* INTERNET_OPTION_SETTINGS_CHANGED */, IntPtr.Zero, 0);
            InternetSetOption(IntPtr.Zero, 37 /* INTERNET_OPTION_REFRESH */, IntPtr.Zero, 0);
            return true;
        }
        catch
        {
            return false;
        }
    }

    [DllImport("wininet.dll", SetLastError = true)]
    private static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);
}
