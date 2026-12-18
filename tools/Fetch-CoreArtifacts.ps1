[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Architecture = 'win-x64',

    [Parameter(Mandatory = $true)]
    [string]$OutputDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$releaseFile = Join-Path $repositoryRoot 'src\VpnClient.Core\SingBox\SingBoxRelease.cs'
$releaseSource = [System.IO.File]::ReadAllText($releaseFile, [System.Text.Encoding]::UTF8)

function Get-ReleaseConstant {
    param([Parameter(Mandatory = $true)][string]$Name)

    $match = [regex]::Match($releaseSource, [regex]::Escape($Name) + '\s*=\s*"([^"]+)"')
    if (-not $match.Success) {
        throw "Cannot find pinned release constant $Name."
    }

    return $match.Groups[1].Value
}

function Assert-Sha256 {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string]$ExpectedSha256
    )

    if ($ExpectedSha256 -notmatch '^[0-9a-fA-F]{64}$') {
        throw 'Expected SHA-256 must be exactly 64 hexadecimal characters.'
    }

    $actual = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
    $expected = $ExpectedSha256.ToLowerInvariant()
    if ($actual -cne $expected) {
        throw "SHA-256 mismatch for $(Split-Path -Leaf $Path)."
    }
}

function Save-OfficialFile {
    param(
        [Parameter(Mandatory = $true)][string]$Uri,
        [Parameter(Mandatory = $true)][string]$Path
    )

    Invoke-WebRequest -Uri $Uri -OutFile $Path -UseBasicParsing
}

function Copy-Licenses {
    param(
        [Parameter(Mandatory = $true)][string]$SourceDirectory,
        [Parameter(Mandatory = $true)][string]$DestinationDirectory
    )

    New-Item -ItemType Directory -Force -Path $DestinationDirectory | Out-Null
    Get-ChildItem -LiteralPath $SourceDirectory -Recurse -File -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match '^(LICENSE|LICENCE|COPYING|NOTICE|README)([._-].*)?(\.(md|txt))?$' } |
        ForEach-Object {
            Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $DestinationDirectory $_.Name) -Force
        }
}

$version = Get-ReleaseConstant 'Version'
$wintunVersion = Get-ReleaseConstant 'WintunVersion'
$wintunOfficialUrl = Get-ReleaseConstant 'WintunOfficialUrl'
$wintunSha256 = Get-ReleaseConstant 'WintunSha256'
$repositoryUrl = (Get-ReleaseConstant 'RepositoryUrl').TrimEnd('/')
$officialReleaseUrl = $repositoryUrl + '/releases/download/v' + $version

$isArm64 = $Architecture -eq 'win-arm64'
$singBoxPlatform = if ($isArm64) { 'windows-arm64' } else { 'windows-amd64' }
$singBoxArchiveSha256 = if ($isArm64) {
    Get-ReleaseConstant 'WindowsArm64ArchiveSha256'
} else {
    Get-ReleaseConstant 'WindowsX64ArchiveSha256'
}
$singBoxExeSha256 = if ($isArm64) {
    Get-ReleaseConstant 'WindowsArm64Sha256'
} else {
    Get-ReleaseConstant 'WindowsX64Sha256'
}
$wintunPlatform = if ($isArm64) { 'arm64' } else { 'amd64' }

$temporaryRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('VpnClient-core-artifacts-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $temporaryRoot | Out-Null
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null

try {
    $singBoxArchiveName = "sing-box-$version-$singBoxPlatform.zip"
    $singBoxArchive = Join-Path $temporaryRoot $singBoxArchiveName
    $singBoxUrl = $officialReleaseUrl + '/' + $singBoxArchiveName
    $singBoxExtract = Join-Path $temporaryRoot 'sing-box'
    Save-OfficialFile -Uri $singBoxUrl -Path $singBoxArchive
    Assert-Sha256 -Path $singBoxArchive -ExpectedSha256 $singBoxArchiveSha256
    Expand-Archive -LiteralPath $singBoxArchive -DestinationPath $singBoxExtract -Force

    $singBoxExe = Get-ChildItem -LiteralPath $singBoxExtract -Recurse -File -Filter 'sing-box.exe' | Select-Object -First 1
    if ($null -eq $singBoxExe) {
        throw 'Official sing-box archive does not contain sing-box.exe.'
    }

    Assert-Sha256 -Path $singBoxExe.FullName -ExpectedSha256 $singBoxExeSha256

    $singBoxArchitectureDirectory = if ($isArm64) { 'win-arm64' } else { 'win-x64' }
    $singBoxDestination = Join-Path $OutputDirectory "tools\sing-box\$singBoxArchitectureDirectory"
    New-Item -ItemType Directory -Force -Path $singBoxDestination | Out-Null
    Copy-Item -LiteralPath $singBoxExe.FullName -Destination (Join-Path $singBoxDestination 'sing-box.exe') -Force

    $singBoxLicenses = Join-Path $OutputDirectory 'licenses\sing-box'
    Copy-Licenses -SourceDirectory $singBoxExe.Directory.FullName -DestinationDirectory $singBoxLicenses
    Copy-Licenses -SourceDirectory $singBoxExtract -DestinationDirectory $singBoxLicenses

    $wintunArchive = Join-Path $temporaryRoot "wintun-$wintunVersion.zip"
    $wintunExtract = Join-Path $temporaryRoot 'wintun'
    Save-OfficialFile -Uri $wintunOfficialUrl -Path $wintunArchive
    Assert-Sha256 -Path $wintunArchive -ExpectedSha256 $wintunSha256
    Expand-Archive -LiteralPath $wintunArchive -DestinationPath $wintunExtract -Force

    $wintunDll = Get-ChildItem -LiteralPath $wintunExtract -Recurse -File -Filter 'wintun.dll' |
        Where-Object { $_.DirectoryName -match ([regex]::Escape($wintunPlatform) + '$') } |
        Select-Object -First 1
    if ($null -eq $wintunDll) {
        $wintunDll = Get-ChildItem -LiteralPath $wintunExtract -Recurse -File -Filter 'wintun.dll' |
            Where-Object { $_.FullName -match $wintunPlatform } |
            Select-Object -First 1
    }

    if ($null -eq $wintunDll) {
        throw "Official Wintun archive does not contain bin\$wintunPlatform\wintun.dll."
    }

    Copy-Item -LiteralPath $wintunDll.FullName -Destination (Join-Path $singBoxDestination 'wintun.dll') -Force

    $signature = Get-AuthenticodeSignature -FilePath $wintunDll.FullName
    if ($signature.Status -ne 'Valid') {
        throw "Wintun Authenticode verification failed: $($signature.Status)."
    }

    Copy-Licenses -SourceDirectory (Split-Path -Parent (Split-Path -Parent $wintunDll.DirectoryName)) -DestinationDirectory (Join-Path $OutputDirectory 'licenses\wintun')
    Copy-Licenses -SourceDirectory $wintunExtract -DestinationDirectory (Join-Path $OutputDirectory 'licenses\wintun')

    [pscustomobject]@{
        Architecture = $Architecture
        SingBoxVersion = $version
        SingBoxArtifact = $singBoxArchiveName
        SingBoxArchiveSha256Verified = $true
        SingBoxExeSha256Verified = $true
        WintunVersion = $wintunVersion
        WintunSha256Verified = $true
        WintunAuthenticode = 'Valid'
        SingBoxAuthenticodeClaimed = $false
    } | Format-List
}
finally {
    if (Test-Path -LiteralPath $temporaryRoot) {
        Remove-Item -LiteralPath $temporaryRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
