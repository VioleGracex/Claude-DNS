# Profile catalog

The built-in catalog of DoH/smart-DNS providers and the target domains routed through the bridge.

## Sub-features

- `profiles-list`: profiles with ids, templates and servers.
- `profiles-targets`: the routed target domains (Claude/Anthropic, Gemini, Google).

## How to get to it (user POV)

- WebView2 UI: profile picker (`profile:select` / `profile:use`), Benchmark view (`setView('bench')`).
- CLI: `AiDns --profiles-list`.

## Driving it with aidns-verify

Preconditions:

- `powershell -NoProfile -ExecutionPolicy Bypass -File .claude\skills\verify-aidns\aidns-verify.ps1 doctor` passes.

- **List.** Run `powershell -NoProfile -ExecutionPolicy Bypass -File .claude\skills\verify-aidns\aidns-verify.ps1 journey profiles`. PASS when at least one profile and at least one target exist. Evidence: `profiles.json`.
- **Cross-check.** The active `ProfileName` in `status.json` must appear in `profiles.json`.

## Gotchas

- The catalog is embedded at build time (`src/app/profiles.json`). Verify against the exe you built, not the user's older copy.
