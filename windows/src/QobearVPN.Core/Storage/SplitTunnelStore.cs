using System.Text.Json;
using System.Text.Json.Serialization;
using QobearVPN.Core.Models;

namespace QobearVPN.Core.Storage;

public sealed record SplitTunnelConfig(
    SplitTunnelMode Mode = SplitTunnelMode.All,
    IReadOnlySet<string>? Rules = null
)
{
    public IReadOnlySet<string> EffectiveRules => Rules ?? (IReadOnlySet<string>)new HashSet<string>(StringComparer.OrdinalIgnoreCase);
}

public sealed class SplitTunnelStore
{
    private sealed class PersistedDto
    {
        [JsonPropertyName("mode")] public string? Mode { get; set; }
        [JsonPropertyName("rules")] public List<string>? Rules { get; set; }
    }

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private static readonly Lazy<SplitTunnelStore> DefaultInstance =
        new(() => new SplitTunnelStore(Path.Combine(AppPaths.DataDir(), "split_tunnel.json")));

    private readonly string _filePath;
    private readonly object _gate = new();
    private SplitTunnelConfig _current;

    public static SplitTunnelStore Instance => DefaultInstance.Value;
    public static SplitTunnelStore CreateForTest(string filePath) => new(filePath);

    public SplitTunnelConfig Current
    {
        get { lock (_gate) return _current; }
    }

    public event Action<SplitTunnelConfig>? ConfigChanged;

    private SplitTunnelStore(string filePath)
    {
        _filePath = filePath;
        _current = ReadFromDisk();
    }

    private SplitTunnelConfig ReadFromDisk()
    {
        if (!File.Exists(_filePath)) return new SplitTunnelConfig();
        try
        {
            var dto = JsonSerializer.Deserialize<PersistedDto>(File.ReadAllText(_filePath));
            if (dto == null) return new SplitTunnelConfig();
            var mode = SplitTunnelModeExtensions.ParseSplitTunnelMode(dto.Mode);
            var set = (dto.Rules ?? new List<string>())
                .Select(r => r.Trim().ToLowerInvariant())
                .Where(r => r.Length > 0)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            return new SplitTunnelConfig(mode, set);
        }
        catch
        {
            return new SplitTunnelConfig();
        }
    }

    public void Save(SplitTunnelMode mode, IEnumerable<string> rules)
    {
        SplitTunnelConfig next;
        lock (_gate)
        {
            var normalized = rules
                .Select(r => r.Trim().ToLowerInvariant())
                .Where(r => r.Length > 0)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            next = new SplitTunnelConfig(mode, normalized);
            var dto = new PersistedDto
            {
                Mode = mode.ToId(),
                Rules = normalized.OrderBy(r => r, StringComparer.Ordinal).ToList(),
            };
            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = _filePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(dto, JsonOpts));
            File.Move(tmp, _filePath, overwrite: true);
            _current = next;
        }
        ConfigChanged?.Invoke(next);
    }
}
