using System.Net;
using System.Net.Sockets;

namespace QobearVPN.Core.Geo;

public readonly record struct CidrPrefix(uint NetworkHostOrder, int PrefixLen)
{
    public bool Contains(uint ipHostOrder)
    {
        if (PrefixLen == 0) return true;
        uint mask = 0xFFFFFFFFU << (32 - PrefixLen);
        return (ipHostOrder & mask) == (NetworkHostOrder & mask);
    }

    public bool Overlaps(CidrPrefix other)
    {
        int minPrefix = Math.Min(PrefixLen, other.PrefixLen);
        if (minPrefix == 0) return true;
        uint mask = 0xFFFFFFFFU << (32 - minPrefix);
        return (NetworkHostOrder & mask) == (other.NetworkHostOrder & mask);
    }

    public IPAddress ToIPAddress()
    {
        Span<byte> bytes = stackalloc byte[4];
        bytes[0] = (byte)((NetworkHostOrder >> 24) & 0xFF);
        bytes[1] = (byte)((NetworkHostOrder >> 16) & 0xFF);
        bytes[2] = (byte)((NetworkHostOrder >> 8) & 0xFF);
        bytes[3] = (byte)(NetworkHostOrder & 0xFF);
        return new IPAddress(bytes);
    }

    public string NetmaskString()
    {
        uint mask = PrefixLen == 0 ? 0U : (0xFFFFFFFFU << (32 - PrefixLen));
        return $"{(mask >> 24) & 0xFF}.{(mask >> 16) & 0xFF}.{(mask >> 8) & 0xFF}.{mask & 0xFF}";
    }

    public string Format() => $"{ToIPAddress()}/{PrefixLen}";

    public static uint Ipv4ToHostOrder(IPAddress ip)
    {
        Span<byte> b = stackalloc byte[4];
        if (!ip.TryWriteBytes(b, out int written) || written != 4)
            throw new ArgumentException("Expected IPv4 address", nameof(ip));
        return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
    }

    public static CidrPrefix? Parse(string? cidr)
    {
        if (string.IsNullOrWhiteSpace(cidr)) return null;
        var trimmed = cidr.Trim();
        if (trimmed.StartsWith('#')) return null;

        var slash = trimmed.IndexOf('/');
        string ipPart;
        int prefix;
        if (slash < 0)
        {
            ipPart = trimmed;
            prefix = 32;
        }
        else
        {
            if (slash == 0) return null;
            ipPart = trimmed[..slash].Trim();
            if (!int.TryParse(trimmed[(slash + 1)..].Trim(), out prefix)) return null;
        }
        if (prefix is < 0 or > 32) return null;

        var octets = ipPart.Split('.');
        if (octets.Length != 4) return null;
        uint addr = 0;
        foreach (var o in octets)
        {
            if (!byte.TryParse(o, out byte v)) return null;
            addr = (addr << 8) | v;
        }

        uint mask = prefix == 0 ? 0U : (0xFFFFFFFFU << (32 - prefix));
        return new CidrPrefix(addr & mask, prefix);
    }

    public static bool TryParseIpv4(string? text, out IPAddress? address)
    {
        address = null;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (!IPAddress.TryParse(text.Trim(), out var parsed) || parsed.AddressFamily != AddressFamily.InterNetwork)
            return false;
        address = parsed;
        return true;
    }
}
