#Requires -Version 5.1
<#
.SYNOPSIS
    Network experiment safety guard with automatic rollback when internet connectivity is lost.

.DESCRIPTION
    Captures the current machine network configuration before a risky experiment, arms a detached
    watchdog, and restores the captured baseline automatically when the internet stays unavailable
    for the configured failure window. A startup scheduled task retries the restore after a reboot.

    The guard intentionally does NOT run netsh reset, does not flush routes globally, does not reset
    the WFP catalog and does not delete firewall rules it does not own. It restores only values that
    were present in the snapshot.

    Guard directory default: %ProgramData%\VpnClient\network-guard
      active\snapshot.json      captured baseline
      active\state.json         armed/committed/rollback state and watchdog heartbeat
      active\watchdog.log       probe and rollback history
      active\Network-SafetyGuard.ps1  active copy used by the watchdog and startup task
      active\ROLLBACK.cmd       manual emergency rollback
      active\COMMIT.cmd         manual commit
      history\...               timestamped snapshots and reports

.PARAMETER Mode
    Begin             capture baseline and arm the watchdog
    Status            show guard state and current connectivity probe
    Commit            keep the experiment, verify internet, stop the watchdog
    Rollback          restore the snapshot now
    RollbackIfArmed   used by the startup scheduled task
    Diagnose          check cmdlets, elevation, probes and guard state without changing anything
    Watch             internal watchdog loop

.EXAMPLE
    .\Network-SafetyGuard.ps1 -Mode Diagnose

.EXAMPLE
    .\Network-SafetyGuard.ps1 -Mode Begin -Reason "VPN adapter experiment" -FailureSeconds 60

.EXAMPLE
    .\Network-SafetyGuard.ps1 -Mode Commit

.EXAMPLE
    .\Network-SafetyGuard.ps1 -Mode Rollback
#>
[CmdletBinding()]
param(
    [ValidateSet('Begin', 'Status', 'Commit', 'Rollback', 'RollbackIfArmed', 'Diagnose', 'Watch')]
    [string]$Mode = 'Status',

    [string]$GuardDirectory = (Join-Path $env:ProgramData 'VpnClient\network-guard'),

    [string]$Reason = '',

    [ValidateRange(0, 3600)]
    [int]$GraceSeconds = 20,

    [ValidateRange(5, 3600)]
    [int]$FailureSeconds = 60,

    [ValidateRange(1, 300)]
    [int]$ProbeIntervalSeconds = 5,

    [ValidateRange(0, 1440)]
    [int]$MaxGuardMinutes = 60,

    [ValidateRange(0, 600)]
    [int]$RecoveryVerifySeconds = 30,

    [string[]]$ProbeUrls = @(
        'https://www.gstatic.com/generate_204',
        'http://www.msftconnecttest.com/connecttest.txt'
    ),

    [switch]$AllowOffline,
    [switch]$SkipScheduledTask,
    [switch]$NoRestoreUserProxy,
    [switch]$RemoveNewDefaultRoutes,
    [switch]$Automatic
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

try {
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor
        [Net.SecurityProtocolType]::Tls12
}

catch {
    # Older runtime without TLS 1.2 support; probe failure will be reported instead of crashing.
}

try {
    # Force periodic re-resolution instead of trusting a long-lived keep-alive connection.
    [Net.ServicePointManager]::DnsRefreshTimeout = 30000
}
catch {
    # Property may be unavailable in a restricted host; probes still have short timeouts.
}

$script:GuardTaskName = 'VpnClient-NetworkSafetyGuard'
$script:GuardScriptName = 'Network-SafetyGuard.ps1'
$script:RestoreMutexName = 'Global\VpnClient.NetworkSafetyGuard.Restore'
$script:RestoreResults = New-Object System.Collections.Generic.List[object]

$script:PowerShellExe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
if (-not (Test-Path -LiteralPath $script:PowerShellExe)) {
    $script:PowerShellExe = 'powershell.exe'
}

function Get-ActiveDirectory {
    return (Join-Path $GuardDirectory 'active')
}

function Get-StatePath {
    return (Join-Path (Get-ActiveDirectory) 'state.json')
}

function Get-SnapshotPath {
    return (Join-Path (Get-ActiveDirectory) 'snapshot.json')
}

function Add-GuardLog {
    param(
        [Parameter(Mandatory = $true)][string]$Message,
        [ValidateSet('INFO', 'WARN', 'ERROR')][string]$Level = 'INFO'
    )

    $line = '{0} [{1}] {2}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Level, $Message
    $active = Get-ActiveDirectory
    $target = Join-Path $active 'watchdog.log'
    if (-not (Test-Path -LiteralPath $active)) {
        try {
            New-Item -ItemType Directory -Force -Path $GuardDirectory | Out-Null
        }
        catch {
            return
        }

        $target = Join-Path $GuardDirectory 'guard.log'
    }

    try {
        if (Test-Path -LiteralPath $target) {
            $length = (Get-Item -LiteralPath $target).Length
            if ($length -gt 1MB) {
                Move-Item -LiteralPath $target -Destination ($target + '.old') -Force
            }
        }

        Add-Content -LiteralPath $target -Value $line -Encoding UTF8
    }
    catch {
        # Logging must never break the safety path.
    }
}

function Add-RestoreResult {
    param(
        [Parameter(Mandatory = $true)][string]$Step,
        [Parameter(Mandatory = $true)][string]$Status,
        [string]$Detail = ''
    )

    [void]$script:RestoreResults.Add([pscustomobject]@{
        Step = $Step
        Status = $Status
        Detail = $Detail
    })
}

function Write-JsonFileAtomic {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][object]$Object
    )

    $json = $Object | ConvertTo-Json -Depth 15
    $temporary = $Path + '.tmp'
    $encoding = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText($temporary, $json, $encoding)
    if (Test-Path -LiteralPath $Path) {
        Remove-Item -LiteralPath $Path -Force
    }

    Move-Item -LiteralPath $temporary -Destination $Path -Force
}

function Read-JsonFile {
    param([Parameter(Mandatory = $true)][string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        return $null
    }

    $raw = [System.IO.File]::ReadAllText($Path, [System.Text.Encoding]::UTF8)
    if ([string]::IsNullOrWhiteSpace($raw)) {
        return $null
    }

    return ($raw | ConvertFrom-Json)
}

function Get-GuardState {
    try {
        return (Read-JsonFile -Path (Get-StatePath))
    }
    catch {
        return $null
    }
}

function Set-GuardStateProperty {
    param(
        [Parameter(Mandatory = $true)][string]$Name,
        [object]$Value
    )

    $state = Get-GuardState
    if ($null -eq $state) {
        return
    }

    if ($null -ne $state.PSObject.Properties[$Name]) {
        $state.$Name = $Value
    }
    else {
        $state | Add-Member -NotePropertyName $Name -NotePropertyValue $Value
    }

    Write-JsonFileAtomic -Path (Get-StatePath) -Object $state
}

function Test-Elevated {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Assert-Elevated {
    param([Parameter(Mandatory = $true)][string]$Action)

    if (-not (Test-Elevated)) {
        throw "Administrator privileges are required to $Action."
    }
}

function Assert-RequiredCommands {
    $required = @(
        'Get-NetAdapter',
        'Enable-NetAdapter',
        'Get-NetAdapterBinding',
        'Enable-NetAdapterBinding',
        'Get-NetIPInterface',
        'Set-NetIPInterface',
        'Get-NetRoute',
        'New-NetRoute',
        'Set-NetRoute',
        'Get-DnsClientServerAddress',
        'Get-NetFirewallProfile',
        'Set-NetFirewallProfile',
        'Get-CimInstance',
        'Register-ScheduledTask',
        'Unregister-ScheduledTask'
    )

    $missing = New-Object System.Collections.Generic.List[string]
    foreach ($name in $required) {
        if ($null -eq (Get-Command -Name $name -ErrorAction SilentlyContinue)) {
            [void]$missing.Add($name)
        }
    }

    if ($missing.Count -gt 0) {
        throw ('Required Windows networking cmdlets are unavailable: ' + ($missing -join ', ') + '.')
    }
}

function Get-RegistryValueSnapshot {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string]$Name
    )

    $key = Get-Item -LiteralPath $Path -ErrorAction SilentlyContinue
    if ($null -eq $key) {
        return [pscustomobject]@{ Exists = $false; Kind = $null; IsBinary = $false; Value = $null }
    }

    try {
        $kind = $key.GetValueKind($Name)
    }
    catch {
        return [pscustomobject]@{ Exists = $false; Kind = $null; IsBinary = $false; Value = $null }
    }

    $value = $key.GetValue($Name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
    $isBinary = $value -is [byte[]]
    if ($isBinary) {
        $value = [Convert]::ToBase64String([byte[]]$value)
    }

    return [pscustomobject]@{
        Exists = $true
        Kind = [string]$kind
        IsBinary = [bool]$isBinary
        Value = $value
    }
}

function Restore-RegistryValueSnapshot {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string]$Name,
        [Parameter(Mandatory = $true)][object]$Snapshot
    )

    if ([bool]$Snapshot.Exists) {
        if (-not (Test-Path -LiteralPath $Path)) {
            New-Item -Path $Path -Force | Out-Null
            Set-ItemProperty -LiteralPath $Path -Name 'VpnClientGuardMarker' -Value 1 -Type DWord -Force
            Remove-ItemProperty -LiteralPath $Path -Name 'VpnClientGuardMarker' -ErrorAction SilentlyContinue
        }

        $value = $Snapshot.Value
        if ([bool]$Snapshot.IsBinary) {
            $value = [byte[]][Convert]::FromBase64String([string]$Snapshot.Value)
        }

        Set-ItemProperty -LiteralPath $Path -Name $Name -Value $value -Type ([string]$Snapshot.Kind) -Force
    }
    else {
        if (Test-Path -LiteralPath $Path) {
            Remove-ItemProperty -LiteralPath $Path -Name $Name -ErrorAction SilentlyContinue
        }
    }
}

function Test-StaticDns {
    param(
        [AllowEmptyString()][string]$InterfaceGuid,
        [Parameter(Mandatory = $true)][string]$AddressFamily
    )

    if ([string]::IsNullOrWhiteSpace($InterfaceGuid)) {
        return $false
    }

    $registryPath = if ($AddressFamily -eq 'IPv6') {
        'HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters\Interfaces\' + $InterfaceGuid
    }
    else {
        'HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\' + $InterfaceGuid
    }

    $value = Get-RegistryValueSnapshot -Path $registryPath -Name 'NameServer'
    if (-not [bool]$value.Exists) {
        return $false
    }

    return (-not [string]::IsNullOrWhiteSpace([string]$value.Value))
}

function Test-TcpEndpoint {
    param(
        [Parameter(Mandatory = $true)][string]$Address,
        [Parameter(Mandatory = $true)][int]$Port,
        [int]$TimeoutMilliseconds = 3000
    )

    $client = New-Object System.Net.Sockets.TcpClient
    try {
        $task = $client.ConnectAsync($Address, $Port)
        if (-not $task.Wait($TimeoutMilliseconds)) {
            return $false
        }

        return $client.Connected
    }
    catch {
        return $false
    }
    finally {
        $client.Dispose()
    }
}

function Test-HttpEndpoint {
    param(
        [Parameter(Mandatory = $true)][string]$Url,
        [int]$TimeoutSeconds = 4
    )

    $request = $null
    $response = $null
    $reader = $null
    try {
        $request = [System.Net.HttpWebRequest]::Create($Url)
        $request.Method = 'GET'
        $request.Timeout = $TimeoutSeconds * 1000
        $request.ReadWriteTimeout = $TimeoutSeconds * 1000
        $request.KeepAlive = $false
        $request.AllowAutoRedirect = $false
        $request.UserAgent = 'VpnClient-NetworkGuard/1.0'
        try {
            $request.CachePolicy = New-Object System.Net.Cache.RequestCachePolicy([System.Net.Cache.RequestCacheLevel]::NoCacheNoStore)
        }
        catch {
            # Cache policy is an optimization; probe correctness does not depend on it.
        }

        # BeginGetResponse + explicit wait gives a hard timeout even when DNS resolution for the
        # probe host hangs. HttpWebRequest.Timeout alone does not cover every DNS path on 5.1.
        $async = $request.BeginGetResponse($null, $null)
        $timedOut = $false
        try {
            if (-not $async.AsyncWaitHandle.WaitOne($TimeoutSeconds * 1000)) {
                $timedOut = $true
                $request.Abort()
                return $false
            }
        }
        finally {
            $async.AsyncWaitHandle.Close()
        }

        if ($timedOut) {
            return $false
        }

        $response = $request.EndGetResponse($async)
        $status = [int]$response.StatusCode

        # A captive portal often answers redirects and fake HTTP 200 pages. Require the
        # expected contract for well-known probe endpoints instead of trusting any 200.
        if ($Url -match 'generate_204') {
            return ($status -eq 204)
        }

        if ($Url -match 'connecttest\.txt') {
            if ($status -ne 200) {
                return $false
            }

            $reader = New-Object System.IO.StreamReader($response.GetResponseStream())
            $content = $reader.ReadToEnd()
            return ($content -match 'Microsoft Connect Test')
        }

        return ($status -ge 200 -and $status -lt 300)
    }
    catch {
        return $false
    }
    finally {
        if ($null -ne $reader) {
            $reader.Dispose()
        }

        if ($null -ne $response) {
            $response.Dispose()
        }
    }
}

function Test-SystemProxyConfigured {
    try {
        $key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
        $proxyEnable = Get-ItemProperty -LiteralPath $key -Name 'ProxyEnable' -ErrorAction SilentlyContinue
        if ($null -ne $proxyEnable -and [int]$proxyEnable.ProxyEnable -eq 1) {
            $proxyServer = Get-ItemProperty -LiteralPath $key -Name 'ProxyServer' -ErrorAction SilentlyContinue
            if ($null -ne $proxyServer -and -not [string]::IsNullOrWhiteSpace([string]$proxyServer.ProxyServer)) {
                return $true
            }
        }

        $autoConfig = Get-ItemProperty -LiteralPath $key -Name 'AutoConfigURL' -ErrorAction SilentlyContinue
        if ($null -ne $autoConfig -and -not [string]::IsNullOrWhiteSpace([string]$autoConfig.AutoConfigURL)) {
            return $true
        }
    }
    catch {
        # If proxy detection fails, keep the strict DNS requirement; an unhealthy network is safer
        # than silently treating a half-broken stack as healthy.
    }

    return $false
}

function Test-DnsResolution {
    param(
        [Parameter(Mandatory = $true)][string]$Name,
        [int]$TimeoutMilliseconds = 3000
    )

    try {
        $task = [System.Net.Dns]::GetHostAddressesAsync($Name)
        if (-not $task.Wait($TimeoutMilliseconds)) {
            return $false
        }

        return (@($task.Result).Count -gt 0)
    }
    catch {
        return $false
    }
}

function Invoke-ConnectivityProbe {
    param([string[]]$Urls)

    $effectiveUrls = @($Urls)
    if ($effectiveUrls.Count -eq 0) {
        $effectiveUrls = @(
            'https://www.gstatic.com/generate_204',
            'http://www.msftconnecttest.com/connecttest.txt'
        )
    }

    $http = New-Object System.Collections.Generic.List[object]
    foreach ($url in $effectiveUrls) {
        $ok = Test-HttpEndpoint -Url $url
        [void]$http.Add([pscustomobject]@{ Url = $url; Ok = [bool]$ok })
    }

    $tcp = New-Object System.Collections.Generic.List[object]
    foreach ($endpoint in @(
            [pscustomobject]@{ Address = '1.1.1.1'; Port = 443 },
            [pscustomobject]@{ Address = '8.8.8.8'; Port = 53 }
        )) {
        $ok = Test-TcpEndpoint -Address $endpoint.Address -Port $endpoint.Port
        [void]$tcp.Add([pscustomobject]@{ Address = $endpoint.Address; Port = $endpoint.Port; Ok = [bool]$ok })
    }

    $dnsOk = Test-DnsResolution -Name 'www.msftconnecttest.com'
    $proxyConfigured = Test-SystemProxyConfigured
    $httpOk = (@($http | Where-Object { $_.Ok }).Count -gt 0)
    $tcpOk = (@($tcp | Where-Object { $_.Ok }).Count -gt 0)

    # With an explicit system proxy, proxied HTTP can work while direct DNS is intentionally
    # blocked. Without a proxy, a working DNS stack is required: TCP keep-alive alone can hide
    # a completely broken name resolution path and would delay automatic rollback.
    if ($proxyConfigured) {
        $healthy = $httpOk -or ($tcpOk -and $dnsOk)
    }
    else {
        $healthy = $dnsOk -and ($httpOk -or $tcpOk)
    }

    return [pscustomobject]@{
        Timestamp = (Get-Date).ToString('o')
        Healthy = [bool]$healthy
        HttpOk = [bool]$httpOk
        TcpOk = [bool]$tcpOk
        DnsOk = [bool]$dnsOk
        ProxyConfigured = [bool]$proxyConfigured
        Http = $http.ToArray()
        Tcp = $tcp.ToArray()
        DnsHost = 'www.msftconnecttest.com'
    }
}

function New-NetworkSnapshot {
    $adapters = New-Object System.Collections.Generic.List[object]
    $dnsEntries = New-Object System.Collections.Generic.List[object]
    $metrics = New-Object System.Collections.Generic.List[object]

    foreach ($adapter in @(Get-NetAdapter -ErrorAction Stop)) {
        $guid = [string]$adapter.InterfaceGuid
        if (-not [string]::IsNullOrWhiteSpace($guid) -and -not $guid.StartsWith('{')) {
            $guid = '{' + $guid + '}'
        }

        $ipv6Binding = $null
        try {
            $binding = Get-NetAdapterBinding -Name $adapter.Name -ComponentID 'ms_tcpip6' -ErrorAction Stop |
                Select-Object -First 1
            if ($null -ne $binding) {
                $ipv6Binding = [string]$binding.Enabled
            }
        }
        catch {
            $ipv6Binding = $null
        }

        [void]$adapters.Add([pscustomobject]@{
            Name = [string]$adapter.Name
            InterfaceIndex = [int]$adapter.InterfaceIndex
            InterfaceGuid = $guid
            InterfaceDescription = [string]$adapter.InterfaceDescription
            MacAddress = [string]$adapter.MacAddress
            Status = [string]$adapter.Status
            AdminStatus = [string]$adapter.AdminStatus
            Ipv6BindingEnabled = $ipv6Binding
        })

        foreach ($addressFamily in @('IPv4', 'IPv6')) {
            $servers = @()
            try {
                $dns = Get-DnsClientServerAddress -InterfaceIndex $adapter.InterfaceIndex -AddressFamily $addressFamily -ErrorAction Stop |
                    Select-Object -First 1
                if ($null -ne $dns) {
                    $servers = @($dns.ServerAddresses)
                }
            }
            catch {
                $servers = @()
            }

            [void]$dnsEntries.Add([pscustomobject]@{
                InterfaceIndex = [int]$adapter.InterfaceIndex
                InterfaceAlias = [string]$adapter.Name
                AddressFamily = $addressFamily
                StaticDns = [bool](Test-StaticDns -InterfaceGuid $guid -AddressFamily $addressFamily)
                Servers = @($servers)
            })

            try {
                $ipInterface = Get-NetIPInterface -InterfaceIndex $adapter.InterfaceIndex -AddressFamily $addressFamily -ErrorAction Stop |
                    Select-Object -First 1
                if ($null -ne $ipInterface) {
                    [void]$metrics.Add([pscustomobject]@{
                        InterfaceIndex = [int]$adapter.InterfaceIndex
                        InterfaceAlias = [string]$adapter.Name
                        AddressFamily = $addressFamily
                        AutomaticMetric = [string]$ipInterface.AutomaticMetric
                        InterfaceMetric = [int]$ipInterface.InterfaceMetric
                    })
                }
            }
            catch {
                # Interface may be down or not support the address family; nothing to restore.
            }
        }
    }

    $defaultRoutes = New-Object System.Collections.Generic.List[object]
    foreach ($prefix in @('0.0.0.0/0', '::/0')) {
        try {
            foreach ($route in @(Get-NetRoute -DestinationPrefix $prefix -ErrorAction Stop)) {
                $nextHop = [string]$route.NextHop
                if ([string]::IsNullOrWhiteSpace($nextHop)) {
                    continue
                }

                [void]$defaultRoutes.Add([pscustomobject]@{
                    DestinationPrefix = [string]$route.DestinationPrefix
                    AddressFamily = [string]$route.AddressFamily
                    InterfaceIndex = [int]$route.InterfaceIndex
                    InterfaceAlias = [string]$route.InterfaceAlias
                    NextHop = $nextHop
                    RouteMetric = [int]$route.RouteMetric
                    Protocol = [string]$route.Protocol
                    Store = [string]$route.Store
                })
            }
        }
        catch {
            # No route for this address family.
        }
    }

    $firewallProfiles = New-Object System.Collections.Generic.List[object]
    try {
        foreach ($profile in @(Get-NetFirewallProfile -ErrorAction Stop)) {
            [void]$firewallProfiles.Add([pscustomobject]@{
                Name = [string]$profile.Name
                Enabled = [string]$profile.Enabled
            })
        }
    }
    catch {
        # Firewall state is optional for the restore; network settings remain captured.
    }

    $winHttpKey = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Internet Settings\Connections'
    $userProxyKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
    $userProxy = New-Object System.Collections.Generic.List[object]
    foreach ($name in @('ProxyEnable', 'ProxyServer', 'ProxyOverride', 'AutoConfigURL')) {
        $value = Get-RegistryValueSnapshot -Path $userProxyKey -Name $name
        [void]$userProxy.Add([pscustomobject]@{
            Name = $name
            Exists = [bool]$value.Exists
            Kind = $value.Kind
            IsBinary = [bool]$value.IsBinary
            Value = $value.Value
        })
    }

    $hostsPath = Join-Path $env:SystemRoot 'System32\drivers\etc\hosts'
    $hostsHash = $null
    if (Test-Path -LiteralPath $hostsPath) {
        $hostsHash = (Get-FileHash -LiteralPath $hostsPath -Algorithm SHA256).Hash
    }

    return [pscustomobject]@{
        Version = 1
        CapturedAt = (Get-Date).ToString('o')
        ComputerName = [string]$env:COMPUTERNAME
        User = [string][System.Security.Principal.WindowsIdentity]::GetCurrent().Name
        Adapters = $adapters.ToArray()
        Dns = $dnsEntries.ToArray()
        Metrics = $metrics.ToArray()
        DefaultRoutes = $defaultRoutes.ToArray()
        FirewallProfiles = $firewallProfiles.ToArray()
        WinHttpSettings = (Get-RegistryValueSnapshot -Path $winHttpKey -Name 'WinHttpSettings')
        UserProxy = $userProxy.ToArray()
        HostsPath = $hostsPath
        HostsHash = $hostsHash
        HostsBackup = 'hosts.backup'
    }
}

function Wait-ForAdapterUp {
    param(
        [Parameter(Mandatory = $true)][string]$Name,
        [int]$TimeoutSeconds = 10
    )

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        try {
            $adapter = Get-NetAdapter -Name $Name -ErrorAction Stop | Select-Object -First 1
            if ($null -ne $adapter -and [string]$adapter.Status -eq 'Up') {
                return $true
            }
        }
        catch {
            return $false
        }

        Start-Sleep -Milliseconds 500
    }

    return $false
}

function Restore-AdapterState {
    param([Parameter(Mandatory = $true)][object]$Snapshot)

    foreach ($entry in @($Snapshot.Adapters)) {
        $adapter = $null
        try {
            $adapter = Get-NetAdapter -InterfaceIndex ([int]$entry.InterfaceIndex) -ErrorAction Stop | Select-Object -First 1
        }
        catch {
            Add-RestoreResult -Step ('adapter ' + [string]$entry.Name) -Status 'skipped' -Detail 'Adapter no longer exists.'
            continue
        }

        if ($null -eq $adapter) {
            Add-RestoreResult -Step ('adapter ' + [string]$entry.Name) -Status 'skipped' -Detail 'Adapter no longer exists.'
            continue
        }

        if ([string]$entry.AdminStatus -eq 'Up' -and [string]$adapter.AdminStatus -ne 'Up') {
            try {
                Enable-NetAdapter -InputObject $adapter -Confirm:$false -ErrorAction Stop
                $up = Wait-ForAdapterUp -Name ([string]$adapter.Name) -TimeoutSeconds 10
                Add-RestoreResult -Step ('adapter ' + [string]$adapter.Name) -Status $(if ($up) { 'restored' } else { 'warning' }) -Detail 'Adapter was enabled.'
            }
            catch {
                Add-RestoreResult -Step ('adapter ' + [string]$adapter.Name) -Status 'failed' -Detail $_.Exception.Message
            }
        }

        if ($null -ne $entry.Ipv6BindingEnabled -and [string]$entry.Ipv6BindingEnabled -eq 'True') {
            try {
                $binding = Get-NetAdapterBinding -Name ([string]$entry.Name) -ComponentID 'ms_tcpip6' -ErrorAction Stop |
                    Select-Object -First 1
                if ($null -ne $binding -and -not [bool]$binding.Enabled) {
                    Enable-NetAdapterBinding -InputObject $binding -ErrorAction Stop
                    Add-RestoreResult -Step ('ipv6 binding ' + [string]$adapter.Name) -Status 'restored' -Detail 'IPv6 binding was re-enabled.'
                }
            }
            catch {
                Add-RestoreResult -Step ('ipv6 binding ' + [string]$adapter.Name) -Status 'failed' -Detail $_.Exception.Message
            }
        }
    }
}

function Restore-InterfaceMetrics {
    param([Parameter(Mandatory = $true)][object]$Snapshot)

    foreach ($entry in @($Snapshot.Metrics)) {
        try {
            $adapter = Get-NetAdapter -InterfaceIndex ([int]$entry.InterfaceIndex) -ErrorAction SilentlyContinue |
                Select-Object -First 1
            if ($null -eq $adapter) {
                continue
            }

            if ([string]$entry.AutomaticMetric -eq 'Enabled') {
                Set-NetIPInterface -InterfaceIndex ([int]$entry.InterfaceIndex) -AddressFamily ([string]$entry.AddressFamily) -AutomaticMetric Enabled -ErrorAction Stop
            }
            else {
                Set-NetIPInterface -InterfaceIndex ([int]$entry.InterfaceIndex) -AddressFamily ([string]$entry.AddressFamily) -AutomaticMetric Disabled -InterfaceMetric ([int]$entry.InterfaceMetric) -ErrorAction Stop
            }

            Add-RestoreResult -Step ('metric ' + [string]$entry.InterfaceAlias + ' ' + [string]$entry.AddressFamily) -Status 'restored' -Detail ([string]$entry.AutomaticMetric + ' / ' + [string]$entry.InterfaceMetric)
        }
        catch {
            Add-RestoreResult -Step ('metric ' + [string]$entry.InterfaceAlias + ' ' + [string]$entry.AddressFamily) -Status 'failed' -Detail $_.Exception.Message
        }
    }
}

function Get-RouteKey {
    param([Parameter(Mandatory = $true)][object]$Route)

    return ('{0}|{1}|{2}' -f [string]$Route.DestinationPrefix, [int]$Route.InterfaceIndex, [string]$Route.NextHop)
}

function Restore-DefaultRoutes {
    param(
        [Parameter(Mandatory = $true)][object]$Snapshot,
        [switch]$DropNewRoutes
    )

    foreach ($prefix in @('0.0.0.0/0', '::/0')) {
        $baseline = @($Snapshot.DefaultRoutes | Where-Object { [string]$_.DestinationPrefix -eq $prefix })
        if ($baseline.Count -eq 0) {
            continue
        }

        $current = @()
        try {
            $current = @(Get-NetRoute -DestinationPrefix $prefix -ErrorAction Stop)
        }
        catch {
            $current = @()
        }

        if ($DropNewRoutes) {
            $baselineKeys = @($baseline | ForEach-Object { Get-RouteKey -Route $_ })
            foreach ($route in $current) {
                $key = Get-RouteKey -Route $route
                if ($baselineKeys -notcontains $key) {
                    try {
                        Remove-NetRoute -InputObject $route -Confirm:$false -ErrorAction Stop
                        Add-RestoreResult -Step ('route remove ' + $prefix) -Status 'restored' -Detail ('Removed non-baseline default route via ' + [string]$route.InterfaceAlias + '.')
                    }
                    catch {
                        Add-RestoreResult -Step ('route remove ' + $prefix) -Status 'failed' -Detail $_.Exception.Message
                    }
                }
            }

            try {
                $current = @(Get-NetRoute -DestinationPrefix $prefix -ErrorAction Stop)
            }
            catch {
                $current = @()
            }
        }

        foreach ($expected in $baseline) {
            $key = Get-RouteKey -Route $expected
            $match = $current | Where-Object { (Get-RouteKey -Route $_) -eq $key } | Select-Object -First 1
            if ($null -ne $match) {
                if ([int]$match.RouteMetric -ne [int]$expected.RouteMetric) {
                    try {
                        Set-NetRoute -InputObject $match -RouteMetric ([int]$expected.RouteMetric) -Confirm:$false -ErrorAction Stop
                        Add-RestoreResult -Step ('route metric ' + $prefix) -Status 'restored' -Detail ('Metric ' + [string]$expected.RouteMetric + ' via ' + [string]$expected.InterfaceAlias + '.')
                    }
                    catch {
                        Add-RestoreResult -Step ('route metric ' + $prefix) -Status 'failed' -Detail $_.Exception.Message
                    }
                }

                continue
            }

            if (@($current).Count -gt 0) {
                Add-RestoreResult -Step ('route ' + $prefix) -Status 'warning' -Detail ('Baseline route via ' + [string]$expected.InterfaceAlias + ' is missing but another default route exists. Use -RemoveNewDefaultRoutes to replace new default routes.')
                continue
            }

            try {
                New-NetRoute -DestinationPrefix ([string]$expected.DestinationPrefix) -InterfaceIndex ([int]$expected.InterfaceIndex) -NextHop ([string]$expected.NextHop) -RouteMetric ([int]$expected.RouteMetric) -PolicyStore ActiveStore -ErrorAction Stop | Out-Null
                Add-RestoreResult -Step ('route ' + $prefix) -Status 'restored' -Detail ('Added via ' + [string]$expected.InterfaceAlias + ' next hop ' + [string]$expected.NextHop + '.')
                $current = @(Get-NetRoute -DestinationPrefix $prefix -ErrorAction SilentlyContinue)
            }
            catch {
                Add-RestoreResult -Step ('route ' + $prefix) -Status 'failed' -Detail $_.Exception.Message
            }
        }
    }
}

function Set-DnsServersPerFamily {
    param(
        [Parameter(Mandatory = $true)][string]$InterfaceAlias,
        [Parameter(Mandatory = $true)][ValidateSet('IPv4', 'IPv6')][string]$AddressFamily,
        [bool]$StaticDns,
        [string[]]$Servers
    )

    $protocol = if ($AddressFamily -eq 'IPv6') { 'ipv6' } else { 'ipv4' }
    $nameArgument = 'name=' + $InterfaceAlias
    $serverList = @($Servers | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })

    if (-not $StaticDns -or $serverList.Count -eq 0) {
        & netsh.exe interface $protocol set dnsservers $nameArgument source=dhcp | Out-Null
        if ($LASTEXITCODE -ne 0) {
            throw ('netsh ' + $protocol + ' DNS reset failed with exit code ' + [string]$LASTEXITCODE + '.')
        }

        return
    }

    # Clear the previous list first, then install the captured static list. Set-DnsClientServerAddress
    # has no AddressFamily parameter on Windows PowerShell 5.1, so netsh is used for exact per-family restore.
    & netsh.exe interface $protocol set dnsservers $nameArgument source=dhcp | Out-Null
    & netsh.exe interface $protocol set dnsservers $nameArgument source=static ('address=' + [string]$serverList[0]) register=primary validate=no | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw ('netsh ' + $protocol + ' primary DNS restore failed with exit code ' + [string]$LASTEXITCODE + '.')
    }

    $failed = New-Object System.Collections.Generic.List[string]
    for ($index = 1; $index -lt $serverList.Count; $index++) {
        & netsh.exe interface $protocol add dnsservers $nameArgument ('address=' + [string]$serverList[$index]) ('index=' + [string]($index + 1)) validate=no | Out-Null
        if ($LASTEXITCODE -ne 0) {
            [void]$failed.Add([string]$serverList[$index])
        }
    }

    if ($failed.Count -gt 0) {
        throw ('netsh could not restore additional DNS servers: ' + ($failed -join ', ') + '.')
    }
}

function Restore-DnsSettings {
    param([Parameter(Mandatory = $true)][object]$Snapshot)

    foreach ($entry in @($Snapshot.Dns)) {
        try {
            $adapter = Get-NetAdapter -InterfaceIndex ([int]$entry.InterfaceIndex) -ErrorAction SilentlyContinue |
                Select-Object -First 1
            if ($null -eq $adapter) {
                continue
            }

            $servers = @($entry.Servers)
            Set-DnsServersPerFamily -InterfaceAlias ([string]$adapter.Name) -AddressFamily ([string]$entry.AddressFamily) -StaticDns ([bool]$entry.StaticDns) -Servers $servers
            if ([bool]$entry.StaticDns -and $servers.Count -gt 0) {
                Add-RestoreResult -Step ('dns ' + [string]$adapter.Name + ' ' + [string]$entry.AddressFamily) -Status 'restored' -Detail ('Static: ' + ($servers -join ', '))
            }
            else {
                Add-RestoreResult -Step ('dns ' + [string]$adapter.Name + ' ' + [string]$entry.AddressFamily) -Status 'restored' -Detail 'Reset to DHCP-provided DNS.'
            }
        }
        catch {
            Add-RestoreResult -Step ('dns ' + [string]$entry.InterfaceAlias + ' ' + [string]$entry.AddressFamily) -Status 'failed' -Detail $_.Exception.Message
        }
    }

    try {
        & ipconfig.exe /flushdns | Out-Null
        Add-RestoreResult -Step 'dns cache' -Status 'restored' -Detail 'ipconfig /flushdns executed.'
    }
    catch {
        Add-RestoreResult -Step 'dns cache' -Status 'failed' -Detail $_.Exception.Message
    }
}

function Invoke-InternetSettingsRefresh {
    try {
        if (-not ('VpnClientGuard.WinInet' -as [type])) {
            Add-Type -Namespace VpnClientGuard -Name WinInet -MemberDefinition @'
[DllImport("wininet.dll", SetLastError = true)]
public static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);
'@
        }

        [void][VpnClientGuard.WinInet]::InternetSetOption([IntPtr]::Zero, 39, [IntPtr]::Zero, 0)
        [void][VpnClientGuard.WinInet]::InternetSetOption([IntPtr]::Zero, 37, [IntPtr]::Zero, 0)
        Add-RestoreResult -Step 'proxy cache' -Status 'restored' -Detail 'Internet settings change was broadcast.'
    }
    catch {
        Add-RestoreResult -Step 'proxy cache' -Status 'warning' -Detail $_.Exception.Message
    }
}

function Restore-ProxySettings {
    param(
        [Parameter(Mandatory = $true)][object]$Snapshot,
        [switch]$SkipUserProxy
    )

    try {
        Restore-RegistryValueSnapshot -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Internet Settings\Connections' -Name 'WinHttpSettings' -Snapshot $Snapshot.WinHttpSettings
        Add-RestoreResult -Step 'winhttp proxy' -Status 'restored' -Detail 'WinHTTP settings restored.'
    }
    catch {
        Add-RestoreResult -Step 'winhttp proxy' -Status 'failed' -Detail $_.Exception.Message
    }

    if (-not $SkipUserProxy) {
        $key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
        foreach ($entry in @($Snapshot.UserProxy)) {
            try {
                Restore-RegistryValueSnapshot -Path $key -Name ([string]$entry.Name) -Snapshot $entry
                Add-RestoreResult -Step ('user proxy ' + [string]$entry.Name) -Status 'restored' -Detail ''
            }
            catch {
                Add-RestoreResult -Step ('user proxy ' + [string]$entry.Name) -Status 'failed' -Detail $_.Exception.Message
            }
        }
    }
    else {
        Add-RestoreResult -Step 'user proxy' -Status 'skipped' -Detail 'User proxy restore disabled for this invocation.'
    }

    Invoke-InternetSettingsRefresh
}

function Restore-HostsFile {
    param([Parameter(Mandatory = $true)][object]$Snapshot)

    $backup = Join-Path (Get-ActiveDirectory) ([string]$Snapshot.HostsBackup)
    $hostsPath = [string]$Snapshot.HostsPath
    if (-not (Test-Path -LiteralPath $backup)) {
        Add-RestoreResult -Step 'hosts file' -Status 'skipped' -Detail 'Hosts backup is missing.'
        return
    }

    try {
        $currentHash = $null
        if (Test-Path -LiteralPath $hostsPath) {
            $currentHash = (Get-FileHash -LiteralPath $hostsPath -Algorithm SHA256).Hash
        }

        if ([string]$currentHash -ne [string]$Snapshot.HostsHash) {
            Copy-Item -LiteralPath $backup -Destination $hostsPath -Force -ErrorAction Stop
            Add-RestoreResult -Step 'hosts file' -Status 'restored' -Detail 'Hosts file content was restored.'
        }
        else {
            Add-RestoreResult -Step 'hosts file' -Status 'unchanged' -Detail 'Hosts file hash matches the snapshot.'
        }
    }
    catch {
        Add-RestoreResult -Step 'hosts file' -Status 'failed' -Detail $_.Exception.Message
    }
}

function Restore-FirewallProfiles {
    param([Parameter(Mandatory = $true)][object]$Snapshot)

    foreach ($entry in @($Snapshot.FirewallProfiles)) {
        try {
            Set-NetFirewallProfile -Name ([string]$entry.Name) -Enabled ([string]$entry.Enabled) -ErrorAction Stop
            Add-RestoreResult -Step ('firewall ' + [string]$entry.Name) -Status 'restored' -Detail ([string]$entry.Enabled)
        }
        catch {
            Add-RestoreResult -Step ('firewall ' + [string]$entry.Name) -Status 'failed' -Detail $_.Exception.Message
        }
    }
}

function Stop-GuardWatchdog {
    $targets = @{}

    $state = Get-GuardState
    if ($null -ne $state) {
        $pidProperty = $state.PSObject.Properties['WatchdogPid']
        if ($null -ne $pidProperty -and $null -ne $pidProperty.Value) {
            $targets[[int]$pidProperty.Value] = 'state'
        }
    }

    try {
        $active = Get-ActiveDirectory
        $processes = @(Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" -ErrorAction Stop)
        foreach ($process in $processes) {
            $commandLine = [string]$process.CommandLine
            if ($commandLine.Contains($script:GuardScriptName) -and $commandLine.Contains('-Mode Watch') -and $commandLine.Contains($active)) {
                $targets[[int]$process.ProcessId] = 'commandline'
            }
        }
    }
    catch {
        Add-GuardLog -Level 'WARN' -Message ('Could not enumerate watchdog processes: ' + $_.Exception.Message)
    }

    foreach ($processId in @($targets.Keys)) {
        if ([int]$processId -eq $PID) {
            continue
        }

        try {
            $process = Get-Process -Id ([int]$processId) -ErrorAction Stop
            if ($process.ProcessName -eq 'powershell') {
                Stop-Process -Id ([int]$processId) -Force -ErrorAction Stop
                Add-GuardLog -Message ('Stopped network guard watchdog PID ' + [string]$processId + '.')
            }
        }
        catch {
            # Process already exited or cannot be inspected; nothing else to do.
        }
    }
}

function Register-GuardScheduledTask {
    if ($SkipScheduledTask) {
        Add-GuardLog -Level 'WARN' -Message 'Startup scheduled task was skipped by request.'
        return $false
    }

    $activeScript = Join-Path (Get-ActiveDirectory) $script:GuardScriptName
    $arguments = '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{0}" -Mode RollbackIfArmed -GuardDirectory "{1}" -NoRestoreUserProxy' -f $activeScript, $GuardDirectory

    try {
        $action = New-ScheduledTaskAction -Execute $script:PowerShellExe -Argument $arguments
        $trigger = New-ScheduledTaskTrigger -AtStartup
        try {
            $trigger.Delay = 'PT30S'
        }
        catch {
            # Older Task Scheduler module; boot trigger without delay is still safe.
        }

        $principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
        $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Minutes 30)

        Register-ScheduledTask -TaskName $script:GuardTaskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Description 'Restores the VpnClient network safety guard snapshot after an unexpected reboot.' -Force | Out-Null
        Add-GuardLog -Message 'Startup rollback scheduled task registered.'
        return $true
    }
    catch {
        Add-GuardLog -Level 'WARN' -Message ('Could not register the startup rollback task: ' + $_.Exception.Message)
        return $false
    }
}

function Unregister-GuardScheduledTask {
    try {
        $task = Get-ScheduledTask -TaskName $script:GuardTaskName -ErrorAction SilentlyContinue
        if ($null -ne $task) {
            Unregister-ScheduledTask -TaskName $script:GuardTaskName -Confirm:$false -ErrorAction Stop
            Add-GuardLog -Message 'Startup rollback scheduled task removed.'
        }
    }
    catch {
        Add-GuardLog -Level 'WARN' -Message ('Could not remove the startup rollback task: ' + $_.Exception.Message)
    }
}

function Start-GuardWatchdog {
    $activeScript = Join-Path (Get-ActiveDirectory) $script:GuardScriptName
    $arguments = '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{0}" -Mode Watch -GuardDirectory "{1}"' -f $activeScript, $GuardDirectory
    $process = Start-Process -FilePath $script:PowerShellExe -ArgumentList $arguments -WindowStyle Hidden -PassThru
    return $process.Id
}

function Start-GuardRollbackProcess {
    $activeScript = Join-Path (Get-ActiveDirectory) $script:GuardScriptName
    if (-not (Test-Path -LiteralPath $activeScript)) {
        $activeScript = $PSCommandPath
    }

    $arguments = '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{0}" -Mode Rollback -GuardDirectory "{1}" -Automatic' -f $activeScript, $GuardDirectory
    Start-Process -FilePath $script:PowerShellExe -ArgumentList $arguments -WindowStyle Hidden | Out-Null
}

function Move-ActiveDirectoryToHistory {
    param([Parameter(Mandatory = $true)][string]$Outcome)

    $active = Get-ActiveDirectory
    if (-not (Test-Path -LiteralPath $active)) {
        return $null
    }

    $historyRoot = Join-Path $GuardDirectory 'history'
    New-Item -ItemType Directory -Force -Path $historyRoot | Out-Null
    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    $destination = Join-Path $historyRoot ('{0}-{1}' -f $stamp, $Outcome)
    $suffix = 1
    while (Test-Path -LiteralPath $destination) {
        $destination = Join-Path $historyRoot ('{0}-{1}-{2}' -f $stamp, $Outcome, $suffix)
        $suffix++
    }

    try {
        Move-Item -LiteralPath $active -Destination $destination -Force -ErrorAction Stop
    }
    catch {
        Add-GuardLog -Level 'WARN' -Message ('Could not move the active guard directory to history: ' + $_.Exception.Message)
        try {
            New-Item -ItemType Directory -Force -Path $destination | Out-Null
            Get-ChildItem -LiteralPath $active -File -ErrorAction SilentlyContinue | Move-Item -Destination $destination -Force -ErrorAction SilentlyContinue
            Remove-Item -LiteralPath $active -Recurse -Force -ErrorAction SilentlyContinue
        }
        catch {
            return $null
        }
    }

    return $destination
}

function Write-RestoreCommandFiles {
    $active = Get-ActiveDirectory
    $rollback = @'
@echo off
setlocal
"{0}" -NoProfile -ExecutionPolicy Bypass -File "%~dp0Network-SafetyGuard.ps1" -Mode Rollback -GuardDirectory "{1}"
set GUARD_EXIT=%ERRORLEVEL%
echo.
echo Network safety guard rollback exit code: %GUARD_EXIT%
pause
exit /b %GUARD_EXIT%
'@ -f $script:PowerShellExe, $GuardDirectory

    $commit = @'
@echo off
setlocal
"{0}" -NoProfile -ExecutionPolicy Bypass -File "%~dp0Network-SafetyGuard.ps1" -Mode Commit -GuardDirectory "{1}"
set GUARD_EXIT=%ERRORLEVEL%
echo.
echo Network safety guard commit exit code: %GUARD_EXIT%
pause
exit /b %GUARD_EXIT%
'@ -f $script:PowerShellExe, $GuardDirectory

    Set-Content -LiteralPath (Join-Path $active 'ROLLBACK.cmd') -Value $rollback -Encoding ASCII
    Set-Content -LiteralPath (Join-Path $active 'COMMIT.cmd') -Value $commit -Encoding ASCII
}

function Write-RollbackReport {
    param(
        [Parameter(Mandatory = $true)][object]$Snapshot,
        [Parameter(Mandatory = $true)][object]$Probe,
        [Parameter(Mandatory = $true)][bool]$Healthy,
        [string]$Trigger = ''
    )

    $lines = New-Object System.Collections.Generic.List[string]
    [void]$lines.Add('VpnClient network safety guard rollback report')
    [void]$lines.Add('================================================')
    [void]$lines.Add('Generated: ' + (Get-Date).ToString('o'))
    [void]$lines.Add('Snapshot captured: ' + [string]$Snapshot.CapturedAt)
    [void]$lines.Add('Trigger: ' + $Trigger)
    [void]$lines.Add('Internet healthy after restore: ' + [string]$Healthy)
    [void]$lines.Add('')
    [void]$lines.Add('Restore steps:')
    foreach ($result in $script:RestoreResults) {
        [void]$lines.Add(('  [{0}] {1}: {2}' -f $result.Status, $result.Step, $result.Detail))
    }

    [void]$lines.Add('')
    [void]$lines.Add('Final connectivity probe:')
    [void]$lines.Add(($Probe | ConvertTo-Json -Depth 6))

    $reportPath = Join-Path (Get-ActiveDirectory) 'rollback-report.txt'
    Set-Content -LiteralPath $reportPath -Value $lines -Encoding UTF8
    return $reportPath
}

function Invoke-GuardRollback {
    param(
        [switch]$NoUserProxy,
        [switch]$DropNewRoutes,
        [string]$Trigger = 'manual'
    )

    $mutex = $null
    $mutexHeld = $false
    try {
        try {
            $mutex = New-Object System.Threading.Mutex($false, $script:RestoreMutexName)
            try {
                $mutexHeld = $mutex.WaitOne(30000)
            }
            catch [System.Threading.AbandonedMutexException] {
                $mutexHeld = $true
            }
        }
        catch {
            $mutex = $null
            $mutexHeld = $true
        }

        if (-not $mutexHeld) {
            Write-Host 'Another network safety guard rollback is already running.'
            return $false
        }

        $snapshot = $null
        try {
            $snapshot = Read-JsonFile -Path (Get-SnapshotPath)
        }
        catch {
            Add-GuardLog -Level 'ERROR' -Message ('Snapshot is unreadable: ' + $_.Exception.Message)
        }

        if ($null -eq $snapshot) {
            Unregister-GuardScheduledTask
            Add-GuardLog -Level 'WARN' -Message 'Rollback requested without a snapshot; only the startup task was removed.'
            Write-Host 'No network snapshot is present. The startup rollback task, if any, was removed.'
            return $false
        }

        $state = Get-GuardState
        if ($null -ne $state) {
            Set-GuardStateProperty -Name 'Phase' -Value 'rollingback'
            Set-GuardStateProperty -Name 'RollbackStartedAt' -Value ((Get-Date).ToString('o'))
        }

        Add-GuardLog -Level 'WARN' -Message ('Network rollback started. Trigger=' + $Trigger)
        Stop-GuardWatchdog

        $script:RestoreResults.Clear()
        Add-RestoreResult -Step 'snapshot' -Status 'loaded' -Detail ('Captured at ' + [string]$snapshot.CapturedAt)

        Restore-AdapterState -Snapshot $snapshot
        Restore-InterfaceMetrics -Snapshot $snapshot
        Restore-DefaultRoutes -Snapshot $snapshot -DropNewRoutes:$DropNewRoutes
        Restore-DnsSettings -Snapshot $snapshot
        Restore-ProxySettings -Snapshot $snapshot -SkipUserProxy:$NoUserProxy
        Restore-HostsFile -Snapshot $snapshot
        Restore-FirewallProfiles -Snapshot $snapshot

        $probeUrls = @()
        if ($null -ne $state) {
            $probeUrls = @($state.ProbeUrls)
        }

        $probe = Invoke-ConnectivityProbe -Urls $probeUrls
        if (-not $probe.Healthy -and $RecoveryVerifySeconds -gt 0) {
            $deadline = (Get-Date).AddSeconds($RecoveryVerifySeconds)
            do {
                Start-Sleep -Seconds 3
                $probe = Invoke-ConnectivityProbe -Urls $probeUrls
            }
            while (-not $probe.Healthy -and (Get-Date) -lt $deadline)
        }

        $reportPath = Write-RollbackReport -Snapshot $snapshot -Probe $probe -Healthy ([bool]$probe.Healthy) -Trigger $Trigger
        Add-GuardLog -Level 'WARN' -Message ('Network rollback finished. Healthy=' + [string]$probe.Healthy + '. Report=' + $reportPath)

        Write-Host ''
        Write-Host 'Network safety guard rollback results:'
        foreach ($result in $script:RestoreResults) {
            Write-Host ('  [{0}] {1}: {2}' -f $result.Status, $result.Step, $result.Detail)
        }

        Write-Host ''
        Write-Host ('Internet healthy after rollback: ' + [string]$probe.Healthy)
        Write-Host ('Report: ' + $reportPath)

        if ($probe.Healthy) {
            Unregister-GuardScheduledTask
            $destination = Move-ActiveDirectoryToHistory -Outcome 'rolled-back'
            if ($null -ne $destination) {
                Write-Host ('Snapshot archived: ' + $destination)
            }
        }
        else {
            if ($null -ne $state) {
                Set-GuardStateProperty -Name 'Phase' -Value 'rollback-incomplete'
                Set-GuardStateProperty -Name 'LastProbe' -Value $probe
                Set-GuardStateProperty -Name 'LastProbeAt' -Value $probe.Timestamp
            }

            Write-Host 'Internet is still unhealthy. The snapshot is kept; the startup task will retry the restore after the next reboot.'
            Write-Host 'Manual recovery is available in ROLLBACK.cmd inside the guard directory.'
        }

        return [bool]$probe.Healthy
    }
    finally {
        if ($null -ne $mutex) {
            if ($mutexHeld) {
                try {
                    $mutex.ReleaseMutex()
                }
                catch {
                    # Mutex was abandoned or not owned; dispose below.
                }
            }

            $mutex.Dispose()
        }
    }
}

function Invoke-WatchMode {
    $state = Get-GuardState
    if ($null -eq $state) {
        return
    }

    if ([string]$state.Phase -ne 'armed') {
        return
    }

    $graceSeconds = [int]$state.GraceSeconds
    $failureSeconds = [int]$state.FailureSeconds
    $intervalSeconds = [int]$state.ProbeIntervalSeconds
    $maxGuardMinutes = [int]$state.MaxGuardMinutes
    $urls = @($state.ProbeUrls)
    if ($null -eq $urls -or $urls.Count -eq 0) {
        $urls = $ProbeUrls
    }

    if ($intervalSeconds -lt 1) {
        $intervalSeconds = 5
    }

    $armedAt = [datetimeoffset]::Parse([string]$state.CreatedAt)
    $deadline = $null
    if ($maxGuardMinutes -gt 0) {
        $deadline = $armedAt.AddMinutes($maxGuardMinutes)
    }

    Add-GuardLog -Message ('Watchdog started. Grace=' + [string]$graceSeconds + 's, failure=' + [string]$failureSeconds + 's, maxGuard=' + [string]$maxGuardMinutes + 'm.')

    $failureSince = $null
    $lastFailureLog = [datetimeoffset]::MinValue
    $wasHealthy = $null

    while ($true) {
        $state = Get-GuardState
        if ($null -eq $state -or [string]$state.Phase -ne 'armed') {
            Add-GuardLog -Message 'Watchdog stopped because the guard is no longer armed.'
            return
        }

        $now = [datetimeoffset]::Now
        if ($null -ne $deadline -and $now -ge $deadline) {
            Add-GuardLog -Level 'WARN' -Message 'Maximum guard duration reached without Commit; automatic rollback is starting.'
            Set-GuardStateProperty -Name 'Phase' -Value 'rollingback'
            Start-GuardRollbackProcess
            return
        }

        $probe = Invoke-ConnectivityProbe -Urls $urls
        try {
            Set-GuardStateProperty -Name 'LastProbeAt' -Value $probe.Timestamp
            Set-GuardStateProperty -Name 'LastProbe' -Value $probe
            if ($probe.Healthy) {
                Set-GuardStateProperty -Name 'LastHealthyAt' -Value $probe.Timestamp
            }
        }
        catch {
            Add-GuardLog -Level 'WARN' -Message ('Could not update guard state: ' + $_.Exception.Message)
        }

        $inGrace = (($now - $armedAt).TotalSeconds -lt $graceSeconds)
        if ($probe.Healthy) {
            if ($wasHealthy -eq $false) {
                Add-GuardLog -Message 'Internet is healthy again; failure timer was reset.'
            }

            $failureSince = $null
            $wasHealthy = $true
            Start-Sleep -Seconds $intervalSeconds
            continue
        }

        $wasHealthy = $false
        if ($inGrace) {
            Add-GuardLog -Message 'Connectivity probe failed during the initial grace period; rollback is not armed yet.'
            Start-Sleep -Seconds $intervalSeconds
            continue
        }

        if ($null -eq $failureSince) {
            $failureSince = $now
            $lastFailureLog = $now
            Add-GuardLog -Level 'WARN' -Message ('Internet is unhealthy; automatic rollback in ' + [string]$failureSeconds + ' seconds if it does not recover.')
        }

        $downSeconds = ($now - $failureSince).TotalSeconds
        if ($downSeconds -ge $failureSeconds) {
            Add-GuardLog -Level 'WARN' -Message ('Internet has been unhealthy for ' + [string][int]$downSeconds + ' seconds; starting automatic rollback.')
            Set-GuardStateProperty -Name 'Phase' -Value 'rollingback'
            Start-GuardRollbackProcess
            return
        }

        if (($now - $lastFailureLog).TotalSeconds -ge 20) {
            Add-GuardLog -Level 'WARN' -Message ('Internet still unhealthy (' + [string][int]$downSeconds + 's of ' + [string]$failureSeconds + 's). Http=' + [string]$probe.HttpOk + ' Tcp=' + [string]$probe.TcpOk + ' Dns=' + [string]$probe.DnsOk)
            $lastFailureLog = $now
        }

        Start-Sleep -Seconds $intervalSeconds
    }
}

function Show-GuardStatus {
    Write-Host 'VpnClient network safety guard'
    Write-Host '=============================='
    Write-Host ('Guard directory: ' + $GuardDirectory)
    Write-Host ('Elevated: ' + [string](Test-Elevated))

    $state = Get-GuardState
    if ($null -eq $state) {
        Write-Host 'State: no active guard.'
        $historyRoot = Join-Path $GuardDirectory 'history'
        if (Test-Path -LiteralPath $historyRoot) {
            $recent = @(Get-ChildItem -LiteralPath $historyRoot -Directory -ErrorAction SilentlyContinue | Sort-Object Name -Descending | Select-Object -First 5)
            if ($recent.Count -gt 0) {
                Write-Host 'Recent guard history:'
                foreach ($item in $recent) {
                    Write-Host ('  ' + $item.Name)
                }
            }
        }
    }
    else {
        Write-Host ('State: ' + [string]$state.Phase)
        Write-Host ('Guard ID: ' + [string]$state.GuardId)
        Write-Host ('Started: ' + [string]$state.CreatedAt)
        Write-Host ('Reason: ' + [string]$state.Reason)
        Write-Host ('Failure window: ' + [string]$state.FailureSeconds + ' s; max guard: ' + [string]$state.MaxGuardMinutes + ' min')
        Write-Host ('Last probe: ' + [string]$state.LastProbeAt)

        $watchdogAlive = $false
        $pidProperty = $state.PSObject.Properties['WatchdogPid']
        if ($null -ne $pidProperty -and $null -ne $pidProperty.Value) {
            $process = Get-Process -Id ([int]$pidProperty.Value) -ErrorAction SilentlyContinue
            $watchdogAlive = ($null -ne $process -and $process.ProcessName -eq 'powershell')
        }

        Write-Host ('Watchdog alive: ' + [string]$watchdogAlive)
    }

    try {
        $task = Get-ScheduledTask -TaskName $script:GuardTaskName -ErrorAction SilentlyContinue
        Write-Host ('Startup rollback task: ' + $(if ($null -ne $task) { 'registered' } else { 'not registered' }))
    }
    catch {
        Write-Host 'Startup rollback task: unknown'
    }

    $urls = @()
    if ($null -ne $state) {
        $urls = @($state.ProbeUrls)
    }

    Write-Host ''
    Write-Host 'Current connectivity probe:'
    $probe = Invoke-ConnectivityProbe -Urls $urls
    Write-Host ('  Healthy: ' + [string]$probe.Healthy)
    Write-Host ('  HTTP: ' + [string]$probe.HttpOk + '  direct TCP: ' + [string]$probe.TcpOk + '  DNS: ' + [string]$probe.DnsOk)
    foreach ($item in @($probe.Http)) {
        Write-Host ('    HTTP ' + [string]$item.Url + ' -> ' + [string]$item.Ok)
    }
    foreach ($item in @($probe.Tcp)) {
        Write-Host ('    TCP ' + [string]$item.Address + ':' + [string]$item.Port + ' -> ' + [string]$item.Ok)
    }
}

function Show-GuardDiagnose {
    Write-Host 'VpnClient network safety guard diagnostics'
    Write-Host '========================================='
    Write-Host ('PowerShell: ' + $PSVersionTable.PSVersion.ToString())
    Write-Host ('Computer: ' + $env:COMPUTERNAME)
    Write-Host ('User: ' + [System.Security.Principal.WindowsIdentity]::GetCurrent().Name)
    Write-Host ('Elevated: ' + [string](Test-Elevated))
    Write-Host ('Guard directory: ' + $GuardDirectory)

    $ok = $true
    $required = @(
        'Get-NetAdapter', 'Enable-NetAdapter', 'Get-NetAdapterBinding', 'Enable-NetAdapterBinding',
        'Get-NetIPInterface', 'Set-NetIPInterface', 'Get-NetRoute', 'New-NetRoute', 'Set-NetRoute',
        'Get-DnsClientServerAddress', 'Get-NetFirewallProfile',
        'Set-NetFirewallProfile', 'Get-CimInstance', 'Register-ScheduledTask', 'Unregister-ScheduledTask'
    )

    $missing = @()
    foreach ($name in $required) {
        if ($null -eq (Get-Command -Name $name -ErrorAction SilentlyContinue)) {
            $missing += $name
        }
    }

    if ($missing.Count -eq 0) {
        Write-Host 'Networking cmdlets: available'
    }
    else {
        $ok = $false
        Write-Host ('Networking cmdlets missing: ' + ($missing -join ', '))
    }

    $state = Get-GuardState
    if ($null -eq $state) {
        Write-Host 'Guard state: no active guard'
    }
    else {
        Write-Host ('Guard state: ' + [string]$state.Phase + ' (started ' + [string]$state.CreatedAt + ')')
    }

    try {
        $task = Get-ScheduledTask -TaskName $script:GuardTaskName -ErrorAction SilentlyContinue
        Write-Host ('Startup rollback task: ' + $(if ($null -ne $task) { 'registered' } else { 'not registered' }))
    }
    catch {
        Write-Host 'Startup rollback task: unknown'
    }

    Write-Host ''
    Write-Host 'Connectivity probe:'
    $probe = Invoke-ConnectivityProbe -Urls $ProbeUrls
    Write-Host ('  Healthy: ' + [string]$probe.Healthy + ' (HTTP=' + [string]$probe.HttpOk + ', TCP=' + [string]$probe.TcpOk + ', DNS=' + [string]$probe.DnsOk + ')')
    foreach ($item in @($probe.Http)) {
        Write-Host ('  HTTP ' + [string]$item.Url + ' -> ' + [string]$item.Ok)
    }
    foreach ($item in @($probe.Tcp)) {
        Write-Host ('  TCP ' + [string]$item.Address + ':' + [string]$item.Port + ' -> ' + [string]$item.Ok)
    }

    if (-not $probe.Healthy) {
        $ok = $false
    }

    Write-Host ''
    Write-Host ('Diagnose result: ' + $(if ($ok) { 'READY' } else { 'NOT READY' }))
    return $ok
}

function Invoke-BeginMode {
    Assert-Elevated -Action 'capture and arm the network safety guard'
    Assert-RequiredCommands

    $active = Get-ActiveDirectory
    if (Test-Path -LiteralPath (Join-Path $active 'state.json')) {
        throw 'An active network guard already exists. Run -Mode Status, then Commit or Rollback before arming a new one.'
    }

    if (Test-Path -LiteralPath $active) {
        $leftovers = @(Get-ChildItem -LiteralPath $active -Force -ErrorAction SilentlyContinue)
        if ($leftovers.Count -gt 0) {
            throw 'The guard directory contains an unfinished snapshot. Run -Mode Rollback first.'
        }

        Remove-Item -LiteralPath $active -Force -ErrorAction SilentlyContinue
    }

    $probe = Invoke-ConnectivityProbe -Urls $ProbeUrls
    if (-not $probe.Healthy -and -not $AllowOffline) {
        throw 'Internet connectivity is already unhealthy. Fix connectivity first or use -AllowOffline explicitly.'
    }

    New-Item -ItemType Directory -Force -Path $active | Out-Null
    try {
        Copy-Item -LiteralPath $PSCommandPath -Destination (Join-Path $active $script:GuardScriptName) -Force
        Write-RestoreCommandFiles

        $snapshot = New-NetworkSnapshot
        if (Test-Path -LiteralPath ([string]$snapshot.HostsPath)) {
            Copy-Item -LiteralPath ([string]$snapshot.HostsPath) -Destination (Join-Path $active ([string]$snapshot.HostsBackup)) -Force
        }

        Write-JsonFileAtomic -Path (Get-SnapshotPath) -Object $snapshot

        $guardId = [Guid]::NewGuid().ToString('N')
        $state = [pscustomobject]@{
            Version = 1
            GuardId = $guardId
            Phase = 'armed'
            CreatedAt = (Get-Date).ToString('o')
            CreatedBy = [string][System.Security.Principal.WindowsIdentity]::GetCurrent().Name
            Reason = $Reason
            GraceSeconds = $GraceSeconds
            FailureSeconds = $FailureSeconds
            ProbeIntervalSeconds = $ProbeIntervalSeconds
            MaxGuardMinutes = $MaxGuardMinutes
            ProbeUrls = @($ProbeUrls)
            WatchdogPid = $null
            LastProbeAt = $null
            LastHealthyAt = $null
            LastProbe = $probe
        }
        Write-JsonFileAtomic -Path (Get-StatePath) -Object $state
        $taskRegistered = Register-GuardScheduledTask

        $watchdogId = Start-GuardWatchdog
        $state.WatchdogPid = $watchdogId
        Write-JsonFileAtomic -Path (Get-StatePath) -Object $state

        Start-Sleep -Milliseconds 1000
        $watchdog = Get-Process -Id $watchdogId -ErrorAction SilentlyContinue
        if ($null -eq $watchdog) {
            throw ('The network guard watchdog exited during startup. See ' + (Join-Path $active 'watchdog.log') + '.')
        }

        Add-GuardLog -Message ('Guard armed. Id=' + $guardId + ', watchdogPid=' + [string]$watchdogId + ', reason=' + $Reason)

        Write-Host 'Network safety guard armed.'
        Write-Host '==========================='
        Write-Host ('Guard ID: ' + $guardId)
        Write-Host ('Reason: ' + $Reason)
        Write-Host ('Snapshot: ' + (Get-SnapshotPath))
        Write-Host ('Watchdog PID: ' + [string]$watchdogId)
        Write-Host ('Initial grace: ' + [string]$GraceSeconds + ' s')
        Write-Host ('Automatic rollback after: ' + [string]$FailureSeconds + ' s without internet')
        Write-Host ('Maximum guard duration: ' + [string]$MaxGuardMinutes + ' min (0 = unlimited)')
        Write-Host ('Startup rollback task: ' + $(if ($taskRegistered) { $script:GuardTaskName + ' (registered)' } else { 'not registered; the live watchdog is still active' }))
        Write-Host ''
        Write-Host 'Do the network experiment now. Then run:'
        Write-Host ('  ' + $PSCommandPath + ' -Mode Commit')
        Write-Host 'If internet is lost and does not return within the failure window, the guard restores automatically.'
        Write-Host ('Manual emergency rollback: ' + (Join-Path $active 'ROLLBACK.cmd'))
    }
    catch {
        $message = $_.Exception.Message
        Add-GuardLog -Level 'ERROR' -Message ('Guard arming failed: ' + $message)
        Stop-GuardWatchdog
        Unregister-GuardScheduledTask
        if (Test-Path -LiteralPath $active) {
            Move-ActiveDirectoryToHistory -Outcome 'arm-failed' | Out-Null
        }

        throw
    }
}

function Invoke-CommitMode {
    $state = Get-GuardState
    if ($null -eq $state) {
        Write-Host 'No active network guard to commit.'
        return
    }

    $probe = Invoke-ConnectivityProbe -Urls @($state.ProbeUrls)
    if (-not $probe.Healthy) {
        throw 'Internet connectivity is unhealthy; Commit is refused. Run -Mode Rollback or fix connectivity first.'
    }

    Stop-GuardWatchdog
    Unregister-GuardScheduledTask
    Set-GuardStateProperty -Name 'Phase' -Value 'committed'
    Set-GuardStateProperty -Name 'CommittedAt' -Value ((Get-Date).ToString('o'))
    Set-GuardStateProperty -Name 'LastProbe' -Value $probe

    $destination = Move-ActiveDirectoryToHistory -Outcome 'committed'
    Write-Host 'Network safety guard committed. The experiment configuration is kept.'
    Write-Host ('Internet healthy: ' + [string]$probe.Healthy)
    if ($null -ne $destination) {
        Write-Host ('Snapshot archived: ' + $destination)
    }
}

switch ($Mode) {
    'Begin' {
        Invoke-BeginMode
    }
    'Commit' {
        Invoke-CommitMode
    }
    'Rollback' {
        $healthy = Invoke-GuardRollback -NoUserProxy:$NoRestoreUserProxy -DropNewRoutes:$RemoveNewDefaultRoutes -Trigger $(if ($Automatic) { 'watchdog-timeout' } else { 'manual' })
        if (-not $healthy) {
            exit 2
        }
    }
    'RollbackIfArmed' {
        $state = Get-GuardState
        if ($null -eq $state) {
            Unregister-GuardScheduledTask
            $active = Get-ActiveDirectory
            if (Test-Path -LiteralPath $active) {
                $contents = @(Get-ChildItem -LiteralPath $active -Force -ErrorAction SilentlyContinue)
                if ($contents.Count -eq 0) {
                    Remove-Item -LiteralPath $active -Force -ErrorAction SilentlyContinue
                }
            }

            exit 0
        }

        if ([string]$state.Phase -eq 'committed') {
            Unregister-GuardScheduledTask
            exit 0
        }

        $healthy = Invoke-GuardRollback -NoUserProxy -Trigger 'startup-task'
        if (-not $healthy) {
            exit 2
        }
    }
    'Status' {
        Show-GuardStatus
    }
    'Diagnose' {
        $ready = Show-GuardDiagnose
        if (-not $ready) {
            exit 1
        }
    }
    'Watch' {
        try {
            Invoke-WatchMode
        }
        catch {
            Add-GuardLog -Level 'ERROR' -Message ('Watchdog terminated unexpectedly: ' + $_.Exception.GetType().FullName + ': ' + $_.Exception.Message)
            exit 1
        }
    }
}
