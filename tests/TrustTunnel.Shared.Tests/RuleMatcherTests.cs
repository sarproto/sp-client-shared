using System.Net;
using TrustTunnel.Core.Models;
using TrustTunnel.Core.Routing;

namespace TrustTunnel.Tests;

public class RuleMatcherTests
{
    private static RuleMatcher Matcher(IEnumerable<RoutingRule> rules, RuleAction final = RuleAction.Proxy,
        bool bypassPrivate = true) =>
        new(rules.ToList(), new RoutingSettings { FinalAction = final, BypassPrivateNetworks = bypassPrivate });

    [Fact]
    public void First_Matching_Rule_Wins()
    {
        var matcher = Matcher([
            Rule(RuleTargetType.DomainSuffix, "example.com", RuleAction.Direct),
            Rule(RuleTargetType.DomainSuffix, "ads.example.com", RuleAction.Block),
        ]);
        var decision = matcher.Match(new RoutingContext { Host = "ads.example.com", Port = 443 });
        Assert.Equal(RuleAction.Direct, decision.Action);
        Assert.Equal("example.com", decision.Rule?.Value);
    }

    [Fact]
    public void Domain_Suffix_Matches_Root_And_Subdomains_But_Not_Suffix_Trap()
    {
        var matcher = Matcher([Rule(RuleTargetType.DomainSuffix, "example.com", RuleAction.Proxy)],
            RuleAction.Direct);
        Assert.Equal(RuleAction.Proxy, matcher.Match(new RoutingContext { Host = "example.com", Port = 443 }).Action);
        Assert.Equal(RuleAction.Proxy, matcher.Match(new RoutingContext { Host = "a.b.example.com", Port = 443 }).Action);
        Assert.Equal(RuleAction.Direct, matcher.Match(new RoutingContext { Host = "badexample.com", Port = 443 }).Action);
        Assert.Equal(RuleAction.Direct, matcher.Match(new RoutingContext { Host = "example.com.evil.net", Port = 443 }).Action);
    }

    [Fact]
    public void Wildcard_And_Full_Domain_Rules_Work()
    {
        var matcher = Matcher([
            Rule(RuleTargetType.DomainSuffix, "*.only-sub.example.com", RuleAction.Block),
            Rule(RuleTargetType.DomainSuffix, "full:exact.example.com", RuleAction.Direct),
        ]);
        Assert.Equal(RuleAction.Block,
            matcher.Match(new RoutingContext { Host = "a.only-sub.example.com", Port = 1 }).Action);
        Assert.Equal(RuleAction.Proxy,
            matcher.Match(new RoutingContext { Host = "only-sub.example.com", Port = 1 }).Action);
        Assert.Equal(RuleAction.Direct,
            matcher.Match(new RoutingContext { Host = "exact.example.com", Port = 1 }).Action);
        Assert.Equal(RuleAction.Proxy,
            matcher.Match(new RoutingContext { Host = "sub.exact.example.com", Port = 1 }).Action);
    }

    [Fact]
    public void Keyword_Regex_And_Idn_Are_Supported()
    {
        var matcher = Matcher([
            Rule(RuleTargetType.DomainKeyword, "tiktok", RuleAction.Block),
            Rule(RuleTargetType.DomainRegex, @"^ads\d+\.", RuleAction.Direct),
        ]);
        Assert.Equal(RuleAction.Block,
            matcher.Match(new RoutingContext { Host = "www.tiktok.com", Port = 1 }).Action);
        Assert.Equal(RuleAction.Direct,
            matcher.Match(new RoutingContext { Host = "ads42.example.com", Port = 1 }).Action);
        Assert.Equal(RuleAction.Proxy,
            matcher.Match(new RoutingContext { Host = "президент.рф", Port = 1 }).Action);
    }

    [Fact]
    public void Ip_Cidr_And_GeoIp_Rules_Work_For_V4_And_V6()
    {
        var matcher = Matcher([
            Rule(RuleTargetType.IpCidr, "10.0.0.0/8, 2001:db8::/32", RuleAction.Block),
            Rule(RuleTargetType.IpCidr, "geoip:private", RuleAction.Direct),
        ]);
        Assert.Equal(RuleAction.Block,
            matcher.Match(new RoutingContext { Host = "10.1.2.3", Address = IPAddress.Parse("10.1.2.3"), Port = 1 }).Action);
        Assert.Equal(RuleAction.Block,
            matcher.Match(new RoutingContext { Host = "2001:db8::1", Address = IPAddress.Parse("2001:db8::1"), Port = 1 }).Action);
        Assert.Equal(RuleAction.Direct,
            matcher.Match(new RoutingContext { Host = "192.168.1.1", Address = IPAddress.Parse("192.168.1.1"), Port = 1 }).Action);
        Assert.Equal(RuleAction.Proxy,
            matcher.Match(new RoutingContext { Host = "8.8.8.8", Address = IPAddress.Parse("8.8.8.8"), Port = 1 }).Action);
    }

    [Fact]
    public void Port_Ranges_And_Protocols_Are_Respected()
    {
        var rules = new[]
        {
            new RoutingRule { Target = RuleTargetType.Port, Value = "443", Action = RuleAction.Block, Protocol = RuleProtocol.Udp },
            new RoutingRule { Target = RuleTargetType.Port, Value = "8000-8100", Action = RuleAction.Direct },
        };
        var matcher = Matcher(rules);
        Assert.Equal(RuleAction.Block,
            matcher.Match(new RoutingContext { Host = "x.com", Port = 443, Protocol = RuleProtocol.Udp }).Action);
        Assert.Equal(RuleAction.Proxy,
            matcher.Match(new RoutingContext { Host = "x.com", Port = 443, Protocol = RuleProtocol.Tcp }).Action);
        Assert.Equal(RuleAction.Direct,
            matcher.Match(new RoutingContext { Host = "x.com", Port = 8050, Protocol = RuleProtocol.Tcp }).Action);
    }

    [Fact]
    public void Process_Rules_Support_Wildcards_And_Exe_Suffix()
    {
        var matcher = Matcher([
            Rule(RuleTargetType.ProcessName, "qbit*, deluge.exe", RuleAction.Direct),
        ]);
        Assert.Equal(RuleAction.Direct,
            matcher.Match(new RoutingContext { Host = "x.com", Port = 1, ProcessName = "qbittorrent" }).Action);
        Assert.Equal(RuleAction.Direct,
            matcher.Match(new RoutingContext { Host = "x.com", Port = 1, ProcessName = "deluge" }).Action);
        Assert.Equal(RuleAction.Proxy,
            matcher.Match(new RoutingContext { Host = "x.com", Port = 1, ProcessName = "chrome" }).Action);
    }

    [Fact]
    public void Private_Networks_Bypass_Can_Be_Disabled()
    {
        var matcher = Matcher([], RuleAction.Proxy, bypassPrivate: true);
        Assert.Equal(RuleAction.Direct, matcher.Match(new RoutingContext
        {
            Host = "router.local", Address = IPAddress.Parse("192.168.1.1"), Port = 80,
        }).Action);

        var strict = Matcher([], RuleAction.Proxy, bypassPrivate: false);
        Assert.Equal(RuleAction.Proxy, strict.Match(new RoutingContext
        {
            Address = IPAddress.Parse("192.168.1.1"), Host = "192.168.1.1", Port = 80,
        }).Action);
    }

    [Fact]
    public void Final_Action_And_Block_Work()
    {
        var direct = Matcher([], RuleAction.Direct);
        Assert.Equal(RuleAction.Direct, direct.Match(new RoutingContext { Host = "example.com", Port = 443 }).Action);
        var block = Matcher([Rule(RuleTargetType.DomainSuffix, "example.com", RuleAction.Block)]);
        var decision = block.Match(new RoutingContext { Host = "example.com", Port = 443 });
        Assert.True(decision.IsBlocked);
    }

    [Fact]
    public void Compiler_Produces_Exclusions_And_Warnings()
    {
        var rules = new[]
        {
            new RoutingRule { Target = RuleTargetType.DomainSuffix, Value = "example.com, *.test.org", Action = RuleAction.Direct },
            new RoutingRule { Target = RuleTargetType.IpCidr, Value = "10.0.0.0/8", Action = RuleAction.Direct },
            new RoutingRule { Target = RuleTargetType.Port, Value = "443, 8000-8100", Action = RuleAction.Direct },
            new RoutingRule { Target = RuleTargetType.ProcessName, Value = "chrome", Action = RuleAction.Direct },
            new RoutingRule { Target = RuleTargetType.DomainSuffix, Value = "ads.com", Action = RuleAction.Block },
            new RoutingRule { Target = RuleTargetType.DomainRegex, Value = "regex", Action = RuleAction.Direct },
            new RoutingRule { Target = RuleTargetType.DomainSuffix, Value = "proxy.example.com", Action = RuleAction.Proxy },
        };
        var plan = RoutingCompiler.Compile(rules,
            new RoutingSettings { FinalAction = RuleAction.Proxy });
        Assert.Equal("general", plan.VpnMode);
        Assert.Contains("example.com", plan.Exclusions);
        Assert.Contains("test.org", plan.Exclusions);
        Assert.Contains("10.0.0.0/8", plan.Exclusions);
        Assert.Contains("*:443", plan.Exclusions);
        Assert.DoesNotContain("proxy.example.com", plan.Exclusions);
        Assert.True(plan.Warnings.Count >= 2);

        var selective = RoutingCompiler.Compile(rules,
            new RoutingSettings { FinalAction = RuleAction.Direct });
        Assert.Equal("selective", selective.VpnMode);
        Assert.Contains("proxy.example.com", selective.Exclusions);
        Assert.DoesNotContain("example.com", selective.Exclusions);
    }

    [Fact]
    public void Compiler_Expands_Ip_Range_Ending_At_Broadcast_Address()
    {
        var rules = new[]
        {
            new RoutingRule { Target = RuleTargetType.IpCidr, Value = "255.255.255.0-255.255.255.255", Action = RuleAction.Direct },
        };
        var plan = RoutingCompiler.Compile(rules, new RoutingSettings { FinalAction = RuleAction.Proxy });
        Assert.Equal(256, plan.Exclusions.Count);
        Assert.Contains("255.255.255.0", plan.Exclusions);
        Assert.Contains("255.255.255.255", plan.Exclusions);
    }

    private static RoutingRule Rule(RuleTargetType target, string value, RuleAction action) =>
        new() { Target = target, Value = value, Action = action, Name = value };
}
