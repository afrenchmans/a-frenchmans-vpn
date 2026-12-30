<div align="center">
  <img src="docs/logo.png" alt="FrenchmansVpn" width="128" />

  # FrenchmansVpn

  **Open-source VPN client for Windows 10/11 built on sing-box, WPF, and a Windows service**

  [![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
  [![Release](https://img.shields.io/badge/release-v1.0.14-brightgreen.svg)](https://github.com/afrenchmans/a-frenchmans-vpn/releases/latest)
  ![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-0078D4.svg)
  ![.NET](https://img.shields.io/badge/.NET-8.0-512BD4.svg)

  [Download latest release](https://github.com/afrenchmans/a-frenchmans-vpn/releases/latest) · [Русский](README.md) · [Architecture](docs/ARCHITECTURE.md) · [Building](docs/BUILDING.md) · [Privacy](docs/PRIVACY.md)
</div>

![FrenchmansVpn dashboard](docs/screenshot-dashboard.png)

> [!WARNING]
> **Public VPN servers are untrusted by default.** Owners of public servers can see and modify unencrypted traffic. Do not enter passwords, payment details, documents, or other sensitive data while connected through a public server. Check TLS certificates. A VPN does not make a public server trustworthy.

## About

**FrenchmansVpn** is a Windows desktop VPN client with a WPF (WPF-UI) interface, a privileged background Windows service, and a bundled **sing-box 1.14.9** core. It combines public subscription lists and manual servers, checks server availability, selects the best working server, supports TUN and system proxy modes, a WFP-based Kill Switch, and per-app/domain/IP split tunneling.

The app has no telemetry or analytics, the UI runs without administrator rights, and all settings are stored locally.

## Features

- **Protocols:** VLESS, VMess, Trojan, Shadowsocks, WireGuard.
- **Manual servers:** `vless://`, `vmess://`, `trojan://`, `ss://` links and full WireGuard configurations (`[Interface]` / `[Peer]`).
- **Import:** clipboard and QR codes (image file or clipboard).
- **3 built-in Splate public subscription sources** (only VLESS, AI, and VLESS) seeded once for new installations. The primary source is `only_vless.txt`, followed by `ai.txt` and `vless.txt`.
- **Custom subscription sources** with configurable auto-update interval (minimum 60 minutes).
- **Subscription formats:** plain text, Base64, JSON, WireGuard.
- **Server checks:** L1/L2 levels. Every check must pass all verification URLs from `Vpn:VerificationUrls` (default `https://www.gstatic.com/generate_204`, `https://cp.cloudflare.com/generate_204`, and `https://www.youtube.com/generate_204`): reachability checks (background auto-check, bulk check, and failover probes) use two HTTP 204 probes per target with a strict 2/2 quorum, while interactive quality checks use three probes per target with a strict-majority quorum, median latency, jitter, and download speed up to 512 KiB via `speed.cloudflare.com`. Speed is measured automatically: background auto-check and interactive checks reuse a fresh measurement for 12 hours and measure a new one when it is missing or stale (configurable or disabled in `Vpn:Checks`); bulk `CheckAllServers` does not measure speed. A server that only reaches some destinations is treated as failed. TCP diagnostics run only for TCP protocols; for WireGuard (UDP), success is determined by the proxied `204` probes. Check history, statuses, and risk badges (public, slow, unstable, failed check).
- **Automatic server checking:** background batches (default 8 servers, 2 s delay, up to 128 checks per cycle) with the strict L1 2/2 quorum and automatic speed testing for working servers whenever the stored measurement is older than `SpeedRefreshHours` (12 hours by default) or missing; runs while the tunnel is connected too (pauses only during `Connecting`/`Reconnecting`). Priority: never-checked → working → failing; working servers are rechecked every 30 minutes and failing servers every 120 minutes. Servers that fail a background check (including servers that only pass some verification targets) are removed automatically (favorites and manual servers are kept by default; configurable in `Vpn:AutoCheck`). Each finished batch is pushed to the UI immediately, so the list re-sorts live: working servers rise, failing servers sink to the bottom.
- **Data maintenance:** daily cleanup of check history older than 30 days and source servers not seen for 14 days; favorites and manual servers are kept.
- **Connection modes:** TUN (sing-box + Wintun) and Windows system proxy.
- **Connect Best:** picks the best server whose latest check succeeded, weighing check freshness, confidence, latency, stability, and speed; fresh working servers take priority over stale ones (stale data is used only as a fallback), and working servers come first in failover order.
- **Fallback when the selected server fails:** manual selection stays authoritative while the server works. If it fails real connection verification, the service picks candidates from fresh working servers (preferring the same country, protocol, and recency), live-probes every configured HTTP 204 target, and connects to the first confirmed one within bounded attempt and time budgets.
- **Health monitoring and failover:** periodic HTTP 204 probes to every target from `Vpn:VerificationUrls` through the loopback verification inbound, automatic reconnect after consecutive failures, ordered failover across servers and the live-verified candidate pool.
- **Kill Switch:** application-owned WFP filters and sublayer; cleanup removes only FrenchmansVpn objects.
- **Service/UI isolation:** service runs as `LocalSystem`; the UI needs no admin rights; named-pipe IPC uses a restricted ACL, client SID verification, and protocol version checks. The message limit is 64 MiB, the server list has a dedicated 2-minute timeout, and timeouts surface as a localized message instead of a protocol error.
- **Core integrity:** pinned SHA-256 for sing-box archives and extracted binaries, Authenticode validation for Wintun at build time, runtime SHA-256 check before starting sing-box.
- **Split tunneling:** profiles (including a Banks direct profile), `.exe` rules, helper processes, installed and packaged (UWP/MSIX) apps, domains/suffixes/keywords/regex, IP/CIDR, LAN bypass.
- **Service routing:** per-service overrides for AI services, YouTube, and Telegram (through VPN, direct, or profile default); layered on top of the active profile and working even when split tunneling is disabled.
- **Interface:** Russian/English/French/German without restart, System/Light/Dark themes, tray icon with state badge, close to tray, per-user autostart, sanitized log export.
- **Dashboard:** quick server picker (up to 100 favorites, working servers, and lowest-ping servers), selected-server card, active split-tunneling profile, 60-second speed chart, hotkeys `Ctrl+1…6` for sections and `Enter` to connect.
- **Servers:** country flags, search, filters by status/protocol/country/source, sorting and grouping, details pane with check history, Add Server / WireGuard dialog; the default order puts working servers first, unchecked next, and failing servers at the bottom.
- **Logs:** search and level filter (info, warning, error, debug), copy filtered or all lines with secret sanitization.
- **About:** installed version, repository and release links, manual update check via GitHub Releases API (button only, no background polling).
- **No telemetry, no analytics, no automatic update checks** (manual check only from Settings).

## Installation

Installers are published in **[Releases](https://github.com/afrenchmans/a-frenchmans-vpn/releases)**; the download link above points to the latest release.

| File | Description |
|---|---|
| `FrenchmansVpn-1.0.14-win-x64.msi` | Windows 10/11 x64 installer (self-contained, no separate .NET install needed) |
| `FrenchmansVpn-1.0.14-win-x64.msi.sha256` | SHA-256 checksum |

```powershell
Get-FileHash .\FrenchmansVpn-1.0.14-win-x64.msi -Algorithm SHA256
Get-Content .\FrenchmansVpn-1.0.14-win-x64.msi.sha256
msiexec.exe /i .\FrenchmansVpn-1.0.14-win-x64.msi
```

> [!NOTE]
> The public MSI is **not Authenticode-signed** (no code-signing certificate is used). Windows SmartScreen may warn about an unknown publisher. Verify the SHA-256 checksum before running the installer.
>
> The service is installed as **FrenchmansVpn Service** (service name `VpnClient.Service`), starts automatically, and runs as `LocalSystem`. The UI executable is `FrenchmansVpn.exe`; the service name and paths (`VpnClient.Service`, `C:\Program Files\VpnClient`, `%ProgramData%\VpnClient`) are kept for upgrade and data-path compatibility.

Uninstall with `msiexec.exe /x .\FrenchmansVpn-1.0.14-win-x64.msi`. Uninstall removes the app's own WFP filters and performs cleanup, but leaves `%ProgramData%\VpnClient` (database, logs, recovery data) in place; delete it manually if desired.

## Building from source

Requirements: Windows 10/11, .NET SDK 8, PowerShell 5.1/7, internet access to NuGet and GitHub Releases.

```powershell
dotnet restore VpnClient.sln --locked-mode
dotnet build VpnClient.sln -c Release --no-restore
dotnet test VpnClient.sln -c Release --no-build
dotnet format VpnClient.sln --verify-no-changes

powershell.exe -NoProfile -ExecutionPolicy Bypass `
    -File .\installer\Build-Installer.ps1 `
    -Architecture win-x64 `
    -Version 1.0.14 `
    -OutputDirectory artifacts\installer
```

`Build-Installer.ps1` downloads and verifies pinned **sing-box 1.14.9** and **Wintun 0.14.1**, publishes a self-contained app, and builds the MSI with WiX Toolset v4. Use `-Architecture win-arm64` for ARM64. See [docs/BUILDING.md](docs/BUILDING.md) and [installer/README.md](installer/README.md).

## Architecture

| Project | Responsibility |
|---|---|
| `src/VpnClient.Shared` | IPC contracts, requests/responses/events, named-pipe framing |
| `src/VpnClient.Core` | Models, share-link/subscription/WireGuard parsers, server checks, SQLite repositories, DPAPI secret protection, sing-box config rendering, split tunneling, built-in source catalog |
| `src/VpnClient.Service` | Windows service: IPC server, `ConnectionManager`, sing-box process, WFP Kill Switch, system proxy, schedulers, health monitoring, recovery |
| `src/VpnClient.UI` | WPF-UI + CommunityToolkit.Mvvm UI: views, view models, tray, localization, settings, QR import |
| `test/VpnClient.Tests` | Core/Shared unit tests |
| `test/VpnClient.Stage6.Tests` | Service and UI tests (IPC, health/failover, autostart, localization, settings, recovery) |
| `installer/` | WiX MSI package, build script, third-party notices |

**247 unit tests** (141 + 106). See [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) for details.

## Privacy

- No telemetry, no analytics, no automatic update checks; the update check runs only when you click the button in Settings → About.
- UI settings: `%LocalAppData%\VpnClient\ui-settings.json`.
- Service data: `%ProgramData%\VpnClient` (`vpnclient.db`, logs, recovery/runtime/kill-switch state).
- Server secrets are protected with DPAPI; logs and exported logs are sanitized.
- Network requests go to the subscription sources you enable, the VPN servers being checked/used, HTTP check targets (`Vpn:VerificationUrls`, default `https://www.gstatic.com/generate_204`, `https://cp.cloudflare.com/generate_204`, and `https://www.youtube.com/generate_204`; a legacy single `Vpn:VerificationUrl` is used as the primary target together with the remaining default targets), DoH providers through the tunnel (default Cloudflare, Google, and Quad9), and, when speed measurement is enabled, the configured speed URLs (default `speed.cloudflare.com`; upload is disabled by default). A manual update check contacts the GitHub Releases API (`api.github.com`). The MSI build additionally downloads official sing-box and Wintun releases.
- Public sources and public servers are operated by third parties under their own policies.

See [docs/PRIVACY.md](docs/PRIVACY.md).

## Limitations and disclaimer

- Free public servers are unreliable and may be unavailable or compromised; some public sources may time out.
- Use the app only in compliance with applicable laws and your organization's rules. You are responsible for your use of the software.
- The software is provided "as is", without warranty; see [LICENSE](LICENSE).
- Public release MSI is not Authenticode-signed.

## License

Project source code is licensed under the **[MIT License](LICENSE)** © 2026 FrenchmansVpn contributors.

Third-party components (sing-box, Wintun, .NET, NuGet packages) remain under their respective licenses. See [installer/THIRD-PARTY-NOTICES.md](installer/THIRD-PARTY-NOTICES.md) and [installer/Licenses/VpnClient-License-Review.md](installer/Licenses/VpnClient-License-Review.md).

## Security and feedback

- Bugs and feature requests: [GitHub Issues](https://github.com/afrenchmans/a-frenchmans-vpn/issues).
- Vulnerabilities: see [SECURITY.md](SECURITY.md). Never post passwords, private keys, tokens, working configurations, or full logs in Issues.
- Contributing: [CONTRIBUTING.md](CONTRIBUTING.md).
