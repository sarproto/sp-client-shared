using Saturn.Core.Models;
using Saturn.Core.Subscriptions;
using Saturn.Core.Toml;
using Saturn.Core.Utils;

namespace Saturn.Presentation.ViewModels;

public sealed class ProfileEditorViewModel : ObservableObject
{
    private readonly Profile _profile;
    private string _name;
    private string _group;
    private string _notes;
    private string _subscriptionUrl;
    private string _hostname;
    private string _addressesText;
    private string _username;
    private string _password;
    private int _protocolIndex;
    private int _tlsProfileIndex;
    private bool _hasIpv6;
    private bool _antiDpi;
    private bool _skipVerification;
    private string _certificate;
    private string _customSni;
    private string _clientRandom;
    private string _clientRandomAuthKey;
    private string _dnsText;
    private string _status = "";
    private bool _isBusy;
    private string? _error;

    public ProfileEditorViewModel(Profile? existing, string title)
    {
        _profile = existing?.Clone() ?? new Profile { Name = "" };
        _name = _profile.Name;
        _group = _profile.Group;
        _notes = _profile.Notes;
        var e = _profile.Endpoint;
        _subscriptionUrl = e.SubscriptionUrl;
        _hostname = e.Hostname;
        _addressesText = string.Join(Environment.NewLine, e.Addresses);
        _username = e.Username;
        _password = e.Password;
        _protocolIndex = e.UpstreamProtocol == UpstreamProtocol.Http3 ? 1 : 0;
        _tlsProfileIndex = (int)e.TlsProfile;
        _hasIpv6 = e.HasIpv6;
        _antiDpi = e.AntiDpi;
        _skipVerification = e.SkipVerification;
        _certificate = e.Certificate;
        _customSni = e.CustomSni;
        _clientRandom = e.ClientRandom;
        _clientRandomAuthKey = e.ClientRandomAuthKey;
        _dnsText = string.Join(Environment.NewLine, e.DnsUpstreams);
        Title = existing == null ? "New server" : "Server settings";
        IsNew = existing == null;
        if (!string.IsNullOrWhiteSpace(title)) Title = title;
        TlsProfileOptions = TlsProfiles.All.Select(p => p.ToDisplayName()).ToList();
        RefreshSubscriptionCommand = new AsyncRelayCommand(RefreshSubscriptionAsync, () =>
            !IsBusy && !string.IsNullOrWhiteSpace(SubscriptionUrl));
    }

    public string Title { get; }
    public bool IsNew { get; }
    public IReadOnlyList<string> ProtocolOptions { get; } = ["HTTP/2 (TLS)", "HTTP/3 (QUIC)"];
    public IReadOnlyList<string> TlsProfileOptions { get; }
    public AsyncRelayCommand RefreshSubscriptionCommand { get; }

    public string Name
    {
        get => _name;
        set => Set(ref _name, value);
    }

    public string Group
    {
        get => _group;
        set => Set(ref _group, value);
    }

    public string Notes
    {
        get => _notes;
        set => Set(ref _notes, value);
    }

    public string SubscriptionUrl
    {
        get => _subscriptionUrl;
        set
        {
            if (Set(ref _subscriptionUrl, value))
            {
                OnPropertyChanged(nameof(HasSubscription));
                RefreshSubscriptionCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasSubscription => !string.IsNullOrWhiteSpace(SubscriptionUrl);

    public string Hostname
    {
        get => _hostname;
        set => Set(ref _hostname, value);
    }

    public string AddressesText
    {
        get => _addressesText;
        set => Set(ref _addressesText, value);
    }

    public string Username
    {
        get => _username;
        set => Set(ref _username, value);
    }

    public string Password
    {
        get => _password;
        set => Set(ref _password, value);
    }

    public int ProtocolIndex
    {
        get => _protocolIndex;
        set => Set(ref _protocolIndex, value);
    }

    public int TlsProfileIndex
    {
        get => _tlsProfileIndex;
        set => Set(ref _tlsProfileIndex, value);
    }

    public bool HasIpv6
    {
        get => _hasIpv6;
        set => Set(ref _hasIpv6, value);
    }

    public bool AntiDpi
    {
        get => _antiDpi;
        set => Set(ref _antiDpi, value);
    }

    public bool SkipVerification
    {
        get => _skipVerification;
        set => Set(ref _skipVerification, value);
    }

    public string Certificate
    {
        get => _certificate;
        set => Set(ref _certificate, value);
    }

    public string CustomSni
    {
        get => _customSni;
        set => Set(ref _customSni, value);
    }

    public string ClientRandom
    {
        get => _clientRandom;
        set => Set(ref _clientRandom, value);
    }

    public string ClientRandomAuthKey
    {
        get => _clientRandomAuthKey;
        set => Set(ref _clientRandomAuthKey, value);
    }

    public string DnsText
    {
        get => _dnsText;
        set => Set(ref _dnsText, value);
    }

    public string Status
    {
        get => _status;
        private set
        {
            if (Set(ref _status, value)) OnPropertyChanged(nameof(HasStatus));
        }
    }

    public bool HasStatus => !string.IsNullOrWhiteSpace(Status);

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (Set(ref _isBusy, value)) RefreshSubscriptionCommand.RaiseCanExecuteChanged();
        }
    }

    public string? Error
    {
        get => _error;
        private set
        {
            if (Set(ref _error, value)) OnPropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(Error);

    public void ShowError(string message) => Error = message;

    public bool TryBuild(out Profile profile, out string error)
    {
        profile = _profile.Clone();
        error = "";
        var endpoint = profile.Endpoint;
        endpoint.SubscriptionUrl = SubscriptionUrl.Trim();
        endpoint.Hostname = Hostname.Trim();
        endpoint.Addresses = AddressesText
            .Split(['\n', '\r', ',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(a => EndpointConfig.NormalizeAddress(a))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        endpoint.Username = Username.Trim();
        endpoint.Password = Password;
        endpoint.UpstreamProtocol = ProtocolIndex == 1 ? UpstreamProtocol.Http3 : UpstreamProtocol.Http2;
        endpoint.TlsProfile = TlsProfiles.All[Math.Clamp(TlsProfileIndex, 0, TlsProfiles.All.Count - 1)];
        endpoint.HasIpv6 = HasIpv6;
        endpoint.AntiDpi = AntiDpi;
        endpoint.SkipVerification = SkipVerification;
        endpoint.Certificate = Certificate.Trim();
        endpoint.CustomSni = CustomSni.Trim();
        endpoint.ClientRandom = ClientRandom.Trim();
        endpoint.ClientRandomAuthKey = ClientRandomAuthKey.Trim();
        endpoint.DnsUpstreams = DnsText
            .Split(['\n', '\r', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (string.IsNullOrWhiteSpace(endpoint.SubscriptionUrl) && string.IsNullOrWhiteSpace(endpoint.Hostname))
        {
            error = "Enter the server hostname or subscription URL.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(endpoint.SubscriptionUrl))
        {
            if (endpoint.Addresses.Count == 0)
            {
                error = "Enter at least one server address (ip:port or domain:port).";
                return false;
            }
            if (string.IsNullOrWhiteSpace(endpoint.Username) || string.IsNullOrWhiteSpace(endpoint.Password))
            {
                error = "Enter a username and password (or use a subscription).";
                return false;
            }
        }
        if (endpoint.ClientRandom.Length > 0 && !IsHexOrMask(endpoint.ClientRandom))
        {
            error = "Client random must be a hex string like aabbcc or aabbcc/16.";
            return false;
        }
        if (endpoint.ClientRandomAuthKey.Length > 0 && !endpoint.ClientRandomAuthKey.All(Uri.IsHexDigit))
        {
            error = "Auth key must be a hex string.";
            return false;
        }

        profile.Name = string.IsNullOrWhiteSpace(Name)
            ? (string.IsNullOrWhiteSpace(endpoint.Hostname) ? "Subscription" : endpoint.Hostname)
            : Name.Trim();
        profile.Group = Group.Trim();
        profile.Notes = Notes.Trim();
        profile.UpdatedAt = DateTimeOffset.Now;
        profile.PasswordEncrypted = "";
        profile.SubscriptionUrlEncrypted = "";
        return true;
    }

    private static bool IsHexOrMask(string value)
    {
        var parts = value.Split('/');
        if (parts.Length > 2) return false;
        return parts.All(part => part.Length > 0 && part.All(Uri.IsHexDigit));
    }

    private async Task RefreshSubscriptionAsync()
    {
        if (string.IsNullOrWhiteSpace(SubscriptionUrl)) return;
        IsBusy = true;
        Status = "Loading subscription…";
        Error = null;
        try
        {
            var current = _profile.Endpoint.Clone();
            current.SubscriptionUrl = SubscriptionUrl.Trim();
            var result = await SubscriptionClient.FetchAsync(SubscriptionUrl.Trim(), current);
            var endpoint = result.Endpoint;
            Hostname = endpoint.Hostname;
            AddressesText = string.Join(Environment.NewLine, endpoint.Addresses);
            Username = endpoint.Username;
            Password = endpoint.Password;
            ProtocolIndex = endpoint.UpstreamProtocol == UpstreamProtocol.Http3 ? 1 : 0;
            TlsProfileIndex = (int)endpoint.TlsProfile;
            HasIpv6 = endpoint.HasIpv6;
            AntiDpi = endpoint.AntiDpi;
            SkipVerification = endpoint.SkipVerification;
            Certificate = endpoint.Certificate;
            CustomSni = endpoint.CustomSni;
            ClientRandom = endpoint.ClientRandom;
            ClientRandomAuthKey = endpoint.ClientRandomAuthKey;
            DnsText = string.Join(Environment.NewLine, endpoint.DnsUpstreams);
            _profile.Endpoint.SubscriptionLastFetchedAt = endpoint.SubscriptionLastFetchedAt;
            if (string.IsNullOrWhiteSpace(Name) && !string.IsNullOrWhiteSpace(result.ServerName))
                Name = result.ServerName!;
            Status = "Subscription loaded · " + DateTime.Now.ToString("HH:mm:ss");
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            Status = "Failed to load the subscription";
        }
        finally
        {
            IsBusy = false;
        }
    }
}
