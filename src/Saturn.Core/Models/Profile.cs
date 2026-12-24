using System.Text.Json.Serialization;
using Saturn.Core.Crypto;

namespace Saturn.Core.Models;

/// <summary>Native SATURN v1.0 transport mode.</summary>
public enum SaturnTransport
{
    /// <summary>Tries QUIC/H3 first and falls back automatically to TCP/TLS H2 if UDP is blocked.</summary>
    Auto = 0,
    Quic = 1,
    Tcp = 2,
}

public static class SaturnTransports
{
    public static readonly IReadOnlyList<SaturnTransport> All =
        [SaturnTransport.Auto, SaturnTransport.Quic, SaturnTransport.Tcp];

    public static string ToConfigValue(this SaturnTransport t) => t switch
    {
        SaturnTransport.Quic => "quic",
        SaturnTransport.Tcp => "tcp",
        _ => "auto",
    };

    public static string ToDisplayName(this SaturnTransport t) => t switch
    {
        SaturnTransport.Quic => "QUIC (H3)",
        SaturnTransport.Tcp => "TCP / TLS (H2)",
        _ => "Auto (QUIC + TCP fallback)",
    };

    public static SaturnTransport Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "quic" or "h3" or "udp" => SaturnTransport.Quic,
        "tcp" or "tls" or "h2" => SaturnTransport.Tcp,
        _ => SaturnTransport.Auto,
    };

    public static bool TryParse(string? value, out SaturnTransport transport)
    {
        transport = SaturnTransport.Auto;
        if (string.IsNullOrWhiteSpace(value)) return false;
        switch (value.Trim().ToLowerInvariant())
        {
            case "auto": transport = SaturnTransport.Auto; return true;
            case "quic":
            case "h3":
            case "udp":
                transport = SaturnTransport.Quic; return true;
            case "tcp":
            case "tls":
            case "h2":
                transport = SaturnTransport.Tcp; return true;
            default:
                return false;
        }
    }
}

/// <summary>All connection parameters needed to reach a SATURN v1.0 server.</summary>
public sealed class EndpointConfig
{
    public string Hostname { get; set; } = "";
    public List<string> Addresses { get; set; } = [];
    public string CustomSni { get; set; } = "";
    public bool HasIpv6 { get; set; } = true;

    /// <summary>Pinned server TLS leaf certificate SHA-256 fingerprint (64 lowercase hex).</summary>
    public string PinSha256 { get; set; } = "";

    /// <summary>Optional PEM certificate chain for subscription pinning or display.</summary>
    public string Certificate { get; set; } = "";

    /// <summary>Per-device Ed25519 private key (64 hex chars). Never persisted unencrypted.</summary>
    [JsonIgnore]
    public string DevicePrivateKey { get; set; } = "";

    /// <summary>Derived Ed25519 public key (64 hex chars) registered on the server.</summary>
    public string DevicePublicKey { get; set; } = "";

    /// <summary>Optional base64url one-use server-signed EnrollmentGrant.</summary>
    [JsonIgnore]
    public string EnrollGrant { get; set; } = "";

    public SaturnTransport Transport { get; set; } = SaturnTransport.Auto;
    public bool Stealth { get; set; } = true;
    public bool Padding { get; set; } = true;
    public List<string> DnsUpstreams { get; set; } = [];

    [JsonIgnore]
    public string SubscriptionUrl { get; set; } = "";
    public string? SubscriptionLastFetchedAt { get; set; }

    [JsonIgnore]
    public string PrimaryAddress => Addresses.FirstOrDefault() ?? "";

    public bool HasStaticConnectionParameters =>
        Addresses.Count > 0 && Ed25519.IsValidHex32(DevicePrivateKey);

    public string EffectiveSni =>
        !string.IsNullOrWhiteSpace(CustomSni) ? CustomSni.Trim()
        : !string.IsNullOrWhiteSpace(Hostname) ? Hostname.Trim()
        : "localhost";

    public void EnsurePublicKeyDerived()
    {
        if (Ed25519.IsValidHex32(DevicePrivateKey))
        {
            try { DevicePublicKey = Ed25519.DerivePublicKeyHex(DevicePrivateKey); }
            catch { /* leave unchanged */ }
        }
    }

    public EndpointConfig Clone() => new()
    {
        Hostname = Hostname,
        Addresses = [.. Addresses],
        CustomSni = CustomSni,
        HasIpv6 = HasIpv6,
        PinSha256 = PinSha256,
        Certificate = Certificate,
        DevicePrivateKey = DevicePrivateKey,
        DevicePublicKey = DevicePublicKey,
        EnrollGrant = EnrollGrant,
        Transport = Transport,
        Stealth = Stealth,
        Padding = Padding,
        DnsUpstreams = [.. DnsUpstreams],
        SubscriptionUrl = SubscriptionUrl,
        SubscriptionLastFetchedAt = SubscriptionLastFetchedAt,
    };

    public void NormalizeAddresses(int defaultPort = 443)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var raw in Addresses)
        {
            var address = (raw ?? "").Trim();
            if (address.Length == 0) continue;
            address = NormalizeAddress(address, defaultPort);
            if (seen.Add(address)) result.Add(address);
        }
        Addresses = result;
    }

    public static string NormalizeAddress(string address, int defaultPort = 443)
    {
        address = address.Trim();
        if (address.StartsWith('['))
        {
            var close = address.IndexOf(']');
            if (close > 0 && close + 1 < address.Length && address[close + 1] == ':') return address;
            if (close > 0) return address + ":" + defaultPort;
            return address;
        }
        if (address.Count(c => c == ':') > 1) return "[" + address + "]:" + defaultPort;
        if (!address.Contains(':')) return address + ":" + defaultPort;
        return address;
    }

    public (string Host, int Port) ParsePrimaryAddress()
    {
        var address = PrimaryAddress;
        if (string.IsNullOrWhiteSpace(address)) return (EffectiveSni, 443);
        if (address.StartsWith('['))
        {
            var close = address.IndexOf(']');
            if (close <= 1) return (address, 443);
            var host = address[1..close];
            var port = close + 2 <= address.Length && address[close + 1] == ':'
                ? int.TryParse(address[(close + 2)..], out var p) ? p : 443
                : 443;
            return (host, port);
        }
        var idx = address.LastIndexOf(':');
        if (idx > 0 && int.TryParse(address[(idx + 1)..], out var parsedPort)) return (address[..idx], parsedPort);
        return (address, 443);
    }

    public string DisplayHost
    {
        get
        {
            var (host, port) = ParsePrimaryAddress();
            return port == 443 ? host : host + ":" + port;
        }
    }
}

/// <summary>A user server profile.</summary>
public sealed class Profile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "New server";
    public string Group { get; set; } = "";
    public string Notes { get; set; } = "";
    public EndpointConfig Endpoint { get; set; } = new();

    /// <summary>Encrypted at rest; live value is <see cref="DevicePrivateKey"/>.</summary>
    public string DevicePrivateKeyEncrypted { get; set; } = "";

    /// <summary>Encrypted at rest; live value is <see cref="EnrollGrant"/>.</summary>
    public string EnrollGrantEncrypted { get; set; } = "";

    /// <summary>Encrypted at rest because it may contain Basic Auth credentials.</summary>
    public string SubscriptionUrlEncrypted { get; set; } = "";

    [JsonIgnore]
    public string DevicePrivateKey
    {
        get => Endpoint.DevicePrivateKey;
        set
        {
            Endpoint.DevicePrivateKey = value;
            Endpoint.EnsurePublicKeyDerived();
        }
    }

    [JsonIgnore]
    public string EnrollGrant
    {
        get => Endpoint.EnrollGrant;
        set => Endpoint.EnrollGrant = value;
    }

    [JsonIgnore]
    public string SubscriptionUrl
    {
        get => Endpoint.SubscriptionUrl;
        set => Endpoint.SubscriptionUrl = value;
    }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
    public bool HasSubscription => !string.IsNullOrWhiteSpace(SubscriptionUrl);

    public string ProtocolBadge => Endpoint.Transport switch
    {
        SaturnTransport.Quic => "SATURN · QUIC",
        SaturnTransport.Tcp => "SATURN · TCP",
        _ => "SATURN · AUTO",
    };

    public string Subtitle
    {
        get
        {
            var host = Endpoint.DisplayHost;
            return string.IsNullOrWhiteSpace(host) ? "address not specified" : host;
        }
    }

    public Profile Clone() => new()
    {
        Id = Id,
        Name = Name,
        Group = Group,
        Notes = Notes,
        Endpoint = Endpoint.Clone(),
        DevicePrivateKeyEncrypted = DevicePrivateKeyEncrypted,
        EnrollGrantEncrypted = EnrollGrantEncrypted,
        SubscriptionUrlEncrypted = SubscriptionUrlEncrypted,
        CreatedAt = CreatedAt,
        UpdatedAt = UpdatedAt,
    };
}
