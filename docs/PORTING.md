# Porting TrustTunnel UI to macOS, iOS and Android

The application is split into a **portable core** and **thin platform adapters**. Everything that does
not depend on a specific OS (models, import/export, routing, subscriptions, connection control,
auto-reconnect, ViewModels) lives in plain `net10.0` libraries. The WPF project `TrustTunnel.App` and
`TrustTunnel.Platform.Windows` are just one of the possible application "heads".

To get a macOS, iOS or Android version, write a **new UI head** and **platform adapters** without
touching the business logic. iOS/Android also need their own `IVpnBackend` (a native tunnel instead of
the `trusttunnel_client` child process).

## 1. Layers and projects

```text
┌──────────────────────────── UI head (rewritten per platform) ─────────────────────────────────────┐
│  TrustTunnel.App (WPF, Windows)      upcoming: MAUI / Avalonia / SwiftUI / Jetpack Compose       │
│  XAML screens, tray, themes, dialogs, WPF implementations of TrustTunnel.Presentation.Services   │
└───────────────────────────────────────────────┬───────────────────────────────────────────────────┘
                                                │
┌──────────────────────────── Platform-independent layer (net10.0) ────────────────────────────────┐
│  TrustTunnel.Presentation   ViewModels, commands, IDialogService, IClipboardService,              │
│                             IShellLauncher, IThemeService, IAppLifecycle, PresentationServices   │
│  TrustTunnel.AppLogic       ConnectionController: connect, reconnect, subscriptions,              │
│                             status, traffic, runtime state                                        │
│  TrustTunnel.Desktop        DesktopVpnBackend: official engine process + local router            │
│  TrustTunnel.Routing        SocksRouter: mixed HTTP/SOCKS5, UDP relay, rules                      │
│  TrustTunnel.Engine         EngineRunner/EngineLocator: engine process launch, log parsing       │
│  TrustTunnel.Core           models, DeepLink, TOML, subscriptions, rules, stores and CONTRACTS    │
│                             (TrustTunnel.Core.Platform.*)                                         │
└───────────────────────────────────────────────┬───────────────────────────────────────────────────┘
                                                │ contract implementations
┌──────────────────────────── Platform adapters ────────────────────────────────────────────────────┐
│  TrustTunnel.Platform.Windows (net10.0-windows): DPAPI, WinINet, UAC, Registry, Wintun, TCP PID   │
│  upcoming: TrustTunnel.Platform.Mac, .iOS, .Android, .Maui                                        │
└───────────────────────────────────────────────────────────────────────────────────────────────────┘
```

| Project | TFM | Purpose |
| --- | --- | --- |
| `src/TrustTunnel.Core` | `net10.0` | Domain models, `tt://`/TOML/JSON codecs, rules and matcher, subscriptions, `AppState`, stores and all port interfaces in `TrustTunnel.Core.Platform` |
| `src/TrustTunnel.Engine` | `net10.0` | Start/stop of the official engine process, release download, log parsing. OS specifics live in `IEnginePlatform` |
| `src/TrustTunnel.Routing` | `net10.0` | Local mixed HTTP/SOCKS5 router, UDP relay, statistics |
| `src/TrustTunnel.Desktop` | `net10.0` | `DesktopVpnBackend`/`DesktopVpnSession` and `ProcessEngineManager`: the "engine + router" bundle for desktop |
| `src/TrustTunnel.AppLogic` | `net10.0` | `ConnectionController` — session orchestration, system proxy, auto-reconnect, ping, external IP |
| `src/TrustTunnel.Presentation` | `net10.0` | `MainViewModel`, `DashboardViewModel`, `ServersViewModel`, `RoutingViewModel`, `LogsViewModel`, `SettingsViewModel`, editors, `PresentationServices` |
| `src/TrustTunnel.Platform.Windows` | `net10.0-windows` | Windows adapters: `DpapiSecretProtector`, `WindowsSystemProxy`, `WindowsPrivilegeService`, `WindowsStartupService`, `WindowsProtocolService`, `WindowsProcessResolver`, `WindowsTrafficMeter`, `WindowsEnginePlatform` |
| `src/TrustTunnel.App` | `net10.0-windows` | WPF head: XAML, converters, tray, WPF dialogs, `AppServices` (composition root) |

Dependencies only point downward. `TrustTunnel.AppLogic` knows nothing about `TrustTunnel.Desktop`,
`Engine`, `Routing` or WPF — this is guarded by the architecture tests
(`tests/TrustTunnel.Shared.Tests/ArchitectureTests.cs` in this repository).

## 2. Platform contracts

All ports live in `src/TrustTunnel.Core/Platform`. These are the only places that have to be implemented
for a new OS.

| Contract | Purpose | Windows | macOS | iOS | Android |
| --- | --- | --- | --- | --- | --- |
| `IVpnBackend`, `IVpnSession` | Start/stop VPN, state events, traffic and rule counters | `DesktopVpnBackend` | `DesktopVpnBackend` **or** NetworkExtension | `NEPacketTunnelProvider` + embedded TrustTunnel library | `VpnService` + embedded TrustTunnel library |
| `IAppPaths` | Where `settings.json`, `profiles.json`, `routing.json`, `state.json`, logs and runtime live | `AppPaths(%LocalAppData%\TrustTunnelUI, engine\)` | `~/Library/Application Support/TrustTunnelUI` | App container (`FileSystem.AppDataDirectory`) | `Context.FilesDir` |
| `ISecretProtector` | Encryption of passwords and subscription URLs at rest | `DpapiSecretProtector` | Keychain Services | Keychain (`kSecClassGenericPassword`) | Android Keystore / EncryptedSharedPreferences |
| `ISystemProxy` | Enable/restore the system proxy in Proxy mode | `WindowsSystemProxy` (WinINet) | `networksetup`/SystemConfiguration | `UnsupportedSystemProxy` | `UnsupportedSystemProxy` |
| `IProcessResolver` | Process-name routing rules | `WindowsProcessResolver` (TCP owner PID) | libproc / `nettop` (if needed) | `NullProcessResolver` | `NullProcessResolver` |
| `IPrivilegeService` | Privilege check/elevation for TUN | `WindowsPrivilegeService` (UAC) | `IsElevationSupported=false`, `IsElevated=true` | `IsElevationSupported=false`, `IsElevated=true` | `IsElevationSupported=false`, `IsElevated=true` |
| `IStartupService` | Launch at login | `WindowsStartupService` (Registry Run) | LaunchAgent / `SMAppService` | not supported | not supported (or WorkManager) |
| `IUrlProtocolService` | `tt://` registration | `WindowsProtocolService` | `CFBundleURLTypes` in `Info.plist` | `CFBundleURLTypes` in `Info.plist` | `<intent-filter>` in `AndroidManifest.xml` |
| `ITrafficMeter` | TUN adapter bytes for the chart | `WindowsTrafficMeter` | `getifaddrs`/sysctl | `NEPacketTunnelFlow` | `TrafficStats`/accounting in `VpnService` |
| `INetworkProbe` | TCP ping and external IP | `NetworkProbe` (shared) | `NetworkProbe` | `NetworkProbe` | `NetworkProbe` |
| `IEngineManager` | Engine discovery/download and engine info in settings | `ProcessEngineManager` + `WindowsEnginePlatform` | `ProcessEngineManager` with the macOS platform or an "embedded library" stub | "embedded in the app" stub | "embedded in the app" stub |
| `IUiDispatcher` | Marshalling to the UI thread | `WpfUiDispatcher` | `MainThread.BeginInvokeOnMainThread` (MAUI) | `MainThread.BeginInvokeOnMainThread` | `MainThread.BeginInvokeOnMainThread` |

UI-level contracts live in `TrustTunnel.Presentation.Services`:

- `IDialogService` — profile/rule/import editors, `Confirm`, `Info`, `OpenFile`/`SaveFile` with
  **neutral** `FilePickerFilter` values (no WPF syntax like `*.toml|*.toml`).
- `IClipboardService` — asynchronous `GetTextAsync`/`SetTextAsync`.
- `IShellLauncher` — open a folder or URL.
- `IThemeService` — apply `AppTheme` (`Dark`/`Light`/`System`).
- `IAppLifecycle` — version, platform name for the settings screen, `Shutdown()` after an elevated restart.

## 3. Key idea: `IVpnBackend` instead of the engine process

`ConnectionController` does not start `trusttunnel_client` and does not bring up `SocksRouter` directly.
Instead it does:

```csharp
var request = new VpnSessionRequest
{
    Profile = profile.Clone(),
    Settings = settings.Clone(),
    Mode = mode,
    Rules = rules.Select(r => r.Clone()).ToList(),
    Routing = routing.Clone(),
};
var session = backend.CreateSession(request);
await session.StartAsync(ct);   // completes in the Connected state or throws
// session.StateChanged / session.ProcessExited / session.Traffic
```

Therefore:

- **Windows / macOS (desktop)**: `TrustTunnel.Desktop.DesktopVpnBackend` writes the TOML, starts the
  official `trusttunnel_client`, brings up `SocksRouter` in Proxy mode and exposes its statistics.
- **iOS**: child processes are forbidden. Implement `IVpnSession` that passes the configuration to a
  `NEPacketTunnelProvider` extension and runs TrustTunnel as an embedded Rust/C library (or over a
  socket to the extension). Take the `Connected/Recovering/WaitingForNetwork/Failed` events from the
  tunnel state and `Traffic` from the `NEPacketTunnelFlow` counters.
- **Android**: implement `IVpnSession` on top of `VpnService` + the embedded TrustTunnel library.
  `Traffic` comes from `VpnService`/`TrafficStats`; `Recovering`/`WaitingForNetwork` come from your own
  logic.
- **macOS**: you can reuse `DesktopVpnBackend` (if the engine builds for macOS and spawning a process is
  allowed), or build an iOS-like implementation on `NEPacketTunnelProvider`.

`DesktopVpnBackend` does not reference Windows APIs and is itself portable to macOS/Linux — it only
needs `IEnginePlatform` (binary name, release asset marker, runtime file list, a way to send SIGINT)
and `ProcessEngineManager`.

## 4. What is already ready for reuse

- `Profile`, `EndpointConfig`, `AppSettings`, `RoutingRule`, `RoutingSettings` models and the JSON
  stores — the format of `settings.json`/`profiles.json`/`routing.json`/`state.json` is the same on
  every platform.
- `DeepLinkCodec` (`tt://` v1/v2), `ProfileImporter`, `ClientConfigWriter` (TOML), `SubscriptionClient`.
- `RuleMatcher`, `RulePresets`, `RoutingCompiler`, `SocksRouter` (HTTP+SOCKS5+UDP) — pure BCL.
- `EngineLocator`/`EngineRunner` — work with any process; OS details are isolated in `IEnginePlatform`.
- `ConnectionController`: subscriptions, reconnect attempts (up to 5), kill switch, crash recovery,
  system proxy (when `ISystemProxy.IsSupported`), ping, external IP, traffic.
- All ViewModels and commands: `MainViewModel`, `DashboardViewModel`, `ServersViewModel`,
  `RoutingViewModel`, `LogsViewModel`, `SettingsViewModel`, profile/rule/import editors.
- `AppLog` is configured via `AppLog.Configure(IAppPaths)`; without configuration it only logs to memory.
- `TestDoubles.cs` in the tests is an example of a fully in-memory host without WPF/Windows:
  `TestHarness` assembles `PresentationServices` with fake `IVpnBackend`, `ISystemProxy` and UI
  services. It can serve as the base for the composition root of a new head.

## 5. Porting checklist (for example, to .NET MAUI)

1. Create a MAUI project targeting `net10.0-maccatalyst;net10.0-ios;net10.0-android` (and, if needed,
   a separate `net10.0-macos`/Avalonia project for an unpackaged macOS app).
2. Reference **only the portable projects**: `TrustTunnel.Core`, `TrustTunnel.Engine`,
   `TrustTunnel.Routing`, `TrustTunnel.Desktop` (only if the platform may spawn the engine process),
   `TrustTunnel.AppLogic`, `TrustTunnel.Presentation`. Do not reference `TrustTunnel.Platform.Windows`
   or `TrustTunnel.App`.
3. Implement the adapters from the table in section 2 in a separate `TrustTunnel.Platform.<OS>`
   project. For iOS/Android implement `IVpnBackend`/`IVpnSession` on top of the native VPN API.
4. In `MauiProgram.cs` or an equivalent, assemble `PresentationServices` (as in
   `src/TrustTunnel.App/Services/AppServices.cs` of `ttui-client-windows`):
   ```csharp
   var paths = new AppPaths(FileSystem.AppDataDirectory, Path.Combine(AppContext.BaseDirectory, "engine"));
   paths.EnsureRoot();
   AppLog.Configure(paths);
   var state = new AppState(paths, new KeychainSecretProtector());
   var connection = new ConnectionController(state, backend, paths, new UnsupportedSystemProxy(),
       privileges, new NetworkProbe(), new MauiUiDispatcher());
   var services = new PresentationServices { /* ... */ };
   var main = new MainViewModel(services);
   ```
5. Build the XAML/Compose/SwiftUI screens around `MainViewModel`: five sections (`dashboard`,
   `servers`, `routing`, `logs`, `settings`), `CurrentPage`/`NavItems`, with the same bindings as in
   `src/TrustTunnel.App/Views`. Icons: `NavItem.IconKey` (`dashboard`, `servers`, `routing`, `logs`,
   `settings`); `NavItem.Glyph` is WPF-only (Segoe MDL2). For charts use
   `DashboardViewModel.DownloadPoints`/`UploadPoints`.
6. Dialogs: `IDialogService.EditProfile/EditRule/ImportConfig` open your pages/modal windows and return
   the same models; convert `FilePickerFilter` to UTI/UTType (iOS/macOS) or MIME types (Android). The
   editors are ready: `ProfileEditorViewModel`, `RuleEditorViewModel`, `ImportViewModel`.
7. Platform integrations:
   - **macOS**: `Info.plist` with `CFBundleURLTypes` for `tt`; Keychain; system proxy via
     `networksetup`/SystemConfiguration; LaunchAgent if needed.
   - **iOS**: `Info.plist` with `CFBundleURLTypes`; App Group + Keychain Sharing to share secrets with
     the extension; entitlement `com.apple.developer.networking.networkextension` (packet-tunnel);
     `NEPacketTunnelProvider` in a separate target; no child processes.
   - **Android**: `AndroidManifest.xml`: `<intent-filter>` for `tt://` and `android.net.VpnService`;
     `VpnService` + foreground service; Keystore; files in the internal `FilesDir`.
8. Make sure `settings.json` from Windows opens on the new platform: passwords in the `dpapi1:` format
   cannot be decrypted on another OS (expected — the user re-enters them), while `plain1:` is read by
   the shared `Base64SecretProtector`/`DpapiSecretProtector`. To move profiles, use `tt://` deep links
   or the rules JSON export.

## 6. Limitations and what has to be written by hand

- **iOS/Android**: `DesktopVpnBackend` cannot be used; a native VPN backend and a TrustTunnel build for
  mobile architectures are required. Process rules and the system HTTP proxy are usually unavailable
  on mobile platforms — the UI already shows warnings for TUN mode.
- **macOS**: if the app is distributed in a sandbox/App Store, spawning a separate binary and running
  `networksetup` may be forbidden — use `NEPacketTunnelProvider` and `UnsupportedSystemProxy`.
- **WPF specifics** to replace in a new head: XAML views, `TrayService`, `ThemeManager`,
  `MessageDialog`, `ProfileEditorWindow`/`RuleEditorWindow`/`ImportWindow`, `Sparkline`, converters,
  `App.xaml.cs` (single-instance mutex/named pipe, `--screenshot`). None of this is needed by the
  business logic.
- **Tests**: `dotnet test TrustTunnel.Shared.slnx` (75 tests) checks the core, router, engine,
  subscriptions, `ConnectionController` and ViewModels on fake platforms, the end-to-end
  `DesktopVpnBackend` start with the fake engine, and the ban on WPF/WinForms/Windows dependencies in
  the portable assemblies. Windows-specific tests (DPAPI, system proxy, the official engine) live in
  the `ttui-client-windows` repository. For a new head it is enough to mirror `TestHarness` with your
  own adapters.
- The machine that prepared this refactoring had no .NET MAUI workloads installed, so no MAUI project
  was added to the solution: all portable libraries build as `net10.0` and are covered by tests.
