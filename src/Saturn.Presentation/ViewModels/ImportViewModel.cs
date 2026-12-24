using System.Text;
using Saturn.Core.Models;
using Saturn.Core.Toml;
using Saturn.Presentation.Services;

namespace Saturn.Presentation.ViewModels;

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
        set { if (Set(ref _text, value)) Parse(); }
    }

    public string Preview { get => _preview; private set => Set(ref _preview, value); }
    public string Error { get => _error; private set { if (Set(ref _error, value)) OnPropertyChanged(nameof(HasError)); } }
    public bool HasError => !string.IsNullOrWhiteSpace(Error);
    public string Kind { get => _kind; private set => Set(ref _kind, value); }
    public bool IsValid { get => _isValid; private set => Set(ref _isValid, value); }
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
                ImportKind.DeepLink => "saturn://v1 link",
                ImportKind.SubscriptionUrl => "Subscription URL",
                ImportKind.SubscriptionJson => "Subscription JSON",
                _ => "Saturn TOML configuration",
            };
            var ep = result.Profile.Endpoint;
            var builder = new StringBuilder();
            builder.AppendLine("Name: " + result.Profile.Name);
            if (ep.Addresses.Count > 0)
                builder.AppendLine("Server: " + string.Join(", ", ep.Addresses));
            builder.AppendLine("SNI: " + ep.EffectiveSni);
            builder.AppendLine("Transport: " + ep.Transport.ToDisplayName());
            builder.AppendLine("Stealth: " + (ep.Stealth ? "Enabled (H3/H2 decoy)" : "Disabled"));
            if (!string.IsNullOrWhiteSpace(ep.PinSha256))
                builder.AppendLine("TLS pin: " + ep.PinSha256[..Math.Min(16, ep.PinSha256.Length)] + "…");
            if (!string.IsNullOrWhiteSpace(ep.DevicePublicKey))
                builder.AppendLine("Device key: " + ep.DevicePublicKey[..Math.Min(16, ep.DevicePublicKey.Length)] + "…");
            if (!string.IsNullOrWhiteSpace(ep.SubscriptionUrl))
                builder.AppendLine("Subscription: yes");
            if (ep.DnsUpstreams.Count > 0)
                builder.AppendLine("DNS: " + string.Join(", ", ep.DnsUpstreams));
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
