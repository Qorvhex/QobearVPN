using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using QobearVPN.Core.Models;

namespace QobearVPN.Core.Storage;

public sealed record AppSettings(
    bool OnboardingCompleted = false,
    BypassRegion BypassRegion = BypassRegion.Iran,
    AppLanguage Language = AppLanguage.Fa,
    AppThemeMode ThemeMode = AppThemeMode.Dark,
    DnsPreset DnsPreset = DnsPreset.Cloudflare,
    string CustomDns = "",
    bool LanBypass = true,
    bool AutoReconnect = true,
    bool DpiBypassEnabled = false,
    bool AutoConnectBestServer = true,
    bool AdBlockEnabled = false,
    ConnectionMode ConnectionMode = ConnectionMode.Vpn,
    int ProxyPort = AppSettings.DefaultProxyPort,
    ServerFilter LastServerFilter = ServerFilter.All,
    bool SortByFastest = true,
    bool OnlyReachable = false,
    bool AutoFastestSelected = true,
    bool AutoSystemProxy = true,
    bool MinimizeToTray = true,
    bool StartWithWindows = false,
    bool AutoConnectOnStartup = false
)
{
    public const int DefaultProxyPort = 10808;

    private static readonly Regex StrictIpv4Regex = new(
        @"^((25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.){3}(25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)$",
        RegexOptions.Compiled);

    public IReadOnlyList<string> EffectiveDnsServers()
    {
        if (AdBlockEnabled) return DnsPreset.AdGuard.Servers();
        if (DnsPreset == DnsPreset.TunnelBear) return Array.Empty<string>();
        if (DnsPreset == DnsPreset.Custom)
        {
            var custom = ParseValidIpv4List(CustomDns);
            return custom is { Count: > 0 } ? custom : DnsPreset.Cloudflare.Servers();
        }
        return DnsPreset.Servers();
    }

    public static int? ParseValidProxyPort(string? input)
    {
        if (int.TryParse(input?.Trim(), out int port) && port is >= 1024 and <= 65535)
            return port;
        return null;
    }

    public static List<string>? ParseValidIpv4List(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var tokens = input.Split(new[] { ',', ' ', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim())
            .Where(t => t.Length > 0)
            .ToArray();
        if (tokens.Length is 0 or > 2) return null;

        var list = new List<string>(2);
        foreach (var token in tokens)
        {
            if (!StrictIpv4Regex.IsMatch(token)) return null;
            var firstOctet = int.Parse(token[..token.IndexOf('.')]);
            if (firstOctet == 0 || firstOctet == 127 || firstOctet >= 224) return null;
            if (!IPAddress.TryParse(token, out var addr) || addr.AddressFamily != AddressFamily.InterNetwork)
                return null;
            if (!list.Contains(token)) list.Add(token);
        }
        return list;
    }
}

public sealed class SettingsStore
{
    private sealed class PersistedDto
    {
        [JsonPropertyName("onboarded")] public bool Onboarded { get; set; }
        [JsonPropertyName("bypass_region")] public string? BypassRegion { get; set; }
        [JsonPropertyName("language")] public string? Language { get; set; }
        [JsonPropertyName("theme")] public string? Theme { get; set; }
        [JsonPropertyName("dns_preset")] public string? DnsPreset { get; set; }
        [JsonPropertyName("custom_dns")] public string? CustomDns { get; set; }
        [JsonPropertyName("lan_bypass")] public bool LanBypass { get; set; } = true;
        [JsonPropertyName("auto_reconnect")] public bool AutoReconnect { get; set; } = true;
        [JsonPropertyName("dpi_bypass_enabled")] public bool DpiBypassEnabled { get; set; }
        [JsonPropertyName("auto_server")] public bool AutoServer { get; set; } = true;
        [JsonPropertyName("adblock_enabled")] public bool AdBlockEnabled { get; set; }
        [JsonPropertyName("connection_mode")] public string? ConnectionMode { get; set; }
        [JsonPropertyName("proxy_port")] public int ProxyPort { get; set; } = AppSettings.DefaultProxyPort;
        [JsonPropertyName("last_server_filter")] public string? LastServerFilter { get; set; }
        [JsonPropertyName("sort_fastest")] public bool SortFastest { get; set; } = true;
        [JsonPropertyName("only_reachable")] public bool OnlyReachable { get; set; }
        [JsonPropertyName("auto_fastest_selected")] public bool AutoFastestSelected { get; set; } = true;
        [JsonPropertyName("auto_system_proxy")] public bool AutoSystemProxy { get; set; } = true;
        [JsonPropertyName("minimize_to_tray")] public bool MinimizeToTray { get; set; } = true;
        [JsonPropertyName("start_with_windows")] public bool StartWithWindows { get; set; }
        [JsonPropertyName("auto_connect_on_startup")] public bool AutoConnectOnStartup { get; set; }
    }

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private static readonly Lazy<SettingsStore> DefaultInstance =
        new(() => new SettingsStore(Path.Combine(AppPaths.DataDir(), "settings.json")));

    private readonly string _filePath;
    private readonly object _gate = new();
    private AppSettings _current;

    public static SettingsStore Instance => DefaultInstance.Value;
    public static SettingsStore CreateForTest(string filePath) => new(filePath);

    public AppSettings Current
    {
        get { lock (_gate) return _current; }
    }

    public event Action<AppSettings>? SettingsChanged;

    private SettingsStore(string filePath)
    {
        _filePath = filePath;
        _current = ReadFromDisk();
    }

    private AppSettings ReadFromDisk()
    {
        if (!File.Exists(_filePath)) return new AppSettings();
        try
        {
            var json = File.ReadAllText(_filePath);
            var dto = JsonSerializer.Deserialize<PersistedDto>(json);
            if (dto == null) return new AppSettings();
            return new AppSettings(
                OnboardingCompleted: dto.Onboarded,
                BypassRegion: BypassRegionExtensions.ParseBypassRegion(dto.BypassRegion),
                Language: AppLanguageExtensions.ParseLanguage(dto.Language),
                ThemeMode: AppThemeModeExtensions.ParseThemeMode(dto.Theme),
                DnsPreset: DnsPresetExtensions.ParseDnsPreset(dto.DnsPreset),
                CustomDns: dto.CustomDns ?? "",
                LanBypass: dto.LanBypass,
                AutoReconnect: dto.AutoReconnect,
                DpiBypassEnabled: dto.DpiBypassEnabled,
                AutoConnectBestServer: dto.AutoServer,
                AdBlockEnabled: dto.AdBlockEnabled,
                ConnectionMode: ConnectionModeExtensions.ParseConnectionMode(dto.ConnectionMode),
                ProxyPort: dto.ProxyPort is >= 1024 and <= 65535 ? dto.ProxyPort : AppSettings.DefaultProxyPort,
                LastServerFilter: ServerFilterExtensions.ParseServerFilter(dto.LastServerFilter),
                SortByFastest: dto.SortFastest,
                OnlyReachable: dto.OnlyReachable,
                AutoFastestSelected: dto.AutoFastestSelected,
                AutoSystemProxy: dto.AutoSystemProxy,
                MinimizeToTray: dto.MinimizeToTray,
                StartWithWindows: dto.StartWithWindows,
                AutoConnectOnStartup: dto.AutoConnectOnStartup);
        }
        catch
        {
            return new AppSettings();
        }
    }

    public AppSettings Update(Func<AppSettings, AppSettings> transform)
    {
        AppSettings next;
        lock (_gate)
        {
            next = transform(_current);
            var dto = new PersistedDto
            {
                Onboarded = next.OnboardingCompleted,
                BypassRegion = next.BypassRegion.ToId(),
                Language = next.Language.ToId(),
                Theme = next.ThemeMode.ToId(),
                DnsPreset = next.DnsPreset.ToId(),
                CustomDns = next.CustomDns,
                LanBypass = next.LanBypass,
                AutoReconnect = next.AutoReconnect,
                DpiBypassEnabled = next.DpiBypassEnabled,
                AutoServer = next.AutoConnectBestServer,
                AdBlockEnabled = next.AdBlockEnabled,
                ConnectionMode = next.ConnectionMode.ToId(),
                ProxyPort = next.ProxyPort,
                LastServerFilter = next.LastServerFilter.ToId(),
                SortFastest = next.SortByFastest,
                OnlyReachable = next.OnlyReachable,
                AutoFastestSelected = next.AutoFastestSelected,
                AutoSystemProxy = next.AutoSystemProxy,
                MinimizeToTray = next.MinimizeToTray,
                StartWithWindows = next.StartWithWindows,
                AutoConnectOnStartup = next.AutoConnectOnStartup,
            };
            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = _filePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(dto, JsonOpts));
            File.Move(tmp, _filePath, overwrite: true);
            _current = next;
        }
        SettingsChanged?.Invoke(next);
        return next;
    }
}
