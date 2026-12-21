using System.Text;
using TrustTunnel.Core.Models;
using TrustTunnel.Core.Toml;
using TrustTunnel.Presentation.Services;

namespace TrustTunnel.Presentation.ViewModels;

public sealed class ImportViewModel : ObservableObject
{
    private readonly IClipboardService _clipboard;
    private string _text = "";
    private string _preview = "";
    private string _error = "";
    private string _kind = "";
    private bool _isValid;
    private ImportResult? _result;

    public ImportViewModel(string initialText = "", IClipboardService? clipboard = null)
    {
        _clipboard = clipboard ?? NullClipboardService.Instance;
        PasteCommand = new AsyncRelayCommand(PasteAsync);
        CheckCommand = new RelayCommand(Parse);
        _text = initialText;
        if (!string.IsNullOrWhiteSpace(initialText)) Parse();
    }

    public AsyncRelayCommand PasteCommand { get; }
    public RelayCommand CheckCommand { get; }

    public string Text
    {
        get => _text;
        set
        {
            if (!Set(ref _text, value)) return;
            Parse();
        }
    }

    public string Preview
    {
        get => _preview;
        private set => Set(ref _preview, value);
    }

    public string Error
    {
        get => _error;
        private set
        {
            if (Set(ref _error, value)) OnPropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(Error);
    public string Kind
    {
        get => _kind;
        private set => Set(ref _kind, value);
    }

    public bool IsValid
    {
        get => _isValid;
        private set => Set(ref _isValid, value);
    }

    public ImportResult? Result => _result;

    public void Parse()
    {
        _result = null;
        IsValid = false;
        Preview = "";
        Error = "";
        Kind = "";
        var text = Text.Trim();
        if (text.Length == 0) return;
        try
        {
            var result = ProfileImporter.Import(text);
            _result = result;
            IsValid = true;
            Kind = result.Kind switch
            {
                ImportKind.DeepLink => "tt:// deep-link",
                ImportKind.SubscriptionUrl => "Subscription URL",
                ImportKind.SubscriptionJson => "Subscription JSON",
                _ => "TOML configuration",
            };
            var builder = new StringBuilder();
            builder.AppendLine("Name: " + result.Profile.Name);
            if (result.Profile.Endpoint.Hostname.Length > 0)
                builder.AppendLine("Hostname: " + result.Profile.Endpoint.Hostname);
            if (result.Profile.Endpoint.Addresses.Count > 0)
                builder.AppendLine("Address: " + string.Join(", ", result.Profile.Endpoint.Addresses));
            builder.AppendLine("Protocol: " + (result.Profile.Endpoint.UpstreamProtocol == UpstreamProtocol.Http3
                ? "HTTP/3 (QUIC)"
                : "HTTP/2 (TLS)"));
            builder.AppendLine("TLS profile: " + result.Profile.Endpoint.TlsProfile.ToDisplayName());
            if (result.Profile.Endpoint.SubscriptionUrl.Length > 0)
                builder.AppendLine("Subscription: yes");
            if (result.Profile.Endpoint.DnsUpstreams.Count > 0)
                builder.AppendLine("DNS: " + string.Join(", ", result.Profile.Endpoint.DnsUpstreams));
            if (result.Mode != null)
                builder.AppendLine("Mode: " + (result.Mode == ConnectionMode.Tun ? "TUN" : "Proxy"));
            if (result.Rules.Count > 0)
                builder.AppendLine("Rules: " + result.Rules.Count);
            if (result.Warnings.Count > 0)
                builder.AppendLine("Warnings: " + string.Join("; ", result.Warnings));
            Preview = builder.ToString().TrimEnd();
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
    }

    private async Task PasteAsync()
    {
        try
        {
            var text = await _clipboard.GetTextAsync();
            if (!string.IsNullOrEmpty(text)) Text = text;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
    }
}
