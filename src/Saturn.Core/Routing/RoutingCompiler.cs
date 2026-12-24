using System.Net;
using Saturn.Core.Models;
using Saturn.Core.Utils;

namespace Saturn.Core.Routing;

public sealed record TunnelRoutingPlan(string VpnMode, List<string> Exclusions, List<string> Warnings);

/// <summary>
/// Compiles UI routing rules into the official engine's split-tunnelling exclusions.
/// The engine only understands domain/IP/CIDR/wildcard-port exclusions, so process,
/// keyword, regex and block rules are reported as warnings.
/// </summary>
public static class RoutingCompiler
{
    public static TunnelRoutingPlan Compile(IEnumerable<RoutingRule> rules, RoutingSettings settings)
    {
        var exclusions = new List<string>();
        var warnings = new List<string>();
        var wantProxy = settings.FinalAction == RuleAction.Proxy;
        var vpnMode = wantProxy ? "general" : "selective";
        var relevantAction = wantProxy ? RuleAction.Direct : RuleAction.Proxy;
        var unsupported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var blockRules = 0;
        var protocolRestricted = 0;

        foreach (var rule in rules)
        {
            if (!rule.Enabled || string.IsNullOrWhiteSpace(rule.Value)) continue;
            if (rule.Action == RuleAction.Block)
            {
                blockRules++;
                continue;
            }
            if (rule.Action != relevantAction) continue;
            if (rule.Protocol != RuleProtocol.Any) protocolRestricted++;

            switch (rule.Target)
            {
                case RuleTargetType.DomainSuffix:
                    foreach (var entry in RuleMatcher.Entries(rule.Value))
                    {
                        var value = entry.Trim();
                        if (value.StartsWith("full:", StringComparison.OrdinalIgnoreCase))
                        {
                            unsupported.Add("exact domains (full:)");
                            continue;
                        }
                        if (value.StartsWith("domain:", StringComparison.OrdinalIgnoreCase)) value = value[7..];
                        if (value.StartsWith("*.", StringComparison.Ordinal)) value = value[2..];
                        value = DomainUtil.Normalize(value);
                        if (value.Length > 0) exclusions.Add(value);
                    }
                    break;
                case RuleTargetType.IpCidr:
                    foreach (var entry in RuleMatcher.Entries(rule.Value))
                    {
                        if (entry.Equals("geoip:private", StringComparison.OrdinalIgnoreCase) ||
                            entry.Equals("geoip:ru", StringComparison.OrdinalIgnoreCase) ||
                            entry.Equals("geoip:cn", StringComparison.OrdinalIgnoreCase))
                        {
                            unsupported.Add("GeoIP");
                            continue;
                        }
                        var slash = entry.IndexOf('/');
                        if (slash >= 0)
                        {
                            var ipPart = entry[..slash];
                            var prefixPart = entry[(slash + 1)..];
                            if (IPAddress.TryParse(ipPart, out var net) &&
                                int.TryParse(prefixPart, out var prefix) &&
                                prefix >= 0 && prefix <= (net.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? 128 : 32))
                                exclusions.Add(entry);
                            else
                                unsupported.Add("invalid IP addresses");
                        }
                        else if (IPAddress.TryParse(entry, out _)) exclusions.Add(entry);
                        else if (entry.Contains('-'))
                        {
                            var range = ParseIpRange(entry);
                            if (range == null) unsupported.Add("IP ranges");
                            else exclusions.AddRange(range);
                        }
                        else unsupported.Add("invalid IP addresses");
                    }
                    break;
                case RuleTargetType.Port:
                    foreach (var entry in RuleMatcher.Entries(rule.Value))
                    {
                        var portValue = entry.StartsWith("*:", StringComparison.Ordinal) ? entry[2..] : entry;
                        if (portValue.Contains('-'))
                        {
                            unsupported.Add("port ranges");
                            continue;
                        }
                        if (int.TryParse(portValue, out var port) && port is > 0 and <= 65535)
                            exclusions.Add("*:" + port);
                        else unsupported.Add("invalid ports");
                    }
                    break;
                case RuleTargetType.DomainKeyword:
                    unsupported.Add("keywords");
                    break;
                case RuleTargetType.DomainRegex:
                    unsupported.Add("Regex");
                    break;
                case RuleTargetType.ProcessName:
                    unsupported.Add("process rules");
                    break;
            }
        }

        if (blockRules > 0)
            warnings.Add($"Block rules ({blockRules}) are not supported by the engine in TUN mode — use Proxy mode.");
        if (protocolRestricted > 0)
            warnings.Add("TCP/UDP restrictions are not supported in TUN exclusions and were applied to both protocols.");
        if (unsupported.Count > 0)
            warnings.Add("Rules skipped in TUN mode: " + string.Join(", ", unsupported) + ".");
        if (!wantProxy && exclusions.Count == 0)
            warnings.Add("The final action is Direct, but no VPN rules are configured — the tunnel will not be used.");

        return new TunnelRoutingPlan(vpnMode, exclusions.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), warnings);
    }

    private static IEnumerable<string>? ParseIpRange(string value)
    {
        var parts = value.Split('-', 2);
        if (!IPAddress.TryParse(parts[0].Trim(), out var from) || !IPAddress.TryParse(parts[1].Trim(), out var to))
            return null;
        if (from.AddressFamily != to.AddressFamily) return null;
        // The engine has no IP ranges; expand small ranges (max 256 addresses) to CIDRs.
        var result = new List<string>();
        var fromBytes = from.GetAddressBytes();
        var toBytes = to.GetAddressBytes();
        if (fromBytes.Length == 4)
        {
            var start = (uint)(fromBytes[0] << 24 | fromBytes[1] << 16 | fromBytes[2] << 8 | fromBytes[3]);
            var end = (uint)(toBytes[0] << 24 | toBytes[1] << 16 | toBytes[2] << 8 | toBytes[3]);
            if (end < start || end - start > 256) return null;
            for (var current = (long)start; current <= end; current++)
            {
                var address = (uint)current;
                result.Add($"{(address >> 24) & 255}.{(address >> 16) & 255}.{(address >> 8) & 255}.{address & 255}");
            }
            return result;
        }
        // IPv6 ranges are not expanded.
        return null;
    }
}
