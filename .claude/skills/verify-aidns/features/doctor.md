# Doctor (diagnostics)

Doctor checks the bridge layers (network, journal, NRPT rules, conflicts, provider, answers) and gives a readiness verdict. The user sees it in the app's diagnostics; the CLI prints the same JSON.

## Sub-features

- `doctor-layers`: per-layer level and first failed layer (`FirstFailedId`).
- `doctor-readiness`: `Readiness.State` (`Ready`, `Degraded`, …) and the `Missing` list.

## How to get to it (user POV)

- CLI: `AiDns --doctor`.
- WinForms UI: Diagnostics tab.

## Driving it with aidns-verify

Preconditions:

- `powershell -NoProfile -ExecutionPolicy Bypass -File .claude\skills\verify-aidns\aidns-verify.ps1 doctor` passes.

- **Run doctor.** Run `powershell -NoProfile -ExecutionPolicy Bypass -File .claude\skills\verify-aidns\aidns-verify.ps1 journey doctor`. PASS when `doctor.json` parses; record `Readiness.State` and `Verdict`.

## Gotchas

- Verdict strings are Russian, escaped as `\uXXXX` in JSON; read them via `ConvertFrom-Json`.
- Without a fresh in-app check, readiness is `Degraded` with reason `STALE_OR_CHANGE` and all six layers missing. That is a valid state, not a broken doctor.
- `--doctor` probes the network (resolvers), so it is not offline.
