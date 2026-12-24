using Saturn.AppLogic;
using Saturn.Core.DeepLink;
using Saturn.Core.Models;
using Saturn.Core.Platform;
using Saturn.Core.State;
using Saturn.Core.Toml;
using Saturn.Core.Utils;
using Saturn.Presentation.Services;

namespace Saturn.Presentation.ViewModels;

public sealed class ProfileItem : ObservableObject
{
    private int _ping;
    private bool _isActive;
    private bool _isConnected;
    private string _lastRefreshText = "";

    public ProfileItem(Profile profile)
    {
        Profile = profile;
        RefreshTexts();
    }

    public Profile Profile { get; }
    public ServersViewModel? Owner { get; set; }
    public Guid Id => Profile.Id;
    public string Name => Profile.Name;
    public string Host => Profile.Subtitle;
    public string Initial => Profile.Name is { Length: > 0 } ? Profile.Name[..1].ToUpperInvariant() : "S";
    public string Protocol => Profile.ProtocolBadge;
    public string Tls => Profile.Endpoint.Stealth ? "Stealth" : "Standard";
    public bool HasSubscription => Profile.HasSubscription;
    public string Group => string.IsNullOrWhiteSpace(Profile.Group) ? "Ungrouped" : Profile.Group;
    public string SubscriptionText => Profile.HasSubscription ? "Subscription" : "Static key";
    public string DetailsText => $"{Protocol} · {Tls}" + (HasSubscription ? " · subscription" : "");
    public int PingMs => _ping;
    public bool HasPing => _ping > 0;
    public string PingText => _ping > 0 ? $"{_ping} ms" : "—";
    public string PingQuality => Humanize.PingQuality(_ping);
    public string PingQualityText => _ping > 0 ? Humanize.PingLabel(_ping) : "";
    public string FriendlyDetails => HasSubscription ? "Auto-updating location" : "Saved location";
    public bool IsActive { get => _isActive; set => Set(ref _isActive, value); }
    public bool IsConnected { get => _isConnected; set => Set(ref _isConnected, value); }
    public string LastRefreshText { get => _lastRefreshText; private set => Set(ref _lastRefreshText, value); }
    public string StatusText => IsConnected ? "Connected" : IsActive ? "Selected" : "";
    public string Notes => Profile.Notes;

    public void SetPing(int ping)
    {
        _ping = ping;
        Raise(nameof(PingMs), nameof(HasPing), nameof(PingText), nameof(PingQuality), nameof(PingQualityText));
    }

    public void RefreshTexts()
    {
        if (!Profile.HasSubscription)
        {
            LastRefreshText = "No subscription";
            return;
        }
        LastRefreshText = DateTimeOffset.TryParse(Profile.Endpoint.SubscriptionLastFetchedAt, out var fetched)
            ? "Updated " + Humanize.Relative(fetched)
            : "Subscription not loaded";
    }

    public void RefreshAll()
    {
        Raise(nameof(Name), nameof(Host), nameof(Initial), nameof(Protocol), nameof(Tls),
            nameof(HasSubscription), nameof(Group), nameof(SubscriptionText), nameof(FriendlyDetails), nameof(StatusText));
        RefreshTexts();
    }
}

public sealed class ServersViewModel : ObservableObject
{
    private readonly PresentationServices _services;
    private readonly AppState _state;
    private readonly ConnectionController _connection;
    private readonly IDialogService _dialogs;
    private readonly IClipboardService _clipboard;
    private readonly Action<string> _navigate;
    private readonly DashboardViewModel _dashboard;
    private readonly List<ProfileItem> _allItems = [];
    private string _searchText = "";

    public ServersViewModel(PresentationServices services, Action<string> navigate, DashboardViewModel dashboard)
    {
        _services = services;
        _state = services.State;
        _connection = services.Connection;
        _dialogs = services.Dialogs;
        _clipboard = services.Clipboard;
        _navigate = navigate;
        _dashboard = dashboard;
        Items = [];
        AddManualCommand = new RelayCommand(AddManual);
        AddFromTextCommand = new RelayCommand(() => ImportText(null, false));
        AddSubscriptionCommand = new RelayCommand(() => ImportText(null, true));
        AddFromFileCommand = new RelayCommand(AddFromFile);
        ImportClipboardCommand = new AsyncRelayCommand(ImportClipboardAsync);
        EditCommand = new RelayCommand(parameter => Edit(parameter as ProfileItem));
        DeleteCommand = new AsyncRelayCommand(parameter => DeleteAsync(parameter as ProfileItem));
        ConnectCommand = new AsyncRelayCommand(parameter => ConnectAsync(parameter as ProfileItem));
        PingCommand = new AsyncRelayCommand(parameter => PingAsync(parameter as ProfileItem));
        RefreshCommand = new AsyncRelayCommand(parameter => RefreshAsync(parameter as ProfileItem));
        CopyLinkCommand = new AsyncRelayCommand(parameter => CopyLinkAsync(parameter as ProfileItem));
        RefreshAllPingsCommand = new AsyncRelayCommand(RefreshAllPingsAsync);
        RefreshAllSubscriptionsCommand = new AsyncRelayCommand(RefreshAllSubscriptionsAsync);

        Reload();
        _state.Profiles.CollectionChanged += (_, _) => _services.Dispatcher.Post(Reload);
        _connection.StatusChanged += _ => _services.Dispatcher.Post(UpdateActiveFlags);
    }

    /// <summary>Visible (search-filtered) server list.</summary>
    public ObservableCollection<ProfileItem> Items { get; }
    public bool HasItems => _allItems.Count > 0;
    public bool IsEmpty => _allItems.Count == 0;
    public string EmptyTitle => UiContract.Texts.EmptyServers;
    public string EmptyHint => UiContract.Texts.EmptyServersHint;
    public int Count => _allItems.Count;
    public string CountText => Count == 1 ? "1 server" : $"{Count} servers";

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (Set(ref _searchText, value)) ApplyFilter();
        }
    }

    public RelayCommand AddManualCommand { get; }
    public RelayCommand AddFromTextCommand { get; }
    public RelayCommand AddSubscriptionCommand { get; }
    public RelayCommand AddFromFileCommand { get; }
    public AsyncRelayCommand ImportClipboardCommand { get; }
    public RelayCommand EditCommand { get; }
    public AsyncRelayCommand DeleteCommand { get; }
    public AsyncRelayCommand ConnectCommand { get; }
    public AsyncRelayCommand PingCommand { get; }
    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand CopyLinkCommand { get; }
    public AsyncRelayCommand RefreshAllPingsCommand { get; }
    public AsyncRelayCommand RefreshAllSubscriptionsCommand { get; }

    public void Reload()
    {
        var selectedId = _connection.CurrentProfile?.Id ?? _state.SelectedProfile?.Id;
        _allItems.Clear();
        foreach (var profile in _state.Profiles)
        {
            var item = new ProfileItem(profile)
            {
                Owner = this,
                IsActive = profile.Id == selectedId,
                IsConnected = profile.Id == _connection.CurrentProfile?.Id &&
                              _connection.State == ConnectionState.Connected,
            };
            if (_state.PingCache.TryGetValue(profile.Id, out var ping)) item.SetPing(ping);
            _allItems.Add(item);
        }
        ApplyFilter();
        Raise(nameof(HasItems), nameof(IsEmpty), nameof(Count), nameof(CountText));
    }

    private void ApplyFilter()
    {
        var query = _searchText.Trim();
        Items.Clear();
        foreach (var item in _allItems)
        {
            if (query.Length == 0 ||
                item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.Host.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.Group.Contains(query, StringComparison.OrdinalIgnoreCase))
                Items.Add(item);
        }
    }

    public void UpdateActiveFlags()
    {
        foreach (var item in _allItems)
        {
            item.IsActive = item.Profile.Id == (_connection.CurrentProfile?.Id ?? _state.SelectedProfile?.Id);
            item.IsConnected = item.Profile.Id == _connection.CurrentProfile?.Id &&
                               _connection.State == ConnectionState.Connected;
        }
    }

    public void Select(ProfileItem? item)
    {
        if (item == null) return;
        var active = _connection.CurrentProfile;
        var isLive = _connection.State is ConnectionState.Connected or ConnectionState.Connecting or ConnectionState.Reconnecting;
        if (isLive && active != null && active.Id != item.Id)
        {
            var ok = _dialogs.Confirm("Switch server?",
                "The current connection will be restarted with the selected server.", "Switch");
            if (!ok) return;
            _state.SelectProfile(item.Profile);
            UpdateActiveFlags();
            _dashboard.NotifyProfileChanged();
            _navigate("dashboard");
            _ = _dashboard.ConnectProfileAsync(item.Profile);
            return;
        }
        _state.SelectProfile(item.Profile);
        UpdateActiveFlags();
        _dashboard.NotifyProfileChanged();
        _navigate("dashboard");
    }

    private void AddManual()
    {
        var profile = _dialogs.EditProfile(null, "New server");
        if (profile == null) return;
        _state.AddProfile(profile);
        Reload();
        _state.SelectProfile(profile);
        _dashboard.NotifyProfileChanged();
        _dialogs.Info("Server added", $"\"{profile.Name}\" has been saved. Click \"Connect\" on the Home page.");
    }

    private void ImportText(string? initial, bool subscriptionMode)
    {
        var result = _dialogs.ImportConfig(initial ?? "", subscriptionMode);
        if (result != null) _ = ApplyImportAsync(result);
    }

    private void AddFromFile()
    {
        var path = _dialogs.OpenFile("Choose a Saturn configuration", [FilePickerFilters.Config]);
        if (path == null) return;
        try
        {
            var text = File.ReadAllText(path);
            var result = ProfileImporter.Import(text, Path.GetFileNameWithoutExtension(path));
            _ = ApplyImportAsync(result);
        }
        catch (Exception ex)
        {
            _dialogs.Info("Import failed", ex.Message);
        }
    }

    private async Task ImportClipboardAsync()
    {
        try
        {
            var text = await _clipboard.GetTextAsync();
            if (string.IsNullOrWhiteSpace(text))
            {
                _dialogs.Info("Clipboard is empty", "Copy a saturn:// link or a TOML configuration.");
                return;
            }
            var result = ProfileImporter.Import(text);
            await ApplyImportAsync(result);
        }
        catch (Exception ex)
        {
            _dialogs.Info("Import failed", ex.Message);
        }
    }

    public event Action? RulesImported;

    public async Task ApplyImportAsync(ImportResult result)
    {
        try
        {
            var profile = result.Profile;
            if ((string.IsNullOrWhiteSpace(profile.Name) || profile.Name == "Imported server") &&
                !string.IsNullOrWhiteSpace(profile.Endpoint.Hostname))
                profile.Name = profile.Endpoint.Hostname;

            _state.AddProfile(profile);
            Reload();

            if (result.Mode is { } mode)
            {
                _state.Settings.Mode = mode;
                _state.SaveSettings();
            }

            if (result.Rules.Count > 0 || result.FinalAction != null)
            {
                var apply = _dialogs.Confirm("Import rules?",
                    $"Routing rules found in the configuration: {result.Rules.Count}. Add them to the current ones?",
                    "Add");
                if (apply)
                {
                    foreach (var rule in result.Rules)
                    {
                        rule.Id = Guid.NewGuid();
                        _state.Rules.Add(rule);
                    }
                    if (result.FinalAction is { } final) _state.Routing.FinalAction = final;
                    _state.SaveRouting();
                    RulesImported?.Invoke();
                }
            }

            if (result.NeedsSubscriptionFetch || profile.HasSubscription)
            {
                var refresh = await _connection.RefreshSubscriptionAsync(profile);
                Reload();
                if (!refresh.Success)
                {
                    _dialogs.Info("Server added, but the subscription failed to load",
                        refresh.Message + "\n\nThe profile has been saved — refresh the subscription later.");
                }
            }

            var warnings = string.Join("\n", result.Warnings);
            _dialogs.Info("Import complete",
                $"Server \"{profile.Name}\" has been added." + (warnings.Length > 0 ? "\n\n" + warnings : ""));
            _state.SelectProfile(profile);
            _dashboard.NotifyProfileChanged();
        }
        catch (Exception ex)
        {
            _dialogs.Info("Import error", ex.Message);
        }
    }

    private void Edit(ProfileItem? item)
    {
        if (item == null) return;
        var edited = _dialogs.EditProfile(item.Profile, "Server settings");
        if (edited == null) return;
        _state.ReplaceProfile(edited);
        Reload();
        _dashboard.NotifyProfileChanged();
    }

    private async Task DeleteAsync(ProfileItem? item)
    {
        if (item == null) return;
        var ok = _dialogs.Confirm("Delete server?",
            $"\"{item.Name}\" will be deleted together with the saved connection parameters.",
            "Delete", danger: true);
        if (!ok) return;
        if (item.Id == _connection.CurrentProfile?.Id &&
            _connection.State is ConnectionState.Connected or ConnectionState.Connecting)
            await _connection.DisconnectAsync();
        _state.RemoveProfile(item.Profile);
        Reload();
        _dashboard.NotifyProfileChanged();
    }

    private async Task ConnectAsync(ProfileItem? item)
    {
        if (item == null) return;
        _state.SelectProfile(item.Profile);
        UpdateActiveFlags();
        _dashboard.NotifyProfileChanged();
        _navigate("dashboard");
        await _dashboard.ConnectProfileAsync(item.Profile);
    }

    private async Task PingAsync(ProfileItem? item)
    {
        if (item == null) return;
        var ping = await _connection.PingProfileAsync(item.Profile);
        item.SetPing(ping);
        if (ping < 0)
            _dialogs.Info("Server unavailable", $"Failed to connect to {item.Host} over TCP.");
    }

    private async Task RefreshAsync(ProfileItem? item)
    {
        if (item == null) return;
        if (!item.HasSubscription)
        {
            _dialogs.Info("No subscription", "This server was added manually; there is nothing to refresh.");
            return;
        }
        var result = await _connection.RefreshSubscriptionAsync(item.Profile);
        item.RefreshAll();
        Reload();
        _dialogs.Info(result.Success ? "Subscription updated" : "Update error", result.Message);
        _dashboard.NotifyProfileChanged();
    }

    private async Task CopyLinkAsync(ProfileItem? item)
    {
        if (item == null) return;
        try
        {
            var link = DeepLinkCodec.Encode(item.Profile.Endpoint, item.Profile.Name);
            await _clipboard.SetTextAsync(link);
            _dialogs.Info("Link copied",
                "The saturn:// link with the server parameters is in the clipboard. Treat it like a password.");
        }
        catch (Exception ex)
        {
            _dialogs.Info("Error", ex.Message);
        }
    }

    private async Task RefreshAllPingsAsync()
    {
        foreach (var item in _allItems.ToList())
        {
            var ping = await _connection.PingProfileAsync(item.Profile);
            item.SetPing(ping);
        }
    }

    private async Task RefreshAllSubscriptionsAsync()
    {
        foreach (var item in _allItems.Where(i => i.HasSubscription).ToList())
        {
            var result = await _connection.RefreshSubscriptionAsync(item.Profile);
            item.RefreshAll();
            _ = result;
        }
        Reload();
        _dashboard.NotifyProfileChanged();
    }
}
