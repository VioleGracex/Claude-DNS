# DNS bridge status

The bridge routes Claude/Anthropic and Google AI domains through a DoH resolver using NRPT rules. The user sees it as the master switch and the active profile; the engine reports the same state.

## Sub-features

- `bridge-state` reports `State` (`DNS active`, `Partial active`, `Not configured`, …) and `Active`.
- `bridge-profile` reports the active `ProfileName`/`Resolver` and NRPT `Rules`.
- `bridge-ui` shows the same state on the master switch.

## How to get to it (user POV)

- WebView2 UI: the header master switch `#masterBtn` with label `#masterLabel` ("Bridge Off" / on), and `Apply Routes` (`#applyBtn`).
- WinForms UI: the Bridge tab status title.
- CLI: `AiDns --status`.

## Driving it with aidns-verify

Preconditions:

- `powershell -NoProfile -ExecutionPolicy Bypass -File .claude\skills\verify-aidns\aidns-verify.ps1 doctor` passes.

- **Read state.** Run `powershell -NoProfile -ExecutionPolicy Bypass -File .claude\skills\verify-aidns\aidns-verify.ps1 journey bridge-status`. PASS when `State` is set and `Active` equals `State in (DNS active, Partial active)`. Evidence: `status.json`.
- **Cross-check UI.** If the user's window is visible, run `powershell -NoProfile -ExecutionPolicy Bypass -File .claude\skills\verify-aidns\aidns-verify.ps1 shot`; `window.png` must show the master switch matching `Active`.
- **Change (user only).** To verify on/off, ask the user to flip `#masterBtn`; rerun the journey after their UAC approval and compare the two `status.json` files.

## Gotchas

- `--preflight` can report `WMI_NOT_RESPONDING`; that blocks mutations only. Status still works.
- `Code: DNS_CONFIGURED_APPLICATION_NOT_TESTED` is normal for an active bridge; it does not mean failure.
- `--status` rewrites `last-operation.json`; the helper restores it. Do not call the exe directly without restoring it.
