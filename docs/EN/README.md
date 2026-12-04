<p align="center">
  <img src="../../assets/brand/app-icon.png" width="96" alt="Antigravity-Gemini DNS icon">
</p>

<h1 align="center">Antigravity-Gemini DNS (AGDNS)</h1>

<p align="center">
  A portable open-source Windows 10/11 x64 utility that benchmarks DNS/DoH profiles and applies selective name resolution <b>only</b> to Antigravity, Gemini, and chosen Google services.<br>
  The rest of your computer's network traffic continues to use standard Windows routing.
</p>

<p align="center">
  <b>Repository source:</b> <code>1.2.0</code> · <b>Latest published binary:</b> <a href="https://github.com/narechiyaprincess/Antigravity-Gemini-DNS/releases">GitHub Releases</a> · Windows 10 (1809+) / 11 x64 · portable EXE, no .NET needed · <a href="../../CHANGELOG.md">Changelog</a>
</p>

<p align="center">
  <a href="../../README.md">Русский</a> · <b>English</b>
</p>

<p align="center">
  <a href="#key-features">Features</a> ·
  <a href="#how-the-network-mechanism-works">How it works</a> ·
  <a href="#built-in-patcher">Patcher</a> ·
  <a href="#diagnostics-conflicts-and-logs">Diagnostics</a> ·
  <a href="#installation-and-usage">Usage</a> ·
  <a href="#building-from-source">Build</a> ·
  <a href="#documentation">Docs</a>
</p>

<p align="center">
  <img src="../../assets/screenshots/bridge-en.png" width="260" alt="Bridge tab: connected and verified DNS/TLS status with 5 independent service toggles">
  &nbsp;
  <img src="../../assets/screenshots/benchmark-en.png" width="260" alt="Test tab: 22 built-in DNS/DoH profiles with expandable reserve pool">
  &nbsp;
  <img src="../../assets/screenshots/patcher-en.png" width="260" alt="Patch tab: Antigravity, Antigravity IDE, and CLI (agy) patcher with dry-run and restore">
</p>
<p align="center"><sub>Native AGDNS 1.2.0 UI: Bridge with 5 service toggles, Test across 22 profiles (10 primary + 12 reserve), and the built-in Patch tab.</sub></p>

---

## Why AGDNS

When Antigravity, Gemini, or specific Google services are restricted regionally or via DNS filtering, routing the entire system through a full VPN is often disruptive — breaking local services, adding overhead, and requiring manual split tunneling.

**AGDNS takes a scoped approach:**

- Creates **domain-scoped Windows NRPT** (Name Resolution Policy Table) rules exclusively for the selected services and binds them to a verified DNS-over-HTTPS (DoH) provider.
- On **Windows 10** without native OS DoH cmdlets, uses Plain DNS via NRPT with an automatic cascade to a scoped fallback `hosts` mode (`DoH + TLS`).
- Includes an **independent built-in Patcher** for local client-side region checks in Antigravity, Antigravity IDE, and CLI (`agy`).
- Enforces strict ownership boundaries: touches only its own rules, backs up third-party state before consent-based conflict resolution, and restores cleanly.

> **Scope boundary:** AGDNS is **not a VPN** and does not guarantee account sign-in or model availability. A green Bridge status confirms verified DNS and TLS transport, not authenticated service access or server-side account eligibility (`HTTP 403/500`).

---

## Supported Services and Scopes

All five toggles on the **Bridge** tab are independent (at least one must be selected). Exact domain lists come from [`src/app/profiles.json`](../../src/app/profiles.json):

| UI Toggle | CLI Flag | Target Domains / NRPT Namespaces | Purpose |
| --- | --- | --- | --- |
| **Antigravity** | `--antigravity` | `daily-cloudcode-pa.googleapis.com`, `generativelanguage.googleapis.com` | Core Antigravity client and API |
| **Antigravity IDE** | `--ide` | Shares `EffectiveCore` exact hosts | Antigravity IDE desktop app |
| **CLI (`agy`)** | `--cli` | Shares `EffectiveCore` exact hosts | `agy` command-line client |
| **Gemini Desktop** | `--gemini` / `--gemini-desktop` | `gemini.google.com`, `geminiweb-pa.clients6.google.com` | Gemini desktop and web client |
| **Browser** | `--browser` | `.google.com`, `.googleapis.com`, `.gstatic.com`, `.googleusercontent.com`, `.google` | Suffix rules for Google services in browsers |

`Antigravity`, `Antigravity IDE`, and `CLI (agy)` share the core exact host set (`EffectiveCore`), preserving full `1.1.0` journal compatibility (`JC-1`) and avoiding unnecessary UAC reconnects when toggling among them.

---

## Key Features

- <img src="../../assets/icons/globe.svg" width="16" height="16" alt=""> **Scoped DNS/DoH Bridge (Windows 10 1809+ and Windows 11).** Uses Windows NRPT + native DoH (`AllowFallbackToUdp=false`) on Windows 11. On Windows 10 without native DoH, falls back to Plain DNS via NRPT and cascades to scoped `hosts` (`DoH + TLS`) if port 53 is unavailable.
- <img src="../../assets/icons/gauge.svg" width="16" height="16" alt=""> **22-Profile Catalog and Benchmark.** Built-in catalog `2026.12.01.1` provides **10 primary profiles** and **12 expandable reserve profiles** (**9 standard** and **13 experimental** in total). Benchmarks measure DoH availability, latency (median, P95, spread), TLS handshakes, and target-domain answers within a 10 s network budget (`MaxParallel = 4`), with history and 3-tier failover (**Top-3 → Primary → Reserve**).
- <img src="../../assets/icons/check.svg" width="16" height="16" alt=""> **Active Conflict Resolution and Partial Bridge.** Detects foreign NRPT rules (including AG Unlocker remnants), `hosts` overlaps, DoH conflicts, dead local proxies, Windows Firewall `DefaultOutboundAction=Block`, Zapret interference, and strict VPN kill switches. The **Resolve…** dialog saves backups and rolls them back on disconnect; overlapping third-party NRPT rules allow an adaptive partial bridge (`PARTIAL_BRIDGE_ACTIVE`).
- <img src="../../assets/icons/power.svg" width="16" height="16" alt=""> **Built-in Client Patcher (Patch tab).** Local scanning, `Dry-Run` preview, application, and rollback for **Antigravity**, **Antigravity IDE**, and **CLI (`agy`)** using an isolated CAS vault, reparse-point checks, and SHA-256 backups.
- <img src="../../assets/icons/info.svg" width="16" height="16" alt=""> **10-Layer Doctor Diagnostics and Redacted Logs.** Checks network, journal, NRPT rules, conflicts, port 53, provider DoH/TLS, Windows resolver answers, target TLS, VPN/proxy, and browser Secure DNS. The **Logs** overlay automatically redacts secrets and builds an editable support report with preview.
- <img src="../../assets/icons/gear.svg" width="16" height="16" alt=""> **Updates, Tray, and Automation.** Verified GitHub Releases self-updater (active for `1.2.0 → 1.2.1+`), RU/EN UI at 96–192 DPI, status-colored tray icon, standard and optional elevated autostart, full CLI, and preference export/import (`--config-export` / `--config-import`).

---

## How the Network Mechanism Works

```mermaid
flowchart TD
    UI["AGDNS UI / CLI\nprepare · benchmark · RouteContext"] --> TRUST["Preview & Explicit Provider Consent"]
    TRUST --> UAC["UAC → Engine.ps1\noperation.lock · re-verify context"]
    UAC --> JRN["CAS Journal state.json\nJC-1 · Generation · Owner"]
    UAC --> WIN11["Windows 11\nNRPT + native DoH"]
    UAC --> WIN10["Windows 10 (1809+)\nNRPT Plain DNS"]
    WIN10 -. "port 53 blocked" .-> ALT["Scoped hosts fallback\nDoH + TLS · exact hosts"]
    WIN11 --> VER["Flush DNS Cache & Verify\nWindows Resolver + TLS"]
    WIN10 --> VER
    ALT --> VER
```

1. **Unprivileged preparation (`prepare`).** Without elevation, AGDNS captures a single observation snapshot (`Get-Observation`: journal, NRPT rules, effective policy, DoH registrations), probes the provider via a persistent read-only worker (`--network-worker --session`), and computes route-relevant context (`RouteContext`) for the exact prepared provider IPs.
2. **Trust model.** The chosen DNS/DoH provider sees DNS queries for selected service domains and may return addresses of its own SNI proxy. DoH encrypts DNS queries, not all traffic on the machine; TLS certificate chain and revocation validation (`CertRevocation`) always remain enabled. Consent for built-in catalog providers is granted once and can be revoked by resetting settings.
3. **Atomic elevated apply (`Engine.ps1`).** The elevated child acquires exclusive `operation.lock`, re-verifies the provider, context revision, expected route (`--route-expected`), and deadline (`--not-after-ms`), journals intent in `state.json`, creates owned NRPT (`AgDns:<owner>`) and DoH entries, flushes the Windows DNS cache (`ipconfig /flushdns`), and confirms live resolver answers.
4. **Route monitoring (`RouteWatcher`).** Subscribes to Windows route changes (`NotifyRouteChange2`) to detect Wi-Fi/Ethernet switches and VPN takeovers without false refusals from unrelated secondary adapters.
5. **Direct-first and honest status.** CLI `--assisted-connect` checks direct access first. The **Bridge** tab separates **Connection**, **DNS / TLS**, and **Route** into three distinct tiles; green verified status appears only after confirmed DNS/TLS checks.

### Built-in Provider Catalog (`2026.12.01.1`)

- **Primary pool (10 profiles):** `dns.malw.link` (default), `dns.bezmezhau.com`, `free.pereval.top`, `dns.dagami.ru`, `luma.dagami.ru`, plus experimental `dns.dns-ai.ru`, `cf.dns-ai.ru`, `eu.geohide.ru`, `dns.zapret.moe`, `doh.dagami.ru-2053`.
- **Reserve pool (12 profiles, expandable):** `sync.bezmezhau.com`, `d.webshiftvpn.ru`, `dns.magicdns.ru`, `ad.dagami.ru`, plus experimental `dns.commonnet.work`, `doh.dagami.ru`, `geohide.ru`, `dns.geohide.ru`, `us.geohide.ru`, `dns.wlrus.cfd`, `dns.astracat.ru`, `dns.astracat.network`.
- **Retired entries:** `xbox-dns.ru` and `dns.comss.one`. Their IDs are never reused; an active retired bridge stays visible and disconnectable, while new connections use active profiles.
- **Custom DoH:** the `1.2.0` GUI focuses on the 22-profile built-in catalog; direct custom HTTPS DoH URL + IP pin operation remains supported via CLI (`--network` / `--enable` with `--template` and `--servers`) and `--config-import`.

---

## Built-in Patcher

While the DNS bridge handles network routing, Antigravity clients also enforce a local client-side region check. The **Patch** tab (and `--patcher-*` CLI) addresses this independently of the DNS bridge:

- **Three targets:**
  - **Antigravity** (`resources\bin\language_server.exe`, rule `antigravity-ls-region-x64`);
  - **Antigravity IDE** (`resources\app\out\main.js`, rule `antigravity-ide-region-js`, with Electron JS cache cleanup);
  - **CLI (`agy`)** (`agy.exe`, rule `agy-cli-eligibility-x64`).
- **Complete isolation from DNS:** never touches NRPT, DoH, or `hosts`. Uses its own protected vault at `%ProgramData%\AntigravityDnsUnlocker\patcher\` (`patcher-journal.json` with CAS + `Generation`, `patcher.lock`, SHA-256 `backups\`, `receipts\`).
- **Safety guards:** `Dry-Run` previews exact byte/text hunks and predicted SHA-256 before writing; symlinks/reparse points are rejected via `FILE_FLAG_OPEN_REPARSE_POINT`; auth-bypass rules are rejected (`AUTH_BYPASS_RULE_FORBIDDEN`); unknown builds fail closed (`NoVerifiedRuleForBuild`).
- **Important caveats:**
  - Patching signed third-party binaries (`agy.exe`, `language_server.exe`) **invalidates their Authenticode digital signature** (shown explicitly in Technical Details), which may trigger SmartScreen or antivirus warnings.
  - When a third-party client updates, status changes to `StaleAfterUpdate` until re-verified.
  - The patcher only removes local client-side region checks and **never** bypasses server `HTTP 403/500` errors, account restrictions, or subscription checks.

---

## Diagnostics, Conflicts, and Logs

<p align="center">
  <img src="../../assets/screenshots/diagnostics-en.png" width="260" alt="10-layer Doctor diagnostics showing foreign NRPT, port 53, browser Secure DNS, network, and journal">
  &nbsp;
  <img src="../../assets/screenshots/settings-en.png" width="260" alt="Settings tab: startup, tray, language, Google browser, reserve offer, update check, reset">
  &nbsp;
  <img src="../../assets/screenshots/info-en.png" width="260" alt="Info tab: version 1.2.0, GitHub update check, GitHub and Telegram links">
</p>
<p align="center"><sub>10-layer Doctor diagnostics, Settings, and Info tab with GitHub Releases update verification.</sub></p>

- **10-Layer Doctor Diagnostics:** checks network, journal/interrupted operations, owned NRPT rules, conflicts (foreign NRPT, GPO, `hosts`, `Dnscache`, Firewall, Zapret, AmneziaVPN kill switch, dead proxy), local port 53, provider DoH/TLS, live Windows resolver answers, target TLS, VPN/proxy, and browser Secure DNS.
- **Active Conflict Resolution:** previews every planned fix before elevation, stores backups in `%ProgramData%\AntigravityDnsUnlocker\conflict-backup.json` and `%LocalAppData%\AntigravityDnsUnlocker\conflict-user-backup.json`, and rolls back temporary fixes automatically on disconnect. If third-party software or an admin modifies a backed-up DoH/NRPT record afterward, rollback refuses to overwrite it (`DOH_CHANGED_INDEPENDENTLY` / `NRPT_CONFLICT`).
- **Logs and Support Reports:** the **Logs** overlay automatically redacts tokens, `Authorization` headers, API keys, and passwords. Support reports always open in an editable preview and are never transmitted automatically.

---

## Security, Recovery, and Rollback

Core invariants are enforced in [`src/OWNERSHIP.md`](../../src/OWNERSHIP.md) (`INV-01`–`INV-12`):

- **Single writer & locked ACL:** only `Engine.ps1` writes DNS policy under `operation.lock` restricted to `SYSTEM` + `Administrators` (`OPERATION_LOCK_ACL_FAILED` fail-closed on ACL failure).
- **Proven ownership:** restore removes only rules matching `AgDns:<owner>`, journal name, and canonical field fingerprint. Foreign, `Shared`, and ambiguous `Pending` records are preserved.
- **CAS journal & interruption safety:** `state.json` writes atomically with `Flush(true)`, SHA-256 CAS, and monotonic `Generation`. `pending-<id>.json` latches unconfirmed UAC elevations until verified recovery.
- **Runtime integrity:** embedded scripts stage to a protected ACL directory verified by SHA-256 before every PowerShell launch (`SCRIPT_TAMPERED`); `CheckRunningImage` compares the on-disk EXE against the kernel-mapped image.
- **Emergency recovery:** `--restore`, `--recovery-instructions -`, and embedded `EmergencyRestore.ps1` (`--export-scripts`) provide CLI/manual rollback using the same ownership boundaries.

---

## Updates via GitHub Releases

- **Upgrading `1.1.0 → 1.2.0` (manual):** `1.1.0` had no built-in updater. Disconnect the bridge in `1.1.0`, confirm restoration, exit from the tray, and replace the EXE with `1.2.0`. Settings (`settings.json`), machine journal (`state.json`, `JC-1`), and autostart entries carry over automatically.
- **Self-update (`1.2.0 → 1.2.1+`):** checks GitHub Releases (manually on the **Info** tab or optionally once per 24 h). After explicit confirmation, downloads over HTTPS:443 with a strict GitHub redirect allowlist, enforces SHA-256 (`SHA256SUMS.txt` or API `digest`), guards against Zip Slip, verifies PE32+ x64 and `--version`, performs atomic replacement (`--apply-update`) with PID start-time verification and immediate crash detection (`1500 ms`), and automatically rolls back on failure. Read-only folders (`C:\Program Files\...`) fail safely (`TARGET_NOT_WRITABLE`) and offer manual download.

---

## VPN and Network Compatibility

| Software / Configuration | Interaction | AGDNS Behavior |
| --- | --- | --- |
| **VPN / TUN** (AmneziaVPN, Mihomo, sing-tun, WARP, etc.) | May capture traffic/DNS outside NRPT; strict kill switches block external DoH | Detects `Tunnel` adapters & AmneziaVPN kill switch in Doctor; offers scoped `hosts` fallback (`DoH + TLS`) without disabling kill switch |
| **Zapret (`winws` / `WinDivert`)** | May interfere with provider DoH/HTTPS | Detects missing exclusions and optionally adds provider entries to `exclude-user` with backup & rollback |
| **Browser Secure DNS** (Chrome, Edge, Brave, Firefox, etc.) | Bypasses the Windows resolver | Flags warning in Doctor and opens the chosen browser's settings page; never edits browser files |
| **Windows Firewall** | `DefaultOutboundAction=Block` blocks DoH (443) / Plain DNS (53); explicit outbound Block rules are hard policy | Optionally adds scoped Allow rules for `DefaultOutboundAction=Block`; never disables explicit third-party Block rules (`HardPolicy`) |
| **Group Policy (GPO) NRPT** | Overrides local NRPT rules | Reports `NRPT_GPO_CONFLICT` before writing and offers scoped `hosts` fallback |
| **Dead local proxies / third-party unlockers** (`ag_dns.exe`, `AG_UNLOCKER_NRPT_V2`) | Intercept target domains or route to unreachable `127.0.0.1` | Detects and cleans up only on consent with full backup & rollback |

---

## System Requirements

- **OS:** Windows 11 x64 or Windows 10 x64 build **17763 (1809)** or later (2004–22H2 / 19041–19045 recommended on Win10).
- **Windows components:** Windows PowerShell 5.1, working CIM/WMI, running `Dnscache` service.
- **Runtime:** self-contained portable EXE; no separate .NET installation required.
- **Privileges:** standard user for status, benchmarks, and diagnostics; **UAC** required for connect/disconnect, system conflict resolution, protected patcher writes, and elevated autostart task setup.

---

## Installation and Usage

> **Release status:** `1.2.0` source code is published here and ready to [build from source](#building-from-source). Prebuilt binaries for published releases are available on [GitHub Releases](https://github.com/narechiyaprincess/Antigravity-Gemini-DNS/releases).

### Quick Start

1. Place `AntigravityGeminiDns.exe` (verified against `SHA256SUMS.txt` from [Releases](https://github.com/narechiyaprincess/Antigravity-Gemini-DNS/releases) or built from source) in a permanent writable folder.
2. Open **Test**, run **Test**, and pick a working profile (expand **Reserve pool (12)** if needed).
3. On **Bridge**, select your services and click **Connect bridge**. Approve provider trust and UAC.
4. Wait for verified status (`DNS / TLS: Verified`) and test the target service. If Antigravity requires a local region patch, open **Patch**, run **Dry-Run**, and apply if the build signature matches.

### Disconnecting and Restoring Properly

- Always use **Disconnect** (or **Restore**) and approve UAC to remove AGDNS rules and roll back temporary conflict fixes.
- Closing the window, exiting the tray, or deleting the EXE **does not** remove active Windows DNS rules.
- Never delete `%ProgramData%\AntigravityDnsUnlocker\state.json` manually while a bridge is active.

---

## Known Limitations

- **Unsigned EXE:** SmartScreen may warn on first launch; verify SHA-256 or build from source.
- **Platform scope:** Windows 11 x64 and Windows 10 x64 (1809+); ARM64 is unsupported. Windows 10 logic (Plain DNS NRPT, `AltHosts` cascade, DWM) is covered by offline tests; native Windows 10 field acceptance is separate, and Plain DNS confidentiality depends on the local network.
- **Offline gate vs live UAC:** automated offline suites (3384 self-tests, 858 contracts, 734 Engine PS checks, 437 offline E2E, UI/DPI stress) do not replace live interactive UAC acceptance on a target machine.
- **Patcher rules:** tied to verified client build signatures (`NoVerifiedRuleForBuild` on mismatch) and break Authenticode signatures on modified binaries (`agy.exe`, `language_server.exe`).
- **Protected folders:** self-update intentionally refuses read-only locations (`C:\Program Files\...`, `TARGET_NOT_WRITABLE`).
- **Excluded components:** test stand and experimental broker are stripped from Release EXE (`exit 3`).

---

## Building from Source

Requires **Windows 10/11 x64**, **Windows PowerShell 5.1**, and **.NET SDK 10.0.402** (or newer patch in the same band per [`global.json`](../../global.json)). No third-party NuGet dependencies are used.

```powershell
# Build Release portable EXE (win-x64, self-contained, single-file, PublishTrimmed=false)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\src\app\Build.ps1

# Verify version and embedded script integrity
.\src\.work\build\AntigravityGeminiDns.exe --version | Out-Host
.\src\.work\build\AntigravityGeminiDns.exe --verify-scripts | Out-Host
```

Output is written to `src\.work\build\AntigravityGeminiDns.exe` using deterministic compilation (`PublishTrimmed=false`, `EnableCompressionInSingleFile=true`, `PublishReadyToRun=false`).

```powershell
# Offline verification suites (non-admin safe)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\src\tools\test.ps1 -Mode FAST
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\src\tools\test.ps1 -Mode STANDARD
```

---

## Version History

| Version | Date | Highlights |
| --- | --- | --- |
| **1.0.0** | 2026-10-15 | Initial public release: scoped NRPT/DoH bridge, provider benchmarks, tray, autostart, RU/EN, basic restore ([v1.0.0](https://github.com/narechiyaprincess/Antigravity-Gemini-DNS/releases/tag/v1.0.0)). |
| **1.1.0** | 2026-10-26 | Renamed to Antigravity-Gemini DNS, independent service scopes, direct-first, coordinator, Doctor, Schema 2 journal, elevated autostart, 10 s benchmark budget, config export/import ([v1.1.0](https://github.com/narechiyaprincess/Antigravity-Gemini-DNS/releases/tag/v1.1.0), [notes](../RELEASE-NOTES-1.1.0-EN.md)). |
| **1.2.0** | 2026-12-02 | Built-in Patcher (Antigravity / IDE / CLI), 22-profile catalog (10 + 12) & 3-tier failover, active conflict resolution & scoped `hosts` fallback, partial bridge, Windows 10 (1809+) support, verified GitHub Releases updater, P2-A/P2-B resolved, hardened ACL/CAS, refreshed 5-tab UI ([full changelog](../../CHANGELOG.md)). |

---

## Documentation

| Users | Developers & Auditors |
| --- | --- |
| [Русский README](../../README.md) | [Architecture & File Map (RU)](../ARCHITECTURE.md) |
| [Troubleshooting (EN)](TROUBLESHOOTING.md) · [RU](../TROUBLESHOOTING.md) | [Technical Guide (EN)](TECHNICAL.md) · [RU](../TECHNICAL.md) |
| [Changelog (RU)](../../CHANGELOG.md) | [Ownership Invariants & Bridge States](../../src/OWNERSHIP.md) |
| [Security Policy (RU)](../../SECURITY.md) | [CLI, Paths & Environment (RU)](../INTERFACES.md) |
| [Compatibility Identifiers](../COMPATIBILITY-IDENTIFIERS.md) | [Build (RU)](../BUILD.md) · [Testing (RU)](../TESTING.md) |
| [v1.1.0 Release Notes (EN)](../RELEASE-NOTES-1.1.0-EN.md) · [RU](../RELEASE-NOTES-1.1.0.md) | [Release Process (RU)](../RELEASING.md) · [Contributing](../../CONTRIBUTING.md) |
| [Attribution & Licenses](../ATTRIBUTION.md) | [Module Contracts: Assisted](../../src/ASSISTED.md) · [Catalog](../../src/CATALOG.md) · [Probes](../../src/SCENARIO-PROBES.md) |

---

## License and Links

- **License:** [MIT License](../../LICENSE). Provided as-is without warranty; the project does not control third-party DNS providers or external service availability.
- **Repository & Issues:** [GitHub](https://github.com/narechiyaprincess/Antigravity-Gemini-DNS) · [Report a bug](https://github.com/narechiyaprincess/Antigravity-Gemini-DNS/issues/new/choose) · [Security](../../SECURITY.md)
- **Project updates:** [Telegram — Sexelysium](https://t.me/sexelysium)
