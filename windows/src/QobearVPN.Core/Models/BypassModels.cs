namespace QobearVPN.Core.Models;

public sealed record RelayProfile(
    int SplitBytes,
    int MinPiece,
    int MaxPiece,
    int PauseMinMs,
    int PauseSpreadMs,
    int ClampWindow,
    long UnclampBytes,
    long UnclampMs
);

public enum BypassRegion
{
    Iran,
    China,
    Russia,
    Global,
}

public static class BypassRegionExtensions
{
    public static string ToId(this BypassRegion region) => region switch
    {
        BypassRegion.Iran => "iran",
        BypassRegion.China => "china",
        BypassRegion.Russia => "russia",
        BypassRegion.Global => "global",
        _ => "iran",
    };

    public static BypassRegion ParseBypassRegion(string? id) => id?.Trim().ToLowerInvariant() switch
    {
        "china" => BypassRegion.China,
        "russia" => BypassRegion.Russia,
        "global" => BypassRegion.Global,
        _ => BypassRegion.Iran,
    };

    public static string Flag(this BypassRegion region) => region switch
    {
        BypassRegion.Iran => "\U0001F1EE\U0001F1F7",
        BypassRegion.China => "\U0001F1E8\U0001F1F3",
        BypassRegion.Russia => "\U0001F1F7\U0001F1FA",
        _ => "\U0001F310",
    };

    public static string? CidrAsset(this BypassRegion region) => region switch
    {
        BypassRegion.Iran => "Assets/geoip/ir.cidr",
        BypassRegion.China => "Assets/geoip/cn.cidr",
        BypassRegion.Russia => "Assets/geoip/ru.cidr",
        _ => null,
    };

    public static RelayProfile? GetRelayProfile(this BypassRegion region) => region switch
    {
        BypassRegion.Iran => new RelayProfile(
            SplitBytes: 6 * 1024,
            MinPiece: 3,
            MaxPiece: 29,
            PauseMinMs: 2,
            PauseSpreadMs: 6,
            ClampWindow: 1024,
            UnclampBytes: 12 * 1024L,
            UnclampMs: 20_000L),
        BypassRegion.China => new RelayProfile(
            SplitBytes: 8 * 1024,
            MinPiece: 2,
            MaxPiece: 19,
            PauseMinMs: 3,
            PauseSpreadMs: 9,
            ClampWindow: 768,
            UnclampBytes: 16 * 1024L,
            UnclampMs: 22_000L),
        BypassRegion.Russia => new RelayProfile(
            SplitBytes: 6 * 1024,
            MinPiece: 4,
            MaxPiece: 32,
            PauseMinMs: 2,
            PauseSpreadMs: 6,
            ClampWindow: 1024,
            UnclampBytes: 12 * 1024L,
            UnclampMs: 20_000L),
        _ => null,
    };

    public static RelayProfile? EffectiveDpiRelay(this BypassRegion region, bool dpiBypassEnabled)
    {
        if (!dpiBypassEnabled) return null;
        return region.GetRelayProfile() ?? BypassRegion.China.GetRelayProfile();
    }
}

public enum DnsPreset
{
    TunnelBear,
    Cloudflare,
    Google,
    Quad9,
    AdGuard,
    Custom,
}

public static class DnsPresetExtensions
{
    public static string ToId(this DnsPreset preset) => preset switch
    {
        DnsPreset.TunnelBear => "tunnelbear",
        DnsPreset.Cloudflare => "cloudflare",
        DnsPreset.Google => "google",
        DnsPreset.Quad9 => "quad9",
        DnsPreset.AdGuard => "adguard",
        DnsPreset.Custom => "custom",
        _ => "cloudflare",
    };

    public static DnsPreset ParseDnsPreset(string? id) => id?.Trim().ToLowerInvariant() switch
    {
        "tunnelbear" => DnsPreset.TunnelBear,
        "google" => DnsPreset.Google,
        "quad9" => DnsPreset.Quad9,
        "adguard" => DnsPreset.AdGuard,
        "custom" => DnsPreset.Custom,
        _ => DnsPreset.Cloudflare,
    };

    public static IReadOnlyList<string> Servers(this DnsPreset preset) => preset switch
    {
        DnsPreset.TunnelBear => Array.Empty<string>(),
        DnsPreset.Cloudflare => new[] { "1.1.1.1", "1.0.0.1" },
        DnsPreset.Google => new[] { "8.8.8.8", "8.8.4.4" },
        DnsPreset.Quad9 => new[] { "9.9.9.9", "149.112.112.112" },
        DnsPreset.AdGuard => new[] { "94.140.14.14", "94.140.15.15" },
        _ => Array.Empty<string>(),
    };
}

public enum SplitTunnelMode
{
    All,
    Include,
    Exclude,
}

public static class SplitTunnelModeExtensions
{
    public static string ToId(this SplitTunnelMode mode) => mode switch
    {
        SplitTunnelMode.Include => "include",
        SplitTunnelMode.Exclude => "exclude",
        _ => "all",
    };

    public static SplitTunnelMode ParseSplitTunnelMode(string? id) => id?.Trim().ToLowerInvariant() switch
    {
        "include" => SplitTunnelMode.Include,
        "exclude" => SplitTunnelMode.Exclude,
        _ => SplitTunnelMode.All,
    };
}

public enum AppThemeMode
{
    Dark,
    Light,
    System,
}

public static class AppThemeModeExtensions
{
    public static string ToId(this AppThemeMode mode) => mode switch
    {
        AppThemeMode.Light => "light",
        AppThemeMode.System => "system",
        _ => "dark",
    };

    public static AppThemeMode ParseThemeMode(string? id) => id?.Trim().ToLowerInvariant() switch
    {
        "light" => AppThemeMode.Light,
        "system" => AppThemeMode.System,
        _ => AppThemeMode.Dark,
    };
}

public enum AppLanguage
{
    Fa,
    En,
}

public static class AppLanguageExtensions
{
    public static string ToId(this AppLanguage lang) => lang == AppLanguage.En ? "en" : "fa";

    public static AppLanguage ParseLanguage(string? id) =>
        string.Equals(id?.Trim(), "en", StringComparison.OrdinalIgnoreCase)
            ? AppLanguage.En
            : AppLanguage.Fa;
}

public enum ConnectionMode
{
    Vpn,
    Proxy,
}

public static class ConnectionModeExtensions
{
    public static string ToId(this ConnectionMode mode) => mode == ConnectionMode.Proxy ? "proxy" : "vpn";

    public static ConnectionMode ParseConnectionMode(string? id) =>
        string.Equals(id?.Trim(), "proxy", StringComparison.OrdinalIgnoreCase)
            ? ConnectionMode.Proxy
            : ConnectionMode.Vpn;
}

public enum ServerFilter
{
    All,
    Favorites,
    TunnelBear,
    Proton,
    Custom,
}

public static class ServerFilterExtensions
{
    public static string ToId(this ServerFilter filter) => filter switch
    {
        ServerFilter.Favorites => "favorites",
        ServerFilter.TunnelBear => "tunnelbear",
        ServerFilter.Proton => "proton",
        ServerFilter.Custom => "custom",
        _ => "all",
    };

    public static ServerFilter ParseServerFilter(string? id) => id?.Trim().ToLowerInvariant() switch
    {
        "favorites" => ServerFilter.Favorites,
        "tunnelbear" => ServerFilter.TunnelBear,
        "proton" => ServerFilter.Proton,
        "custom" => ServerFilter.Custom,
        _ => ServerFilter.All,
    };
}
