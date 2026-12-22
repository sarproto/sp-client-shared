using TrustTunnel.AppLogic;
using TrustTunnel.Core.Models;
using TrustTunnel.Core.Platform;
using TrustTunnel.Core.State;
using TrustTunnel.Presentation.Services;

namespace TrustTunnel.Presentation.ViewModels;

public sealed class NavItem
{
    public required string Key { get; init; }
    public required string Title { get; init; }

    /// <summary>Platform-neutral icon key; each UI head maps it to its own icon set.</summary>
    public required string IconKey { get; init; }

    /// <summary>Segoe MDL2 glyph used by the Windows WPF head. Other heads ignore it and use <see cref="IconKey"/>.</summary>
    public required string Glyph { get; init; }

    /// <summary>Optional navigation group (<c>main</c> or <c>more</c>) so UI heads can separate simple and advanced screens.</summary>
    public string Group { get; init; } = "main";

    public required object Page { get; init; }
}

public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly PresentationServices _services;
    private readonly AppState _state;
    private readonly ConnectionController _connection;
    private readonly IUiDispatcher _dispatcher;
    private readonly Timer _subscriptionTimer;
    private NavItem _currentNav;
    private bool _refreshingSubscriptions;

    public MainViewModel(PresentationServices services)
    {
        _services = services;
        _state = services.State;
        _connection = services.Connection;
        _dispatcher = services.Dispatcher;
        Dashboard = new DashboardViewModel(services, Navigate);
        Servers = new ServersViewModel(services, Navigate, Dashboard);
        Routing = new RoutingViewModel(services, Navigate);
        Logs = new LogsViewModel(services);
        Settings = new SettingsViewModel(services, Dashboard);

        NavItems =
        [
            new NavItem { Key = "dashboard", Title = "Home", IconKey = "dashboard", Glyph = "\uE80F", Group = "main", Page = Dashboard },
            new NavItem { Key = "servers", Title = "Servers", IconKey = "servers", Glyph = "\uE968", Group = "main", Page = Servers },
            new NavItem { Key = "routing", Title = "Routing", IconKey = "routing", Glyph = "\uE9D5", Group = "more", Page = Routing },
            new NavItem { Key = "logs", Title = "Logs", IconKey = "logs", Glyph = "\uE8A5", Group = "more", Page = Logs },
            new NavItem { Key = "settings", Title = "Settings", IconKey = "settings", Glyph = "\uE713", Group = "more", Page = Settings },
        ];
        _currentNav = NavItems[0];

        _connection.StatusChanged += _ => _dispatcher.Post(UpdateSidebar);
        _state.Profiles.CollectionChanged += (_, _) => _dispatcher.Post(UpdateSidebar);

        _subscriptionTimer = new Timer(async _ => await AutoRefreshSubscriptionsAsync(), null,
            TimeSpan.FromHours(1), TimeSpan.FromHours(1));
        UpdateSidebar();
    }

    public DashboardViewModel Dashboard { get; }
    public ServersViewModel Servers { get; }
    public RoutingViewModel Routing { get; }
    public LogsViewModel Logs { get; }
    public SettingsViewModel Settings { get; }
    public ObservableCollection<NavItem> NavItems { get; }
    public AppState State => _state;
    public ConnectionController Connection => _connection;

    public NavItem CurrentNav
    {
        get => _currentNav;
        set
        {
            if (value == null) return;
            if (Set(ref _currentNav, value))
            {
                OnPropertyChanged(nameof(CurrentPage));
                OnPropertyChanged(nameof(CurrentTitle));
                OnPropertyChanged(nameof(CurrentSubtitle));
                OnPropertyChanged(nameof(CurrentFriendlySubtitle));
            }
        }
    }

    public object CurrentPage => CurrentNav.Page;
    public string CurrentTitle => CurrentNav.Title;
    public string CurrentSubtitle => CurrentNav.Key switch
    {
        "dashboard" => "Connection and statistics",
        "servers" => "Your servers and subscriptions",
        "routing" => "Which sites go through the VPN",
        "logs" => "Application and engine events",
        "settings" => "Application, network and engine",
        _ => "",
    };

    public string CurrentFriendlySubtitle => CurrentNav.Key switch
    {
        "dashboard" => "Turn safety on or off with one tap",
        "servers" => "Pick a location to connect to",
        "routing" => "Choose which websites go through VPN",
        "logs" => "Helpful details if something goes wrong",
        "settings" => "Appearance, startup, and extra tools",
        _ => "",
    };

    public string Version => _services.Lifecycle.Version;
    public string SidebarServer => _state.SelectedProfile?.Name ?? "No server selected";
    public string SidebarStatus => _connection.State switch
    {
        ConnectionState.Connected => _connection.Mode == ConnectionMode.Tun ? "TUN connected" : "Proxy connected",
        ConnectionState.Connecting => "Connecting…",
        ConnectionState.Reconnecting => "Reconnecting…",
        ConnectionState.Disconnecting => "Disconnecting…",
        ConnectionState.Error => "Error",
        _ => "Not connected",
    };
    public string SidebarFriendlyStatus => _connection.State switch
    {
        ConnectionState.Connected => "Protected",
        ConnectionState.Connecting => "Turning on…",
        ConnectionState.Reconnecting => "Reconnecting…",
        ConnectionState.Disconnecting => "Turning off…",
        ConnectionState.Error => "Needs attention",
        _ => "Off",
    };
    public string SidebarMode => _state.Settings.Mode == ConnectionMode.Tun ? "TUN" : "PROXY";
    public ConnectionState SidebarState => _connection.State;
    public bool IsElevated => _services.Privileges.IsElevated;

    public void Navigate(string key)
    {
        var item = NavItems.FirstOrDefault(n => n.Key == key);
        if (item != null) CurrentNav = item;
    }

    private void UpdateSidebar()
    {
        OnPropertyChanged(nameof(SidebarServer));
        OnPropertyChanged(nameof(SidebarStatus));
        OnPropertyChanged(nameof(SidebarFriendlyStatus));
        OnPropertyChanged(nameof(SidebarMode));
        OnPropertyChanged(nameof(SidebarState));
        OnPropertyChanged(nameof(IsElevated));
    }

    public Task InitializeAsync()
    {
        UpdateSidebar();
        return Task.CompletedTask;
    }

    public async Task AutoRefreshSubscriptionsAsync()
    {
        if (_refreshingSubscriptions || !_state.Settings.AutoRefreshSubscriptions) return;
        _refreshingSubscriptions = true;
        try
        {
            var threshold = TimeSpan.FromHours(Math.Clamp(_state.Settings.SubscriptionRefreshHours, 1, 720));
            var changed = false;
            foreach (var profile in _state.Profiles.ToList())
            {
                if (string.IsNullOrWhiteSpace(profile.SubscriptionUrl)) continue;
                var last = DateTimeOffset.TryParse(profile.Endpoint.SubscriptionLastFetchedAt, out var parsed)
                    ? parsed
                    : profile.UpdatedAt;
                if (DateTimeOffset.Now - last < threshold) continue;
                var result = await _connection.RefreshSubscriptionAsync(profile);
                if (result.Success) changed = true;
            }
            if (changed)
            {
                _dispatcher.Post(() =>
                {
                    Servers.Reload();
                    Dashboard.NotifyProfileChanged();
                });
            }
        }
        finally
        {
            _refreshingSubscriptions = false;
        }
    }

    public void Dispose()
    {
        _subscriptionTimer.Dispose();
        Dashboard.Dispose();
    }
}
