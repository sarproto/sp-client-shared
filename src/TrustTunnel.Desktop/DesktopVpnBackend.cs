using System.Diagnostics;
using TrustTunnel.Core.Models;
using TrustTunnel.Core.Platform;
using TrustTunnel.Core.Utils;
using TrustTunnel.Engine;

namespace TrustTunnel.Desktop;

/// <summary>
/// Desktop VPN backend: owns the official TrustTunnel client process and, in Proxy mode,
/// the local rule-based router. Hosts porting to macOS/iOS/Android replace this class with
/// another <see cref="IVpnBackend"/> and reuse everything above it unchanged.
/// </summary>
public sealed class DesktopVpnBackend(
    IAppPaths paths,
    IEngineManager engineManager,
    IEnginePlatform enginePlatform,
    IProcessResolver processResolver,
    ITrafficMeter trafficMeter,
    IPrivilegeService privileges) : IVpnBackend
{
    public IVpnSession CreateSession(VpnSessionRequest request) =>
        new DesktopVpnSession(request, paths, engineManager, enginePlatform, processResolver, trafficMeter, privileges);

    public void RecoverStaleProcesses(AppSettings settings)
    {
        try
        {
            var engine = engineManager.Find(settings.EnginePath);
            if (engine == null) return;
            var processName = Path.GetFileNameWithoutExtension(engine.ExecutablePath);
            if (string.IsNullOrWhiteSpace(processName)) return;
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            foreach (var process in Process.GetProcessesByName(processName))
            {
                try
                {
                    if (!string.Equals(process.MainModule?.FileName, engine.ExecutablePath, comparison)) continue;
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(3000);
                    AppLog.Info("app", $"Остановлен зависший процесс движка (PID {process.Id})");
                }
                catch
                {
                    // A process owned by another user or already exiting is not our concern.
                }
            }
        }
        catch
        {
            // Stale-process cleanup must never prevent startup.
        }
    }
}
