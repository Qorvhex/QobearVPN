using System.Net;
using System.Net.Sockets;
using System.Reflection;
using QobearVPN.Core.Models;
using QobearVPN.Core.Storage;

namespace QobearVPN.Core.Geo;

public sealed record ResolvedSplitRules(
    IReadOnlyList<CidrPrefix> Cidrs,
    IReadOnlyList<string> Domains
)
{
    public bool MatchesHostOrIp(string host, IPAddress? ip)
    {
        var clean = host.Trim().Trim('[', ']').TrimEnd('.').ToLowerInvariant();
        foreach (var rule in Domains)
        {
            var r = rule.ToLowerInvariant();
            if (r.StartsWith("*.", StringComparison.Ordinal))
            {
                var suffix = r[2..];
                if (clean == suffix || clean.EndsWith("." + suffix, StringComparison.Ordinal))
                    return true;
            }
            else if (r.StartsWith('.'))
            {
                var suffix = r[1..];
                if (clean == suffix || clean.EndsWith("." + suffix, StringComparison.Ordinal))
                    return true;
            }
            else
            {
                if (clean == r || clean.EndsWith("." + r, StringComparison.Ordinal))
                    return true;
            }
        }

        if (ip != null && ip.AddressFamily == AddressFamily.InterNetwork)
        {
            uint ipHost = CidrPrefix.Ipv4ToHostOrder(ip);
            foreach (var c in Cidrs)
            {
                if (c.Contains(ipHost)) return true;
            }
        }
        return false;
    }
}

public static class GeoBypassRouter
{
    public const int MaxWindowsBypassRoutes = 1536;

    public static readonly IReadOnlyList<CidrPrefix> LanIpv4Cidrs = new[]
    {
        "10.0.0.0/8",
        "100.64.0.0/10",
        "172.16.0.0/12",
        "192.168.0.0/16",
        "169.254.0.0/16",
    }.Select(c => CidrPrefix.Parse(c)!.Value).ToArray();

    public static IReadOnlyList<CidrPrefix> LoadCountryCidrs(BypassRegion region)
    {
        var asset = region.CidrAsset();
        if (asset == null) return Array.Empty<CidrPrefix>();
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            using var stream = asm.GetManifestResourceStream(asset);
            if (stream == null)
            {
                ConnectionLogStore.Append("GeoBypass", $"Missing embedded resource: {asset}", isError: true);
                return Array.Empty<CidrPrefix>();
            }
            using var reader = new StreamReader(stream);
            var list = new List<CidrPrefix>();
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                var parsed = CidrPrefix.Parse(line);
                if (parsed.HasValue) list.Add(parsed.Value);
            }
            return list;
        }
        catch (Exception ex)
        {
            ConnectionLogStore.Append("GeoBypass", $"Failed loading {asset}: {ex.Message}", isError: true);
            return Array.Empty<CidrPrefix>();
        }
    }

    public static IReadOnlyList<CidrPrefix> BuildBypassCidrs(
        IEnumerable<CidrPrefix> countryCidrs,
        bool lanBypass,
        IEnumerable<CidrPrefix>? extraCidrs = null,
        int cap = MaxWindowsBypassRoutes)
    {
        var combined = new List<CidrPrefix>();
        if (lanBypass) combined.AddRange(LanIpv4Cidrs);
        if (extraCidrs != null) combined.AddRange(extraCidrs);
        combined.AddRange(countryCidrs);

        return combined
            .Where(c => c.PrefixLen > 1)
            .Distinct()
            .Take(cap)
            .ToArray();
    }

    public static ResolvedSplitRules ParseSplitRules(IEnumerable<string> rules, bool resolveDomains = false)
    {
        var cidrs = new List<CidrPrefix>();
        var domains = new List<string>();

        foreach (var raw in rules)
        {
            var trimmed = raw.Trim();
            if (string.IsNullOrEmpty(trimmed)) continue;
            var parsed = CidrPrefix.Parse(trimmed);
            if (parsed.HasValue)
            {
                cidrs.Add(parsed.Value);
            }
            else
            {
                domains.Add(trimmed.ToLowerInvariant());
                if (resolveDomains && !trimmed.StartsWith('*') && !trimmed.StartsWith('.'))
                {
                    try
                    {
                        foreach (var addr in Dns.GetHostAddresses(trimmed))
                        {
                            if (addr.AddressFamily == AddressFamily.InterNetwork)
                            {
                                var hostCidr = CidrPrefix.Parse($"{addr}/32");
                                if (hostCidr.HasValue) cidrs.Add(hostCidr.Value);
                            }
                        }
                    }
                    catch
                    {
                    }
                }
            }
        }

        return new ResolvedSplitRules(
            cidrs.Distinct().ToArray(),
            domains.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
    }
}
