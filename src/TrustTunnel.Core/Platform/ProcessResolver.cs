using System.Net;

namespace TrustTunnel.Core.Platform;

/// <summary>
/// Resolves which local process owns a loopback connection accepted by the built-in proxy router.
/// Used only for process-name routing rules. Windows uses the TCP owner-PID table; macOS/Linux can
/// use libproc/netstat, while iOS/Android sandboxes usually cannot inspect other processes.
/// </summary>
public interface IProcessResolver
{
    string? GetProcessName(IPEndPoint client, int listenerPort);
}

public sealed class NullProcessResolver : IProcessResolver
{
    public string? GetProcessName(IPEndPoint client, int listenerPort) => null;
}
