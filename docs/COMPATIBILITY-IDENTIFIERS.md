# Compatibility identifiers

The product is **Antigravity-Gemini DNS** (AGDNS). Earlier builds were published as *Antigravity DNS Unlocker* / *Antigravity DNS* (ProductName `AntigravityDnsUnlocker`; public `1.0.0` and earlier internal iterations). The display name, executable, assembly, project file, namespace, scripts, and documentation use the current name. The identifiers below deliberately keep their original values so upgrades and restoration recognize state created by earlier versions.

| Identifier | Value | Why it stays |
|---|---|---|
| Data folder (per user) | `%LocalAppData%\AntigravityDnsUnlocker\` | `settings.json`, `conflict-user-backup.json`, benchmark/operation history, `pending-*.json`, `updates\`, `patcher-pending\`, `last-update-error.log`. Upgrading preserves user choices without a fragile migration step. |
| Data folder (machine) | `%ProgramData%\AntigravityDnsUnlocker\` | Restore journal (`state.json`, `state.previous.json`), `conflict-backup.json`, `operation.lock`, operation receipts, `updates\` (elevated staging), and isolated Patcher vault (`patcher\`). Bridges created by older versions remain discoverable and restorable. |
| Protected elevated copy | `%ProgramFiles%\Antigravity-Gemini DNS\` | Protected executable copy and `startup.lock` used by the optional elevated logon task. |
| Autostart Run value | `HKCU\...\Run` → `AntigravityDnsUnlocker` | Recognizes and updates an older copy's autostart entry instead of creating duplicates. |
| Elevated logon task | `Antigravity-Gemini DNS Elevated Logon` (legacy: `AntigravityDnsUnlockerLogon`) | Owned scheduled task for optional elevated startup; foreign/unknown tasks are never modified. |
| Trust store | `HKCU\Software\AntigravityDnsUnlocker\ConnectionTrustV2` | Provider trust granted earlier carries over cleanly. |
| NRPT rule tags | `Comment = AgDns:<owner>`, `DisplayName = AgDns <owner>` | Ownership proof for rules already in Windows; restore removes only rules matching this tag and canonical fingerprint. |
| Scoped fallback hosts markers | `# AGDNS_ALT_HOSTS_BEGIN` .. `# AGDNS_ALT_HOSTS_END` | Isolates AGDNS fallback entries inside `%SystemRoot%\System32\drivers\etc\hosts` without touching user entries. |
| Config export schema | `agdns-config` (Version `1`) | Exported preference files remain compatible across `1.1.0` and `1.2.0` (`Ide`/`Cli` default to `Core` when importing legacy `1.1.0` files). |
| Window mutex / show event | `Local\AntigravityDnsUnlockerUI-…`, `…Show-…` | Internal single-instance coordination per executable copy. |
| Optional broker (experimental, excluded from Release) | service `AntigravityDnsBrokerV1`, pipe `AntigravityDnsUnlocker.Broker.v1`, `%ProgramData%\AntigravityDnsUnlocker\broker-v1` | Retained in contract tests so any historically installed test broker remains addressable for removal. |
| Previous-copy check | ProductName `AntigravityDnsUnlocker` accepted next to `Antigravity-Gemini DNS` | Recognizes earlier executable copies during autostart reconciliation. |
| Test-only names | `HKCU\Software\AgDnsTest`, `AGDNS_*` environment variables | Developer tooling; `AgDns` / `AGDNS` stands for **A**ntigravity-**G**emini **DNS**. |

In source code these values live in `AppIdentity` (`src/app/Program.cs`); `src/app/Engine.ps1` repeats the folder, Run value, and task names with a reference here.

## Upgrading between versions

- **`1.1.0 → 1.2.0`:** Disconnect any active bridge in `1.1.0`, confirm restoration, exit from the tray, and replace the EXE manually (`1.1.0` had no built-in updater). Settings, trust, autostart, and journal compatibility (`JC-1`) carry over automatically; `Antigravity IDE` and `CLI (agy)` inherit the previous `Antigravity` toggle.
- **Journal compatibility (`JC-1`):** `1.2.0` keeps Schema 2 `Phase`/`Ownership` values compatible with `1.1.0` (only additive `Generation` and `WriterVersion` fields are added, verified by `Journal.Compat.Tests.ps1`). If a newer version wrote an active journal, an older version refuses new `enable` (`JOURNAL_FROM_NEWER_VERSION`) while still allowing safe `restore`.
- **`1.0.0` note:** Schema 2 journals cannot be read by `1.0.x` (Schema 1 only). Always disconnect and confirm restoration before switching versions.
