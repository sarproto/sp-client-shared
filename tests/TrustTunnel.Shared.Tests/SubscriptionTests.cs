using TrustTunnel.Core.Models;
using TrustTunnel.Core.Subscriptions;

namespace TrustTunnel.Tests;

public class SubscriptionTests
{
    [Fact]
    public void Parses_And_Applies_A_Full_Document()
    {
        const string json = """
            {
              "version": 1,
              "hostname": "new.example.com",
              "address": "5.6.7.8:8443",
              "username": "bob",
              "password": "hunter2",
              "has_ipv6": false,
              "upstream_protocol": "http3",
              "anti_dpi": true,
              "skip_verification": true,
              "certificate": "-----BEGIN CERTIFICATE-----\nAAAA\n-----END CERTIFICATE-----",
              "custom_sni": "sni.example.com",
              "client_random_prefix": "aabb/16",
              "client_random_auth_key": "001122334455",
              "tls_profile": "chrome_canary",
              "name": "Server Name",
              "dns_upstreams": ["tls://9.9.9.9", "1.1.1.1"],
              "future_field": {"ignored": true}
            }
            """;
        var document = SubscriptionDocument.Parse(json);
        Assert.Equal(1, document.Version);
        Assert.Equal("Server Name", document.Name);
        Assert.Equal(["tls://9.9.9.9", "1.1.1.1"], document.DnsUpstreams);

        var endpoint = document.ApplyTo(new EndpointConfig
        {
            Hostname = "old.example.com",
            Addresses = ["1.1.1.1:443"],
            Certificate = "old",
            SubscriptionUrl = "https://u:p@sub.example.com/x",
            DnsUpstreams = ["8.8.8.8"],
        });
        Assert.Equal("new.example.com", endpoint.Hostname);
        Assert.Equal(["5.6.7.8:8443"], endpoint.Addresses);
        Assert.Equal("bob", endpoint.Username);
        Assert.Equal("hunter2", endpoint.Password);
        Assert.False(endpoint.HasIpv6);
        Assert.Equal(UpstreamProtocol.Http3, endpoint.UpstreamProtocol);
        Assert.True(endpoint.AntiDpi);
        Assert.True(endpoint.SkipVerification);
        Assert.Equal("sni.example.com", endpoint.CustomSni);
        Assert.Equal("aabb/16", endpoint.ClientRandom);
        Assert.Equal("001122334455", endpoint.ClientRandomAuthKey);
        Assert.Equal(TlsProfile.ChromeCanary, endpoint.TlsProfile);
        Assert.Contains("BEGIN CERTIFICATE", endpoint.Certificate);
        Assert.True(endpoint.HasStaticConnectionParameters);
        Assert.Equal("https://u:p@sub.example.com/x", endpoint.SubscriptionUrl);
        Assert.Equal(["8.8.8.8"], endpoint.DnsUpstreams);
        Assert.NotNull(endpoint.SubscriptionLastFetchedAt);
    }

    [Theory]
    [InlineData("""{"version":2,"hostname":"a","address":"1.1.1.1:1","username":"u","password":"p","has_ipv6":true,"upstream_protocol":"http2","anti_dpi":false,"skip_verification":false}""")]
    [InlineData("""{"hostname":"a","address":"1.1.1.1:1","username":"u","password":"p","has_ipv6":true,"upstream_protocol":"http2","anti_dpi":false,"skip_verification":false}""")]
    [InlineData("""{"version":1,"hostname":"a","address":"1.1.1.1:1","username":"u","has_ipv6":true,"upstream_protocol":"http2","anti_dpi":false,"skip_verification":false}""")]
    [InlineData("""{"version":1,"hostname":"a","address":"1.1.1.1:1","username":"u","password":"p","has_ipv6":true,"upstream_protocol":"http9","anti_dpi":false,"skip_verification":false}""")]
    [InlineData("""{"version":1,"hostname":"a","address":"1.1.1.1:1","username":"u","password":"p","has_ipv6":true,"upstream_protocol":"http2","anti_dpi":false,"skip_verification":false,"tls_profile":"netscape"}""")]
    [InlineData("not json")]
    [InlineData("[1,2,3]")]
    public void Rejects_Invalid_Documents(string json)
    {
        Assert.Throws<SubscriptionException>(() => SubscriptionDocument.Parse(json));
    }

    [Fact]
    public void Minimal_Document_Defaults_And_Resets_Optional_Fields()
    {
        const string json = """
            {"version":1,"hostname":"vpn.example.com","address":"1.2.3.4:443",
             "username":"u","password":"p","has_ipv6":true,"upstream_protocol":"http2",
             "anti_dpi":false,"skip_verification":false}
            """;
        var document = SubscriptionDocument.Parse(json);
        var endpoint = document.ApplyTo(new EndpointConfig
        {
            Certificate = "pinned",
            CustomSni = "old",
            ClientRandom = "ff/8",
            ClientRandomAuthKey = "deadbeef",
            TlsProfile = TlsProfile.Firefox,
            AntiDpi = true,
            SkipVerification = true,
        });
        Assert.Equal("", endpoint.Certificate);
        Assert.Equal("", endpoint.CustomSni);
        Assert.Equal("", endpoint.ClientRandom);
        Assert.Equal("", endpoint.ClientRandomAuthKey);
        Assert.Equal(TlsProfile.Chrome, endpoint.TlsProfile);
        Assert.False(endpoint.AntiDpi);
        Assert.False(endpoint.SkipVerification);
    }
}
