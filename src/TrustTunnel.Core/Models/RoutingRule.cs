using System.Text.Json.Serialization;

namespace TrustTunnel.Core.Models;

public enum RuleTargetType
{
    DomainSuffix = 0,
    DomainKeyword = 1,
    DomainRegex = 2,
    IpCidr = 3,
    Port = 4,
    ProcessName = 5,
}

public enum RuleAction
{
    Proxy = 0,
    Direct = 1,
    Block = 2,
}

public enum RuleProtocol
{
    Any = 0,
    Tcp = 1,
    Udp = 2,
}

public sealed class RoutingRule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public bool Enabled { get; set; } = true;
    public string Name { get; set; } = "";
    public RuleTargetType Target { get; set; } = RuleTargetType.DomainSuffix;
    public string Value { get; set; } = "";
    public RuleAction Action { get; set; } = RuleAction.Proxy;
    public RuleProtocol Protocol { get; set; } = RuleProtocol.Any;
    public string Notes { get; set; } = "";
    public bool IsPreset { get; set; }

    [JsonIgnore]
    public string TargetDisplay => Target switch
    {
        RuleTargetType.DomainSuffix => "Домен",
        RuleTargetType.DomainKeyword => "Ключевое слово",
        RuleTargetType.DomainRegex => "Regex",
        RuleTargetType.IpCidr => "IP / CIDR",
        RuleTargetType.Port => "Порт",
        RuleTargetType.ProcessName => "Процесс",
        _ => Target.ToString(),
    };

    [JsonIgnore]
    public string ActionDisplay => Action switch
    {
        RuleAction.Proxy => "VPN",
        RuleAction.Direct => "Напрямую",
        RuleAction.Block => "Блок",
        _ => Action.ToString(),
    };

    [JsonIgnore]
    public string ProtocolDisplay => Protocol switch
    {
        RuleProtocol.Tcp => "TCP",
        RuleProtocol.Udp => "UDP",
        _ => "TCP+UDP",
    };

    [JsonIgnore]
    public string ValuePreview
    {
        get
        {
            var normalized = Value.Replace("\r", "").Replace("\n", ", ");
            return normalized.Length <= 80 ? normalized : normalized[..77] + "...";
        }
    }

    public RoutingRule Clone() => (RoutingRule)MemberwiseClone();
}

public sealed class RoutingSettings
{
    public RuleAction FinalAction { get; set; } = RuleAction.Proxy;
    public bool BypassPrivateNetworks { get; set; } = true;
    public bool EnableUdp { get; set; } = true;

    public RoutingSettings Clone() => (RoutingSettings)MemberwiseClone();
}

public sealed class RoutingRuleSet
{
    public List<RoutingRule> Rules { get; set; } = [];
    public RoutingSettings Settings { get; set; } = new();
}
