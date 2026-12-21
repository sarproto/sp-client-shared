using System.Net;
using System.Text.RegularExpressions;
using TrustTunnel.Core.Models;
using TrustTunnel.Core.Routing;

namespace TrustTunnel.Presentation.ViewModels;

public sealed class RuleEditorViewModel : ObservableObject
{
    private readonly RoutingRule _rule;
    private string _name;
    private int _targetIndex;
    private int _protocolIndex;
    private int _actionIndex;
    private string _value;
    private string _notes;
    private bool _enabled;
    private string _error = "";

    public RuleEditorViewModel(RoutingRule? existing)
    {
        _rule = existing?.Clone() ?? new RoutingRule();
        _name = _rule.Name;
        _targetIndex = (int)_rule.Target;
        _protocolIndex = _rule.Protocol switch
        {
            RuleProtocol.Tcp => 1,
            RuleProtocol.Udp => 2,
            _ => 0,
        };
        _actionIndex = (int)_rule.Action;
        _value = _rule.Value;
        _notes = _rule.Notes;
        _enabled = _rule.Enabled;
        TargetOptions = ["Домен и поддомены", "Ключевое слово в домене", "Regex по домену", "IP-адрес или CIDR", "Порт или диапазон", "Имя процесса"];
        ProtocolOptions = ["TCP и UDP", "Только TCP", "Только UDP"];
        ActionOptions = ["Через VPN", "Напрямую", "Заблокировать"];
        IsNew = existing == null;
    }

    public bool IsNew { get; }
    public string Title => IsNew ? "Новое правило" : "Правило маршрутизации";
    public IReadOnlyList<string> TargetOptions { get; }
    public IReadOnlyList<string> ProtocolOptions { get; }
    public IReadOnlyList<string> ActionOptions { get; }

    public string Name
    {
        get => _name;
        set => Set(ref _name, value);
    }

    public int TargetIndex
    {
        get => _targetIndex;
        set
        {
            if (Set(ref _targetIndex, value))
            {
                Raise(nameof(ValueHint));
                Raise(nameof(ValueExample));
            }
        }
    }

    public int ProtocolIndex
    {
        get => _protocolIndex;
        set => Set(ref _protocolIndex, value);
    }

    public int ActionIndex
    {
        get => _actionIndex;
        set => Set(ref _actionIndex, value);
    }

    public string Value
    {
        get => _value;
        set => Set(ref _value, value);
    }

    public string Notes
    {
        get => _notes;
        set => Set(ref _notes, value);
    }

    public bool Enabled
    {
        get => _enabled;
        set => Set(ref _enabled, value);
    }

    public string Error
    {
        get => _error;
        private set
        {
            if (Set(ref _error, value)) OnPropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(Error);

    public string ValueHint => (RuleTargetType)_targetIndex switch
    {
        RuleTargetType.DomainSuffix => "Домены через запятую или каждый с новой строки. Совпадает с доменом и всеми поддоменами.",
        RuleTargetType.DomainKeyword => "Подстрока в имени домена, например «google» или «ads».",
        RuleTargetType.DomainRegex => "Регулярное выражение .NET, применяется к имени домена.",
        RuleTargetType.IpCidr => "IP или CIDR. Поддерживаются 192.168.0.0/16 и geoip:ru, geoip:cn, geoip:private.",
        RuleTargetType.Port => "Порты через запятую: 443, 8000-8100, *:53.",
        _ => "Имена процессов без .exe, можно маску: chrome, telegram, qbit*.",
    };

    public string ValueExample => (RuleTargetType)_targetIndex switch
    {
        RuleTargetType.DomainSuffix => "example.com, *.example.net",
        RuleTargetType.DomainKeyword => "tiktok",
        RuleTargetType.DomainRegex => "^ads\\..*\\.com$",
        RuleTargetType.IpCidr => "10.0.0.0/8, geoip:ru",
        RuleTargetType.Port => "443, 8000-8100",
        _ => "chrome, qbittorrent",
    };

    public void ShowError(string message) => Error = message;

    public bool TryBuild(out RoutingRule rule, out string error)
    {
        rule = _rule.Clone();
        error = "";
        rule.Target = (RuleTargetType)Math.Clamp(TargetIndex, 0, 5);
        rule.Protocol = ProtocolIndex switch
        {
            1 => RuleProtocol.Tcp,
            2 => RuleProtocol.Udp,
            _ => RuleProtocol.Any,
        };
        rule.Action = (RuleAction)Math.Clamp(ActionIndex, 0, 2);
        rule.Value = Value.Trim();
        rule.Enabled = Enabled;
        rule.Notes = Notes.Trim();
        rule.Name = string.IsNullOrWhiteSpace(Name) ? rule.TargetDisplay : Name.Trim();

        if (rule.Value.Length == 0)
        {
            error = "Заполните значение правила.";
            return false;
        }

        var entries = RuleMatcher.Entries(rule.Value).ToList();
        if (entries.Count == 0)
        {
            error = "Значение не содержит ни одной записи.";
            return false;
        }
        switch (rule.Target)
        {
            case RuleTargetType.DomainRegex:
                foreach (var entry in entries)
                {
                    try
                    {
                        _ = new Regex(entry, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(250));
                    }
                    catch (ArgumentException ex)
                    {
                        error = $"Некорректный regex «{entry}»: {ex.Message}";
                        return false;
                    }
                }
                break;
            case RuleTargetType.IpCidr:
                foreach (var entry in entries)
                {
                    if (entry.StartsWith("geoip:", StringComparison.OrdinalIgnoreCase)) continue;
                    var ipPart = entry.Contains('/') ? entry[..entry.IndexOf('/')] : entry;
                    if (!IPAddress.TryParse(ipPart, out _))
                    {
                        error = $"Некорректный IP или CIDR: «{entry}»";
                        return false;
                    }
                    if (entry.Contains('/') && !int.TryParse(entry[(entry.IndexOf('/') + 1)..], out var prefix))
                    {
                        error = $"Некорректный префикс CIDR: «{entry}»";
                        return false;
                    }
                }
                break;
            case RuleTargetType.Port:
                foreach (var entry in entries)
                {
                    var value = entry.StartsWith("*:", StringComparison.Ordinal) ? entry[2..] : entry;
                    if (value.Contains('-'))
                    {
                        var parts = value.Split('-', 2);
                        if (parts.Length != 2 || !int.TryParse(parts[0], out var from) ||
                            !int.TryParse(parts[1], out var to) || from is < 0 or > 65535 || to is < 0 or > 65535)
                        {
                            error = $"Некорректный диапазон портов: «{entry}»";
                            return false;
                        }
                    }
                    else if (!int.TryParse(value, out var port) || port is < 0 or > 65535)
                    {
                        error = $"Некорректный порт: «{entry}»";
                        return false;
                    }
                }
                break;
        }
        return true;
    }
}
