using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Saturn.Core.Models;

namespace Saturn.Core.Subscriptions;

public sealed class SubscriptionException(string message) : Exception(message);

public sealed class SubscriptionDocument
{
    [JsonPropertyName("version")] public int Version { get; set; }
    [JsonPropertyName("hostname")] public string Hostname { get; set; } = "";
    [JsonPropertyName("address")] public string Address { get; set; } = "";
    [JsonPropertyName("username")] public string Username { get; set; } = "";
    [JsonPropertyName("password")] public string Password { get; set; } = "";
    [JsonPropertyName("has_ipv6")] public bool HasIpv6 { get; set; } = true;
    [JsonPropertyName("upstream_protocol")] public string UpstreamProtocol { get; set; } = "http2";
    [JsonPropertyName("anti_dpi")] public bool AntiDpi { get; set; }
    [JsonPropertyName("skip_verification")] public bool SkipVerification { get; set; }
    [JsonPropertyName("certificate")] public string? Certificate { get; set; }
    [JsonPropertyName("custom_sni")] public string? CustomSni { get; set; }
    [JsonPropertyName("client_random_prefix")] public string? ClientRandomPrefix { get; set; }
    [JsonPropertyName("client_random_auth_key")] public string? ClientRandomAuthKey { get; set; }
    [JsonPropertyName("tls_profile")] public string? TlsProfile { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("dns_upstreams")] public List<string>? DnsUpstreams { get; set; }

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
        foreach (var (field, value) in new[]
                 {
                     ("hostname", Hostname), ("address", Address),
                     ("username", Username), ("password", Password),
                 })
        {
            if (string.IsNullOrWhiteSpace(value))
                throw new SubscriptionException($"The subscription is missing the required field \"{field}\"");
        }
        var proto = UpstreamProtocol?.Trim().ToLowerInvariant();
        if (proto is not ("http2" or "http3" or "auto"))
            throw new SubscriptionException($"Unknown protocol \"{UpstreamProtocol}\"");
        if (!string.IsNullOrWhiteSpace(TlsProfile) && !TlsProfiles.TryParseConfig(TlsProfile, out _))
            throw new SubscriptionException($"Unknown TLS profile \"{TlsProfile}\"");
    }

    public EndpointConfig ApplyTo(EndpointConfig existing)
    {
        var endpoint = existing.Clone();
        endpoint.Hostname = Hostname;
        endpoint.Addresses = [Address];
        endpoint.Username = Username;
        endpoint.Password = Password;
        endpoint.HasIpv6 = HasIpv6;
        endpoint.UpstreamProtocol = UpstreamProtocols.Parse(UpstreamProtocol);
        endpoint.AntiDpi = AntiDpi;
        endpoint.SkipVerification = SkipVerification;
        endpoint.Certificate = Certificate ?? "";
        endpoint.CustomSni = CustomSni ?? "";
        endpoint.ClientRandom = ClientRandomPrefix ?? "";
        endpoint.ClientRandomAuthKey = ClientRandomAuthKey ?? "";
        endpoint.TlsProfile = TlsProfiles.ParseConfig(TlsProfile);
        if (endpoint.DnsUpstreams.Count == 0 && DnsUpstreams is { Count: > 0 })
            endpoint.DnsUpstreams = [.. DnsUpstreams];
        endpoint.NormalizeAddresses();
        endpoint.SubscriptionLastFetchedAt = DateTimeOffset.UtcNow.ToString("O");
        return endpoint;
    }
}

public sealed record SubscriptionFetchResult(EndpointConfig Endpoint, string? ServerName);

public sealed class SubscriptionClient
{
    /// <summary>Downloads and validates a subscription document.</summary>
    /// <param name="url">HTTPS URL, optionally containing Basic Auth userinfo.</param>
    /// <param name="current">Current endpoint parameters (used for pinning rules).</param>
    /// <param name="proxy">Optional SOCKS5 proxy for the refresh request.</param>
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
        var sameHost = string.Equals(uri.Host, current.Hostname, StringComparison.OrdinalIgnoreCase);
        List<X509Certificate2>? pinned = null;
        if (sameHost && (current.SkipVerification || !string.IsNullOrWhiteSpace(current.Certificate)))
        {
            pinned = ParsePinnedCertificates(current.Certificate).ToList();
            handler.ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
            {
                if (current.SkipVerification) return true;
                if (certificate == null) return false;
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
                UserAgent = { new ProductInfoHeaderValue("Saturn", "1.2") },
                Accept = { new MediaTypeWithQualityHeaderValue("application/json") },
            },
        };

        try
        {
        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new SubscriptionException("Failed to download the subscription: " + ex.Message);
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                throw new SubscriptionException("The subscription rejected the username or password (HTTP 401)");
            if (response.StatusCode == HttpStatusCode.Forbidden)
                throw new SubscriptionException("The subscription is disabled on the server (HTTP 403)");
            if (!response.IsSuccessStatusCode)
                throw new SubscriptionException($"The subscription server responded with HTTP {(int)response.StatusCode}");

            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var document = SubscriptionDocument.Parse(body);
            var endpoint = document.ApplyTo(current);
            return new SubscriptionFetchResult(endpoint, document.Name);
        }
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
            catch
            {
                // Ignore malformed blocks.
            }
        }
        return result;
    }
}
