using Saturn.Core.Crypto;
using Saturn.Core.Models;
using Saturn.Core.Subscriptions;
using Xunit;

namespace Saturn.Shared.Tests;

public class SubscriptionTests
{
    [Fact]
    public void Parses_Valid_Saturn_V1_Subscription_Json()
    {
        var (priv, pub) = Ed25519.GenerateKeyPair();
        var pin = new string('d', 64);
        var json = $$"""
            {
              "version": 1,
              "name": "Helsinki",
              "addresses": ["198.51.100.20:443"],
              "sni": "hel.example.com",
              "pin_sha256": "{{pin}}",
              "device_key": "{{priv}}",
              "transport": "quic",
              "stealth": true,
              "padding": true,
              "dns": ["1.1.1.1"]
            }
            """;
        var doc = SubscriptionDocument.Parse(json);
        var ep = doc.ApplyTo(new EndpointConfig());
        Assert.Equal("Helsinki", doc.Name);
        Assert.Equal("198.51.100.20:443", ep.PrimaryAddress);
        Assert.Equal("hel.example.com", ep.EffectiveSni);
        Assert.Equal(pin, ep.PinSha256);
        Assert.Equal(pub, ep.DevicePublicKey);
        Assert.Equal(SaturnTransport.Quic, ep.Transport);
    }

    [Fact]
    public void Rejects_Invalid_Version_Or_Pin()
    {
        Assert.Throws<SubscriptionException>(() => SubscriptionDocument.Parse("""{"version": 2, "address": "1.2.3.4:443"}"""));
        Assert.Throws<SubscriptionException>(() => SubscriptionDocument.Parse("""{"version": 1, "address": "1.2.3.4:443", "pin_sha256": "xyz"}"""));
    }
}
