using System.Net;
using System.Net.Sockets;

namespace Saturn.Core.Routing;

/// <summary>Pure-C# IPv4/IPv6 CIDR subtraction utility (replaces native route exclusion helpers).</summary>
public static class CidrMath
{
    public readonly record struct Prefix(UInt128 Network, int Length, bool IsV6)
    {
        public bool Overlaps(Prefix other)
        {
            if (IsV6 != other.IsV6) return false;
            var min = Math.Min(Length, other.Length);
            var mask = Mask(min, IsV6);
            return (Network & mask) == (other.Network & mask);
        }

        public bool Contains(Prefix other)
        {
            if (IsV6 != other.IsV6 || Length > other.Length) return false;
            var mask = Mask(Length, IsV6);
            return (other.Network & mask) == Network;
        }

        public (Prefix Left, Prefix Right)? Split()
        {
            var max = IsV6 ? 128 : 32;
            if (Length >= max) return null;
            var next = Length + 1;
            var bit = UInt128.One << (max - next);
            return (new Prefix(Network, next, IsV6), new Prefix(Network | bit, next, IsV6));
        }

        public override string ToString()
        {
            if (!IsV6)
            {
                var v = (uint)Network;
                var bytes = new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };
                return $"{new IPAddress(bytes)}/{Length}";
            }
            var raw = new byte[16];
            var cur = Network;
            for (var i = 15; i >= 0; i--)
            {
                raw[i] = (byte)(cur & 0xFF);
                cur >>= 8;
            }
            return $"{new IPAddress(raw)}/{Length}";
        }
    }

    public static bool TryParse(string? raw, out Prefix prefix)
    {
        prefix = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var text = raw.Trim();
        var slash = text.IndexOf('/');
        var ipText = slash >= 0 ? text[..slash] : text;
        if (!IPAddress.TryParse(ipText, out var ip)) return false;
        var isV6 = ip.AddressFamily == AddressFamily.InterNetworkV6;
        var max = isV6 ? 128 : 32;
        var len = max;
        if (slash >= 0)
        {
            if (!int.TryParse(text[(slash + 1)..], out len) || len < 0 || len > max)
                return false;
        }
        var bytes = ip.GetAddressBytes();
        UInt128 val = 0;
        foreach (var b in bytes) val = (val << 8) | b;
        prefix = new Prefix(val & Mask(len, isV6), len, isV6);
        return true;
    }

    public static IReadOnlyList<string> ExcludeCidrs(IEnumerable<string> included, IEnumerable<string> excluded)
    {
        var cur = new List<Prefix>();
        foreach (var s in included)
            if (TryParse(s, out var p)) cur.Add(p);

        var exc = new List<Prefix>();
        foreach (var s in excluded)
            if (TryParse(s, out var p)) exc.Add(p);

        foreach (var ex in exc)
        {
            var next = new List<Prefix>(cur.Count);
            foreach (var inc in cur)
                Subtract(inc, ex, next);
            cur = next;
        }

        cur.Sort((a, b) =>
        {
            var c = a.IsV6.CompareTo(b.IsV6);
            if (c != 0) return c;
            c = a.Network.CompareTo(b.Network);
            return c != 0 ? c : a.Length.CompareTo(b.Length);
        });
        return cur.Distinct().Select(p => p.ToString()).ToList();
    }

    private static void Subtract(Prefix inc, Prefix ex, List<Prefix> output)
    {
        if (!inc.Overlaps(ex))
        {
            output.Add(inc);
            return;
        }
        if (ex.Contains(inc)) return;
        if (inc.Split() is var (left, right))
        {
            Subtract(left, ex, output);
            Subtract(right, ex, output);
        }
    }

    private static UInt128 Mask(int length, bool isV6)
    {
        var max = isV6 ? 128 : 32;
        if (length <= 0) return 0;
        if (length >= max) return isV6 ? UInt128.MaxValue : uint.MaxValue;
        var allOnes = isV6 ? UInt128.MaxValue : (UInt128)uint.MaxValue;
        return (allOnes << (max - length)) & allOnes;
    }
}
