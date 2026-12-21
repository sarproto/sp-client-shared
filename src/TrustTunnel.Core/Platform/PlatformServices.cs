namespace TrustTunnel.Core.Platform;

/// <summary>Privilege checks and elevation flow (Windows UAC, macOS authorization prompt).</summary>
public interface IPrivilegeService
{
    bool IsElevated { get; }

    /// <summary>False on platforms without a concept of elevating a desktop process (iOS, Android).</summary>
    bool IsElevationSupported { get; }

    string ExecutablePath { get; }

    /// <summary>Starts a new elevated instance. Returns false if the user cancelled the prompt.</summary>
    bool RelaunchElevated(string arguments);
}

/// <summary>Launch at login/startup integration (Registry Run key, LaunchAgent, etc.).</summary>
public interface IStartupService
{
    bool IsSupported { get; }
    bool IsEnabled();
    void SetEnabled(bool enabled);
}

/// <summary>Registration of the <c>tt://</c> URL scheme with the operating system.</summary>
public interface IUrlProtocolService
{
    bool IsSupported { get; }
    bool IsRegistered();
    void Register();
    void Unregister();
}

public readonly record struct AdapterCounters(long Received, long Sent);

/// <summary>Reads byte counters of the TUN adapter for traffic graphs in TUN mode.</summary>
public interface ITrafficMeter
{
    AdapterCounters Read(string adapterName);
}

public sealed class NullTrafficMeter : ITrafficMeter
{
    public AdapterCounters Read(string adapterName) => default;
}

/// <summary>TCP ping and external IP detection through an optional local SOCKS proxy.</summary>
public interface INetworkProbe
{
    Task<int> TcpPingAsync(string host, int port, int timeoutMs = 3000, CancellationToken cancellationToken = default);
    Task<string> GetExternalIpAsync(string? proxyHostPort = null, CancellationToken cancellationToken = default);
}

/// <summary>Portable implementation based on <see cref="System.Net.Sockets.TcpClient"/> and <see cref="System.Net.Http.HttpClient"/>.</summary>
public sealed class NetworkProbe : INetworkProbe
{
    public async Task<int> TcpPingAsync(string host, int port, int timeoutMs = 3000,
        CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(timeoutMs);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var client = new System.Net.Sockets.TcpClient();
            await client.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false);
            return (int)stopwatch.ElapsedMilliseconds;
        }
        catch
        {
            return -1;
        }
    }

    public async Task<string> GetExternalIpAsync(string? proxyHostPort = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var handler = new System.Net.Http.HttpClientHandler();
            if (!string.IsNullOrWhiteSpace(proxyHostPort))
            {
                handler.Proxy = new System.Net.WebProxy("socks5://" + proxyHostPort);
                handler.UseProxy = true;
            }
            using var client = new System.Net.Http.HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
            var text = await client.GetStringAsync("https://api.ipify.org?format=text", cancellationToken)
                .ConfigureAwait(false);
            return text.Trim();
        }
        catch
        {
            return "";
        }
    }
}
