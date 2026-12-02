namespace QobearVPN.Core.Models;

public enum AuthState
{
    Unknown,
    Accepted,
    Failed,
}

public enum AccountProvider
{
    TunnelBear,
    Proton,
}

public enum ProfileProvider
{
    TunnelBear,
    Proton,
    Custom,
}

public static class ProviderExtensions
{
    public static string ToId(this AccountProvider p) => p == AccountProvider.Proton ? "proton" : "tunnelbear";

    public static AccountProvider ParseAccountProvider(string? id) =>
        string.Equals(id?.Trim(), "proton", StringComparison.OrdinalIgnoreCase)
            ? AccountProvider.Proton
            : AccountProvider.TunnelBear;

    public static string ToId(this ProfileProvider p) => p switch
    {
        ProfileProvider.TunnelBear => "tunnelbear",
        ProfileProvider.Proton => "proton",
        _ => "custom",
    };

    public static ProfileProvider ParseProfileProvider(string? id) => id?.Trim().ToLowerInvariant() switch
    {
        "tunnelbear" => ProfileProvider.TunnelBear,
        "proton" => ProfileProvider.Proton,
        _ => ProfileProvider.Custom,
    };
}

public sealed record Account(
    string Id,
    string Username,
    AccountProvider Provider = AccountProvider.TunnelBear,
    AuthState Auth = AuthState.Unknown,
    long? LastConnected = null,
    string? LastError = null,
    string? CredentialRef = null
)
{
    public string EffectiveCredentialRef => string.IsNullOrEmpty(CredentialRef) ? Id : CredentialRef;
}

public sealed record Remote(string Host, int Port, string Protocol);

public sealed record ProbeResult(
    long? Millis,
    long CheckedAt,
    string Method,
    string? Error = null,
    IReadOnlyList<string>? Healthy = null
)
{
    public bool IsReachable => Millis.HasValue && Error == null;
    public IReadOnlyList<string> HealthyHosts => Healthy ?? Array.Empty<string>();
}

public sealed record Profile(
    string Id,
    string Name,
    string Config,
    IReadOnlyList<Remote> Remotes,
    ProfileProvider Provider = ProfileProvider.Custom,
    bool AuthenticatedControl = false,
    bool Favorite = false,
    bool IsCustom = false,
    bool HasSavedCredentials = false,
    ProbeResult? Probe = null
)
{
    public (string Username, string Password)? OwnCredentials => InlineCredentials(Config);

    public bool SelfContained
    {
        get
        {
            if (OwnCredentials != null) return true;
            foreach (var raw in Config.Split('\n'))
            {
                if (raw.Trim().StartsWith("auth-user-pass", StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            return true;
        }
    }

    public static (string Username, string Password)? InlineCredentials(string config)
    {
        var lines = config.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).ToList();
        var start = lines.IndexOf("<auth-user-pass>");
        if (start < 0) return null;
        var end = lines.IndexOf("</auth-user-pass>", start + 1);
        if (end <= start) return null;
        var body = lines.Skip(start + 1).Take(end - start - 1).Where(l => !string.IsNullOrEmpty(l)).ToList();
        if (body.Count == 0) return null;
        return (body[0], body.Count > 1 ? body[1] : string.Empty);
    }
}

public enum ConnectionPhase
{
    Disconnected,
    Connecting,
    Connected,
    Reconnecting,
    Disconnecting,
    Error,
}

public static class ConnectionPhaseExtensions
{
    public static bool IsActive(this ConnectionPhase phase) =>
        phase != ConnectionPhase.Disconnected && phase != ConnectionPhase.Error;
}

public sealed record TrafficSample(long RxPerSec, long TxPerSec);

public sealed record OpenVpnConnection(
    ConnectionPhase Phase = ConnectionPhase.Disconnected,
    string? ProfileId = null,
    string? AccountId = null,
    BypassRegion BypassRegion = BypassRegion.Iran,
    ConnectionMode ConnectionMode = ConnectionMode.Vpn,
    int ProxyPort = 10808,
    long? ConnectedAt = null,
    long Received = 0,
    long Sent = 0,
    long RxSpeedBps = 0,
    long TxSpeedBps = 0,
    IReadOnlyList<TrafficSample>? SpeedHistory = null,
    string? Error = null,
    string? Detail = null,
    string? ExitIp = null,
    string? ExitCountry = null,
    bool UsingService = false,
    bool KillSwitchActive = false
)
{
    public bool Active => Phase.IsActive();
    public IReadOnlyList<TrafficSample> History => SpeedHistory ?? Array.Empty<TrafficSample>();
}

public static class ServerPolicy
{
    private const long ProbeFreshMs = 10 * 60 * 1000L;

    public static Profile? Fastest(IEnumerable<Profile> profiles, long nowMs, bool allowStale = false)
    {
        return profiles
            .Where(p => p.Probe is { IsReachable: true, Millis: not null } probe &&
                        (allowStale || (nowMs - probe.CheckedAt >= 0 && nowMs - probe.CheckedAt <= ProbeFreshMs)))
            .OrderBy(p => p.Probe!.Millis!.Value)
            .FirstOrDefault();
    }

    public static async Task<List<(T Item, ProbeResult Result)>> CollectFirstReachableAsync<T>(
        IReadOnlyList<T> candidates,
        int targetCount,
        int concurrency,
        Func<T, CancellationToken, Task<ProbeResult>> probe,
        Action<T, ProbeResult>? onEachResult = null,
        CancellationToken cancellationToken = default)
    {
        if (candidates.Count == 0 || targetCount <= 0)
            return new List<(T, ProbeResult)>();

        using var sem = new SemaphoreSlim(Math.Max(1, concurrency));
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var gate = new object();
        var reached = new List<(T, ProbeResult)>(targetCount);

        var tasks = candidates.Select(async item =>
        {
            try
            {
                await sem.WaitAsync(linkedCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            try
            {
                if (linkedCts.IsCancellationRequested) return;
                var res = await probe(item, linkedCts.Token).ConfigureAwait(false);
                onEachResult?.Invoke(item, res);
                if (res.IsReachable && res.Millis.HasValue)
                {
                    var cancelOthers = false;
                    lock (gate)
                    {
                        if (reached.Count < targetCount)
                        {
                            reached.Add((item, res));
                            if (reached.Count >= targetCount) cancelOthers = true;
                        }
                    }
                    if (cancelOthers) linkedCts.Cancel();
                }
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                sem.Release();
            }
        }).ToArray();

        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        lock (gate)
        {
            return reached.ToList();
        }
    }
}
