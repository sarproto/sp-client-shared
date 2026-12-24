using Saturn.AppLogic;
using Saturn.Core.Models;
using Saturn.Core.Platform;
using Saturn.Core.State;
using Saturn.Core.Toml;

namespace Saturn.Presentation.Services;

/// <summary>UI-toolkit-neutral file type description (no Windows-style filter syntax).</summary>
public sealed record FilePickerFilter(string Name, IReadOnlyList<string> Extensions)
{
    public string Pattern => string.Join(";", Extensions.Select(extension =>
        extension.StartsWith("*.", StringComparison.Ordinal) ? extension
        : extension.StartsWith('.') ? "*" + extension
        : extension));
}

public static class FilePickerFilters
{
    public static readonly FilePickerFilter Config =
        new("Configurations", [".toml", ".json", ".txt", ".conf", ".link"]);

    public static readonly FilePickerFilter RulesJson = new("JSON", [".json"]);

    public static readonly FilePickerFilter LogText = new("Text file", [".log", ".txt"]);

    public static FilePickerFilter EngineExecutable(string fileName) =>
        Path.HasExtension(fileName)
            ? new(fileName, [fileName, ".exe"])
            : new(fileName, [fileName]);
}

/// <summary>Modal dialogs and profile/rule/import editors.</summary>
public interface IDialogService
{
    Profile? EditProfile(Profile? existing, string title = "");
    ImportResult? ImportConfig(string initialText = "", bool subscriptionMode = false);
    RoutingRule? EditRule(RoutingRule? existing);
    bool Confirm(string title, string message, string primary = "OK", bool danger = false);
    void Info(string title, string message);
    string? OpenFile(string title, IReadOnlyList<FilePickerFilter> filters);
    string? SaveFile(string title, IReadOnlyList<FilePickerFilter> filters, string suggestedFileName);
}

public interface IClipboardService
{
    Task<string?> GetTextAsync();
    Task SetTextAsync(string text);
}

/// <summary>Opens folders and URLs with the host OS (Explorer/Finder, default browser). May be a no-op on mobile.</summary>
public interface IShellLauncher
{
    void OpenFolder(string path);
    void OpenUrl(string url);
}

public interface IThemeService
{
    void Apply(AppTheme theme);
}

/// <summary>Host metadata and application shutdown used by view models after privileged relaunch.</summary>
public interface IAppLifecycle
{
    string Version { get; }
    string PlatformName { get; }
    void Shutdown();
}

/// <summary>
/// Everything a UI head must provide to construct the shared view models. A WPF, .NET MAUI or
/// Avalonia host only has to assemble these services and bind views to <see cref="ViewModels.MainViewModel"/>.
/// </summary>
public sealed class PresentationServices
{
    public required AppState State { get; init; }
    public required ConnectionController Connection { get; init; }
    public required IAppPaths Paths { get; init; }
    public required IPrivilegeService Privileges { get; init; }
    public required INetworkProbe NetworkProbe { get; init; }
    public required IEngineManager EngineManager { get; init; }
    public required IStartupService Startup { get; init; }
    public required IUrlProtocolService ProtocolRegistration { get; init; }
    public required IUiDispatcher Dispatcher { get; init; }
    public required IDialogService Dialogs { get; init; }
    public required IClipboardService Clipboard { get; init; }
    public required IShellLauncher Shell { get; init; }
    public required IThemeService Theme { get; init; }
    public required IAppLifecycle Lifecycle { get; init; }
}
