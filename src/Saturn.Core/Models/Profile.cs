using System.Text.Json.Serialization;

namespace Saturn.Core.Models;

/// <summary>TLS ClientHello fingerprint used by the Saturn engine.</summary>
public enum TlsProfile
{
    Chrome = 0,
    ChromeCanary = 1,
    Safari = 2,
    Firefox = 3,
    OkHttp = 4,
    OpenSsl = 5,
    BoringSsl = 6,
}

public static class TlsProfiles
{
    public static readonly IReadOnlyList<TlsProfile> All = Enum.GetValues<TlsProfile>();

    public static string ToConfigValue(this TlsProfile profile) => profile switch
    {
        TlsProfile.Chrome => "chrome",
        TlsProfile.ChromeCanary => "chrome_canary",
        TlsProfile.Safari => "safari",
        TlsProfile.Firefox => "firefox",
        TlsProfile.OkHttp => "okhttp",
        TlsProfile.OpenSsl => "openssl",
        TlsProfile.BoringSsl => "boringssl",
        _ => "chrome",
    };

    public static string ToDisplayName(this TlsProfile profile) => profile switch
    {
        TlsProfile.Chrome => "Chrome",
        TlsProfile.ChromeCanary => "Chrome Canary",
        TlsProfile.Safari => "Safari",
        TlsProfile.Firefox => "Firefox",
        TlsProfile.OkHttp => "OkHttp",
        TlsProfile.OpenSsl => "OpenSSL",
        TlsProfile.BoringSsl => "BoringSSL (no masquerading)",
        _ => profile.ToString(),
    };

    public static TlsProfile ParseConfig(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "chrome" => TlsProfile.Chrome,
        "chrome_canary" or "chromecanary" => TlsProfile.ChromeCanary,
        "safari" => TlsProfile.Safari,
        "firefox" => TlsProfile.Firefox,
        "okhttp" => TlsProfile.OkHttp,
        "openssl" => TlsProfile.OpenSsl,
        "boringssl" or "default" => TlsProfile.BoringSsl,
        _ => TlsProfile.Chrome,
    };

    public static bool TryParseConfig(string? value, out TlsProfile profile)
    {
        profile = TlsProfile.Chrome;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var normalized = value.Trim().ToLowerInvariant();
        switch (normalized)
        {
            case "chrome": profile = TlsProfile.Chrome; return true;
            case "chrome_canary":
            case "chromecanary":
                profile = TlsProfile.ChromeCanary; return true;
            case "safari": profile = TlsProfile.Safari; return true;
            case "firefox": profile = TlsProfile.Firefox; return true;
            case "okhttp": profile = TlsProfile.OkHttp; return true;
            case "openssl": profile = TlsProfile.OpenSsl; return true;
            case "boringssl":
            case "default":
                profile = TlsProfile.BoringSsl; return true;
            default: return false;
        }
    }

    public static TlsProfile FromDeepLinkNumber(int value) => value switch
    {
        0 => TlsProfile.Chrome,
        1 => TlsProfile.ChromeCanary,
        2 => TlsProfile.Safari,
        3 => TlsProfile.Firefox,
        4 => TlsProfile.OkHttp,
        5 => TlsProfile.OpenSsl,
        6 => TlsProfile.BoringSsl,
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown TLS profile id"),
    };
}

public enum UpstreamProtocol
{
    Http2 = 0,
    Http3 = 1,
}

public static class UpstreamProtocols
{
    public static string ToConfigValue(this UpstreamProtocol protocol) =>
        protocol == UpstreamProtocol.Http3 ? "http3" : "http2";

    public static string ToDisplayName(this UpstreamProtocol protocol) =>
        protocol == UpstreamProtocol.Http3 ? "HTTP/3 (QUIC)" : "HTTP/2 (TLS)";

    public static UpstreamProtocol Parse(string? value) =>
        string.Equals(value?.Trim(), "http3", StringComparison.OrdinalIgnoreCase)
            ? UpstreamProtocol.Http3
            : UpstreamProtocol.Http2;
}

/// <summary>All connection parameters needed to reach a Saturn endpoint.</summary>
public sealed class EndpointConfig
{
    public string Hostname { get; set; } = "";
    public List<string> Addresses { get; set; } = [];
    public string CustomSni { get; set; } = "";
    public bool HasIpv6 { get; set; } = true;
    public string Username { get; set; } = "";

    [JsonIgnore]
    public string Password { get; set; } = "";

    public string ClientRandom { get; set; } = "";
    public string ClientRandomAuthKey { get; set; } = "";
    public bool SkipVerification { get; set; }
    public string Certificate { get; set; } = "";
    public UpstreamProtocol UpstreamProtocol { get; set; } = UpstreamProtocol.Http2;
    public TlsProfile TlsProfile { get; set; } = TlsProfile.Chrome;
    public bool AntiDpi { get; set; }
    public List<string> DnsUpstreams { get; set; } = [];

    [JsonIgnore]
    public string SubscriptionUrl { get; set; } = "";
    public string? SubscriptionLastFetchedAt { get; set; }

    [JsonIgnore]
    public string PrimaryAddress => Addresses.FirstOrDefault() ?? "";

    public bool HasStaticConnectionParameters =>
        !string.IsNullOrWhiteSpace(Hostname) &&
        !string.IsNullOrWhiteSpace(Username) &&
        !string.IsNullOrWhiteSpace(Password) &&
        Addresses.Count > 0;

    public EndpointConfig Clone() => new()
    {
        Hostname = Hostname,
        Addresses = [.. Addresses],
        CustomSni = CustomSni,
        HasIpv6 = HasIpv6,
        Username = Username,
        Password = Password,
        ClientRandom = ClientRandom,
        ClientRandomAuthKey = ClientRandomAuthKey,
        SkipVerification = SkipVerification,
        Certificate = Certificate,
        UpstreamProtocol = UpstreamProtocol,
        TlsProfile = TlsProfile,
        AntiDpi = AntiDpi,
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
        // Bare IPv6 (more than one colon) needs brackets.
        if (address.Count(c => c == ':') > 1) return "[" + address + "]:" + defaultPort;
        if (!address.Contains(':')) return address + ":" + defaultPort;
        return address;
    }

    public (string Host, int Port) ParsePrimaryAddress()
    {
        var address = PrimaryAddress;
        if (string.IsNullOrWhiteSpace(address)) return (Hostname, 443);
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

    public string EffectiveSni => string.IsNullOrWhiteSpace(CustomSni) ? Hostname : CustomSni;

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

    /// <summary>Encrypted at rest; the live value is <see cref="Password"/>.</summary>
    public string PasswordEncrypted { get; set; } = "";

    /// <summary>Encrypted at rest because it may contain Basic Auth credentials.</summary>
    public string SubscriptionUrlEncrypted { get; set; } = "";

    [JsonIgnore]
    public string Password
    {
        get => Endpoint.Password;
        set => Endpoint.Password = value;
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

    public string ProtocolBadge => Endpoint.UpstreamProtocol == UpstreamProtocol.Http3 ? "HTTP/3" : "HTTP/2";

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
        PasswordEncrypted = PasswordEncrypted,
        SubscriptionUrlEncrypted = SubscriptionUrlEncrypted,
        CreatedAt = CreatedAt,
        UpdatedAt = UpdatedAt,
    };
}
