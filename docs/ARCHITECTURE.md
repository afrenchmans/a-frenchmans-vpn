# Архитектура FrenchmansVpn

Документ описывает фактическую структуру решения `VpnClient.sln` (версия 1.0.13). Внутренние имена проектов и путей сохранены исторически; пользовательское название продукта — **FrenchmansVpn**.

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
│  ServerAutoCheckService ──► SingBoxServerChecker (L1, без скорости)  │
│  ServerMaintenanceScheduler ──► ServerMaintenanceService             │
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

- `Contracts/IpcContracts.cs` — версия протокола (`Ipc.ProtocolVersion = 1`), имена каналов (`VpnClient.Service`, `VpnClient.Service.Events`), список команд (`IpcCommands`), лимит сообщения (`MaxMessageBytes = 64 МиБ`), таймауты (`RequestTimeoutMs = 30 000`, `ServerListTimeout = 2 мин`), типы запросов, ответов и событий.
- `Contracts/PipeFraming.cs` — кадрирование сообщений JSON поверх именованного канала; проверяет лимит `Ipc.MaxMessageBytes` при записи и чтении.
- `Contracts/IpcClient.cs` — клиентская абстракция для UI и тестов; при истечении таймаута ожидания ответа бросает `IpcTimeoutException` (команда и таймаут).
- `Contracts/IpcTimeoutException.cs` — типизированное исключение таймаута IPC; UI показывает по нему локализованное сообщение `OperationTimedOut`.

### VpnClient.Core

- `Models/` — `ServerConfig`, `ServerSource`, `ServerIdentity` и связанные типы.
- `Parsing/` — `ShareLinkParser` (VLESS, VMess, Trojan, Shadowsocks), `WireGuardParser`, `SubscriptionParser` (plain text, Base64, JSON, WireGuard, автоматическое определение).
- `Checking/` — `ServerChecker`, `ServerProbeQuality`, `ServerSpeedCheckPolicy`, `ServerCheckOptions`, `HttpProxyChecker`, `SocketsTcpHandshakeChecker`, `ServerAutoCheckPlanner`, `ConnectBestSelector`, `ConnectionFallbackPlanner`, `ServerRating`, `CheckResult`.
- `Persistence/` — SQLite-репозитории серверов, результатов проверок и правил раздельного туннелирования (`Microsoft.Data.Sqlite`).
- `Security/` — `WindowsDpapiSecretProtector`, `SensitiveDataSanitizer`, `CoreArtifactVerifier`.
- `SingBox/` — `SingBoxRelease` (закреплённые версии и SHA-256), `SingBoxConfigRenderer`, `DnsManager`, `RouteManager`.
- `SplitTunneling/` — модели правил и профилей, `SplitTunnelingRenderer`, `SplitTunnelRuleSetWriter`, `AppHelperCatalog`.
- `Sources/` — `DefaultSourceCatalog` (23 встроенных публичных источника; первыми идут VLESS- и ALL-списки igareck/vpn-configs-for-russia), `DefaultSourceSeeder`, `SourceSyncService`.

### VpnClient.Service

- `Program.cs` — конфигурация хоста, путей, Serilog, DI, проверка аргументов (`install-cleanup`, `uninstall-cleanup`).
- `Ipc/IpcServer.cs` — сервер команд; `EventPipeServer` — поток событий. Канал создаётся с ограниченным ACL (`PipeSecurityFactory`), клиент проверяется по SID (`PipeClientVerifier`), протокол — по версии, команды — по белому списку.
- `Connection/ConnectionManager.cs` — жизненный цикл подключения: `Connect`, `ConnectServer`, `ConnectBest`, `Reconnect`, `Disconnect`, переключение режима, Kill Switch, runtime health, очистка устаревших сессий. При реальной ошибке проверки выбранного сервера подключает live-проверенный резервный сервер (`ConnectionFallbackPlanner`), не меняя ручной выбор, пока он работает.
- `CoreProcess/SingBoxProcess.cs` — запуск и остановка `sing-box`, проверка SHA-256 исполняемого файла перед запуском, сбор stderr/stdout; `SanitizeOutput` и `CleanDiagnosticText` удаляют ANSI-последовательности, временные пути конфигурации, секреты и лишние пробелы, ограничивая диагностику 300 символами.
- `System/WfpKillSwitch.cs` — фильтры Windows Filtering Platform; удаляются только фильтры и sublayer, созданные приложением.
- `System/WindowsSystemProxyManager.cs` — включение/выключение системного прокси Windows.
- `System/RecoveryManager.cs` — журнал `recovery/network-recovery.json` для восстановления после аварийных ситуаций.
- `Checking/ServerAutoCheckService.cs` — фоновая L1-проверка доступности серверов пакетами через общий gate; `SingBoxServerChecker` поднимает временный sing-box с локальным mixed-inbound, выполняет две HTTP-пробы `204` с кворумом 2/2 (после первой неудачи пробы прекращаются) и измеряет задержку/джиттер. TCP-проверка выполняется только как диагностика для TCP-протоколов; для WireGuard (UDP) она не запускается. Успех определяется проксированной проверкой `204`, а не TCP-рукопожатием. Скорость в фоне и при массовой проверке не измеряется; её измеряет интерактивный L2-чекер (`ConnectBest` для топ-16 кандидатов и одиночная проверка сервера) и переиспользует выборку 12 часов (`Vpn:Checks:SpeedRefreshHours`). Ошибки конфигурации и запуска классифицируются в `CheckFailureKind` (`Unsupported`, `Timeout`, `ProxyUnavailable`, `RequestFailed` и др.) и сохраняются очищенными.
- `ServerMaintenanceService.cs`, `ServerMaintenanceScheduler.cs` — ежедневная очистка данных: удаление истории проверок старше 30 дней и серверов из источников, не встречавшихся 14 дней (избранные и ручные серверы по умолчанию сохраняются); настройки `Vpn:Maintenance:*`.
- `SourceSyncScheduler.cs`, `ServerAutoCheckScheduler.cs` — планировщики с настройками из `appsettings.json` / переменных окружения. `ServerAutoCheckScheduler` работает и при подключённом туннеле (новые пакеты приостанавливаются только в состояниях `Connecting`/`Reconnecting`), после каждого пакета публикует результаты в UI (`PublishAutoCheckedServers`), а полное `ServersUpdated` отправляет не чаще раза в 5 минут.
- `Apps/WindowsApplicationDiscoveryService.cs` — обнаружение запущенных, установленных и упакованных приложений для UI раздельного туннелирования.

### VpnClient.UI

- WPF (`net8.0-windows`), `WPF-UI 4.3.0`, `WPF-UI.Tray 4.3.0`, `CommunityToolkit.Mvvm 8.4.2`, `ZXing.Net 0.16.11`; исполняемый файл — `FrenchmansVpn.exe` (сборка проекта `VpnClient.UI`).
- `Views/` и `ViewModels/`: Dashboard, Servers, Sources, Programs (split tunneling), Settings, Logs, `AddServerDialog`, редактор правил. На главной — быстрый выбор сервера (до 100 избранных/рабочих/с минимальным пингом), карточка выбранного сервера, активный профиль, график скорости за 60 с (`Controls/SpeedChart`) и горячие клавиши `Ctrl+1…6` / `Enter`. На странице серверов — флаги стран (`Controls/CountryFlag`, `Services/CountryFlags`), поиск, фильтры, сортировка, группировка, панель деталей и истории.
- `Services/IpcService.cs` — именованный канал (для `ListServers` таймаут 2 мин; при таймауте — локализованное сообщение); `TrayService` — иконка в трее с цветным бейджем состояния; `LocalizationService` — RU/EN/FR/DE; `SettingsService` — `%LocalAppData%\VpnClient\ui-settings.json`; `ThemeService`, `AutostartService`, `QrCodeService`, `SingleInstanceService`.
- `Services/UpdateChecker.cs` — ручная проверка обновлений через GitHub Releases API (`releases/latest`), сравнение версий и открытие страницы релиза; `Services/AppVersion.cs` — версия из `AssemblyInformationalVersion`; `Services/LogLineClassifier.cs` — определение уровня строк журнала для фильтрации.
- UI не требует прав администратора и общается со службой только через IPC.

## Потоки данных

### Подключение

1. UI отправляет `ConnectServer` / `ConnectBest` / `SetConnectionMode` через именованный канал.
2. `ConnectionManager` выбирает сервер, проверяет предусловия (ядро, Wintun, права, конфликтующие VPN/маршруты).
3. `SingBoxConfigRenderer` формирует конфигурацию: outbound выбранного протокола, TUN или mixed inbound, DNS, маршруты, правила split tunneling.
4. В режиме TUN добавляется loopback-only mixed inbound для проверки состояния через сам sing-box.
5. `SingBoxProcess` запускает `sing-box.exe`; выполняется проверка доступности через `verify-in` (по умолчанию `https://www.gstatic.com/generate_204`).
6. Если выбранный вручную сервер не прошёл проверку подключения, `ConnectionFallbackPlanner` выбирает до 16 кандидатов (свежие рабочие серверы; выше ценятся та же страна, протокол и недавняя проверка), `ConnectionManager` проверяет их пачками по 4 через временный sing-box (HTTP 204) в пределах 60 с и подключается к первому подтверждённому (не более 4 попыток, общий бюджет 95 с). Ручной выбор остаётся приоритетным, пока сервер работает.
7. При успехе включаются системный прокси (если выбран режим proxy) и Kill Switch (если включён), UI получает события статуса и трафика.

### Проверка серверов и Connect Best

- Ручная проверка: команды `CheckServer` (L2, одиночный сервер), `CheckAllServers` (L1, массовая доступность без скорости).
- Уровни проверок: L1 — доступность (TCP-диагностика для не-WireGuard + две HTTP-пробы `204` через временный sing-box с кворумом 2/2; после первой неудачи пробы не продолжаются); L2 — качество (три пробы с медианой задержки, джиттером и опциональной скоростью); L0 — пассивные данные реальных сессий (runtime health). В интерактивном L2 по умолчанию 3 пробы; успех — строгое большинство успешных проб, пробы прекращаются досрочно, только когда кворум уже математически недостижим. Задержка — медиана успешных проб, джиттер — среднее абсолютное отличие соседних успешных проб. `ProbeCount`/`ProbeSuccessCount` сохраняются в истории.
- Проверка скорости выполняется только после успешной проверки доступности (включая WireGuard) и не может сделать сервер нерабочим: загрузка включена по умолчанию (`Vpn:Checks:CheckSpeed`, `DownloadSpeedUrl` = `https://speed.cloudflare.com/__down?bytes=524288`), выгрузка отключена (`CheckUpload`, `UploadSpeedUrl` = `https://speed.cloudflare.com/__up`). Пустой URL отключает соответствующую проверку; размер выборки, таймаут и интервал переиспользования задаются `SpeedSampleBytes`, `SpeedTimeoutSeconds` и `SpeedRefreshHours` (по умолчанию 12 ч). Фоновая автопроверка и `CheckAllServers` скорость не измеряют.
- Автопроверка: `ServerAutoCheckPlanner` выбирает серверы с истёкшим сроком перепроверки в порядке приоритета: ни разу не проверенные → рабочие (последняя проверка успешна) → сбойные; внутри уровня — давнее всего проверенные. `ServerAutoCheckService` делит их на пакеты (`BatchSize = 8`), проверяет через L1-конфигурацию `SingBoxServerChecker` (`MaxConcurrency = 4`, две HTTP-пробы с кворумом 2/2, без скорости), сохраняет результаты в SQLite и после каждого пакета публикует их в UI. `ServerAutoCheckScheduler` работает и при подключённом туннеле, приостанавливая новые пакеты только в `Connecting`/`Reconnecting`; полное событие `ServersUpdated` отправляется не чаще раза в 5 минут.
- По умолчанию: задержка старта 15 с, опрос каждые 60 с, успешные серверы перепроверяются через 30 мин, неуспешные — через 120 мин, не более 128 проверок за цикл, пауза 2 с между пакетами.
- Список серверов в UI: порядок по умолчанию — рабочие → ни разу не проверенные → сбойные; внутри уровня избранные выше, затем по задержке и имени. Результаты фоновых проверок применяются на месте (`ApplyBackgroundChecks`) без прокрутки к выбранному серверу и без полной перезагрузки IPC; доступны поиск, фильтры по статусу/протоколу/стране/источнику, сортировка и группировка.
- `ServerCheckGate`: фоновые проверки идут через `RunAsync`, ручные и `ConnectBest` — через `RunForegroundAsync` (высокий приоритет, обгоняют очередь фоновых ожидающих); отмена ожидающего не блокирует остальных.
- Обслуживание данных: `ServerMaintenanceScheduler` запускается через 5 минут после старта и раз в 24 часа; политика `PruneHistoryAsync` удаляет историю проверок старше 30 дней (`CheckHistoryRetentionDays`), `RemoveStaleAsync` — серверы источников, не встречавшиеся 14 дней (`ServerRetentionDays`), сохраняя избранные и ручные серверы (`KeepFavorites`, `KeepManual`).
- SQLite schema v3: к `checks`/`check_history` добавлены `probe_count` и `probe_success_count` (старые базы мигрируют через `ALTER TABLE`); скорость и джиттер хранятся и передаются в `ServerSummary` (`DownloadKbps`, `UploadKbps`, `JitterMs`), отображаются в таблице серверов и истории проверок.
- `ServerRating` учитывает успешность, задержку, джиттер, долю успешных проб, последние и последовательные неудачи и риск-флаги; итоговый score умножается на фактор уверенности (число проб, `ConfidenceFloor`) и свежести (полураспад 6 ч, `FreshnessFloor`): одна удачная или старая проверка не обгоняет стабильный свежий сервер. При отсутствии измерений скорости вес скорости перераспределяется между остальными компонентами. `IsStale` отмечает проверки старше 90 минут (`MaxCheckAge`). `IsReachable` требует успешной последней проверки; `ConnectBestSelector` выбирает лучший только среди `IsReachable`, ставит свежие рабочие серверы перед устаревшими (устаревшие используются как fallback с `UsedStaleData`), а нерабочие — в конец `FailoverOrder`. `ConnectBest` пытается подключаться по порядку до первого успешного.
- Ошибки UI: `DashboardViewModel.ApplyException` показывает локализованное сообщение и код ошибки (таймаут IPC — `OperationTimedOut`), но не запускает аварийный сценарий переподключения; `CrashReconnectRequested` удалён.
- IPC: лимит сообщения увеличен до 64 МиБ (`Ipc.MaxMessageBytes`), для `ListServers` задан отдельный таймаут 2 минуты (`Ipc.ServerListTimeout`), `IpcClient` при таймауте бросает `IpcTimeoutException`.
- DNS: в режиме DoH `DnsManager` добавляет запасные endpoint'ы (по умолчанию Google и Quad9 к Cloudflare), создаёт `evaluate`-правила для всех провайдеров и `race`-правила `respond` для `NOERROR`/`NXDOMAIN`; таймаут запроса 3 с. Зависший или сброшенный провайдер не блокирует разрешение имён.

### Runtime health и failover

- `RuntimeHealthTracker` / `ConnectionHealthMonitor` периодически проверяют туннель через локальный прокси (по умолчанию интервал 15 с, таймаут 5 с, порог 3 ошибки).
- После порога ошибок соединение переводится в `Reconnecting`: сначала пробуются сохранённые кандидаты failover-порядка (до 5 попыток по умолчанию), а если список пуст или исчерпан — live-проверенный пул резервных серверов (`ConnectionFallbackPlanner` + HTTP 204, как при ручном подключении).
- При неудачном failover состояние становится `Failed`, watchdogs не снимают Kill Switch и не трогают чужие правила.
- Настройки: `Vpn:RuntimeHealth:*` в конфигурации службы и переключатель в UI.

### Раздельное туннелирование

- Профили: `AllThroughVpn`, `OnlySelected`, `BanksDirect`, `BrowserOnly`, `AllExcept`; пользователь может создавать, клонировать и редактировать профили.
- Правила приложений: `.exe` по имени/пути/regex, helper-процессы, упакованные приложения (PackageFamilyName, AUMID и др.).
- Правила доменов: exact, suffix, keyword, regex; правила IP/CIDR; LAN bypass.
- `SplitTunnelingRenderer` встраивает rule-set и DNS-правила в конфигурацию sing-box. Изменения rule-set применяются без разрыва активных соединений; структурные изменения требуют перезапуска ядра.

### Источники

- При первой установке `DefaultSourceSeeder` добавляет 23 встроенных публичных источника (первыми — списки igareck/vpn-configs-for-russia) и создаёт маркер `default-sources-seeded`; удалённые пользователем встроенные источники повторно не добавляются.
- `SourceSyncService` загружает подписки, парсит серверы, обновляет записи в SQLite и сохраняет ошибки/время последнего успеха.
- Пользовательские источники поддерживают интервал обновления не менее 60 минут.

## Безопасность и целостность

- **Ядро:** `SingBoxRelease` фиксирует версию sing-box 1.14.9, SHA-256 архивов и извлечённых `sing-box.exe` для x64/ARM64, версию Wintun 0.14.1, SHA-256 архива Wintun. `Fetch-CoreArtifacts.ps1` проверяет хеши и Authenticode-подпись `wintun.dll`; `SingBoxProcess` повторно проверяет SHA-256 `sing-box.exe` перед `check`, `run` и probe.
- **Секреты:** `WindowsDpapiSecretProtector` защищает чувствительные поля; `SensitiveDataSanitizer` используется для журналов и экспорта.
- **IPC:** ограниченный ACL канала, проверка SID клиента, версия протокола, белый список команд; UI не имеет прав администратора.
- **Очистка:** `VpnClient.Service.exe uninstall-cleanup` снимает только собственные фильтры WFP, выполняет восстановление и не запускает глобальные сбросы (`netsh reset`, сброс всех маршрутов/DNS/WFP).
- **Данные:** `%ProgramData%\VpnClient` (SQLite `vpnclient.db`, `logs`, `runtime`, `recovery`); UI-настройки — `%LocalAppData%\VpnClient\ui-settings.json`.

## Тесты

- `test/VpnClient.Tests` — 141 тест Core/Shared: парсеры, проверки, SQLite, DPAPI, рендеринг sing-box, DNS DoH/race, IPC-фрейминг и клиент, split tunneling, встроенные источники, `ConnectionFallbackPlanner`.
- `test/VpnClient.Stage6.Tests` — 106 тестов службы/UI: IPC-контракты и таймауты, health/failover, проверки и классификация ошибок sing-box, диагностика, автозапуск, локализация (RU/EN/FR/DE), настройки, восстановление, обслуживание данных, автопроверка и live-обновление списка серверов, флаги стран, график скорости, фильтры журналов, проверка обновлений, версия приложения.
- Итого 247 тестов; запуск: `dotnet test VpnClient.sln -c Release`.
