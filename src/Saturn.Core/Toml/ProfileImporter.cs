using Tomlyn;
using Tomlyn.Model;
using Saturn.Core.Crypto;
using Saturn.Core.DeepLink;
using Saturn.Core.Models;
using Saturn.Core.Subscriptions;

namespace Saturn.Core.Toml;

public enum ImportKind
{
    DeepLink,
    Toml,
    SubscriptionUrl,
    SubscriptionJson,
}

public sealed class ImportResult
{
    public Profile Profile { get; init; } = new();
    public ConnectionMode? Mode { get; init; }
    public RuleAction? FinalAction { get; init; }
    public List<RoutingRule> Rules { get; init; } = [];
    public List<string> Warnings { get; init; } = [];
    public ImportKind Kind { get; init; }
    public bool NeedsSubscriptionFetch { get; init; }
}

public sealed class ConfigImportException(string message) : Exception(message);

public static class ProfileImporter
{
    public static ImportResult Import(string text, string? nameHint = null)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0) throw new ConfigImportException("Empty import data");

        if (DeepLinkCodec.LooksLikeDeepLink(text))
        {
            var link = DeepLinkCodec.DecodeResult(text);
            var profile = new Profile
            {
                Name = FirstNonEmpty(nameHint, link.Name, link.Endpoint.EffectiveSni, "Imported server"),
                Endpoint = link.Endpoint,
            };
            return new ImportResult
            {
                Profile = profile,
                Kind = ImportKind.DeepLink,
                NeedsSubscriptionFetch = !profile.Endpoint.HasStaticConnectionParameters,
            };
        }

        if (text.StartsWith('{'))
        {
            var document = SubscriptionDocument.Parse(text);
            var endpoint = document.ApplyTo(new EndpointConfig());
            var profile = new Profile
            {
                Name = FirstNonEmpty(nameHint, document.Name, document.Sni, "Subscription"),
                Endpoint = endpoint,
            };
            return new ImportResult { Profile = profile, Kind = ImportKind.SubscriptionJson };
        }

        if (Uri.TryCreate(text, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
        {
            if (uri.Scheme != Uri.UriSchemeHttps)
                throw new ConfigImportException("The subscription URL must use HTTPS");
            var endpoint = new EndpointConfig { SubscriptionUrl = text };
            var profile = new Profile
            {
                Name = FirstNonEmpty(nameHint, "Subscription"),
                Endpoint = endpoint,
            };
            return new ImportResult
            {
                Profile = profile,
                Kind = ImportKind.SubscriptionUrl,
                NeedsSubscriptionFetch = true,
            };
        }

        return ImportToml(text, nameHint);
    }

    private static ImportResult ImportToml(string text, string? nameHint)
    {
        TomlTable model;
        try
        {
            model = Tomlyn.Toml.ToModel(text);
        }
        catch (Exception ex)
        {
            throw new ConfigImportException("Failed to parse TOML: " + ex.Message);
        }

        var warnings = new List<string>();
        TomlTable server = TryTable(model, "server", out var serverTable) ? serverTable! : model;

        var addresses = Arr(server, "addresses");
        var sni = Str(server, "sni") ?? "";
        var pin = Str(server, "pin_sha256") ?? "";
        var deviceKey = Str(server, "device_key") ?? "";
        var enroll = Str(server, "enroll_grant") ?? "";
        var subUrl = Str(server, "subscription_url") ?? "";
        var transportRaw = Str(server, "transport") ?? "auto";
        if (!SaturnTransports.TryParse(transportRaw, out var transport))
        {
            warnings.Add($"Unknown transport \"{transportRaw}\"; defaulted to Auto.");
            transport = SaturnTransport.Auto;
        }

        if (!string.IsNullOrWhiteSpace(pin) && !Ed25519.IsValidHex32(pin))
            throw new ConfigImportException("Invalid pin_sha256 (expected 64 hex characters).");
        if (!string.IsNullOrWhiteSpace(deviceKey) && !Ed25519.IsValidHex32(deviceKey))
            throw new ConfigImportException("Invalid device_key (expected 64 hex characters).");

        var config = new EndpointConfig
        {
            Addresses = addresses,
            Hostname = sni,
            CustomSni = sni,
            PinSha256 = pin.Trim().ToLowerInvariant(),
            DevicePrivateKey = deviceKey.Trim().ToLowerInvariant(),
            EnrollGrant = enroll.Trim(),
            Transport = transport,
            Stealth = Bool(server, "stealth") ?? true,
            Padding = Bool(server, "padding") ?? true,
            SubscriptionUrl = subUrl.Trim(),
        };

        ConnectionMode? mode = null;
        if (TryTable(model, "listener", out var listener) && listener != null)
        {
            if (TryTable(listener, "tun", out var tun) && tun != null)
            {
                if (Bool(tun, "enabled") == true) mode = ConnectionMode.Tun;
                config.DnsUpstreams = Arr(tun, "dns");
            }
            if (mode == null && TryTable(listener, "socks", out var socks) && socks != null && Bool(socks, "enabled") == true)
            {
                mode = ConnectionMode.Proxy;
            }
        }

        if (config.Addresses.Count == 0 && string.IsNullOrWhiteSpace(config.SubscriptionUrl))
            throw new ConfigImportException("The TOML configuration must specify server addresses.");

        config.NormalizeAddresses();
        if (string.IsNullOrWhiteSpace(config.Hostname) && config.Addresses.Count > 0)
            config.Hostname = config.ParsePrimaryAddress().Host;
        config.EnsurePublicKeyDerived();

        var profile = new Profile
        {
            Name = FirstNonEmpty(nameHint, Str(server, "name"), config.EffectiveSni, "Imported server"),
            Endpoint = config,
        };

        return new ImportResult
        {
            Profile = profile,
            Mode = mode,
            Warnings = warnings,
            Kind = ImportKind.Toml,
            NeedsSubscriptionFetch = !config.HasStaticConnectionParameters && !string.IsNullOrWhiteSpace(config.SubscriptionUrl),
        };
    }

    public static string FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim() ?? "";

    private static bool TryTable(TomlTable table, string key, out TomlTable? result)
    {
        if (table.TryGetValue(key, out var value) && value is TomlTable nested)
        {
            result = nested;
            return true;
        }
        result = null;
        return false;
    }

    private static string? Str(TomlTable table, string key) =>
        table.TryGetValue(key, out var value) && value is string s ? s : null;

    private static bool? Bool(TomlTable table, string key) =>
        table.TryGetValue(key, out var value) && value is bool b ? b : null;

    private static List<string> Arr(TomlTable table, string key)
    {
        if (!table.TryGetValue(key, out var value) || value is not TomlArray array) return [];
        return array.OfType<string>().ToList();
    }
}
