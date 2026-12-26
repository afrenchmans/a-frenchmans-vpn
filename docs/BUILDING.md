# Сборка из исходников

## Требования

- Windows 10/11 x64 (сборка ARM64 поддерживается скриптом установщика).
- [.NET SDK 8](https://dotnet.microsoft.com/download/dotnet/8.0) (проверка: `dotnet --version`).
- Windows PowerShell 5.1 или PowerShell 7.
- Доступ в интернет:
  - NuGet (пакеты .NET, WPF-UI, CommunityToolkit.Mvvm, xUnit, WiX Toolset v4 SDK 4.0.5);
  - GitHub Releases `SagerNet/sing-box` (v1.14.9);
  - `https://www.wintun.net/builds/wintun-0.14.1.zip`.
- Для подписи MSI (необязательно): доверенный сертификат code signing в `Cert:\LocalMachine\My`, SHA-1 отпечаток и `signtool.exe` из Windows SDK.

## Сборка и тесты

Из корня репозитория:

```powershell
dotnet restore VpnClient.sln --locked-mode
dotnet build VpnClient.sln -c Release --no-restore
dotnet test VpnClient.sln -c Release --no-build
dotnet format VpnClient.sln --verify-no-changes
```

Ожидаемый результат тестов: 247 пройденных тестов (141 в `VpnClient.Tests` + 106 в `VpnClient.Stage6.Tests`).

`packages.lock.json` в проектах хранятся RID-нейтральными. `Build-Installer.ps1` при необходимости временно восстанавливает RID-специфичные цели и возвращает lock-файлы в исходное состояние.

## Сборка установщика MSI

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass `
    -File .\installer\Build-Installer.ps1 `
    -Architecture win-x64 `
    -Version 1.0.13 `
    -OutputDirectory artifacts\installer
```

Результат:

```text
artifacts\installer\FrenchmansVpn-1.0.13-win-x64.msi
artifacts\installer\FrenchmansVpn-1.0.13-win-x64.msi.sha256
```

Для ARM64:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass `
    -File .\installer\Build-Installer.ps1 `
    -Architecture win-arm64 `
    -Version 1.0.13 `
    -OutputDirectory artifacts\installer
```

### Параметры Build-Installer.ps1

| Параметр | Назначение |
|---|---|
| `-Architecture win-x64 \| win-arm64` | Целевая архитектура (по умолчанию `win-x64`) |
| `-Version` | Версия продукта и MSI (по умолчанию `1.0.13`) |
| `-OutputDirectory` | Каталог артефактов (по умолчанию `artifacts\installer`) |
| `-DotnetPath` | Путь к `dotnet.exe`, если его нет в `PATH` |
| `-SelfContained` | Публикация с .NET Runtime внутри (по умолчанию `true`); `-SelfContained:$false` — framework-dependent |
| `-SkipArtifactFetch` | Не скачивать sing-box/Wintun, использовать уже подготовленные артефакты |
| `-SkipInstaller` | Только publish приложения, без сборки MSI |
| `-CertificateThumbprint` | SHA-1 сертификата для подписи файлов и MSI |
| `-SigntoolPath`, `-TimestampUrl` | Путь к `signtool.exe` и сервер меток времени |

Скрипт вызывает `tools\Fetch-CoreArtifacts.ps1`, который скачивает официальные архивы, проверяет SHA-256 и подпись Wintun, копирует лицензии/уведомления и подготавливает `sing-box.exe` + `wintun.dll` для выбранной архитектуры. Закреплённые константы находятся в `src\VpnClient.Core\SingBox\SingBoxRelease.cs`.

## Структура MSI

- `FrenchmansVpn.exe`, `VpnClient.Service.exe` и runtime-файлы self-contained публикации;
- служба `VpnClient.Service` (`FrenchmansVpn Service`), `LocalSystem`, автоматический запуск, восстановление после сбоев;
- `tools\sing-box\win-x64\` или `win-arm64\` с `sing-box.exe` и `wintun.dll`;
- официальные лицензии/уведомления sing-box и Wintun, `THIRD-PARTY-NOTICES.md`, `Licenses\VpnClient-License-Review.md`;
- ярлык в меню «Пуск» `FrenchmansVpn`;
- установка в `ProgramFiles64Folder\VpnClient`;
- ARP-иконка из `src\VpnClient.UI\Resources\vpn-logo.ico`.

## Подпись (необязательно)

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass `
    -File .\installer\Build-Installer.ps1 `
    -Architecture win-x64 `
    -Version 1.0.13 `
    -CertificateThumbprint '<SHA1_CERT_THUMBPRINT_40_HEX>' `
    -SigntoolPath '<path-to-signtool.exe>' `
    -TimestampUrl 'http://timestamp.digicert.com'
```

Подписываются исполняемые файлы и DLL приложения и итоговый MSI. `sing-box`, `wintun.dll` и сторонние .NET-зависимости не переподписываются. SHA-256-файл формируется после финальной подписи.

## Локальный запуск без MSI

Для разработки UI можно запускать из Visual Studio / `dotnet run`, но служба `VpnClient.Service` требует прав администратора для TUN/WFP и обычно устанавливается как Windows-служба. Для полноценной проверки используйте MSI из `artifacts\installer`.

## Диагностика

- Подробная таблица ошибок сборки, подписи и установки: [installer/README.md](../installer/README.md).
- Проверка безопасности сети и аварийного восстановления: [tools/Network-SafetyGuard.md](../tools/Network-SafetyGuard.md).
- Артефакты сборки (`bin/`, `obj/`, `artifacts/`, `*.msi`) не коммитятся в репозиторий.
