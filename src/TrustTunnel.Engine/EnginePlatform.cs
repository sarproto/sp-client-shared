using System.Diagnostics;

namespace TrustTunnel.Engine;

/// <summary>
/// Operating-system specifics of the official TrustTunnel client process. Implement this in the
/// platform adapter (for example <c>WindowsEnginePlatform</c> in TrustTunnel.Platform.Windows).
/// </summary>
public interface IEnginePlatform
{
    /// <summary>Executable file name, including extension on Windows.</summary>
    string ExecutableName { get; }

    /// <summary>Token used to pick the matching GitHub release archive (for example <c>windows-x86_64</c>).</summary>
    string DownloadAssetMarker { get; }

    /// <summary>Extra runtime files shipped next to the engine that must be present/copied (for example <c>wintun.dll</c>).</summary>
    IReadOnlyList<string> RuntimeFiles { get; }

    /// <summary>Attempts a graceful stop (Ctrl+C / SIGINT). May return false to let the runner terminate the process.</summary>
    bool TrySendInterrupt(Process process);
}
