using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Saturn.Core.Crypto;
using Saturn.Core.Models;

namespace Saturn.Core.Subscriptions;

public sealed class SubscriptionException(string message) : Exception(message);

/// <summary>Native SATURN v1.0 subscription JSON document.</summary>
public sealed class SubscriptionDocument
{
    [JsonPropertyName("version")] public int Version { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("addresses")] public List<string>? Addresses { get; set; }
    [JsonPropertyName("address")] public string? Address { get; set; }
    [JsonPropertyName("sni")] public string Sni { get; set; } = "";
    [JsonPropertyName("pin_sha256")] public string? PinSha256 { get; set; }
    [JsonPropertyName("device_key")] public string? DeviceKey { get; set; }
    [JsonPropertyName("enroll_grant")] public string? EnrollGrant { get; set; }
    [JsonPropertyName("transport")] public string Transport { get; set; } = "auto";
    [JsonPropertyName("stealth")] public bool Stealth { get; set; } = true;
    [JsonPropertyName("padding")] public bool Padding { get; set; } = true;
    [JsonPropertyName("has_ipv6")] public bool HasIpv6 { get; set; } = true;
    [JsonPropertyName("dns")] public List<string>? Dns { get; set; }
    [JsonPropertyName("certificate")] public string? Certificate { get; set; }

    public static SubscriptionDocument Parse(string json)
    {
        SubscriptionDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<SubscriptionDocument>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
            });
        }
        catch (JsonException ex)
        {
            throw new SubscriptionException("The subscription returned invalid JSON: " + ex.Message);
        }
        if (document == null) throw new SubscriptionException("Empty subscription response");
        document.Validate();
        return document;
    }

    private void Validate()
    {
        if (Version < 1)
            throw new SubscriptionException("The subscription is missing the required field \"version\"");
        if (Version > 1)
            throw new SubscriptionException($"Subscription version {Version} is not supported. Please update the application.");

        var addrs = EffectiveAddresses();
        if (addrs.Count == 0)
            throw new SubscriptionException("The subscription is missing server addresses");
        if (!string.IsNullOrWhiteSpace(PinSha256) && !Ed25519.IsValidHex32(PinSha256))
            throw new SubscriptionException("Invalid \"pin_sha256\" fingerprint (expected 64 hex chars)");
        if (!string.IsNullOrWhiteSpace(DeviceKey) && !Ed25519.IsValidHex32(DeviceKey))
            throw new SubscriptionException("Invalid \"device_key\" (expected 64 hex chars)");
        if (!SaturnTransports.TryParse(Transport, out _))
            throw new SubscriptionException($"Unknown transport \"{Transport}\"");
    }

    private List<string> EffectiveAddresses()
    {
        var list = new List<string>();
        if (Addresses is { Count: > 0 }) list.AddRange(Addresses.Where(a => !string.IsNullOrWhiteSpace(a)));
        if (!string.IsNullOrWhiteSpace(Address)) list.Add(Address.Trim());
        return list;
    }

    public EndpointConfig ApplyTo(EndpointConfig existing)
    {
        var endpoint = existing.Clone();
        endpoint.Addresses = EffectiveAddresses();
        if (!string.IsNullOrWhiteSpace(Sni))
        {
            endpoint.Hostname = Sni.Trim();
            endpoint.CustomSni = Sni.Trim();
        }
        endpoint.PinSha256 = (PinSha256 ?? "").Trim().ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(DeviceKey))
            endpoint.DevicePrivateKey = DeviceKey.Trim().ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(EnrollGrant))
            endpoint.EnrollGrant = EnrollGrant.Trim();
        endpoint.Transport = SaturnTransports.Parse(Transport);
        endpoint.Stealth = Stealth;
        endpoint.Padding = Padding;
        endpoint.HasIpv6 = HasIpv6;
        endpoint.Certificate = Certificate ?? "";
        if (Dns is { Count: > 0 }) endpoint.DnsUpstreams = [.. Dns];
        endpoint.NormalizeAddresses();
        endpoint.EnsurePublicKeyDerived();
        endpoint.SubscriptionLastFetchedAt = DateTimeOffset.UtcNow.ToString("O");
        return endpoint;
    }
}

public sealed record SubscriptionFetchResult(EndpointConfig Endpoint, string? ServerName);

public sealed class SubscriptionClient
{
    public static async Task<SubscriptionFetchResult> FetchAsync(string url, EndpointConfig current,
        string? proxy = null, CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            throw new SubscriptionException("Invalid subscription URL");
        if (uri.Scheme != Uri.UriSchemeHttps)
            throw new SubscriptionException("The subscription must use HTTPS");

        var requestUri = uri;
        string? userInfo = null;
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            userInfo = Uri.UnescapeDataString(uri.UserInfo);
            var builder = new UriBuilder(uri) { UserName = "", Password = "" };
            requestUri = builder.Uri;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
        if (userInfo != null)
        {
            var token = Convert.ToBase64String(Encoding.UTF8.GetBytes(userInfo));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
        }

        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = false,
        };
        var sameHost = string.Equals(uri.Host, current.EffectiveSni, StringComparison.OrdinalIgnoreCase);
        List<X509Certificate2>? pinned = null;
        if (sameHost && (!string.IsNullOrWhiteSpace(current.PinSha256) || !string.IsNullOrWhiteSpace(current.Certificate)))
        {
            pinned = ParsePinnedCertificates(current.Certificate).ToList();
            handler.ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
            {
                if (certificate == null) return false;
                if (!string.IsNullOrWhiteSpace(current.PinSha256))
                {
                    var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(certificate.RawData));
                    return string.Equals(hash, current.PinSha256.Trim().ToLowerInvariant(), StringComparison.Ordinal);
                }
                return pinned.Any(p => p.RawData.AsSpan().SequenceEqual(certificate.RawData));
            };
        }
        if (!string.IsNullOrWhiteSpace(proxy))
        {
            handler.Proxy = new WebProxy(new Uri(proxy));
            handler.UseProxy = true;
        }

        using var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(30),
            DefaultRequestHeaders =
            {
                UserAgent = { new ProductInfoHeaderValue("Saturn", "1.0") },
                Accept = { new MediaTypeWithQualityHeaderValue("application/json") },
            },
        };

        try
        {
            using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                throw new SubscriptionException("The subscription rejected the credentials (HTTP 401)");
            if (response.StatusCode == HttpStatusCode.Forbidden)
                throw new SubscriptionException("The subscription is disabled on the server (HTTP 403)");
            if (!response.IsSuccessStatusCode)
                throw new SubscriptionException($"The subscription server responded with HTTP {(int)response.StatusCode}");

            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var document = SubscriptionDocument.Parse(body);
            var endpoint = document.ApplyTo(current);
            return new SubscriptionFetchResult(endpoint, document.Name);
        }
        catch (SubscriptionException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new SubscriptionException("Failed to download the subscription: " + ex.Message);
        }
        finally
        {
            if (pinned != null)
            {
                foreach (var cert in pinned) cert.Dispose();
            }
        }
    }

    public static IReadOnlyList<X509Certificate2> ParsePinnedCertificates(string pem)
    {
        var result = new List<X509Certificate2>();
        if (string.IsNullOrWhiteSpace(pem)) return result;
        var matches = System.Text.RegularExpressions.Regex.Matches(pem,
            "-----BEGIN CERTIFICATE-----(.*?)-----END CERTIFICATE-----",
            System.Text.RegularExpressions.RegexOptions.Singleline);
        foreach (System.Text.RegularExpressions.Match match in matches)
        {
            try
            {
                var data = Convert.FromBase64String(match.Groups[1].Value.Trim());
                result.Add(X509CertificateLoader.LoadCertificate(data));
            }
            catch { /* skip malformed */ }
        }
        return result;
    }
}
