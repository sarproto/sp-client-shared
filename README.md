# Sp UI — shared portable layer (`sp-client-shared`)

Platform-independent libraries of the **Sp UI** client, reused by every platform head of the
application. The projects are plain `net10.0` libraries without WPF, WinForms or Windows-specific APIs;
this is enforced by the architecture tests.

Clients:

- [sp-client-windows](https://github.com/sarproto/sp-client-windows) — Windows (WPF) client with TUN/Proxy modes and routing rules;
- [sp-client-macos](https://github.com/sarproto/sp-client-macos) — native client built on this shared layer;
- [sp-client-android](https://github.com/sarproto/sp-client-android) — native client built on this shared layer;
- [sp-client-ios](https://github.com/sarproto/sp-client-ios) — native client built on this shared layer.

## Projects

| Project | Purpose |
| --- | --- |
| `src/Sp.Core` | Domain models, `sar://`/TOML/JSON codecs, routing rules and matcher, subscriptions, `AppState`, stores and all port interfaces in `Sp.Core.Platform` |
| `src/Sp.Engine` | Start/stop of the official engine process, release download, log parsing. OS specifics live in `IEnginePlatform` |
| `src/Sp.Routing` | Local mixed HTTP/SOCKS5 router, UDP relay, statistics |
| `src/Sp.Desktop` | `DesktopVpnBackend`/`DesktopVpnSession` and `ProcessEngineManager`: the "engine + router" bundle for desktop |
| `src/Sp.AppLogic` | `ConnectionController` — session orchestration, system proxy, auto-reconnect, ping, external IP |
| `src/Sp.Presentation` | ViewModels, commands and UI service contracts (`PresentationServices`) shared by WPF, macOS, iOS and Android |

The detailed layer map, platform contracts and porting checklist are in [docs/PORTING.md](docs/PORTING.md).

## Build and tests

Requirements: .NET SDK 10 or newer.

```powershell
dotnet build Sp.Shared.slnx -c Release
dotnet test Sp.Shared.slnx -c Release
```

The tests (`tests/Sp.Shared.Tests`) cover deep links, TOML import, subscriptions, routing rules,
TUN exclusion compilation, the mixed HTTP/SOCKS5 router, `ConnectionController` and ViewModels on fully
in-memory platforms (`TestDoubles.cs` / `TestHarness`), as well as the absence of
WPF/WinForms/Windows adapters in the portable assemblies (`ArchitectureTests.cs`).
`tests/Sp.FakeEngine` is a small fake engine used by the tests; it is not shipped.

## Using from platform clients

The shared code is consumed as a git submodule `shared/` (or a copy of this repository) with project
references:

```powershell
git submodule add https://github.com/sarproto/sp-client-shared.git shared
```

```xml
<ProjectReference Include="..\..\shared\src\Sp.Core\Sp.Core.csproj" />
```

Platform heads implement the contracts from `Sp.Core.Platform` and
`Sp.Presentation.Services` in their own `Sp.Platform.<OS>` project; business logic,
routing, subscriptions and ViewModels are not duplicated.

## Releases

Every push to `main` publishes a pre-release `build-<run_number>`. Version tags `v*` produce stable
GitHub Releases with the NuGet packages attached (for example `v1.0.0`).

## License

Code — MIT, see [LICENSE](LICENSE). Third-party components — [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
The official Sp Client engine (Apache-2.0) is distributed in the platform repositories.
