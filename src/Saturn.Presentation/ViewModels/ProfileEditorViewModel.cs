using Saturn.Core.Crypto;
using Saturn.Core.Models;
using Saturn.Core.Subscriptions;
using Saturn.Presentation.Services;

namespace Saturn.Presentation.ViewModels;

public sealed class ProfileEditorViewModel : ObservableObject
{
    private readonly Profile _profile;
    private readonly IClipboardService _clipboard;
    private string _name;
    private string _group;
    private string _notes;
    private string _subscriptionUrl;
    private string _sni;
    private string _addressesText;
    private string _pinSha256;
    private string _devicePrivateKey;
    private string _devicePublicKey;
    private string _enrollGrant;
    private int _transportIndex;
    private bool _stealth;
    private bool _padding;
    private bool _hasIpv6;
    private string _certificate;
    private string _dnsText;
    private string _status = "";
    private bool _isBusy;
    private string? _error;

    public ProfileEditorViewModel(Profile? existing, string title, IClipboardService? clipboard = null)
    {
        _clipboard = clipboard ?? NullClipboardService.Instance;
        _profile = existing?.Clone() ?? new Profile { Name = "" };
        _name = _profile.Name;
        _group = _profile.Group;
        _notes = _profile.Notes;
        var e = _profile.Endpoint;
        _subscriptionUrl = e.SubscriptionUrl;
        _sni = e.EffectiveSni;
        _addressesText = string.Join(Environment.NewLine, e.Addresses);
        _pinSha256 = e.PinSha256;
        _devicePrivateKey = e.DevicePrivateKey;
        _devicePublicKey = e.DevicePublicKey;
        if (string.IsNullOrWhiteSpace(_devicePublicKey) && Ed25519.IsValidHex32(_devicePrivateKey))
            _devicePublicKey = Ed25519.DerivePublicKeyHex(_devicePrivateKey);
        _enrollGrant = e.EnrollGrant;
        _transportIndex = (int)e.Transport;
        _stealth = e.Stealth;
        _padding = e.Padding;
        _hasIpv6 = e.HasIpv6;
        _certificate = e.Certificate;
        _dnsText = string.Join(Environment.NewLine, e.DnsUpstreams);
        Title = existing == null ? "New server" : "Server settings";
        IsNew = existing == null;
        if (!string.IsNullOrWhiteSpace(title)) Title = title;
        TransportOptions = SaturnTransports.All.Select(t => t.ToDisplayName()).ToList();
        GenerateKeypairCommand = new RelayCommand(GenerateKeypair);
        CopyPublicKeyCommand = new AsyncRelayCommand(CopyPublicKeyAsync, () => !string.IsNullOrWhiteSpace(DevicePublicKey));
        RefreshSubscriptionCommand = new AsyncRelayCommand(RefreshSubscriptionAsync, () =>
            !IsBusy && !string.IsNullOrWhiteSpace(SubscriptionUrl));
    }

    public string Title { get; }
    public bool IsNew { get; }
    public IReadOnlyList<string> TransportOptions { get; }
    public RelayCommand GenerateKeypairCommand { get; }
    public AsyncRelayCommand CopyPublicKeyCommand { get; }
    public AsyncRelayCommand RefreshSubscriptionCommand { get; }

    public string Name { get => _name; set => Set(ref _name, value); }
    public string Group { get => _group; set => Set(ref _group, value); }
    public string Notes { get => _notes; set => Set(ref _notes, value); }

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
    public string Sni { get => _sni; set => Set(ref _sni, value); }
    public string AddressesText { get => _addressesText; set => Set(ref _addressesText, value); }
    public string PinSha256 { get => _pinSha256; set => Set(ref _pinSha256, value); }

    public string DevicePrivateKey
    {
        get => _devicePrivateKey;
        set
        {
            if (!Set(ref _devicePrivateKey, value)) return;
            if (Ed25519.IsValidHex32(value))
            {
                try { DevicePublicKey = Ed25519.DerivePublicKeyHex(value); }
                catch { DevicePublicKey = ""; }
            }
            else
            {
                DevicePublicKey = "";
            }
        }
    }

    public string DevicePublicKey
    {
        get => _devicePublicKey;
        private set
        {
            if (Set(ref _devicePublicKey, value))
                CopyPublicKeyCommand.RaiseCanExecuteChanged();
        }
    }

    public string EnrollGrant { get => _enrollGrant; set => Set(ref _enrollGrant, value); }
    public int TransportIndex { get => _transportIndex; set => Set(ref _transportIndex, value); }
    public bool Stealth { get => _stealth; set => Set(ref _stealth, value); }
    public bool Padding { get => _padding; set => Set(ref _padding, value); }
    public bool HasIpv6 { get => _hasIpv6; set => Set(ref _hasIpv6, value); }
    public string Certificate { get => _certificate; set => Set(ref _certificate, value); }
    public string DnsText { get => _dnsText; set => Set(ref _dnsText, value); }

    public string Status
    {
        get => _status;
        private set { if (Set(ref _status, value)) OnPropertyChanged(nameof(HasStatus)); }
    }
    public bool HasStatus => !string.IsNullOrWhiteSpace(Status);

    public bool IsBusy
    {
        get => _isBusy;
        private set { if (Set(ref _isBusy, value)) RefreshSubscriptionCommand.RaiseCanExecuteChanged(); }
    }

    public string? Error
    {
        get => _error;
        private set { if (Set(ref _error, value)) OnPropertyChanged(nameof(HasError)); }
    }
    public bool HasError => !string.IsNullOrWhiteSpace(Error);

    public void ShowError(string message) => Error = message;

    private void GenerateKeypair()
    {
        var (priv, pub) = Ed25519.GenerateKeyPair();
        DevicePrivateKey = priv;
        DevicePublicKey = pub;
        Status = "Generated new Ed25519 device key pair";
        Error = null;
    }

    private async Task CopyPublicKeyAsync()
    {
        if (string.IsNullOrWhiteSpace(DevicePublicKey)) return;
        await _clipboard.SetTextAsync(DevicePublicKey);
        Status = "Device public key copied";
    }

    public bool TryBuild(out Profile profile, out string error)
    {
        profile = _profile.Clone();
        error = "";
        var endpoint = profile.Endpoint;
        endpoint.SubscriptionUrl = SubscriptionUrl.Trim();
        endpoint.Hostname = Sni.Trim();
        endpoint.CustomSni = Sni.Trim();
        endpoint.Addresses = AddressesText
            .Split(['\n', '\r', ',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(a => EndpointConfig.NormalizeAddress(a))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        endpoint.PinSha256 = PinSha256.Trim().ToLowerInvariant();
        endpoint.DevicePrivateKey = DevicePrivateKey.Trim().ToLowerInvariant();
        endpoint.EnrollGrant = EnrollGrant.Trim();
        endpoint.Transport = SaturnTransports.All[Math.Clamp(TransportIndex, 0, SaturnTransports.All.Count - 1)];
        endpoint.Stealth = Stealth;
        endpoint.Padding = Padding;
        endpoint.HasIpv6 = HasIpv6;
        endpoint.Certificate = Certificate.Trim();
        endpoint.DnsUpstreams = DnsText
            .Split(['\n', '\r', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (string.IsNullOrWhiteSpace(endpoint.SubscriptionUrl))
        {
            if (endpoint.Addresses.Count == 0)
            {
                error = "Enter at least one server address (host:port).";
                return false;
            }
            if (!Ed25519.IsValidHex32(endpoint.DevicePrivateKey))
            {
                error = "Enter a valid 64-character hex Ed25519 device private key (or click Generate).";
                return false;
            }
        }
        if (endpoint.PinSha256.Length > 0 && !Ed25519.IsValidHex32(endpoint.PinSha256))
        {
            error = "SHA-256 certificate pin must be 64 hexadecimal characters.";
            return false;
        }
        endpoint.EnsurePublicKeyDerived();

        profile.Name = string.IsNullOrWhiteSpace(Name)
            ? (string.IsNullOrWhiteSpace(endpoint.EffectiveSni) ? "Saturn Server" : endpoint.EffectiveSni)
            : Name.Trim();
        profile.Group = Group.Trim();
        profile.Notes = Notes.Trim();
        profile.UpdatedAt = DateTimeOffset.Now;
        profile.DevicePrivateKeyEncrypted = "";
        profile.EnrollGrantEncrypted = "";
        profile.SubscriptionUrlEncrypted = "";
        return true;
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
            Sni = endpoint.EffectiveSni;
            AddressesText = string.Join(Environment.NewLine, endpoint.Addresses);
            PinSha256 = endpoint.PinSha256;
            if (!string.IsNullOrWhiteSpace(endpoint.DevicePrivateKey))
                DevicePrivateKey = endpoint.DevicePrivateKey;
            if (!string.IsNullOrWhiteSpace(endpoint.EnrollGrant))
                EnrollGrant = endpoint.EnrollGrant;
            TransportIndex = (int)endpoint.Transport;
            Stealth = endpoint.Stealth;
            Padding = endpoint.Padding;
            HasIpv6 = endpoint.HasIpv6;
            Certificate = endpoint.Certificate;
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
