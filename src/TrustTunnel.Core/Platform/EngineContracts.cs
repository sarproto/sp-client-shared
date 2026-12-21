namespace TrustTunnel.Core.Platform;

/// <summary>Describes a discovered TrustTunnel engine binary or native library.</summary>
public sealed record EngineInfo(string ExecutablePath, string WorkingDirectory, string Version, bool IsBundled);

public sealed record EngineDownloadResult(string Version, string AssetName);

/// <summary>
/// Finds, downloads and describes the engine used by the active backend. On desktop this wraps the
/// official <c>trusttunnel_client</c> executable; a mobile host can implement it as a status-only
/// adapter around its embedded native library.
/// </summary>
public interface IEngineManager
{
    string ExecutableFileName { get; }
    string? BundledExecutablePath { get; }
    EngineInfo? Find(string? configuredPath = null);
    Task<EngineDownloadResult> DownloadLatestAsync(IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken cancellationToken = default);
}
