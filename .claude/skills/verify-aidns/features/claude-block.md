# Claude never reaches Anthropic from a bad place

The promise behind the guard: when this PC, its VPN, its proxy or the bridge would show Anthropic a blocked or unknown country, nothing of Claude gets there, and AI DNS itself sends nothing there either. v2.3.3 broke this (every block failed); this page exists so that cannot ship again.

## Sub-features

- `block-engine`: every firewall step (`killswitch-*` in `src/app/Engine.ps1`) from every starting state, under StrictMode, with refused rules, without a VPN, and with no open moment while rules are swapped.
- `block-matrix`: 41,040 situations (country, VPN kind and country, bridge, DNS answer, proxy, API 403, lookup failed) from 6 starting states each, through the app's own `CheckCore`, `ClaudeLocationMonitor` and `GuardPlan`. Checks: never open from a bad place, no lock/unlock loop, a good path ends open, window and background guard decide alike.
- `block-change`: a VPN drop, a DNS slip or a stopped bridge reaches nothing before anyone checks.
- `block-own`: AI DNS's own requests to an Anthropic address are refused (`AnthropicRoute`), counted on a local listener.
- `block-gate`: `src/app/Build.ps1` publishes nothing when any of this fails.
- `block-live`: real Windows Firewall rules with a throwaway program.

## How to get to it (user POV)

- The user sees the result in Settings, "Location Guard" (`#guardLocState`) and `#guardFwState`; the log says `Claude guard: …`.
- Firewall: `wf.msc`, group `Claude DNS`: `KillSwitch-*` (Claude's programs), `LeakShield-DirectIPv4/6` (closed everywhere), `LeakShield-Vpn4/6-*` (closed except through the VPN).

## Driving it with aidns-verify

- **Everything offline.** Run `powershell -NoProfile -ExecutionPolicy Bypass -File .claude\skills\verify-aidns\aidns-verify.ps1 journey claude-block`. PASS needs `ENGINE_BLOCK … fail=0`, `BLOCK_TESTS_PASS` and `CLAUDE_BLOCK_GATE PASS`. Evidence: `claude-block.txt`, `block-engine.txt`, `block-matrix.txt`.
- **An older engine.** `src\tests\Engine.KillSwitch.Tests.ps1 -AppPath <folder with an Engine.ps1 and profiles.json>`: v2.3.3 must FAIL with `ClaudeExeCache`.
- **Real firewall.** `aidns-live-block.ps1` (see ../SKILL.md). Evidence: `live-block.txt`, ending in `no test rules left` and `DONE`.
- **After changing the guard**, break it on purpose in a copy of `src` (for example `Want` returning `Off` for a VPN) and confirm the matrix fails. A test that cannot fail proves nothing.

## Gotchas

- Never replace the simulation by a real request to Anthropic, and never weaken a check to make it pass.
- A new `.cs` file that opens connections fails the gate until it is reviewed and listed in `Engine.KillSwitch.Tests.ps1`.
- Not covered, by nature: a VPN or smart-DNS server that moves its exit to another country while connected is noticed at the next check (20–60 s). On a PC where AI DNS never ran, the first rule goes in after the first check.
- `block-live` proves the rules, not the running window: the window's own lock is seen only in the user's log.
