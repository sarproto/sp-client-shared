using Saturn.Core.Models;

namespace Saturn.Core.Platform;

public enum VpnSessionState
{
    Stopped,
    Starting,
    Ready,
    Connecting,
    Connected,
    Recovering,
    WaitingForNetwork,
    Stopping,
    Failed,
}

/// <summary>Immutable description of a connection attempt passed from the application layer to a VPN backend.</summary>
public sealed class VpnSessionRequest
{
    public required Profile Profile { get; init; }
    public required AppSettings Settings { get; init; }
    public required ConnectionMode Mode { get; init; }
    public required IReadOnlyList<RoutingRule> Rules { get; init; }
    public required RoutingSettings Routing { get; init; }
    public Func<Saturn.Core.Routing.RuleMatcher>? MatcherFactory { get; init; }
    public Func<IReadOnlyList<RoutingRule>>? RulesProvider { get; init; }
}

public sealed class VpnTrafficCounters
{
    public long BytesUp { get; init; }
    public long BytesDown { get; init; }
    public int ActiveConnections { get; init; }
    public long RuleHitsProxy { get; init; }
    public long RuleHitsDirect { get; init; }
    public long RuleHitsBlocked { get; init; }
    public int RttMs { get; init; }
    public string ActiveTransport { get; init; } = "";
}

/// <summary>
/// A running VPN session owned by an <see cref="IVpnBackend"/>. The desktop implementation starts the
/// official engine process and the rule-based local router. Mobile implementations wrap
/// NEPacketTunnelProvider / VpnService with an in-process Saturn library.
/// </summary>
public interface IVpnSession : IAsyncDisposable
{
    VpnSessionState State { get; }
    string? LastError { get; }
    int ProcessId { get; }
    string? ConfigPath { get; }
    IReadOnlyList<string> Warnings { get; }
    VpnTrafficCounters Traffic { get; }

    event Action<VpnSessionState>? StateChanged;
    event Action<int>? ProcessExited;

    /// <summary>Starts the tunnel/router and completes once the session reports <see cref="VpnSessionState.Connected"/>.</summary>
    Task StartAsync(CancellationToken cancellationToken = default);

    Task StopAsync(TimeSpan? timeout = null);
}

/// <summary>
/// Platform-specific transport. Replace this single interface when porting: desktop keeps the
/// official engine + router, while macOS/iOS/Android provide native tunnel implementations.
/// </summary>
public interface IVpnBackend
{
    /// <summary>False on mobile backends (Android/iOS) that only support OS-level TUN mode.</summary>
    bool SupportsProxyMode => true;

    IVpnSession CreateSession(VpnSessionRequest request);

    /// <summary>Cleans up processes left behind by a previous crashed run. No-op on platforms without child processes.</summary>
    void RecoverStaleProcesses(AppSettings settings);
}

/// <summary>The selected mode needs higher privileges (for example TUN requires administrator rights on Windows).</summary>
public sealed class ElevationRequiredException : Exception
{
    public string Arguments { get; }

    public ElevationRequiredException(string arguments)
        : base("This mode requires administrator rights.")
    {
        Arguments = arguments;
    }
}

/// <summary>The VPN backend or its engine is not installed/available on this device.</summary>
public sealed class BackendUnavailableException : Exception
{
    public BackendUnavailableException(string message) : base(message) { }
}

/// <summary>A session failed to start or stopped unexpectedly.</summary>
public sealed class VpnSessionException : Exception
{
    public VpnSessionException(string message, Exception? inner = null) : base(message, inner) { }
}

public interface IUiDispatcher
{
    bool IsOnUiThread { get; }

    /// <summary>Runs an action on the UI thread without waiting for it.</summary>
    void Post(Action action);

    /// <summary>Runs an action on the UI thread and completes when it has finished.</summary>
    Task InvokeAsync(Action action);
}

/// <summary>Dispatcher for headless runs and tests: executes every action immediately on the calling thread.</summary>
public sealed class ImmediateUiDispatcher : IUiDispatcher
{
    public bool IsOnUiThread => true;
    public void Post(Action action) => action();
    public Task InvokeAsync(Action action)
    {
        action();
        return Task.CompletedTask;
    }
}
