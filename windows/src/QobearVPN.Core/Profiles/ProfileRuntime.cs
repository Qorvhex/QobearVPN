using System.Text.RegularExpressions;
using QobearVPN.Core.Models;

namespace QobearVPN.Core.Profiles;

public static class ProfileRuntime
{
    public const int TunnelBearTcpPort = 7011;
    public const string FastestServerId = "__auto_fastest__";

    public static bool IsTunnelBear(Profile profile) =>
        !profile.IsCustom &&
        profile.Remotes.Count > 0 &&
        profile.Remotes.All(r => r.Host.EndsWith(".lazerpenguin.com", StringComparison.OrdinalIgnoreCase));

    public static bool IsProton(Profile profile) =>
        !profile.IsCustom &&
        profile.Provider == ProfileProvider.Proton &&
        profile.Remotes.Count > 0;

    public static ProfileProvider ProviderOf(Profile profile) => profile switch
    {
        { IsCustom: true } => ProfileProvider.Custom,
        _ when IsTunnelBear(profile) => ProfileProvider.TunnelBear,
        _ when IsProton(profile) => ProfileProvider.Proton,
        _ => ProfileProvider.Custom,
    };

    public static bool SupportsTcpRelay(Profile profile) =>
        IsTunnelBear(profile) ||
        profile.Remotes.FirstOrDefault()?.Protocol.StartsWith("tcp", StringComparison.OrdinalIgnoreCase) == true;

    public static string Effective(
        Profile profile,
        bool forceTcp,
        int? relayPort = null,
        IReadOnlyList<string>? customDns = null)
    {
        var dns = customDns ?? Array.Empty<string>();
        var raw = profile.Config.Replace("\r\n", "\n").Split('\n');
        var lines = new List<string>(raw.Length);
        bool inAuth = false;

        foreach (var line in raw)
        {
            var trimmed = line.Trim();
            if (trimmed == "<auth-user-pass>")
            {
                inAuth = true;
                lines.Add("auth-user-pass");
                continue;
            }
            if (inAuth)
            {
                if (trimmed == "</auth-user-pass>") inAuth = false;
                continue;
            }
            if (dns.Count > 0 && IsDnsDirective(trimmed)) continue;
            if (dns.Count > 0 &&
                trimmed.StartsWith("pull-filter", StringComparison.OrdinalIgnoreCase) &&
                trimmed.Contains("dns", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            lines.Add(line);
        }

        static string Directive(string s)
        {
            var t = s.Trim();
            var idx = t.IndexOf(' ');
            return (idx < 0 ? t : t[..idx]).ToLowerInvariant();
        }

        if (!lines.Any(l => Directive(l) == "cipher"))
        {
            var dataCiphersLine = lines.FirstOrDefault(l => Directive(l) == "data-ciphers")?.Trim();
            if (dataCiphersLine != null)
            {
                var sp = dataCiphersLine.IndexOf(' ');
                if (sp >= 0)
                {
                    var firstCipher = dataCiphersLine[(sp + 1)..].Split(':').FirstOrDefault()?.Trim();
                    if (!string.IsNullOrWhiteSpace(firstCipher))
                        lines.Add($"cipher {firstCipher}");
                }
            }
        }

        bool moveToTcp = (forceTcp || relayPort.HasValue) && IsTunnelBear(profile);
        if (moveToTcp)
        {
            for (int i = 0; i < lines.Count; i++)
            {
                var t = lines[i].Trim();
                switch (Directive(t))
                {
                    case "proto":
                        lines[i] = "proto tcp-client";
                        break;
                    case "remote":
                        var parts = Regex.Split(t, @"\s+");
                        if (parts.Length >= 2)
                        {
                            lines[i] = relayPort.HasValue
                                ? $"remote 127.0.0.1 {relayPort.Value} tcp-client"
                                : $"remote {parts[1]} {TunnelBearTcpPort} tcp-client";
                        }
                        break;
                    case "explicit-exit-notify":
                        lines[i] = string.Empty;
                        break;
                }
            }
        }
        else if (relayPort.HasValue)
        {
            bool replacedRemote = false;
            for (int i = 0; i < lines.Count; i++)
            {
                var t = lines[i].Trim();
                switch (Directive(t))
                {
                    case "proto":
                        lines[i] = "proto tcp-client";
                        break;
                    case "remote":
                        if (!replacedRemote)
                        {
                            replacedRemote = true;
                            lines[i] = $"remote 127.0.0.1 {relayPort.Value} tcp-client";
                        }
                        else
                        {
                            lines[i] = string.Empty;
                        }
                        break;
                    case "remote-random":
                    case "explicit-exit-notify":
                        lines[i] = string.Empty;
                        break;
                }
            }
        }

        var finalLines = new List<string>();
        if (dns.Count > 0)
        {
            finalLines.Add("pull-filter ignore \"dhcp-option DNS\"");
            finalLines.Add("pull-filter ignore \"dns\"");
        }
        finalLines.AddRange(lines.Where(l => !string.IsNullOrWhiteSpace(l)));
        foreach (var d in dns)
        {
            finalLines.Add($"dhcp-option DNS {d}");
        }

        return string.Join('\n', finalLines);
    }

    private static bool IsDnsDirective(string trimmedLine)
    {
        return trimmedLine.StartsWith("dhcp-option dns", StringComparison.OrdinalIgnoreCase) ||
               trimmedLine.StartsWith("dhcp-option dns6", StringComparison.OrdinalIgnoreCase);
    }
}
