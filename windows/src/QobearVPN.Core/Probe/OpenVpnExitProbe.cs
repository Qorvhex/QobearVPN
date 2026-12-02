using System.Net;
using System.Text.Json;
using QobearVPN.Core.Storage;

namespace QobearVPN.Core.Probe;

public static class OpenVpnExitProbe
{
    private static readonly (string Url, string IpField, string CountryField)[] Endpoints =
    {
        ("https://ipinfo.io/json", "ip", "country"),
        ("https://ifconfig.co/json", "ip", "country_iso"),
        ("https://api.ipify.org?format=json", "ip", ""),
    };

    public static Task<(string Ip, string? Country)?> ProbeViaProxyAsync(int proxyPort, int timeoutMs, CancellationToken ct = default)
    {
        var handler = new HttpClientHandler
        {
            Proxy = new WebProxy($"http://127.0.0.1:{proxyPort}"),
            UseProxy = true,
        };
        return QueryEndpointsAsync(handler, timeoutMs, "via proxy", ct);
    }

    public static Task<(string Ip, string? Country)?> ProbeDirectVpnAsync(int timeoutMs, CancellationToken ct = default)
    {
        var handler = new HttpClientHandler
        {
            UseProxy = false,
        };
        return QueryEndpointsAsync(handler, timeoutMs, "via VPN", ct);
    }

    private static async Task<(string Ip, string? Country)?> QueryEndpointsAsync(
        HttpClientHandler handler,
        int timeoutMs,
        string label,
        CancellationToken ct)
    {
        using var client = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromMilliseconds(timeoutMs),
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "QobearVPN/2.0");

        foreach (var (rawUrl, ipField, ccField) in Endpoints)
        {
            try
            {
                using var resp = await client.GetAsync(rawUrl, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    ConnectionLogStore.Append("ExitProbe", $"{rawUrl} {label} returned HTTP {(int)resp.StatusCode}");
                    continue;
                }
                var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty(ipField, out var ipElem)) continue;
                var ip = ipElem.GetString();
                if (string.IsNullOrWhiteSpace(ip)) continue;

                string? cc = null;
                if (!string.IsNullOrEmpty(ccField) &&
                    doc.RootElement.TryGetProperty(ccField, out var ccElem))
                {
                    var rawCc = ccElem.GetString();
                    if (rawCc is { Length: 2 }) cc = rawCc;
                }
                return (ip, cc);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                ConnectionLogStore.Append("ExitProbe", $"{rawUrl} {label} failed: {ex.Message}");
            }
        }
        return null;
    }
}
