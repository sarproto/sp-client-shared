using Saturn.Core.Models;
using Saturn.Core.Platform;
using Saturn.Core.Routing;
using Saturn.Core.Toml;
using Saturn.Core.Utils;
using Saturn.Engine;
using Saturn.Routing;

namespace Saturn.Desktop;

/// <summary>
/// One desktop connection attempt: writes the engine TOML, supervises saturn_client,
/// optionally starts the local mixed proxy router and maps engine events to <see cref="VpnSessionState"/>.
/// </summary>
public sealed class DesktopVpnSession(
    VpnSessionRequest request,
    IAppPaths paths,
    IEngineManager engineManager,
    IEnginePlatform enginePlatform,
    IProcessResolver processResolver,
    ITrafficMeter trafficMeter,
    IPrivilegeService privileges) : IVpnSession
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private EngineRunner? _engine;
    private SocksRouter? _router;
    private string? _configPath;
    private VpnSessionState _state = VpnSessionState.Stopped;
    private string? _lastError;
    private IReadOnlyList<string> _warnings = [];
    private long _tunBaseUp;
    private long _tunBaseDown;
    private bool _stopping;
    private bool _disposed;

    public VpnSessionState State => _state;
    public string? LastError => _lastError;
    public int ProcessId => _engine?.ProcessId ?? 0;
    public string? ConfigPath => _configPath;
    public IReadOnlyList<string> Warnings => _warnings;

    public VpnTrafficCounters Traffic
    {
        get
        {
            if (_router != null)
            {
                var stats = _router.Stats;
                return new VpnTrafficCounters
                {
                    BytesUp = stats.BytesUp,
                    BytesDown = stats.BytesDown,
                    ActiveConnections = (int)stats.Active,
                    RuleHitsProxy = stats.ProxyHits,
                    RuleHitsDirect = stats.DirectHits,
                    RuleHitsBlocked = stats.BlockedHits,
                    RttMs = _engine?.RttMs ?? 0,
                    ActiveTransport = _engine?.ActiveTransport ?? "",
                };
            }
            if (request.Mode == ConnectionMode.Tun)
            {
                var counters = trafficMeter.Read(request.Settings.TunDeviceName);
                return new VpnTrafficCounters
                {
                    BytesUp = Math.Max(0, _engine?.BytesUp > 0 ? _engine.BytesUp : counters.Sent - _tunBaseUp),
                    BytesDown = Math.Max(0, _engine?.BytesDown > 0 ? _engine.BytesDown : counters.Received - _tunBaseDown),
                    ActiveConnections = _engine?.ActiveStreams ?? 0,
                    RttMs = _engine?.RttMs ?? 0,
                    ActiveTransport = _engine?.ActiveTransport ?? "",
                };
            }
            return new VpnTrafficCounters();
        }
    }

    public event Action<VpnSessionState>? StateChanged;
    public event Action<int>? ProcessExited;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_state != VpnSessionState.Stopped) throw new InvalidOperationException("The session is already running");
            _stopping = false;
            _lastError = null;
            _warnings = [];
            SetState(VpnSessionState.Starting);

            var profile = request.Profile;
            var settings = request.Settings;
            var mode = request.Mode;

            if (mode == ConnectionMode.Tun && !privileges.IsElevated)
                throw new ElevationRequiredException($"--connect-profile \"{profile.Id}\" --mode tun");

            var engineInfo = engineManager.Find(settings.EnginePath)
                             ?? throw new BackendUnavailableException(
                                 "Saturn engine not found. Download the official client in Settings.");

            var vpnMode = "general";
            var exclusions = new List<string>();
            if (mode == ConnectionMode.Tun)
            {
                var plan = RoutingCompiler.Compile(request.Rules, request.Routing);
                vpnMode = plan.VpnMode;
                exclusions = plan.Exclusions;
                _warnings = plan.Warnings;
                foreach (var warning in plan.Warnings) AppLog.Warn("routing", warning);
            }

            var config = ClientConfigWriter.Build(profile, settings, mode, settings.EngineSocksPort,
                vpnMode, exclusions, includeDeviceKey: false);
            _configPath = Path.Combine(paths.Runtime, $"client-{profile.Id:N}.toml");
            AtomicFile.WriteAllText(_configPath, config.Toml);

            _engine = new EngineRunner(enginePlatform);
            _engine.StateChanged += OnEngineStateChanged;
            _engine.ProcessExited += OnEngineProcessExited;
            await _engine.StartAsync(engineInfo.ExecutablePath, _configPath, engineInfo.WorkingDirectory,
                profile.Endpoint.DevicePrivateKey, cancellationToken).ConfigureAwait(false);
            await _engine.WaitForReadyAsync(TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);

            if (mode == ConnectionMode.Proxy)
            {
                _router = new SocksRouter(new SocksRouterOptions
                {
                    ListenAddress = settings.AllowLanConnections ? "0.0.0.0" : "127.0.0.1",
                    ListenPort = settings.ProxyPort,
                    Username = settings.AllowLanConnections ? settings.RouterUsername : null,
                    Password = settings.AllowLanConnections ? settings.RouterPassword : null,
                    UpstreamHost = "127.0.0.1",
                    UpstreamPort = settings.EngineSocksPort,
                    EnableUdp = request.Routing.EnableUdp,
                    MatcherFactory = () => request.MatcherFactory?.Invoke() ?? new RuleMatcher(request.Rules, request.Routing),
                    NeedsProcessLookup = () => (request.RulesProvider?.Invoke() ?? request.Rules)
                        .Any(r => r.Enabled && r.Target == RuleTargetType.ProcessName),
                    ProcessResolver = processResolver,
                });
                _router.ConnectionRouted += OnConnectionRouted;
                await _router.StartAsync(cancellationToken).ConfigureAwait(false);
            }

            await WaitForConnectedAsync(TimeSpan.FromSeconds(50), cancellationToken).ConfigureAwait(false);

            if (mode == ConnectionMode.Tun)
            {
                var baseline = trafficMeter.Read(settings.TunDeviceName);
                _tunBaseUp = baseline.Sent;
                _tunBaseDown = baseline.Received;
            }
            else
            {
                _tunBaseUp = 0;
                _tunBaseDown = 0;
            }

            SetState(VpnSessionState.Connected);
        }
        catch (ElevationRequiredException)
        {
            await CleanupCoreAsync().ConfigureAwait(false);
            throw;
        }
        catch (BackendUnavailableException)
        {
            await CleanupCoreAsync().ConfigureAwait(false);
            throw;
        }
        catch (VpnSessionException)
        {
            await CleanupCoreAsync().ConfigureAwait(false);
            throw;
        }
        catch (OperationCanceledException)
        {
            await CleanupCoreAsync().ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            var message = _lastError ?? ex.Message;
            await CleanupCoreAsync().ConfigureAwait(false);
            throw new VpnSessionException(message, ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task WaitForConnectedAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (_state == VpnSessionState.Connected) return;
        if (_state == VpnSessionState.Failed)
            throw new VpnSessionException(_lastError ?? "The engine exited with an error");

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(VpnSessionState state)
        {
            if (state == VpnSessionState.Connected) tcs.TrySetResult(true);
            else if (state == VpnSessionState.Failed)
                tcs.TrySetException(new VpnSessionException(_lastError ?? "The engine exited with an error"));
        }

        StateChanged += Handler;
        try
        {
            // Re-check after subscribing: the engine may already have connected before this point.
            if (_state == VpnSessionState.Connected) tcs.TrySetResult(true);
            else if (_state == VpnSessionState.Failed)
                tcs.TrySetException(new VpnSessionException(_lastError ?? "The engine exited with an error"));
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeout);
            await tcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new VpnSessionException(_lastError ??
                "The server did not confirm the connection within 50 seconds. Check the address, SNI, certificate pin and device key.");
        }
        finally
        {
            StateChanged -= Handler;
        }
    }

    private void OnEngineStateChanged(EngineState state)
    {
        if (_stopping) return;
        switch (state)
        {
            case EngineState.Connected:
                SetState(VpnSessionState.Connected);
                break;
            case EngineState.Recovering:
                SetState(VpnSessionState.Recovering);
                break;
            case EngineState.WaitingForNetwork:
                SetState(VpnSessionState.WaitingForNetwork);
                break;
            case EngineState.Failed:
                if (_state is VpnSessionState.Starting or VpnSessionState.Ready or VpnSessionState.Connecting
                    or VpnSessionState.Connected or VpnSessionState.Recovering or VpnSessionState.WaitingForNetwork)
                {
                    _lastError ??= _engine?.LastError ?? "The engine exited with an error";
                    SetState(VpnSessionState.Failed);
                }
                break;
        }
    }

    private void OnEngineProcessExited(int exitCode)
    {
        if (_stopping) return;
        _lastError ??= _engine?.LastError ?? $"The engine exited (code {exitCode})";
        if (_state is not (VpnSessionState.Stopping or VpnSessionState.Stopped))
            SetState(VpnSessionState.Failed);
        ProcessExited?.Invoke(exitCode);
    }

    private void OnConnectionRouted(RoutedConnection connection)
    {
        // Individual connections are already logged by the router at debug level.
        if (connection.Error != null)
            AppLog.Warn("router", $"{connection.Target}: {connection.Error}");
    }

    public async Task StopAsync(TimeSpan? timeout = null)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_state is VpnSessionState.Stopped or VpnSessionState.Stopping) return;
            _stopping = true;
            SetState(VpnSessionState.Stopping);
            await CleanupCoreAsync(timeout).ConfigureAwait(false);
            SetState(VpnSessionState.Stopped);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task CleanupCoreAsync(TimeSpan? timeout = null)
    {
        _stopping = true;
        if (_router != null)
        {
            var router = _router;
            _router = null;
            router.ConnectionRouted -= OnConnectionRouted;
            try { await router.StopAsync().ConfigureAwait(false); } catch { /* ignore */ }
            try { await router.DisposeAsync().ConfigureAwait(false); } catch { /* ignore */ }
        }

        if (_engine != null)
        {
            var engine = _engine;
            _engine = null;
            engine.StateChanged -= OnEngineStateChanged;
            engine.ProcessExited -= OnEngineProcessExited;
            try { await engine.StopAsync(timeout ?? TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { /* ignore */ }
            try { await engine.DisposeAsync().ConfigureAwait(false); } catch { /* ignore */ }
        }

        if (_configPath != null)
        {
            try { if (File.Exists(_configPath)) File.Delete(_configPath); } catch { /* ignore */ }
            _configPath = null;
        }
        _state = VpnSessionState.Stopped;
    }

    private void SetState(VpnSessionState state)
    {
        if (_state == state) return;
        _state = state;
        try { StateChanged?.Invoke(state); } catch { /* listeners must not break the session */ }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        try { await StopAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { /* ignore */ }
        _gate.Dispose();
    }
}
