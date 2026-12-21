# TrustTunnel UI — общий портируемый слой (`ttui-client-shared`)

Платформенно-независимые библиотеки клиента **TrustTunnel UI**, которые переиспользуют все
платформенные головы приложения. Проекты — обычные библиотеки `net10.0` без WPF, WinForms и
Windows-специфичных API; это проверяется архитектурными тестами.

Клиенты:

- [ttui-client-windows](https://github.com/trusttunnel-ui/ttui-client-windows) — Windows (WPF), рабочая версия;
- [ttui-client-macos](https://github.com/trusttunnel-ui/ttui-client-macos) — порт ещё не начат;
- [ttui-client-android](https://github.com/trusttunnel-ui/ttui-client-android) — порт ещё не начат;
- [ttui-client-ios](https://github.com/trusttunnel-ui/ttui-client-ios) — порт ещё не начат.

## Проекты

| Проект | Назначение |
| --- | --- |
| `src/TrustTunnel.Core` | Доменные модели, кодеки `tt://`/TOML/JSON, правила и матчер, подписки, `AppState`, хранилища и все интерфейсы-порты в `TrustTunnel.Core.Platform` |
| `src/TrustTunnel.Engine` | Запуск/остановка процесса официального движка, загрузка релиза, разбор логов. ОС-специфика — в `IEnginePlatform` |
| `src/TrustTunnel.Routing` | Локальный смешанный HTTP/SOCKS5-роутер, UDP relay, статистика |
| `src/TrustTunnel.Desktop` | `DesktopVpnBackend`/`DesktopVpnSession` и `ProcessEngineManager`: связка «движок + роутер» для десктопа |
| `src/TrustTunnel.AppLogic` | `ConnectionController` — оркестрация сессии, системный прокси, автопереподключение, ping, внешний IP |
| `src/TrustTunnel.Presentation` | ViewModels, команды и контракты UI-сервисов (`PresentationServices`) — общие для WPF, macOS, iOS и Android |

Подробная карта слоёв, контрактов платформы и чек-лист порта — в [docs/PORTING.md](docs/PORTING.md).

## Сборка и тесты

Требования: .NET SDK 10 или новее.

```powershell
dotnet build TrustTunnel.Shared.slnx -c Release
dotnet test TrustTunnel.Shared.slnx -c Release
```

Тесты (`tests/TrustTunnel.Shared.Tests`) проверяют deep-link, импорт TOML, подписки, правила
маршрутизации, компиляцию исключений TUN, смешанный HTTP/SOCKS5-маршрутизатор, `ConnectionController`
и ViewModels на полностью in-memory платформах (`TestDoubles.cs` / `TestHarness`), а также отсутствие
WPF/WinForms/Windows-адаптеров в портируемых сборках (`ArchitectureTests.cs`).
`tests/TrustTunnel.FakeEngine` — учебный стенд-движок для тестов, в поставку не входит.

## Использование в платформенных клиентах

Общий код подключается git-сабмодулем `shared/` (или копией этого репозитория) и ссылками на проекты:

```powershell
git submodule add https://github.com/trusttunnel-ui/ttui-client-shared.git shared
```

```xml
<ProjectReference Include="..\..\shared\src\TrustTunnel.Core\TrustTunnel.Core.csproj" />
```

Платформенные головы реализуют контракты из `TrustTunnel.Core.Platform` и
`TrustTunnel.Presentation.Services` в собственном проекте `TrustTunnel.Platform.<OS>`; бизнес-логика,
маршрутизация, подписки и ViewModels не дублируются.

## Лицензия

Код — MIT, см. [LICENSE](LICENSE). Сторонние компоненты — [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
Официальный движок TrustTunnel Client (Apache-2.0) распространяется в платформенных репозиториях.
