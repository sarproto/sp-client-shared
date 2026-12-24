using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Saturn.Core.DeepLink;
using Saturn.Core.Models;

namespace Saturn.Tests;

public class DeepLinkTests
{
    [Fact]
    public void RoundTrips_All_Fields()
    {
        var certPem = TestUtil.SelfSignedPem();
        var endpoint = new EndpointConfig
        {
            Hostname = "vpn.example.com",
            Addresses = ["203.0.113.10:443", "[2001:db8::1]:8443"],
            CustomSni = "cdn.example.org",
            HasIpv6 = false,
            Username = "premium user",
            Password = "p@ss:word/with spaces",
            ClientRandom = "aabbccdd/32",
            ClientRandomAuthKey = "0011223344556677",
            SkipVerification = true,
            Certificate = certPem,
            UpstreamProtocol = UpstreamProtocol.Http3,
            TlsProfile = TlsProfile.Firefox,
            AntiDpi = true,
            DnsUpstreams = ["tls://1.1.1.1", "https://dns.google/dns-query"],
            SubscriptionUrl = "https://user:pass@vpn.example.com/subscription",
        };

        var link = DeepLinkCodec.Encode(endpoint, "My server");
        Assert.StartsWith("saturn://?", link);

        var result = DeepLinkCodec.DecodeResult(link);
        Assert.Equal("My server", result.Name);
        Assert.Equal(endpoint.Hostname, result.Endpoint.Hostname);
        Assert.Equal(endpoint.Addresses, result.Endpoint.Addresses);
        Assert.Equal(endpoint.CustomSni, result.Endpoint.CustomSni);
        Assert.False(result.Endpoint.HasIpv6);
        Assert.Equal(endpoint.Username, result.Endpoint.Username);
        Assert.Equal(endpoint.Password, result.Endpoint.Password);
        Assert.Equal(endpoint.ClientRandom, result.Endpoint.ClientRandom);
        Assert.Equal(endpoint.ClientRandomAuthKey, result.Endpoint.ClientRandomAuthKey);
        Assert.True(result.Endpoint.SkipVerification);
        Assert.Equal(UpstreamProtocol.Http3, result.Endpoint.UpstreamProtocol);
        Assert.Equal(TlsProfile.Firefox, result.Endpoint.TlsProfile);
        Assert.True(result.Endpoint.AntiDpi);
        Assert.Equal(endpoint.DnsUpstreams, result.Endpoint.DnsUpstreams);
        Assert.Equal(endpoint.SubscriptionUrl, result.Endpoint.SubscriptionUrl);
        Assert.Contains("BEGIN CERTIFICATE", result.Endpoint.Certificate);

        using var original = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(
            certPem.Replace("-----BEGIN CERTIFICATE-----", "").Replace("-----END CERTIFICATE-----", "")
                .Replace("\r", "").Replace("\n", "")));
        var pinned = Saturn.Core.Subscriptions.SubscriptionClient.ParsePinnedCertificates(result.Endpoint.Certificate);
        Assert.Single(pinned);
        Assert.Equal(original.RawData, pinned[0].RawData);
    }

    [Fact]
    public void Decodes_A_Handcrafted_Version_One_Link()
    {
        using var certificate = CreateCertificate();
        var certDer = certificate.Export(X509ContentType.Cert);
        using var payload = new MemoryStream();
        TestUtil.WriteField(payload, 0x00, VarInt(1));
        TestUtil.WriteField(payload, 0x01, Utf8("vpn.example.com"));
        TestUtil.WriteField(payload, 0x02, Utf8("198.51.100.7:443"));
        TestUtil.WriteField(payload, 0x03, Utf8("sni.example.org"));
        TestUtil.WriteField(payload, 0x04, [0]);
        TestUtil.WriteField(payload, 0x05, Utf8("alice"));
        TestUtil.WriteField(payload, 0x06, Utf8("secret"));
        TestUtil.WriteField(payload, 0x07, [1]);
        TestUtil.WriteField(payload, 0x08, certDer);
        TestUtil.WriteField(payload, 0x09, [2]);
        TestUtil.WriteField(payload, 0x0A, [1]);
        TestUtil.WriteField(payload, 0x0B, Utf8("ff00/16"));
        TestUtil.WriteField(payload, 0x0C, Utf8("Hand made"));
        TestUtil.WriteField(payload, 0x0D, StringArray("1.1.1.1", "tls://9.9.9.9"));
        TestUtil.WriteField(payload, 0x10, [5]);

        var link = "saturn://?" + TestUtil.ToBase64Url(payload.ToArray());
        var result = DeepLinkCodec.DecodeResult(link);

        Assert.Equal("Hand made", result.Name);
        Assert.Equal("vpn.example.com", result.Endpoint.Hostname);
        Assert.Equal("198.51.100.7:443", Assert.Single(result.Endpoint.Addresses));
        Assert.Equal("sni.example.org", result.Endpoint.CustomSni);
        Assert.False(result.Endpoint.HasIpv6);
        Assert.Equal("alice", result.Endpoint.Username);
        Assert.Equal("secret", result.Endpoint.Password);
        Assert.True(result.Endpoint.SkipVerification);
        Assert.True(result.Endpoint.AntiDpi);
        Assert.Equal(UpstreamProtocol.Http3, result.Endpoint.UpstreamProtocol);
        Assert.Equal(TlsProfile.OpenSsl, result.Endpoint.TlsProfile);
        Assert.Equal(["1.1.1.1", "tls://9.9.9.9"], result.Endpoint.DnsUpstreams);
        Assert.Contains("BEGIN CERTIFICATE", result.Endpoint.Certificate);
    }

    [Fact]
    public void Encodes_SubscriptionOnly_Link_As_Version_Two()
    {
        var endpoint = new EndpointConfig
        {
            SubscriptionUrl = "https://user:pass@sub.example.com/sub",
            TlsProfile = TlsProfile.Chrome,
        };
        var link = DeepLinkCodec.Encode(endpoint, "Subscription");
        var raw = TestUtil.FromBase64Url(link[(link.IndexOf('?') + 1)..]);
        Assert.Equal(0x00, raw[0]);
        Assert.Equal(0x02, raw[2]);
        var decoded = DeepLinkCodec.DecodeResult(link);
        Assert.Equal(endpoint.SubscriptionUrl, decoded.Endpoint.SubscriptionUrl);
        Assert.False(decoded.Endpoint.HasStaticConnectionParameters);
    }

    [Theory]
    [InlineData("")]
    [InlineData("saturn://?")]
    [InlineData("https://example.com")]
    [InlineData("saturn://?%%%")]
    public void Rejects_Invalid_Links(string value)
    {
        Assert.ThrowsAny<Exception>(() => DeepLinkCodec.Decode(value));
    }

    [Fact]
    public void Rejects_Insecure_Subscription_Url()
    {
        using var payload = new MemoryStream();
        TestUtil.WriteField(payload, 0x00, VarInt(2));
        TestUtil.WriteField(payload, 0x0E, Utf8("http://example.com/sub"));
        var link = "saturn://?" + TestUtil.ToBase64Url(payload.ToArray());
        Assert.Throws<DeepLinkException>(() => DeepLinkCodec.Decode(link));
    }

    [Fact]
    public void Rejects_Newer_Version()
    {
        using var payload = new MemoryStream();
        TestUtil.WriteField(payload, 0x00, VarInt(99));
        TestUtil.WriteField(payload, 0x01, Utf8("vpn.example.com"));
        TestUtil.WriteField(payload, 0x02, Utf8("1.1.1.1:443"));
        TestUtil.WriteField(payload, 0x05, Utf8("u"));
        TestUtil.WriteField(payload, 0x06, Utf8("p"));
        var link = "saturn://?" + TestUtil.ToBase64Url(payload.ToArray());
        Assert.Throws<DeepLinkException>(() => DeepLinkCodec.Decode(link));
    }

    private static byte[] VarInt(ulong value)
    {
        using var ms = new MemoryStream();
        TestUtil.WriteVarInt(ms, value);
        return ms.ToArray();
    }

    private static byte[] Utf8(string value) => Encoding.UTF8.GetBytes(value);

    private static byte[] StringArray(params string[] values)
    {
        using var ms = new MemoryStream();
        foreach (var value in values)
        {
            var bytes = Utf8(value);
            TestUtil.WriteVarInt(ms, (ulong)bytes.Length);
            ms.Write(bytes);
        }
        return ms.ToArray();
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=tt-test", rsa, HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(30));
    }

    [Fact]
    public void DeepLink_With_Only_Subscription_Can_Be_Imported()
    {
        var endpoint = new EndpointConfig { SubscriptionUrl = "https://u:p@example.com/sub" };
        var link = DeepLinkCodec.Encode(endpoint, "Sub");
        var imported = Saturn.Core.Toml.ProfileImporter.Import(link);
        Assert.True(imported.NeedsSubscriptionFetch);
        Assert.Equal("Sub", imported.Profile.Name);
        Assert.Equal(endpoint.SubscriptionUrl, imported.Profile.Endpoint.SubscriptionUrl);
    }
}
