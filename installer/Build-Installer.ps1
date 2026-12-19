[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Architecture = 'win-x64',

    [ValidatePattern('^\d+\.\d+\.\d+(\.\d+)?$')]
    [string]$Version = '1.0.11',

    [string]$OutputDirectory = 'artifacts\installer',
    [string]$DotnetPath,
    [switch]$SkipArtifactFetch,
    [switch]$SkipInstaller,
    [switch]$SelfContained = $true,

    [ValidatePattern('^[0-9a-fA-F]{40}$')]
    [string]$CertificateThumbprint,
    [string]$SigntoolPath,
    [string]$TimestampUrl = 'http://timestamp.digicert.com'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repositoryRoot = Split-Path -Parent $PSScriptRoot
if ([System.IO.Path]::IsPathRooted($OutputDirectory)) {
    $outputRoot = [System.IO.Path]::GetFullPath($OutputDirectory)
} else {
    $outputRoot = [System.IO.Path]::GetFullPath((Join-Path $repositoryRoot $OutputDirectory))
}

if ([string]::IsNullOrWhiteSpace($DotnetPath)) {
    $dotnetCommand = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($null -ne $dotnetCommand) {
        $DotnetPath = $dotnetCommand.Source
    } else {
        throw 'dotnet.exe was not found. Install .NET SDK 8 or pass -DotnetPath.'
    }
}

$publishRoot = Join-Path $outputRoot 'publish'
$appPublish = Join-Path $publishRoot "$Architecture\app"
New-Item -ItemType Directory -Force -Path $appPublish | Out-Null
New-Item -ItemType Directory -Force -Path $outputRoot | Out-Null

function Invoke-Dotnet {
    param([Parameter(Mandatory = $true)][string[]]$Arguments)

    & $DotnetPath @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet command failed with exit code $LASTEXITCODE."
    }
}

function Invoke-RidRestore {
    param(
        [Parameter(Mandatory = $true)][string]$Project,
        [Parameter(Mandatory = $true)][string]$RuntimeIdentifier
    )

    # Bootstrapping a missing runtime target rewrites packages.lock.json. The source lock files
    # must stay RID-neutral so a plain "dotnet restore --locked-mode" keeps working after builds.
    $lockFiles = Get-ChildItem -LiteralPath $repositoryRoot -Recurse -Filter 'packages.lock.json' -File |
        Where-Object { $_.FullName -notmatch '\\(bin|obj|artifacts)\\' }
    $lockContents = @{}
    foreach ($lockFile in $lockFiles) {
        $lockContents[$lockFile.FullName] = [System.IO.File]::ReadAllText($lockFile.FullName)
    }

    try {
        $restoreArguments = @(
            'restore', $Project,
            '-r', $RuntimeIdentifier,
            '--locked-mode'
        )

        & $DotnetPath @restoreArguments
        if ($LASTEXITCODE -eq 0) {
            return
        }

        Write-Verbose "Runtime lock target $RuntimeIdentifier missing; bootstrapping with --force-evaluate, then rechecking --locked-mode."
        & $DotnetPath 'restore' $Project '-r' $RuntimeIdentifier '--force-evaluate'
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet restore --force-evaluate failed for $Project."
        }

        & $DotnetPath @restoreArguments
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet restore --locked-mode recheck failed for $Project."
        }
    }
    finally {
        $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
        foreach ($entry in $lockContents.GetEnumerator()) {
            [System.IO.File]::WriteAllText($entry.Key, $entry.Value, $utf8NoBom)
        }
    }
}

function Find-Signtool {
    if (-not [string]::IsNullOrWhiteSpace($SigntoolPath)) {
        if (-not (Test-Path -LiteralPath $SigntoolPath -PathType Leaf)) {
            throw 'SigntoolPath does not point to signtool.exe.'
        }

        return [System.IO.Path]::GetFullPath($SigntoolPath)
    }

    $pathCommand = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($null -ne $pathCommand) {
        return $pathCommand.Source
    }

    $roots = @(
        (Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'),
        (Join-Path $env:ProgramFiles 'Windows Kits\10\bin')
    ) | Where-Object { -not [string]::IsNullOrEmpty($_) -and (Test-Path -LiteralPath $_) }

    foreach ($root in $roots) {
        $tool = Get-ChildItem -LiteralPath $root -Recurse -File -Filter 'signtool.exe' -ErrorAction SilentlyContinue |
            Sort-Object FullName -Descending |
            Select-Object -First 1
        if ($null -ne $tool) {
            return $tool.FullName
        }
    }

    throw 'signtool.exe was not found. Install Windows SDK or pass -SigntoolPath.'
}

function Invoke-SignFile {
    param([Parameter(Mandatory = $true)][string]$Path)

    if ([string]::IsNullOrWhiteSpace($CertificateThumbprint)) {
        return
    }

    $signtool = Find-Signtool
    $commonArguments = @(
        'sign',
        '/sha1', $CertificateThumbprint,
        '/fd', 'SHA256',
        '/td', 'SHA256',
        '/tr', $TimestampUrl
    )

    & $signtool @commonArguments $Path
    if ($LASTEXITCODE -ne 0) {
        throw "signtool sign failed for $(Split-Path -Leaf $Path)."
    }

    & $signtool 'verify' '/pa' $Path
    if ($LASTEXITCODE -ne 0) {
        throw "signtool verify failed for $(Split-Path -Leaf $Path)."
    }
}

function New-WixAppFiles {
    param(
        [Parameter(Mandatory = $true)][string]$SourceDirectory,
        [Parameter(Mandatory = $true)][string]$DestinationPath
    )

    $wixNamespace = 'http://wixtoolset.org/schemas/v4/wxs'
    $root = [System.IO.Path]::GetFullPath($SourceDirectory).TrimEnd('\', '/')
    $document = New-Object System.Xml.XmlDocument
    $document.PreserveWhitespace = $false
    $wix = $document.CreateElement('Wix', $wixNamespace)
    $document.AppendChild($wix) | Out-Null
    $fragment = $document.CreateElement('Fragment', $wixNamespace)
    $wix.AppendChild($fragment) | Out-Null
    $group = $document.CreateElement('ComponentGroup', $wixNamespace)
    $group.SetAttribute('Id', 'AppFiles')
    $group.SetAttribute('Directory', 'INSTALLFOLDER')
    $fragment.AppendChild($group) | Out-Null

    $serviceExecutable = 'VpnClient.Service.exe'
    $files = @(Get-ChildItem -LiteralPath $SourceDirectory -Recurse -File | Sort-Object FullName)
    foreach ($file in $files) {
        $relative = $file.FullName.Substring($root.Length).TrimStart('\', '/')
        if ($relative -ieq $serviceExecutable) {
            continue
        }

        $identity = 'VpnClient.App.' + $relative
        $sha = [System.Security.Cryptography.SHA256]::Create()
        try {
            $hash = $sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($identity))
        } finally {
            $sha.Dispose()
        }

        $hashHex = [BitConverter]::ToString($hash).Replace('-', '').ToLowerInvariant()
        $componentId = 'App_' + $hashHex.Substring(0, 16)
        $componentGuid = '{0}-{1}-{2}-{3}-{4}' -f `
            $hashHex.Substring(0, 8),
            $hashHex.Substring(8, 4),
            $hashHex.Substring(12, 4),
            $hashHex.Substring(16, 4),
            $hashHex.Substring(20, 12)
        $subdirectory = Split-Path -Parent $relative

        $component = $document.CreateElement('Component', $wixNamespace)
        $component.SetAttribute('Id', $componentId)
        $component.SetAttribute('Guid', $componentGuid)
        if (-not [string]::IsNullOrEmpty($subdirectory)) {
            $component.SetAttribute('Subdirectory', $subdirectory)
        }

        $fileElement = $document.CreateElement('File', $wixNamespace)
        $fileElement.SetAttribute('Source', $file.FullName)
        $component.AppendChild($fileElement) | Out-Null
        $group.AppendChild($component) | Out-Null
    }

    $document.Save($DestinationPath)
}

function Copy-DirectoryContents {
    param(
        [Parameter(Mandatory = $true)][string]$Source,
        [Parameter(Mandatory = $true)][string]$Destination
    )

    if (-not (Test-Path -LiteralPath $Source)) {
        return
    }

    New-Item -ItemType Directory -Force -Path $Destination | Out-Null
    Copy-Item -LiteralPath (Join-Path $Source '*') -Destination $Destination -Recurse -Force
}

$selfContainedValue = if ($SelfContained) { 'true' } else { 'false' }
$projectConfiguration = 'Release'

Invoke-RidRestore `
    -Project 'src\VpnClient.Service\VpnClient.Service.csproj' `
    -RuntimeIdentifier $Architecture
Invoke-RidRestore `
    -Project 'src\VpnClient.UI\VpnClient.UI.csproj' `
    -RuntimeIdentifier $Architecture

$servicePublishArguments = @(
    'publish', 'src\VpnClient.Service\VpnClient.Service.csproj',
    '-c', $projectConfiguration,
    '-r', $Architecture,
    '--self-contained', $selfContainedValue,
    '--no-restore',
    '-o', $appPublish,
    "-p:Version=$Version",
    '-p:ContinuousIntegrationBuild=true'
)
Invoke-Dotnet $servicePublishArguments

$uiPublishArguments = @(
    'publish', 'src\VpnClient.UI\VpnClient.UI.csproj',
    '-c', $projectConfiguration,
    '-r', $Architecture,
    '--self-contained', $selfContainedValue,
    '--no-restore',
    '-o', $appPublish,
    "-p:Version=$Version",
    '-p:ContinuousIntegrationBuild=true'
)
Invoke-Dotnet $uiPublishArguments

if (-not $SkipArtifactFetch.IsPresent) {
    & (Join-Path $PSScriptRoot '..\tools\Fetch-CoreArtifacts.ps1') `
        -Architecture $Architecture `
        -OutputDirectory $appPublish
} else {
    Write-Verbose 'Skipping official core artifact fetch; requiring already staged sing-box + Wintun.'
}

Copy-DirectoryContents `
    -Source (Join-Path $repositoryRoot 'installer\Licenses') `
    -Destination (Join-Path $appPublish 'licenses\VpnClient')

$noticeSource = Join-Path $PSScriptRoot 'THIRD-PARTY-NOTICES.md'
if (Test-Path -LiteralPath $noticeSource) {
    Copy-Item -LiteralPath $noticeSource -Destination (Join-Path $appPublish 'THIRD-PARTY-NOTICES.md') -Force
}

if (-not $SkipInstaller.IsPresent) {
    $singBoxArchitecture = if ($Architecture -eq 'win-arm64') { 'win-arm64' } else { 'win-x64' }
    $singBoxDirectory = Join-Path $appPublish "tools\sing-box\$singBoxArchitecture"
    $requiredArtifacts = @(
        (Join-Path $singBoxDirectory 'sing-box.exe'),
        (Join-Path $singBoxDirectory 'wintun.dll')
    )
    foreach ($artifact in $requiredArtifacts) {
        if (-not (Test-Path -LiteralPath $artifact -PathType Leaf)) {
            throw "Required staged artifact is missing: $artifact"
        }
    }

    if (-not [string]::IsNullOrWhiteSpace($CertificateThumbprint)) {
        $filesToSign = Get-ChildItem -LiteralPath $appPublish -Recurse -File |
            Where-Object {
                $_.Extension -in @('.dll', '.exe') -and
                $_.Name.StartsWith('VpnClient', [StringComparison]::OrdinalIgnoreCase)
            } |
            Sort-Object FullName -Unique

        foreach ($file in $filesToSign) {
            Invoke-SignFile -Path $file.FullName
        }
    }

    $wixArchitecture = if ($Architecture -eq 'win-arm64') { 'arm64' } else { 'x64' }
    $setupProject = Join-Path $repositoryRoot 'installer\VpnClient.Setup\VpnClient.Setup.wixproj'
    $setupRoot = Split-Path -Parent $setupProject
    $appFilesWxs = Join-Path $setupRoot 'AppFiles.generated.wxs'
    New-WixAppFiles -SourceDirectory $appPublish -DestinationPath $appFilesWxs
    try {
        Invoke-Dotnet @(
            'restore', $setupProject
        )
    $msiOutputPath = Join-Path $outputRoot "msi\$Architecture\"
    Invoke-Dotnet @(
        'build', $setupProject,
        '-c', $projectConfiguration,
        "-p:ProductVersion=$Version",
        "-p:AppPublishDir=$appPublish",
        "-p:Platform=$wixArchitecture",
        "-p:OutputPath=$msiOutputPath"
    )

    $setupRoot = Split-Path -Parent $setupProject
    $builtMsi = Get-Item -LiteralPath (Join-Path $msiOutputPath 'FrenchmansVpn.msi') -ErrorAction SilentlyContinue
    if ($null -eq $builtMsi) {
        $builtMsi = Get-ChildItem -LiteralPath (Join-Path $setupRoot 'bin') -Recurse -File -Filter '*.msi' -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTimeUtc -Descending |
            Select-Object -First 1
    }

    if ($null -eq $builtMsi) {
        throw 'WiX completed but no MSI was produced at the expected output path.'
    }

    $finalMsi = Join-Path $outputRoot ("FrenchmansVpn-$Version-$Architecture.msi")
    Copy-Item -LiteralPath $builtMsi.FullName -Destination $finalMsi -Force
    Invoke-SignFile -Path $finalMsi

    $checksumPath = $finalMsi + '.sha256'
    $checksum = (Get-FileHash -LiteralPath $finalMsi -Algorithm SHA256).Hash.ToLowerInvariant()
    [System.IO.File]::WriteAllText($checksumPath, $checksum + '  ' + (Split-Path -Leaf $finalMsi) + [Environment]::NewLine)

    [pscustomobject]@{
        Msi = $finalMsi
        Sha256 = $checksum
        ChecksumFile = $checksumPath
        Architecture = $Architecture
        Version = $Version
        Signed = -not [string]::IsNullOrWhiteSpace($CertificateThumbprint)
        AppPublishDirectory = $appPublish
        RecoveryDirectoryPreserved = $true
        UninstallCleanupCommand = 'VpnClient.Service.exe uninstall-cleanup'
    } | Format-List
    } finally {
        if (Test-Path -LiteralPath $appFilesWxs) {
            Remove-Item -LiteralPath $appFilesWxs -Force
        }
    }
} else {
    [pscustomobject]@{
        PublishDirectory = $appPublish
        Architecture = $Architecture
        AppPublishDirectory = $appPublish
        InstallerSkipped = $true
    } | Format-List
}

# Generated components are removed; packaged output remains only in the requested output directory.
