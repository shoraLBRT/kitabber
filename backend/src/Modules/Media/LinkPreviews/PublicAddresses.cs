using System.Net;
using System.Net.Sockets;

namespace Platform.Modules.Media.LinkPreviews;

/// <summary>
/// Which addresses the server may connect to when it reads a link (E06-10, ADR-0138): only public unicast ones. It is
/// an allow list, not a block list: IPv4 outside the special ranges and IPv6 global unicast (2000::/3) outside its own
/// special ranges; an address that carries an IPv4 one (mapped, NAT64, 6to4) is judged by the IPv4 inside it.
/// </summary>
public static class PublicAddresses
{
    /// <summary>Whether a connection to <paramref name="address"/> leaves for the internet and nowhere else.</summary>
    public static bool IsPublic(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return IsPublicV4(address.GetAddressBytes());
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return false;
        }

        var b = address.GetAddressBytes();

        // ::ffff:0:0/96, mapped IPv4: the connection goes to the IPv4 address inside.
        if (address.IsIPv4MappedToIPv6)
        {
            return IsPublicV4(b.AsSpan(12, 4));
        }

        // 64:ff9b::/96, the well-known NAT64 prefix: a translator connects to the IPv4 address in the last four bytes.
        if (StartsWith(b, [0x00, 0x64, 0xff, 0x9b, 0, 0, 0, 0, 0, 0, 0, 0]))
        {
            return IsPublicV4(b.AsSpan(12, 4));
        }

        // Everything else outside 2000::/3 (global unicast) is not public: ::, ::1, IPv4-compatible ::/96, the
        // local-use NAT64 64:ff9b:1::/48, discard 100::/64, fc00::/7, fe80::/10, fec0::/10, multicast ff00::/8.
        if ((b[0] & 0xE0) != 0x20)
        {
            return false;
        }

        // 2002::/16, 6to4: the IPv4 address of the relay is in bytes 2 to 5.
        if (b[0] == 0x20 && b[1] == 0x02)
        {
            return IsPublicV4(b.AsSpan(2, 4));
        }

        // 2001::/23 IETF protocol assignments, Teredo 2001::/32 among them (it hides an IPv4 address), ORCHIDv2 and the
        // benchmarking 2001:2::/48; 2001:db8::/32 and 3fff::/20 are for documentation.
        if (b[0] == 0x20 && b[1] == 0x01 && b[2] < 0x02)
        {
            return false;
        }

        if (StartsWith(b, [0x20, 0x01, 0x0d, 0xb8]) || (b[0] == 0x3f && b[1] == 0xff && (b[2] & 0xF0) == 0))
        {
            return false;
        }

        return true;
    }

    private static bool IsPublicV4(ReadOnlySpan<byte> b) => b[0] switch
    {
        0 => false, // 0.0.0.0/8 "this network", 0.0.0.0 among them
        10 => false, // 10.0.0.0/8 private
        100 => (b[1] & 0xC0) != 64, // 100.64.0.0/10 carrier-grade NAT
        127 => false, // loopback
        169 => b[1] != 254, // 169.254.0.0/16 link-local, cloud metadata 169.254.169.254 among them
        172 => (b[1] & 0xF0) != 16, // 172.16.0.0/12 private
        192 => !(b[1] == 168 // 192.168.0.0/16 private
            || (b[1] == 0 && (b[2] == 0 || b[2] == 2)) // 192.0.0.0/24 IETF, 192.0.2.0/24 documentation
            || (b[1] == 88 && b[2] == 99)), // 192.88.99.0/24 6to4 relay anycast
        198 => !((b[1] & 0xFE) == 18 // 198.18.0.0/15 benchmarking
            || (b[1] == 51 && b[2] == 100)), // 198.51.100.0/24 documentation
        203 => !(b[1] == 0 && b[2] == 113), // 203.0.113.0/24 documentation
        >= 224 => false, // 224.0.0.0/4 multicast, 240.0.0.0/4 reserved, 255.255.255.255 broadcast
        _ => true,
    };

    private static bool StartsWith(byte[] bytes, ReadOnlySpan<byte> prefix) => bytes.AsSpan().StartsWith(prefix);
}
