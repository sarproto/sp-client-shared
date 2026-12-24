using Saturn.AppLogic;
using Saturn.Core.Models;
using Saturn.Core.Platform;
using Saturn.Core.State;
using Saturn.Core.Utils;
using Saturn.Presentation.Services;

namespace Saturn.Presentation.ViewModels;

public sealed class ProfileChoice
{
    public Guid Id { get; init; }
    public string Name { get; init; } = "";
}

public sealed class SettingsViewModel : ObservableObject
{
    private readonly PresentationServices _services;
    private readonly AppState _state;
    private readonly ConnectionController _connection;
    private readonly IDialogService _dialogs;
    private readonly DashboardViewModel _dashboard;
    private readonly IAppPaths _paths;
    private readonly IPrivilegeService _privileges;
    private readonly IEngineManager _engineManager;
    private readonly IStartupService _startup;
    private readonly IUrlProtocolService _protocol;
    private readonly IShellLauncher _shell;
    private readonly IThemeService _theme;
    private readonly IAppLifecycle _lifecycle;
    private ProfileChoice? _selectedAutoConnect;
    private bool _isDownloading;
    private double _downloadProgress;
    private string _downloadStatus = "";
    private string _engineStatus = "";
    private string _engineVersion = "";
    private bool _engineFound;
    private string _proxyPortText;
    private string _enginePortText;
    private string _mtuText;
    private string _refreshHoursText;

    public SettingsViewModel(PresentationServices services, DashboardViewModel dashboard)
    {
        _services = services;
        _state = services.State;
        _connection = services.Connection;
        _dialogs = services.Dialogs;
        _dashboard = dashboard;
        _paths = services.Paths;
        _privileges = services.Privileges;
        _engineManager = services.EngineManager;
        _startup = services.Startup;
        _protocol = services.ProtocolRegistration;
        _shell = services.Shell;
        _theme = services.Theme;
        _lifecycle = services.Lifecycle;
        _proxyPortText = _state.Settings.ProxyPort.ToString();
        _enginePortText = _state.Settings.EngineSocksPort.ToString();
        _mtuText = _state.Settings.TunMtu.ToString();
        _refreshHoursText = _state.Settings.SubscriptionRefreshHours.ToString();
        AutoConnectChoices = [];
        DownloadEngineCommand = new AsyncRelayCommand(DownloadEngineAsync, () => !IsDownloading);
        LocateEngineCommand = new RelayCommand(LocateEngine);
        OpenDataFolderCommand = new RelayCommand(() => _shell.OpenFolder(_paths.Root));
        OpenConfigFolderCommand = new RelayCommand(() => _shell.OpenFolder(_paths.Runtime));
        OpenLogsFolderCommand = new RelayCommand(() => _shell.OpenFolder(_paths.Logs));
        RefreshSubscriptionsCommand = new AsyncRelayCommand(RefreshSubscriptionsAsync);
        ResetSettingsCommand = new RelayCommand(ResetSettings);
        CheckEngineCommand = new RelayCommand(RefreshEngineInfo);
        OpenLinkCommand = new RelayCommand(parameter =>
        {
            if (parameter is string url) _shell.OpenUrl(url);
        });
        RestartElevatedCommand = new RelayCommand(() =>
        {
            var ok = _dialogs.Confirm("Restart as administrator",
                "The application will close and restart with administrator rights. The current connection will be interrupted.",
                "Restart");
            if (!ok) return;
            if (_privileges.RelaunchElevated("--elevated")) _lifecycle.Shutdown();
            else _dialogs.Info("Cancelled", "The administrator rights request was cancelled.");
        });
        SetModeCommand = new AsyncRelayCommand(async parameter =>
        {
            if (parameter is not string text || !Enum.TryParse<ConnectionMode>(text, out var mode)) return;
            if (_state.Settings.Mode == mode) return;
            var wasConnected = _connection.State is ConnectionState.Connected or ConnectionState.Connecting;
            var profile = _connection.CurrentProfile ?? _state.SelectedProfile;
            if (wasConnected)
            {
                var ok = _dialogs.Confirm("Switch connection mode?",
                    "The current connection will be restarted with the new mode.", "Switch");
                if (!ok)
                {
                    Raise(nameof(IsTunMode), nameof(IsProxyMode));
                    return;
                }
                await _connection.DisconnectAsync();
            }
            _state.Settings.Mode = mode;
            _state.SaveSettings();
            Raise(nameof(IsTunMode), nameof(IsProxyMode));
            _dashboard.RaiseProfile();
            if (wasConnected && profile != null) await _dashboard.ConnectProfileAsync(profile);
        });
        ReloadChoices();
        _state.Profiles.CollectionChanged += (_, _) => services.Dispatcher.Post(ReloadChoices);
        _ = Task.Run(() =>
        {
            try { RefreshEngineInfo(); }
            catch (Exception ex) { AppLog.Debug("engine", "Engine probe failed: " + ex.Message); }
        });
    }

    public AppState State => _state;
    public AppSettings Settings => _state.Settings;
    public ObservableCollection<ProfileChoice> AutoConnectChoices { get; }
    public AsyncRelayCommand DownloadEngineCommand { get; }
    public RelayCommand LocateEngineCommand { get; }
    public RelayCommand OpenDataFolderCommand { get; }
    public RelayCommand OpenConfigFolderCommand { get; }
    public RelayCommand OpenLogsFolderCommand { get; }
    public AsyncRelayCommand RefreshSubscriptionsCommand { get; }
    public RelayCommand ResetSettingsCommand { get; }
    public RelayCommand CheckEngineCommand { get; }
    public AsyncRelayCommand SetModeCommand { get; }
    public RelayCommand OpenLinkCommand { get; }
    public RelayCommand RestartElevatedCommand { get; }

    public string Version => $"{_lifecycle.Version} · {_lifecycle.PlatformName}";
    public bool IsElevated => _privileges.IsElevated;
    public bool IsElevationSupported => _privileges.IsElevationSupported;
    public string ElevationText => !_privileges.IsElevationSupported
        ? "Elevation not required"
        : IsElevated ? "Running as administrator" : "Standard privileges (TUN unavailable)";
    public string ConfigFolder => _paths.Root;

    public int ThemeIndex
    {
        get => (int)_state.Settings.Theme;
        set
        {
            var theme = (AppTheme)Math.Clamp(value, 0, 2);
            if (_state.Settings.Theme == theme) return;
            _state.Settings.Theme = theme;
            _state.SaveSettings();
            _theme.Apply(theme);
            OnPropertyChanged();
        }
    }

    public int LogLevelIndex
    {
        get => _state.Settings.LogLevel switch
        {
            "error" => 0,
            "warn" => 1,
            "debug" => 3,
            "trace" => 4,
            _ => 2,
        };
        set
        {
            _state.Settings.LogLevel = value switch
            {
                0 => "error",
                1 => "warn",
                3 => "debug",
                4 => "trace",
                _ => "info",
            };
            AppLog.MinimumLevel = value switch
            {
                0 => LogLevel.Error,
                1 => LogLevel.Warn,
                3 => LogLevel.Debug,
                4 => LogLevel.Trace,
                _ => LogLevel.Info,
            };
            _state.SaveSettings();
            OnPropertyChanged();
        }
    }

    /// <summary>Launch at login/startup. The setting key in settings.json is still <c>startWithWindows</c> for compatibility.</summary>
    public bool LaunchAtStartup
    {
        get => _state.Settings.StartWithWindows;
        set
        {
            _state.Settings.StartWithWindows = value;
            if (_startup.IsSupported)
            {
                try { _startup.SetEnabled(value); } catch { /* ignore */ }
            }
            _state.SaveSettings();
            OnPropertyChanged();
        }
    }

    public bool StartMinimized
    {
        get => _state.Settings.StartMinimized;
        set { _state.Settings.StartMinimized = value; _state.SaveSettings(); OnPropertyChanged(); }
    }

    public bool MinimizeToTray
    {
        get => _state.Settings.MinimizeToTray;
        set { _state.Settings.MinimizeToTray = value; _state.SaveSettings(); OnPropertyChanged(); }
    }

    public bool CloseToTray
    {
        get => _state.Settings.CloseToTray;
        set { _state.Settings.CloseToTray = value; _state.SaveSettings(); OnPropertyChanged(); }
    }

    public bool ShowNotifications
    {
        get => _state.Settings.ShowNotifications;
        set { _state.Settings.ShowNotifications = value; _state.SaveSettings(); OnPropertyChanged(); }
    }

    public bool AutoConnect
    {
        get => _state.Settings.AutoConnect;
        set { _state.Settings.AutoConnect = value; _state.SaveSettings(); OnPropertyChanged(); }
    }

    public ProfileChoice? SelectedAutoConnect
    {
        get => _selectedAutoConnect;
        set
        {
            if (!Set(ref _selectedAutoConnect, value)) return;
            _state.Settings.AutoConnectProfileId = value?.Id == Guid.Empty ? null : value?.Id;
            _state.SaveSettings();
        }
    }

    public bool AutoReconnect
    {
        get => _state.Settings.AutoReconnect;
        set { _state.Settings.AutoReconnect = value; _state.SaveSettings(); OnPropertyChanged(); }
    }

    public bool DetectExternalIp
    {
        get => _state.Settings.DetectExternalIp;
        set { _state.Settings.DetectExternalIp = value; _state.SaveSettings(); OnPropertyChanged(); }
    }

    public bool KillSwitch
    {
        get => _state.Settings.KillSwitch;
        set { _state.Settings.KillSwitch = value; _state.SaveSettings(); OnPropertyChanged(); }
    }

    public bool StealthMode
    {
        get => _state.Settings.StealthMode;
        set { _state.Settings.StealthMode = value; _state.SaveSettings(); OnPropertyChanged(); }
    }

    public int DefaultTransportIndex
    {
        get => (int)_state.Settings.DefaultTransport;
        set
        {
            _state.Settings.DefaultTransport = SaturnTransports.All[Math.Clamp(value, 0, SaturnTransports.All.Count - 1)];
            _state.SaveSettings();
            OnPropertyChanged();
        }
    }

    public IReadOnlyList<string> TransportOptions { get; } =
        SaturnTransports.All.Select(t => t.ToDisplayName()).ToList();

    public bool IsTunMode => _state.Settings.Mode == ConnectionMode.Tun;
    public bool IsProxyMode => _state.Settings.Mode == ConnectionMode.Proxy;

    public bool EnableSystemProxy
    {
        get => _state.Settings.EnableSystemProxy;
        set { _state.Settings.EnableSystemProxy = value; _state.SaveSettings(); OnPropertyChanged(); }
    }

    public string ProxyPortText
    {
        get => _proxyPortText;
        set
        {
            if (!Set(ref _proxyPortText, value)) return;
            if (int.TryParse(value, out var port) && port is > 0 and < 65535)
            {
                _state.Settings.ProxyPort = port;
                _state.SaveSettings();
            }
        }
    }

    public string EnginePortText
    {
        get => _enginePortText;
        set
        {
            if (!Set(ref _enginePortText, value)) return;
            if (int.TryParse(value, out var port) && port is > 0 and <= 65535 && port != _state.Settings.ProxyPort)
            {
                _state.Settings.EngineSocksPort = port;
                _state.SaveSettings();
            }
        }
    }

    public bool AllowLanConnections
    {
        get => _state.Settings.AllowLanConnections;
        set { _state.Settings.AllowLanConnections = value; _state.SaveSettings(); OnPropertyChanged(); }
    }

    public string RouterUsername
    {
        get => _state.Settings.RouterUsername;
        set { _state.Settings.RouterUsername = value; _state.SaveSettings(); OnPropertyChanged(); }
    }

    public string RouterPassword
    {
        get => _state.Settings.RouterPassword;
        set { _state.Settings.RouterPassword = value; _state.SaveSettings(); OnPropertyChanged(); }
    }

    public bool AutoRefreshSubscriptions
    {
        get => _state.Settings.AutoRefreshSubscriptions;
        set { _state.Settings.AutoRefreshSubscriptions = value; _state.SaveSettings(); OnPropertyChanged(); }
    }

    public string RefreshHoursText
    {
        get => _refreshHoursText;
        set
        {
            if (!Set(ref _refreshHoursText, value)) return;
            if (int.TryParse(value, out var hours) && hours is > 0 and <= 720)
            {
                _state.Settings.SubscriptionRefreshHours = hours;
                _state.SaveSettings();
            }
        }
    }

    public string MtuText
    {
        get => _mtuText;
        set
        {
            if (!Set(ref _mtuText, value)) return;
            if (int.TryParse(value, out var mtu) && mtu is >= 576 and <= 9000)
            {
                _state.Settings.TunMtu = mtu;
                _state.SaveSettings();
            }
        }
    }

    public string TunDeviceName
    {
        get => _state.Settings.TunDeviceName;
        set { _state.Settings.TunDeviceName = value; _state.SaveSettings(); OnPropertyChanged(); }
    }

    public string TunIncludedRoutes
    {
        get => _state.Settings.TunIncludedRoutes;
        set { _state.Settings.TunIncludedRoutes = value; _state.SaveSettings(); OnPropertyChanged(); }
    }

    public string TunExcludedRoutes
    {
        get => _state.Settings.TunExcludedRoutes;
        set { _state.Settings.TunExcludedRoutes = value; _state.SaveSettings(); OnPropertyChanged(); }
    }

    public bool TunChangeSystemDns
    {
        get => _state.Settings.TunChangeSystemDns;
        set { _state.Settings.TunChangeSystemDns = value; _state.SaveSettings(); OnPropertyChanged(); }
    }

    public bool TunAllowIpv6
    {
        get => _state.Settings.TunAllowIpv6;
        set { _state.Settings.TunAllowIpv6 = value; _state.SaveSettings(); OnPropertyChanged(); }
    }

    public bool RegisterProtocol
    {
        get => _state.Settings.RegisterSaturnProtocol;
        set
        {
            _state.Settings.RegisterSaturnProtocol = value;
            if (_protocol.IsSupported)
            {
                try
                {
                    if (value) _protocol.Register();
                    else _protocol.Unregister();
                }
                catch (Exception ex)
                {
                    _dialogs.Info("Error", ex.Message);
                }
            }
            _state.SaveSettings();
            OnPropertyChanged();
        }
    }

    public bool EngineFound
    {
        get => _engineFound;
        private set => Set(ref _engineFound, value);
    }

    public string EngineStatus
    {
        get => _engineStatus;
        private set => Set(ref _engineStatus, value);
    }

    public string EngineVersion
    {
        get => _engineVersion;
        private set => Set(ref _engineVersion, value);
    }

    public string EnginePath
    {
        get => _state.Settings.EnginePath;
        set { _state.Settings.EnginePath = value; _state.SaveSettings(); RefreshEngineInfo(); OnPropertyChanged(); }
    }

    public bool IsDownloading
    {
        get => _isDownloading;
        private set
        {
            if (Set(ref _isDownloading, value)) DownloadEngineCommand.RaiseCanExecuteChanged();
        }
    }

    public double DownloadProgress
    {
        get => _downloadProgress;
        private set => Set(ref _downloadProgress, value);
    }

    public string DownloadStatus
    {
        get => _downloadStatus;
        private set => Set(ref _downloadStatus, value);
    }

    public void RefreshEngineInfo()
    {
        var info = _engineManager.Find(_state.Settings.EnginePath);
        EngineFound = info != null;
        EngineStatus = info == null
            ? "Engine not found — download the official Saturn Client"
            : info.IsBundled ? "Bundled engine is ready" : "External engine";
        EngineVersion = info == null ? "" : info.Version;
        if (info != null)
        {
            _state.Settings.EnginePath = info.ExecutablePath == _engineManager.BundledExecutablePath
                ? ""
                : info.ExecutablePath;
            _state.SaveSettings();
        }
        _dashboard.RaiseProfile();
        OnPropertyChanged(nameof(EnginePath));
    }

    private async Task DownloadEngineAsync()
    {
        if (IsDownloading) return;
        IsDownloading = true;
        DownloadProgress = 0;
        DownloadStatus = "Preparing…";
        try
        {
            var progress = new Progress<(double Percent, string Status)>(p =>
            {
                DownloadProgress = p.Percent;
                DownloadStatus = p.Status;
            });
            var result = await _engineManager.DownloadLatestAsync(progress);
            DownloadStatus = $"Version {result.Version} installed";
            AppLog.Info("engine", "Engine updated: " + result.Version);
            RefreshEngineInfo();
            _dialogs.Info("Engine installed",
                $"Official Saturn Client {result.Version} is ready to use.");
        }
        catch (Exception ex)
        {
            DownloadStatus = "Download error";
            AppLog.Error("engine", "Failed to download the engine", ex);
            _dialogs.Info("Failed to download saturn-client", ex.Message +
                "\n\nYou can download the archive manually from github.com/saturn-vpn/saturn/releases " +
                $"and specify the path to {_engineManager.ExecutableFileName}.");
        }
        finally
        {
            IsDownloading = false;
        }
    }

    private void LocateEngine()
    {
        var fileName = _engineManager.ExecutableFileName;
        var path = _dialogs.OpenFile($"Select {fileName}", [FilePickerFilters.EngineExecutable(fileName)]);
        if (path == null) return;
        var chosen = Path.GetFileName(path);
        if (!chosen.Equals(fileName, StringComparison.OrdinalIgnoreCase))
        {
            _dialogs.Info("Invalid file", $"Select {fileName}.");
            return;
        }
        EnginePath = path;
        RefreshEngineInfo();
    }

    private async Task RefreshSubscriptionsAsync()
    {
        foreach (var profile in _state.Profiles.Where(p => p.HasSubscription).ToList())
            await _connection.RefreshSubscriptionAsync(profile);
        _dialogs.Info("Subscriptions", "Subscription refresh completed. See the log for details.");
    }

    private void ResetSettings()
    {
        var ok = _dialogs.Confirm("Reset settings?",
            "Application settings will return to their defaults. Servers and rules will stay intact.",
            "Reset", danger: true);
        if (!ok) return;
        var defaults = new AppSettings { LastProfileId = _state.Settings.LastProfileId };
        var keep = _state.Settings;
        keep.Theme = defaults.Theme;
        keep.Mode = defaults.Mode;
        keep.EnableSystemProxy = defaults.EnableSystemProxy;
        keep.ProxyPort = defaults.ProxyPort;
        keep.EngineSocksPort = defaults.EngineSocksPort;
        keep.AutoConnect = defaults.AutoConnect;
        keep.AutoConnectProfileId = defaults.AutoConnectProfileId;
        keep.AutoReconnect = defaults.AutoReconnect;
        keep.StartWithWindows = defaults.StartWithWindows;
        keep.StartMinimized = defaults.StartMinimized;
        keep.MinimizeToTray = defaults.MinimizeToTray;
        keep.CloseToTray = defaults.CloseToTray;
        keep.ShowNotifications = defaults.ShowNotifications;
        keep.KillSwitch = defaults.KillSwitch;
        keep.StealthMode = defaults.StealthMode;
        keep.DefaultTransport = defaults.DefaultTransport;
        keep.DetectExternalIp = defaults.DetectExternalIp;
        keep.AutoRefreshSubscriptions = defaults.AutoRefreshSubscriptions;
        keep.SubscriptionRefreshHours = defaults.SubscriptionRefreshHours;
        keep.TunMtu = defaults.TunMtu;
        keep.TunAllowIpv6 = defaults.TunAllowIpv6;
        keep.TunChangeSystemDns = defaults.TunChangeSystemDns;
        keep.TunDeviceName = defaults.TunDeviceName;
        keep.TunIncludedRoutes = defaults.TunIncludedRoutes;
        keep.TunExcludedRoutes = defaults.TunExcludedRoutes;
        keep.LogLevel = defaults.LogLevel;
        keep.EnginePath = defaults.EnginePath;
        keep.AllowLanConnections = defaults.AllowLanConnections;
        keep.RouterUsername = defaults.RouterUsername;
        keep.RouterPassword = defaults.RouterPassword;
        keep.RouterPasswordEncrypted = defaults.RouterPasswordEncrypted;
        keep.RegisterSaturnProtocol = defaults.RegisterSaturnProtocol;
        _state.SaveSettings();
        LaunchAtStartup = false;
        _theme.Apply(_state.Settings.Theme);
        AppLog.MinimumLevel = _state.Settings.LogLevel switch
        {
            "error" => LogLevel.Error,
            "warn" => LogLevel.Warn,
            "debug" => LogLevel.Debug,
            "trace" => LogLevel.Trace,
            _ => LogLevel.Info,
        };
        ReloadAll();
        _dashboard.RaiseProfile();
    }

    public void ReloadAll()
    {
        _proxyPortText = _state.Settings.ProxyPort.ToString();
        _enginePortText = _state.Settings.EngineSocksPort.ToString();
        _mtuText = _state.Settings.TunMtu.ToString();
        _refreshHoursText = _state.Settings.SubscriptionRefreshHours.ToString();
        Raise(nameof(ThemeIndex), nameof(LogLevelIndex), nameof(LaunchAtStartup), nameof(StartMinimized),
            nameof(MinimizeToTray), nameof(CloseToTray), nameof(ShowNotifications), nameof(AutoConnect),
            nameof(AutoReconnect), nameof(DetectExternalIp), nameof(KillSwitch), nameof(StealthMode), nameof(DefaultTransportIndex),
            nameof(EnableSystemProxy), nameof(ProxyPortText), nameof(EnginePortText),
            nameof(AllowLanConnections), nameof(RouterUsername), nameof(RouterPassword),
            nameof(AutoRefreshSubscriptions), nameof(RefreshHoursText), nameof(MtuText),
            nameof(TunDeviceName), nameof(TunIncludedRoutes), nameof(TunExcludedRoutes),
            nameof(TunChangeSystemDns), nameof(TunAllowIpv6), nameof(RegisterProtocol),
            nameof(IsTunMode), nameof(IsProxyMode));
        ReloadChoices();
    }

    private void ReloadChoices()
    {
        var selected = _state.Settings.AutoConnectProfileId;
        AutoConnectChoices.Clear();
        AutoConnectChoices.Add(new ProfileChoice { Id = Guid.Empty, Name = "None" });
        foreach (var profile in _state.Profiles)
            AutoConnectChoices.Add(new ProfileChoice { Id = profile.Id, Name = profile.Name });
        _selectedAutoConnect = AutoConnectChoices.FirstOrDefault(c => c.Id == selected) ?? AutoConnectChoices[0];
        OnPropertyChanged(nameof(SelectedAutoConnect));
    }
}
