using System.Net;
using System.Net.Sockets;
using QobearVPN.Core.Models;
using QobearVPN.Core.Native;
using QobearVPN.Core.Profiles;
using QobearVPN.Core.Relay;
using QobearVPN.Core.Storage;

namespace QobearVPN.Core.Probe;

public abstract record AccountVerifyResult
{
    public sealed record Verified : AccountVerifyResult;
    public sealed record AuthFailed : AccountVerifyResult;
    public sealed record NetworkError(string Reason) : AccountVerifyResult;
}

public static class AccountVerifier
{
    private const string Tag = "AccountVerify";
    private const int TimeoutSec = 6;
    private const int HardTimeoutMs = 7_500;
    private static readonly HashSet<string> PreferredHubIsos = new(StringComparer.OrdinalIgnoreCase)
    {
        "DE", "NL", "FI", "SE", "GB", "CH", "CA", "US", "JP", "SG"
    };

    public static async Task<AccountVerifyResult> VerifyAsync(
        AccountProvider provider,
        string username,
        string password,
        IReadOnlyList<Profile> profiles,
        BypassRegion bypassRegion,
        bool dpiBypass,
        CancellationToken ct = default)
    {
        if (!QobearCoreInterop.IsAvailable())
            return new AccountVerifyResult.NetworkError("CORE_UNAVAILABLE");

        var matching = profiles.Where(p => provider switch
        {
            AccountProvider.TunnelBear => ProfileRuntime.IsTunnelBear(p),
            AccountProvider.Proton => ProfileRuntime.IsProton(p),
            _ => false,
        }).ToList();

        var candidates = matching
            .OrderByDescending(p => p.Probe?.IsReachable == true)
            .ThenBy(p => p.Probe?.Millis ?? long.MaxValue)
            .ThenByDescending(p => PreferredHubIsos.Contains(CountryGeoMapper.Resolve(p).IsoCode ?? ""))
            .GroupBy(p => CountryGeoMapper.Resolve(p).IsoCode ?? p.Id)
            .Select(g => g.First())
            .Take(3)
            .ToList();

        if (candidates.Count == 0) candidates = matching.Take(3).ToList();
        if (candidates.Count == 0) return new AccountVerifyResult.NetworkError("NO_PROFILES");

        var adaptiveRelay = bypassRegion.EffectiveDpiRelay(true);
        var directRelay = bypassRegion.EffectiveDpiRelay(dpiBypass);

        var attempts = new List<(Profile Profile, RelayProfile? Relay)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in candidates)
        {
            if (seen.Add($"{p.Id}:{directRelay != null}"))
                attempts.Add((p, directRelay));
            if (!dpiBypass && adaptiveRelay != null && ProfileRuntime.SupportsTcpRelay(p))
            {
                if (seen.Add($"{p.Id}:True"))
                    attempts.Add((p, adaptiveRelay));
            }
        }

        var winner = new TaskCompletionSource<AccountVerifyResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? lastNetError = null;
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var jobs = attempts.Select(async attempt =>
        {
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(linkedCts.Token);
            attemptCts.CancelAfter(HardTimeoutMs);
            string outcome;
            try
            {
                outcome = await VerifySingleAsync(attempt.Profile, username, password, attempt.Relay, attemptCts.Token)
                    .ConfigureAwait(false);
            }
            catch
            {
                outcome = "NETWORK_ERROR:TIMEOUT";
            }

            if (outcome == "VERIFIED")
            {
                ConnectionLogStore.Append(Tag, $"{provider.ToId()} account verified via {attempt.Profile.Name} (dpi={attempt.Relay != null})");
                winner.TrySetResult(new AccountVerifyResult.Verified());
            }
            else if (outcome == "AUTH_FAILED")
            {
                ConnectionLogStore.Append(Tag, $"{provider.ToId()} account rejected (AUTH_FAILED)", isError: true);
                winner.TrySetResult(new AccountVerifyResult.AuthFailed());
            }
            else
            {
                Interlocked.Exchange(ref lastNetError, outcome.StartsWith("NETWORK_ERROR:", StringComparison.Ordinal)
                    ? outcome["NETWORK_ERROR:".Length..]
                    : outcome);
            }
        }).ToArray();

        _ = Task.WhenAll(jobs).ContinueWith(_ =>
        {
            if (!winner.Task.IsCompleted)
            {
                winner.TrySetResult(new AccountVerifyResult.NetworkError(lastNetError ?? "TIMEOUT"));
            }
        }, TaskScheduler.Default);

        var result = await winner.Task.ConfigureAwait(false);
        linkedCts.Cancel();
        if (result is AccountVerifyResult.NetworkError ne)
        {
            ConnectionLogStore.Append(Tag, $"{provider.ToId()} verification unreachable: {ne.Reason}", isError: true);
        }
        return result;
    }

    private static async Task<string> VerifySingleAsync(
        Profile profile,
        string username,
        string password,
        RelayProfile? relay,
        CancellationToken ct)
    {
        long handle = QobearCoreInterop.CreateClient();
        if (handle == 0) return "NETWORK_ERROR:CORE_UNAVAILABLE";
        SplitBypassRelay? tempRelay = null;

        try
        {
            bool useRelay = relay != null && ProfileRuntime.SupportsTcpRelay(profile);
            string rawConfig;
            if (useRelay)
            {
                var endpoints = new List<(string Host, int Port)>();
                foreach (var rem in profile.Remotes)
                {
                    IPAddress[] ips = Array.Empty<IPAddress>();
                    try
                    {
                        using var dnsCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        dnsCts.CancelAfter(2_000);
                        ips = await Dns.GetHostAddressesAsync(rem.Host, dnsCts.Token).ConfigureAwait(false);
                    }
                    catch { }

                    var v4 = ips.Where(a => a.AddressFamily == AddressFamily.InterNetwork).Select(a => a.ToString()).ToList();
                    if (v4.Count == 0) v4.Add(rem.Host);
                    int port = ProfileRuntime.IsTunnelBear(profile) ? ProfileRuntime.TunnelBearTcpPort : rem.Port;
                    foreach (var ip in v4) endpoints.Add((ip, port));
                }

                tempRelay = new SplitBypassRelay(endpoints.Distinct().ToArray(), relay!);
                tempRelay.Start();
                rawConfig = ProfileRuntime.Effective(profile, ProfileRuntime.IsTunnelBear(profile), tempRelay.LocalPort);
            }
            else
            {
                rawConfig = ProfileRuntime.Effective(profile, ProfileRuntime.IsTunnelBear(profile), null);
            }

            using var reg = ct.Register(() =>
            {
                QobearCoreInterop.StopClient(handle);
                tempRelay?.Dispose();
            });

            return await Task.Run(
                () => QobearCoreInterop.VerifyCredentials(handle, rawConfig, username, password, TimeoutSec),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return "NETWORK_ERROR:TIMEOUT";
        }
        catch (Exception ex)
        {
            ConnectionLogStore.Append(Tag, $"Verify failed: {ex.Message}", isError: true);
            return "NETWORK_ERROR:CORE_ERROR";
        }
        finally
        {
            tempRelay?.Dispose();
            QobearCoreInterop.ReleaseClient(handle);
        }
    }
}
