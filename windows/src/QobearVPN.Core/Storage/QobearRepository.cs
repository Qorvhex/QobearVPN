using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using QobearVPN.Core.Models;
using QobearVPN.Core.Profiles;

namespace QobearVPN.Core.Storage;

public sealed record QobearCatalog(
    IReadOnlyList<Account> Accounts,
    IReadOnlyList<Profile> Profiles,
    string? ActiveAccountId = null,
    string? ActiveProtonAccountId = null,
    string? SelectedProfileId = null,
    bool StorageError = false
)
{
    public static QobearCatalog Empty(bool storageError = false) =>
        new(Array.Empty<Account>(), Array.Empty<Profile>(), StorageError: storageError);

    public string? ActiveAccountIdFor(AccountProvider provider) =>
        provider == AccountProvider.Proton ? ActiveProtonAccountId : ActiveAccountId;

    public IReadOnlyList<Account> AccountsFor(AccountProvider provider) =>
        Accounts.Where(a => a.Provider == provider).ToArray();
}

public sealed record ImportSummary(int Imported, int Duplicates, IReadOnlyList<string> Errors);

public sealed class QobearRepository
{
    private const string VaultCatalogKey = "catalog_v1";
    private const string VaultCompanionsKey = "companions_v1";
    private const string ProfileCredPrefix = "pcred_";

    private sealed class CatalogDto
    {
        [JsonPropertyName("accounts")] public List<AccountDto> Accounts { get; set; } = new();
        [JsonPropertyName("profiles")] public List<ProfileDto> Profiles { get; set; } = new();
        [JsonPropertyName("active_account")] public string? ActiveAccount { get; set; }
        [JsonPropertyName("active_proton_account")] public string? ActiveProtonAccount { get; set; }
        [JsonPropertyName("selected_profile")] public string? SelectedProfile { get; set; }
    }

    private sealed class AccountDto
    {
        [JsonPropertyName("id")] public string Id { get; set; } = "";
        [JsonPropertyName("username")] public string Username { get; set; } = "";
        [JsonPropertyName("provider")] public string? Provider { get; set; }
        [JsonPropertyName("auth")] public string? Auth { get; set; }
        [JsonPropertyName("last_connected")] public long? LastConnected { get; set; }
        [JsonPropertyName("last_error")] public string? LastError { get; set; }
        [JsonPropertyName("cred_ref")] public string? CredRef { get; set; }
    }

    private sealed class ProfileDto
    {
        [JsonPropertyName("id")] public string Id { get; set; } = "";
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("config")] public string Config { get; set; } = "";
        [JsonPropertyName("remotes")] public List<RemoteDto> Remotes { get; set; } = new();
        [JsonPropertyName("provider")] public string? Provider { get; set; }
        [JsonPropertyName("control_auth")] public bool ControlAuth { get; set; }
        [JsonPropertyName("favorite")] public bool Favorite { get; set; }
        [JsonPropertyName("custom")] public bool Custom { get; set; }
        [JsonPropertyName("probe")] public ProbeDto? Probe { get; set; }
    }

    private sealed class RemoteDto
    {
        [JsonPropertyName("host")] public string Host { get; set; } = "";
        [JsonPropertyName("port")] public int Port { get; set; }
        [JsonPropertyName("proto")] public string Proto { get; set; } = "udp";
    }

    private sealed class ProbeDto
    {
        [JsonPropertyName("millis")] public long? Millis { get; set; }
        [JsonPropertyName("checked_at")] public long CheckedAt { get; set; }
        [JsonPropertyName("method")] public string Method { get; set; } = "";
        [JsonPropertyName("error")] public string? Error { get; set; }
        [JsonPropertyName("healthy")] public List<string>? Healthy { get; set; }
    }

    private sealed class CredPairDto
    {
        [JsonPropertyName("username")] public string Username { get; set; } = "";
        [JsonPropertyName("password")] public string Password { get; set; } = "";
    }

    private static readonly Lazy<QobearRepository> DefaultInstance = new(() => new QobearRepository(new QobearVault()));

    private readonly QobearVault _vault;
    private readonly object _gate = new();
    private QobearCatalog _current = QobearCatalog.Empty();

    public static QobearRepository Instance => DefaultInstance.Value;
    public static QobearRepository CreateForTest(QobearVault vault) => new(vault);

    public QobearCatalog Current
    {
        get { lock (_gate) return _current; }
    }

    public event Action<QobearCatalog>? CatalogChanged;

    private QobearRepository(QobearVault vault)
    {
        _vault = vault;
        LoadCatalog();
    }

    private void LoadCatalog()
    {
        lock (_gate)
        {
            try
            {
                var bundled = LoadBundledProfiles();
                var storedRaw = _vault.Read(VaultCatalogKey);
                if (storedRaw != null)
                {
                    var decoded = Decode(storedRaw);
                    var existingById = decoded.Profiles.ToDictionary(p => p.Id);
                    var merged = bundled.Select(b =>
                    {
                        if (existingById.TryGetValue(b.Id, out var old))
                            return b with { Favorite = old.Favorite, Probe = old.Probe };
                        return b;
                    }).Concat(
                        decoded.Profiles.Where(p => p.IsCustom).Select(custom =>
                            custom with { HasSavedCredentials = _vault.Exists(ProfileCredentialVaultKey(custom.Id)) })
                    ).ToArray();

                    var selectedId = decoded.SelectedProfileId != null && merged.Any(p => p.Id == decoded.SelectedProfileId)
                        ? decoded.SelectedProfileId
                        : merged.FirstOrDefault()?.Id;

                    _current = decoded with
                    {
                        Profiles = merged,
                        SelectedProfileId = selectedId,
                        StorageError = false,
                    };
                }
                else
                {
                    var initial = new QobearCatalog(
                        Accounts: Array.Empty<Account>(),
                        Profiles: bundled,
                        SelectedProfileId: bundled.FirstOrDefault()?.Id);
                    SaveInternal(initial);
                }
            }
            catch (Exception ex)
            {
                ConnectionLogStore.Append("Vault", $"Encrypted catalog load failed: {ex.Message}", isError: true);
                _current = QobearCatalog.Empty(storageError: true);
            }
        }
        CatalogChanged?.Invoke(_current);
    }

    public void ResetCorruptStorage()
    {
        QobearCatalog next;
        lock (_gate)
        {
            try { _vault.Remove(VaultCatalogKey); } catch { }
            try { _vault.Remove(VaultCompanionsKey); } catch { }
            try { _vault.RemoveMatchingPrefix(ProfileCredPrefix); } catch { }
            try { _vault.RemoveMatchingPrefix("cred_"); } catch { }

            var bundled = LoadBundledProfiles();
            next = new QobearCatalog(
                Accounts: Array.Empty<Account>(),
                Profiles: bundled,
                SelectedProfileId: bundled.FirstOrDefault()?.Id,
                StorageError: false);
            _vault.Write(VaultCatalogKey, Encode(next));
            _current = next;
        }
        CatalogChanged?.Invoke(next);
    }

    private static List<Profile> LoadBundledProfiles()
    {
        static List<Profile> LoadPrefix(string prefix, ProfileProvider provider)
        {
            var asm = Assembly.GetExecutingAssembly();
            var names = asm.GetManifestResourceNames()
                .Where(n => n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                            n.EndsWith(".ovpn", StringComparison.OrdinalIgnoreCase))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var list = new List<Profile>(names.Length);
            foreach (var resName in names)
            {
                try
                {
                    using var stream = asm.GetManifestResourceStream(resName);
                    if (stream == null) continue;
                    using var reader = new StreamReader(stream, Encoding.UTF8);
                    var text = reader.ReadToEnd();
                    var fileName = resName[prefix.Length..];
                    list.Add(ProfileImporter.Parse(fileName, text, isCustom: false, provider: provider));
                }
                catch (Exception ex)
                {
                    ConnectionLogStore.Append("Profiles", $"Failed loading bundled {resName}: {ex.Message}", isError: true);
                }
            }
            return list;
        }

        var result = LoadPrefix("Assets/profiles/", ProfileProvider.TunnelBear);
        result.AddRange(LoadPrefix("Assets/proton_profiles/", ProfileProvider.Proton));
        return result;
    }

    public Account SaveAccount(
        string? id,
        string username,
        string password,
        AccountProvider provider = AccountProvider.TunnelBear,
        AuthState authState = AuthState.Unknown,
        string? lastError = null)
    {
        var cleanUser = username.Trim();
        if (string.IsNullOrEmpty(cleanUser) || string.IsNullOrEmpty(password))
            throw new ArgumentException("Username and password are required");

        Account saved;
        QobearCatalog next;
        lock (_gate)
        {
            var targetId = string.IsNullOrEmpty(id) ? Guid.NewGuid().ToString("N") : id;
            var credRef = AccountCredKey(targetId);
            _vault.Write(credRef, password);

            var current = _current;
            var accounts = current.Accounts.ToList();
            var idx = accounts.FindIndex(a => a.Id == targetId);
            if (idx >= 0)
            {
                saved = accounts[idx] with
                {
                    Username = cleanUser,
                    Provider = provider,
                    Auth = authState,
                    LastError = lastError,
                    CredentialRef = credRef,
                };
                accounts[idx] = saved;
            }
            else
            {
                saved = new Account(
                    Id: targetId,
                    Username: cleanUser,
                    Provider: provider,
                    Auth: authState,
                    LastError: lastError,
                    CredentialRef: credRef);
                accounts.Add(saved);
            }

            var nextTb = provider == AccountProvider.TunnelBear ? (current.ActiveAccountId ?? saved.Id) : current.ActiveAccountId;
            var nextProton = provider == AccountProvider.Proton ? (current.ActiveProtonAccountId ?? saved.Id) : current.ActiveProtonAccountId;
            next = current with
            {
                Accounts = accounts.ToArray(),
                ActiveAccountId = nextTb,
                ActiveProtonAccountId = nextProton,
            };
            SaveInternal(next);
        }
        CatalogChanged?.Invoke(next);
        return saved;
    }

    public void SelectAccount(string id)
    {
        QobearCatalog next;
        lock (_gate)
        {
            var acc = _current.Accounts.FirstOrDefault(a => a.Id == id);
            if (acc == null) return;
            next = acc.Provider == AccountProvider.Proton
                ? _current with { ActiveProtonAccountId = acc.Id }
                : _current with { ActiveAccountId = acc.Id };
            SaveInternal(next);
        }
        CatalogChanged?.Invoke(next);
    }

    public void UpdateAccount(string id, Func<Account, Account> transform)
    {
        QobearCatalog next;
        lock (_gate)
        {
            var accounts = _current.Accounts.Select(a => a.Id == id ? transform(a) : a).ToArray();
            next = _current with { Accounts = accounts };
            SaveInternal(next);
        }
        CatalogChanged?.Invoke(next);
    }

    public void RemoveAccount(string id)
    {
        QobearCatalog next;
        lock (_gate)
        {
            var removed = _current.Accounts.FirstOrDefault(a => a.Id == id);
            _vault.Remove(AccountCredKey(id));
            if (removed != null && removed.EffectiveCredentialRef != AccountCredKey(id))
            {
                try { _vault.Remove(removed.EffectiveCredentialRef); } catch { }
            }
            var remaining = _current.Accounts.Where(a => a.Id != id).ToArray();
            next = _current with
            {
                Accounts = remaining,
                ActiveAccountId = _current.ActiveAccountId == id
                    ? remaining.FirstOrDefault(a => a.Provider == AccountProvider.TunnelBear)?.Id
                    : _current.ActiveAccountId,
                ActiveProtonAccountId = _current.ActiveProtonAccountId == id
                    ? remaining.FirstOrDefault(a => a.Provider == AccountProvider.Proton)?.Id
                    : _current.ActiveProtonAccountId,
            };
            SaveInternal(next);
        }
        CatalogChanged?.Invoke(next);
    }

    public string Password(string accountId)
    {
        var acc = Current.Accounts.FirstOrDefault(a => a.Id == accountId);
        var key = acc?.EffectiveCredentialRef ?? AccountCredKey(accountId);
        return _vault.Read(key) ?? string.Empty;
    }

    public void SaveProfileCredentials(string profileId, string username, string password)
    {
        var cleanUser = username.Trim();
        if (string.IsNullOrEmpty(cleanUser) || string.IsNullOrEmpty(password))
            throw new ArgumentException("Username and password are required");

        QobearCatalog next;
        lock (_gate)
        {
            var payload = JsonSerializer.Serialize(new CredPairDto { Username = cleanUser, Password = password });
            _vault.Write(ProfileCredentialVaultKey(profileId), payload);
            var profiles = _current.Profiles.Select(p =>
                p.Id == profileId ? p with { HasSavedCredentials = true } : p).ToArray();
            next = _current with { Profiles = profiles };
            SaveInternal(next);
        }
        CatalogChanged?.Invoke(next);
    }

    public (string Username, string Password)? ProfileCredentials(string profileId)
    {
        var raw = _vault.Read(ProfileCredentialVaultKey(profileId));
        if (string.IsNullOrEmpty(raw)) return null;
        try
        {
            var dto = JsonSerializer.Deserialize<CredPairDto>(raw);
            if (dto == null || string.IsNullOrWhiteSpace(dto.Username) || string.IsNullOrEmpty(dto.Password))
                return null;
            return (dto.Username, dto.Password);
        }
        catch
        {
            return null;
        }
    }

    public void ClearProfileCredentials(string profileId)
    {
        QobearCatalog next;
        lock (_gate)
        {
            _vault.Remove(ProfileCredentialVaultKey(profileId));
            var profiles = _current.Profiles.Select(p =>
                p.Id == profileId ? p with { HasSavedCredentials = false } : p).ToArray();
            next = _current with { Profiles = profiles };
            SaveInternal(next);
        }
        CatalogChanged?.Invoke(next);
    }

    public void SelectProfile(string profileId)
    {
        QobearCatalog next;
        lock (_gate)
        {
            if (!_current.Profiles.Any(p => p.Id == profileId)) return;
            next = _current with { SelectedProfileId = profileId };
            SaveInternal(next);
        }
        CatalogChanged?.Invoke(next);
    }

    public void UpdateProfile(string profileId, Func<Profile, Profile> transform)
    {
        QobearCatalog next;
        lock (_gate)
        {
            var profiles = _current.Profiles.Select(p => p.Id == profileId ? transform(p) : p).ToArray();
            next = _current with { Profiles = profiles };
            SaveInternal(next);
        }
        CatalogChanged?.Invoke(next);
    }

    public void UpdateProfileProbeInMemory(string profileId, ProbeResult probe)
    {
        QobearCatalog next;
        lock (_gate)
        {
            var profiles = _current.Profiles.Select(p => p.Id == profileId ? p with { Probe = probe } : p).ToArray();
            next = _current with { Profiles = profiles };
            _current = next;
        }
        CatalogChanged?.Invoke(next);
    }

    public void PersistCatalog()
    {
        lock (_gate)
        {
            SaveInternal(_current);
        }
    }

    public void RemoveCustomProfiles(IReadOnlySet<string> profileIds)
    {
        if (profileIds.Count == 0) return;
        QobearCatalog next;
        lock (_gate)
        {
            foreach (var p in _current.Profiles)
            {
                if (p.IsCustom && profileIds.Contains(p.Id))
                    _vault.Remove(ProfileCredentialVaultKey(p.Id));
            }
            var remaining = _current.Profiles.Where(p => !(p.IsCustom && profileIds.Contains(p.Id))).ToArray();
            var nextSel = _current.SelectedProfileId != null && remaining.Any(p => p.Id == _current.SelectedProfileId)
                ? _current.SelectedProfileId
                : remaining.FirstOrDefault()?.Id;
            next = _current with { Profiles = remaining, SelectedProfileId = nextSel };
            SaveInternal(next);
        }
        CatalogChanged?.Invoke(next);
    }

    public ImportSummary ImportFiles(IReadOnlyDictionary<string, string> files)
    {
        QobearCatalog? nextToEmit = null;
        ImportSummary summary;

        lock (_gate)
        {
            var companions = LoadCompanions();
            foreach (var (name, text) in files)
            {
                var lower = name.ToLowerInvariant();
                if (!lower.EndsWith(".ovpn", StringComparison.Ordinal) &&
                    !lower.EndsWith(".ovpn.txt", StringComparison.Ordinal))
                {
                    companions[name] = text;
                }
            }
            SaveCompanions(companions);

            var current = _current;
            var existingIds = current.Profiles.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
            var added = new List<Profile>();
            int duplicates = 0;
            var errors = new List<string>();

            foreach (var (name, text) in files)
            {
                var lower = name.ToLowerInvariant();
                if (!lower.EndsWith(".ovpn", StringComparison.Ordinal) &&
                    !lower.EndsWith(".ovpn.txt", StringComparison.Ordinal))
                {
                    continue;
                }
                try
                {
                    var profile = ProfileImporter.Parse(name, text, companions, isCustom: true, provider: ProfileProvider.Custom);
                    if (!existingIds.Add(profile.Id))
                    {
                        duplicates++;
                    }
                    else
                    {
                        added.Add(profile);
                    }
                }
                catch (ProfileImportException ex)
                {
                    errors.Add($"{name}: {ex.Message}");
                }
            }

            if (added.Count > 0)
            {
                var merged = current.Profiles.Concat(added).ToArray();
                nextToEmit = current with
                {
                    Profiles = merged,
                    SelectedProfileId = added[0].Id,
                };
                SaveInternal(nextToEmit);
            }

            summary = new ImportSummary(added.Count, duplicates, errors);
        }

        if (nextToEmit != null) CatalogChanged?.Invoke(nextToEmit);
        return summary;
    }

    private void SaveInternal(QobearCatalog catalog)
    {
        _vault.Write(VaultCatalogKey, Encode(catalog));
        _current = catalog;
    }

    private Dictionary<string, string> LoadCompanions()
    {
        var raw = _vault.Read(VaultCompanionsKey);
        if (string.IsNullOrEmpty(raw)) return new Dictionary<string, string>(StringComparer.Ordinal);
        return JsonSerializer.Deserialize<Dictionary<string, string>>(raw)
               ?? new Dictionary<string, string>(StringComparer.Ordinal);
    }

    private void SaveCompanions(Dictionary<string, string> companions)
    {
        _vault.Write(VaultCompanionsKey, JsonSerializer.Serialize(companions));
    }

    private static string Encode(QobearCatalog catalog)
    {
        var dto = new CatalogDto
        {
            ActiveAccount = catalog.ActiveAccountId,
            ActiveProtonAccount = catalog.ActiveProtonAccountId,
            SelectedProfile = catalog.SelectedProfileId,
            Accounts = catalog.Accounts.Select(a => new AccountDto
            {
                Id = a.Id,
                Username = a.Username,
                Provider = a.Provider.ToId(),
                Auth = a.Auth.ToString(),
                LastConnected = a.LastConnected,
                LastError = a.LastError,
                CredRef = a.EffectiveCredentialRef,
            }).ToList(),
            Profiles = catalog.Profiles.Select(p => new ProfileDto
            {
                Id = p.Id,
                Name = p.Name,
                Config = p.IsCustom ? p.Config : string.Empty,
                Remotes = p.IsCustom
                    ? p.Remotes.Select(r => new RemoteDto { Host = r.Host, Port = r.Port, Proto = r.Protocol }).ToList()
                    : new List<RemoteDto>(),
                Provider = p.Provider.ToId(),
                ControlAuth = p.AuthenticatedControl,
                Favorite = p.Favorite,
                Custom = p.IsCustom,
                Probe = p.Probe == null
                    ? null
                    : new ProbeDto
                    {
                        Millis = p.Probe.Millis,
                        CheckedAt = p.Probe.CheckedAt,
                        Method = p.Probe.Method,
                        Error = p.Probe.Error,
                        Healthy = p.Probe.HealthyHosts.ToList(),
                    },
            }).ToList(),
        };
        return JsonSerializer.Serialize(dto);
    }

    private static QobearCatalog Decode(string raw)
    {
        var dto = JsonSerializer.Deserialize<CatalogDto>(raw) ?? new CatalogDto();
        var accounts = dto.Accounts.Select(a => new Account(
            Id: a.Id,
            Username: a.Username,
            Provider: ProviderExtensions.ParseAccountProvider(a.Provider),
            Auth: Enum.TryParse<AuthState>(a.Auth, ignoreCase: true, out var st) ? st : AuthState.Unknown,
            LastConnected: a.LastConnected,
            LastError: a.LastError,
            CredentialRef: string.IsNullOrEmpty(a.CredRef) ? AccountCredKey(a.Id) : a.CredRef
        )).ToArray();

        var profiles = dto.Profiles.Select(p =>
        {
            var probe = p.Probe == null
                ? null
                : new ProbeResult(p.Probe.Millis, p.Probe.CheckedAt, p.Probe.Method, p.Probe.Error, p.Probe.Healthy);
            return new Profile(
                Id: p.Id,
                Name: p.Name,
                Config: p.Config,
                Remotes: p.Remotes.Select(r => new Remote(r.Host, r.Port, r.Proto)).ToArray(),
                Provider: ProviderExtensions.ParseProfileProvider(p.Provider),
                AuthenticatedControl: p.ControlAuth,
                Favorite: p.Favorite,
                IsCustom: p.Custom,
                Probe: probe);
        }).ToArray();

        var activeTb = dto.ActiveAccount != null && accounts.Any(a => a.Id == dto.ActiveAccount && a.Provider == AccountProvider.TunnelBear)
            ? dto.ActiveAccount
            : accounts.FirstOrDefault(a => a.Provider == AccountProvider.TunnelBear)?.Id;

        var activeProton = dto.ActiveProtonAccount != null && accounts.Any(a => a.Id == dto.ActiveProtonAccount && a.Provider == AccountProvider.Proton)
            ? dto.ActiveProtonAccount
            : accounts.FirstOrDefault(a => a.Provider == AccountProvider.Proton)?.Id;

        return new QobearCatalog(accounts, profiles, activeTb, activeProton, dto.SelectedProfile);
    }

    private static string AccountCredKey(string accountId)
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(accountId));
        return "cred_" + Convert.ToHexString(digest).ToLowerInvariant()[..24];
    }

    private static string ProfileCredentialVaultKey(string profileId)
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(profileId));
        return ProfileCredPrefix + Convert.ToHexString(digest).ToLowerInvariant()[..24];
    }
}
