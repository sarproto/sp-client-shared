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
    public string CurrentName => CurrentProfile?.Name ?? "Сервер не выбран";
    public string CurrentHost => CurrentProfile?.Subtitle ?? "Добавьте сервер или подписку";
    public string CurrentInitial => CurrentProfile?.Name is { Length: > 0 } name ? name[..1].ToUpperInvariant() : "T";
    public string ProtocolText => CurrentProfile?.ProtocolBadge ?? "—";
    public string ModeText => _state.Settings.Mode == ConnectionMode.Tun ? "TUN · весь трафик" : "Proxy · правила";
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
        ConnectionState.Connected => "Отключить",
        ConnectionState.Connecting => "Отмена",
        ConnectionState.Reconnecting => "Отмена",
        ConnectionState.Disconnecting => "Отключение…",
        _ => "Подключить",
    };

    public string StatusTitle => _connection.State switch
    {
        ConnectionState.Connected => "Подключено",
        ConnectionState.Connecting => "Подключение…",
        ConnectionState.Reconnecting => "Переподключение…",
        ConnectionState.Disconnecting => "Отключение…",
        ConnectionState.Error => "Ошибка",
        _ => "Не подключено",
    };

    public string StatusSubtitle
    {
        get
        {
            var status = _connection.GetStatus();
            return _connection.State switch
            {
                ConnectionState.Connected =>
                    $"{_connection.Mode switch { ConnectionMode.Tun => "Весь трафик защищён", _ => "Правила маршрутизации активны" }} · {CurrentName}",
                ConnectionState.Error => status.Error ?? "Не удалось подключиться",
                ConnectionState.Disconnected => HasProfile
                    ? "Готово к защищённому соединению"
                    : "Добавьте сервер, чтобы начать",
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
                ConnectionState.Connected => "Соединение защищено",
                ConnectionState.Error => status.Error ?? "Не удалось подключиться",
                ConnectionState.Disconnected => HasProfile ? "Готово к подключению" : "Добавьте сервер, чтобы начать",
                _ => status.Message,
            };
        }
    }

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
    public string LatencyText => _latency > 0 ? $"{_latency} мс" : "—";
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
            Raise(nameof(State), nameof(IsConnected), nameof(IsBusy), nameof(IsDisconnected),
                nameof(CanToggle), nameof(ConnectLabel), nameof(StatusTitle), nameof(StatusSubtitle),
                nameof(StatusSubtitleSimple), nameof(SessionTime), nameof(SessionInfo), nameof(LatencyText),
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
        OnPropertyChanged(nameof(StatusSubtitle));
        OnPropertyChanged(nameof(StatusSubtitleSimple));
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
            var ok = _dialogs.Confirm("Нужны права администратора",
                "Режим TUN создаёт виртуальный сетевой адаптер и меняет системные маршруты, поэтому требует прав администратора.\n\n" +
                "Перезапустить приложение от имени администратора?",
                "Перезапустить", danger: false);
            if (ok)
            {
                if (_services.Privileges.RelaunchElevated("--elevated " + ex.Arguments))
                    _services.Lifecycle.Shutdown();
                else
                    _dialogs.Info("Отменено", "Запрос прав администратора был отменён.");
            }
        }
        catch (BackendUnavailableException ex)
        {
            var ok = _dialogs.Confirm("Движок не найден",
                ex.Message + "\n\nПерейти в настройки?",
                "Открыть настройки");
            if (ok) _navigate("settings");
        }
        catch (ConnectionException ex)
        {
            AppLog.Warn("ui", ex.Message);
            _dialogs.Info("Не удалось подключиться", ex.Message);
        }
        catch (Exception ex)
        {
            AppLog.Error("ui", "Ошибка подключения", ex);
            _dialogs.Info("Ошибка", ex.Message);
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
            var ok = _dialogs.Confirm("Сменить режим подключения?",
                "Текущее соединение будет перезапущено с новым режимом.",
                "Переключить");
            if (!ok)
            {
                Raise(nameof(IsTunMode), nameof(IsProxyMode));
                return;
            }
        }
        var profile = CurrentProfile;
        _state.Settings.Mode = mode;
        _state.SaveSettings();
        Raise(nameof(IsTunMode), nameof(IsProxyMode), nameof(ModeText), nameof(ModeShortText));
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
            nameof(SpeedUp), nameof(TotalDown), nameof(TotalUp), nameof(LatencyText), nameof(ExternalIp));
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
        Raise(nameof(LatencyText), nameof(SessionInfo));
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
            OnPropertyChanged(nameof(SessionInfo));
        }
    }

    public void Dispose() => _uiTimer.Dispose();
}
