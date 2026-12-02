using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace QobearVPN.Core.Profiles;

public static class ConfigArchiveExtractor
{
    public const int MaxSelectedItems = 120;
    public const int MaxArchiveEntries = 200;
    public const int MaxEntryBytes = ProfileImporter.MaxBytes;
    public const int MaxTotalBytes = 16 * 1024 * 1024;

    private static readonly HashSet<string> CompanionExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "crt", "key", "pem"
    };

    private static readonly Regex OvpnRemoteRegex = new(@"^\s*remote\s+\S+", RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly Regex OvpnClientRegex = new(@"^\s*client\s*$", RegexOptions.Multiline | RegexOptions.Compiled);

    public static Dictionary<string, string> CollectFromInputs(IReadOnlyList<(string Name, byte[] Bytes)> inputs)
    {
        if (inputs.Count > MaxSelectedItems)
            throw new InvalidOperationException("Too many files selected");

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        long totalBytes = 0;
        int archiveEntriesSeen = 0;

        foreach (var (rawName, bytes) in inputs)
        {
            if (IsZipPayload(rawName, bytes))
            {
                using var ms = new MemoryStream(bytes, writable: false);
                using var archive = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: false);
                foreach (var entry in archive.Entries)
                {
                    archiveEntriesSeen++;
                    if (archiveEntriesSeen > MaxArchiveEntries)
                        throw new InvalidOperationException("Archive contains too many entries");

                    if (string.IsNullOrEmpty(entry.Name)) continue; // directory
                    var entryPath = entry.FullName.Replace('\\', '/');
                    if (entryPath.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase)) continue;
                    var baseName = SafeBasename(entryPath);
                    if (baseName == null || baseName.StartsWith('.')) continue;

                    var lower = baseName.ToLowerInvariant();
                    var dot = lower.LastIndexOf('.');
                    var ext = dot >= 0 ? lower[(dot + 1)..] : string.Empty;
                    bool candidateProfile = lower.EndsWith(".ovpn", StringComparison.Ordinal) ||
                                            lower.EndsWith(".ovpn.txt", StringComparison.Ordinal) ||
                                            ext == "conf";
                    bool candidateCompanion = CompanionExtensions.Contains(ext);
                    if (!candidateProfile && !candidateCompanion && ext != "txt") continue;

                    using var es = entry.Open();
                    var extracted = ReadBoundedEntry(es, MaxEntryBytes);
                    totalBytes += extracted.Length;
                    if (totalBytes > MaxTotalBytes)
                        throw new InvalidOperationException("Extracted import size limit exceeded");

                    var text = Encoding.UTF8.GetString(extracted);
                    if (candidateCompanion)
                        AddUnique(result, baseName, text);
                    else if (candidateProfile || LooksLikeOvpn(text))
                        AddUnique(result, NormalizeOvpnName(baseName, text), text);
                }
            }
            else
            {
                totalBytes += bytes.Length;
                if (totalBytes > MaxTotalBytes)
                    throw new InvalidOperationException("Import size limit exceeded");
                var baseName = SafeBasename(rawName) ?? $"profile_{result.Count + 1}.ovpn";
                var text = Encoding.UTF8.GetString(bytes);
                var finalName = LooksLikeOvpn(text) && !IsKnownOvpnExtension(baseName)
                    ? NormalizeOvpnName(baseName, text)
                    : baseName;
                AddUnique(result, finalName, text);
            }
        }

        return result;
    }

    private static bool IsZipPayload(string name, byte[] bytes)
    {
        if (bytes.Length >= 4 && bytes[0] == 0x50 && bytes[1] == 0x4B && (bytes[2] == 0x03 || bytes[2] == 0x05))
            return true;
        return name.Trim().EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
    }

    private static byte[] ReadBoundedEntry(Stream input, int maxBytes)
    {
        using var outMs = new MemoryStream();
        var buf = new byte[8192];
        int n;
        while ((n = input.Read(buf, 0, buf.Length)) > 0)
        {
            if (outMs.Length + n > maxBytes)
                throw new InvalidOperationException("Archive entry exceeds maximum profile size");
            outMs.Write(buf, 0, n);
        }
        return outMs.ToArray();
    }

    private static string? SafeBasename(string raw)
    {
        var norm = raw.Replace('\\', '/');
        var slash = norm.LastIndexOf('/');
        var baseName = (slash >= 0 ? norm[(slash + 1)..] : norm).Trim();
        if (baseName.Length > 160) baseName = baseName[..160];
        if (string.IsNullOrEmpty(baseName) || baseName is "." or ".." || baseName.Contains('\0'))
            return null;
        return baseName;
    }

    private static bool LooksLikeOvpn(string text) =>
        OvpnRemoteRegex.IsMatch(text) &&
        (OvpnClientRegex.IsMatch(text) || text.Contains("<ca>", StringComparison.Ordinal));

    private static bool IsKnownOvpnExtension(string name) =>
        name.EndsWith(".ovpn", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".ovpn.txt", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeOvpnName(string name, string text)
    {
        if (IsKnownOvpnExtension(name)) return name;
        if (!LooksLikeOvpn(text) && !name.EndsWith(".conf", StringComparison.OrdinalIgnoreCase)) return name;
        var dot = name.LastIndexOf('.');
        var stem = dot > 0 ? name[..dot] : name;
        var combined = $"{stem}.ovpn";
        return combined.Length > 160 ? combined[..160] : combined;
    }

    private static void AddUnique(Dictionary<string, string> target, string preferredName, string content)
    {
        var key = preferredName;
        int counter = 2;
        while (target.ContainsKey(key))
        {
            var dot = preferredName.LastIndexOf('.');
            if (dot > 0)
            {
                var stem = preferredName[..dot];
                var ext = preferredName[(dot + 1)..];
                key = $"{stem}_{counter}.{ext}";
            }
            else
            {
                key = $"{preferredName}_{counter}";
            }
            if (key.Length > 160) key = key[..160];
            counter++;
        }
        target[key] = content;
    }
}
