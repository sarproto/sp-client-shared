# Портирование TrustTunnel UI на macOS, iOS и Android

Приложение разделено на **портируемое ядро** и **тонкие платформенные адаптеры**. Всё, что не зависит
от конкретной ОС (модели, импорт/экспорт, маршрутизация, подписки, управление подключением, авто-переподключение,
ViewModels), находится в обычных библиотеках `net10.0`. WPF-проект `TrustTunnel.App` и
`TrustTunnel.Platform.Windows` — лишь одна из возможных «голов» приложения.

Чтобы получить версию для macOS, iOS или Android, нужно написать **новую UI-голову** и **платформенные
адаптеры**, не трогая бизнес-логику. Для iOS/Android также нужен свой `IVpnBackend` (нативный туннель
вместо дочернего процесса `trusttunnel_client`).

## 1. Слои и проекты

```text
┌──────────────────────────── UI-голова (переписывается под платформу) ────────────────────────────┐
│  TrustTunnel.App (WPF, Windows)          будущие: MAUI / Avalonia / SwiftUI / Jetpack Compose     │
│  XAML-экраны, трей, темы, диалоги, WPF-реализации сервисов из TrustTunnel.Presentation.Services   │
└───────────────────────────────────────────────┬───────────────────────────────────────────────────┘
                                                │
┌──────────────────────────── Платформенно-независимый слой (net10.0) ─────────────────────────────┐
│  TrustTunnel.Presentation   ViewModels, команды, IDialogService, IClipboardService,               │
│                             IShellLauncher, IThemeService, IAppLifecycle, PresentationServices    │
│  TrustTunnel.AppLogic       ConnectionController: подключение, автопереподключение, подписки,    │
│                             статусы, трафик, runtime state                                        │
│  TrustTunnel.Desktop        DesktopVpnBackend: процесс официального движка + локальный роутер     │
│  TrustTunnel.Routing        SocksRouter: смешанный HTTP/SOCKS5, UDP relay, правила                │
│  TrustTunnel.Engine         EngineRunner/EngineLocator: запуск процесса движка, разбор логов      │
│  TrustTunnel.Core           модели, DeepLink, TOML, подписки, правила, хранилища и КОНТРАКТЫ      │
│                             (TrustTunnel.Core.Platform.*)                                         │
└───────────────────────────────────────────────┬───────────────────────────────────────────────────┘
                                                │ реализации контрактов
┌──────────────────────────── Платформенные адаптеры ──────────────────────────────────────────────┐
│  TrustTunnel.Platform.Windows (net10.0-windows): DPAPI, WinINet, UAC, Registry, Wintun, PID TCP   │
│  будущие: TrustTunnel.Platform.Mac, .iOS, .Android, .Maui                                       │
└───────────────────────────────────────────────────────────────────────────────────────────────────┘
```

| Проект | TFM | Назначение |
| --- | --- | --- |
| `src/TrustTunnel.Core` | `net10.0` | Доменные модели, кодеки `tt://`/TOML/JSON, правила и матчер, подписки, `AppState`, хранилища и все интерфейсы-порты в `TrustTunnel.Core.Platform` |
| `src/TrustTunnel.Engine` | `net10.0` | Запуск/остановка процесса официального движка, загрузка релиза, разбор логов. ОС-специфика — в `IEnginePlatform` |
| `src/TrustTunnel.Routing` | `net10.0` | Локальный смешанный HTTP/SOCKS5-роутер, UDP relay, статистика |
| `src/TrustTunnel.Desktop` | `net10.0` | `DesktopVpnBackend`/`DesktopVpnSession` и `ProcessEngineManager`: связка «движок + роутер» для десктопа |
| `src/TrustTunnel.AppLogic` | `net10.0` | `ConnectionController` — оркестрация сессии, системный прокси, автопереподключение, ping, внешний IP |
| `src/TrustTunnel.Presentation` | `net10.0` | `MainViewModel`, `DashboardViewModel`, `ServersViewModel`, `RoutingViewModel`, `LogsViewModel`, `SettingsViewModel`, редакторы, `PresentationServices` |
| `src/TrustTunnel.Platform.Windows` | `net10.0-windows` | Windows-адаптеры: `DpapiSecretProtector`, `WindowsSystemProxy`, `WindowsPrivilegeService`, `WindowsStartupService`, `WindowsProtocolService`, `WindowsProcessResolver`, `WindowsTrafficMeter`, `WindowsEnginePlatform` |
| `src/TrustTunnel.App` | `net10.0-windows` | WPF-голова: XAML, конвертеры, трей, WPF-диалоги, `AppServices` (composition root) |

Зависимости направлены только вниз. `TrustTunnel.AppLogic` не знает о `TrustTunnel.Desktop`, `Engine`,
`Routing` и WPF — это проверяется тестами `tests/TrustTunnel.Tests/ArchitectureTests.cs`.

## 2. Контракты платформы

Все порты лежат в `src/TrustTunnel.Core/Platform`. Это единственные места, которые нужно реализовать
для новой ОС.

| Контракт | Зачем | Windows | macOS | iOS | Android |
| --- | --- | --- | --- | --- | --- |
| `IVpnBackend`, `IVpnSession` | Запуск/остановка VPN, события состояния, трафик и счётчики правил | `DesktopVpnBackend` | `DesktopVpnBackend` **или** NetworkExtension | `NEPacketTunnelProvider` + встроенная библиотека TrustTunnel | `VpnService` + встроенная библиотека TrustTunnel |
| `IAppPaths` | Где лежат `settings.json`, `profiles.json`, `routing.json`, `state.json`, логи, runtime | `AppPaths(%LocalAppData%\TrustTunnelUI, engine\)` | `~/Library/Application Support/TrustTunnelUI` | Контейнер приложения (`FileSystem.AppDataDirectory`) | `Context.FilesDir` |
| `ISecretProtector` | Шифрование паролей и URL подписок «в покое» | `DpapiSecretProtector` | Keychain Services | Keychain (`kSecClassGenericPassword`) | Android Keystore / EncryptedSharedPreferences |
| `ISystemProxy` | Включение/восстановление системного прокси в Proxy-режиме | `WindowsSystemProxy` (WinINet) | `networksetup`/SystemConfiguration | `UnsupportedSystemProxy` | `UnsupportedSystemProxy` |
| `IProcessResolver` | Правила по имени процесса | `WindowsProcessResolver` (TCP owner-PID) | libproc / `nettop` (если нужно) | `NullProcessResolver` | `NullProcessResolver` |
| `IPrivilegeService` | Проверка/повышение прав для TUN | `WindowsPrivilegeService` (UAC) | `IsElevationSupported=false`, `IsElevated=true` | `IsElevationSupported=false`, `IsElevated=true` | `IsElevationSupported=false`, `IsElevated=true` |
| `IStartupService` | Автозапуск при входе | `WindowsStartupService` (Registry Run) | LaunchAgent / `SMAppService` | не поддерживается | не поддерживается (или WorkManager) |
| `IUrlProtocolService` | Регистрация `tt://` | `WindowsProtocolService` | `CFBundleURLTypes` в `Info.plist` | `CFBundleURLTypes` в `Info.plist` | `<intent-filter>` в `AndroidManifest.xml` |
| `ITrafficMeter` | Байты TUN-адаптера для графика | `WindowsTrafficMeter` | `getifaddrs`/sysctl | `NEPacketTunnelFlow` | `TrafficStats`/учёт в `VpnService` |
| `INetworkProbe` | TCP ping и внешний IP | `NetworkProbe` (общий) | `NetworkProbe` | `NetworkProbe` | `NetworkProbe` |
| `IEngineManager` | Поиск/загрузка движка и информация о нём в настройках | `ProcessEngineManager` + `WindowsEnginePlatform` | `ProcessEngineManager` с macOS-платформой или заглушка для встроенной библиотеки | заглушка «встроен в приложение» | заглушка «встроен в приложение» |
| `IUiDispatcher` | Маршалинг в UI-поток | `WpfUiDispatcher` | `MainThread.BeginInvokeOnMainThread` (MAUI) | `MainThread.BeginInvokeOnMainThread` | `MainThread.BeginInvokeOnMainThread` |

Контракты UI-уровня лежат в `TrustTunnel.Presentation.Services`:

- `IDialogService` — редакторы профиля/правила/импорта, `Confirm`, `Info`, `OpenFile`/`SaveFile`
  с **нейтральными** `FilePickerFilter` (без WPF-синтаксиса `*.toml|*.toml`).
- `IClipboardService` — асинхронные `GetTextAsync`/`SetTextAsync`.
- `IShellLauncher` — открыть папку или URL.
- `IThemeService` — применить `AppTheme` (`Dark`/`Light`/`System`).
- `IAppLifecycle` — версия, имя платформы для экрана настроек, `Shutdown()` после перезапуска с правами.

## 3. Ключевая идея: `IVpnBackend` вместо процесса движка

`ConnectionController` не запускает `trusttunnel_client` и не поднимает `SocksRouter` напрямую. Он делает:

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
await session.StartAsync(ct);   // завершается в состоянии Connected или бросает исключение
// session.StateChanged / session.ProcessExited / session.Traffic
```

Поэтому:

- **Windows / macOS (desktop)**: `TrustTunnel.Desktop.DesktopVpnBackend` пишет TOML, запускает
  официальный `trusttunnel_client`, в Proxy-режиме поднимает `SocksRouter` и отдаёт его статистику.
- **iOS**: дочерние процессы запрещены. Реализуйте `IVpnSession`, который передаёт конфигурацию в
  `NEPacketTunnelProvider` (extension) и запускает TrustTunnel как встроенную Rust/C-библиотеку
  (или через сокет к extension). События `Connected/Recovering/WaitingForNetwork/Failed` берите из
  состояния туннеля, `Traffic` — из счётчиков `NEPacketTunnelFlow`.
- **Android**: реализуйте `IVpnSession` поверх `VpnService` + встроенной библиотеки TrustTunnel.
  `Traffic` — из `VpnService`/`TrafficStats`, `Recovering`/`WaitingForNetwork` — из вашей логики.
- **macOS**: можно переиспользовать `DesktopVpnBackend` (если движок собирается под macOS и
  допустим запуск процесса), а можно сделать аналог iOS на `NEPacketTunnelProvider`.

`DesktopVpnBackend` не ссылается на Windows API и сам по себе портируем на macOS/Linux — ему нужны
только `IEnginePlatform` (имя бинарника, маркер ассета релиза, список runtime-файлов, способ
отправить SIGINT) и `ProcessEngineManager`.

## 4. Что уже готово к переиспользованию

- Модели `Profile`, `EndpointConfig`, `AppSettings`, `RoutingRule`, `RoutingSettings` и JSON-хранилища —
  формат `settings.json`/`profiles.json`/`routing.json`/`state.json` одинаков на всех платформах.
- `DeepLinkCodec` (`tt://` v1/v2), `ProfileImporter`, `ClientConfigWriter` (TOML), `SubscriptionClient`.
- `RuleMatcher`, `RulePresets`, `RoutingCompiler`, `SocksRouter` (HTTP+SOCKS5+UDP) — полностью на BCL.
- `EngineLocator`/`EngineRunner` — работают с любым процессом, ОС-детали вынесены в `IEnginePlatform`.
- `ConnectionController`: подписки, повторные подключения (до 5 попыток), kill switch, восстановление
  после сбоя, системный прокси (если `ISystemProxy.IsSupported`), ping, внешний IP, трафик.
- Все ViewModels и команды: `MainViewModel`, `DashboardViewModel`, `ServersViewModel`,
  `RoutingViewModel`, `LogsViewModel`, `SettingsViewModel`, редакторы профиля/правила/импорта.
- `AppLog` конфигурируется через `AppLog.Configure(IAppPaths)`; без конфигурации пишет только в память.
- `TestDoubles.cs` в тестах — пример полностью in-memory хоста без WPF/Windows: `TestHarness`
  собирает `PresentationServices` с фейковыми `IVpnBackend`, `ISystemProxy` и UI-сервисами.
  Его можно взять за основу composition root для новой головы.

## 5. Чек-лист порта (например, на .NET MAUI)

1. Создайте MAUI-проект с целевыми платформами `net10.0-maccatalyst;net10.0-ios;net10.0-android`
   (и при необходимости отдельный `net10.0-macos`/Avalonia для неупакованного macOS).
2. Подключите **только портируемые проекты**:
   `TrustTunnel.Core`, `TrustTunnel.Engine`, `TrustTunnel.Routing`, `TrustTunnel.Desktop`
   (только если платформа умеет запускать процесс движка), `TrustTunnel.AppLogic`,
   `TrustTunnel.Presentation`. `TrustTunnel.Platform.Windows` и `TrustTunnel.App` не подключайте.
3. Реализуйте адаптеры из таблицы раздела 2 в отдельном проекте `TrustTunnel.Platform.<OS>`.
   Для iOS/Android реализуйте `IVpnBackend`/`IVpnSession` поверх нативного VPN API.
4. В `MauiProgram.cs` или аналоге соберите `PresentationServices` (как в
   `src/TrustTunnel.App/Services/AppServices.cs`):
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
5. Сделайте XAML/Compose/SwiftUI-экраны по `MainViewModel`: пять разделов (`dashboard`, `servers`,
   `routing`, `logs`, `settings`), `CurrentPage`/`NavItems`, привязки те же, что в `src/TrustTunnel.App/Views`.
   Иконки: `NavItem.IconKey` (`dashboard`, `servers`, `routing`, `logs`, `settings`); `NavItem.Glyph` —
   только для WPF (Segoe MDL2). Для графиков используйте `DashboardViewModel.DownloadPoints`/`UploadPoints`.
6. Диалоги: `IDialogService.EditProfile/EditRule/ImportConfig` открывают ваши страницы/модальные окна
   и возвращают те же модели; `FilePickerFilter` конвертируйте в UTI/UTType (iOS/macOS) или MIME
   (Android). Редакторы уже готовы: `ProfileEditorViewModel`, `RuleEditorViewModel`, `ImportViewModel`.
7. Платформенные интеграции:
   - **macOS**: `Info.plist` с `CFBundleURLTypes` для `tt`; Keychain; системный прокси через
     `networksetup`/SystemConfiguration; при необходимости LaunchAgent.
   - **iOS**: `Info.plist` с `CFBundleURLTypes`; App Group + Keychain Sharing для обмена секретами с
     extension; entitlement `com.apple.developer.networking.networkextension` (packet-tunnel);
     `NEPacketTunnelProvider` в отдельном target; никаких дочерних процессов.
   - **Android**: `AndroidManifest.xml`: `<intent-filter>` для `tt://` и `android.net.VpnService`;
     `VpnService` + foreground service; Keystore; файлы — во внутреннем `FilesDir`.
8. Проверьте, что `settings.json` с Windows открывается на новой платформе: пароли в формате
   `dpapi1:` на другой ОС не расшифруются (это ожидаемо — пользователь вводит их заново), а
   `plain1:` читается общим `Base64SecretProtector`/`DpapiSecretProtector`. Для переноса профилей
   используйте `tt://` deep-link или экспорт правил JSON.

## 6. Ограничения и что придётся написать руками

- **iOS/Android**: нельзя использовать `DesktopVpnBackend`; нужен нативный VPN-backend и сборка
  TrustTunnel под мобильные архитектуры. Правила по процессам и системный HTTP-прокси на мобильных
  платформах обычно недоступны — UI уже показывает предупреждения для TUN-режима.
- **macOS**: если приложение распространяется в sandbox/App Store, запуск отдельного бинарника и
  `networksetup` могут быть запрещены — используйте `NEPacketTunnelProvider` и `UnsupportedSystemProxy`.
- **WPF-специфика**, которую нужно заменить в новой голове: XAML-представления, `TrayService`,
  `ThemeManager`, `MessageDialog`, `ProfileEditorWindow`/`RuleEditorWindow`/`ImportWindow`,
  `Sparkline`, конвертеры, `App.xaml.cs` (single-instance mutex/named pipe, `--screenshot`).
  Ничего из этого не требуется бизнес-логике.
- **Тесты**: `dotnet test TrustTunnel.Shared.slnx` проверяет ядро, роутер, движок, подписки,
  `ConnectionController` и ViewModels на фейковых платформах, сквозной запуск `DesktopVpnBackend`
  с тестовым движком, а также запрет WPF/WinForms/Windows-зависимостей в портируемых сборках.
  Windows-специфичные тесты (DPAPI, системный прокси, официальный движок) лежат в репозитории
  `ttui-client-windows`. Для новой головы достаточно повторить `TestHarness` со своими адаптерами.
- На машине, где готовился этот рефакторинг, не установлены .NET MAUI workloads, поэтому MAUI-проект
  не добавлялся в решение: все портируемые библиотеки собираются как `net10.0` и проверены тестами.
