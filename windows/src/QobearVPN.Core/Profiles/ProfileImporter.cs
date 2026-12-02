using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using QobearVPN.Core.Models;

namespace QobearVPN.Core.Profiles;

public sealed class ProfileImportException : Exception
{
    public string? MissingCompanion { get; }

    public ProfileImportException(string message, string? missingCompanion = null)
        : base(message)
    {
        MissingCompanion = missingCompanion;
    }
}

public static class ProfileImporter
{
    public const int MaxBytes = 1_048_576;

    private static readonly HashSet<string> FileDirectives = new(StringComparer.OrdinalIgnoreCase)
    {
        "ca", "cert", "key", "tls-auth", "tls-crypt", "tls-crypt-v2", "extra-certs"
    };

    private static readonly HashSet<string> AllowedDirectives = new(StringComparer.OrdinalIgnoreCase)
    {
        "client", "dev", "dev-type", "proto", "remote", "port", "rport", "nobind",
        "remote-cert-tls", "verify-x509-name", "peer-fingerprint", "persist-key", "persist-tun",
        "reneg-sec", "dhcp-option", "redirect-gateway", "redirect-private", "route", "route-ipv6",
        "route-metric", "route-nopull", "route-delay", "route-gateway", "verb", "mute",
        "auth-user-pass", "auth-nocache", "data-ciphers", "cipher", "data-ciphers-fallback",
        "auth", "tls-version-min", "tls-version-max", "tls-cipher", "tls-ciphersuites",
        "tls-client", "key-direction", "resolv-retry", "connect-retry", "connect-retry-max",
        "connect-timeout", "server-poll-timeout", "remote-random", "remote-random-hostname",
        "explicit-exit-notify", "tun-mtu", "mssfix", "sndbuf", "rcvbuf", "ping",
        "ping-restart", "keepalive", "pull", "topology", "ifconfig", "ifconfig-ipv6", "auth-retry",
        "ca", "cert", "key", "tls-auth", "tls-crypt", "tls-crypt-v2", "extra-certs"
    };

    private static readonly HashSet<string> WeakCiphers = new(StringComparer.OrdinalIgnoreCase)
    {
        "none", "null", "rc4", "des-cbc", "des-ede-cbc", "des-ede3-cbc", "bf-cbc"
    };

    private static readonly HashSet<string> WeakAuths = new(StringComparer.OrdinalIgnoreCase)
    {
        "none", "null", "md5", "sha1"
    };

    private static readonly HashSet<string> AllowedRemoteProtos = new(StringComparer.OrdinalIgnoreCase)
    {
        "udp", "udp4", "udp6", "tcp-client", "tcp4-client", "tcp6-client", "tcp"
    };

    public static Profile Parse(
        string name,
        string text,
        IReadOnlyDictionary<string, string>? companions = null,
        bool isCustom = false,
        ProfileProvider provider = ProfileProvider.Custom)
    {
        if (Encoding.UTF8.GetByteCount(text) > MaxBytes || text.Contains('\0'))
            throw new ProfileImportException("Profile too large or contains invalid characters");

        var cleanText = text.StartsWith('\uFEFF') ? text[1..] : text;
        var lines = cleanText.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).ToList();

        var outLines = new List<string>();
        var directives = new List<List<string>>();
        string? block = null;
        var blockContent = new StringBuilder();
        string? skipping = null;
        bool hasCa = false;
        bool controlAuth = false;
        bool inlineAuth = false;

        foreach (var line in lines)
        {
            if (skipping != null)
            {
                if (line == $"</{skipping}>") skipping = null;
                continue;
            }
            if (block != null)
            {
                outLines.Add(line);
                if (line == $"</{block}>")
                {
                    if (block == "ca") ValidateX509Certificate(blockContent.ToString());
                    blockContent.Clear();
                    block = null;
                }
                else
                {
                    blockContent.Append(line).Append('\n');
                }
                continue;
            }

            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#') || line.StartsWith(';'))
                continue;

            if (line.StartsWith('<'))
            {
                var tag = line.Length >= 2 && line.EndsWith('>') ? line[1..^1] : string.Empty;
                if (line != $"<{tag}>" || tag.StartsWith('/') || string.IsNullOrEmpty(tag))
                    throw new ProfileImportException($"Malformed inline XML tag: {line}");

                if (tag == "auth-user-pass")
                {
                    inlineAuth = true;
                    block = tag;
                    outLines.Add(line);
                    continue;
                }
                if (!FileDirectives.Contains(tag))
                {
                    skipping = tag;
                    continue;
                }
                if (tag == "ca") hasCa = true;
                if (tag.StartsWith("tls-", StringComparison.OrdinalIgnoreCase)) controlAuth = true;
                block = tag;
                blockContent.Clear();
                outLines.Add(line);
                continue;
            }

            var words = Tokenize(line);
            if (words.Count == 0) continue;
            var key = words[0].StartsWith("--") ? words[0][2..].ToLowerInvariant() : words[0].ToLowerInvariant();
            if (!AllowedDirectives.Contains(key)) continue;

            var parts = new List<string> { key };
            if (key != "auth-user-pass") parts.AddRange(words.Skip(1));
            ValidateSecurityPolicy(key, parts);

            if (FileDirectives.Contains(key))
            {
                if (parts.Count is < 2 or > 3)
                    throw new ProfileImportException("Invalid certificate reference");
                var fileRef = parts[1];
                if (fileRef.Contains('/') || fileRef.Contains('\\') || fileRef.Contains(':') || fileRef == "..")
                    throw new ProfileImportException($"Invalid companion reference: {fileRef}");
                if (companions == null || !companions.TryGetValue(fileRef, out var content))
                    throw new ProfileImportException($"Missing companion file: {fileRef}", fileRef);
                if (Encoding.UTF8.GetByteCount(content) > MaxBytes || content.Contains('\0') || content.Contains($"</{key}>", StringComparison.Ordinal))
                    throw new ProfileImportException($"Invalid companion content: {fileRef}");

                if (key == "ca")
                {
                    ValidateX509Certificate(content);
                    hasCa = true;
                }
                if (key.StartsWith("tls-", StringComparison.OrdinalIgnoreCase)) controlAuth = true;
                var canonical = string.Join('\n', content.Trim().Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()));
                outLines.Add($"<{key}>\n{canonical}\n</{key}>");
                if (parts.Count == 3)
                {
                    if (key != "tls-auth" || (parts[2] != "0" && parts[2] != "1"))
                        throw new ProfileImportException("Invalid key-direction");
                    outLines.Add($"key-direction {parts[2]}");
                }
            }
            else
            {
                directives.Add(parts);
                if (key != "verb" && key != "mute" && key != "auth-nocache")
                {
                    outLines.Add(string.Join(' ', parts.Select(Quote)));
                }
            }
        }

        if (block != null || skipping != null)
            throw new ProfileImportException("Unclosed inline section");

        if (inlineAuth)
        {
            var auth = Profile.InlineCredentials(string.Join('\n', outLines));
            if (auth == null || string.IsNullOrWhiteSpace(auth.Value.Username))
                throw new ProfileImportException("Invalid inline credentials");
        }

        if (!hasCa && !directives.Any(d => d[0] == "peer-fingerprint"))
            throw new ProfileImportException("A CA certificate or peer-fingerprint is required");

        if (!directives.Any(d => d[0] == "remote-cert-tls" && d.ElementAtOrDefault(1) == "server") &&
            !directives.Any(d => d[0] == "peer-fingerprint"))
        {
            outLines.Add("remote-cert-tls server");
        }

        var defaultProto = directives.LastOrDefault(d => d[0] == "proto")?.ElementAtOrDefault(1) ?? "udp";
        var defaultPort = directives.LastOrDefault(d => d[0] is "port" or "rport")?.ElementAtOrDefault(1) ?? "1194";

        var remotes = directives.Where(d => d[0] == "remote").Select(d =>
        {
            var host = d.ElementAtOrDefault(1) ?? throw new ProfileImportException("Missing remote host");
            var portStr = d.ElementAtOrDefault(2) ?? defaultPort;
            if (!int.TryParse(portStr, out int port))
                throw new ProfileImportException("Invalid remote port");
            var proto = d.ElementAtOrDefault(3) ?? defaultProto;
            if (port is < 1 or > 65535 || host.Any(char.IsWhiteSpace) || !AllowedRemoteProtos.Contains(proto))
                throw new ProfileImportException("Invalid remote directive");
            return new Remote(host, port, proto);
        }).ToList();

        if (remotes.Count == 0)
            throw new ProfileImportException("No remote server defined");

        var config = string.Join('\n', outLines) + "\nverb 3\n";
        if (Encoding.UTF8.GetByteCount(config) > MaxBytes)
            throw new ProfileImportException("Expanded profile exceeds limit");

        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(config))).ToLowerInvariant();

        var cleanName = name;
        foreach (var suffix in new[] { ".txt", ".ovpn", "-TCP-connect-fix", "-connect-fix" })
        {
            if (cleanName.EndsWith(suffix, StringComparison.Ordinal))
                cleanName = cleanName[..^suffix.Length];
        }
        if (cleanName.Length > 120) cleanName = cleanName[..120];

        return new Profile(
            Id: id,
            Name: cleanName,
            Config: config,
            Remotes: remotes,
            Provider: isCustom ? ProfileProvider.Custom : provider,
            AuthenticatedControl: controlAuth,
            IsCustom: isCustom);
    }

    private static void ValidateSecurityPolicy(string key, List<string> parts)
    {
        switch (key)
        {
            case "dev":
                if (parts.ElementAtOrDefault(1)?.StartsWith("tun", StringComparison.OrdinalIgnoreCase) != true)
                    throw new ProfileImportException("Only TUN profiles are supported");
                break;
            case "cipher":
            case "data-ciphers-fallback":
                var c = parts.ElementAtOrDefault(1);
                if (c != null && WeakCiphers.Contains(c))
                    throw new ProfileImportException($"Insecure cipher rejected: {c}");
                break;
            case "data-ciphers":
                var list = (parts.ElementAtOrDefault(1) ?? string.Empty).Split(':');
                if (list.Any(x => WeakCiphers.Contains(x.Trim())))
                    throw new ProfileImportException("Insecure data-ciphers entry rejected");
                break;
            case "auth":
                var a = parts.ElementAtOrDefault(1);
                if (a != null && WeakAuths.Contains(a))
                    throw new ProfileImportException($"Insecure HMAC auth rejected: {a}");
                break;
            case "tls-version-min":
                if (double.TryParse(parts.ElementAtOrDefault(1), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v < 1.2)
                    throw new ProfileImportException("TLS < 1.2 is not permitted");
                break;
            case "remote-cert-tls":
                if (!string.Equals(parts.ElementAtOrDefault(1), "server", StringComparison.OrdinalIgnoreCase))
                    throw new ProfileImportException("remote-cert-tls must require server");
                break;
        }
    }

    private static void ValidateX509Certificate(string pem)
    {
        try
        {
            var col = new X509Certificate2Collection();
            col.ImportFromPem(pem.Trim());
            if (col.Count == 0) throw new ProfileImportException("Invalid CA certificate");
            foreach (var cert in col) cert.Dispose();
        }
        catch (ProfileImportException)
        {
            throw;
        }
        catch
        {
            throw new ProfileImportException("Invalid CA certificate");
        }
    }

    private static string Quote(string s)
    {
        if (s.Any(c => char.IsWhiteSpace(c) || c is '\'' or '"' or '\\') || s.StartsWith('#') || s.StartsWith(';'))
            return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        return s;
    }

    private static List<string> Tokenize(string line)
    {
        var result = new List<string>();
        var word = new StringBuilder();
        char? quote = null;
        bool escaped = false;

        foreach (char c in line)
        {
            if (escaped)
            {
                word.Append(c);
                escaped = false;
            }
            else if (c == '\\' && quote != '\'')
            {
                escaped = true;
            }
            else if (quote.HasValue)
            {
                if (c == quote.Value) quote = null;
                else word.Append(c);
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c is '#' or ';')
            {
                break;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (word.Length > 0)
                {
                    result.Add(word.ToString());
                    word.Clear();
                }
            }
            else
            {
                word.Append(c);
            }
        }

        if (word.Length > 0) result.Add(word.ToString());
        return result;
    }
}
