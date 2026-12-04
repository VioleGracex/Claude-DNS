[Русский](../TECHNICAL.md) · [English](TECHNICAL.md)

# AGDNS 1.2.0 Technical Architecture and Internals

[README](README.md) · [Architecture & File Map (RU)](../ARCHITECTURE.md) · [Ownership Invariants](../../src/OWNERSHIP.md) · [CLI & Paths (RU)](../INTERFACES.md)

This document explains **how** Antigravity-Gemini DNS (AGDNS) 1.2.0 implements its network mechanism, DNS policy lifecycle, provider catalog, active conflict resolution, built-in patcher, diagnostics, and GitHub Releases updater. For the full file map and the 12 ownership invariants, see [ARCHITECTURE.md](../ARCHITECTURE.md) and [src/OWNERSHIP.md](../../src/OWNERSHIP.md).

---

## 1. DNS Policy Lifecycle and Network Mechanism

AGDNS strictly separates read-only observation from system mutation. The UI and unprivileged coordinator never write Windows DNS settings directly; the embedded PowerShell engine (`Engine.ps1`), invoked through UAC, is the sole DNS policy writer.

### 1.1. Preparation (`prepare`) and Context Binding

1. Without administrator privileges, AGDNS executes `Engine.ps1` in single-snapshot mode (`Get-Observation`) to capture `state.json`, local NRPT rules, effective NRPT policy, and DoH registrations at once.
2. Network probes run through a persistent read-only worker (`--network-worker --session`, managed by `NetworkLifetime.cs` with a job object and admission cap of 4) over the `EngineChannel.cs` JSON pipe, so `Engine.ps1` does not spawn extra EXE processes.
3. AGDNS computes `EvidenceContext.RouteContext` — the route-relevant projection for the exact prepared provider IP addresses (Windows egress interface index and gateways). `RouteWatcher.cs` (`iphlpapi!NotifyRouteChange2` with bounded burst coalescing) detects Wi-Fi/Ethernet switches and VPN route takeovers without false refusals from unrelated secondary adapters.
4. `PolicyCompiler` produces an immutable policy plan (mapping the 5 UI service toggles into `(EffectiveCore, Gemini, Google)` for `JC-1` journal compatibility). The user reviews the preview and grants provider trust before elevation.

### 1.2. Elevated Apply (`enable`)

The elevated child receives `--operation-id`, `--prepared-revision`, `--prepared-until-ms`, `--route-expected`, and `--not-after-ms`. Before any write occurs:

- the parent writes `pending-<id>.json` under `%LocalAppData%\AntigravityDnsUnlocker\`;
- the child verifies its on-disk image against the kernel-mapped binary (`CheckRunningImage`), verifies protected staging directory ACLs/reparse points and script SHA-256 (`ScriptStore`), opens `operation-<id>.json` with a held handle (`ReceiptHold`), and checks `--not-after-ms` (`ELEVATION_EXPIRED`);
- `Engine.ps1` acquires exclusive `operation.lock` (ACL restricted to `SYSTEM` + `Administrators`, failing closed with `OPERATION_LOCK_ACL_FAILED` if ACL hardening fails);
- under the lock, `Engine.ps1` **re-verifies** the provider (`Get-Network`), context revision, and expected route (`--route-expected`), refusing with `ASSISTED_PREVIEW_STALE` or `ASSISTED_PROVIDER_CHANGED` on drift;
- `Applying` is committed to `state.json` (temp → `Flush(true)` → compare-and-swap by SHA-256 and monotonic `Generation`) **before** any NRPT/DoH call;
- on **Windows 11**, owned NRPT rules (`Comment = AgDns:<owner>`, `DisplayName = AgDns <owner>`) and DoH registrations (`AllowFallbackToUdp=false`) are written; on **Windows 10 (1809+)** without native DoH cmdlets (`WindowsCapabilities.cs`), Plain DNS NRPT rules (`--plain`) are written;
- the DNS resolver cache is flushed (`ipconfig /flushdns`), effective policy is read back, and live Windows answers are verified. When the grant-invariant `PreparedIdentity` and fresh `ContextRevision` match, `Verify` accepts the apply receipt directly without re-running a redundant full `diagnose`.

### 1.3. Restoration and Rollback (`restore`)

- `Restore-State` runs a dry-run check first, proving ownership for every rule via `AgDns:<owner>`, journal name, and canonical field fingerprint (`Assert-OwnedRule`).
- Foreign, externally modified, and `Shared` DoH entries are retained; ambiguous `Pending` DoH records fail closed (`DOH_OWNERSHIP_UNCERTAIN`).
- After owned rules are removed, the DNS cache is flushed, `RestoreOnDisconnect` conflict backups (`conflict-backup.json` and `conflict-user-backup.json`) are rolled back, and `state.json` commits `Restored` (re-running restore is an idempotent no-op).
- If an elevated child times out or exits without a matching terminal receipt, `PendingElevation` blocks further connects until verified recovery (`Restore` or embedded `EmergencyRestore.ps1`).

---

## 2. Provider Catalog, Benchmarking, and Failover

Embedded [`src/app/profiles.json`](../../src/app/profiles.json) (`version: "2026.12.01.1"`) ships **22 active profiles**:

- **Primary pool (`reserve: false`, 10 profiles):** 5 standard (`dns.malw.link` [default], `dns.bezmezhau.com`, `free.pereval.top`, `dns.dagami.ru`, `luma.dagami.ru`) and 5 experimental (`dns.dns-ai.ru`, `cf.dns-ai.ru`, `eu.geohide.ru`, `dns.zapret.moe`, `doh.dagami.ru-2053`).
- **Reserve pool (`reserve: true`, 12 profiles):** 4 standard (`sync.bezmezhau.com`, `d.webshiftvpn.ru`, `dns.magicdns.ru`, `ad.dagami.ru`) and 8 experimental (`dns.commonnet.work`, `doh.dagami.ru`, `geohide.ru`, `dns.geohide.ru`, `us.geohide.ru`, `dns.wlrus.cfd`, `dns.astracat.ru`, `dns.astracat.network`).
- **Retired (`retired`, 2):** `xbox-dns.ru` and `dns.comss.one`. Their IDs are never reused; an active retired bridge remains visible and disconnectable.

**Benchmark (`Benchmark.cs`):** read-only RFC 8484 DoH queries and TLS handshakes (`CertRevocation` online check with 6-hour cache) to both providers and returned target IPs. Defaults: `Attempts = 6`, `RequestTimeoutMs = 2500`, `RetryTimeoutMs = 1200` for silent servers, `TotalBudgetMs = 10000`, `MaxParallel = 4`, measuring primary profiles before reserve profiles. Freshness window is **2 minutes** (`Benchmark.Fresh`), bound to catalog version and targets.

**3-tier failover (`Switch.cs`):** probes Top-3 from the latest fresh benchmark → remaining primary profiles (`!Reserve`) → reserve pool (`Reserve`), always preferring passing standard profiles over experimental ones.

---

## 3. Rule Coexistence, Conflict Resolution, and Scoped `hosts` Fallback

- **Safe coexistence:** unrelated NRPT rules, adapter DNS, broader parent rules (via Windows NRPT longest-match), and compatible third-party rules are preserved. Stale AGDNS leftovers under `Absent`/`Restored` journals are auto-cleaned (`AutoSafe`).
- **Adaptive partial bridge (`PARTIAL_BRIDGE_ACTIVE`):** when local third-party NRPT rules overlap only part of the scope, AGDNS can connect the remaining targets, display skipped domains, and offer a full upgrade once the conflict clears.
- **Active conflict resolution (`ConflictResolver.cs`):** scans 9 layers (`Nrpt`, `Hosts`, `Doh`, `Port53`, `Firewall`, `Zapret`, `Vpn`, `Proxy`, `Routing`), classifying items as `Info`, `AutoSafe`, `Blocking`, or `HardPolicy`. Explicit third-party outbound Firewall Block rules and GPO/VPN kill switches (`HardPolicy`) are never disabled. For `DefaultOutboundAction=Block` on active profiles, scoped Allow rules can be added (port 443 for DoH; UDP/TCP 53 for `Dnscache` in Plain DNS mode). Backups are stored in `conflict-backup.json` / `conflict-user-backup.json`; rollback checks for external drift (`DOH_CHANGED_INDEPENDENTLY` / `NRPT_CONFLICT`) before touching third-party state.
- **Scoped `hosts` fallback (`ALT_HOSTS_ACTIVE`):** used when NRPT is blocked by GPO or a strict VPN kill switch, or automatically on Windows 10 if Plain DNS / port 53 fails. Resolves selected exact hosts via DoH, validates TLS to the returned IP, and writes only inside `# AGDNS_ALT_HOSTS_BEGIN..END` in `%SystemRoot%\System32\drivers\etc\hosts` without modifying `state.json` or unrelated user lines.

---

## 4. Built-in Client Patcher (`Patcher*.cs`)

Completely isolated from the DNS bridge (separate lock, CAS journal, vault, and receipts):

- **Targets & built-in rules (`PatcherSpec.cs`):**
  1. `antigravity-ls-region-x64` — fixed-length binary patch in `resources\bin\language_server.exe` (x64).
  2. `antigravity-ide-region-js` — regex text replacement in `resources\app\out\main.js` with Electron JS cache cleanup.
  3. `agy-cli-eligibility-x64` — fixed-length binary patch in `agy.exe` (x64).
- **Protected storage:** `%ProgramData%\AntigravityDnsUnlocker\patcher\` (`patcher-journal.json` with CAS + `Generation`, `patcher.lock`, SHA-256 `backups\`, `receipts\`) and per-user UAC latch `%LocalAppData%\AntigravityDnsUnlocker\patcher-pending\`.
- **Guards:** reparse-point rejection via `FILE_FLAG_OPEN_REPARSE_POINT`, hard ban on auth-bypass markers (`hasValidAuth`, `isChannelChanged` → `AUTH_BYPASS_RULE_FORBIDDEN`), fail-closed `NoVerifiedRuleForBuild` on unrecognized builds, and explicit Authenticode signature status reporting (`InvalidOrTampered` when signed third-party binaries are patched).

---

## 5. Diagnostics and GitHub Releases Updater

- **10-Layer Doctor (`Doctor.cs`, `Interference.cs`):** deterministically evaluates `network`, `journal`, `rules`, `conflicts`, `port53`, `provider`, `answers`, `tls`, `vpn`, and `browser`, binding observations to `ContextRevision` and expiry. Logs automatically redact credentials/tokens; support reports always open in an editable preview.
- **GitHub Releases Updater (`UpdateChecker.cs`, active `1.2.0 → 1.2.1+`):** checks `api.github.com/repos/narechiyaprincess/Antigravity-Gemini-DNS/releases/latest` (SemVer with numeric prerelease comparison), downloads over HTTPS:443 with a strict GitHub host redirect allowlist, requires SHA-256 (`SHA256SUMS.txt` or API `digest`), guards against Zip Slip, verifies PE32+ x64 and `--version`, uses `%ProgramData%\AntigravityDnsUnlocker\updates` when elevated (closing TOCTOU), swaps atomically via `--apply-update` with PID start-time guard (`--update-parent-start`), detects immediate crashes (`1500 ms`), retries rollback (`15 × 300 ms`), logs errors to `last-update-error.log`, and cleans staging via `--post-update-cleanup`.

---

## 6. Verification and Compatibility Boundaries

- **Automated offline gate:** `test.ps1 -Mode STANDARD` (27 steps), `SELF_TEST` (3384 checks), `ALL_CONTRACTS` (858 checks), `ENGINE_PS` (734 tripwire-guarded checks + `JC-1` journal compatibility), `CONFLICT_RESOLUTION` (73 checks), `E2E_OFFLINE` (437/437, `HostUnchanged=true`), RU/EN 96–192 DPI & `--ui-stress`, deterministic Release builds, and read-only native CLI checks on Windows 11 x64.
- **Boundaries:** offline suites do not substitute for interactive UAC acceptance on a live system, physical Windows 10 field testing, or authenticated account checks against Google/Antigravity servers. The test stand (`OfflineTests*`, `UiSurfaceCheck*`) and experimental broker (`Broker*`, [src/BROKER.md](../../src/BROKER.md)) are stripped from Release EXE (`exit 3`). See also [src/ASSISTED.md](../../src/ASSISTED.md), [src/CATALOG.md](../../src/CATALOG.md), [src/SCENARIO-PROBES.md](../../src/SCENARIO-PROBES.md), and [docs/BUILD.md](../BUILD.md).
