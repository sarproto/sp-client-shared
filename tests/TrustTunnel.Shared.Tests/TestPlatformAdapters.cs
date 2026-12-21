using System.Diagnostics;
using System.Net;
using TrustTunnel.Core.Platform;
using TrustTunnel.Engine;

namespace TrustTunnel.Tests;

/// <summary>
/// Minimal <see cref="IEnginePlatform"/> for tests that launch the fake engine (and bundled engine
/// binaries when present). The real Windows adapter lives in TrustTunnel.Platform.Windows.
/// </summary>
internal sealed class TestEnginePlatform : IEnginePlatform
{
    public string ExecutableName => OperatingSystem.IsWindows() ? "trusttunnel_client.exe" : "trusttunnel_client";
    public string DownloadAssetMarker => "test-platform";
    public IReadOnlyList<string> RuntimeFiles { get; } = [];
    public bool TrySendInterrupt(Process process) => false;
}

/// <summary>
/// Portable process resolver for the process-name routing test: reports the test host itself as the
/// owner of every loopback connection. The real Windows adapter inspects the TCP owner-PID table.
/// </summary>
internal sealed class CurrentProcessResolver : IProcessResolver
{
    public string? GetProcessName(IPEndPoint client, int listenerPort) =>
        Process.GetCurrentProcess().ProcessName;
}
