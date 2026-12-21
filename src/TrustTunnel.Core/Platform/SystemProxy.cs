namespace TrustTunnel.Core.Platform;

/// <summary>
/// Opaque snapshot of the previous system proxy configuration. The Windows fields keep their
/// historical names so <c>state.json</c> written by older builds can still be restored after a crash.
/// Other platforms can store their native representation in <see cref="NativeState"/>.
/// </summary>
public sealed class SystemProxySnapshot
{
    public bool Existed { get; set; }
    public int ProxyEnable { get; set; }
    public string ProxyServer { get; set; } = "";
    public string ProxyOverride { get; set; } = "";
    public string AutoConfigUrl { get; set; } = "";
    public string? NativeState { get; set; }
}

/// <summary>
/// Applies the local mixed proxy to the operating system's network settings and restores them.
/// macOS implements this through SystemConfiguration, Windows through WinINet registry settings.
/// iOS and Android normally do not use a system HTTP proxy for a VPN: their backend handles
/// system routing and may return <c>IsSupported = false</c> here.
/// </summary>
public interface ISystemProxy
{
    bool IsSupported { get; }
    SystemProxySnapshot Capture();
    void Enable(string hostPort, string? bypass = null);
    void Disable();
    void Restore(SystemProxySnapshot snapshot);
    bool IsOurProxyActive(string hostPort);
}

/// <summary>No-op implementation for platforms that route traffic through a VPN tunnel instead.</summary>
public sealed class UnsupportedSystemProxy : ISystemProxy
{
    public bool IsSupported => false;
    public SystemProxySnapshot Capture() => new();
    public void Enable(string hostPort, string? bypass = null) { }
    public void Disable() { }
    public void Restore(SystemProxySnapshot snapshot) { }
    public bool IsOurProxyActive(string hostPort) => false;
}
