using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Saturn.AppLogic;
using Saturn.Core.Crypto;
using Saturn.Core.DeepLink;
using Saturn.Core.Models;
using Saturn.Core.Platform;
using Saturn.Core.Routing;
using Saturn.Core.State;
using Saturn.Core.Subscriptions;
using Saturn.Core.Toml;
using Saturn.Engine;
using Saturn.Presentation.Services;
using Saturn.Routing;
using Xunit;

namespace Saturn.Shared.Tests;

public sealed class AuditRegressionTests
{
    [Fact]
    public void DeepLink_Roundtrips_Pinned_Sha256_And_Transport()
    {
        var (priv, pub) = Ed25519.GenerateKeyPair();
        var endpoint = new EndpointConfig
        {
            Hostname = "vpn.example.com",
            CustomSni = "vpn.example.com",
            Addresses = ["198.51.100.10:443"],
            DevicePrivateKey = priv,
            PinSha256 = new string('a', 64),
            Transport = SaturnTransport.Tcp,
            Stealth = true,
            Padding = true,
        };
        var link = DeepLinkCodec.Encode(endpoint, "Pinned Node");
        var decoded = DeepLinkCodec.DecodeResult(link);
        Assert.Equal("Pinned Node", decoded.Name);
        Assert.Equal("vpn.example.com", decoded.Endpoint.EffectiveSni);
        Assert.Equal(SaturnTransport.Tcp, decoded.Endpoint.Transport);
        Assert.Equal(pub, decoded.Endpoint.DevicePublicKey);
    }

    [Fact]
    public void DeepLink_Rejects_Unknown_Transport_With_DeepLinkException()
    {
        Assert.Throws<DeepLinkException>(() =>
            DeepLinkCodec.Decode("saturn://v1?addr=1.2.3.4:443&transport=wireguard"));
    }

    [Fact]
    public void GeoIp_Ru_And_Cn_Do_Not_Leak_Major_Foreign_Networks()
    {
        var rules = new[]
        {
            new RoutingRule { Name = "RU", Target = RuleTargetType.IpCidr, Value = "geoip:ru", Action = RuleAction.Direct },
            new RoutingRule { Name = "CN", Target = RuleTargetType.IpCidr, Value = "geoip:cn", Action = RuleAction.Direct },
        };
        var matcher = new RuleMatcher(rules, new RoutingSettings { FinalAction = RuleAction.Proxy, BypassPrivateNetworks = false });

        // Meta, Telegram, Cloudflare, Google, AWS/APNIC non-CN must stay on VPN.
        foreach (var ip in new[] { "31.13.72.36", "91.108.56.130", "1.1.1.1", "8.8.8.8", "14.200.1.1", "101.100.1.1", "185.220.101.1" })
        {
            var d = matcher.Match(new RoutingContext { Address = IPAddress.Parse(ip), Port = 443 });
            Assert.Equal(RuleAction.Proxy, d.Action);
        }
        // Known Yandex / Rostelecom & China Telecom prefixes match Direct.
        Assert.Equal(RuleAction.Direct, matcher.Match(new RoutingContext { Address = IPAddress.Parse("77.88.55.242"), Port = 443 }).Action);
        Assert.Equal(RuleAction.Direct, matcher.Match(new RoutingContext { Address = IPAddress.Parse("114.114.114.114"), Port = 53 }).Action);
    }

    [Fact]
    public void Cidr_Isolates_Ipv6_From_Ipv4_And_Rejects_Negative_Prefix()
    {
        Assert.False(RuleMatcher.CidrContains(IPAddress.IPv6Any, 0, IPAddress.Parse("1.1.1.1")));
        Assert.False(RuleMatcher.CidrContains(IPAddress.Parse("2001:db8::"), 32, IPAddress.Parse("10.0.0.1")));
        Assert.False(RuleMatcher.CidrContains(IPAddress.Parse("10.0.0.0"), -5, IPAddress.Parse("1.1.1.1")));
        Assert.False(RuleMatcher.CidrContains(IPAddress.Parse("10.0.0.0"), 33, IPAddress.Parse("10.0.0.1")));
        Assert.True(RuleMatcher.CidrContains(IPAddress.Parse("10.0.0.0"), 8, IPAddress.Parse("::ffff:10.1.2.3")));
    }

    [Fact]
    public void DomainKeyword_Ignores_Empty_Normalized_Entry()
    {
        var matcher = new RuleMatcher(
            [new RoutingRule { Name = "dot", Target = RuleTargetType.DomainKeyword, Value = ".", Action = RuleAction.Block }],
            new RoutingSettings { FinalAction = RuleAction.Proxy });
        Assert.Equal(RuleAction.Proxy, matcher.Match(new RoutingContext { Host = "example.com", Port = 443 }).Action);
    }

    [Fact]
    public void Profile_ParsePrimaryAddress_Handles_Malformed_Bracket()
    {
        var endpoint = new EndpointConfig { Hostname = "fallback.example", Addresses = ["[broken"] };
        var (host, port) = endpoint.ParsePrimaryAddress();
        Assert.Equal("[broken", host);
        Assert.Equal(443, port);
    }

    [Fact]
    public void Subscription_Applies_Dns_When_Existing_Is_Empty()
    {
        var doc = SubscriptionDocument.Parse("""
            {"version":1,"sni":"vpn.example","address":"198.51.100.1:443",
             "has_ipv6":true,"transport":"auto","stealth":true,
             "dns":["1.1.1.1"]}
            """);
        var applied = doc.ApplyTo(new EndpointConfig());
        Assert.Equal(["1.1.1.1"], applied.DnsUpstreams);
    }

    [Fact]
    public void ProfileImporter_Parses_Saturn_Server_Config()
    {
        var (priv, _) = Ed25519.GenerateKeyPair();
        var toml = $"""
            [server]
            sni = "vpn.example"
            addresses = ["198.51.100.1:443"]
            device_key = "{priv}"
            transport = "quic"
            stealth = true
            """;
        var result = ProfileImporter.Import(toml);
        Assert.Equal(SaturnTransport.Quic, result.Profile.Endpoint.Transport);
        Assert.True(result.Profile.Endpoint.Stealth);
    }

    [Fact]
    public void Http_Connect_Port_80_Is_Preserved_Not_Rewritten_To_443()
    {
        var method = typeof(SocksRouter).GetMethod("TryParseAuthority",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(method);
        object?[] args = ["example.com:80", 443, null];
        var ok = (bool)method!.Invoke(null, args)!;
        Assert.True(ok);
        var parsed = Assert.IsType<Socks5Address>(args[2]);
        Assert.Equal("example.com", parsed.Host);
        Assert.Equal(80, parsed.Port);
    }

    [Fact]
    public void FilePickerFilters_EngineExecutable_Formats_Unix_And_Windows_Cleanly()
    {
        Assert.Equal("*.exe", FilePickerFilters.EngineExecutable("saturn-client.exe").Pattern.Split(';')[1]);
        Assert.Equal("saturn-client", FilePickerFilters.EngineExecutable("saturn-client").Pattern);
    }
}
