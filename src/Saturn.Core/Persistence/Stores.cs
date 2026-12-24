using Saturn.Core.Models;
using Saturn.Core.Platform;
using Saturn.Core.Routing;
using Saturn.Core.Utils;

namespace Saturn.Core.Persistence;

public sealed class SettingsStore(IAppPaths paths, ISecretProtector secrets)
{
    public AppSettings Load()
    {
        var settings = JsonStore.Load(paths.SettingsFile, () => new AppSettings());
        settings.RouterPassword = secrets.Unprotect(settings.RouterPasswordEncrypted);
        return settings;
    }

    public void Save(AppSettings settings)
    {
        settings.RouterPasswordEncrypted = secrets.Protect(settings.RouterPassword);
        JsonStore.Save(paths.SettingsFile, settings);
    }
}

public sealed class ProfileStore(IAppPaths paths, ISecretProtector secrets)
{
    public List<Profile> Load()
    {
        var profiles = JsonStore.Load(paths.ProfilesFile, () => new List<Profile>());
        foreach (var profile in profiles)
        {
            profile.Endpoint.DevicePrivateKey = secrets.Unprotect(profile.DevicePrivateKeyEncrypted);
            profile.Endpoint.EnrollGrant = secrets.Unprotect(profile.EnrollGrantEncrypted);
            profile.Endpoint.SubscriptionUrl = secrets.Unprotect(profile.SubscriptionUrlEncrypted);
            profile.Endpoint.EnsurePublicKeyDerived();
            profile.Endpoint.NormalizeAddresses();
            if (string.IsNullOrWhiteSpace(profile.Name))
                profile.Name = profile.Endpoint.EffectiveSni.Length > 0 ? profile.Endpoint.EffectiveSni : "New server";
        }
        return profiles;
    }

    public void Save(IEnumerable<Profile> profiles)
    {
        var list = profiles.ToList();
        foreach (var profile in list)
        {
            profile.DevicePrivateKeyEncrypted = secrets.Protect(profile.Endpoint.DevicePrivateKey);
            profile.EnrollGrantEncrypted = secrets.Protect(profile.Endpoint.EnrollGrant);
            profile.SubscriptionUrlEncrypted = secrets.Protect(profile.Endpoint.SubscriptionUrl);
            profile.Endpoint.EnsurePublicKeyDerived();
            profile.UpdatedAt = DateTimeOffset.Now;
        }
        JsonStore.Save(paths.ProfilesFile, list);
    }
}

public sealed class RoutingStore(IAppPaths paths)
{
    public RoutingRuleSet Load()
    {
        var set = JsonStore.Load(paths.RoutingFile, () => CreateDefault());
        set.Rules ??= [];
        set.Settings ??= new RoutingSettings();
        return set;
    }

    public void Save(RoutingRuleSet set) => JsonStore.Save(paths.RoutingFile, set);

    public static RoutingRuleSet CreateDefault()
    {
        var rules = new List<RoutingRule>();
        foreach (var preset in RulePresets.All.Where(p => p.Id is "lan-direct" or "block-ads"))
            rules.AddRange(preset.Rules.Select(CloneWithNewId));
        return new RoutingRuleSet
        {
            Rules = rules,
            Settings = new RoutingSettings { FinalAction = RuleAction.Proxy, BypassPrivateNetworks = true, EnableUdp = true },
        };
    }

    private static RoutingRule CloneWithNewId(RoutingRule rule)
    {
        var clone = rule.Clone();
        clone.Id = Guid.NewGuid();
        return clone;
    }
}
