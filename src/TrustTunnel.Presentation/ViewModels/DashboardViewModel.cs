using TrustTunnel.AppLogic;
using TrustTunnel.Core.Models;
using TrustTunnel.Core.Platform;
using TrustTunnel.Core.State;
using TrustTunnel.Core.Utils;
using TrustTunnel.Presentation.Services;

namespace TrustTunnel.Presentation.ViewModels;

public sealed class DashboardViewModel : ObservableObject, IDisposable
{
    private readonly PresentationServices _services;
    private readonly AppState _state;
    private readonly ConnectionController _connection;
    private readonly IDialogService _dialogs;
    private readonly IUiDispatcher _dispatcher;
    private readonly Action<string> _navigate;
    private readonly Timer _uiTimer;
    private readonly List<double> _downloadPoints = [];
    private readonly List<double> _uploadPoints = [];
    private int _latency;
    private string _externalIp = "";
    private bool _subscribed;

    public DashboardViewModel(PresentationServices services, Action<string> navigate)
    {
        _services = services;
        _state = services.State;
        _connection = services.Connection;
        _dialogs = services.Dialogs;
        _dispatcher = services.Dispatcher;
        _navigate = navigate;
        ToggleConnectionCommand = new AsyncRelayCommand(ToggleConnectionAsync, () => HasProfile);
        ConnectSelectedCommand = new AsyncRelayCommand(() => ConnectProfileAsync(CurrentProfile!), () => HasProfile);
        RefreshIpCommand = new AsyncRelayCommand(RefreshExternalIpAsync);
        PingCommand = new AsyncRelayCommand(PingAsync);
        OpenServersCommand = new RelayCommand(() => _navigate("servers"));
        OpenRoutingCommand = new RelayCommand(() => _navigate("routing"));
        SetModeCommand = new AsyncRelayCommand(async parameter =>
        {
            if (parameter is ConnectionMode mode) await ChangeModeAsync(mode);
        });
        SelectProfileCommand = new RelayCommand(parameter =>
        {
            if (parameter is Profile profile)
            {
                _state.SelectProfile(profile);
                RaiseProfile();
            }
        });
        _uiTimer = new Timer(_ => _dispatcher.Post(UpdateTime), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        Subscribe();
        UpdateInitial();
    }

    public ConnectionController Connection => _connection;
    public ObservableCollection<Profile> Profiles => _state.Profiles;

    public AsyncRelayCommand ToggleConnectionCommand { get; }
    public AsyncRelayCommand ConnectSelectedCommand { get; }
    public AsyncRelayCommand RefreshIpCommand { get; }
    public AsyncRelayCommand PingCommand { get; }
    public RelayCommand OpenServersCommand { get; }
    public RelayCommand OpenRoutingCommand { get; }
    public AsyncRelayCommand SetModeCommand { get; }
    public RelayCommand SelectProfileCommand { get; }

    public Profile? CurrentProfile => _state.SelectedProfile;
    public bool HasProfile => CurrentProfile != null;
    public string CurrentName => CurrentProfile?.Name ?? "No server selected";
    public string CurrentHost => CurrentProfile?.Subtitle ?? "Add a server or subscription";
    public string HeroTitle => HasProfile ? FriendlyStatusTitle : UiContract.Texts.AddServer;
    public string HeroHint => HasProfile ? FriendlyStatusHint : UiContract.Texts.AddServerHint;
    public string CurrentInitial => CurrentProfile?.Name is { Length: > 0 } name ? name[..1].ToUpperInvariant() : "T";
    public string ProtocolText => CurrentProfile?.ProtocolBadge ?? "—";
    public string ModeText => _state.Settings.Mode == ConnectionMode.Tun ? "TUN · all traffic" : "Proxy · rules";
    public string ModeShortText => _state.Settings.Mode == ConnectionMode.Tun ? "TUN" : "PROXY";

    public bool IsTunMode
    {
        get => _state.Settings.Mode == ConnectionMode.Tun;
        set
        {
            if (value) SetModeCommand.Execute(ConnectionMode.Tun);
            OnPropertyChanged();
        }
    }

    public bool IsProxyMode
    {
        get => _state.Settings.Mode == ConnectionMode.Proxy;
        set
        {
            if (value) SetModeCommand.Execute(ConnectionMode.Proxy);
            OnPropertyChanged();
        }
    }

    public ConnectionState State => _connection.State;
    public bool IsConnected => _connection.State == ConnectionState.Connected;
    public bool IsBusy => _connection.State is ConnectionState.Connecting or ConnectionState.Reconnecting
        or ConnectionState.Disconnecting;
    public bool IsDisconnected => _connection.State is ConnectionState.Disconnected or ConnectionState.Error;
    public bool CanToggle => HasProfile && !(IsBusy && _connection.State != ConnectionState.Reconnecting);

    public string ConnectLabel => _connection.State switch
    {
        ConnectionState.Connected => "Disconnect",
        ConnectionState.Connecting => "Cancel",
        ConnectionState.Reconnecting => "Cancel",
        ConnectionState.Disconnecting => "Disconnecting…",
        _ => "Connect",
    };

    public string StatusTitle => _connection.State switch
    {
        ConnectionState.Connected => "Connected",
        ConnectionState.Connecting => "Connecting…",
        ConnectionState.Reconnecting => "Reconnecting…",
        ConnectionState.Disconnecting => "Disconnecting…",
        ConnectionState.Error => "Error",
        _ => "Not connected",
    };

    public string StatusSubtitle
    {
        get
        {
            var status = _connection.GetStatus();
            return _connection.State switch
            {
                ConnectionState.Connected =>
                    $"{_connection.Mode switch { ConnectionMode.Tun => "All traffic is protected", _ => "Routing rules are active" }} · {CurrentName}",
                ConnectionState.Error => status.Error ?? "Failed to connect",
                ConnectionState.Disconnected => HasProfile
                    ? "Ready for a secure connection"
                    : "Add a server to get started",
                _ => status.Message,
            };
        }
    }

    public string StatusSubtitleSimple
    {
        get
        {
            var status = _connection.GetStatus();
            return _connection.State switch
            {
                ConnectionState.Connected => "Connection is protected",
                ConnectionState.Error => status.Error ?? "Failed to connect",
                ConnectionState.Disconnected => HasProfile ? "Ready to connect" : "Add a server to get started",
                _ => status.Message,
            };
        }
    }

    public bool IsProtected => _connection.State == ConnectionState.Connected;
    public bool IsIdle => _connection.State == ConnectionState.Disconnected;
    public bool HasError => _connection.State == ConnectionState.Error;

    public string FriendlyConnectLabel => _connection.State switch
    {
        ConnectionState.Connected => "Turn Off",
        ConnectionState.Connecting => "Cancel",
        ConnectionState.Reconnecting => "Cancel",
        ConnectionState.Disconnecting => "Turning off…",
        ConnectionState.Error => "Try Again",
        _ => "Turn On",
    };

    public string FriendlyStatusTitle => _connection.State switch
    {
        ConnectionState.Connected => "You're protected!",
        ConnectionState.Connecting => "Turning on safety…",
        ConnectionState.Reconnecting => "Reconnecting…",
        ConnectionState.Disconnecting => "Turning off…",
        ConnectionState.Error => "Couldn't connect",
        _ => HasProfile ? "Not protected" : "Welcome!",
    };

    public string FriendlyStatusHint
    {
        get
        {
            var status = _connection.GetStatus();
            return _connection.State switch
            {
                ConnectionState.Connected => "Your internet is safe and private",
                ConnectionState.Connecting => "This only takes a few seconds",
                ConnectionState.Reconnecting => "Bringing your protection back",
                ConnectionState.Disconnecting => "Wrapping up safely…",
                ConnectionState.Error => Humanize.FriendlyError(status.Error),
                _ => HasProfile
                    ? "Tap the big button to stay safe"
                    : "Add a server link to get started",
            };
        }
    }

    public string FriendlyModeTitle => _state.Settings.Mode == ConnectionMode.Tun ? "Whole Device" : "Apps & Web";
    public string FriendlyModeHint => _state.Settings.Mode == ConnectionMode.Tun
        ? "Protects all apps & games"
        : "Best for browsers & everyday apps";

    public int PingMs => _latency;
    public string PingQuality => Humanize.PingQuality(_latency);
    public string PingQualityText => Humanize.PingLabel(_latency);
    public bool HasSessionMetrics => IsConnected || _latency > 0 || !string.IsNullOrWhiteSpace(_externalIp);

    public string SessionInfo => IsConnected
        ? (LatencyText == "—" ? SessionTime : $"{SessionTime} · {LatencyText}")
        : "";

    public string SessionTime
    {
        get
        {
            var since = _connection.ConnectedAt;
            return since == null || !IsConnected ? "00:00" : Humanize.Duration(DateTimeOffset.Now - since.Value);
        }
    }

    public string SpeedDown => Humanize.Speed(_connection.Traffic.SpeedDown);
    public string SpeedUp => Humanize.Speed(_connection.Traffic.SpeedUp);
    public string TotalDown => Humanize.Bytes(_connection.Traffic.BytesDown);
    public string TotalUp => Humanize.Bytes(_connection.Traffic.BytesUp);
    public string LatencyText => _latency > 0 ? $"{_latency} ms" : "—";
    public string ExternalIp => string.IsNullOrWhiteSpace(_externalIp) ? "—" : _externalIp;
    public string ActiveConnections => _connection.Traffic.ActiveConnections.ToString();
    public string RuleHitsProxy => _connection.Traffic.RuleHitsProxy.ToString();
    public string RuleHitsDirect => _connection.Traffic.RuleHitsDirect.ToString();
    public string RuleHitsBlocked => _connection.Traffic.RuleHitsBlocked.ToString();
    public string SessionMode => _connection.Mode == ConnectionMode.Tun ? "TUN" : "PROXY";

    public IList<double> DownloadPoints => _downloadPoints.ToArray();
    public IList<double> UploadPoints => _uploadPoints.ToArray();
    public string PeakSpeed => Humanize.Speed(_downloadPoints.Count == 0 ? 0 : _downloadPoints.Max() * 1024);
    public bool HasTraffic => _downloadPoints.Any(value => value > 0);

    public void NotifyProfileChanged()
    {
        RaiseProfile();
    }

    private void Subscribe()
    {
        if (_subscribed) return;
        _subscribed = true;
        _connection.StatusChanged += status => _dispatcher.Post(() =>
        {
            if (status.State == ConnectionState.Connected)
            {
                _latency = status.LatencyMs;
                _externalIp = status.ExternalIp;
            }
            Raise(nameof(State), nameof(IsConnected), nameof(IsProtected), nameof(IsIdle), nameof(HasError),
                nameof(IsBusy), nameof(IsDisconnected), nameof(CanToggle),
                nameof(ConnectLabel), nameof(FriendlyConnectLabel),
                nameof(StatusTitle), nameof(FriendlyStatusTitle),
                nameof(StatusSubtitle), nameof(StatusSubtitleSimple), nameof(FriendlyStatusHint),
                nameof(HeroTitle), nameof(HeroHint),
                nameof(SessionTime), nameof(SessionInfo), nameof(LatencyText),
                nameof(PingMs), nameof(PingQuality), nameof(PingQualityText), nameof(HasSessionMetrics),
                nameof(ExternalIp), nameof(ActiveConnections),
                nameof(RuleHitsProxy), nameof(RuleHitsDirect), nameof(RuleHitsBlocked), nameof(SessionMode));
            ToggleConnectionCommand.RaiseCanExecuteChanged();
        });
        _connection.TrafficUpdated += traffic => _dispatcher.Post(() =>
        {
            if (traffic.SpeedDown > 0 || traffic.SpeedUp > 0)
            {
                _downloadPoints.Add(traffic.SpeedDown / 1024.0);
                _uploadPoints.Add(traffic.SpeedUp / 1024.0);
                while (_downloadPoints.Count > 60) _downloadPoints.RemoveAt(0);
                while (_uploadPoints.Count > 60) _uploadPoints.RemoveAt(0);
            }
            else if (_downloadPoints.Count > 0 && _downloadPoints[^1] != 0)
            {
                _downloadPoints.Add(0);
                _uploadPoints.Add(0);
                while (_downloadPoints.Count > 60) _downloadPoints.RemoveAt(0);
                while (_uploadPoints.Count > 60) _uploadPoints.RemoveAt(0);
            }
            Raise(nameof(SpeedDown), nameof(SpeedUp), nameof(TotalDown), nameof(TotalUp),
                nameof(ActiveConnections), nameof(RuleHitsProxy), nameof(RuleHitsDirect),
                nameof(RuleHitsBlocked), nameof(DownloadPoints), nameof(UploadPoints),
                nameof(PeakSpeed), nameof(HasTraffic));
        });
        _state.Profiles.CollectionChanged += (_, _) =>
        {
            _dispatcher.Post(() =>
            {
                RaiseProfile();
                ToggleConnectionCommand.RaiseCanExecuteChanged();
                ConnectSelectedCommand.RaiseCanExecuteChanged();
            });
        };
    }

    private void UpdateInitial()
    {
        if (CurrentProfile != null)
        {
            _latency = _state.PingCache.TryGetValue(CurrentProfile.Id, out var ping) ? ping : 0;
        }
        RaiseProfile();
    }

    public void RaiseProfile()
    {
        OnPropertyChanged(nameof(CurrentProfile));
        OnPropertyChanged(nameof(HasProfile));
        OnPropertyChanged(nameof(CurrentName));
        OnPropertyChanged(nameof(CurrentHost));
        OnPropertyChanged(nameof(CurrentInitial));
        OnPropertyChanged(nameof(ProtocolText));
        OnPropertyChanged(nameof(ModeText));
        OnPropertyChanged(nameof(ModeShortText));
        OnPropertyChanged(nameof(FriendlyModeTitle));
        OnPropertyChanged(nameof(FriendlyModeHint));
        OnPropertyChanged(nameof(StatusSubtitle));
        OnPropertyChanged(nameof(StatusSubtitleSimple));
        OnPropertyChanged(nameof(FriendlyStatusTitle));
        OnPropertyChanged(nameof(FriendlyStatusHint));
        OnPropertyChanged(nameof(HeroTitle));
        OnPropertyChanged(nameof(HeroHint));
        OnPropertyChanged(nameof(FriendlyConnectLabel));
        OnPropertyChanged(nameof(IsTunMode));
        OnPropertyChanged(nameof(IsProxyMode));
        ToggleConnectionCommand.RaiseCanExecuteChanged();
        ConnectSelectedCommand.RaiseCanExecuteChanged();
    }

    private async Task ToggleConnectionAsync()
    {
        if (_connection.State is ConnectionState.Connected or ConnectionState.Connecting or ConnectionState.Reconnecting)
        {
            await _connection.DisconnectAsync();
            return;
        }
        if (CurrentProfile != null) await ConnectProfileAsync(CurrentProfile);
    }

    public async Task ConnectProfileAsync(Profile profile)
    {
        if (_connection.State is ConnectionState.Connected or ConnectionState.Connecting or ConnectionState.Reconnecting)
            await _connection.DisconnectAsync();
        _state.SelectProfile(profile);
        RaiseProfile();
        ResetChart();
        try
        {
            await _connection.ConnectAsync(profile, _state.Settings.Mode);
        }
        catch (ElevationRequiredException ex)
        {
            var ok = _dialogs.Confirm("Administrator rights required",
                "TUN mode creates a virtual network adapter and changes system routes, so it requires administrator rights.\n\n" +
                "Restart the application as administrator?",
                "Restart", danger: false);
            if (ok)
            {
                if (_services.Privileges.RelaunchElevated("--elevated " + ex.Arguments))
                    _services.Lifecycle.Shutdown();
                else
                    _dialogs.Info("Cancelled", "The administrator rights request was cancelled.");
            }
        }
        catch (BackendUnavailableException ex)
        {
            var ok = _dialogs.Confirm("Engine not found",
                ex.Message + "\n\nOpen Settings?",
                "Open Settings");
            if (ok) _navigate("settings");
        }
        catch (ConnectionException ex)
        {
            AppLog.Warn("ui", ex.Message);
            _dialogs.Info("Failed to connect", ex.Message);
        }
        catch (Exception ex)
        {
            AppLog.Error("ui", "Connection error", ex);
            _dialogs.Info("Error", ex.Message);
        }
    }

    private async Task ChangeModeAsync(ConnectionMode mode)
    {
        if (_state.Settings.Mode == mode)
        {
            Raise(nameof(IsTunMode), nameof(IsProxyMode));
            return;
        }
        var reconnect = _connection.State is ConnectionState.Connected or ConnectionState.Connecting;
        if (reconnect)
        {
            var ok = _dialogs.Confirm("Switch connection mode?",
                "The current connection will be restarted with the new mode.",
                "Switch");
            if (!ok)
            {
                Raise(nameof(IsTunMode), nameof(IsProxyMode));
                return;
            }
        }
        var profile = CurrentProfile;
        _state.Settings.Mode = mode;
        _state.SaveSettings();
        Raise(nameof(IsTunMode), nameof(IsProxyMode), nameof(ModeText), nameof(ModeShortText),
            nameof(FriendlyModeTitle), nameof(FriendlyModeHint));
        if (reconnect && profile != null)
        {
            await _connection.DisconnectAsync();
            await ConnectProfileAsync(profile);
        }
    }

    public void ResetChart()
    {
        _downloadPoints.Clear();
        _uploadPoints.Clear();
        _latency = 0;
        _externalIp = "";
        Raise(nameof(DownloadPoints), nameof(UploadPoints), nameof(HasTraffic), nameof(SpeedDown),
            nameof(SpeedUp), nameof(TotalDown), nameof(TotalUp), nameof(LatencyText),
            nameof(PingMs), nameof(PingQuality), nameof(PingQualityText), nameof(HasSessionMetrics),
            nameof(ExternalIp));
    }

    private async Task RefreshExternalIpAsync()
    {
        if (!IsConnected) return;
        var proxy = _connection.Mode == ConnectionMode.Proxy
            ? $"127.0.0.1:{_state.Settings.ProxyPort}"
            : null;
        _externalIp = await _services.NetworkProbe.GetExternalIpAsync(proxy);
        Raise(nameof(ExternalIp));
    }

    private async Task PingAsync()
    {
        if (CurrentProfile == null) return;
        var ping = await _connection.PingProfileAsync(CurrentProfile);
        _latency = ping >= 0 ? ping : 0;
        Raise(nameof(LatencyText), nameof(PingMs), nameof(PingQuality), nameof(PingQualityText),
            nameof(HasSessionMetrics), nameof(SessionInfo));
    }

    private void UpdateTime()
    {
        OnPropertyChanged(nameof(SessionTime));
        OnPropertyChanged(nameof(SessionInfo));
        if (IsConnected && _latency == 0 && CurrentProfile != null &&
            _state.PingCache.TryGetValue(CurrentProfile.Id, out var ping))
        {
            _latency = ping;
            OnPropertyChanged(nameof(LatencyText));
            OnPropertyChanged(nameof(PingMs));
            OnPropertyChanged(nameof(PingQuality));
            OnPropertyChanged(nameof(PingQualityText));
            OnPropertyChanged(nameof(HasSessionMetrics));
            OnPropertyChanged(nameof(SessionInfo));
        }
    }

    public void Dispose() => _uiTimer.Dispose();
}
