# TrustTunnel UI — shared portable layer (`ttui-client-shared`)

Platform-independent libraries of the **TrustTunnel UI** client, reused by every platform head of the
application. The projects are plain `net10.0` libraries without WPF, WinForms or Windows-specific APIs;
this is enforced by the architecture tests.

Clients:

- [ttui-client-windows](https://github.com/trusttunnel-ui/ttui-client-windows) — Windows (WPF), working version;
- [ttui-client-macos](https://github.com/trusttunnel-ui/ttui-client-macos) — port not started yet;
- [ttui-client-android](https://github.com/trusttunnel-ui/ttui-client-android) — port not started yet;
- [ttui-client-ios](https://github.com/trusttunnel-ui/ttui-client-ios) — port not started yet.

## Projects

| Project | Purpose |
| --- | --- |
| `src/TrustTunnel.Core` | Domain models, `tt://`/TOML/JSON codecs, routing rules and matcher, subscriptions, `AppState`, stores and all port interfaces in `TrustTunnel.Core.Platform` |
| `src/TrustTunnel.Engine` | Start/stop of the official engine process, release download, log parsing. OS specifics live in `IEnginePlatform` |
| `src/TrustTunnel.Routing` | Local mixed HTTP/SOCKS5 router, UDP relay, statistics |
| `src/TrustTunnel.Desktop` | `DesktopVpnBackend`/`DesktopVpnSession` and `ProcessEngineManager`: the "engine + router" bundle for desktop |
| `src/TrustTunnel.AppLogic` | `ConnectionController` — session orchestration, system proxy, auto-reconnect, ping, external IP |
| `src/TrustTunnel.Presentation` | ViewModels, commands and UI service contracts (`PresentationServices`) shared by WPF, macOS, iOS and Android |

The detailed layer map, platform contracts and porting checklist are in [docs/PORTING.md](docs/PORTING.md).

## Build and tests

Requirements: .NET SDK 10 or newer.

```powershell
dotnet build TrustTunnel.Shared.slnx -c Release
dotnet test TrustTunnel.Shared.slnx -c Release
```

The tests (`tests/TrustTunnel.Shared.Tests`) cover deep links, TOML import, subscriptions, routing rules,
TUN exclusion compilation, the mixed HTTP/SOCKS5 router, `ConnectionController` and ViewModels on fully
in-memory platforms (`TestDoubles.cs` / `TestHarness`), as well as the absence of
WPF/WinForms/Windows adapters in the portable assemblies (`ArchitectureTests.cs`).
`tests/TrustTunnel.FakeEngine` is a small fake engine used by the tests; it is not shipped.

## Using from platform clients

The shared code is consumed as a git submodule `shared/` (or a copy of this repository) with project
references:

```powershell
git submodule add https://github.com/trusttunnel-ui/ttui-client-shared.git shared
```

```xml
<ProjectReference Include="..\..\shared\src\TrustTunnel.Core\TrustTunnel.Core.csproj" />
```

Platform heads implement the contracts from `TrustTunnel.Core.Platform` and
`TrustTunnel.Presentation.Services` in their own `TrustTunnel.Platform.<OS>` project; business logic,
routing, subscriptions and ViewModels are not duplicated.

## Releases

Every push to `main` publishes a pre-release `build-<run_number>`. Version tags `v*` produce stable
GitHub Releases with the NuGet packages attached (for example `v1.0.0`).

## License

Code — MIT, see [LICENSE](LICENSE). Third-party components — [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
The official TrustTunnel Client engine (Apache-2.0) is distributed in the platform repositories.
