namespace TrustTunnel.Core.Models;

public enum LogLevel
{
    Trace = 0,
    Debug = 1,
    Info = 2,
    Warn = 3,
    Error = 4,
}

public sealed class LogEntry
{
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;
    public LogLevel Level { get; init; } = LogLevel.Info;
    public string Source { get; init; } = "app";
    public string Message { get; init; } = "";
    public string? Raw { get; init; }

    public override string ToString() =>
        $"{Timestamp:HH:mm:ss.fff} {Level.ToString().ToUpperInvariant(),-5} [{Source}] {Message}";
}

public enum ConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    Reconnecting,
    Disconnecting,
    Error,
}

public sealed class TrafficSnapshot
{
    public long BytesUp { get; init; }
    public long BytesDown { get; init; }
    public double SpeedUp { get; init; }
    public double SpeedDown { get; init; }
    public int ActiveConnections { get; init; }
    public long RuleHitsProxy { get; init; }
    public long RuleHitsDirect { get; init; }
    public long RuleHitsBlocked { get; init; }
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;
}

public sealed class ConnectionStatus
{
    public ConnectionState State { get; init; } = ConnectionState.Disconnected;
    public string Message { get; init; } = "";
    public string? Error { get; init; }
    public DateTimeOffset? ConnectedAt { get; init; }
    public ConnectionMode Mode { get; init; } = ConnectionMode.Proxy;
    public Guid? ProfileId { get; init; }
    public string ProfileName { get; init; } = "";
    public string Endpoint { get; init; } = "";
    public int LatencyMs { get; init; }
    public string ExternalIp { get; init; } = "";
    public bool IsElevated { get; init; }
    public int ActiveConnections { get; init; }
    public long RuleHitsProxy { get; init; }
    public long RuleHitsDirect { get; init; }
    public long RuleHitsBlocked { get; init; }
}
