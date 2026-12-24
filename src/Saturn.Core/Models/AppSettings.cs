using System.Text.Json.Serialization;

namespace Saturn.Core.Models;

public enum AppTheme
{
    Dark = 0,
    Light = 1,
    System = 2,
}

public enum ConnectionMode
{
    /// <summary>Saturn native engine runs a TUN device and routes the whole system.</summary>
    Tun = 0,

    /// <summary>Saturn native engine exposes SOCKS5; our rule router and the system proxy sit in front.</summary>
    Proxy = 1,
}

public sealed class AppSettings
{
    public AppTheme Theme { get; set; } = AppTheme.Dark;
    public string Language { get; set; } = "en";

    public ConnectionMode Mode { get; set; } = ConnectionMode.Proxy;
    public bool EnableSystemProxy { get; set; } = true;
    public int ProxyPort { get; set; } = 10808;
    public int EngineSocksPort { get; set; } = 10809;

    public bool AutoConnect { get; set; }
    public Guid? AutoConnectProfileId { get; set; }
    public Guid? LastProfileId { get; set; }
    public bool AutoReconnect { get; set; } = true;
    public bool StartWithWindows { get; set; }
    public bool StartMinimized { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    public bool ShowNotifications { get; set; } = true;

    public bool KillSwitch { get; set; }
    public SaturnTransport DefaultTransport { get; set; } = SaturnTransport.Auto;
    public bool StealthMode { get; set; } = true;
    public bool DetectExternalIp { get; set; } = true;
    public bool AutoRefreshSubscriptions { get; set; } = true;
    public int SubscriptionRefreshHours { get; set; } = 24;

    public int TunMtu { get; set; } = 1350;
    public bool TunAllowIpv6 { get; set; } = true;
    public bool TunChangeSystemDns { get; set; } = true;
    public string TunDeviceName { get; set; } = "Saturn";
    public string TunIncludedRoutes { get; set; } = "0.0.0.0/0, 2000::/3";
    public string TunExcludedRoutes { get; set; } =
        "0.0.0.0/8, 10.0.0.0/8, 169.254.0.0/16, 172.16.0.0/12, 192.168.0.0/16, 224.0.0.0/3";

    public string LogLevel { get; set; } = "info";
    public string EnginePath { get; set; } = "";

    public double WindowWidth { get; set; } = 430;
    public double WindowHeight { get; set; } = 780;

    public bool AllowLanConnections { get; set; }
    public string RouterUsername { get; set; } = "";
    public string RouterPasswordEncrypted { get; set; } = "";
    public bool RegisterSaturnProtocol { get; set; } = true;

    [JsonIgnore]
    public string RouterPassword { get; set; } = "";

    public AppSettings Clone() => (AppSettings)MemberwiseClone();
}
