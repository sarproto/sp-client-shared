using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using TrustTunnel.Core.Models;
using TrustTunnel.Core.Persistence;
using TrustTunnel.Core.Platform;
using TrustTunnel.Core.Routing;

namespace TrustTunnel.Core.State;

public sealed class AppState
{
    private readonly SettingsStore _settingsStore;
    private readonly ProfileStore _profileStore;
    private readonly RoutingStore _routingStore;
    private readonly object _saveGate = new();

    public AppSettings Settings { get; private set; }
    public ObservableCollection<Profile> Profiles { get; } = [];
    public ObservableCollection<RoutingRule> Rules { get; } = [];
    public RoutingSettings Routing { get; private set; }
    public ConcurrentDictionary<Guid, int> PingCache { get; } = new();
    public Dictionary<Guid, DateTimeOffset> LastRefreshUi { get; } = [];

    public AppState(IAppPaths paths, ISecretProtector secrets)
    {
        _settingsStore = new SettingsStore(paths, secrets);
        _profileStore = new ProfileStore(paths, secrets);
        _routingStore = new RoutingStore(paths);
        Settings = _settingsStore.Load();
        foreach (var profile in _profileStore.Load()) Profiles.Add(profile);
        var routing = _routingStore.Load();
        Routing = routing.Settings;
        foreach (var rule in routing.Rules) Rules.Add(rule);
    }

    public Profile? FindProfile(Guid id) => Profiles.FirstOrDefault(p => p.Id == id);

    public Profile? SelectedProfile
    {
        get
        {
            var id = Settings.LastProfileId;
            return id != null ? FindProfile(id.Value) ?? Profiles.FirstOrDefault() : Profiles.FirstOrDefault();
        }
    }

    public void SelectProfile(Profile? profile)
    {
        Settings.LastProfileId = profile?.Id;
        SaveSettings();
    }

    public void AddProfile(Profile profile)
    {
        Profiles.Add(profile);
        Settings.LastProfileId = profile.Id;
        SaveProfiles();
        SaveSettings();
    }

    public void ReplaceProfile(Profile profile)
    {
        var index = Profiles.IndexOf(Profiles.FirstOrDefault(p => p.Id == profile.Id)!);
        if (index >= 0) Profiles[index] = profile;
        else Profiles.Add(profile);
        SaveProfiles();
    }

    public void RemoveProfile(Profile profile)
    {
        Profiles.Remove(profile);
        if (Settings.LastProfileId == profile.Id)
            Settings.LastProfileId = Profiles.FirstOrDefault()?.Id;
        if (Settings.AutoConnectProfileId == profile.Id) Settings.AutoConnectProfileId = null;
        SaveProfiles();
        SaveSettings();
    }

    public void AddRule(RoutingRule rule)
    {
        Rules.Add(rule);
        SaveRouting();
    }

    public void RemoveRule(RoutingRule rule)
    {
        Rules.Remove(rule);
        SaveRouting();
    }

    public void MoveRule(RoutingRule rule, int delta)
    {
        var index = Rules.IndexOf(rule);
        if (index < 0) return;
        var target = Math.Clamp(index + delta, 0, Rules.Count - 1);
        if (target == index) return;
        Rules.Move(index, target);
        SaveRouting();
    }

    public void SaveProfiles()
    {
        lock (_saveGate) _profileStore.Save(Profiles);
    }

    public void SaveSettings()
    {
        lock (_saveGate) _settingsStore.Save(Settings);
    }

    public void SaveRouting()
    {
        lock (_saveGate) _routingStore.Save(new RoutingRuleSet { Rules = Rules.ToList(), Settings = Routing });
    }

    public void ReloadRouting()
    {
        var set = _routingStore.Load();
        Rules.Clear();
        foreach (var rule in set.Rules) Rules.Add(rule);
        Routing = set.Settings;
    }

    public RuleMatcher CreateMatcher() => new(() => Rules.ToList(), () => Routing);

    public void ApplyPreset(RoutingPreset preset)
    {
        if (preset.ReplaceAll)
        {
            Rules.Clear();
        }
        foreach (var rule in preset.Rules)
        {
            var clone = rule.Clone();
            clone.Id = Guid.NewGuid();
            Rules.Add(clone);
        }
        if (preset.FinalAction != null) Routing.FinalAction = preset.FinalAction.Value;
        SaveRouting();
    }
}
