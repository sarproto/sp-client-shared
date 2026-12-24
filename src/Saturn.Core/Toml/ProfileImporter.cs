using Tomlyn;
using Tomlyn.Model;
using Saturn.Core.DeepLink;
using Saturn.Core.Models;
using Saturn.Core.Routing;
using Saturn.Core.Subscriptions;
using Saturn.Core.Utils;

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
                Name = FirstNonEmpty(nameHint, link.Name, link.Endpoint.Hostname, "Imported server"),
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
                Name = FirstNonEmpty(nameHint, document.Name, document.Hostname, "Subscription"),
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
        TomlTable endpoint;
        var hasEndpointTable = TryTable(model, "endpoint", out var endpointTable);
        if (hasEndpointTable)
        {
            endpoint = endpointTable!;
        }
        else if (model.ContainsKey("hostname") || model.ContainsKey("addresses"))
        {
            endpoint = model;
        }
        else
        {
            throw new ConfigImportException("The file has no [endpoint] section or connection parameters");
        }

        var config = new EndpointConfig
        {
            Hostname = Str(endpoint, "hostname") ?? "",
            Addresses = Arr(endpoint, "addresses"),
            CustomSni = Str(endpoint, "custom_sni") ?? "",
            HasIpv6 = Bool(endpoint, "has_ipv6") ?? true,
            Username = Str(endpoint, "username") ?? "",
            Password = Str(endpoint, "password") ?? "",
            ClientRandom = Str(endpoint, "client_random") ?? "",
            ClientRandomAuthKey = Str(endpoint, "client_random_auth_key") ?? "",
            SkipVerification = Bool(endpoint, "skip_verification") ?? false,
            Certificate = Str(endpoint, "certificate") ?? "",
            AntiDpi = Bool(endpoint, "anti_dpi") ?? false,
            DnsUpstreams = Arr(endpoint, "dns_upstreams"),
            SubscriptionUrl = Str(endpoint, "subscription_url") ?? "",
        };

        var protocolValue = Str(endpoint, "upstream_protocol") ?? "http2";
        if (string.Equals(protocolValue, "auto", StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add("Protocol auto was imported as HTTP/2.");
            config.UpstreamProtocol = UpstreamProtocol.Http2;
        }
        else
        {
            config.UpstreamProtocol = UpstreamProtocols.Parse(protocolValue);
        }

        var tls = Str(endpoint, "tls_profile");
        if (tls != null && !TlsProfiles.TryParseConfig(tls, out var tlsProfile))
            warnings.Add($"Unknown TLS profile \"{tls}\" was replaced with Chrome.");
        else
            config.TlsProfile = TlsProfiles.ParseConfig(tls);

        if (TryTable(endpoint, "subscription", out var subscription))
        {
            config.SubscriptionUrl = Str(subscription!, "url") ?? config.SubscriptionUrl;
            config.SubscriptionLastFetchedAt = Str(subscription!, "last_fetched_at");
        }

        if (config.DnsUpstreams.Count == 0) config.DnsUpstreams = Arr(model, "dns_upstreams");

        var tlsHostname = config.Hostname;
        if (tlsHostname.Contains('|'))
        {
            // Endpoint exports sometimes use "sni|remote_id".
            var parts = tlsHostname.Split('|', 2);
            config.CustomSni = parts[0];
            config.Hostname = parts[1];
        }

        if (string.IsNullOrWhiteSpace(config.Hostname) && string.IsNullOrWhiteSpace(config.SubscriptionUrl))
            throw new ConfigImportException("The configuration does not specify a hostname");
        if (config.Addresses.Count == 0 && string.IsNullOrWhiteSpace(config.SubscriptionUrl))
            throw new ConfigImportException("The configuration does not specify a server address");
        if ((string.IsNullOrWhiteSpace(config.Username) || string.IsNullOrWhiteSpace(config.Password)) &&
            string.IsNullOrWhiteSpace(config.SubscriptionUrl))
            throw new ConfigImportException("The configuration has no username or password");

        config.NormalizeAddresses();

        ConnectionMode? mode = null;
        if (model.ContainsKey("listener"))
        {
            if (TryTable(model, "listener", out var listener) && listener != null)
            {
                if (listener.ContainsKey("tun")) mode = ConnectionMode.Tun;
                else if (listener.ContainsKey("socks")) mode = ConnectionMode.Proxy;
            }
        }

        var rules = new List<RoutingRule>();
        var isSelective = string.Equals(Str(model, "vpn_mode"), "selective", StringComparison.OrdinalIgnoreCase);
        var exclusionAction = isSelective ? RuleAction.Proxy : RuleAction.Direct;
        RuleAction? finalAction = model.ContainsKey("vpn_mode")
            ? (isSelective ? RuleAction.Direct : RuleAction.Proxy)
            : null;
        foreach (var exclusion in Arr(model, "exclusions"))
        {
            var rule = ExclusionToRule(exclusion, exclusionAction);
            if (rule != null) rules.Add(rule);
        }

        if (model.ContainsKey("vpn_mode") && mode == ConnectionMode.Proxy)
            warnings.Add("The vpn_mode/exclusions settings were saved as routing rules.");

        var displayName = Str(endpoint, "name");
        var profile = new Profile
        {
            Name = FirstNonEmpty(nameHint, displayName, config.Hostname, "Imported server"),
            Endpoint = config,
        };

        return new ImportResult
        {
            Profile = profile,
            Mode = mode,
            FinalAction = finalAction,
            Rules = rules,
            Warnings = warnings,
            Kind = ImportKind.Toml,
            NeedsSubscriptionFetch = !config.HasStaticConnectionParameters && !string.IsNullOrWhiteSpace(config.SubscriptionUrl),
        };
    }

    private static RoutingRule? ExclusionToRule(string exclusion, RuleAction action)
    {
        exclusion = exclusion.Trim();
        if (exclusion.Length == 0) return null;
        if (exclusion.StartsWith("*:", StringComparison.Ordinal))
            return new RoutingRule { Target = RuleTargetType.Port, Value = exclusion[2..], Action = action, Name = "Exclusion: " + exclusion };
        if (System.Net.IPAddress.TryParse(exclusion.Split('/')[0], out _))
            return new RoutingRule { Target = RuleTargetType.IpCidr, Value = exclusion, Action = action, Name = "Exclusion: " + exclusion };
        return new RoutingRule { Target = RuleTargetType.DomainSuffix, Value = exclusion, Action = action, Name = "Exclusion: " + exclusion };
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
