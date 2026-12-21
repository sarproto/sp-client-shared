using TrustTunnel.Core.Platform;
using TrustTunnel.Engine;

namespace TrustTunnel.Desktop;

/// <summary>Adapts <see cref="EngineLocator"/> to the UI-facing <see cref="IEngineManager"/> contract.</summary>
public sealed class ProcessEngineManager : IEngineManager
{
    private readonly EngineLocator _locator;
    private readonly IEnginePlatform _platform;

    public ProcessEngineManager(IAppPaths paths, IEnginePlatform platform)
    {
        _platform = platform;
        _locator = new EngineLocator(paths, platform);
    }

    public string ExecutableFileName => _platform.ExecutableName;
    public string? BundledExecutablePath => _locator.BundledExecutablePath;

    public EngineInfo? Find(string? configuredPath = null) => _locator.Find(configuredPath);

    public Task<EngineDownloadResult> DownloadLatestAsync(
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken cancellationToken = default) => _locator.DownloadLatestAsync(progress, cancellationToken);
}
