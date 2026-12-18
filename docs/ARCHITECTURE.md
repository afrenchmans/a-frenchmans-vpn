# Архитектура FrenchmansVpn

Документ описывает фактическую структуру решения `VpnClient.sln` (версия 1.0.10). Внутренние имена проектов и путей сохранены исторически; пользовательское название продукта — **FrenchmansVpn**.

## Общая схема

```text
┌──────────────────────────────────────────────────────────────────────┐
│ VpnClient.UI (WPF, WPF-UI, CommunityToolkit.Mvvm, без admin)         │
│  Views / ViewModels / LocalizationService / TrayService / Settings   │
└───────────────────────────────┬──────────────────────────────────────┘
                                │ Named Pipe IPC (JSON, length-prefixed)
                                │ \\.\pipe\VpnClient.Service (+ .Events)
┌───────────────────────────────▼──────────────────────────────────────┐
│ VpnClient.Service (Windows Service, LocalSystem, auto-start)         │
│  IpcServer / EventPipeServer                                         │
│  ConnectionManager                                                   │
│   ├─ SingBoxProcess ──► tools\sing-box\<arch>\sing-box.exe           │
│   │                      + wintun.dll (TUN)                         │
│   ├─ WfpKillSwitch                                                   │
│   ├─ WindowsSystemProxyManager                                       │
│   ├─ RuntimeHealthTracker / ConnectionHealthMonitor                  │
│   └─ RecoveryManager / KillSwitchStateStore                          │
│  SourceSyncScheduler  ──► SourceSyncService ──► vpnclient.db        │
│  ServerAutoCheckScheduler ──► ServerAutoCheckService                 │
│  ServerAutoCheckService ──► SingBoxServerChecker                     │
└───────────────────────────────┬──────────────────────────────────────┘
                                │
┌───────────────────────────────▼──────────────────────────────────────┐
│ VpnClient.Core (net8.0)                                              │
│  Models · Parsing · Checking · Persistence (SQLite) · Security       │
│  SingBox config rendering · SplitTunneling · Sources                 │
└───────────────────────────────┬──────────────────────────────────────┘
                                │
┌───────────────────────────────▼──────────────────────────────────────┐
│ VpnClient.Shared (net8.0) — IPC contracts, framing                   │
└──────────────────────────────────────────────────────────────────────┘
```

## Проекты

### VpnClient.Shared

- `Contracts/IpcContracts.cs` — версия протокола (`Ipc.ProtocolVersion = 1`), имена каналов (`VpnClient.Service`, `VpnClient.Service.Events`), список команд (`IpcCommands`), типы запросов, ответов и событий.
- `Contracts/PipeFraming.cs` — кадрирование сообщений JSON поверх именованного канала.
- `Contracts/IpcClient.cs` — клиентская абстракция для UI и тестов.

### VpnClient.Core

- `Models/` — `ServerConfig`, `ServerSource`, `ServerIdentity` и связанные типы.
- `Parsing/` — `ShareLinkParser` (VLESS, VMess, Trojan, Shadowsocks), `WireGuardParser`, `SubscriptionParser` (plain text, Base64, JSON, WireGuard, автоматическое определение).
- `Checking/` — `ServerChecker`, `HttpProxyChecker`, `SocketsTcpHandshakeChecker`, `ServerAutoCheckPlanner`, `ConnectBestSelector`, `ServerRating`, `CheckResult`.
- `Persistence/` — SQLite-репозитории серверов, результатов проверок и правил раздельного туннелирования (`Microsoft.Data.Sqlite`).
- `Security/` — `WindowsDpapiSecretProtector`, `SensitiveDataSanitizer`, `CoreArtifactVerifier`.
- `SingBox/` — `SingBoxRelease` (закреплённые версии и SHA-256), `SingBoxConfigRenderer`, `DnsManager`, `RouteManager`.
- `SplitTunneling/` — модели правил и профилей, `SplitTunnelingRenderer`, `SplitTunnelRuleSetWriter`, `AppHelperCatalog`.
- `Sources/` — `DefaultSourceCatalog` (21 встроенный публичный источник), `DefaultSourceSeeder`, `SourceSyncService`.

### VpnClient.Service

- `Program.cs` — конфигурация хоста, путей, Serilog, DI, проверка аргументов (`install-cleanup`, `uninstall-cleanup`).
- `Ipc/IpcServer.cs` — сервер команд; `EventPipeServer` — поток событий. Канал создаётся с ограниченным ACL (`PipeSecurityFactory`), клиент проверяется по SID (`PipeClientVerifier`), протокол — по версии, команды — по белому списку.
- `Connection/ConnectionManager.cs` — жизненный цикл подключения: `Connect`, `ConnectServer`, `ConnectBest`, `Reconnect`, `Disconnect`, переключение режима, Kill Switch, runtime health, очистка устаревших сессий.
- `CoreProcess/SingBoxProcess.cs` — запуск и остановка `sing-box`, проверка SHA-256 исполняемого файла перед запуском, сбор stderr/stdout.
- `System/WfpKillSwitch.cs` — фильтры Windows Filtering Platform; удаляются только фильтры и sublayer, созданные приложением.
- `System/WindowsSystemProxyManager.cs` — включение/выключение системного прокси Windows.
- `System/RecoveryManager.cs` — журнал `recovery/network-recovery.json` для восстановления после аварийных ситуаций.
- `Checking/ServerAutoCheckService.cs` — фоновая проверка серверов пакетами через общий gate; `SingBoxServerChecker` поднимает временный sing-box с локальным mixed-inbound и проверяет сервер.
- `SourceSyncScheduler.cs`, `ServerAutoCheckScheduler.cs` — планировщики с настройками из `appsettings.json` / переменных окружения.
- `Apps/WindowsApplicationDiscoveryService.cs` — обнаружение запущенных, установленных и упакованных приложений для UI раздельного туннелирования.

### VpnClient.UI

- WPF (`net8.0-windows`), `WPF-UI 4.3.0`, `WPF-UI.Tray 4.3.0`, `CommunityToolkit.Mvvm 8.4.2`, `ZXing.Net 0.16.11`; исполняемый файл — `FrenchmansVpn.exe` (сборка проекта `VpnClient.UI`).
- `Views/` и `ViewModels/`: Dashboard, Servers, Sources, Programs (split tunneling), Settings, Logs, редактор правил.
- `Services/IpcService.cs` — именованный канал; `TrayService` — иконка в трее с цветным бейджем состояния; `LocalizationService` — RU/EN/FR/DE; `SettingsService` — `%LocalAppData%\VpnClient\ui-settings.json`; `ThemeService`, `AutostartService`, `QrCodeService`, `SingleInstanceService`.
- UI не требует прав администратора и общается со службой только через IPC.

## Потоки данных

### Подключение

1. UI отправляет `ConnectServer` / `ConnectBest` / `SetConnectionMode` через именованный канал.
2. `ConnectionManager` выбирает сервер, проверяет предусловия (ядро, Wintun, права, конфликтующие VPN/маршруты).
3. `SingBoxConfigRenderer` формирует конфигурацию: outbound выбранного протокола, TUN или mixed inbound, DNS, маршруты, правила split tunneling.
4. В режиме TUN добавляется loopback-only mixed inbound для проверки состояния через сам sing-box.
5. `SingBoxProcess` запускает `sing-box.exe`; выполняется проверка доступности через `verify-in` (по умолчанию `https://www.gstatic.com/generate_204`).
6. При успехе включаются системный прокси (если выбран режим proxy) и Kill Switch (если включён), UI получает события статуса и трафика.

### Проверка серверов и Connect Best

- Ручная проверка: команды `CheckServer`, `CheckAllServers`.
- Автопроверка: `ServerAutoCheckService` берёт серверы, у которых истёк срок перепроверки, делит их на пакеты (`BatchSize = 8`), проверяет через `SingBoxServerChecker`, сохраняет результаты в SQLite и отправляет события обновления.
- По умолчанию: задержка старта 15 с, опрос каждые 60 с, успешные серверы перепроверяются через 30 мин, неуспешные — через 120 мин, не более 128 проверок за цикл, пауза 2 с между пакетами.
- `ConnectBestSelector` и `ServerRating` ранжируют серверы по результатам проверок; `ConnectBest` пытается подключаться по порядку до первого успешного.

### Runtime health и failover

- `RuntimeHealthTracker` / `ConnectionHealthMonitor` периодически проверяют туннель через локальный прокси (по умолчанию интервал 15 с, таймаут 5 с, порог 3 ошибки).
- После порога ошибок соединение переводится в `Reconnecting`, выполняется failover по сохранённому порядку серверов (до 5 попыток по умолчанию).
- При неудачном failover состояние становится `Failed`, watchdogs не снимают Kill Switch и не трогают чужие правила.
- Настройки: `Vpn:RuntimeHealth:*` в конфигурации службы и переключатель в UI.

### Раздельное туннелирование

- Профили: `AllThroughVpn`, `OnlySelected`, `BanksDirect`, `BrowserOnly`, `AllExcept`; пользователь может создавать, клонировать и редактировать профили.
- Правила приложений: `.exe` по имени/пути/regex, helper-процессы, упакованные приложения (PackageFamilyName, AUMID и др.).
- Правила доменов: exact, suffix, keyword, regex; правила IP/CIDR; LAN bypass.
- `SplitTunnelingRenderer` встраивает rule-set и DNS-правила в конфигурацию sing-box. Изменения rule-set применяются без разрыва активных соединений; структурные изменения требуют перезапуска ядра.

### Источники

- При первой установке `DefaultSourceSeeder` добавляет 21 встроенный источник и создаёт маркер `default-sources-seeded`; удалённые пользователем встроенные источники повторно не добавляются.
- `SourceSyncService` загружает подписки, парсит серверы, обновляет записи в SQLite и сохраняет ошибки/время последнего успеха.
- Пользовательские источники поддерживают интервал обновления не менее 60 минут.

## Безопасность и целостность

- **Ядро:** `SingBoxRelease` фиксирует версию sing-box 1.14.9, SHA-256 архивов и извлечённых `sing-box.exe` для x64/ARM64, версию Wintun 0.14.1, SHA-256 архива Wintun. `Fetch-CoreArtifacts.ps1` проверяет хеши и Authenticode-подпись `wintun.dll`; `SingBoxProcess` повторно проверяет SHA-256 `sing-box.exe` перед `check`, `run` и probe.
- **Секреты:** `WindowsDpapiSecretProtector` защищает чувствительные поля; `SensitiveDataSanitizer` используется для журналов и экспорта.
- **IPC:** ограниченный ACL канала, проверка SID клиента, версия протокола, белый список команд; UI не имеет прав администратора.
- **Очистка:** `VpnClient.Service.exe uninstall-cleanup` снимает только собственные фильтры WFP, выполняет восстановление и не запускает глобальные сбросы (`netsh reset`, сброс всех маршрутов/DNS/WFP).
- **Данные:** `%ProgramData%\VpnClient` (SQLite `vpnclient.db`, `logs`, `runtime`, `recovery`); UI-настройки — `%LocalAppData%\VpnClient\ui-settings.json`.

## Тесты

- `test/VpnClient.Tests` — 66 тестов Core/Shared: парсеры, проверки, SQLite, DPAPI, рендеринг sing-box, split tunneling, встроенные источники.
- `test/VpnClient.Stage6.Tests` — 43 теста службы/UI: IPC-контракты, health/failover, автозапуск, локализация, настройки, восстановление, конкурентность коллекций.
- Итого 109 тестов; запуск: `dotnet test VpnClient.sln -c Release`.
