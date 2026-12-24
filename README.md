# saturn-client-shared

Portable .NET 10 (`net10.0`) core, engine supervision, local mixed HTTP/SOCKS5 rule router, desktop backend, connection orchestration, and MVVM ViewModels shared across Windows, macOS, Android, and iOS Saturn clients.

## Modules

- `Saturn.Core` — native SATURN v1.0 profile/settings models, pure-C# RFC 8032 `Ed25519`, `CidrMath`, `saturn://v1` URI codec, native TOML/JSON config writer & importer, subscription client, persistence, and routing rule matcher.
- `Saturn.Engine` — `EngineLocator` (downloads `saturn-client` from `github.com/saturn-vpn/saturn`), `EngineRunner`, and structured JSON-lines `EngineLogParser`.
- `Saturn.Routing` — local mixed HTTP/HTTPS CONNECT + SOCKS5 TCP & UDP-associate router (`SocksRouter`).
- `Saturn.Desktop` — `DesktopVpnBackend`, `DesktopVpnSession`, `ProcessEngineManager`.
- `Saturn.AppLogic` — `ConnectionController`.
- `Saturn.Presentation` — UI-agnostic ViewModels & `UiContract`.

## Tests

```bash
dotnet test Saturn.Shared.slnx
```
