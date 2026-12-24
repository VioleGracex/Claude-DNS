# AI DNS verification map

The maintained source for verifying AI DNS's user-facing behavior on a real Windows PC. Read this index, then use the matching feature file as the recipe. Every recipe is read-only: the user's running AI DNS is never closed, clicked or reconfigured.

## Baseline preconditions

- Run from the repo root `E:\Claude-DNS`.
- A CLI exe exists: newest `src\.work\build\AiDns-v*.exe` (build with `src\app\Build.ps1`, see ../SKILL.md), or the user's running exe.
- `powershell -NoProfile -ExecutionPolicy Bypass -File .claude\skills\verify-aidns\aidns-verify.ps1 doctor` exits 0 and lists every running `AiDns*` PID as protected.
- Never contact Anthropic to test the guard; use `claude-block`.
- Never run an `AiDns*.exe` without arguments (that closes the user's instance).

## Driving conventions

- All commands go through `powershell -NoProfile -ExecutionPolicy Bypass -File .claude\skills\verify-aidns\aidns-verify.ps1 <command>`. The helper refuses non-allow-listed CLI flags.
- UI is observed, never driven: state JSON + `shot` (only when the user's window is already visible). UI handles below are for reading the capture and for asking the user to act: WebView2 ids from `src/app/ui/index.html`, WinForms names from `src/app/MainForm*.cs`.
- Mutating steps (bridge on/off, Add/Remove Block Rule) are performed by the user on request; you observe before and after.

## Proof and skip reporting

- Each run writes to `.work\verify\<stamp>` with `summary.json`; quote the files you rely on.
- Pair state with side effect: engine status vs firewall rules vs settings vs log lines.
- Every run ends with `user-instance-untouched: PASS`; without it the run is invalid.
- If a precondition is missing (bridge off, no verdict logged today), report the journey as not reachable with that reason, not as a pass.

## Features

| ID | File | Journey |
|---|---|---|
| claude-block | [claude-block.md](claude-block.md) | `powershell -NoProfile -ExecutionPolicy Bypass -File .claude\skills\verify-aidns\aidns-verify.ps1 journey claude-block` |
| bridge-status | [bridge-status.md](bridge-status.md) | `powershell -NoProfile -ExecutionPolicy Bypass -File .claude\skills\verify-aidns\aidns-verify.ps1 journey bridge-status` |
| claude-guard | [claude-guard.md](claude-guard.md) | `powershell -NoProfile -ExecutionPolicy Bypass -File .claude\skills\verify-aidns\aidns-verify.ps1 journey claude-guard` |
| location-guard | [location-guard.md](location-guard.md) | `powershell -NoProfile -ExecutionPolicy Bypass -File .claude\skills\verify-aidns\aidns-verify.ps1 journey location-guard` |
| doctor | [doctor.md](doctor.md) | `powershell -NoProfile -ExecutionPolicy Bypass -File .claude\skills\verify-aidns\aidns-verify.ps1 journey doctor` |
| profiles | [profiles.md](profiles.md) | `powershell -NoProfile -ExecutionPolicy Bypass -File .claude\skills\verify-aidns\aidns-verify.ps1 journey profiles` |

Not yet mapped: Flush DNS (`net:flush`), Reopen as admin (`.reopen-admin`), Telegram proxy (`tg` view), adapter DNS (`adns`), direct apps (`direct`), patcher, zapret, benchmark. Add files here when you verify them.
