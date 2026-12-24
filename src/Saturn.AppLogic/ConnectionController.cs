using System.Net.NetworkInformation;
using Saturn.Core.Models;
using Saturn.Core.Persistence;
using Saturn.Core.Platform;
using Saturn.Core.State;
using Saturn.Core.Subscriptions;
using Saturn.Core.Utils;

namespace Saturn.AppLogic;

public sealed class ConnectionException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Portable connection orchestrator. It knows nothing about WPF, Windows APIs or the concrete
/// engine process: every platform-specific operation goes through the contracts in
/// <see cref="Saturn.Core.Platform"/>.
/// </summary>
public sealed class ConnectionController : IAsyncDisposable
{
    private readonly AppState _state;
    private readonly IVpnBackend _backend;
    private readonly IAppPaths _paths;
    private readonly ISystemProxy _systemProxy;
    private readonly IPrivilegeService _privileges;
    private readonly INetworkProbe _networkProbe;
    private readonly IUiDispatcher _dispatcher;
    private readonly RuntimeStateStore _runtime;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _statusGate = new();
    private IVpnSession? _session;
    private SystemProxySnapshot? _proxySnapshot;
    private CancellationTokenSource? _sessionCts;
    private CancellationTokenSource? _userCancelCts;
    private Timer? _statsTimer;
    private Timer? _pingTimer;
    private ConnectionState _connectionState = ConnectionState.Disconnected;
    private string _message = "Disconnected";
    private string? _error;
    private DateTimeOffset? _connectedAt;
    private int _latency;
    private string _externalIp = "";
    private ConnectionMode _mode = ConnectionMode.Proxy;
    private Profile? _currentProfile;
    private volatile bool _userStopping;
    private volatile bool _suppressSessionEvents;
    private volatile bool _sessionReady;
    private long _connectionGeneration;
    private int _postConnectStarted;
    private int _reconnectAttempts;
    private CancellationTokenSource? _postConnectCts;
    private long _lastUp;
    private long _lastDown;
    private DateTimeOffset _lastStatsAt = DateTimeOffset.Now;
    private double _smoothUp;
    private double _smoothDown;
    private TrafficSnapshot _traffic = new();
    private bool _disposed;

    public ConnectionController(
        AppState state,
        IVpnBackend backend,
        IAppPaths paths,
        ISystemProxy systemProxy,
        IPrivilegeService privileges,
        INetworkProbe networkProbe,
        IUiDispatcher dispatcher)
    {
        _state = state;
        _backend = backend;
        _paths = paths;
        _systemProxy = systemProxy;
        _privileges = privileges;
        _networkProbe = networkProbe;
        _dispatcher = dispatcher;
        _runtime = new RuntimeStateStore(paths);
    }

    public ConnectionState State => _connectionState;
    public Profile? CurrentProfile => _currentProfile;
    public ConnectionMode Mode => _mode;
    public DateTimeOffset? ConnectedAt => _connectedAt;
    public TrafficSnapshot Traffic => _traffic;
    public IVpnSession? Session => _session;
    public IReadOnlyList<string> LastWarnings { get; private set; } = [];

    public event Action<ConnectionStatus>? StatusChanged;
    public event Action<TrafficSnapshot>? TrafficUpdated;

    public ConnectionStatus GetStatus()
    {
        lock (_statusGate)
        {
            return new ConnectionStatus
            {
                State = _connectionState,
                Message = _message,
                Error = _error,
                ConnectedAt = _connectedAt,
                Mode = _mode,
                ProfileId = _currentProfile?.Id,
                ProfileName = _currentProfile?.Name ?? "",
                Endpoint = _currentProfile?.Endpoint.DisplayHost ?? "",
                LatencyMs = _latency,
                ExternalIp = _externalIp,
                IsElevated = _privileges.IsElevated,
                ActiveConnections = _traffic.ActiveConnections,
                RuleHitsProxy = _traffic.RuleHitsProxy,
                RuleHitsDirect = _traffic.RuleHitsDirect,
                RuleHitsBlocked = _traffic.RuleHitsBlocked,
            };
        }
    }

    private void RaiseStatus()
    {
        try { StatusChanged?.Invoke(GetStatus()); } catch { /* ignore */ }
    }

    private void SetState(ConnectionState state, string message, string? error = null)
    {
        lock (_statusGate)
        {
            _connectionState = state;
            _message = message;
            _error = error;
            if (state == ConnectionState.Connected) _connectedAt ??= DateTimeOffset.Now;
            else if (state is ConnectionState.Disconnected or ConnectionState.Error) _connectedAt = null;
        }
        RaiseStatus();
    }

    /// <summary>Restores the system proxy and kills engine processes left behind by a crashed run.</summary>
    public void RecoverStaleSession()
    {
        try
        {
            var runtime = _runtime.Load();
            if (!runtime.IsConnected) return;
            AppLog.Warn("app", "Found an unfinished connection from the previous session, cleaning up");
            if (_systemProxy.IsSupported)
            {
                if (runtime.ProxySnapshot != null) _systemProxy.Restore(runtime.ProxySnapshot);
                else if (runtime.Mode == ConnectionMode.Proxy &&
                         _systemProxy.IsOurProxyActive($"127.0.0.1:{_state.Settings.ProxyPort}"))
                    _systemProxy.Disable();
            }
            _backend.RecoverStaleProcesses(_state.Settings);
            _runtime.Clear();
        }
        catch (Exception ex)
        {
            AppLog.Warn("app", "Failed to clean up the previous session: " + ex.Message);
        }
    }

    public async Task ConnectAsync(Profile profile, ConnectionMode mode, bool isReconnect = false,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var effectiveMode = _backend.SupportsProxyMode ? mode : ConnectionMode.Tun;
            if (_connectionState is ConnectionState.Connected or ConnectionState.Connecting or ConnectionState.Reconnecting)
                await DisconnectCoreAsync("Switching server", restoreProxy: !isReconnect).ConfigureAwait(false);

            Interlocked.Increment(ref _connectionGeneration);
            _userStopping = false;
            _suppressSessionEvents = false;
            _sessionReady = false;
            _postConnectStarted = 0;
            if (!isReconnect) _reconnectAttempts = 0;
            _userCancelCts?.Dispose();
            _userCancelCts = new CancellationTokenSource();
            _currentProfile = profile.Clone();
            _mode = effectiveMode;
            _latency = 0;
            _externalIp = "";
            _traffic = new TrafficSnapshot();
            _lastUp = _lastDown = 0;
            _smoothUp = _smoothDown = 0;
            _lastStatsAt = DateTimeOffset.Now;
            LastWarnings = [];
            SetState(ConnectionState.Connecting, "Preparing…");

            if (_currentProfile.Endpoint.DevicePrivateKey.Length == 0)
                _currentProfile.Endpoint.DevicePrivateKey = profile.Endpoint.DevicePrivateKey;

            var subscriptionUpdated = false;
            if (!_currentProfile.Endpoint.HasStaticConnectionParameters)
            {
                if (string.IsNullOrWhiteSpace(_currentProfile.Endpoint.SubscriptionUrl))
                    throw new ConnectionException("The profile has no server address or subscription");
                SetState(ConnectionState.Connecting, "Loading subscription…");
                await RefreshSubscriptionInternalAsync(_currentProfile, useProxy: false, cancellationToken)
                    .ConfigureAwait(false);
                subscriptionUpdated = true;
            }

            if (effectiveMode == ConnectionMode.Proxy)
            {
                EnsurePortAvailable(_state.Settings.ProxyPort, "the SOCKS router");
                EnsurePortAvailable(_state.Settings.EngineSocksPort, "the local SOCKS engine");
            }

            var request = new VpnSessionRequest
            {
                Profile = _currentProfile,
                Settings = _state.Settings.Clone(),
                Mode = effectiveMode,
                Rules = _state.Rules.Select(r => r.Clone()).ToList(),
                Routing = _state.Routing.Clone(),
                MatcherFactory = () => _state.CreateMatcher(),
                RulesProvider = () => _state.Rules.ToArray(),
            };

            _sessionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken,
                _userCancelCts.Token);

            SetState(ConnectionState.Connecting, "Starting Saturn engine…");
            _session = _backend.CreateSession(request);
            _session.StateChanged += OnSessionStateChanged;
            _session.ProcessExited += OnSessionExited;

            await _session.StartAsync(_sessionCts.Token).ConfigureAwait(false);
            LastWarnings = _session.Warnings;

            _connectedAt = DateTimeOffset.Now;
            _reconnectAttempts = 0;

            if (effectiveMode == ConnectionMode.Proxy && _state.Settings.EnableSystemProxy && _systemProxy.IsSupported)
            {
                _proxySnapshot ??= _systemProxy.Capture();
                _systemProxy.Enable($"127.0.0.1:{_state.Settings.ProxyPort}");
                AppLog.Info("app", "System proxy enabled on 127.0.0.1:" + _state.Settings.ProxyPort);
            }

            _sessionReady = true;
            SetState(ConnectionState.Connected, "Connected");
            AppLog.Info("app", $"Connected to {_currentProfile.Name} ({_currentProfile.Endpoint.DisplayHost})");
            var refreshedEndpoint = subscriptionUpdated ? _currentProfile.Endpoint.Clone() : null;
            var refreshedName = subscriptionUpdated ? _currentProfile.Name : null;
            await _dispatcher.InvokeAsync(() =>
            {
                if (refreshedEndpoint != null)
                {
                    profile.Endpoint = refreshedEndpoint;
                    if (!string.IsNullOrWhiteSpace(refreshedName)) profile.Name = refreshedName;
                    profile.UpdatedAt = DateTimeOffset.Now;
                }
                _state.SelectProfile(profile);
                _state.SaveProfiles();
            }).ConfigureAwait(false);
            SaveRuntimeState(_session.ConfigPath ?? "", connected: true);
            StartTimers();
            _postConnectCts?.Dispose();
            _postConnectCts = new CancellationTokenSource();
            _ = RunPostConnectOnceAsync(_postConnectCts.Token);
        }
        catch (ElevationRequiredException)
        {
            await CleanupAsync(restoreProxy: true).ConfigureAwait(false);
            SetState(ConnectionState.Disconnected, "Administrator rights required");
            throw;
        }
        catch (BackendUnavailableException ex)
        {
            await CleanupAsync(restoreProxy: true).ConfigureAwait(false);
            SetState(ConnectionState.Error, "Connection error", ex.Message);
            throw;
        }
        catch (ConnectionException ex)
        {
            AppLog.Error("app", "Failed to connect: " + ex.Message);
            await CleanupAsync(restoreProxy: true).ConfigureAwait(false);
            SetState(ConnectionState.Error, "Connection error", ex.Message);
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested ||
                                                  _userCancelCts?.IsCancellationRequested == true)
        {
            await CleanupAsync(restoreProxy: true).ConfigureAwait(false);
            SetState(ConnectionState.Disconnected, "Disconnected");
        }
        catch (Exception ex)
        {
            var message = ex.Message;
            AppLog.Error("app", "Failed to connect: " + message);
            await CleanupAsync(restoreProxy: true).ConfigureAwait(false);
            SetState(ConnectionState.Error, "Connection error", message);
            throw new ConnectionException(message, ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    private void OnSessionStateChanged(VpnSessionState state)
    {
        if (_userStopping || _suppressSessionEvents) return;
        switch (state)
        {
            case VpnSessionState.Connected:
                if (!_sessionReady) return;
                if (_connectionState != ConnectionState.Connected)
                {
                    _connectedAt ??= DateTimeOffset.Now;
                    SetState(ConnectionState.Connected, "Connected");
                    var ct = _postConnectCts?.Token ?? CancellationToken.None;
                    _ = RunPostConnectOnceAsync(ct);
                }
                break;
            case VpnSessionState.Recovering:
                if (_connectionState != ConnectionState.Disconnected)
                    SetState(ConnectionState.Reconnecting, "Recovering connection…");
                break;
            case VpnSessionState.WaitingForNetwork:
                SetState(ConnectionState.Reconnecting, "Waiting for network…");
                break;
            case VpnSessionState.Failed:
                if (_connectionState is ConnectionState.Connected or ConnectionState.Reconnecting)
                    _ = HandleUnexpectedDisconnectAsync(_session?.LastError ?? "Connection lost");
                break;
        }
    }

    private void OnSessionExited(int exitCode)
    {
        if (_userStopping || _suppressSessionEvents) return;
        if (_connectionState is ConnectionState.Connected or ConnectionState.Reconnecting)
            _ = HandleUnexpectedDisconnectAsync(_session?.LastError ?? $"The engine exited (code {exitCode})");
    }

    private async Task HandleUnexpectedDisconnectAsync(string error)
    {
        if (_disposed || _suppressSessionEvents) return;
        Profile? profile;
        ConnectionMode mode;
        bool keepKillSwitch;
        long generation;

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed || _suppressSessionEvents || _userStopping) return;
            AppLog.Warn("app", "Connection lost: " + error);
            profile = _currentProfile;
            mode = _mode;
            generation = Interlocked.Read(ref _connectionGeneration);
            keepKillSwitch = _state.Settings.KillSwitch && mode == ConnectionMode.Proxy;
            _suppressSessionEvents = true;
            await CleanupAsync(restoreProxy: !keepKillSwitch).ConfigureAwait(false);
            if (keepKillSwitch)
            {
                _runtime.Save(new RuntimeState
                {
                    IsConnected = true,
                    ProfileId = profile?.Id,
                    Mode = mode,
                    ProxySnapshot = _proxySnapshot,
                    ConnectedAt = _connectedAt,
                });
            }
            SetState(ConnectionState.Error, "Connection lost", error);
            if (!_state.Settings.AutoReconnect || profile == null || _reconnectAttempts >= 5) return;

            _reconnectAttempts++;
            SetState(ConnectionState.Reconnecting, $"Reconnecting ({_reconnectAttempts}/5)…");
        }
        finally
        {
            _gate.Release();
        }

        await Task.Delay(TimeSpan.FromSeconds(Math.Min(2 * _reconnectAttempts, 8))).ConfigureAwait(false);
        if (_disposed || _userStopping || Interlocked.Read(ref _connectionGeneration) != generation) return;
        try
        {
            await ConnectAsync(profile, mode, isReconnect: true).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLog.Warn("app", "Reconnect failed: " + ex.Message);
        }
    }

    private async Task RunPostConnectOnceAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _postConnectStarted, 1) == 1) return;
        await PostConnectAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task PostConnectAsync(CancellationToken cancellationToken)
    {
        try
        {
            var profile = _currentProfile;
            if (profile == null || cancellationToken.IsCancellationRequested) return;
            var (host, port) = profile.Endpoint.ParsePrimaryAddress();
            var ping = await _networkProbe.TcpPingAsync(host, port, 4000, cancellationToken).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested) return;
            if (ping >= 0)
            {
                lock (_statusGate) _latency = ping;
                _state.PingCache[profile.Id] = ping;
            }
            if (_state.Settings.DetectExternalIp)
            {
                var proxy = _mode == ConnectionMode.Proxy && _backend.SupportsProxyMode
                    ? $"127.0.0.1:{_state.Settings.ProxyPort}"
                    : null;
                var ip = await _networkProbe.GetExternalIpAsync(proxy, cancellationToken).ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested) return;
                lock (_statusGate) _externalIp = ip;
            }
            RaiseStatus();
            if (!cancellationToken.IsCancellationRequested)
                StartPingTimer();
        }
        catch (OperationCanceledException)
        {
            // Disconnected during post-connect checks.
        }
        catch (Exception ex)
        {
            AppLog.Debug("app", "Post-connect: " + ex.Message);
        }
    }

    private void StartTimers()
    {
        _statsTimer?.Dispose();
        _lastStatsAt = DateTimeOffset.Now;
        _statsTimer = new Timer(_ => CollectTraffic(), null, 250, 1000);
    }

    private void StartPingTimer()
    {
        _pingTimer?.Dispose();
        _pingTimer = new Timer(_ =>
        {
            _ = PingAsync().ContinueWith(t =>
                AppLog.Debug("app", "Ping error: " + t.Exception?.GetBaseException().Message),
                TaskContinuationOptions.OnlyOnFaulted);
        }, null, 30000, 30000);
    }

    private async Task PingAsync()
    {
        var profile = _currentProfile;
        if (profile == null || _connectionState != ConnectionState.Connected) return;
        var (host, port) = profile.Endpoint.ParsePrimaryAddress();
        var ping = await _networkProbe.TcpPingAsync(host, port, 4000).ConfigureAwait(false);
        if (ping < 0) return;
        lock (_statusGate) _latency = ping;
        _state.PingCache[profile.Id] = ping;
        RaiseStatus();
    }

    private void CollectTraffic()
    {
        try
        {
            if (_connectionState is not (ConnectionState.Connected or ConnectionState.Reconnecting)) return;
            var session = _session;
            var counters = session?.Traffic ?? new VpnTrafficCounters();
            var up = counters.BytesUp;
            var down = counters.BytesDown;
            if (counters.RttMs > 0)
            {
                lock (_statusGate) _latency = counters.RttMs;
            }

            var now = DateTimeOffset.Now;
            var elapsed = Math.Max(0.2, (now - _lastStatsAt).TotalSeconds);
            var deltaUp = Math.Max(0, up - _lastUp);
            var deltaDown = Math.Max(0, down - _lastDown);
            _lastUp = up;
            _lastDown = down;
            _lastStatsAt = now;
            _smoothUp = _smoothUp * 0.65 + deltaUp / elapsed * 0.35;
            _smoothDown = _smoothDown * 0.65 + deltaDown / elapsed * 0.35;

            _traffic = new TrafficSnapshot
            {
                BytesUp = up,
                BytesDown = down,
                SpeedUp = _smoothUp,
                SpeedDown = _smoothDown,
                ActiveConnections = counters.ActiveConnections,
                RuleHitsProxy = counters.RuleHitsProxy,
                RuleHitsDirect = counters.RuleHitsDirect,
                RuleHitsBlocked = counters.RuleHitsBlocked,
            };
            TrafficUpdated?.Invoke(_traffic);
        }
        catch (Exception ex)
        {
            AppLog.Debug("app", "Stats collection: " + ex.Message);
        }
    }

    public async Task DisconnectAsync()
    {
        if (_connectionState is ConnectionState.Connecting or ConnectionState.Reconnecting)
        {
            try { _userCancelCts?.Cancel(); } catch { /* ignore */ }
        }
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await DisconnectCoreAsync("Disconnecting").ConfigureAwait(false);
            SetState(ConnectionState.Disconnected, "Disconnected");
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task DisconnectCoreAsync(string reason, bool restoreProxy = true)
    {
        _userStopping = true;
        _suppressSessionEvents = true;
        Interlocked.Increment(ref _connectionGeneration);
        SetState(ConnectionState.Disconnecting, reason + "…");
        await CleanupAsync(restoreProxy: restoreProxy).ConfigureAwait(false);
        _currentProfile = null;
        _connectedAt = null;
        _traffic = new TrafficSnapshot();
        LastWarnings = [];
        AppLog.Info("app", "Disconnected");
    }

    private async Task CleanupAsync(bool restoreProxy)
    {
        _suppressSessionEvents = true;
        _sessionReady = false;
        _statsTimer?.Dispose();
        _statsTimer = null;
        _pingTimer?.Dispose();
        _pingTimer = null;
        try { _postConnectCts?.Cancel(); } catch { /* ignore */ }
        try { _postConnectCts?.Dispose(); } catch { /* ignore */ }
        _postConnectCts = null;
        try { _sessionCts?.Cancel(); } catch { /* ignore */ }

        if (_session != null)
        {
            var session = _session;
            _session = null;
            session.StateChanged -= OnSessionStateChanged;
            session.ProcessExited -= OnSessionExited;
            try { await session.StopAsync().ConfigureAwait(false); } catch { /* ignore */ }
            try { await session.DisposeAsync().ConfigureAwait(false); } catch { /* ignore */ }
        }

        if (_systemProxy.IsSupported)
        {
            if (restoreProxy && _proxySnapshot != null)
            {
                try
                {
                    _systemProxy.Restore(_proxySnapshot);
                    AppLog.Info("app", "System proxy restored");
                }
                catch (Exception ex)
                {
                    AppLog.Warn("app", "Failed to restore the system proxy: " + ex.Message);
                }
                _proxySnapshot = null;
            }
            else if (restoreProxy && _systemProxy.IsOurProxyActive($"127.0.0.1:{_state.Settings.ProxyPort}"))
            {
                try { _systemProxy.Disable(); } catch { /* ignore */ }
            }
        }

        try { _sessionCts?.Dispose(); } catch { /* ignore */ }
        _sessionCts = null;
        try { _userCancelCts?.Dispose(); } catch { /* ignore */ }
        _userCancelCts = null;
        _runtime.Clear();
    }

    private void SaveRuntimeState(string configPath, bool connected)
    {
        _runtime.Save(new RuntimeState
        {
            IsConnected = connected,
            ProfileId = _currentProfile?.Id,
            Mode = _mode,
            ProxySnapshot = _proxySnapshot,
            ConfigPath = configPath,
            ConnectedAt = _connectedAt,
        });
    }

    private static void EnsurePortAvailable(int port, string what)
    {
        if (port is < 1 or > 65535) throw new ConnectionException($"Invalid port for {what}: {port}");
        try
        {
            var listeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
            if (listeners.Any(endpoint => endpoint.Port == port))
                throw new ConnectionException($"Port {port} is already in use. Choose another port for {what} in Settings.");
        }
        catch (ConnectionException) { throw; }
        catch (Exception ex)
        {
            AppLog.Debug("app", "Port check: " + ex.Message);
        }
    }

    public async Task<SubscriptionRefreshResult> RefreshSubscriptionAsync(Profile profile,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var useProxy = _connectionState == ConnectionState.Connected && _mode == ConnectionMode.Proxy && _backend.SupportsProxyMode;
            var proxy = useProxy ? $"socks5://127.0.0.1:{_state.Settings.EngineSocksPort}" : null;
            var result = await SubscriptionClient.FetchAsync(profile.Endpoint.SubscriptionUrl, profile.Endpoint,
                proxy, cancellationToken).ConfigureAwait(false);
            await _dispatcher.InvokeAsync(() =>
            {
                profile.Endpoint = result.Endpoint;
                if (!string.IsNullOrWhiteSpace(result.ServerName))
                {
                    // Keep the user's explicit name if it differs from the old hostname.
                    if (string.IsNullOrWhiteSpace(profile.Name) ||
                        profile.Name == profile.Endpoint.Hostname ||
                        profile.Name == "Subscription")
                        profile.Name = result.ServerName!;
                }
                profile.UpdatedAt = DateTimeOffset.Now;
                _state.SaveProfiles();
            }).ConfigureAwait(false);
            AppLog.Info("subscription", $"Subscription updated: {profile.Name}");
            RaiseStatus();
            return new SubscriptionRefreshResult(true, "Subscription updated", profile);
        }
        catch (SubscriptionException ex)
        {
            AppLog.Warn("subscription", ex.Message);
            return new SubscriptionRefreshResult(false, ex.Message, profile);
        }
        catch (Exception ex)
        {
            AppLog.Warn("subscription", "Failed to update the subscription: " + ex.Message);
            return new SubscriptionRefreshResult(false, ex.Message, profile);
        }
    }

    private async Task RefreshSubscriptionInternalAsync(Profile profile, bool useProxy, CancellationToken ct)
    {
        var proxy = useProxy ? $"socks5://127.0.0.1:{_state.Settings.EngineSocksPort}" : null;
        var result = await SubscriptionClient.FetchAsync(profile.Endpoint.SubscriptionUrl, profile.Endpoint,
            proxy, ct).ConfigureAwait(false);
        profile.Endpoint = result.Endpoint;
        if (!string.IsNullOrWhiteSpace(result.ServerName) &&
            (string.IsNullOrWhiteSpace(profile.Name) || profile.Name == "Subscription"))
            profile.Name = result.ServerName!;
    }

    public async Task<int> PingProfileAsync(Profile profile, CancellationToken cancellationToken = default)
    {
        var (host, port) = profile.Endpoint.ParsePrimaryAddress();
        var ping = await _networkProbe.TcpPingAsync(host, port, 4000, cancellationToken).ConfigureAwait(false);
        if (ping >= 0) _state.PingCache[profile.Id] = ping;
        return ping;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        try { await DisconnectAsync().ConfigureAwait(false); } catch { /* ignore */ }
        _gate.Dispose();
    }
}

public sealed record SubscriptionRefreshResult(bool Success, string Message, Profile Profile);
