using System.Diagnostics;

namespace Saturn.Routing;

public sealed class RouterStats
{
    private long _bytesUp;
    private long _bytesDown;
    private long _active;
    private long _total;
    private long _proxyHits;
    private long _directHits;
    private long _blockedHits;
    private long _failedHits;

    public long BytesUp => Interlocked.Read(ref _bytesUp);
    public long BytesDown => Interlocked.Read(ref _bytesDown);
    public long Active => Interlocked.Read(ref _active);
    public long TotalConnections => Interlocked.Read(ref _total);
    public long ProxyHits => Interlocked.Read(ref _proxyHits);
    public long DirectHits => Interlocked.Read(ref _directHits);
    public long BlockedHits => Interlocked.Read(ref _blockedHits);
    public long FailedHits => Interlocked.Read(ref _failedHits);

    internal void AddUp(long bytes) => Interlocked.Add(ref _bytesUp, bytes);
    internal void AddDown(long bytes) => Interlocked.Add(ref _bytesDown, bytes);
    internal void ConnectionStarted() { Interlocked.Increment(ref _active); Interlocked.Increment(ref _total); }
    internal void ConnectionEnded() => Interlocked.Decrement(ref _active);
    internal void CountProxy() => Interlocked.Increment(ref _proxyHits);
    internal void CountDirect() => Interlocked.Increment(ref _directHits);
    internal void CountBlocked() => Interlocked.Increment(ref _blockedHits);
    internal void CountFailed() => Interlocked.Increment(ref _failedHits);

    public void Reset()
    {
        Interlocked.Exchange(ref _bytesUp, 0);
        Interlocked.Exchange(ref _bytesDown, 0);
        Interlocked.Exchange(ref _total, 0);
        Interlocked.Exchange(ref _proxyHits, 0);
        Interlocked.Exchange(ref _directHits, 0);
        Interlocked.Exchange(ref _blockedHits, 0);
        Interlocked.Exchange(ref _failedHits, 0);
    }
}

public sealed record RoutedConnection(string Target, string Action, string Rule, string? Process, bool Udp, long BytesUp,
    long BytesDown, string? Error = null);

public sealed class SocksRouterOptions
{
    public string ListenAddress { get; init; } = "127.0.0.1";
    public int ListenPort { get; init; } = 10808;
    public string? Username { get; init; }
    public string? Password { get; init; }
    public string UpstreamHost { get; init; } = "127.0.0.1";
    public int UpstreamPort { get; init; } = 10809;
    public bool EnableUdp { get; init; } = true;
    public Func<Core.Routing.RuleMatcher>? MatcherFactory { get; init; }
    public Func<Core.Models.RoutingSettings>? SettingsFactory { get; init; }
    public Func<bool>? NeedsProcessLookup { get; init; }

    /// <summary>Resolves the owner of accepted loopback connections for process-name rules. Null disables process lookup.</summary>
    public Core.Platform.IProcessResolver? ProcessResolver { get; init; }
}
