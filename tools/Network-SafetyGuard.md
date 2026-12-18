# Network Safety Guard (автоматический откат сети)

`tools\Network-SafetyGuard.ps1` — страховка для любых экспериментов с сетевыми настройками
Windows: маршруты, DNS, метрики интерфейсов, прокси, включение/выключение адаптеров.
Перед экспериментом скрипт снимает снимок рабочей конфигурации и запускает отдельный
watchdog-процесс. Если интернет пропадает дольше заданного окна, снимок автоматически
восстанавливается. Дополнительно создаётся задача на запуск отката после перезагрузки.

Скрипт рассчитан на Windows 10/11, Windows PowerShell 5.1 и PowerShell 7, требует прав
администратора для `Begin` / `Rollback` (watchdog наследует права от `Begin`).

## Быстрый старт

```powershell
Set-Location C:\path\to\a-frenchmans-vpn

# 1. Проверить готовность, права и доступность интернета
powershell.exe -NoProfile -ExecutionPolicy Bypass `
    -File .\tools\Network-SafetyGuard.ps1 -Mode Diagnose

# 2. Снять снимок и включить защиту
powershell.exe -NoProfile -ExecutionPolicy Bypass `
    -File .\tools\Network-SafetyGuard.ps1 -Mode Begin `
    -Reason "эксперимент с DNS/маршрутами" -FailureSeconds 60 -MaxGuardMinutes 60

# 3. Выполнить эксперимент

# 4a. Всё работает — оставить изменения
powershell.exe -NoProfile -ExecutionPolicy Bypass `
    -File .\tools\Network-SafetyGuard.ps1 -Mode Commit

# 4b. Нужно вернуть всё назад вручную
powershell.exe -NoProfile -ExecutionPolicy Bypass `
    -File .\tools\Network-SafetyGuard.ps1 -Mode Rollback
```

Если интернет пропал сам, watchdog выполнит откат без участия пользователя.
`Commit` отказывается работать при нерабочем интернете — сначала `Rollback` или
ручное исправление.

В каталоге активной защиты создаются `ROLLBACK.cmd` и `COMMIT.cmd` — их можно
запустить двойным щелчком для аварийного отката/фиксации.

## Параметры

| Параметр | По умолчанию | Назначение |
|---|---|---|
| `-Mode Begin` | — | Снимок + watchdog + задача на перезагрузку |
| `-Mode Status` | — | Состояние, heartbeat watchdog и текущая проверка сети |
| `-Mode Commit` | — | Оставить эксперимент, проверить интернет, снять защиту |
| `-Mode Rollback` | — | Немедленно восстановить снимок |
| `-Mode Diagnose` | — | Только чтение: cmdlets, права, probe, состояние |
| `-Mode RollbackIfArmed` | — | Служебный режим стартовой задачи |
| `-Mode Watch` | — | Служебный цикл watchdog |
| `-GuardDirectory` | `%ProgramData%\VpnClient\network-guard` | Каталог снимков и логов |
| `-Reason` | пусто | Комментарий к снимку |
| `-GraceSeconds` | `20` | Начальная пауза после `Begin`, чтобы эксперимент успел начаться |
| `-FailureSeconds` | `60` | Сколько секунд интернет должен быть недоступен непрерывно |
| `-ProbeIntervalSeconds` | `5` | Пауза между проверками |
| `-MaxGuardMinutes` | `60` | Через сколько минут без `Commit` выполнить откат; `0` — без ограничения |
| `-RecoveryVerifySeconds` | `30` | Сколько ждать восстановления интернета после отката |
| `-ProbeUrls` | gstatic + msftconnecttest | Свои URL для проверки доступности |
| `-AllowOffline` | выкл. | Разрешить `Begin` при уже сломанном интернете |
| `-SkipScheduledTask` | выкл. | Не создавать задачу отката после перезагрузки |
| `-NoRestoreUserProxy` | выкл. | Не трогать прокси текущего пользователя (HKCU) |
| `-RemoveNewDefaultRoutes` | выкл. | Удалить default-маршруты, которых не было в снимке |

`-RemoveNewDefaultRoutes` используйте осознанно: если провайдер/роутер сменил шлюз
или маску, старый default-маршрут может быть уже неверным. По умолчанию скрипт
только добавляет отсутствующий baseline-маршрут, но не удаляет чужие.

## Что снимается и восстанавливается

Снимок (`snapshot.json`) содержит:

- состояние адаптеров: `Status`, `AdminStatus`, binding `ms_tcpip6`;
- статические/DHCP DNS по IPv4 и IPv6 для каждого интерфейса;
- метрики интерфейсов и `AutomaticMetric`;
- default-маршруты `0.0.0.0/0` и `::/0` (next hop, interface index, metric);
- WinHTTP proxy (бинарный `WinHttpSettings`) и WinINET proxy пользователя
  (`ProxyEnable`, `ProxyServer`, `ProxyOverride`, `AutoConfigURL`);
- файл `hosts` (резервная копия и SHA-256);
- состояние профилей Windows Firewall (`Domain`, `Private`, `Public`);
- версию, время, имя ПК и пользователя, создавшего снимок.

Откат идемпотентен: повторный запуск не ломает сеть, а восстанавливает те же значения.
Порядок: адаптеры → метрики → маршруты → DNS → прокси → hosts → firewall → проверка сети.

## Что скрипт принципиально не делает

- не выполняет `netsh reset`, `netsh winsock reset`, глобальный сброс WFP;
- не удаляет firewall-правила и фильтры, которые не создавал;
- не сбрасывает все маршруты и DNS-кэши «на всякий случай»;
- не трогает чужие VPN-процессы, Wintun-адаптеры и конфигурацию приложения VpnClient;
- не восстанавливает секреты, пароли Wi-Fi и содержимое других реестровых ключей.

Это ограничение осознанное: автоматический откат должен трогать только те значения,
которые были в снимке. Иначе он сам может стать причиной сетевой аварии.

## Watchdog и перезагрузка

`Begin` запускает отдельный скрытый `powershell.exe -Mode Watch`. Watchdog каждые
`ProbeIntervalSeconds` проверяет:

1. HTTP 204/200 через текущий системный прокси (`generate_204`, `connecttest.txt`);
2. прямой TCP до `1.1.1.1:443` и `8.8.8.8:53`;
3. разрешение `www.msftconnecttest.com`.

Без системного прокси требуется рабочий DNS: иначе keep-alive соединения могут
маскировать полностью сломанное разрешение имён. При настроенном прокси достаточно
успешного HTTP через прокси (типичный сценарий system-proxy VPN).

Если сеть недоступна дольше `FailureSeconds`, watchdog запускает `-Mode Rollback`
и пишет отчёт. Если после отката интернет не вернулся, снимок остаётся активным,
а стартовая задача повторит попытку после перезагрузки.

Стартовая задача `VpnClient-NetworkSafetyGuard` создаётся от `SYSTEM` с задержкой
30 секунд после старта системы. Она запускает `RollbackIfArmed` и восстанавливает
снимок, если предыдущая сессия не была закрыта через `Commit`/`Rollback`.
Если задача не создалась (например, Task Scheduler недоступен), `Begin` продолжит
работу с живым watchdog и честно сообщит, что startup-задача не зарегистрирована.

## Файлы и журналы

```text
%ProgramData%\VpnClient\network-guard\
  active\
    snapshot.json              снимок
    state.json                 фаза, PID watchdog, последний probe
    watchdog.log               журнал проверок и отката
    hosts.backup               копия hosts
    Network-SafetyGuard.ps1    копия скрипта, которую использует watchdog
    ROLLBACK.cmd               аварийный откат
    COMMIT.cmd                 фиксация
    rollback-report.txt        отчёт после отката
  history\
    20261214-113139-rolled-back\   архив снимка и отчёта
```

`Status` показывает активную фазу, последнюю проверку, живой ли watchdog и
зарегистрирована ли стартовая задача. `Diagnose` завершается с кодом `1`,
если нет сети или не хватает нужных cmdlets.

## Проверка в этом проекте

14.12.2026 выполнена проверка на реальном адаптере:

1. `Begin` с `FailureSeconds = 20`;
2. DNS Ethernet принудительно переключён на несуществующий `203.0.113.1`;
3. watchdog зафиксировал `Dns=False` и через 20 секунд запустил откат;
4. DNS восстановлен на DHCP `192.168.1.1`, HTTP 204 получен;
5. активный каталог перемещён в `history\...-rolled-back`, задача удалена.

Это именно тот сценарий, ради которого скрипт добавлен: сеть можно ломать в
контролируемом окне, а откат не зависит от того, помнит ли пользователь команды.

## Аварийные команды (если скрипт недоступен)

Восстановить DHCP DNS на основном адаптере:

```powershell
$adapter = (Get-NetAdapter | Where-Object Status -eq 'Up' | Select-Object -First 1).Name
netsh.exe interface ipv4 set dnsservers "name=$adapter" source=dhcp
netsh.exe interface ipv6 set dnsservers "name=$adapter" source=dhcp
ipconfig.exe /flushdns
```

Снять зависшую стартовую задачу:

```powershell
Unregister-ScheduledTask -TaskName 'VpnClient-NetworkSafetyGuard' -Confirm:$false
```

Удалять `%ProgramData%\VpnClient\network-guard` вручную не рекомендуется, пока
не выполнен `Rollback`: в каталоге лежит снимок, который может понадобиться.

## Ограничения

- Скрипт не является заменой резервной копии Windows и не восстанавливает
  IP-адреса/шлюзы, если адаптер был перенастроен вручную (он восстанавливает
  default-маршруты и DNS, но не адрес интерфейса).
- Если эксперимент удалит сам `%ProgramData%\VpnClient\network-guard` или остановит
  все процессы PowerShell, автоматический откат не сработает; спасёт только
  стартовая задача после перезагрузки.
- Проверка HTTPS зависит от доверия к корневым сертификатам и системному прокси.
  В закрытых сетях задайте свои `-ProbeUrls`.
- Для тестов kill switch самого VpnClient используйте `VpnClient.Service.exe
  uninstall-cleanup` / настройки приложения: этот guard не сбрасывает WFP-фильтры
  приложения и не должен маскировать его поведение.
