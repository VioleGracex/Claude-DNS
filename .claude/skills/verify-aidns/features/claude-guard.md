# Claude guard (Anthropic block rule)

When the guard is on, Claude Desktop/CLI must never reach Anthropic from an unsafe path. Since v2.2.1 the app stays open: Windows Firewall rules block Claude's connections. Since v2.2.0 the rules persist while AI DNS is closed.

## Sub-features

- `guard-killswitch`: bad or unverified location means `CLAUDEDNS-KillSwitch-<hash>` block rules, one per Claude exe (all `claude-code` versions included).
- `guard-leakshield`: with the bridge, or whenever this PC's own country is blocked or unknown, `CLAUDEDNS-LeakShield-DirectIPv4/6` close direct traffic (plus per-exe QUIC UDP/443). With a VPN from an allowed country, `LeakShield-Vpn4/6-*` close it on every other adapter.
- `guard-truth`: the UI shows the real firewall state, never just the setting.
- `guard-no-close`: Claude is not closed; open IPv4 connections are reset by the engine.

## How to get to it (user POV)

- WebView2 UI: Settings view (`setView('settings')`), panel "Safety, Proxy & Window Behavior", button `#settingsGuardBtn` ("Add/Remove Block Rule"), status line `#guardFwState`.
- WinForms UI: Settings, toggle "Block Claude without bridge" (`tgGuard`); Bridge tab button "Anthropic Block: ON/armed/NO RULE/OFF" (`elKillSwitchBtn`).
- Firewall: `wf.msc`, group `Claude DNS`.

## Driving it with aidns-verify

Preconditions:

- `powershell -NoProfile -ExecutionPolicy Bypass -File .claude\skills\verify-aidns\aidns-verify.ps1 doctor` passes, including `status-matches-firewall`.

- **Evaluate.** Run `powershell -NoProfile -ExecutionPolicy Bypass -File .claude\skills\verify-aidns\aidns-verify.ps1 journey claude-guard`. With the bridge active, both `DirectIPv4` and `DirectIPv6` must be on. With the bridge off, one of: direct traffic closed, closed except through the VPN, Claude locked; none only when this PC's own address is in an allowed country. Evidence: `firewall.txt`, `status.json`, `settings-guard.json`, `log-claude-guard.txt`.
- **UI truth.** `powershell -NoProfile -ExecutionPolicy Bypass -File .claude\skills\verify-aidns\aidns-verify.ps1 shot` with the Settings view open (ask the user to open it). `#guardFwState` must read "Firewall: Claude blocked ✓" iff KillSwitch rules exist; it must read "open (bridge + location verified ✓)" when the bridge is active.
- **Claude stays open.** Note Claude PIDs before (`Get-Process claude`) and after a guard event; the same PIDs must survive.

## Gotchas

- Lock and unlock require UAC. A declined prompt shows "Firewall rule MISSING"; that is a correct UI, not a pass of the block.
- `killswitch-lock` = lock + shield; `killswitch-unlock` removes only the lock; `killswitch-shield`/`-vpnshield`/`-unshield` set only the shield and never touch the lock (since v2.3.5; in v2.3.4 `shield` also unlocked).
- A Claude exe installed after the lock is uncovered until AI DNS re-locks (it checks every 2 min while running).
