using System.Net;
using TrustTunnel.AppLogic;
using TrustTunnel.Core.Models;
using TrustTunnel.Core.Platform;
using TrustTunnel.Core.State;
using TrustTunnel.Core.Toml;
using TrustTunnel.Presentation.Services;

namespace TrustTunnel.Tests;

internal sealed class FakeVpnBackend : IVpnBackend
{
    public FakeVpnSession? LastSession { get; private set; }
    public VpnSessionRequest? LastRequest { get; private set; }
    public int StaleCleanupCount { get; private set; }
    public Func<VpnSessionRequest, FakeVpnSession>? SessionFactory { get; set; }

    public IVpnSession CreateSession(VpnSessionRequest request)
    {
        LastRequest = request;
        LastSession = SessionFactory?.Invoke(request) ?? new FakeVpnSession();
        return LastSession;
    }

    public void RecoverStaleProcesses(AppSettings settings) => StaleCleanupCount++;
}

internal sealed class FakeVpnSession : IVpnSession
{
    public VpnSessionState State { get; private set; } = VpnSessionState.Stopped;
    public string? LastError { get; private set; }
    public int ProcessId => 4242;
    public string? ConfigPath { get; set; } = "fake-config.toml";
    public IReadOnlyList<string> Warnings { get; set; } = [];
    public VpnTrafficCounters Traffic { get; set; } = new();
    public Exception? StartException { get; set; }
    public int StartCount { get; private set; }
    public int StopCount { get; private set; }
    public int DisposeCount { get; private set; }

    public event Action<VpnSessionState>? StateChanged;
    public event Action<int>? ProcessExited;

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        StartCount++;
        if (StartException != null)
        {
            if (StartException is not ElevationRequiredException)
            {
                LastError = StartException.Message;
                SetState(VpnSessionState.Failed);
            }
            throw StartException;
        }
        SetState(VpnSessionState.Connected);
        return Task.CompletedTask;
    }

    public Task StopAsync(TimeSpan? timeout = null)
    {
        StopCount++;
        SetState(VpnSessionState.Stopped);
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        DisposeCount++;
        return ValueTask.CompletedTask;
    }

    public void SetState(VpnSessionState state)
    {
        State = state;
        StateChanged?.Invoke(state);
    }

    public void SimulateRecovering() => SetState(VpnSessionState.Recovering);
    public void SimulateWaitingForNetwork() => SetState(VpnSessionState.WaitingForNetwork);

    public void SimulateFailure(string error)
    {
        LastError = error;
        SetState(VpnSessionState.Failed);
        ProcessExited?.Invoke(1);
    }
}

internal sealed class FakeSystemProxy : ISystemProxy
{
    public bool IsSupported { get; set; } = true;
    public bool Active { get; private set; }
    public string LastHostPort { get; private set; } = "";
    public SystemProxySnapshot? Restored { get; private set; }
    public int CaptureCount { get; private set; }
    public int EnableCount { get; private set; }
    public int DisableCount { get; private set; }

    public SystemProxySnapshot Capture()
    {
        CaptureCount++;
        return new SystemProxySnapshot
        {
            Existed = true, ProxyEnable = 0, ProxyServer = "previous:8080", ProxyOverride = "<local>",
        };
    }

    public void Enable(string hostPort, string? bypass = null)
    {
        EnableCount++;
        LastHostPort = hostPort;
        Active = true;
    }

    public void Disable()
    {
        DisableCount++;
        Active = false;
    }

    public void Restore(SystemProxySnapshot snapshot)
    {
        Restored = snapshot;
        Active = false;
    }

    public bool IsOurProxyActive(string hostPort) => Active && LastHostPort == hostPort;
}

internal sealed class FakePrivileges : IPrivilegeService
{
    public bool IsElevated { get; set; } = true;
    public bool IsElevationSupported { get; set; } = true;
    public string ExecutablePath { get; set; } = "TrustTunnelUI";
    public bool RelaunchResult { get; set; } = true;
    public int RelaunchCount { get; private set; }

    public bool RelaunchElevated(string arguments)
    {
        RelaunchCount++;
        return RelaunchResult;
    }
}

internal sealed class FakeNetworkProbe : INetworkProbe
{
    public int PingResult { get; set; } = 42;
    public string ExternalIpResult { get; set; } = "203.0.113.7";
    public string? LastProxy { get; private set; }
    public int PingCount { get; private set; }

    public Task<int> TcpPingAsync(string host, int port, int timeoutMs = 3000,
        CancellationToken cancellationToken = default)
    {
        PingCount++;
        return Task.FromResult(PingResult);
    }

    public Task<string> GetExternalIpAsync(string? proxyHostPort = null,
        CancellationToken cancellationToken = default)
    {
        LastProxy = proxyHostPort;
        return Task.FromResult(ExternalIpResult);
    }
}

internal sealed class FakeEngineManager : IEngineManager
{
    public string ExecutableFileName { get; set; } = "trusttunnel_client.exe";
    public string? BundledExecutablePath { get; set; } = "engine/trusttunnel_client.exe";
    public EngineInfo? FindResult { get; set; } = new("engine/trusttunnel_client.exe", "engine", "1.2.3", true);
    public EngineDownloadResult DownloadResult { get; set; } = new("1.2.4", "trusttunnel-windows-x86_64.zip");
    public int FindCalls { get; private set; }
    public int DownloadCalls { get; private set; }

    public EngineInfo? Find(string? configuredPath = null)
    {
        FindCalls++;
        return FindResult;
    }

    public Task<EngineDownloadResult> DownloadLatestAsync(
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        DownloadCalls++;
        progress?.Report((100, "Готово"));
        return Task.FromResult(DownloadResult);
    }
}

internal sealed class FakeStartupService : IStartupService
{
    public bool IsSupported { get; set; } = true;
    public bool Enabled { get; private set; }
    public bool IsEnabled() => Enabled;
    public void SetEnabled(bool enabled) => Enabled = enabled;
}

internal sealed class FakeUrlProtocolService : IUrlProtocolService
{
    public bool IsSupported { get; set; } = true;
    public bool Registered { get; private set; }
    public bool IsRegistered() => Registered;
    public void Register() => Registered = true;
    public void Unregister() => Registered = false;
}

internal sealed class FakeDialogService : IDialogService
{
    public Profile? ProfileToEdit { get; set; }
    public ImportResult? ImportResult { get; set; }
    public RoutingRule? RuleToEdit { get; set; }
    public bool ConfirmResult { get; set; } = true;
    public string? FileToOpen { get; set; }
    public string? FileToSave { get; set; }
    public List<string> Infos { get; } = [];
    public List<string> Confirms { get; } = [];

    public Profile? EditProfile(Profile? existing, string title = "") => ProfileToEdit;
    public ImportResult? ImportConfig(string initialText = "", bool subscriptionMode = false) => ImportResult;
    public RoutingRule? EditRule(RoutingRule? existing) => RuleToEdit;

    public bool Confirm(string title, string message, string primary = "OK", bool danger = false)
    {
        Confirms.Add(title);
        return ConfirmResult;
    }

    public void Info(string title, string message) => Infos.Add(title);
    public string? OpenFile(string title, IReadOnlyList<FilePickerFilter> filters) => FileToOpen;
    public string? SaveFile(string title, IReadOnlyList<FilePickerFilter> filters, string suggestedFileName) => FileToSave;
}

internal sealed class FakeClipboardService : IClipboardService
{
    public string? Text { get; set; }
    public Task<string?> GetTextAsync() => Task.FromResult(Text);
    public Task SetTextAsync(string text)
    {
        Text = text;
        return Task.CompletedTask;
    }
}

internal sealed class FakeShellLauncher : IShellLauncher
{
    public List<string> Folders { get; } = [];
    public List<string> Urls { get; } = [];
    public void OpenFolder(string path) => Folders.Add(path);
    public void OpenUrl(string url) => Urls.Add(url);
}

internal sealed class FakeThemeService : IThemeService
{
    public List<AppTheme> Applied { get; } = [];
    public void Apply(AppTheme theme) => Applied.Add(theme);
}

internal sealed class FakeAppLifecycle : IAppLifecycle
{
    public string Version { get; set; } = "1.0.0";
    public string PlatformName { get; set; } = "TestOS";
    public bool ShutDown { get; private set; }
    public void Shutdown() => ShutDown = true;
}

/// <summary>
/// Fully in-memory host environment: proves that core logic and view models run without WPF or Windows.
/// </summary>
internal sealed class TestHarness : IAsyncDisposable
{
    public string Root { get; }
    public AppPaths Paths { get; }
    public AppState State { get; }
    public FakeVpnBackend Backend { get; } = new();
    public FakeSystemProxy SystemProxy { get; } = new();
    public FakePrivileges Privileges { get; } = new();
    public FakeNetworkProbe NetworkProbe { get; } = new();
    public FakeEngineManager EngineManager { get; } = new();
    public FakeStartupService Startup { get; } = new();
    public FakeUrlProtocolService Protocol { get; } = new();
    public FakeDialogService Dialogs { get; } = new();
    public FakeClipboardService Clipboard { get; } = new();
    public FakeShellLauncher Shell { get; } = new();
    public FakeThemeService Theme { get; } = new();
    public FakeAppLifecycle Lifecycle { get; } = new();
    public ConnectionController Connection { get; }
    public PresentationServices Services { get; }

    public TestHarness(bool elevated = true, FakeVpnSession? session = null)
    {
        Root = Path.Combine(Path.GetTempPath(), "ttui-tests-" + Guid.NewGuid().ToString("N"));
        Paths = new AppPaths(Root, Path.Combine(AppContext.BaseDirectory, "engine"));
        Paths.EnsureRoot();
        State = new AppState(Paths, new Base64SecretProtector());
        State.Settings.ProxyPort = TestUtil.FreeTcpPort();
        State.Settings.EngineSocksPort = TestUtil.FreeTcpPort();
        Privileges.IsElevated = elevated;
        if (session != null) Backend.SessionFactory = _ => session;
        Connection = new ConnectionController(State, Backend, Paths, SystemProxy, Privileges,
            NetworkProbe, new ImmediateUiDispatcher());
        Services = new PresentationServices
        {
            State = State,
            Connection = Connection,
            Paths = Paths,
            Privileges = Privileges,
            NetworkProbe = NetworkProbe,
            EngineManager = EngineManager,
            Startup = Startup,
            ProtocolRegistration = Protocol,
            Dispatcher = new ImmediateUiDispatcher(),
            Dialogs = Dialogs,
            Clipboard = Clipboard,
            Shell = Shell,
            Theme = Theme,
            Lifecycle = Lifecycle,
        };
    }

    public Profile AddProfile(string name = "Test server")
    {
        var profile = new Profile
        {
            Name = name,
            Endpoint = new EndpointConfig
            {
                Hostname = "vpn.example.com",
                Addresses = ["203.0.113.10:443"],
                Username = "user",
                Password = "secret-password",
            },
        };
        State.AddProfile(profile);
        return profile;
    }

    public async ValueTask DisposeAsync()
    {
        try { await Connection.DisposeAsync(); } catch { /* ignore */ }
        try { Directory.Delete(Root, recursive: true); } catch { /* ignore */ }
    }
}
