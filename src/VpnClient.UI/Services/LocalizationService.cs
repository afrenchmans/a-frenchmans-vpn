using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace VpnClient.UI.Services;

public sealed partial class LocalizationService : ObservableObject
{
    public static LocalizationService Instance { get; } = new();

    public const string Russian = "ru";
    public const string English = "en";
    public const string French = "fr";
    public const string German = "de";

    public static IReadOnlyList<string> SupportedLanguages { get; } = [Russian, English, French, German];

    private static readonly Dictionary<string, string> Ru = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AppTitle"] = "FrenchmansVpn",
        ["Dashboard"] = "Главная",
        ["Servers"] = "Серверы",
        ["Programs"] = "Программы / раздельное туннелирование",
        ["Sources"] = "Источники",
        ["Settings"] = "Настройки",
        ["Logs"] = "Логи",
        ["Connect"] = "Подключить",
        ["Disconnect"] = "Отключить",
        ["ConnectBest"] = "Подключить лучший",
        ["Reconnect"] = "Переподключить",
        ["Cancel"] = "Отмена",
        ["Refresh"] = "Обновить",
        ["SettingsDescription"] = "Настройки интерфейса, VPN, защиты, раздельного туннелирования и Connect Best. Изменения сохраняются локально; секреты сюда не вводятся.",
        ["Appearance"] = "Внешний вид",
        ["Window"] = "Окно и запуск",
        ["VpnSettings"] = "VPN",
        ["LanguageHint"] = "Русский / English / Français / Deutsch; интерфейс переключается без перезапуска.",
        ["ThemeHint"] = "System / Light / Dark.",
        ["WindowHint"] = "Скрытие в трей, per-user autostart с minimized launch, уведомления; UI не требует прав администратора.",
        ["ConnectionModeHint"] = "TUN или системный прокси; переподключение может потребоваться.",
        ["SplitProfileHint"] = "Профили, приложения, helpers, domains/IP, LAN — во вкладке Programs.",
        ["ReconnectAfterRenderOptions"] = "Для активного VPN структурные изменения могут требовать Reconnect / restart; существующие соединения могут сброситься.",
        ["ConnectBestHint"] = "Фильтры + CheckServers + failover order; ranking предоставляет сервис.",
        ["ResetHint"] = "Сбросить только локальные UI-настройки; VPN profiles/services/server secrets не удаляются.",
        ["Apply"] = "Применить",
        ["CloseToTray"] = "Скрыть в трей",
        ["Autostart"] = "Запускать при входе в Windows",
        ["Notifications"] = "Уведомления",
        ["RestoreWindow"] = "Открыть",
        ["Quit"] = "Выход",
        ["Status"] = "Статус",
        ["CurrentServer"] = "Текущий сервер",
        ["Country"] = "Страна",
        ["Ping"] = "Пинг",
        ["Jitter"] = "Джиттер",
        ["Speed"] = "Скорость",
        ["Download"] = "Входящий трафик",
        ["Upload"] = "Исходящий трафик",
        ["SessionTraffic"] = "Трафик за сессию",
        ["SessionDuration"] = "Длительность сессии",
        ["ServerPicker"] = "Выбор сервера",
        ["Profile"] = "Профиль",
        ["Mode"] = "Режим",
        ["Tunnel"] = "TUN",
        ["SystemProxy"] = "Системный прокси",
        ["OnlySelectedThroughVpn"] = "Только выбранные через VPN",
        ["AllThroughVpnExceptSelected"] = "Всё через VPN, кроме выбранных",
        ["KillSwitchDisabled"] = "Kill switch — Этап 6",
        ["PrivacyWarningTitle"] = "Приватность и безопасность",
        ["PrivacyWarning"] =
            "Публичные серверы могут видеть и подменять нешифрованный трафик. " +
            "Не вводите пароли, платёжные данные, документы и другие чувствительные сведения. " +
            "Проверяйте TLS/сертификаты; VPN не делает сомнительный сервер доверенным. " +
            "Не сохраняйте секреты в логах, заметках, уведомлениях и общих папках.",
        ["Search"] = "Поиск",
        ["SearchApps"] = "Поиск программ",
        ["Protocol"] = "Протокол",
        ["AllProtocols"] = "Все протоколы",
        ["Source"] = "Источник",
        ["AllSources"] = "Все источники",
        ["FavoritesOnly"] = "Только избранное",
        ["Favorites"] = "Избранное",
        ["Checks"] = "Проверки",
        ["CheckServer"] = "Проверить",
        ["CheckAllServers"] = "Проверить все",
        ["Working"] = "Работает",
        ["ChecksThisSession"] = "Проверки за сессию",
        ["Checking"] = "Проверка",
        ["LastChecked"] = "Последняя проверка",
        ["LastSuccess"] = "Последний успех",
        ["LastError"] = "Последняя ошибка",
        ["RiskBadges"] = "Метки риска",
        ["RiskNoChecks"] = "Нет проверок",
        ["RiskCheckFailed"] = "Проверка не пройдена",
        ["RiskSlow"] = "Медленный",
        ["RiskUnstable"] = "Нестабильный",
        ["RiskPublicServer"] = "Публичный сервер",
        ["RiskUnknownSource"] = "Неизвестный источник",
        ["RiskNoTls"] = "Нет TLS",
        ["AddManual"] = "Добавить вручную",
        ["AddManualServer"] = "Добавить сервер / WireGuard",
        ["ManualServerHint"] =
            "Вставьте vless://, vmess://, trojan://, ss:// или полный WireGuard-конфиг ([Interface]/[Peer]).",
        ["CustomSource"] = "Свой источник",
        ["AddSource"] = "Добавить источник",
        ["ImportClipboard"] = "Импорт из буфера",
        ["ImportQrClipboard"] = "QR из буфера",
        ["ImportQrFile"] = "QR из файла",
        ["ImportQrFileFilter"] = "Изображения (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp",
        ["QrNotFound"] = "QR-код не найден.",
        ["QrImported"] = "QR-код прочитан.",
        ["WireGuard"] = "WireGuard",
        ["Remove"] = "Удалить",
        ["RemoveSelected"] = "Удалить выбранное",
        ["Disable"] = "Отключить",
        ["Enable"] = "Включить",
        ["Unsupported"] = "Не поддерживается сервисом",
        ["UnsupportedDisable"] = "Включение/отключение отдельного сервера пока не поддерживается IPC сервиса.",
        ["UnsupportedSourceType"] = "Тип источника принимается при добавлении; сервис возвращает доступные поля.",
        ["RatingNotExposed"] = "История и рейтинг показываются, если возвращаются сервисом; IPC отдаёт последние проверки.",
        ["NoData"] = "Нет данных",
        ["SplitTunneling"] = "Раздельное туннелирование",
        ["SplitMaster"] = "Раздельное туннелирование включено",
        ["RunningApps"] = "Запущенные",
        ["InstalledApps"] = "Установленные",
        ["PackagedApps"] = "Packaged / UWP",
        ["AllApps"] = "Все",
        ["DisplayName"] = "Название",
        ["ProcessName"] = "Имя процесса",
        ["ProcessPath"] = "Путь к .exe",
        ["ProcessPathRegex"] = "Regex пути",
        ["MatchType"] = "Тип совпадения",
        ["Value"] = "Значение",
        ["Publisher"] = "Издатель",
        ["PackageId"] = "Package ID",
        ["PackageFamilyName"] = "Package Family",
        ["PackageFullName"] = "Package Full Name",
        ["AppUserModelId"] = "AppUserModelId",
        ["InstallLocation"] = "Папка установки",
        ["ExePath"] = "Путь",
        ["ManualAdd"] = "Добавить .exe",
        ["ManualAddHint"] = "Выберите .exe или перетащите .exe-файлы на раздел.",
        ["DropExe"] = "Перетащите .exe сюда",
        ["AddRule"] = "Добавить правило",
        ["RemoveRule"] = "Удалить правило",
        ["EditRule"] = "Изменить",
        ["Save"] = "Сохранить",
        ["SaveProfile"] = "Сохранить профиль",
        ["CreateProfile"] = "Создать профиль",
        ["CloneProfile"] = "Клонировать профиль",
        ["DeleteProfile"] = "Удалить профиль",
        ["ProfileName"] = "Имя профиля",
        ["SelectedProfileName"] = "Текущий профиль",
        ["ProfileRules"] = "Правила профиля",
        ["Apps"] = "Программы",
        ["Helpers"] = "Вспомогательные процессы",
        ["HelperType"] = "Тип",
        ["HelperValue"] = "Процесс / путь / regex",
        ["AddHelper"] = "Добавить helper",
        ["RemoveHelper"] = "Удалить helper",
        ["IncludeKnownHelpers"] = "Добавлять известные helpers",
        ["Domains"] = "Домены",
        ["DomainType"] = "Тип домена",
        ["Domain"] = "Domain",
        ["DomainSuffix"] = "Domain suffix",
        ["DomainKeyword"] = "Domain keyword",
        ["DomainRegex"] = "Domain regex",
        ["DomainValue"] = "example.com / suffix / keyword / regex",
        ["AddDomain"] = "Добавить домен",
        ["RemoveDomain"] = "Удалить домен",
        ["IpCidrs"] = "IP / CIDR",
        ["AddIp"] = "Добавить IP/CIDR",
        ["RemoveIp"] = "Удалить IP/CIDR",
        ["IpValue"] = "192.168.1.1 / 10.0.0.0/8 / 2001:db8::/32",
        ["LanBypass"] = "LAN мимо VPN",
        ["RuleUpdateResult"] = "Результат обновления правил",
        ["RuleSetOnlyNoRestart"] = "Rule-set перезагружен без перезапуска; подключения не разорваны.",
        ["RestartRequired"] = "Требуется перезапуск sing-box; существующие соединения могут быть сброшены.",
        ["RestartedConnectionsReset"] = "Core перезапущен; существующие соединения сброшены.",
        ["NotConnected"] = "Не подключено: правила сохранены; применятся при подключении.",
        ["NoDisconnectForRuleSet"] = "Изменения rule-set не рвут VPN; структурные изменения требуют restart + connections reset.",
        ["ProfilesInclBanksDirect"] = "Профили, включая Банки напрямую.",
        ["BanksDirectHint"] = "Профиль Банки напрямую: добавьте .exe банковских клиентов; они идут мимо VPN.",
        ["SourceName"] = "Название источника",
        ["SourceUrl"] = "URL подписки / источника",
        ["SourceType"] = "Тип источника",
        ["SourceTypeAuto"] = "Авто",
        ["SourceTypePlainText"] = "PlainText",
        ["SourceTypeBase64"] = "Base64",
        ["SourceTypeJson"] = "JSON",
        ["SourceTypeWireGuard"] = "WireGuard",
        ["UpdateIntervalMinutes"] = "Интервал обновления, мин",
        ["LastChecks"] = "Последние проверки",
        ["LastFetchAt"] = "Последнее получение",
        ["LastSuccessAt"] = "Последний успех",
        ["Enabled"] = "Включено",
        ["AutoUpdate"] = "Автообновление",
        ["ManualSource"] = "Ручной источник",
        ["ManualSourceHint"] = "Добавьте ссылку, WireGuard-конфиг или share-link.",
        ["CustomSubscription"] = "Своя подписка",
        ["RemoveSource"] = "Удалить источник",
        ["RemoveSourceServers"] = "Также удалить серверы источника",
        ["RefreshSource"] = "Обновить источник",
        ["RefreshAllSources"] = "Обновить все",
        ["Language"] = "Язык",
        ["Theme"] = "Тема",
        ["ThemeSystem"] = "Системная",
        ["ThemeLight"] = "Светлая",
        ["ThemeDark"] = "Тёмная",
        ["ServiceStatus"] = "Статус сервиса",
        ["ServiceOnline"] = "Сервис доступен",
        ["ServiceOffline"] = "Сервис недоступен",
        ["ProtocolVersion"] = "Версия протокола",
        ["Capabilities"] = "Возможности",
        ["NoAdmin"] = "UI не требует прав администратора; нужен только elevated service.",
        ["CheckService"] = "Проверить сервис",
        ["ConnectBestSettings"] = "Connect Best",
        ["ConnectBestProtocol"] = "Протокол",
        ["ConnectBestCountry"] = "Страна",
        ["ConnectBestSource"] = "Источник",
        ["ConnectBestFavoritesOnly"] = "Только избранное",
        ["ConnectBestCheckServers"] = "Проверить серверы перед подключением",
        ["RunConnectBest"] = "Запустить Connect Best",
        ["SplitProfileSelection"] = "Профиль раздельного туннелирования",
        ["SplitProfileMaster"] = "Раздельное туннелирование",
        ["RenderOptions"] = "VPN: IPv6 / LAN / DNS / strict route",
        ["BlockIpv6"] = "Блокировать IPv6",
        ["IncludeIpv6Address"] = "Добавить IPv6-адрес TUN (только если IPv6 не заблокирован)",
        ["LanBypassSetting"] = "LAN мимо VPN",
        ["DnsLeakProtection"] = "Защита от DNS leaks",
        ["DnsStrict"] = "Строгий DNS",
        ["DnsRemote"] = "Удалённый DNS через VPN",
        ["RenderOptionsApply"] = "Применяется при следующем подключении / reconnect, если поддерживается сервисом.",
        ["RenderOptionsUnsupported"] = "Нет команды сервиса для runtime-изменения; используется конфигурация сервиса.",
        ["KillSwitchHook"] = "Kill switch hook",
        ["KillSwitchDisabledStage5"] = "Kill switch + automatic failover реализованы; kill switch активен только при явном включении.",
        ["KillSwitchDescription"] =
            "WFP kill switch блокирует весь исходящий трафик, кроме loopback, VPN-туннеля и адресов VPN-сервера. " +
            "При сбое аварийно удаляются только фильтры VpnClient. Отключение kill switch явно удаляет только фильтры VpnClient.",
        ["RuntimeFailover"] = "Автоматический failover при потере туннеля",
        ["RuntimeFailoverHint"] =
            "Сервис периодически проверяет туннель через локальный прокси. После нескольких ошибок он " +
            "переподключается к текущему серверу или переходит к следующему из порядка Connect Best. " +
            "Настройка сохраняется сервисом и действует после перезапуска.",
        ["AppTagline"] = "Приватность и контроль соединения",
        ["DashboardSubtitle"] = "Состояние подключения, трафик и мониторинг туннеля",
        ["DownloadSpeed"] = "Скорость загрузки",
        ["UploadSpeed"] = "Скорость отдачи",
        ["RuntimeHealthTitle"] = "Мониторинг туннеля",
        ["HealthOk"] = "Туннель работает стабильно",
        ["HealthFailing"] = "Обнаружены сбои туннеля — выполняется восстановление",
        ["HealthDisabled"] = "Автоматический мониторинг выключен",
        ["HealthUnavailable"] = "Сервис недоступен или не поддерживает мониторинг",
        ["HealthUnknown"] = "Ожидание первой проверки туннеля",
        ["HealthFailures"] = "Ошибок подряд",
        ["HealthLastCheck"] = "Последняя проверка",
        ["HealthNever"] = "ещё не выполнялась",
        ["LogsSanitizedExport"] = "Экспорт логов с санитизацией секретов",
        ["ExportLogs"] = "Экспортировать sanitized logs",
        ["ExportLogsFilter"] = "Лог (*.log;*.txt)|*.log;*.txt",
        ["CopySanitized"] = "Копировать sanitized",
        ["ClearView"] = "Очистить вид",
        ["ResetOptional"] = "Сбросить локальные настройки UI",
        ["Reset"] = "Сброс",
        ["LogSearch"] = "Поиск в логах",
        ["StateDisconnected"] = "Отключено",
        ["StateChecking"] = "Проверка",
        ["StateConnecting"] = "Подключение",
        ["StateConnected"] = "Подключено",
        ["StateReconnecting"] = "Переподключение",
        ["StateDisconnecting"] = "Отключение",
        ["StateFailed"] = "Ошибка",
        ["NoService"] = "Сервис недоступен. Проверьте VpnClient.Service.",
        ["OperationCanceled"] = "Операция отменена.",
        ["OperationFailed"] = "Операция не выполнена.",
        ["DisconnectPending"] = "Отключение занимает больше времени, чем ожидалось. Состояние обновится автоматически.",
        ["ErrorAdminRequired"] = "Сервису нужны права администратора (AdminRequired); запускать UI не обязательно с admin.",
        ["ErrorCoreMissing"] = "Не найдено ядро sing-box (CoreMissing).",
        ["ErrorWintunMissing"] = "Не найден Wintun (WintunMissing).",
        ["ErrorConflict"] = "Конфликт VPN / маршрутов / прокси (Conflict).",
        ["ErrorServerNotFound"] = "Сервер не найден (ServerNotFound).",
        ["ErrorServerCheckFailed"] = "Проверка сервера не пройдена (ServerCheckFailed).",
        ["ErrorInvalidConfig"] = "Некорректная конфигурация (InvalidConfig).",
        ["ErrorCoreStartFailed"] = "Не удалось запустить ядро (CoreStartFailed).",
        ["ErrorVerificationFailed"] = "Проверка подключения не пройдена (VerificationFailed).",
        ["ErrorUnauthorized"] = "Нет доступа к сервису (Unauthorized); не требуйте UI admin.",
        ["ErrorUnsupported"] = "Операция не поддерживается (Unsupported).",
        ["ErrorRouteOrDnsFailed"] = "Ошибка маршрутов или DNS (RouteOrDnsFailed).",
        ["ErrorInvalidRequest"] = "Некорректный запрос (InvalidRequest).",
        ["ErrorInternal"] = "Внутренняя ошибка сервиса (Internal); см. sanitized logs.",
        ["ErrorCanceled"] = "Отменено.",
        ["CrashReconnect"] = "Ошибка UI; восстановите состояние из сервиса. Попробуйте Reconnect или Refresh.",
        ["TrayStatus"] = "Статус",
        ["TrayMode"] = "Режим",
        ["TrayServer"] = "Сервер",
        ["TrayProfile"] = "Профиль",
        ["TrayConnect"] = "Подключить",
        ["TrayDisconnect"] = "Отключить",
        ["TrayConnectBest"] = "Connect Best",
        ["TrayOpen"] = "Открыть",
        ["TrayQuit"] = "Выход",
        ["NotificationConnected"] = "VPN подключён",
        ["NotificationDisconnected"] = "VPN отключён",
        ["NotificationFailed"] = "Ошибка VPN",
        ["NotificationReconnecting"] = "VPN переподключается",
    };

    private static readonly Dictionary<string, string> En = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AppTitle"] = "FrenchmansVpn",
        ["Dashboard"] = "Dashboard",
        ["Servers"] = "Servers",
        ["Programs"] = "Programs / Split Tunneling",
        ["Sources"] = "Sources",
        ["Settings"] = "Settings",
        ["Logs"] = "Logs",
        ["Connect"] = "Connect",
        ["Disconnect"] = "Disconnect",
        ["ConnectBest"] = "Connect Best",
        ["Reconnect"] = "Reconnect",
        ["Cancel"] = "Cancel",
        ["Refresh"] = "Refresh",
        ["SettingsDescription"] = "Configure UI, VPN, protection, split tunneling, and Connect Best. Changes are stored locally; no secrets are entered here.",
        ["Appearance"] = "Appearance",
        ["Window"] = "Window & startup",
        ["VpnSettings"] = "VPN",
        ["LanguageHint"] = "Russian / English / French / German; switch without restarting.",
        ["ThemeHint"] = "System / Light / Dark.",
        ["WindowHint"] = "Close to tray, per-user autostart with minimized launch, notifications; UI needs no administrator rights.",
        ["ConnectionModeHint"] = "TUN or system proxy; reconnect may be required.",
        ["SplitProfileHint"] = "Profiles, apps, helpers, domains/IP, LAN — in Programs.",
        ["ReconnectAfterRenderOptions"] = "For active VPN, structural changes may require Reconnect / restart; existing connections may reset.",
        ["ConnectBestHint"] = "Filters + CheckServers + failover order; ranking comes from service.",
        ["ResetHint"] = "Reset local UI settings only; VPN profiles/services/server secrets are not removed.",
        ["Apply"] = "Apply",
        ["CloseToTray"] = "Close to tray",
        ["Autostart"] = "Start when signing in to Windows",
        ["Notifications"] = "Notifications",
        ["RestoreWindow"] = "Open",
        ["Quit"] = "Quit",
        ["Status"] = "Status",
        ["CurrentServer"] = "Current server",
        ["Country"] = "Country",
        ["Ping"] = "Ping",
        ["Jitter"] = "Jitter",
        ["Speed"] = "Speed",
        ["Download"] = "Downloaded",
        ["Upload"] = "Uploaded",
        ["SessionTraffic"] = "Session traffic",
        ["SessionDuration"] = "Session duration",
        ["ServerPicker"] = "Server picker",
        ["Profile"] = "Profile",
        ["Mode"] = "Mode",
        ["Tunnel"] = "TUN",
        ["SystemProxy"] = "System proxy",
        ["OnlySelectedThroughVpn"] = "Only selected through VPN",
        ["AllThroughVpnExceptSelected"] = "All through VPN except selected",
        ["KillSwitchDisabled"] = "Kill switch — Stage 6",
        ["PrivacyWarningTitle"] = "Privacy warning",
        ["PrivacyWarning"] =
            "Public servers can see and modify unencrypted traffic. " +
            "Do not enter passwords, payment details, documents, or other sensitive data. " +
            "Check TLS/certificates; VPN does not make a public server trustworthy. " +
            "Keep secrets out of logs, notes, notifications, and shared folders.",
        ["Search"] = "Search",
        ["SearchApps"] = "Search apps",
        ["Protocol"] = "Protocol",
        ["AllProtocols"] = "All protocols",
        ["Source"] = "Source",
        ["AllSources"] = "All sources",
        ["FavoritesOnly"] = "Favorites only",
        ["Favorites"] = "Favorites",
        ["Checks"] = "Checks",
        ["CheckServer"] = "Check",
        ["CheckAllServers"] = "Check all",
        ["Working"] = "Working",
        ["ChecksThisSession"] = "Checks in this session",
        ["Checking"] = "Checking",
        ["LastChecked"] = "Last checked",
        ["LastSuccess"] = "Last success",
        ["LastError"] = "Last error",
        ["RiskBadges"] = "Risk",
        ["RiskNoChecks"] = "No checks",
        ["RiskCheckFailed"] = "Check failed",
        ["RiskSlow"] = "Slow",
        ["RiskUnstable"] = "Unstable",
        ["RiskPublicServer"] = "Public",
        ["RiskUnknownSource"] = "Unknown source",
        ["RiskNoTls"] = "No TLS",
        ["AddManual"] = "Add manual",
        ["AddManualServer"] = "Add server / WireGuard",
        ["ManualServerHint"] = "Paste vless://, vmess://, trojan://, ss://, or a full WireGuard config ([Interface]/[Peer]).",
        ["CustomSource"] = "Custom source",
        ["AddSource"] = "Add source",
        ["ImportClipboard"] = "Import clipboard",
        ["ImportQrClipboard"] = "QR from clipboard",
        ["ImportQrFile"] = "QR from file",
        ["ImportQrFileFilter"] = "Images (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp",
        ["QrNotFound"] = "No QR code found.",
        ["QrImported"] = "QR code read.",
        ["WireGuard"] = "WireGuard",
        ["Remove"] = "Remove",
        ["RemoveSelected"] = "Remove selected",
        ["Disable"] = "Disable",
        ["Enable"] = "Enable",
        ["Unsupported"] = "Not supported by service",
        ["UnsupportedDisable"] = "Per-server enable/disable is not supported by service IPC.",
        ["UnsupportedSourceType"] = "Source type accepted when adding; service returns published fields.",
        ["RatingNotExposed"] = "History/rating shown if exposed; current IPC returns latest checks.",
        ["NoData"] = "No data",
        ["SplitTunneling"] = "Split Tunneling",
        ["SplitMaster"] = "Split tunneling enabled",
        ["RunningApps"] = "Running",
        ["InstalledApps"] = "Installed",
        ["PackagedApps"] = "Packaged / UWP",
        ["AllApps"] = "All",
        ["DisplayName"] = "Name",
        ["ProcessName"] = "Process name",
        ["ProcessPath"] = "Path to .exe",
        ["ProcessPathRegex"] = "Path regex",
        ["MatchType"] = "Match type",
        ["Value"] = "Value",
        ["Publisher"] = "Publisher",
        ["PackageId"] = "Package ID",
        ["PackageFamilyName"] = "Package Family",
        ["PackageFullName"] = "Package Full Name",
        ["AppUserModelId"] = "AppUserModelId",
        ["InstallLocation"] = "Install location",
        ["ExePath"] = "Path",
        ["ManualAdd"] = "Add .exe",
        ["ManualAddHint"] = "Choose .exe files or drag & drop .exe files onto this section.",
        ["DropExe"] = "Drop .exe here",
        ["AddRule"] = "Add rule",
        ["RemoveRule"] = "Remove rule",
        ["EditRule"] = "Edit",
        ["Save"] = "Save",
        ["SaveProfile"] = "Save profile",
        ["CreateProfile"] = "Create profile",
        ["CloneProfile"] = "Clone profile",
        ["DeleteProfile"] = "Delete profile",
        ["ProfileName"] = "Profile name",
        ["SelectedProfileName"] = "Current profile",
        ["ProfileRules"] = "Profile rules",
        ["Apps"] = "Apps",
        ["Helpers"] = "Helpers",
        ["HelperType"] = "Type",
        ["HelperValue"] = "Process / path / regex",
        ["AddHelper"] = "Add helper",
        ["RemoveHelper"] = "Remove helper",
        ["IncludeKnownHelpers"] = "Include known helpers",
        ["Domains"] = "Domains",
        ["DomainType"] = "Domain type",
        ["Domain"] = "Domain",
        ["DomainSuffix"] = "Domain suffix",
        ["DomainKeyword"] = "Domain keyword",
        ["DomainRegex"] = "Domain regex",
        ["DomainValue"] = "example.com / suffix / keyword / regex",
        ["AddDomain"] = "Add domain",
        ["RemoveDomain"] = "Remove domain",
        ["IpCidrs"] = "IP / CIDR",
        ["AddIp"] = "Add IP/CIDR",
        ["RemoveIp"] = "Remove IP/CIDR",
        ["IpValue"] = "192.168.1.1 / 10.0.0.0/8 / 2001:db8::/32",
        ["LanBypass"] = "LAN bypass",
        ["RuleUpdateResult"] = "Rule update result",
        ["RuleSetOnlyNoRestart"] = "Rule-set reloaded without restart; connections preserved.",
        ["RestartRequired"] = "Restart required; existing connections may reset.",
        ["RestartedConnectionsReset"] = "Core restarted; existing connections reset.",
        ["NotConnected"] = "Not connected: rules saved; applied on next connection.",
        ["NoDisconnectForRuleSet"] = "Rule-set content changes don't disconnect; structural changes restart with connections reset.",
        ["ProfilesInclBanksDirect"] = "Profiles include Banks direct.",
        ["BanksDirectHint"] = "Banks direct profile: add bank client .exe files; they go around VPN.",
        ["SourceName"] = "Source name",
        ["SourceUrl"] = "Subscription / source URL",
        ["SourceType"] = "Source type",
        ["SourceTypeAuto"] = "Auto",
        ["SourceTypePlainText"] = "PlainText",
        ["SourceTypeBase64"] = "Base64",
        ["SourceTypeJson"] = "JSON",
        ["SourceTypeWireGuard"] = "WireGuard",
        ["UpdateIntervalMinutes"] = "Update interval, minutes",
        ["LastChecks"] = "Last checks",
        ["LastFetchAt"] = "Last fetch",
        ["LastSuccessAt"] = "Last success",
        ["Enabled"] = "Enabled",
        ["AutoUpdate"] = "Auto-update",
        ["ManualSource"] = "Manual source",
        ["ManualSourceHint"] = "Add a server link, WireGuard config, or share-link.",
        ["CustomSubscription"] = "Custom subscription",
        ["RemoveSource"] = "Remove source",
        ["RemoveSourceServers"] = "Also remove source servers",
        ["RefreshSource"] = "Refresh source",
        ["RefreshAllSources"] = "Refresh all",
        ["Language"] = "Language",
        ["Theme"] = "Theme",
        ["ThemeSystem"] = "System",
        ["ThemeLight"] = "Light",
        ["ThemeDark"] = "Dark",
        ["ServiceStatus"] = "Service status",
        ["ServiceOnline"] = "Service available",
        ["ServiceOffline"] = "Service unavailable",
        ["ProtocolVersion"] = "Protocol version",
        ["Capabilities"] = "Capabilities",
        ["NoAdmin"] = "UI needs no administrator rights; only the service needs privileges.",
        ["CheckService"] = "Check service",
        ["ConnectBestSettings"] = "Connect Best",
        ["ConnectBestProtocol"] = "Protocol",
        ["ConnectBestCountry"] = "Country",
        ["ConnectBestSource"] = "Source",
        ["ConnectBestFavoritesOnly"] = "Favorites only",
        ["ConnectBestCheckServers"] = "Check servers before connecting",
        ["RunConnectBest"] = "Run Connect Best",
        ["SplitProfileSelection"] = "Split tunneling profile",
        ["SplitProfileMaster"] = "Split tunneling",
        ["RenderOptions"] = "VPN: IPv6 / LAN / DNS / strict route",
        ["BlockIpv6"] = "Block IPv6",
        ["IncludeIpv6Address"] = "Add TUN IPv6 address (only when IPv6 is not blocked)",
        ["LanBypassSetting"] = "LAN bypass",
        ["DnsLeakProtection"] = "DNS leak protection",
        ["DnsStrict"] = "Strict DNS",
        ["DnsRemote"] = "Remote DNS through VPN",
        ["RenderOptionsApply"] = "Applies on next connect / reconnect if supported; check service.",
        ["RenderOptionsUnsupported"] = "No runtime service command; service configuration is used.",
        ["KillSwitchHook"] = "Kill switch hook",
        ["KillSwitchDisabledStage5"] = "Kill switch + automatic failover are implemented; kill switch applies only when enabled.",
        ["KillSwitchDescription"] =
            "WFP kill switch blocks all outbound traffic except loopback, VPN tunnel and VPN-server addresses. " +
            "Only VpnClient-owned filters are removed on failure or disable; no global firewall reset.",
        ["RuntimeFailover"] = "Automatic runtime tunnel failover",
        ["RuntimeFailoverHint"] =
            "The service periodically probes the tunnel through its loopback proxy. After several failures it " +
            "reconnects to the current server or moves to the next server in the Connect Best order. " +
            "The setting is persisted by the service and survives restarts.",
        ["AppTagline"] = "Privacy and connection control",
        ["DashboardSubtitle"] = "Connection state, traffic and tunnel monitoring",
        ["DownloadSpeed"] = "Download speed",
        ["UploadSpeed"] = "Upload speed",
        ["RuntimeHealthTitle"] = "Tunnel monitoring",
        ["HealthOk"] = "Tunnel is healthy",
        ["HealthFailing"] = "Tunnel probe failures detected — recovering",
        ["HealthDisabled"] = "Automatic monitoring is off",
        ["HealthUnavailable"] = "Service is unavailable or monitoring is unsupported",
        ["HealthUnknown"] = "Waiting for the first tunnel probe",
        ["HealthFailures"] = "Consecutive failures",
        ["HealthLastCheck"] = "Last probe",
        ["HealthNever"] = "not yet",
        ["LogsSanitizedExport"] = "Export logs with secret sanitization",
        ["ExportLogs"] = "Export sanitized logs",
        ["ExportLogsFilter"] = "Log (*.log;*.txt)|*.log;*.txt",
        ["CopySanitized"] = "Copy sanitized",
        ["ClearView"] = "Clear view",
        ["ResetOptional"] = "Reset local UI settings",
        ["Reset"] = "Reset",
        ["LogSearch"] = "Search logs",
        ["StateDisconnected"] = "Disconnected",
        ["StateChecking"] = "Checking",
        ["StateConnecting"] = "Connecting",
        ["StateConnected"] = "Connected",
        ["StateReconnecting"] = "Reconnecting",
        ["StateDisconnecting"] = "Disconnecting",
        ["StateFailed"] = "Failed",
        ["NoService"] = "Service unavailable. Check VpnClient.Service.",
        ["OperationCanceled"] = "Operation canceled.",
        ["OperationFailed"] = "Operation failed.",
        ["DisconnectPending"] = "Disconnect is taking longer than expected. Status will refresh automatically.",
        ["ErrorAdminRequired"] = "Service needs administrator privileges (AdminRequired); UI doesn't.",
        ["ErrorCoreMissing"] = "sing-box core missing (CoreMissing).",
        ["ErrorWintunMissing"] = "Wintun missing (WintunMissing).",
        ["ErrorConflict"] = "VPN / route / proxy conflict (Conflict).",
        ["ErrorServerNotFound"] = "Server not found (ServerNotFound).",
        ["ErrorServerCheckFailed"] = "Server check failed (ServerCheckFailed).",
        ["ErrorInvalidConfig"] = "Invalid configuration (InvalidConfig).",
        ["ErrorCoreStartFailed"] = "Core start failed (CoreStartFailed).",
        ["ErrorVerificationFailed"] = "Verification failed (VerificationFailed).",
        ["ErrorUnauthorized"] = "Service access denied (Unauthorized); don't require UI admin.",
        ["ErrorUnsupported"] = "Unsupported (Unsupported).",
        ["ErrorRouteOrDnsFailed"] = "Route or DNS failed (RouteOrDnsFailed).",
        ["ErrorInvalidRequest"] = "Invalid request (InvalidRequest).",
        ["ErrorInternal"] = "Service internal error; check sanitized logs.",
        ["ErrorCanceled"] = "Canceled.",
        ["CrashReconnect"] = "UI error; restore from service. Try Reconnect or Refresh.",
        ["TrayStatus"] = "Status",
        ["TrayMode"] = "Mode",
        ["TrayServer"] = "Server",
        ["TrayProfile"] = "Profile",
        ["TrayConnect"] = "Connect",
        ["TrayDisconnect"] = "Disconnect",
        ["TrayConnectBest"] = "Connect Best",
        ["TrayOpen"] = "Open",
        ["TrayQuit"] = "Quit",
        ["NotificationConnected"] = "VPN connected",
        ["NotificationDisconnected"] = "VPN disconnected",
        ["NotificationFailed"] = "VPN error",
        ["NotificationReconnecting"] = "VPN reconnecting",
    };

    private LocalizationService()
    {
    }

    public string Language { get; private set; } = Russian;

    public bool IsEnglish => string.Equals(Language, English, StringComparison.OrdinalIgnoreCase);

    public string this[string key] => Get(key);

    public event EventHandler? LanguageChanged;

    public static bool IsSupported(string? language)
    {
        return string.Equals(language, Russian, StringComparison.OrdinalIgnoreCase)
            || string.Equals(language, English, StringComparison.OrdinalIgnoreCase)
            || string.Equals(language, French, StringComparison.OrdinalIgnoreCase)
            || string.Equals(language, German, StringComparison.OrdinalIgnoreCase);
    }

    public static string NormalizeLanguage(string? language)
    {
        if (string.Equals(language, English, StringComparison.OrdinalIgnoreCase))
        {
            return English;
        }

        if (string.Equals(language, French, StringComparison.OrdinalIgnoreCase))
        {
            return French;
        }

        if (string.Equals(language, German, StringComparison.OrdinalIgnoreCase))
        {
            return German;
        }

        return Russian;
    }

    public string T(string key) => Get(key);

    public string T(string key, params object[] args)
    {
        var format = Get(key);
        try
        {
            return string.Format(CultureInfo.CurrentCulture, format, args);
        }
        catch (FormatException)
        {
            return format;
        }
    }

    public string Get(string key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return string.Empty;
        }

        var table = GetDictionary(Language);
        if (table.TryGetValue(key, out var value))
        {
            return value;
        }

        if (En.TryGetValue(key, out var english))
        {
            return english;
        }

        return Ru.TryGetValue(key, out var russian) ? russian : key;
    }

    public void SetLanguage(string? language)
    {
        var normalized = NormalizeLanguage(language);
        if (string.Equals(Language, normalized, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        Language = normalized;
        OnPropertyChanged(nameof(Language));
        OnPropertyChanged("Item[]");
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    private static Dictionary<string, string> GetDictionary(string language)
    {
        if (string.Equals(language, English, StringComparison.OrdinalIgnoreCase))
        {
            return En;
        }

        if (string.Equals(language, French, StringComparison.OrdinalIgnoreCase))
        {
            return Fr;
        }

        if (string.Equals(language, German, StringComparison.OrdinalIgnoreCase))
        {
            return De;
        }

        return Ru;
    }
}
