using Saturn.Core.Crypto;
using Saturn.Core.Models;

namespace Saturn.Core.DeepLink;

public sealed class DeepLinkException(string message) : Exception(message);

public sealed record DeepLinkResult(EndpointConfig Endpoint, string? Name);

/// <summary>
/// Canonical <c>saturn://v1?...#&lt;name&gt;</c> URI codec matching <c>saturn-core/src/uri.rs</c>.
/// Accepts <c>saturn://</c> only.
/// </summary>
public static class DeepLinkCodec
{
    public const string SchemeV1 = "saturn://v1?";
    public const string SchemeShort = "saturn://?";

    public static bool LooksLikeDeepLink(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var t = text.TrimStart();
        return t.StartsWith(SchemeV1, StringComparison.OrdinalIgnoreCase)
               || t.StartsWith(SchemeShort, StringComparison.OrdinalIgnoreCase);
    }

    public static EndpointConfig Decode(string uri) => DecodeResult(uri).Endpoint;

    public static DeepLinkResult DecodeResult(string uri)
    {
        if (string.IsNullOrWhiteSpace(uri)) throw new DeepLinkException("Empty link");
        var trimmed = uri.Trim();
        string afterScheme;
        if (trimmed.StartsWith(SchemeV1, StringComparison.OrdinalIgnoreCase))
            afterScheme = trimmed[SchemeV1.Length..];
        else if (trimmed.StartsWith(SchemeShort, StringComparison.OrdinalIgnoreCase))
            afterScheme = trimmed[SchemeShort.Length..];
        else
            throw new DeepLinkException("The link must start with saturn://v1? or saturn://?");

        var hashIdx = afterScheme.IndexOf('#');
        var query = hashIdx >= 0 ? afterScheme[..hashIdx] : afterScheme;
        var displayName = hashIdx >= 0 ? Uri.UnescapeDataString(afterScheme[(hashIdx + 1)..]) : null;
        if (string.IsNullOrWhiteSpace(displayName)) displayName = null;

        var endpoint = new EndpointConfig();
        string? queryName = null;

        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            var key = (eq >= 0 ? pair[..eq] : pair).ToLowerInvariant();
            var rawVal = eq >= 0 ? pair[(eq + 1)..] : "";
            var val = Uri.UnescapeDataString(rawVal.Replace('+', ' '));

            switch (key)
            {
                case "addr":
                case "address":
                case "server":
                    foreach (var item in val.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        endpoint.Addresses.Add(item);
                    break;
                case "sni":
                    endpoint.CustomSni = val.Trim();
                    endpoint.Hostname = val.Trim();
                    break;
                case "pin":
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        if (!Ed25519.IsValidHex32(val))
                            throw new DeepLinkException("Invalid SHA-256 certificate pin (expected 64 hex chars).");
                        endpoint.PinSha256 = val.Trim().ToLowerInvariant();
                    }
                    break;
                case "key":
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        if (!Ed25519.IsValidHex32(val))
                            throw new DeepLinkException("Invalid Ed25519 device key (expected 64 hex chars).");
                        endpoint.DevicePrivateKey = val.Trim().ToLowerInvariant();
                    }
                    break;
                case "enroll":
                    endpoint.EnrollGrant = val.Trim();
                    break;
                case "transport":
                    if (!SaturnTransports.TryParse(val, out var tr))
                        throw new DeepLinkException($"Unsupported transport '{val}' (expected auto, quic, or tcp).");
                    endpoint.Transport = tr;
                    break;
                case "stealth":
                    endpoint.Stealth = ParseBool(val, "stealth");
                    break;
                case "pad":
                case "padding":
                    endpoint.Padding = ParseBool(val, "pad");
                    break;
                case "dns":
                    foreach (var d in val.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        endpoint.DnsUpstreams.Add(d);
                    break;
                case "sub":
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        if (!val.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                            throw new DeepLinkException("The subscription URL must start with https://");
                        endpoint.SubscriptionUrl = val.Trim();
                    }
                    break;
                case "name":
                    if (!string.IsNullOrWhiteSpace(val))
                        queryName = val.Trim();
                    break;
            }
        }

        displayName ??= queryName;
        if (endpoint.Addresses.Count == 0 && string.IsNullOrWhiteSpace(endpoint.SubscriptionUrl))
            throw new DeepLinkException("The link is missing required 'addr' or 'sub' parameter.");

        endpoint.NormalizeAddresses();
        if (string.IsNullOrWhiteSpace(endpoint.Hostname) && endpoint.Addresses.Count > 0)
            endpoint.Hostname = endpoint.ParsePrimaryAddress().Host;
        endpoint.EnsurePublicKeyDerived();
        return new DeepLinkResult(endpoint, displayName);
    }

    public static string Encode(EndpointConfig endpoint, string? displayName = null)
    {
        if (endpoint.Addresses.Count == 0 && string.IsNullOrWhiteSpace(endpoint.SubscriptionUrl))
            throw new DeepLinkException("Cannot encode a link without an address or subscription URL.");

        var parts = new List<string>();
        if (endpoint.Addresses.Count > 0)
            parts.Add("addr=" + Uri.EscapeDataString(string.Join(",", endpoint.Addresses)));
        var sni = endpoint.EffectiveSni;
        if (!string.IsNullOrWhiteSpace(sni))
            parts.Add("sni=" + Uri.EscapeDataString(sni));
        if (!string.IsNullOrWhiteSpace(endpoint.PinSha256))
        {
            if (!Ed25519.IsValidHex32(endpoint.PinSha256))
                throw new DeepLinkException("Invalid SHA-256 certificate pin.");
            parts.Add("pin=" + endpoint.PinSha256.Trim().ToLowerInvariant());
        }
        if (!string.IsNullOrWhiteSpace(endpoint.DevicePrivateKey))
        {
            if (!Ed25519.IsValidHex32(endpoint.DevicePrivateKey))
                throw new DeepLinkException("Invalid Ed25519 device key.");
            parts.Add("key=" + endpoint.DevicePrivateKey.Trim().ToLowerInvariant());
        }
        if (!string.IsNullOrWhiteSpace(endpoint.EnrollGrant))
            parts.Add("enroll=" + Uri.EscapeDataString(endpoint.EnrollGrant.Trim()));

        parts.Add("transport=" + endpoint.Transport.ToConfigValue());
        parts.Add("stealth=" + (endpoint.Stealth ? "1" : "0"));
        parts.Add("pad=" + (endpoint.Padding ? "1" : "0"));

        if (endpoint.DnsUpstreams.Count > 0)
            parts.Add("dns=" + Uri.EscapeDataString(string.Join(",", endpoint.DnsUpstreams)));
        if (!string.IsNullOrWhiteSpace(endpoint.SubscriptionUrl))
            parts.Add("sub=" + Uri.EscapeDataString(endpoint.SubscriptionUrl.Trim()));

        var uri = SchemeV1 + string.Join("&", parts);
        if (!string.IsNullOrWhiteSpace(displayName))
            uri += "#" + Uri.EscapeDataString(displayName.Trim());
        return uri;
    }

    private static bool ParseBool(string value, string name) => value.Trim().ToLowerInvariant() switch
    {
        "1" or "true" or "yes" or "on" => true,
        "0" or "false" or "no" or "off" => false,
        _ => throw new DeepLinkException($"Invalid boolean value '{value}' for '{name}'."),
    };
}
