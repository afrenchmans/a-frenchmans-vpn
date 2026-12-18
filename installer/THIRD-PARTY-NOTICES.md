# Third-party components

## sing-box

- Pinned version: **1.14.9**
- Official project: https://github.com/SagerNet/sing-box
- Official release: https://github.com/SagerNet/sing-box/releases/download/v1.14.9
- Official archive SHA-256 and extracted `sing-box.exe` SHA-256 values are pinned separately in `src/VpnClient.Core/SingBox/SingBoxRelease.cs`.
- `tools/Fetch-CoreArtifacts.ps1` verifies both SHA-256 values.
- `SingBoxProcess` independently verifies extracted `sing-box.exe` SHA-256 before `check`, `run`, and probe starts.
- **No claim is made that sing-box is Authenticode-signed.**
- Official `LICENSE`, `NOTICE`, `COPYING`, and related files are copied by `Fetch-CoreArtifacts.ps1` when present; legal review remains required.

## Wintun

- Pinned version: **0.14.1**
- Official source: https://www.wintun.net/builds/wintun-0.14.1.zip
- Artifact SHA-256 is pinned in `src/VpnClient.Core/SingBox/SingBoxRelease.cs`.
- `tools/Fetch-CoreArtifacts.ps1` verifies artifact SHA-256 and requires `Get-AuthenticodeSignature(...).Status -eq 'Valid'` for `wintun.dll`.
- The installed `wintun.dll` is loaded by sing-box; it is not re-signed by VpnClient.
- Official `LICENSE`, `COPYING`, `NOTICE`, `README`, and related files are copied when present; legal review remains required.

## .NET, WPF, and NuGet

The project targets .NET 8. `Build-Installer.ps1` publishes self-contained by default, so the .NET runtime is bundled and does not need to be installed separately; use `-SelfContained:$false` for framework-dependent publishing. Runtime/workload licenses and notices must be reviewed for self-contained releases.

NuGet package licenses are not replaced by this notice. See `Directory.Build.props`, project `packages.lock.json`, and `installer/Licenses/VpnClient-License-Review.md`.

## Build-time packaging

- WiX Toolset v4 `WixToolset.Sdk` is a build-time packaging tool; it is not shipped as VpnClient runtime functionality.
- No packaging-time secret, certificate password, API key, VPN credential, server configuration, or log content is embedded.
