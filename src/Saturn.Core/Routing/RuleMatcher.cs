using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Saturn.Core.Models;
using Saturn.Core.Utils;

namespace Saturn.Core.Routing;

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
                string.IsNullOrWhiteSpace(rule.Name) ? "rule" : rule.Name);
        }

        if (_settings().BypassPrivateNetworks && IsPrivateOrLocal(host, context.Address))
            return new RoutingDecision(RuleAction.Direct, null, "local network");

        var final = _settings().FinalAction;
        return new RoutingDecision(final, null, final == RuleAction.Direct ? "direct by default" : "via VPN by default");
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
                {
                    var normalized = DomainUtil.Normalize(entry);
                    return normalized.Length > 0 && host.Contains(normalized, StringComparison.Ordinal);
                });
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
        {
            if (entry.Contains('-'))
            {
                var parts = entry.Split('-', 2);
                if (IPAddress.TryParse(parts[0].Trim(), out var start) &&
                    IPAddress.TryParse(parts[1].Trim(), out var end) &&
                    start.AddressFamily == end.AddressFamily &&
                    start.AddressFamily == address.AddressFamily)
                {
                    var sBytes = start.GetAddressBytes();
                    var eBytes = end.GetAddressBytes();
                    var aBytes = address.GetAddressBytes();
                    return CompareBytes(aBytes, sBytes) >= 0 && CompareBytes(aBytes, eBytes) <= 0;
                }
                return false;
            }
            return IPAddress.TryParse(entry, out var single) && single.Equals(address);
        }
        if (!IPAddress.TryParse(entry[..slash], out var network)) return false;
        if (!int.TryParse(entry[(slash + 1)..], out var prefix)) return false;
        return CidrContains(network, prefix, address);
    }

    private static int CompareBytes(byte[] a, byte[] b)
    {
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            var cmp = a[i].CompareTo(b[i]);
            if (cmp != 0) return cmp;
        }
        return a.Length.CompareTo(b.Length);
    }

    public static bool CidrContains(IPAddress network, int prefix, IPAddress address)
    {
        var netBytes = network.GetAddressBytes();
        var addrBytes = address.GetAddressBytes();
        if (netBytes.Length != addrBytes.Length)
        {
            // Allow IPv4-mapped IPv6 addresses to match IPv4 CIDRs, but never let IPv6 CIDRs match plain IPv4.
            if (network.AddressFamily == AddressFamily.InterNetwork && address.IsIPv4MappedToIPv6)
                addrBytes = address.MapToIPv4().GetAddressBytes();
            else
                return false;
            if (netBytes.Length != addrBytes.Length) return false;
        }

        var maxBits = netBytes.Length * 8;
        if (prefix < 0 || prefix > maxBits) return false;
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
        // Conservative subset of major mainland CN allocations (avoids broad APNIC /8 blocks
        // covering Japan, South Korea, Australia, Singapore, India, and Taiwan).
        // For full accuracy, prefer domain rules or external geoip.dat on the server panel.
        private static readonly string[] Networks =
        [
            "1.0.1.0/24", "1.0.2.0/23", "1.0.8.0/21", "1.0.32.0/19",
            "2.0.0.0/23", "1.2.4.0/22", "1.2.8.0/21", "1.4.1.0/24",
            "14.16.0.0/12", "14.104.0.0/13", "14.112.0.0/12", "14.144.0.0/12", "14.208.0.0/12",
            "27.8.0.0/13", "27.16.0.0/12", "27.36.0.0/14", "27.40.0.0/13", "27.128.0.0/13", "27.148.0.0/14", "27.184.0.0/13",
            "36.0.0.0/11", "36.32.0.0/11", "36.96.0.0/11", "36.128.0.0/11",
            "39.64.0.0/11", "39.128.0.0/10",
            "42.48.0.0/12", "42.80.0.0/12", "42.196.0.0/14", "42.224.0.0/11",
            "47.92.0.0/14", "47.96.0.0/11",
            "58.16.0.0/13", "58.32.0.0/11", "58.192.0.0/11", "58.240.0.0/12",
            "59.32.0.0/11", "59.64.0.0/11", "59.108.0.0/14", "59.172.0.0/14",
            "60.0.0.0/11", "60.160.0.0/11", "60.208.0.0/12", "60.220.0.0/14",
            "61.128.0.0/10",
            "106.0.0.0/12", "106.32.0.0/11", "106.80.0.0/12", "106.112.0.0/12",
            "110.16.0.0/12", "110.52.0.0/14", "110.80.0.0/12", "110.176.0.0/12", "110.192.0.0/12", "110.240.0.0/12",
            "111.0.0.0/10", "112.0.0.0/10", "113.0.0.0/11", "113.64.0.0/10", "113.192.0.0/11", "113.224.0.0/12",
            "114.64.0.0/10", "114.212.0.0/14", "114.240.0.0/12",
            "115.16.0.0/12", "115.168.0.0/13", "115.192.0.0/11", "115.224.0.0/12",
            "116.16.0.0/12", "116.128.0.0/10", "116.192.0.0/11", "116.224.0.0/11",
            "117.0.0.0/10", "117.128.0.0/10",
            "118.112.0.0/12", "118.144.0.0/14", "118.180.0.0/14", "118.186.0.0/15", "118.244.0.0/14",
            "119.0.0.0/12", "119.32.0.0/11", "119.96.0.0/12", "119.112.0.0/12", "119.128.0.0/10",
            "120.0.0.0/11", "120.32.0.0/11", "120.64.0.0/10", "120.192.0.0/10",
            "121.0.0.0/12", "121.32.0.0/12", "121.192.0.0/10",
            "122.64.0.0/11", "122.136.0.0/13", "122.188.0.0/14", "122.224.0.0/12",
            "123.0.0.0/11", "123.48.0.0/12", "123.112.0.0/12", "123.128.0.0/10", "123.232.0.0/14",
            "124.64.0.0/11", "124.112.0.0/12", "124.128.0.0/12", "124.160.0.0/11", "124.200.0.0/13", "124.224.0.0/11",
            "125.32.0.0/11", "125.64.0.0/10", "125.192.0.0/12", "125.216.0.0/13",
            "171.8.0.0/13", "171.32.0.0/11", "171.80.0.0/12", "171.104.0.0/12", "171.208.0.0/12",
            "175.0.0.0/10", "175.144.0.0/12", "175.160.0.0/12",
            "180.96.0.0/11", "180.128.0.0/11", "180.160.0.0/12",
            "182.32.0.0/11", "182.80.0.0/12", "182.96.0.0/12", "182.128.0.0/11", "182.240.0.0/12",
            "183.0.0.0/10", "183.64.0.0/11", "183.128.0.0/10", "183.192.0.0/10", "183.224.0.0/11",
            "218.0.0.0/10", "218.64.0.0/10", "218.192.0.0/11", "218.240.0.0/12",
            "219.128.0.0/11", "219.216.0.0/13", "219.224.0.0/12", "219.242.0.0/15",
            "220.160.0.0/11", "220.192.0.0/11", "220.228.0.0/14", "220.248.0.0/13",
            "221.0.0.0/11", "221.176.0.0/12", "221.192.0.0/10",
            "222.0.0.0/11", "222.32.0.0/11", "222.64.0.0/10", "222.128.0.0/10", "222.192.0.0/11", "222.240.0.0/12",
            "223.64.0.0/10", "223.160.0.0/12", "223.192.0.0/10", "223.240.0.0/12",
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
        // Conservative subset of major Russian allocations (Rostelecom, MTS, MegaFon, Beeline,
        // Yandex, VK, Selectel, etc.). Deliberately excludes broad RIPE NCC /8 blocks that cover
        // Europe, Meta (31.13.0.0/16), Telegram (91.108.0.0/16), Hetzner, OVH, and Cloudflare.
        private static readonly string[] Networks =
        [
            "5.8.0.0/16", "5.16.0.0/14", "5.228.0.0/16", "5.255.192.0/18",
            "37.9.64.0/18", "37.140.128.0/17", "37.144.0.0/14",
            "46.0.0.0/13", "46.16.0.0/15", "46.32.0.0/14", "46.48.0.0/16", "46.61.0.0/16", "46.138.0.0/15", "46.146.0.0/15", "46.158.0.0/15", "46.188.0.0/16", "46.229.128.0/17", "46.242.0.0/15",
            "77.88.0.0/18", "77.222.0.0/15", "77.232.0.0/15", "77.240.0.0/14",
            "78.24.0.0/14", "78.36.0.0/14", "78.106.0.0/15", "78.132.0.0/15", "78.138.0.0/15", "78.155.192.0/18",
            "79.104.0.0/15", "79.111.0.0/16", "79.120.0.0/16", "79.133.0.0/16", "79.139.0.0/16", "79.164.0.0/15", "79.172.0.0/15", "79.174.0.0/16",
            "80.70.224.0/20", "80.83.224.0/19", "80.240.208.0/20", "80.250.160.0/19",
            "81.19.64.0/19", "81.20.96.0/19", "81.22.0.0/16", "81.23.96.0/19", "81.176.0.0/15", "81.195.0.0/16", "81.211.0.0/16",
            "82.140.64.0/18", "82.193.96.0/19", "82.200.0.0/13", "82.208.64.0/18",
            "83.69.0.0/16", "83.149.0.0/17", "83.167.0.0/16", "83.220.224.0/19", "83.237.0.0/16", "83.239.0.0/16", "83.242.128.0/17",
            "84.201.128.0/18", "84.204.0.0/16", "84.237.0.0/16", "84.252.64.0/18",
            "85.26.128.0/17", "85.94.0.0/17", "85.112.0.0/15", "85.140.0.0/14", "85.172.0.0/14", "85.234.0.0/16", "85.249.0.0/16",
            "87.226.0.0/16", "87.240.128.0/18", "87.244.0.0/15", "87.250.224.0/19",
            "88.147.128.0/17", "88.201.128.0/17",
            "89.104.0.0/15", "89.108.64.0/18", "89.110.0.0/15", "89.169.0.0/16", "89.175.0.0/16", "89.178.0.0/15", "89.208.0.0/16", "89.222.128.0/17", "89.250.0.0/16",
            "90.150.0.0/15", "90.154.0.0/16", "90.156.128.0/17", "90.188.0.0/15",
            "91.76.0.0/14", "91.105.192.0/19", "91.144.128.0/17", "91.185.224.0/19", "91.192.0.0/18", "91.200.0.0/16", "91.206.0.0/16", "91.210.0.0/16",
            "92.36.0.0/14", "92.100.0.0/14", "92.124.0.0/14", "92.240.64.0/18", "92.242.0.0/16", "92.255.0.0/16",
            "93.80.0.0/15", "93.100.0.0/16", "93.120.0.0/16", "93.158.128.0/18", "93.170.0.0/15", "93.178.64.0/18", "93.180.0.0/16", "93.186.224.0/20",
            "94.19.0.0/16", "94.25.0.0/16", "94.41.0.0/16", "94.50.0.0/15", "94.79.0.0/16", "94.100.176.0/20", "94.158.0.0/16", "94.180.0.0/15", "94.241.192.0/18", "94.246.64.0/18", "94.253.0.0/16",
            "95.24.0.0/13", "95.32.0.0/15", "95.52.0.0/14", "95.72.0.0/14", "95.84.128.0/17", "95.104.0.0/14", "95.108.128.0/17", "95.131.0.0/16", "95.153.64.0/18", "95.161.0.0/16", "95.163.0.0/16", "95.165.0.0/16", "95.167.0.0/16", "95.172.0.0/15", "95.188.0.0/14", "95.213.0.0/17", "95.220.0.0/15",
            "109.124.192.0/18", "109.165.0.0/16", "109.172.0.0/15", "109.184.0.0/13", "109.194.0.0/15", "109.200.0.0/16", "109.234.32.0/19", "109.252.0.0/16",
            "128.68.0.0/14", "128.72.0.0/14",
            "176.8.0.0/14", "176.14.0.0/15", "176.59.0.0/16", "176.96.0.0/15", "176.100.0.0/15", "176.112.0.0/16", "176.120.0.0/16", "176.192.0.0/14", "176.212.0.0/14",
            "178.34.0.0/15", "178.44.0.0/14", "178.64.0.0/13", "178.72.0.0/14", "178.140.0.0/15", "178.154.128.0/17", "178.176.0.0/15", "178.178.0.0/16", "178.204.0.0/14", "178.210.0.0/15", "178.216.0.0/16", "178.234.0.0/16", "178.248.232.0/21",
            "188.16.0.0/12", "188.128.0.0/14", "188.134.0.0/16", "188.162.0.0/16", "188.168.0.0/14", "188.170.0.0/16", "188.186.0.0/15", "188.191.0.0/16", "188.232.0.0/14", "188.242.0.0/15", "188.244.0.0/16",
            "193.232.0.0/16", "194.87.0.0/16", "195.14.32.0/19", "195.19.0.0/16", "195.91.0.0/16", "195.98.64.0/19", "195.131.0.0/16", "195.208.0.0/16", "195.239.0.0/16",
            "212.1.224.0/19", "212.12.0.0/18", "212.44.128.0/19", "212.45.0.0/19", "212.46.192.0/18", "212.49.96.0/19", "212.92.128.0/18", "212.119.96.0/19", "212.164.0.0/16", "212.220.0.0/16", "212.233.64.0/18",
            "213.87.0.0/16", "213.108.0.0/16", "213.135.64.0/18", "213.141.128.0/18", "213.158.0.0/19", "213.177.96.0/19", "213.180.192.0/19", "213.221.0.0/18", "213.228.64.0/18", "213.234.0.0/16", "213.247.128.0/17",
            "217.10.32.0/20", "217.23.112.0/20", "217.26.0.0/18", "217.66.144.0/20", "217.69.128.0/20", "217.71.128.0/19", "217.74.32.0/20", "217.106.0.0/15", "217.118.64.0/18", "217.150.32.0/19", "217.175.0.0/19",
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
