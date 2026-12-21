namespace TrustTunnel.Presentation.Services;

/// <summary>Safe defaults for previews and tests; hosts replace these with real platform services.</summary>
public sealed class NullClipboardService : IClipboardService
{
    public static readonly NullClipboardService Instance = new();
    public Task<string?> GetTextAsync() => Task.FromResult<string?>(null);
    public Task SetTextAsync(string text) => Task.CompletedTask;
}

public sealed class NullShellLauncher : IShellLauncher
{
    public static readonly NullShellLauncher Instance = new();
    public void OpenFolder(string path) { }
    public void OpenUrl(string url) { }
}

public sealed class NullThemeService : IThemeService
{
    public static readonly NullThemeService Instance = new();
    public void Apply(Core.Models.AppTheme theme) { }
}
