using System.Globalization;
using System.Text.RegularExpressions;

namespace QobearVPN.Core.Models;

public sealed record CountryPlace(
    string? IsoCode,
    string Flag,
    string NameFa,
    string NameEn
)
{
    public string LocalizedName(bool fa) => fa ? NameFa : NameEn;
}

public static class CountryGeoMapper
{
    private sealed record CountryEntry(string Iso, string Fa, string En);

    private static readonly Dictionary<string, CountryEntry> Entries = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AR"] = new("AR", "آرژانتین", "Argentina"),
        ["AU"] = new("AU", "استرالیا", "Australia"),
        ["AT"] = new("AT", "اتریش", "Austria"),
        ["BE"] = new("BE", "بلژیک", "Belgium"),
        ["BR"] = new("BR", "برزیل", "Brazil"),
        ["BG"] = new("BG", "بلغارستان", "Bulgaria"),
        ["CA"] = new("CA", "کانادا", "Canada"),
        ["CL"] = new("CL", "شیلی", "Chile"),
        ["CO"] = new("CO", "کلمبیا", "Colombia"),
        ["CY"] = new("CY", "قبرس", "Cyprus"),
        ["CZ"] = new("CZ", "جمهوری چک", "Czech Republic"),
        ["DK"] = new("DK", "دانمارک", "Denmark"),
        ["FI"] = new("FI", "فنلاند", "Finland"),
        ["FR"] = new("FR", "فرانسه", "France"),
        ["DE"] = new("DE", "آلمان", "Germany"),
        ["GR"] = new("GR", "یونان", "Greece"),
        ["HU"] = new("HU", "مجارستان", "Hungary"),
        ["IE"] = new("IE", "ایرلند", "Ireland"),
        ["IT"] = new("IT", "ایتالیا", "Italy"),
        ["JP"] = new("JP", "ژاپن", "Japan"),
        ["KE"] = new("KE", "کنیا", "Kenya"),
        ["LV"] = new("LV", "لتونی", "Latvia"),
        ["LT"] = new("LT", "لیتوانی", "Lithuania"),
        ["MY"] = new("MY", "مالزی", "Malaysia"),
        ["MX"] = new("MX", "مکزیک", "Mexico"),
        ["MD"] = new("MD", "مولداوی", "Moldova"),
        ["NL"] = new("NL", "هلند", "Netherlands"),
        ["NZ"] = new("NZ", "نیوزیلند", "New Zealand"),
        ["NG"] = new("NG", "نیجریه", "Nigeria"),
        ["NO"] = new("NO", "نروژ", "Norway"),
        ["PE"] = new("PE", "پرو", "Peru"),
        ["PL"] = new("PL", "لهستان", "Poland"),
        ["PT"] = new("PT", "پرتغال", "Portugal"),
        ["RO"] = new("RO", "رومانی", "Romania"),
        ["RS"] = new("RS", "صربستان", "Serbia"),
        ["SG"] = new("SG", "سنگاپور", "Singapore"),
        ["SI"] = new("SI", "اسلوونی", "Slovenia"),
        ["ZA"] = new("ZA", "آفریقای جنوبی", "South Africa"),
        ["KR"] = new("KR", "کره جنوبی", "South Korea"),
        ["ES"] = new("ES", "اسپانیا", "Spain"),
        ["SE"] = new("SE", "سوئد", "Sweden"),
        ["CH"] = new("CH", "سوئیس", "Switzerland"),
        ["TW"] = new("TW", "تایوان", "Taiwan"),
        ["GB"] = new("GB", "بریتانیا", "United Kingdom"),
        ["US"] = new("US", "آمریکا", "United States"),
        ["TR"] = new("TR", "ترکیه", "Turkey"),
        ["AE"] = new("AE", "امارات", "UAE"),
        ["HK"] = new("HK", "هنگ‌کنگ", "Hong Kong"),
        ["IN"] = new("IN", "هند", "India"),
        ["RU"] = new("RU", "روسیه", "Russia"),
        ["UA"] = new("UA", "اوکراین", "Ukraine"),
    };

    private static readonly Dictionary<string, string> HostAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["uk"] = "GB",
        ["us-central"] = "US",
        ["us-east"] = "US",
        ["us-west"] = "US",
    };

    private static readonly Regex ProtonNameRegex =
        new(@"^([a-z]{2})-free-(\d+)(?:\.protonvpn\.(?:tcp|udp))?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string FlagFromIso(string? isoCode)
    {
        if (string.IsNullOrWhiteSpace(isoCode)) return "\U0001F310";
        var code = isoCode.Trim().ToUpperInvariant();
        if (code.Length != 2 || code[0] is < 'A' or > 'Z' || code[1] is < 'A' or > 'Z')
            return "\U0001F310";
        int first = 0x1F1E6 + (code[0] - 'A');
        int second = 0x1F1E6 + (code[1] - 'A');
        return char.ConvertFromUtf32(first) + char.ConvertFromUtf32(second);
    }

    public static CountryPlace Resolve(Profile profile)
    {
        var protonMatch = ProtonNameRegex.Match(profile.Name.Trim());
        if (protonMatch.Success)
        {
            var rawIso = protonMatch.Groups[1].Value.ToUpperInvariant();
            var isoCode = rawIso == "UK" ? "GB" : rawIso;
            var nodeNum = protonMatch.Groups[2].Value;
            if (Entries.TryGetValue(isoCode, out var pEntry))
            {
                return new CountryPlace(pEntry.Iso, FlagFromIso(pEntry.Iso), $"{pEntry.Fa} · #{nodeNum}", $"{pEntry.En} · #{nodeNum}");
            }
            var (enFallback, faFallback) = RegionNames(isoCode, isoCode);
            return new CountryPlace(isoCode, FlagFromIso(isoCode), $"{faFallback} · #{nodeNum}", $"{enFallback} · #{nodeNum}");
        }

        var host = profile.Remotes.FirstOrDefault()?.Host?.ToLowerInvariant() ?? string.Empty;
        var hostPrefix = host.Split('.')[0];
        string? isoFromHost = null;
        if (HostAliases.TryGetValue(hostPrefix, out var aliased))
            isoFromHost = aliased;
        else if (hostPrefix.Length == 2 && hostPrefix.All(ch => ch is >= 'a' and <= 'z'))
            isoFromHost = hostPrefix.ToUpperInvariant();

        var cleanedName = Regex.Replace(profile.Name, @"(?i)^tunnelbear[-_\s]*", "");
        cleanedName = Regex.Replace(cleanedName, @"(?i)[-_\s]*tcp[-_\s]*connect[-_\s]*fix$", "");
        cleanedName = cleanedName.Replace('-', ' ').Replace('_', ' ').Trim();

        var iso = isoFromHost ?? MatchIsoFromName(cleanedName);
        if (iso != null && Entries.TryGetValue(iso, out var entry))
        {
            var usSuffix = ResolveUsRegion(cleanedName, hostPrefix);
            var faName = usSuffix != null ? $"{entry.Fa} ({usSuffix.Value.Fa})" : entry.Fa;
            var enName = usSuffix != null ? $"{entry.En} · {usSuffix.Value.En}" : entry.En;
            return new CountryPlace(entry.Iso, FlagFromIso(entry.Iso), faName, enName);
        }

        if (iso != null)
        {
            var (enName, faName) = RegionNames(iso, cleanedName);
            return new CountryPlace(iso, FlagFromIso(iso), faName, enName);
        }

        var fallback = string.IsNullOrWhiteSpace(cleanedName) ? profile.Name : cleanedName;
        return new CountryPlace(null, "\U0001F310", fallback, fallback);
    }

    private static (string En, string Fa) RegionNames(string iso, string fallback)
    {
        try
        {
            var region = new RegionInfo(iso);
            return (region.EnglishName, region.DisplayName);
        }
        catch
        {
            return (fallback, fallback);
        }
    }

    private static string? MatchIsoFromName(string name)
    {
        var lower = name.ToLowerInvariant();
        if (lower.Contains("united kingdom") || lower.Contains("england")) return "GB";
        if (lower.Contains("united states")) return "US";
        return Entries.Values.FirstOrDefault(e => lower.Contains(e.En.ToLowerInvariant()))?.Iso;
    }

    private static (string Fa, string En)? ResolveUsRegion(string cleanedName, string hostPrefix)
    {
        var lower = cleanedName.ToLowerInvariant();
        if (hostPrefix == "us-east" || lower.EndsWith("east")) return ("شرق", "East");
        if (hostPrefix == "us-west" || lower.EndsWith("west")) return ("غرب", "West");
        if (hostPrefix == "us-central" || lower.EndsWith("central")) return ("مرکز", "Central");
        return null;
    }
}
