# Licensing review checklist

This document is an engineering checklist, not legal advice or evidence that a legal review has been completed.

- The VpnClient project itself is released under the **MIT License**; see the repository root `LICENSE`.
- Include the official `LICENSE` / `LICENSE.txt`, `NOTICE`, `COPYING`, and redistribution terms from the pinned **sing-box 1.14.9** release.
- Include the official **Wintun 0.14.1** license and notices.
- Review sing-box and Wintun redistribution licenses before shipping.
- Preserve all third-party copyright and attribution notices.
- Review bundled .NET runtime licenses and notices for self-contained builds (default).
- Review WPF, WPF-UI, CommunityToolkit.Mvvm, ZXing.Net, Microsoft.Data.Sqlite, SQLite, Serilog, and other NuGet dependency licenses.
- Confirm whether shipped VPN rule-set, server-source, icons, or generated artifacts have separate licensing restrictions.
- Confirm applicable export, privacy, telecom, and security regulations. VpnClient itself implements no telemetry.

The MIT License covers the original VpnClient source code only. Third-party components remain under their respective licenses.
