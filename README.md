<div align="center">
  <img src="docs/logo.png" alt="FrenchmansVpn" width="128" />

  # FrenchmansVpn

  **Открытый VPN-клиент для Windows 10/11 на базе sing-box, WPF и службы Windows**

  [![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
  [![Release](https://img.shields.io/badge/release-v1.0.11-brightgreen.svg)](https://github.com/afrenchmans/a-frenchmans-vpn/releases/latest)
  ![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-0078D4.svg)
  ![.NET](https://img.shields.io/badge/.NET-8.0-512BD4.svg)

  [Скачать последний релиз](https://github.com/afrenchmans/a-frenchmans-vpn/releases/latest) · [English](README.en.md) · [Архитектура](docs/ARCHITECTURE.md) · [Сборка](docs/BUILDING.md) · [Приватность](docs/PRIVACY.md)
</div>

![Главное окно FrenchmansVpn](docs/screenshot-dashboard.png)

> [!WARNING]
> **Публичные VPN-серверы небезопасны по умолчанию.** Владельцы публичных серверов могут видеть и изменять незашифрованный трафик. Не вводите пароли, платёжные данные, документы и другую чувствительную информацию при работе через публичные серверы. Проверяйте TLS-сертификаты. VPN не делает публичный сервер доверенным.

## О приложении

**FrenchmansVpn** — настольный VPN-клиент для Windows 10/11 с графическим интерфейсом на WPF (WPF-UI), привилегированной фоновой службой и встроенным ядром **sing-box 1.14.9**. Приложение объединяет публичные подписки и ручные серверы, проверяет доступность серверов, автоматически выбирает лучший работоспособный сервер, поддерживает TUN и системный прокси, Kill Switch на базе Windows Filtering Platform (WFP) и раздельное туннелирование по приложениям, доменам и IP-адресам.

Приложение не содержит телеметрии и аналитики, не требует прав администратора для пользовательского интерфейса и хранит настройки локально.

## Возможности

### Серверы и источники

- **Протоколы:** VLESS, VMess, Trojan, Shadowsocks, WireGuard.
- **Ручное добавление:** ссылки `vless://`, `vmess://`, `trojan://`, `ss://` и полные конфигурации WireGuard (`[Interface]` / `[Peer]`).
- **Импорт:** из буфера обмена и QR-кодов (изображение или буфер обмена).
- **23 встроенных публичных источника** подписок (igareck RU, Pawdroid, ripaojiedian, mahdibland, NoMoreWalls, xrayvip и другие), засеиваемых один раз для новых установок. Первыми идут два списка сообщества igareck/vpn-configs-for-russia.
- **Пользовательские источники:** собственные подписки с настраиваемым интервалом обновления (не чаще раза в 60 минут).
- **Форматы подписок:** открытый текст, Base64, JSON, WireGuard; автоматическое определение формата.
- **Автообновление источников** фоновой службой по расписанию.
- **Проверка серверов:** TCP-проверка и многократные HTTP-проверки через временный sing-box (по умолчанию 3 пробы с кворумом большинства), медианная задержка, джиттер, проверка скорости загрузки (по умолчанию до 512 КиБ через `speed.cloudflare.com`, настраивается или отключается в `Vpn:Checks`), история проверок, статусы, риск-бейджи (публичный сервер, медленный, нестабильный, неудачная проверка).
- **Автопроверка:** фоновая проверка серверов пакетами (по умолчанию 8 серверов с задержкой 2 с, до 128 проверок за цикл); успешные серверы перепроверяются каждые 30 минут, неуспешные — каждые 120 минут, с измерением скорости по настройкам `Vpn:Checks`.

### Подключение и защита

- **Режимы подключения:** TUN (sing-box + Wintun) и системный прокси Windows.
- **Connect Best:** выбор и подключение лучшего сервера, у которого последняя проверка успешна, с учётом свежести, задержки, стабильности и скорости; рабочие серверы ставятся первыми в порядок failover.
- **Мониторинг здоровья туннеля:** периодическая проверка через локальный loopback-прокси sing-box (по умолчанию HTTP 204 `https://www.gstatic.com/generate_204`), автоматический перевод в `Reconnecting` после серии ошибок и failover по упорядоченному списку серверов.
- **Kill Switch:** фильтры WFP, принадлежащие только приложению; при аварийном завершении и деинсталляции удаляются только собственные фильтры и sublayer.
- **Восстановление после сбоев:** `RecoveryManager`, очистка устаревших сессий, восстановление состояния Kill Switch.
- **Безопасность службы:** служба работает под `LocalSystem`, UI — без прав администратора; IPC через именованный канал с ограниченным ACL, проверкой SID клиента и версии протокола.
- **Проверка целостности ядра:** SHA-256 архивов и извлечённого `sing-box.exe`, проверка подписи `wintun.dll` при сборке и повторная проверка `sing-box.exe` перед запуском.

### Раздельное туннелирование

- Профили правил, включая профиль **Banks direct** для банковских клиентов.
- Правила для `.exe`, helper-процессов, установленных и упакованных (UWP/MSIX) приложений.
- Правила по доменам: точное совпадение, суффикс, ключевое слово, регулярное выражение.
- Правила по IP-адресам и CIDR, обход локальной сети (LAN bypass).
- Два режима: «только выбранные через VPN» и «всё через VPN, кроме выбранных».
- Изменения содержимого rule-set применяются без разрыва соединений; структурные изменения требуют перезапуска ядра.

### Интерфейс

- Русский, English, Français и Deutsch с переключением без перезапуска.
- Темы: системная, светлая, тёмная.
- Трей-иконка с индикатором состояния (отключено, подключение/проверка, подключено, ошибка), закрытие в трей, уведомления.
- Автозапуск при входе в Windows (для текущего пользователя, без прав администратора).
- Журнал работы с очисткой чувствительных данных при экспорте (санитизация логов).

## Установка

Готовый установщик публикуется только в разделе **[Releases](https://github.com/afrenchmans/a-frenchmans-vpn/releases/latest)**.

| Файл | Описание |
|---|---|
| `FrenchmansVpn-1.0.11-win-x64.msi` | Установщик для Windows 10/11 x64 (self-contained, .NET 8 не требуется устанавливать отдельно) |
| `FrenchmansVpn-1.0.11-win-x64.msi.sha256` | Контрольная сумма SHA-256 |

1. Скачайте MSI и файл `.sha256` из последнего релиза.
2. Проверьте контрольную сумму:

   ```powershell
   Get-FileHash .\FrenchmansVpn-1.0.11-win-x64.msi -Algorithm SHA256
   Get-Content .\FrenchmansVpn-1.0.11-win-x64.msi.sha256
   ```

3. Установите пакет (потребуются права администратора, так как устанавливается служба Windows):

   ```powershell
   msiexec.exe /i .\FrenchmansVpn-1.0.11-win-x64.msi
   ```

4. Запустите **FrenchmansVpn** из меню «Пуск».

> [!NOTE]
> Публичный MSI в релизе **не подписан Authenticode** (сертификат code signing не используется). Windows SmartScreen может показать предупреждение «Неизвестный издатель». Перед запуском обязательно сверьте SHA-256 с файлом `.sha256` из релиза.
>
> Служба устанавливается как `FrenchmansVpn Service` (имя службы `VpnClient.Service`), запускается автоматически и работает от `LocalSystem`. Исполняемый файл интерфейса — `FrenchmansVpn.exe`; имя службы и пути (`VpnClient.Service`, `C:\Program Files\VpnClient`, `%ProgramData%\VpnClient`) сохранены для совместимости обновлений и данных.

Удаление:

```powershell
msiexec.exe /x .\FrenchmansVpn-1.0.11-win-x64.msi
```

При удалении приложение удаляет собственные фильтры WFP и выполняет очистку, но **не удаляет** `%ProgramData%\VpnClient` с базой данных, журналами и настройками. Эти данные можно удалить вручную после удаления приложения.

## Сборка из исходников

Требования: Windows 10/11, [.NET SDK 8](https://dotnet.microsoft.com/download/dotnet/8.0), PowerShell 5.1 или 7, доступ к NuGet и GitHub Releases (для загрузки закреплённых версий sing-box и Wintun).

```powershell
dotnet restore VpnClient.sln --locked-mode
dotnet build VpnClient.sln -c Release --no-restore
dotnet test VpnClient.sln -c Release --no-build
dotnet format VpnClient.sln --verify-no-changes
```

Сборка установщика:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass `
    -File .\installer\Build-Installer.ps1 `
    -Architecture win-x64 `
    -Version 1.0.11 `
    -OutputDirectory artifacts\installer
```

Скрипт сам загрузит и проверит `sing-box 1.14.9` и `Wintun 0.14.1` (если не указан `-SkipArtifactFetch`), опубликует self-contained приложение и соберёт MSI через WiX Toolset v4. Для сборки ARM64 используйте `-Architecture win-arm64`.

Подробности: [docs/BUILDING.md](docs/BUILDING.md) и [installer/README.md](installer/README.md).

## Архитектура

| Компонент | Назначение |
|---|---|
| `src/VpnClient.Shared` | Контракты IPC, модель запросов/ответов/событий, кадрирование сообщений именованного канала |
| `src/VpnClient.Core` | Модели, парсеры ссылок/подписок/WireGuard, проверки серверов, SQLite-репозитории, DPAPI-защита секретов, рендеринг конфигурации sing-box, раздельное туннелирование, каталог встроенных источников |
| `src/VpnClient.Service` | Служба Windows: IPC-сервер, `ConnectionManager`, процесс sing-box, WFP Kill Switch, системный прокси, планировщики источников и автопроверки, мониторинг здоровья, восстановление |
| `src/VpnClient.UI` | WPF-интерфейс (WPF-UI, CommunityToolkit.Mvvm): представления, ViewModel, трей, локализация, настройки, QR-импорт |
| `test/VpnClient.Tests` | Модульные тесты Core/Shared (парсинг, проверки, SQLite, безопасность, рендеринг, источники) |
| `test/VpnClient.Stage6.Tests` | Тесты службы и UI (IPC, health/failover, автозапуск, локализация, настройки, восстановление) |
| `installer/` | WiX-пакет MSI, скрипт сборки, уведомления третьих сторон |

Всего **136 модульных тестов** (89 + 47). Подробное описание потоков данных, проверок и компонентов — в [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

### Сетевая модель

```text
VpnClient.UI (WPF, без admin)
        │  именованный канал (ограниченный ACL, проверка SID)
        ▼
VpnClient.Service (Windows Service, LocalSystem)
        ├─ ConnectionManager ──► sing-box 1.14.9 (TUN / mixed inbound)
        │        ├─ WFP Kill Switch
        │        ├─ системный прокси Windows
        │        └─ мониторинг здоровья и failover
        ├─ SourceSyncScheduler ──► публичные подписки и пользовательские источники
        ├─ ServerAutoCheckScheduler ──► проверки серверов через sing-box
        └─ %ProgramData%\VpnClient\vpnclient.db (SQLite), журналы, recovery
```

## Данные и приватность

- Приложение **не отправляет телеметрию и аналитику**, не выполняет автоматическую проверку обновлений.
- Настройки интерфейса: `%LocalAppData%\VpnClient\ui-settings.json`.
- Данные службы: `%ProgramData%\VpnClient` (база `vpnclient.db`, журналы, состояние recovery/runtime/kill-switch).
- Секреты серверов защищаются DPAPI; журналы и экспорт журналов санитизируются.
- Сетевые запросы выполняются к выбранным вами источникам подписок, проверяемым VPN-серверам, целям HTTP-проверок (`Vpn:VerificationUrl`, по умолчанию `https://www.gstatic.com/generate_204`) и, при включённой проверке скорости, к настроенным URL скорости (по умолчанию `speed.cloudflare.com`; проверка выгрузки отключена). При сборке MSI дополнительно загружаются официальные релизы sing-box и Wintun.
- Публичные источники и публичные серверы управляются третьими лицами и имеют собственные политики конфиденциальности.

Подробнее: [docs/PRIVACY.md](docs/PRIVACY.md).

## Ограничения и отказ от ответственности

- Бесплатные публичные серверы нестабильны, могут быть перегружены, недоступны или скомпрометированы; некоторые источники могут не отвечать.
- Приложение не предназначено для обхода законов и правил вашей страны или организации. Ответственность за использование несёт пользователь.
- Программное обеспечение предоставляется «как есть», без гарантий; см. [LICENSE](LICENSE).
- MSI в публичном релизе не подписан Authenticode.

## Лицензия

Исходный код проекта распространяется по лицензии **[MIT](LICENSE)** © 2026 FrenchmansVpn contributors.

Сторонние компоненты (sing-box, Wintun, .NET, NuGet-пакеты) распространяются по своим лицензиям. См. [installer/THIRD-PARTY-NOTICES.md](installer/THIRD-PARTY-NOTICES.md) и [installer/Licenses/VpnClient-License-Review.md](installer/Licenses/VpnClient-License-Review.md).

## Обратная связь и безопасность

- Ошибки и предложения: [GitHub Issues](https://github.com/afrenchmans/a-frenchmans-vpn/issues).
- Уязвимости: см. [SECURITY.md](SECURITY.md). Не публикуйте в Issues пароли, приватные ключи, токены, рабочие конфигурации и полные журналы.
- Участие в разработке: [CONTRIBUTING.md](CONTRIBUTING.md).
