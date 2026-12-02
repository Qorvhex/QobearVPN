using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace QobearVPN.Core.Storage;

public sealed class QobearVault
{
    private const byte VersionDpapi = 2;
    private const int MaxPlainBytes = 16_777_187;
    private static readonly Regex ValidNameRegex = new("^[a-zA-Z0-9_-]{1,100}$", RegexOptions.Compiled);
    private static readonly Regex ValidPrefixRegex = new("^[a-zA-Z0-9_-]{1,50}$", RegexOptions.Compiled);
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("QobearVPN.Vault.v2");

    private readonly string _directory;
    private readonly Func<byte[], byte[]> _protectFn;
    private readonly Func<byte[], byte[]> _unprotectFn;

    public QobearVault(
        string? directory = null,
        Func<byte[], byte[]>? protectFn = null,
        Func<byte[], byte[]>? unprotectFn = null)
    {
        _directory = directory ?? Path.Combine(AppPaths.DataDir(), "vault");
        Directory.CreateDirectory(_directory);
        _protectFn = protectFn ?? (plain => ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser));
        _unprotectFn = unprotectFn ?? (cipher => ProtectedData.Unprotect(cipher, Entropy, DataProtectionScope.CurrentUser));
    }

    private string EntryPath(string name)
    {
        if (!ValidNameRegex.IsMatch(name))
            throw new ArgumentException($"Invalid vault entry name: {name}", nameof(name));
        return Path.Combine(_directory, $"{name}.bin");
    }

    public bool Exists(string name) => File.Exists(EntryPath(name));

    public string? Read(string name)
    {
        var path = EntryPath(name);
        if (!File.Exists(path)) return null;
        var data = File.ReadAllBytes(path);
        if (data.Length < 2 || data.Length > 16_777_216 || data[0] != VersionDpapi)
            throw new InvalidDataException("Unsupported vault entry");
        var payload = data.AsSpan(1).ToArray();
        var plain = _unprotectFn(payload);
        return Encoding.UTF8.GetString(plain);
    }

    public void Write(string name, string plaintext)
    {
        var raw = Encoding.UTF8.GetBytes(plaintext);
        if (raw.Length > MaxPlainBytes)
            throw new InvalidOperationException("Encrypted vault size limit reached");
        var protectedBytes = _protectFn(raw);
        var outBytes = new byte[1 + protectedBytes.Length];
        outBytes[0] = VersionDpapi;
        Buffer.BlockCopy(protectedBytes, 0, outBytes, 1, protectedBytes.Length);

        var target = EntryPath(name);
        var tmp = Path.Combine(_directory, $"{name}.tmp");
        File.WriteAllBytes(tmp, outBytes);
        File.Move(tmp, target, overwrite: true);
    }

    public void Remove(string name)
    {
        try
        {
            var path = EntryPath(name);
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
        }
    }

    public void RemoveMatchingPrefix(string prefix)
    {
        if (!ValidPrefixRegex.IsMatch(prefix))
            throw new ArgumentException("Invalid vault prefix", nameof(prefix));
        if (!Directory.Exists(_directory)) return;
        foreach (var file in Directory.EnumerateFiles(_directory))
        {
            if (Path.GetFileName(file).StartsWith(prefix, StringComparison.Ordinal))
            {
                try { File.Delete(file); } catch { }
            }
        }
    }
}
