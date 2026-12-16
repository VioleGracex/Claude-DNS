---
name: verify-aidns
description: Verify AI DNS (the Claude-DNS repo's Windows DNS bridge + Claude guard) against the real machine without touching the user's running AI DNS. Drives the real AiDns exe through read-only CLI commands, reads engine status, Windows Firewall rules, settings and logs, and captures the live window read-only. Use after changing the bridge, the Claude guard/kill-switch, the location guard, Doctor or the profile catalog, or whenever you must prove what AI DNS is actually doing on this PC.
---

# Verify AI DNS (read-only, user instance protected)

AI DNS is a Windows tray app (`AiDns-v<version>.exe`, .NET 9 WinForms + WebView2 UI in `src/app/ui/index.html`) with a PowerShell engine (`src/app/Engine.ps1`) that changes NRPT/DoH and Windows Firewall. The user runs their own copy all the time (for example `E:\AiDns-v2.2.1.exe` in the tray).

## Hard rules (read before doing anything)

1. **Never start the AI DNS window.** Running any `AiDns*.exe` *without arguments* kills every other `AiDns*` process (`src/app/Program.cs`, the "Single-instance across all versions" block). That closes the user's AI DNS. Only run the exe with an allow-listed CLI flag. The helper enforces this.
2. **Never close, restart, focus, click or type into the user's AI DNS window.** Do not send its show event or open it from the tray. Observation only: logs, status, firewall, `PrintWindow` capture.
3. **No mutations.** `--enable`, `--restore`, `--killswitch-*`, `--resolve-*`, `--patcher-apply`, `--patcher-restore`, adapter DNS, zapret: these change system networking and need UAC. They are out of scope unless the user explicitly asks; then the user performs them in their own instance and you only observe.
4. **There is no isolated second instance.** Settings, logs and journals live in `%LOCALAPPDATA%\ClaudeDnsBridge` for every copy. `Environment.GetFolderPath` ignores env overrides, so a data dir cannot be redirected. `--catalog-local-ui` avoids the kill but still shares settings and runs its own guard timer, which can request UAC and add firewall rules. Do not use it for verification.
5. A CLI `--status`/`--doctor` run overwrites `last-operation.json`. The helper backs it up and restores it.

## Launch (build the CLI exe; nothing stays running)

There is no server. "Launch" means build the exe once; each check is a short CLI process that exits.

```powershell
$env:AGDNS_MIN_FREE_GB='3'   # Build.ps1 refuses below 10 GB free by default
powershell -NoProfile -ExecutionPolicy Bypass -File src\app\Build.ps1
```

Ready when it prints `Published E:\Claude-DNS\src\.work\build\AiDns-v<version>.exe`. The version comes from `<Version>` in `src/app/ClaudeDns.csproj`. Teardown: none; the CLI processes exit by themselves, and the helper kills only a PID it started if that PID times out.

If you only need to inspect the machine (not your change), skip the build: the helper falls back to the running instance's exe for read-only CLI calls.

## Doctor (run first, and whenever anything looks off)

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .claude\skills\verify-aidns\aidns-verify.ps1 doctor
```

It checks and records:

- the repo;
- the CLI exe and its version against the source `<Version>`;
- every running `AiDns*` instance (PID, path, window visible or tray), which are protected;
- engine status (`--status`), the `Claude DNS` firewall group, guard settings and today's log;
- that engine `KillSwitchActive` matches the real firewall rules.

It always ends with `user-instance-untouched` for each protected PID. The exit code is 0 only if every check passed. If `user-instance-untouched` ever FAILs, stop and tell the user.

Worth driving when: `cli-exe` reports the version you built, and `cli-status` passes. A `--preflight` of `WMI_NOT_RESPONDING` only blocks mutations, not reads.

## Drive

All driving goes through the helper (`.claude/skills/verify-aidns/aidns-verify.ps1`, Windows PowerShell 5.1):

| Command | What it does |
|---|---|
| `doctor` | the instance check above |
| `status` | `AiDns --status`: Engine.ps1 read-only status JSON (`State`, `Active`, `ProfileName`, `KillSwitchActive`, `LeakShieldActive`, `Rules`) |
| `firewall` | `Get-NetFirewallRule -Group 'Claude DNS'` (rules `CLAUDEDNS-KillSwitch-*` = Claude blocked, `CLAUDEDNS-LeakShield-*` = direct Anthropic IPs + QUIC blocked) |
| `settings` | guard keys from `settings.json` only (`GuardClaude`, `GuardLocation`, `BlockedCountries`, `Profile`, languages). Never copies `TgProxySecret` |
| `log -Pattern <regex> -Tail <n>` | today's `logs\aidns-YYYY-MM-DD.log`, filtered |
| `diag` | `AiDns --doctor` JSON (layers, readiness) |
| `profiles` | `AiDns --profiles-list` (catalog, targets) |
| `shot` | `PrintWindow` capture of the user's AI DNS window. It works only if the window is already visible; if it is in the tray, ask the user to show it. Never open it yourself |
| `journey <name>` | one feature journey from `features/` |
| `all` | doctor + every journey + shot |

Options: `-Exe <path>` picks the CLI exe (default: newest `src\.work\build\AiDns-v*.exe`). `-Out <dir>` sets the evidence folder.

Allow-listed CLI flags (anything else is refused): `--version --status --doctor --profiles-list --codes-list --verify-scripts --preflight`.

Logic that only runs inside the app (location verdicts, guard decisions) is covered offline by the test stand:

```powershell
# the test csproj targets net10; with only the .NET 9 SDK, build a net9 copy (delete it after)
cd src\tests; (Get-Content AntigravityGeminiDns.Tests.csproj) -replace 'net10.0-windows','net9.0-windows' | Set-Content _tmp9.Tests.csproj
& "$env:USERPROFILE\.dotnet\dotnet.exe" build _tmp9.Tests.csproj -c Release -o $env:TEMP\aidns-tests -p:NoWarn=WFO1000; Remove-Item _tmp9.Tests.csproj
& $env:TEMP\aidns-tests\AntigravityGeminiDns.exe --self-test
```

`--self-test` stops at the first FAIL. On 2026-12-16 `persistent DNS conflict opens refreshed details and performs no mutation` already fails on unmodified HEAD, so a run ending there is the baseline, not your regression. The self-test does not start a real window, so it does not kill the user's instance.

## Evidence

- Default location: `E:\Claude-DNS\.work\verify\<yyyyMMdd-HHmmss>\` (`.work` is git-ignored). Every command writes its raw artifact there (`status.json`, `firewall.txt`, `settings-guard.json`, `log-*.txt`, `doctor.json`, `profiles.json`, `window.png`) plus `summary-<command>[-<journey>].json` with every check.
- Proof standard:
  - Use the real exe and the real engine, not test setters.
  - Pair the state with its side effect: the engine's `KillSwitchActive`/`LeakShieldActive` must agree with the actual firewall rules, and the UI label with both.
  - For guard behavior, cite the running instance's own log lines (`Location guard: …`, `Claude guard: …`) with timestamps.
  - A "dry" command is not trusted by name: `--status` writes `last-operation.json` (restored by the helper), and `--doctor` probes the network.
- If you verify a change, run the journey before *and* after (or against the old and new exe with `-Exe`) so the evidence shows the difference.

## Cleanup

Nothing to tear down: no server, no second window, no system change. The helper kills only a CLI PID it started that hit its timeout. Delete `_tmp9.Tests.csproj` if you built the test stand. Keep `.work\verify\…`; that is the proof. Never `Stop-Process -Name AiDns*`.

## Feature map

See `features/README.md`. Drive every entry point a feature lists. If a journey cannot reach its precondition (for example the bridge is off, so no location verdict exists), report that as the result and its reason, not a pass.

## Known gaps

- The WebView2 UI cannot be driven (clicked) without starting a second window, which would close the user's AI DNS. UI evidence = `shot` of the user's visible window + state JSON. Ask the user to click if a UI interaction must be proven.
- Mutating flows (bridge on/off, block rule toggle, patcher apply) are unverified by this skill unless the user performs them while you observe with `status`/`firewall`/`log`.
