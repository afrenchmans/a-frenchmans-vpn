# VpnClient installer — Этап 7

## Сборка Windows 10/11 x64

```powershell
Set-Location C:\path\to\a-frenchmans-vpn

& .\installer\Build-Installer.ps1 `
    -Architecture win-x64 `
    -Version 1.0.10 `
    -OutputDirectory artifacts\installer
```

Опциональный ARM64:

```powershell
& .\installer\Build-Installer.ps1 `
    -Architecture win-arm64 `
    -Version 1.0.10 `
    -OutputDirectory artifacts\installer
```

Результат:

```text
artifacts\installer\FrenchmansVpn-1.0.10-win-x64.msi
artifacts\installer\FrenchmansVpn-1.0.10-win-x64.msi.sha256
```

## Требования

- Windows 10/11 с Windows PowerShell 5.1 или PowerShell 7;
- .NET SDK 8;
- WiX Toolset v4 SDK **4.0.5** (`WixToolset.Sdk`) + `WixToolset.Util.wixext` **4.0.5**, восстанавливаемые NuGet;
- доступ к официальным releases GitHub sing-box + Wintun, если artifacts не подготовлены заранее;
- production Authenticode certificate только для подписания, если задан `CertificateThumbprint`;
- Windows SDK `signtool.exe`, если задан `CertificateThumbprint`.

По умолчанию publish **self-contained**: .NET 8 runtime + Windows Desktop runtime входят в MSI, отдельная установка .NET на целевой машине не требуется. Для framework-dependent сборки используйте `-SelfContained:$false` (тогда нужен .NET 8 Desktop Runtime). Лицензии встроенных runtime components должны быть проверены.

## Официальные core artifacts

Pinned:

- **sing-box 1.14.9**
  - официальный `SagerNet/sing-box` release `v1.14.9`;
  - Windows amd64 / ARM64;
  - отдельные SHA-256 official **archive** + extracted `sing-box.exe`;
  - `SingBoxProcess` снова проверяет SHA-256 `sing-box.exe` перед запуском.
- **Wintun 0.14.1**
  - `https://www.wintun.net/builds/wintun-0.14.1.zip`;
  - `amd64` / `arm64`;
  - pinned archive SHA-256;
  - `Get-AuthenticodeSignature(...).Status -eq 'Valid'`;
  - `wintun.dll` устанавливается рядом с `sing-box.exe`, не переподписывается.

Отдельно можно подготовить app layout:

```powershell
& .\tools\Fetch-CoreArtifacts.ps1 `
    -Architecture win-x64 `
    -OutputDirectory artifacts\staged-app
```

Затем указать `-SkipArtifactFetch`, при условии что `tools\sing-box\win-x64\sing-box.exe` и `wintun.dll` уже расположены в publish directory. При обычной сборке `Build-Installer` публикует app, скачивает artifacts и вызывает тот же script.

## MSI состав

- `FrenchmansVpn.exe`, `VpnClient.Service.exe`, runtime output;
- `VpnClient.Service`, **LocalSystem**, **auto-start**;
- service failure restart recovery (3 restarts, 5 s, reset 1 day);
- `tools\sing-box\win-x64\` / `win-arm64\` + `wintun.dll` + `sing-box.exe`;
- official + generated `LICENSE` / `NOTICE` / `COPYING` files, если они присутствуют;
- `licenses\VpnClient`, `THIRD-PARTY-NOTICES.md`, `installer\Licenses\VpnClient-License-Review.md`;
- Start Menu shortcut;
- `ProgramFiles64Folder\VpnClient`;
- app files installed recursively, сохраняя directory structure.

Per-user autostart приложения не включается installer. В FrenchmansVpn UI checkbox **Autostart** создаёт `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\VpnClient`, команду `"FrenchmansVpn.exe" --minimized`, без admin.

## Authenticode + checksums

Проверить certificate:

```powershell
Get-ChildItem Cert:\LocalMachine\My |
    Where-Object { $_.HasPrivateKey -and $_.NotAfter -gt (Get-Date) } |
    Select-Object Subject,Issuer,Thumbprint,NotAfter
```

Не создавайте self-signed certificate для production. Нужен publicly trusted code-signing certificate; CA, key storage, timestamp policy, certificate protection и `signtool` не встроены.

```powershell
& .\installer\Build-Installer.ps1 `
    -Architecture win-x64 `
    -Version 1.0.10 `
    -CertificateThumbprint '<SHA1_CERT_THUMBPRINT_40_HEX>' `
    -SigntoolPath '<path-to-signtool.exe>' `
    -TimestampUrl 'http://timestamp.digicert.com'
```

Подписываются:

- VpnClient `.exe` + `.dll`, имена которых начинаются `VpnClient`;
- final `.msi`.

Не переподписываются **sing-box**, **Wintun** и unrelated .NET dependencies. `signtool verify /pa` вызывается после подписи. SHA-256 `.sha256` вычисляется после final signing. **Sing-box itself is not claimed to be Authenticode-signed.** Wintun official signature проверяется отдельно.

## Install / uninstall

```powershell
msiexec.exe /i .\FrenchmansVpn-1.0.10-win-x64.msi
msiexec.exe /x .\FrenchmansVpn-1.0.10-win-x64.msi
```

Uninstall schedule `VpnClient.Service.exe uninstall-cleanup`, который:

- отключает kill switch и удаляет только **VpnClient-owned WFP filters/sublayer**;
- `RecoveryManager.RecoverAsync`, если recovery directory существует;
- не выполняет `netsh reset`, route/DNS flush, global WFP reset;
- не удаляет другие firewall rules.

Uninstall **не удаляет** `%ProgramData%\VpnClient`, в том числе `vpnclient.db`, logs, recovery, runtime, защищённые конфигурации, kill-switch state. Пользовательские данные удаляются только отдельным явным действием.

## Ручной cleanup / recovery

```powershell
& 'C:\Program Files\VpnClient\VpnClient.Service.exe' uninstall-cleanup
```

`VpnClient.Service.exe uninstall-cleanup` доступен отдельно. Он требует достаточные права для WFP + `%ProgramData%`, но **не** поднимает VPN.

Для экспериментов с сетевыми настройками Windows (DNS, маршруты, метрики, прокси, адаптеры) в проекте есть отдельная страховка с автоматическим откатом: `tools\Network-SafetyGuard.ps1`, описание — `tools\Network-SafetyGuard.md`. Скрипт снимает снимок рабочей сети, запускает watchdog и восстанавливает конфигурацию, если интернет пропадает дольше заданного окна. Это инструмент разработчика, а не часть MSI.

## Runtime health / automatic failover

После успешного подключения `VpnClient.Service` периодически проверяет туннель через собственный loopback-прокси (HTTP 204 через `verify-in` в TUN-режиме или локальный mixed inbound в SystemProxy). Проверка не зависит от того, какой маршрут выбрала Windows, и не использует внешний DNS-кэш.

- одна успешная проверка сбрасывает счётчик ошибок;
- после `FailureThreshold` ошибок подряд сервис переходит в `Reconnecting` и пробует восстановить соединение;
- для сессии **Connect Best** используется сохранённый failover order: сначала следующий сервер, затем остальные из списка;
- для ручного подключения сервис переподключается к тому же серверу, не меняя выбор пользователя;
- при исчерпании кандидатов состояние становится `Failed`; watchdog не отключает kill switch и не сбрасывает чужие сетевые настройки.

Настройка `Settings → VPN → Автоматический failover при потере туннеля` сохраняется сервисом в `%ProgramData%\VpnClient\runtime-health-enabled` и переживает перезапуск. Значения по умолчанию и параметры окружения/`appsettings.json`:

| Ключ | По умолчанию | Назначение |
|---|---:|---|
| `Vpn:RuntimeHealth:Enabled` | `true` | Начальное значение, если файл настройки ещё не создан |
| `Vpn:RuntimeHealth:ProbeIntervalSeconds` | `15` | Интервал проверок, не меньше 2 |
| `Vpn:RuntimeHealth:ProbeTimeoutSeconds` | `5` | Таймаут одной проверки, не больше интервала |
| `Vpn:RuntimeHealth:FailureThreshold` | `3` | Сколько ошибок подряд до восстановления |
| `Vpn:RuntimeHealth:MaxFailoverAttempts` | `5` | Максимум попыток за один цикл восстановления |

Проверки и восстановление пишутся в журнал сервиса и в UI (`Health`/`Failover` events, sanitized). Это runtime-функция сервиса; для неё не нужны права администратора в UI.

## Автоматическая проверка серверов

`VpnClient.Service` в фоне проверяет включённые серверы и сохраняет результаты в ту же историю, что и ручная проверка. Проверка идёт только когда туннель не активен (`Disconnected`/`Failed`), батчами и через общий gate, поэтому не пересекается с ручными проверками и `Connect Best`.

- никогда не проверенные серверы проверяются первыми;
- успешный сервер перепроверяется через `SuccessRecheckMinutes`;
- неуспешный сервер — через `FailureRecheckMinutes`;
- каждый батч завершается событием `ServersUpdated`, UI обновляет список и поднимает рабочие серверы наверх с зелёным выделением.

Параметры `appsettings.json` (или переменные окружения `Vpn__AutoCheck__...`):

| Ключ | По умолчанию | Назначение |
|---|---:|---|
| `Vpn:AutoCheck:Enabled` | `true` | Включить фоновую проверку |
| `Vpn:AutoCheck:StartupDelaySeconds` | `15` | Задержка после старта службы |
| `Vpn:AutoCheck:PollIntervalSeconds` | `60` | Пауза между циклами, не меньше 5 |
| `Vpn:AutoCheck:SuccessRecheckMinutes` | `30` | Как часто перепроверять рабочий сервер |
| `Vpn:AutoCheck:FailureRecheckMinutes` | `120` | Как часто перепроверять нерабочий сервер |
| `Vpn:AutoCheck:BatchSize` | `8` | Серверов в одном батче |
| `Vpn:AutoCheck:BatchDelaySeconds` | `2` | Пауза между батчами |
| `Vpn:AutoCheck:MaxChecksPerCycle` | `128` | Лимит проверок за цикл |

Фоновая проверка использует облегчённый режим без замера скорости, чтобы не создавать лишнюю нагрузку. Ручная кнопка **Проверить все** по-прежнему выполняет полную проверку.

## Лицензии

Технические notices не заменяют legal review. Перед shipping проверьте:

- лицензию VpnClient;
- sing-box + Wintun redistribution terms;
- .NET runtime notices при self-contained сборке (по умолчанию);
- WiX packaging-time only vs runtime;
- NuGet dependencies;
- source/rule-set/icons restrictions;
- `installer/Licenses/VpnClient-License-Review.md`;
- `installer/THIRD-PARTY-NOTICES.md`.

## Проверки

```powershell
$dotnet = 'dotnet'

& $dotnet restore VpnClient.sln --locked-mode
& $dotnet test VpnClient.sln -c Release -v:m
& $dotnet build VpnClient.sln -c Release --no-restore -v:m
& $dotnet format VpnClient.sln --verify-no-changes
```

Installer project отдельно:

```powershell
& $dotnet restore .\installer\VpnClient.Setup\VpnClient.Setup.wixproj
```

`Build-Installer.ps1 -SkipInstaller` проверяет publish без MSI. `-SkipArtifactFetch` требует заранее подготовленные artifacts.

## Типичные ошибки

| Ошибка | Причина / действие |
|---|---|
| `NU1004`, `NU1101`, `NU1201`, `NU1605` | packages.lock, package IDs/versions, runtime targets; не ослаблять locked mode. Для новых RID запускать `restore -r ... --force-evaluate`, затем `--locked-mode`. |
| `NETSDK1047` | нет `net8.0-windows/win-x64` / `win-arm64` runtime target; `restore -r <rid>`. |
| `MC3000`, `MC4100`, `MC6024`, `WIX0004`, `WIX0150`, `WIX0204`, `WIX1076` | XAML / WiX schema, preprocessor, 32-bit directory, ICE; читать точную diagnostic. В поставляемом project `ProgramFiles64Folder`; `ICE60` suppressed только потому, что WiX v4 не exposes `File@Language`; `ICE80` не suppressed. |
| `CS0246`, `CS0234`, `CS8602`, `CS8618`, `CS8619`, `CA1416`, `CA1848`, `CA1304`, `CA1305` | namespace, nullable, Windows platform, analyzer; сборка должна быть `net8.0-windows`. |
| `BadImageFormatException` | x86/x64/ARM64 binary, core artifact или runtime mismatch; использовать `win-x64` / `win-arm64`, verified official artifacts, correct `wintun.dll`. |
| `DllNotFoundException` | `wintun.dll`, `fwpuclnt.dll`, `e_sqlite3.dll`, Windows runtime; check `AppContext.BaseDirectory`, architecture, `PATH`, runtime. |
| `Core artifact SHA-256 mismatch`, `SHA-256 mismatch` | re-download official artifact; не менять hash под неизвестный binary; проверить `WindowsX64Sha256`, `WindowsX64ArchiveSha256`, `WindowsArm64*`, `WintunSha256`. |
| `WintunMissing`, `CoreMissing`, `AdminRequired`, `Conflict`, `RouteOrDnsFailed`, `VerificationFailed` | service + elevated permissions, sing-box/Wintun, other VPN, DNS/routes/proxy conflicts, VPN server/network; kill switch disable `SetKillSwitch(false)`, uninstall cleanup. |
| `Unauthorized`, `Pipe broken`, `Pipe is broken`, `IOException`, `OperationCanceledException` | service status, restricted `%ProgramData%`, allowed SIDs, cancellation; UI needn't run admin; check `VpnClient.Service`. |
| `signtool` errors | trusted cert `Cert:\LocalMachine\My`, SHA1 `CertificateThumbprint`, `/fd SHA256`, `/td SHA256`, `/tr`, `/pa`, timestamp connectivity; don't paste certificate password. |
| `ICE` warnings as errors | inspect output; suppress only `ICE60`, don't suppress `ICE80`. |
