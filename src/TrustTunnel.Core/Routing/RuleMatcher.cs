using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using TrustTunnel.Core.Models;
using TrustTunnel.Core.Utils;

namespace TrustTunnel.Core.Routing;

public sealed class RoutingContext
{
    public string? Host { get; init; }
    public IPAddress? Address { get; init; }
    public int Port { get; init; }
    public string? ProcessName { get; init; }
    public RuleProtocol Protocol { get; init; } = RuleProtocol.Tcp;
}

public sealed record RoutingDecision(RuleAction Action, RoutingRule? Rule, string Reason)
{
    public bool IsBlocked => Action == RuleAction.Block;
}

/// <summary>V2RayN-style ordered rule matching. The first matching rule wins.</summary>
public sealed class RuleMatcher
{
    private readonly Func<IReadOnlyList<RoutingRule>> _rules;
    private readonly Func<RoutingSettings> _settings;

    public RuleMatcher(IReadOnlyList<RoutingRule> rules, RoutingSettings settings)
    {
        var snapshot = rules.ToArray();
        var settingsSnapshot = settings.Clone();
        _rules = () => snapshot;
        _settings = () => settingsSnapshot;
    }

    public RuleMatcher(Func<IReadOnlyList<RoutingRule>> rules, Func<RoutingSettings> settings)
    {
        _rules = rules;
        _settings = settings;
    }

    public RoutingDecision Match(RoutingContext context)
    {
        var host = DomainUtil.Normalize(context.Host ?? "");
        foreach (var rule in _rules())
        {
            if (!rule.Enabled || string.IsNullOrWhiteSpace(rule.Value)) continue;
            if (!ProtocolMatches(rule.Protocol, context.Protocol)) continue;
            if (!RuleMatches(rule, host, context)) continue;
            return new RoutingDecision(rule.Action, rule,
                string.IsNullOrWhiteSpace(rule.Name) ? "правило" : rule.Name);
        }

        if (_settings().BypassPrivateNetworks && IsPrivateOrLocal(host, context.Address))
            return new RoutingDecision(RuleAction.Direct, null, "локальная сеть");

        var final = _settings().FinalAction;
        return new RoutingDecision(final, null, final == RuleAction.Direct ? "по умолчанию напрямую" : "по умолчанию через VPN");
    }

    private static bool ProtocolMatches(RuleProtocol ruleProtocol, RuleProtocol traffic) =>
        ruleProtocol == RuleProtocol.Any || traffic == RuleProtocol.Any || ruleProtocol == traffic;

    private static bool RuleMatches(RoutingRule rule, string host, RoutingContext context)
    {
        switch (rule.Target)
        {
            case RuleTargetType.DomainSuffix:
                return host.Length > 0 && Entries(rule.Value).Any(entry => DomainSuffixMatches(host, entry));
            case RuleTargetType.DomainKeyword:
                return host.Length > 0 && Entries(rule.Value).Any(entry =>
                    host.Contains(DomainUtil.Normalize(entry), StringComparison.Ordinal));
            case RuleTargetType.DomainRegex:
                if (host.Length == 0) return false;
                foreach (var pattern in Entries(rule.Value))
                {
                    try
                    {
                        if (Regex.IsMatch(host, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                                TimeSpan.FromMilliseconds(250))) return true;
                    }
                    catch (ArgumentException)
                    {
                        // Invalid user regex - ignore.
                    }
                    catch (RegexMatchTimeoutException)
                    {
                        // Ignore pathological regexes.
                    }
                }
                return false;
            case RuleTargetType.IpCidr:
                var address = context.Address ?? (IPAddress.TryParse(host, out var parsed) ? parsed : null);
                return address != null && Entries(rule.Value).Any(entry => IpMatches(entry, address));
            case RuleTargetType.Port:
                return Entries(rule.Value).Any(entry => PortMatches(entry, context.Port));
            case RuleTargetType.ProcessName:
                if (string.IsNullOrWhiteSpace(context.ProcessName)) return false;
                var process = context.ProcessName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    ? context.ProcessName[..^4]
                    : context.ProcessName;
                return Entries(rule.Value).Any(entry => DomainUtil.WildcardMatches(process, StripExe(entry)));
            default:
                return false;
        }
    }

    private static string StripExe(string value)
    {
        value = value.Trim();
        return value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? value[..^4] : value;
    }

    private static bool DomainSuffixMatches(string host, string rawEntry)
    {
        var entry = rawEntry.Trim();
        if (entry.StartsWith("domain:", StringComparison.OrdinalIgnoreCase)) entry = entry[7..];
        if (entry.StartsWith("*.", StringComparison.Ordinal))
        {
            var baseDomain = DomainUtil.Normalize(entry[2..]);
            return baseDomain.Length > 0 && host != baseDomain &&
                   host.EndsWith("." + baseDomain, StringComparison.Ordinal);
        }
        if (entry.StartsWith("full:", StringComparison.OrdinalIgnoreCase))
            return string.Equals(host, DomainUtil.Normalize(entry[5..]), StringComparison.OrdinalIgnoreCase);
        return DomainUtil.SuffixMatches(host, entry);
    }

    private static bool PortMatches(string entry, int port)
    {
        entry = entry.Trim();
        if (entry.StartsWith("*:", StringComparison.Ordinal)) entry = entry[2..];
        if (entry.Contains('-'))
        {
            var parts = entry.Split('-', 2);
            if (int.TryParse(parts[0].Trim(), out var from) && int.TryParse(parts[1].Trim(), out var to))
                return port >= Math.Min(from, to) && port <= Math.Max(from, to);
        }
        return int.TryParse(entry, out var single) && single == port;
    }

    private static bool IpMatches(string entry, IPAddress address)
    {
        entry = entry.Trim();
        if (entry.Equals("geoip:private", StringComparison.OrdinalIgnoreCase))
            return IsPrivateOrLocal(null, address);
        if (entry.Equals("geoip:cn", StringComparison.OrdinalIgnoreCase))
            return ChinaIpList.Contains(address);
        if (entry.Equals("geoip:ru", StringComparison.OrdinalIgnoreCase))
            return RussianIpList.Contains(address);

        var slash = entry.IndexOf('/');
        if (slash < 0)
            return IPAddress.TryParse(entry, out var single) && single.Equals(address);
        if (!IPAddress.TryParse(entry[..slash], out var network)) return false;
        if (!int.TryParse(entry[(slash + 1)..], out var prefix)) return false;
        return CidrContains(network, prefix, address);
    }

    public static bool CidrContains(IPAddress network, int prefix, IPAddress address)
    {
        var netBytes = network.GetAddressBytes();
        var addrBytes = address.GetAddressBytes();
        if (netBytes.Length != addrBytes.Length)
        {
            // Allow IPv4-mapped IPv6 input.
            if (network.AddressFamily == AddressFamily.InterNetwork && address.IsIPv4MappedToIPv6)
                addrBytes = address.MapToIPv4().GetAddressBytes();
            else if (network.AddressFamily == AddressFamily.InterNetworkV6 && address.AddressFamily == AddressFamily.InterNetwork)
                addrBytes = address.MapToIPv6().GetAddressBytes();
            else return false;
            if (netBytes.Length != addrBytes.Length) return false;
        }

        prefix = Math.Clamp(prefix, 0, netBytes.Length * 8);
        var fullBytes = prefix / 8;
        var bits = prefix % 8;
        for (var i = 0; i < fullBytes; i++)
            if (netBytes[i] != addrBytes[i]) return false;
        if (bits == 0) return true;
        var mask = (byte)(0xFF << (8 - bits));
        return (netBytes[fullBytes] & mask) == (addrBytes[fullBytes] & mask);
    }

    public static bool IsPrivateOrLocal(string? host, IPAddress? address)
    {
        if (!string.IsNullOrWhiteSpace(host))
        {
            var normalized = DomainUtil.Normalize(host);
            if (normalized is "localhost" or "localhost.localdomain" || normalized.EndsWith(".local", StringComparison.Ordinal))
                return true;
        }
        if (address == null) return false;
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.IsIPv4MappedToIPv6) return IsPrivateOrLocal(null, address.MapToIPv4());
            var bytes = address.GetAddressBytes();
            return (bytes[0] & 0xFE) == 0xFC || (bytes[0] == 0xFE && (bytes[1] & 0xC0) == 0x80);
        }
        var ip = address.GetAddressBytes();
        return ip[0] == 10 ||
               (ip[0] == 172 && ip[1] is >= 16 and <= 31) ||
               (ip[0] == 192 && ip[1] == 168) ||
               (ip[0] == 169 && ip[1] == 254) ||
               (ip[0] == 100 && ip[1] is >= 64 and <= 127) ||
               (ip[0] == 0) ||
               ip[0] >= 224;
    }

    public static IEnumerable<string> Entries(string value) =>
        value.Split([',', '\n', '\r', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(entry => entry.Length > 0 && !entry.StartsWith("#", StringComparison.Ordinal));

    private static class ChinaIpList
    {
        private static readonly string[] Networks =
        [
            "1.0.1.0/24", "1.0.2.0/23", "1.0.8.0/21", "1.0.32.0/19", "14.0.0.0/8",
            "27.0.0.0/8", "36.0.0.0/8", "39.0.0.0/8", "42.0.0.0/8", "49.0.0.0/8",
            "58.0.0.0/8", "59.0.0.0/8", "60.0.0.0/8", "61.0.0.0/8", "101.0.0.0/8",
            "106.0.0.0/8", "110.0.0.0/8", "111.0.0.0/8", "112.0.0.0/8", "113.0.0.0/8",
            "114.0.0.0/8", "115.0.0.0/8", "116.0.0.0/8", "117.0.0.0/8", "118.0.0.0/8",
            "119.0.0.0/8", "120.0.0.0/8", "121.0.0.0/8", "122.0.0.0/8", "123.0.0.0/8",
            "124.0.0.0/8", "125.0.0.0/8", "171.8.0.0/13", "175.0.0.0/8",
            "180.0.0.0/8", "182.0.0.0/8", "183.0.0.0/8", "202.0.0.0/8",
            "210.0.0.0/8", "211.0.0.0/8", "218.0.0.0/8", "219.0.0.0/8", "220.0.0.0/8",
            "221.0.0.0/8", "222.0.0.0/8", "223.0.0.0/8",
        ];

        private static readonly List<(IPAddress Network, int Prefix)> Parsed = Networks
            .Select(Parse).Where(x => x.Network != null).Select(x => (x.Network!, x.Prefix)).ToList();

        private static (IPAddress? Network, int Prefix) Parse(string value)
        {
            var parts = value.Split('/');
            return (IPAddress.TryParse(parts[0], out var ip) ? ip : null, int.Parse(parts[1]));
        }

        public static bool Contains(IPAddress address)
        {
            if (address.AddressFamily != AddressFamily.InterNetwork) return false;
            return Parsed.Any(n => CidrContains(n.Network, n.Prefix, address));
        }
    }

    private static class RussianIpList
    {
        private static readonly string[] Networks =
        [
            "5.8.0.0/13", "5.16.0.0/12", "31.0.0.0/8", "37.0.0.0/8", "46.0.0.0/8",
            "62.0.0.0/8", "77.0.0.0/8", "78.0.0.0/8", "79.0.0.0/8", "80.0.0.0/8",
            "81.0.0.0/8", "82.0.0.0/8", "83.0.0.0/8", "84.0.0.0/8", "85.0.0.0/8",
            "86.0.0.0/8", "87.0.0.0/8", "88.0.0.0/8", "89.0.0.0/8", "90.0.0.0/8",
            "91.0.0.0/8", "92.0.0.0/8", "93.0.0.0/8", "94.0.0.0/8", "95.0.0.0/8",
            "176.0.0.0/8", "178.0.0.0/8", "185.0.0.0/8", "188.0.0.0/8", "193.0.0.0/8",
            "194.0.0.0/8", "195.0.0.0/8", "212.0.0.0/8", "213.0.0.0/8", "217.0.0.0/8",
        ];

        private static readonly List<(IPAddress Network, int Prefix)> Parsed = Networks
            .Select(Parse).Where(x => x.Network != null).Select(x => (x.Network!, x.Prefix)).ToList();

        private static (IPAddress? Network, int Prefix) Parse(string value)
        {
            var parts = value.Split('/');
            return (IPAddress.TryParse(parts[0], out var ip) ? ip : null, int.Parse(parts[1]));
        }

        public static bool Contains(IPAddress address)
        {
            if (address.AddressFamily != AddressFamily.InterNetwork) return false;
            return Parsed.Any(n => CidrContains(n.Network, n.Prefix, address));
        }
    }
}
