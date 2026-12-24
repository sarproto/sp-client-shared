<p align="center">
  <img src="https://raw.githubusercontent.com/sarproto/.github/main/assets/banners/sp-client-shared.svg" alt="sp-client-shared Banner" width="100%" />
</p>

<p align="center">
  <a href="https://github.com/sarproto/sp-client-shared/actions/workflows/ci.yml"><img src="https://github.com/sarproto/sp-client-shared/actions/workflows/ci.yml/badge.svg" alt="CI" /></a>
  <a href="https://github.com/sarproto/sp-client-shared/releases/latest"><img src="https://img.shields.io/github/v/release/sarproto/sp-client-shared?color=6C9CFF&label=release" alt="Latest Release" /></a>
  <a href="https://sarproto.github.io/clients/shared-core"><img src="https://img.shields.io/badge/docs-sarproto.github.io-8B5CF6" alt="Documentation" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue" alt="MIT License" /></a>
  <img src="https://img.shields.io/badge/.NET-10.0-512BD4" alt=".NET 10" />
</p>

<p align="center">
  <a href="https://sarproto.github.io/">Home</a> ·
  <a href="https://sarproto.github.io/clients/shared-core">Shared Core Docs</a> ·
  <a href="https://github.com/sarproto/sp-client-windows">Windows</a> ·
  <a href="https://github.com/sarproto/sp-client-macos">macOS</a> ·
  <a href="https://github.com/sarproto/sp-client-android">Android</a> ·
  <a href="https://github.com/sarproto/sp-client-ios">iOS</a> ·
  <a href="https://github.com/sarproto/sp-panel">Panel</a> ·
  <a href="https://github.com/sarproto/sarproto">SARPROTO</a>
</p>

# sp-client-shared

Platform-independent **.NET 10** core libraries shared by every SarProto desktop and mobile client. All projects are plain `net10.0` assemblies without WPF, WinForms, or OS-specific dependencies (enforced by `ArchitectureTests.cs`).

## Libraries

| Project | Purpose |
| --- | --- |
| `src/Sp.Core` | Domain models, `sar://` & `tt://` deep-link v1/v2 codec, TOML/JSON importers, routing rules & accurate CIDR/GeoIP matcher, subscriptions, `AppState`, stores & platform port interfaces |
| `src/Sp.Engine` | Official TrustTunnel client process supervision, archive download (supporting both `sp_client` and `trusttunnel_client` names), log parsing |
| `src/Sp.Routing` | Local mixed HTTP/SOCKS5 router with live rule evaluation, lazy process lookup, UDP relay, and live statistics |
| `src/Sp.Desktop` | `DesktopVpnBackend` / `DesktopVpnSession` combining engine + local router for Windows and macOS |
| `src/Sp.AppLogic` | `ConnectionController` — session lifecycle, Kill Switch preservation on reconnect, generation-guarded retries, ping & external IP |
| `src/Sp.Presentation` | Shared ViewModels, commands (cancellable connecting state), `UiContract`, and service interfaces |

See [docs/PORTING.md](docs/PORTING.md) and [docs/UI_PARITY.md](docs/UI_PARITY.md) for architecture and porting details.

## Build & Test

```bash
dotnet build Sp.Shared.slnx -c Release
dotnet test Sp.Shared.slnx -c Release
```

## Releases

Version tags (`v*`) publish stable GitHub Releases with versioned `.nupkg` packages and `SHA256SUMS.txt`. Pushes to `main` publish `build-<run_number>` pre-releases.

## License

MIT — see [LICENSE](LICENSE). Third-party notices: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md). The upstream [TrustTunnel Client](https://github.com/TrustTunnel/TrustTunnelClient) engine (Apache-2.0) is distributed separately in the platform client repositories.
