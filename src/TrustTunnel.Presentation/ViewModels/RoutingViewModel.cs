using System.Net;
using System.Text.Json;
using TrustTunnel.AppLogic;
using TrustTunnel.Core.Models;
using TrustTunnel.Core.Platform;
using TrustTunnel.Core.Routing;
using TrustTunnel.Core.State;
using TrustTunnel.Core.Utils;
using TrustTunnel.Presentation.Services;

namespace TrustTunnel.Presentation.ViewModels;

public sealed class RoutingRuleItem : ObservableObject
{
    private readonly RoutingRule _rule;
    private readonly Action _changed;

    public RoutingRuleItem(RoutingRule rule, Action changed)
    {
        _rule = rule;
        _changed = changed;
    }

    public RoutingRule Rule => _rule;
    public RoutingViewModel? Owner { get; set; }
    public Guid Id => _rule.Id;
    public string Name => string.IsNullOrWhiteSpace(_rule.Name) ? _rule.TargetDisplay : _rule.Name;
    public string TargetDisplay => _rule.TargetDisplay;
    public string ValuePreview => _rule.ValuePreview;
    public string ActionDisplay => _rule.ActionDisplay;
    public string ProtocolDisplay => _rule.ProtocolDisplay;
    public RuleAction Action => _rule.Action;
    public bool IsPreset => _rule.IsPreset;

    public bool Enabled
    {
        get => _rule.Enabled;
        set
        {
            if (_rule.Enabled == value) return;
            _rule.Enabled = value;
            OnPropertyChanged();
            _changed();
        }
    }
}

public sealed class RoutingViewModel : ObservableObject
{
    private readonly AppState _state;
    private readonly ConnectionController _connection;
    private readonly IDialogService _dialogs;
    private readonly IUiDispatcher _dispatcher;
    private readonly Action<string> _navigate;
    private string _testHost = "";
    private string _testProcess = "";
    private string _testPort = "";
    private int _testProtocolIndex;
    private bool _hasTestResult;
    private string _testActionText = "";
    private string _testRuleText = "";
    private RuleAction _testAction;

    public RoutingViewModel(PresentationServices services, Action<string> navigate)
    {
        _state = services.State;
        _connection = services.Connection;
        _dialogs = services.Dialogs;
        _dispatcher = services.Dispatcher;
        _navigate = navigate;
        Rules = [];
        Presets = new ObservableCollection<RoutingPreset>(RulePresets.All);
        AddRuleCommand = new RelayCommand(AddRule);
        EditRuleCommand = new RelayCommand(parameter => EditRule(parameter as RoutingRuleItem));
        DeleteRuleCommand = new RelayCommand(parameter => DeleteRule(parameter as RoutingRuleItem));
        MoveUpCommand = new RelayCommand(parameter => Move(parameter as RoutingRuleItem, -1));
        MoveDownCommand = new RelayCommand(parameter => Move(parameter as RoutingRuleItem, 1));
        ApplyPresetCommand = new RelayCommand(parameter => ApplyPreset(parameter as RoutingPreset));
        TestCommand = new RelayCommand(TestRoute);
        ImportRulesCommand = new RelayCommand(ImportRules);
        ExportRulesCommand = new RelayCommand(ExportRules);
        ClearRulesCommand = new RelayCommand(ClearRules);
        OpenServersCommand = new RelayCommand(() => _navigate("servers"));
        Reload();
        _connection.StatusChanged += _ => _dispatcher.Post(() =>
        {
            Raise(nameof(TunnelWarningVisible), nameof(TunnelWarningText), nameof(IsProxyMode));
        });
    }

    public ObservableCollection<RoutingRuleItem> Rules { get; }
    public ObservableCollection<RoutingPreset> Presets { get; }
    public RelayCommand AddRuleCommand { get; }
    public RelayCommand EditRuleCommand { get; }
    public RelayCommand DeleteRuleCommand { get; }
    public RelayCommand MoveUpCommand { get; }
    public RelayCommand MoveDownCommand { get; }
    public RelayCommand ApplyPresetCommand { get; }
    public RelayCommand TestCommand { get; }
    public RelayCommand ImportRulesCommand { get; }
    public RelayCommand ExportRulesCommand { get; }
    public RelayCommand ClearRulesCommand { get; }
    public RelayCommand OpenServersCommand { get; }

    public bool HasRules => Rules.Count > 0;
    public bool IsEmpty => Rules.Count == 0;
    public string RuleCountText => Rules.Count == 1 ? "1 правило" : $"{Rules.Count} правил";
    public int EnabledCount => Rules.Count(r => r.Enabled);
    public bool IsProxyMode => _state.Settings.Mode == ConnectionMode.Proxy;

    public bool FinalActionProxy
    {
        get => _state.Routing.FinalAction == RuleAction.Proxy;
        set
        {
            if (!value) return;
            _state.Routing.FinalAction = RuleAction.Proxy;
            _state.SaveRouting();
            Raise(nameof(FinalActionProxy), nameof(FinalActionDirect), nameof(TunnelWarningText),
                nameof(TunnelWarningVisible));
        }
    }

    public bool FinalActionDirect
    {
        get => _state.Routing.FinalAction == RuleAction.Direct;
        set
        {
            if (!value) return;
            _state.Routing.FinalAction = RuleAction.Direct;
            _state.SaveRouting();
            Raise(nameof(FinalActionProxy), nameof(FinalActionDirect), nameof(TunnelWarningText),
                nameof(TunnelWarningVisible));
        }
    }

    public bool BypassPrivateNetworks
    {
        get => _state.Routing.BypassPrivateNetworks;
        set
        {
            _state.Routing.BypassPrivateNetworks = value;
            _state.SaveRouting();
            OnPropertyChanged();
        }
    }

    public bool EnableUdp
    {
        get => _state.Routing.EnableUdp;
        set
        {
            _state.Routing.EnableUdp = value;
            _state.SaveRouting();
            OnPropertyChanged();
        }
    }

    public bool TunnelWarningVisible =>
        _state.Settings.Mode == ConnectionMode.Tun &&
        _connection.State is ConnectionState.Connected or ConnectionState.Connecting;

    public string TunnelWarningText =>
        "Режим TUN: официальный движок поддерживает только домены, IP/CIDR и порты — правила процессов, regex, ключевых слов и блокировки недоступны. Полный набор правил работает в Proxy-режиме. Изменения правил в TUN применяются после переподключения.";

    public string TestHost
    {
        get => _testHost;
        set => Set(ref _testHost, value);
    }

    public string TestProcess
    {
        get => _testProcess;
        set => Set(ref _testProcess, value);
    }

    public string TestPort
    {
        get => _testPort;
        set => Set(ref _testPort, value);
    }

    public int TestProtocolIndex
    {
        get => _testProtocolIndex;
        set => Set(ref _testProtocolIndex, value);
    }

    public bool HasTestResult
    {
        get => _hasTestResult;
        private set => Set(ref _hasTestResult, value);
    }

    public string TestActionText
    {
        get => _testActionText;
        private set => Set(ref _testActionText, value);
    }

    public string TestRuleText
    {
        get => _testRuleText;
        private set => Set(ref _testRuleText, value);
    }

    public RuleAction TestAction
    {
        get => _testAction;
        private set => Set(ref _testAction, value);
    }

    public void Reload()
    {
        Rules.Clear();
        foreach (var rule in _state.Rules)
            Rules.Add(new RoutingRuleItem(rule, OnRuleChanged) { Owner = this });
        Raise(nameof(HasRules), nameof(IsEmpty), nameof(RuleCountText), nameof(EnabledCount));
    }

    private void OnRuleChanged()
    {
        _state.SaveRouting();
        Raise(nameof(EnabledCount));
    }

    private void AddRule()
    {
        var rule = _dialogs.EditRule(null);
        if (rule == null) return;
        _state.AddRule(rule);
        Reload();
    }

    private void EditRule(RoutingRuleItem? item)
    {
        if (item == null) return;
        var edited = _dialogs.EditRule(item.Rule);
        if (edited == null) return;
        var index = _state.Rules.IndexOf(item.Rule);
        if (index >= 0) _state.Rules[index] = edited;
        _state.SaveRouting();
        Reload();
    }

    private void DeleteRule(RoutingRuleItem? item)
    {
        if (item == null) return;
        _state.RemoveRule(item.Rule);
        Reload();
    }

    private void Move(RoutingRuleItem? item, int delta)
    {
        if (item == null) return;
        _state.MoveRule(item.Rule, delta);
        Reload();
    }

    private void ApplyPreset(RoutingPreset? preset)
    {
        if (preset == null) return;
        if (preset.ReplaceAll)
        {
            var ok = _dialogs.Confirm("Применить шаблон?",
                $"«{preset.Name}» заменит все текущие правила маршрутизации.",
                "Заменить");
            if (!ok) return;
        }
        _state.ApplyPreset(preset);
        Reload();
        Raise(nameof(FinalActionProxy), nameof(FinalActionDirect), nameof(IsProxyMode));
    }

    private void TestRoute()
    {
        try
        {
            var host = TestHost.Trim();
            IPAddress? address = IPAddress.TryParse(host, out var parsed) ? parsed : null;
            if (address == null && Uri.TryCreate(host, UriKind.Absolute, out var uri)) host = uri.Host;
            var port = int.TryParse(TestPort, out var p) ? p : 443;
            var protocol = TestProtocolIndex == 2 ? RuleProtocol.Udp : RuleProtocol.Tcp;
            var context = new RoutingContext
            {
                Host = host,
                Address = address,
                Port = port,
                ProcessName = TestProcess.Trim().Length > 0 ? TestProcess.Trim() : null,
                Protocol = protocol,
            };
            var decision = _state.CreateMatcher().Match(context);
            TestAction = decision.Action;
            TestActionText = decision.Action switch
            {
                RuleAction.Proxy => "Через VPN",
                RuleAction.Direct => "Напрямую",
                RuleAction.Block => "Заблокировано",
                _ => decision.Action.ToString(),
            };
            TestRuleText = decision.Rule == null
                ? decision.Reason
                : $"{(string.IsNullOrWhiteSpace(decision.Rule.Name) ? decision.Rule.TargetDisplay : decision.Rule.Name)} · {decision.Reason}";
            HasTestResult = true;
        }
        catch (Exception ex)
        {
            _dialogs.Info("Ошибка проверки", ex.Message);
        }
    }

    private void ClearRules()
    {
        if (Rules.Count == 0) return;
        var ok = _dialogs.Confirm("Удалить все правила?",
            "Все правила маршрутизации будут удалены. Итоговое действие останется прежним.",
            "Удалить", danger: true);
        if (!ok) return;
        _state.Rules.Clear();
        _state.SaveRouting();
        Reload();
    }

    private void ImportRules()
    {
        var path = _dialogs.OpenFile("Импорт правил", [FilePickerFilters.RulesJson]);
        if (path == null) return;
        try
        {
            var set = JsonSerializer.Deserialize<RoutingRuleSet>(File.ReadAllText(path), JsonStore.Options);
            if (set == null) return;
            var ok = _dialogs.Confirm("Импортировать правила?",
                $"Найдено правил: {set.Rules.Count}. Добавить к текущим?", "Добавить");
            if (!ok) return;
            foreach (var rule in set.Rules)
            {
                rule.Id = Guid.NewGuid();
                _state.Rules.Add(rule);
            }
            _state.SaveRouting();
            Reload();
        }
        catch (Exception ex)
        {
            _dialogs.Info("Ошибка импорта", ex.Message);
        }
    }

    private void ExportRules()
    {
        try
        {
            var fileName = _dialogs.SaveFile("Экспорт правил", [FilePickerFilters.RulesJson],
                "trusttunnel-routing.json");
            if (fileName == null) return;
            var set = new RoutingRuleSet { Rules = _state.Rules.ToList(), Settings = _state.Routing };
            AtomicFile.WriteAllText(fileName, JsonSerializer.Serialize(set, JsonStore.Options));
            _dialogs.Info("Экспортировано", "Правила сохранены в " + fileName);
        }
        catch (Exception ex)
        {
            _dialogs.Info("Ошибка экспорта", ex.Message);
        }
    }

}
