using System.IO.Compression;
using System.Net;
using System.Text;
using QobearVPN.Core.Geo;
using QobearVPN.Core.Ipc;
using QobearVPN.Core.Models;
using QobearVPN.Core.Profiles;
using QobearVPN.Core.Proxy;
using QobearVPN.Core.Storage;
using Xunit;

namespace QobearVPN.Core.Tests;

public sealed class WindowsCoreTests : IDisposable
{
    private readonly string _tempDir;

    public WindowsCoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "qobear_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void CountryCidrsLoadAndBuildBypassExcludesDefaultRoutes()
    {
        var irCidrs = GeoBypassRouter.LoadCountryCidrs(BypassRegion.Iran);
        Assert.True(irCidrs.Count > 100, $"Expected >100 IR CIDRs, got {irCidrs.Count}");

        var extra = new[]
        {
            CidrPrefix.Parse("0.0.0.0/0")!.Value,
            CidrPrefix.Parse("128.0.0.0/1")!.Value,
            CidrPrefix.Parse("185.143.232.0/22")!.Value,
        };
        var built = GeoBypassRouter.BuildBypassCidrs(irCidrs, lanBypass: true, extraCidrs: extra);
        Assert.All(built, c => Assert.True(c.PrefixLen > 1));
        Assert.Contains(built, c => c.Format() == "192.168.0.0/16");
        Assert.Contains(built, c => c.Format() == "185.143.232.0/22");
    }

    [Fact]
    public void SplitRulesMatchWildcardDomainsAndCidrs()
    {
        var parsed = GeoBypassRouter.ParseSplitRules(
            new[] { "*.ir", "digikala.com", "185.143.232.0/22", "9.9.9.9" },
            resolveDomains: false);

        Assert.True(parsed.MatchesHostOrIp("bankmellat.ir", null));
        Assert.True(parsed.MatchesHostOrIp("sub.digikala.com", null));
        Assert.False(parsed.MatchesHostOrIp("google.com", null));

        var insideCidr = IPAddress.Parse("185.143.233.10");
        var exactIp = IPAddress.Parse("9.9.9.9");
        var outside = IPAddress.Parse("1.1.1.1");

        Assert.True(parsed.MatchesHostOrIp("unknown", insideCidr));
        Assert.True(parsed.MatchesHostOrIp("dns.quad9.net", exactIp));
        Assert.False(parsed.MatchesHostOrIp("one.one.one.one", outside));
    }

    [Fact]
    public void SettingsAndSplitStoresPersistCleanly()
    {
        var settingsFile = Path.Combine(_tempDir, "settings.json");
        var store = SettingsStore.CreateForTest(settingsFile);
        store.Update(s => s with
        {
            OnboardingCompleted = true,
            Language = AppLanguage.En,
            ConnectionMode = ConnectionMode.Proxy,
            ProxyPort = 20808,
            AutoSystemProxy = false,
            MinimizeToTray = false,
            StartWithWindows = true,
            AutoConnectOnStartup = true,
        });

        var reloaded = SettingsStore.CreateForTest(settingsFile).Current;
        Assert.True(reloaded.OnboardingCompleted);
        Assert.Equal(AppLanguage.En, reloaded.Language);
        Assert.Equal(ConnectionMode.Proxy, reloaded.ConnectionMode);
        Assert.Equal(20808, reloaded.ProxyPort);
        Assert.False(reloaded.AutoSystemProxy);
        Assert.False(reloaded.MinimizeToTray);
        Assert.True(reloaded.StartWithWindows);
        Assert.True(reloaded.AutoConnectOnStartup);

        var splitFile = Path.Combine(_tempDir, "split.json");
        var splitStore = SplitTunnelStore.CreateForTest(splitFile);
        splitStore.Save(SplitTunnelMode.Exclude, new[] { "*.ir", "192.168.0.0/16" });

        var reloadedSplit = SplitTunnelStore.CreateForTest(splitFile).Current;
        Assert.Equal(SplitTunnelMode.Exclude, reloadedSplit.Mode);
        Assert.Contains("*.ir", reloadedSplit.EffectiveRules);
        Assert.Contains("192.168.0.0/16", reloadedSplit.EffectiveRules);
    }

    [Fact]
    public void BundledProfilesAndVaultRoundTripWork()
    {
        var vaultDir = Path.Combine(_tempDir, "vault");
        var vault = new QobearVault(
            vaultDir,
            protectFn: plain => plain.Select(b => (byte)(b ^ 0x5A)).ToArray(),
            unprotectFn: cipher => cipher.Select(b => (byte)(b ^ 0x5A)).ToArray());

        var repo = QobearRepository.CreateForTest(vault);
        var catalog = repo.Current;
        Assert.False(catalog.StorageError);

        int tbCount = catalog.Profiles.Count(ProfileRuntime.IsTunnelBear);
        int protonCount = catalog.Profiles.Count(p => p.Provider == ProfileProvider.Proton);
        Assert.True(tbCount >= 40, $"Expected >= 40 TunnelBear profiles, got {tbCount}");
        Assert.True(protonCount >= 100, $"Expected >= 100 Proton profiles, got {protonCount}");

        var acc = repo.SaveAccount(null, "user@example.com", "secret-pass", AccountProvider.TunnelBear);
        Assert.Equal("secret-pass", repo.Password(acc.Id));

        var reopened = QobearRepository.CreateForTest(vault);
        Assert.Single(reopened.Current.Accounts);
        Assert.Equal("secret-pass", reopened.Password(acc.Id));
    }

    [Fact]
    public void ProxyParsersAndAdBlockBehaveCorrectly()
    {
        Assert.Equal(("example.com", 443), LocalProxyServer.ParseConnectAuthority("example.com:443"));
        Assert.Equal(("example.com", 443), LocalProxyServer.ParseConnectAuthority("example.com"));
        Assert.Null(LocalProxyServer.ParseConnectAuthority("bad\r\nhost:443"));

        var target = LocalProxyServer.ParseHttpProxyTarget("http://example.com:8080/api?v=1", null);
        Assert.NotNull(target);
        Assert.Equal("example.com", target!.Host);
        Assert.Equal(8080, target.Port);
        Assert.Equal("/api?v=1", target.PathAndQuery);

        Assert.True(AdBlockFilter.IsBlocked("pagead2.googlesyndication.com"));
        Assert.False(AdBlockFilter.IsBlocked("example.org"));
        Assert.Equal(10808, AppSettings.ParseValidProxyPort("10808"));
        Assert.Null(AppSettings.ParseValidProxyPort("80"));
    }

    [Fact]
    public void ProfileImporterRejectsWeakCiphersAndMissingCa()
    {
        const string noCa = "client\ndev tun\nremote vpn.example.com 1194 udp\n";
        Assert.Throws<ProfileImportException>(() => ProfileImporter.Parse("bad.ovpn", noCa));

        const string weakCipher = "client\ndev tun\nremote vpn.example.com 1194 udp\ncipher none\npeer-fingerprint AA:BB\n";
        Assert.Throws<ProfileImportException>(() => ProfileImporter.Parse("weak.ovpn", weakCipher));

        const string validFp = "client\ndev tun\nremote vpn.example.com 443 tcp-client\ndata-ciphers AES-256-GCM\npeer-fingerprint AA:BB\n";
        var parsed = ProfileImporter.Parse("my-node.ovpn", validFp, isCustom: true);
        Assert.Equal("my-node", parsed.Name);
        Assert.True(parsed.SelfContained);
        var effective = ProfileRuntime.Effective(parsed, forceTcp: false, relayPort: 55555, customDns: new[] { "1.1.1.1" });
        Assert.Contains("remote 127.0.0.1 55555 tcp-client", effective);
        Assert.Contains("dhcp-option DNS 1.1.1.1", effective);
    }

    [Fact]
    public void ArchiveExtractorSanitizesPathsAndExtractsOvpn()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var e = zip.CreateEntry("../../evil/node.ovpn");
            using var s = e.Open();
            var bytes = Encoding.UTF8.GetBytes("client\nremote 1.2.3.4 1194 udp\n");
            s.Write(bytes, 0, bytes.Length);
        }

        var collected = ConfigArchiveExtractor.CollectFromInputs(new[] { ("bundle.zip", ms.ToArray()) });
        Assert.True(collected.ContainsKey("node.ovpn"));
    }

    [Fact]
    public void PipeJsonRoundTripsEnvelope()
    {
        var env = new PipeEnvelope(
            Kind: "state",
            Connection: new OpenVpnConnection(
                Phase: ConnectionPhase.Connected,
                ProfileId: "p1",
                ExitIp: "198.51.100.1",
                ExitCountry: "DE",
                UsingService: true));

        var json = PipeJson.Serialize(env);
        var decoded = PipeJson.Deserialize<PipeEnvelope>(json);
        Assert.NotNull(decoded);
        Assert.Equal("state", decoded!.Kind);
        Assert.Equal(ConnectionPhase.Connected, decoded.Connection!.Phase);
        Assert.Equal("198.51.100.1", decoded.Connection.ExitIp);
        Assert.True(decoded.Connection.UsingService);
    }

    [Fact]
    public void CountryGeoMapperResolvesProtonAndTunnelBear()
    {
        var proton = new Profile("1", "nl-free-12.protonvpn.tcp", "", new[] { new Remote("1.1.1.1", 443, "tcp") }, ProfileProvider.Proton);
        var place = CountryGeoMapper.Resolve(proton);
        Assert.Equal("NL", place.IsoCode);
        Assert.Contains("#12", place.NameEn);
    }
}
