using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Saturn.AppLogic;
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
    public void DeepLink_Roundtrips_4Byte_VarInt_Large_Certificate()
    {
        var largePem = "-----BEGIN CERTIFICATE-----\n" +
                       Convert.ToBase64String(new byte[20_000]) +
                       "\n-----END CERTIFICATE-----";
        var endpoint = new EndpointConfig
        {
            Hostname = "vpn.example.com",
            Addresses = ["198.51.100.10:443"],
            Username = "alice",
            Password = "secret",
            Certificate = largePem,
            TlsProfile = TlsProfile.Firefox,
        };
        var link = DeepLinkCodec.Encode(endpoint, "Large Cert");
        var decoded = DeepLinkCodec.DecodeResult(link);
        Assert.Equal("Large Cert", decoded.Name);
        Assert.Equal("vpn.example.com", decoded.Endpoint.Hostname);
        Assert.Equal(TlsProfile.Firefox, decoded.Endpoint.TlsProfile);
        Assert.Contains("BEGIN CERTIFICATE", decoded.Endpoint.Certificate);
    }

    [Fact]
    public void DeepLink_Rejects_Unknown_TlsProfile_With_DeepLinkException()
    {
        using var ms = new MemoryStream();
        ms.Write([0x00, 0x01, 0x02]); // version 2
        ms.Write([0x0E, 0x13]); // subscription url (19 bytes)
        ms.Write(Encoding.UTF8.GetBytes("https://a.example/s"));
        ms.Write([0x10, 0x01, 0x7F]); // unknown TLS profile id
        var b64 = Convert.ToBase64String(ms.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Throws<DeepLinkException>(() => DeepLinkCodec.Decode("saturn://?" + b64));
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
            {"version":1,"hostname":"vpn.example","address":"198.51.100.1:443","username":"u","password":"p",
             "has_ipv6":true,"upstream_protocol":"auto","anti_dpi":false,"skip_verification":false,
             "dns_upstreams":["tls://1.1.1.1"]}
            """);
        var applied = doc.ApplyTo(new EndpointConfig());
        Assert.Equal(["tls://1.1.1.1"], applied.DnsUpstreams);
    }

    [Fact]
    public void ProfileImporter_Preserves_Selective_FinalAction()
    {
        const string toml = """
            vpn_mode = "selective"
            exclusions = ["example.com"]
            [endpoint]
            hostname = "vpn.example"
            addresses = ["198.51.100.1:443"]
            username = "u"
            password = "p"
            """;
        var result = ProfileImporter.Import(toml);
        Assert.Equal(RuleAction.Direct, result.FinalAction);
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
        Assert.Equal("*.exe", FilePickerFilters.EngineExecutable("saturn_client.exe").Pattern.Split(';')[1]);
        Assert.Equal("trusttunnel_client", FilePickerFilters.EngineExecutable("trusttunnel_client").Pattern);
    }
}
