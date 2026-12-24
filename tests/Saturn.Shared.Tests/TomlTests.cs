using Saturn.Core.Crypto;
using Saturn.Core.Models;
using Saturn.Core.Routing;
using Saturn.Core.Toml;
using Xunit;

namespace Saturn.Shared.Tests;

public class TomlTests
{
    [Fact]
    public void ClientConfigWriter_Produces_Native_Saturn_Toml_And_Json()
    {
        var (priv, _) = Ed25519.GenerateKeyPair();
        var profile = new Profile
        {
            Name = "Test Node",
            Endpoint = new EndpointConfig
            {
                Addresses = ["198.51.100.10:443"],
                CustomSni = "cdn.example.com",
                PinSha256 = new string('b', 64),
                DevicePrivateKey = priv,
                Transport = SaturnTransport.Auto,
                Stealth = true,
                Padding = true,
            },
        };
        var settings = new AppSettings { EngineSocksPort = 10809, StealthMode = true };
        var cfg = ClientConfigWriter.Build(profile, settings, ConnectionMode.Proxy, 10809, includeDeviceKey: false);

        Assert.Contains("[server]", cfg.Toml);
        Assert.Contains("sni = \"cdn.example.com\"", cfg.Toml);
        Assert.Contains("transport = \"auto\"", cfg.Toml);
        Assert.Contains("stealth = true", cfg.Toml);
        Assert.Contains("events = \"json\"", cfg.Toml);
        // Secret key must NOT be written to disk TOML when passed via env var.
        Assert.DoesNotContain(priv, cfg.Toml);
        Assert.Contains("\"stdin_shutdown\":true", cfg.Json);
    }

    [Fact]
    public void ProfileImporter_Imports_Saturn_Toml()
    {
        var (priv, pub) = Ed25519.GenerateKeyPair();
        var pin = new string('c', 64);
        var toml = $"""
            [server]
            addresses = ["203.0.113.5:443"]
            sni = "edge.example.com"
            pin_sha256 = "{pin}"
            device_key = "{priv}"
            transport = "tcp"
            stealth = true
            padding = false

            [listener.socks]
            enabled = true
            listen = "127.0.0.1:1080"
            """;
        var imported = ProfileImporter.Import(toml, "Edge");
        Assert.Equal(ImportKind.Toml, imported.Kind);
        Assert.Equal("Edge", imported.Profile.Name);
        Assert.Equal("203.0.113.5:443", imported.Profile.Endpoint.PrimaryAddress);
        Assert.Equal(SaturnTransport.Tcp, imported.Profile.Endpoint.Transport);
        Assert.Equal(pin, imported.Profile.Endpoint.PinSha256);
        Assert.Equal(pub, imported.Profile.Endpoint.DevicePublicKey);
        Assert.False(imported.Profile.Endpoint.Padding);
        Assert.Equal(ConnectionMode.Proxy, imported.Mode);
    }

    [Fact]
    public void CidrMath_Excludes_Prefixes_Accurately()
    {
        var res = CidrMath.ExcludeCidrs(["10.0.0.0/22"], ["10.0.1.0/24"]);
        Assert.Equal(["10.0.0.0/24", "10.0.2.0/23"], res);

        var v6 = CidrMath.ExcludeCidrs(["2001:db8::/32"], ["2001:db8::/33"]);
        Assert.Equal(["2001:db8:8000::/33"], v6);
    }
}
