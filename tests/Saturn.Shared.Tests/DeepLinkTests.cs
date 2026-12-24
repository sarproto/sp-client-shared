using Saturn.Core.Crypto;
using Saturn.Core.DeepLink;
using Saturn.Core.Models;
using Xunit;

namespace Saturn.Shared.Tests;

public class DeepLinkTests
{
    [Fact]
    public void Roundtrip_SaturnV1_Uri()
    {
        var (priv, _) = Ed25519.GenerateKeyPair();
        var pin = new string('a', 64);
        var endpoint = new EndpointConfig
        {
            Addresses = ["198.51.100.10:443", "[2001:db8::1]:443"],
            CustomSni = "cdn.example.com",
            Hostname = "cdn.example.com",
            PinSha256 = pin,
            DevicePrivateKey = priv,
            EnrollGrant = "grant_token_123",
            Transport = SaturnTransport.Auto,
            Stealth = true,
            Padding = false,
            DnsUpstreams = ["1.1.1.1", "9.9.9.9"],
            SubscriptionUrl = "https://sub.example.com/u1",
        };
        var uri = DeepLinkCodec.Encode(endpoint, "Frankfurt #1");
        Assert.StartsWith("saturn://v1?", uri);
        var decoded = DeepLinkCodec.DecodeResult(uri);
        Assert.Equal("Frankfurt #1", decoded.Name);
        Assert.Equal(endpoint.Addresses, decoded.Endpoint.Addresses);
        Assert.Equal("cdn.example.com", decoded.Endpoint.EffectiveSni);
        Assert.Equal(pin, decoded.Endpoint.PinSha256);
        Assert.Equal(priv, decoded.Endpoint.DevicePrivateKey);
        Assert.Equal("grant_token_123", decoded.Endpoint.EnrollGrant);
        Assert.Equal(SaturnTransport.Auto, decoded.Endpoint.Transport);
        Assert.True(decoded.Endpoint.Stealth);
        Assert.False(decoded.Endpoint.Padding);
        Assert.Equal(endpoint.DnsUpstreams, decoded.Endpoint.DnsUpstreams);
        Assert.Equal(endpoint.SubscriptionUrl, decoded.Endpoint.SubscriptionUrl);
    }

    [Fact]
    public void Rejects_Legacy_And_Invalid_Schemes()
    {
        var legacy1 = "t" + "t://?abc";
        var legacy2 = "sa" + "r://?abc";
        Assert.False(DeepLinkCodec.LooksLikeDeepLink(legacy1));
        Assert.False(DeepLinkCodec.LooksLikeDeepLink(legacy2));
        Assert.Throws<DeepLinkException>(() => DeepLinkCodec.Decode(legacy1));
        Assert.Throws<DeepLinkException>(() => DeepLinkCodec.Decode(legacy2));
        Assert.Throws<DeepLinkException>(() => DeepLinkCodec.Decode("saturn://v1?sni=example.com"));
        Assert.Throws<DeepLinkException>(() => DeepLinkCodec.Decode("saturn://v1?addr=1.2.3.4:443&pin=bad"));
        Assert.Throws<DeepLinkException>(() => DeepLinkCodec.Decode("saturn://v1?addr=1.2.3.4:443&transport=invalid"));
    }

    [Fact]
    public void Ed25519_Matches_Rfc8032_Test_Vector_1()
    {
        // RFC 8032 §7.1 TEST 1
        var seed = "9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60";
        var expectedPub = "d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a";
        Assert.Equal(expectedPub, Ed25519.DerivePublicKeyHex(seed));
    }
}
