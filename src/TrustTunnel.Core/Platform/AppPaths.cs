namespace TrustTunnel.Core.Platform;

/// <summary>
/// All file-system locations used by the application. Implementations for sandboxed platforms
/// (iOS, Android, sandboxed macOS builds) should point <see cref="Root"/> at the app container
/// and <see cref="BundledEngineDirectory"/> at read-only app resources, if the platform has them.
/// </summary>
public interface IAppPaths
{
    string Root { get; }
    string Logs { get; }
    string Runtime { get; }
    string Engine { get; }
    string RuleSets { get; }
    string SettingsFile { get; }
    string ProfilesFile { get; }
    string RoutingFile { get; }
    string StateFile { get; }
    string LogFile { get; }

    /// <summary>Read-only directory next to the application that may contain a bundled desktop engine.</summary>
    string BundledEngineDirectory { get; }

    void EnsureRoot();
}

/// <summary>Portable directory layout shared by desktop hosts. Mobile hosts can subclass or replace it.</summary>
public sealed class AppPaths : IAppPaths
{
    public AppPaths(string root, string bundledEngineDirectory)
    {
        Root = root;
        BundledEngineDirectory = bundledEngineDirectory;
        Logs = Path.Combine(root, "logs");
        Runtime = Path.Combine(root, "runtime");
        Engine = Path.Combine(root, "engine");
        RuleSets = Path.Combine(root, "rulesets");
        SettingsFile = Path.Combine(root, "settings.json");
        ProfilesFile = Path.Combine(root, "profiles.json");
        RoutingFile = Path.Combine(root, "routing.json");
        StateFile = Path.Combine(root, "state.json");
        LogFile = Path.Combine(Logs, "app.log");
    }

    public string Root { get; }
    public string Logs { get; }
    public string Runtime { get; }
    public string Engine { get; }
    public string RuleSets { get; }
    public string SettingsFile { get; }
    public string ProfilesFile { get; }
    public string RoutingFile { get; }
    public string StateFile { get; }
    public string LogFile { get; }
    public string BundledEngineDirectory { get; }

    public void EnsureRoot()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Logs);
        Directory.CreateDirectory(Runtime);
        Directory.CreateDirectory(Engine);
        Directory.CreateDirectory(RuleSets);
    }
}
