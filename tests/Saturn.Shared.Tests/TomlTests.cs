using Tomlyn;
using Tomlyn.Model;
using Saturn.Core.Models;
using Saturn.Core.Toml;

namespace Saturn.Tests;

public class TomlTests
{
    [Fact]
    public void Writer_Produces_Valid_Engine_Config_And_Escapes_Secrets()
    {
        var profile = new Profile
        {
            Name = "Profile \"quoted\"\nname",
            Endpoint = new EndpointConfig
            {
                Hostname = "vpn.example.com",
                Addresses = ["1.2.3.4:443", "[2001:db8::1]:443"],
                Username = "user\\name",
                Password = "p@ss\"word\nnext",
                HasIpv6 = true,
                UpstreamProtocol = UpstreamProtocol.Http2,
                TlsProfile = TlsProfile.ChromeCanary,
                DnsUpstreams = ["tls://1.1.1.1"],
                CustomSni = "sni.example.com",
                ClientRandom = "aabb/16",
                AntiDpi = true,
                SkipVerification = true,
                Certificate = "-----BEGIN CERTIFICATE-----\nAAAA\n-----END CERTIFICATE-----",
            },
        };
        var settings = new AppSettings
        {
            LogLevel = "debug",
            KillSwitch = true,
            PostQuantum = false,
            TunMtu = 1400,
            TunIncludedRoutes = "0.0.0.0/0, 2000::/3",
            TunExcludedRoutes = "10.0.0.0/8, 192.168.0.0/16",
        };

        var engineConfig = ClientConfigWriter.Build(profile, settings, ConnectionMode.Tun, 10809,
            "selective", ["example.com", "*:53"]);
        var model = Toml.ToModel(engineConfig.Toml);
        Assert.Equal("debug", model["loglevel"]);
        Assert.Equal("selective", model["vpn_mode"]);
        Assert.True((bool)model["killswitch_enabled"]);
        Assert.False((bool)model["post_quantum_group_enabled"]);
        Assert.Equal(2, ((TomlArray)model["exclusions"]).Count);

        var endpoint = (TomlTable)model["endpoint"];
        Assert.Equal("vpn.example.com", endpoint["hostname"]);
        Assert.Equal("sni.example.com", endpoint["custom_sni"]);
        Assert.Equal("user\\name", endpoint["username"]);
        Assert.Equal("p@ss\"word\nnext", endpoint["password"]);
        Assert.Equal("chrome_canary", endpoint["tls_profile"]);
        Assert.Equal("tls://1.1.1.1", ((TomlArray)endpoint["dns_upstreams"])[0]);
        Assert.Contains("BEGIN CERTIFICATE", (string)endpoint["certificate"]);

        var tun = (TomlTable)((TomlTable)model["listener"])["tun"];
        Assert.Equal(1400L, tun["mtu_size"]);
        Assert.Equal(2, ((TomlArray)tun["excluded_routes"]).Count);
    }

    [Fact]
    public void Writer_ProxyMode_Uses_Socks_Listener()
    {
        var profile = new Profile
        {
            Name = "Proxy",
            Endpoint = new EndpointConfig
            {
                Hostname = "vpn.example.com",
                Addresses = ["1.2.3.4:443"],
                Username = "u",
                Password = "p",
            },
        };
        var config = ClientConfigWriter.Build(profile, new AppSettings(), ConnectionMode.Proxy, 10809);
        var model = Toml.ToModel(config.Toml);
        var socks = (TomlTable)((TomlTable)model["listener"])["socks"];
        Assert.Equal("127.0.0.1:10809", socks["address"]);
        Assert.False(((TomlTable)model["listener"]).ContainsKey("tun"));
    }

    [Fact]
    public void Imports_Client_Config_With_Tun_Listener_And_Exclusions()
    {
        const string toml = """
            loglevel = "info"
            vpn_mode = "general"
            killswitch_enabled = true
            exclusions = ["example.com", "10.0.0.0/8", "*:53"]

            [endpoint]
            hostname = "vpn.example.com"
            addresses = ["1.2.3.4:443", "5.6.7.8:443"]
            has_ipv6 = false
            username = "alice"
            password = "s3cret"
            client_random = "aabb/16"
            skip_verification = true
            upstream_protocol = "http3"
            tls_profile = "firefox"
            anti_dpi = true
            dns_upstreams = ["tls://1.1.1.1"]
            name = "Imported server"

            [listener.tun]
            mtu_size = 1300
            included_routes = ["0.0.0.0/0"]
            excluded_routes = ["10.0.0.0/8"]
            """;

        var result = ProfileImporter.Import(toml);
        Assert.Equal(ImportKind.Toml, result.Kind);
        Assert.Equal(ConnectionMode.Tun, result.Mode);
        Assert.Equal("Imported server", result.Profile.Name);
        Assert.Equal("vpn.example.com", result.Profile.Endpoint.Hostname);
        Assert.Equal(["1.2.3.4:443", "5.6.7.8:443"], result.Profile.Endpoint.Addresses);
        Assert.False(result.Profile.Endpoint.HasIpv6);
        Assert.Equal("alice", result.Profile.Endpoint.Username);
        Assert.Equal("s3cret", result.Profile.Endpoint.Password);
        Assert.Equal("aabb/16", result.Profile.Endpoint.ClientRandom);
        Assert.True(result.Profile.Endpoint.SkipVerification);
        Assert.Equal(UpstreamProtocol.Http3, result.Profile.Endpoint.UpstreamProtocol);
        Assert.Equal(TlsProfile.Firefox, result.Profile.Endpoint.TlsProfile);
        Assert.True(result.Profile.Endpoint.AntiDpi);
        Assert.Equal(3, result.Rules.Count);
        Assert.All(result.Rules, rule => Assert.Equal(RuleAction.Direct, rule.Action));
        Assert.Contains(result.Rules, rule => rule.Target == RuleTargetType.Port && rule.Value == "53");
    }

    [Fact]
    public void Imports_Endpoint_Style_Top_Level_Config()
    {
        var cert = TestUtil.SelfSignedPem();
        var certEscaped = cert.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "")
            .Replace("\n", "\\n");
        var toml = "hostname = \"vpn.example.com\"\n" +
                   "addresses = [\"1.2.3.4:443\"]\n" +
                   "custom_sni = \"example.org\"\n" +
                   "has_ipv6 = true\n" +
                   "username = \"premium\"\n" +
                   "password = \"s3cretPass\"\n" +
                   "skip_verification = false\n" +
                   "certificate = \"" + certEscaped + "\"\n" +
                   "upstream_protocol = \"http2\"\n" +
                   "anti_dpi = false\n" +
                   "subscription_url = \"https://u:p@vpn.example.com/sub\"\n";

        var result = ProfileImporter.Import(toml);
        Assert.Equal("vpn.example.com", result.Profile.Endpoint.Hostname);
        Assert.Equal("example.org", result.Profile.Endpoint.CustomSni);
        Assert.Equal("https://u:p@vpn.example.com/sub", result.Profile.Endpoint.SubscriptionUrl);
        Assert.Contains("BEGIN CERTIFICATE", result.Profile.Endpoint.Certificate);
    }

    [Fact]
    public void Imports_Selective_Mode_As_Proxy_Rules()
    {
        const string toml = """
            vpn_mode = "selective"
            exclusions = ["netflix.com", "203.0.113.0/24"]

            [endpoint]
            hostname = "vpn.example.com"
            addresses = ["1.2.3.4:443"]
            username = "u"
            password = "p"

            [listener.socks]
            address = "127.0.0.1:1080"
            """;

        var result = ProfileImporter.Import(toml);
        Assert.Equal(ConnectionMode.Proxy, result.Mode);
        Assert.All(result.Rules, rule => Assert.Equal(RuleAction.Proxy, rule.Action));
    }

    [Theory]
    [InlineData("not toml at all [")]
    [InlineData("[endpoint]\nhostname = \"x\"")]
    [InlineData("[endpoint]\nhostname = \"x\"\naddresses = [\"1.1.1.1:443\"]")]
    public void Rejects_Incomplete_Configs(string toml)
    {
        Assert.Throws<ConfigImportException>(() => ProfileImporter.Import(toml));
    }

    [Fact]
    public void Tun_Writer_Respects_Ipv6_And_Killswitch_Options()
    {
        var profile = new Profile
        {
            Name = "Tun",
            Endpoint = new EndpointConfig
            {
                Hostname = "vpn.example.com",
                Addresses = ["1.2.3.4:443"],
                Username = "u",
                Password = "p",
                HasIpv6 = true,
            },
        };
        var settings = new AppSettings
        {
            KillSwitch = true,
            TunAllowIpv6 = false,
            TunIncludedRoutes = "0.0.0.0/0, 2000::/3",
            TunExcludedRoutes = "10.0.0.0/8, fc00::/7",
        };
        var model = Toml.ToModel(ClientConfigWriter.Build(profile, settings, ConnectionMode.Tun, 10809).Toml);
        Assert.True((bool)model["killswitch_enabled"]);
        Assert.False((bool)((TomlTable)model["endpoint"])["has_ipv6"]);
        var tun = (TomlTable)((TomlTable)model["listener"])["tun"];
        Assert.DoesNotContain(((TomlArray)tun["included_routes"]).OfType<string>(), route => route.Contains(':'));
        Assert.DoesNotContain(((TomlArray)tun["excluded_routes"]).OfType<string>(), route => route.Contains(':'));

        var proxyModel = Toml.ToModel(ClientConfigWriter.Build(profile, new AppSettings
        {
            KillSwitch = true,
            AllowLanConnections = true,
            RouterUsername = "lan",
            RouterPassword = "secret",
        }, ConnectionMode.Proxy, 10809).Toml);
        Assert.False((bool)proxyModel["killswitch_enabled"]);
        var socks = (TomlTable)((TomlTable)proxyModel["listener"])["socks"];
        Assert.Equal("127.0.0.1:10809", socks["address"]);
        Assert.False(socks.ContainsKey("username"));
        Assert.False(socks.ContainsKey("password"));
    }

    [Fact]
    public void Importer_Recognizes_Subscription_Json_And_Url()
    {
        const string json = """
            {"version":1,"hostname":"vpn.example.com","address":"1.2.3.4:443",
             "username":"u","password":"p","has_ipv6":true,"upstream_protocol":"http2",
             "anti_dpi":false,"skip_verification":false,"name":"JSON server",
             "dns_upstreams":["1.1.1.1"]}
            """;
        var jsonResult = ProfileImporter.Import(json);
        Assert.Equal(ImportKind.SubscriptionJson, jsonResult.Kind);
        Assert.Equal("JSON server", jsonResult.Profile.Name);

        var urlResult = ProfileImporter.Import("https://u:p@vpn.example.com/sub");
        Assert.Equal(ImportKind.SubscriptionUrl, urlResult.Kind);
        Assert.True(urlResult.NeedsSubscriptionFetch);
        Assert.Equal("https://u:p@vpn.example.com/sub", urlResult.Profile.Endpoint.SubscriptionUrl);

        Assert.Throws<ConfigImportException>(() => ProfileImporter.Import("http://insecure.example.com/sub"));
    }
}
