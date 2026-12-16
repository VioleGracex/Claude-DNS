# Location guard

While the bridge is active, the running AI DNS asks Anthropic's edge which IP/country it sees (Cloudflare `/cdn-cgi/trace` on claude.ai/api/console + an unauthenticated `api.anthropic.com/v1/models` gate). It blocks Claude only on positive evidence. A check that cannot run is "OK (unconfirmed)".

## Sub-features

- `loc-verdict` logs `Location guard: OK|BLOCKED · Anthropic sees <CC> (<ip>) · local <CC> (<ip>)`.
- `loc-block` covers: blocked country, local/CGNAT IP, Tor, hosts that disagree, real IP exposed, API 403. Any of these means the firewall lock.
- `loc-countries` is the editable `BlockedCountries` list (default 20 ISO codes).
- `loc-no-probe-when-off`: Anthropic is never contacted while the bridge is down.

## How to get to it (user POV)

- WebView2 UI: Settings view, "Location Guard (what Anthropic sees)", toggle `#tgGuardLocation`, status `#guardLocState`, list `#guardCountries` + Save.
- WinForms UI: Settings, toggle "Block Claude on a bad location" (`tgGeo`), row "Blocked countries: N" (`geoRow`) with the last verdict.

## Driving it with aidns-verify

Preconditions:

- `powershell -NoProfile -ExecutionPolicy Bypass -File .claude\skills\verify-aidns\aidns-verify.ps1 doctor` passes. Bridge active (`status.json` `Active=true`), `GuardLocation=true`.

- **Latest verdict.** Run `powershell -NoProfile -ExecutionPolicy Bypass -File .claude\skills\verify-aidns\aidns-verify.ps1 journey location-guard`. PASS when the user's instance logged a verdict today. Evidence: `log-location-guard.txt`.
- **Consistency.** An `OK` verdict must coincide with KillSwitch=0 in `firewall.txt`; a `BLOCKED` verdict with KillSwitch>0 (unless the log says the lock was declined).
- **Decision logic.** Run the test stand `--self-test` (see ../SKILL.md) and cite the 15 `PASS location…` lines.

## Gotchas

- Before v2.2.1, "location not verified yet" closed Claude on every network change. A log line `Claude guard: closed … location not verified yet` from that era is not a current regression.
- Verdicts are logged only on change, so today's log can be empty while the guard works. Report "no verdict today", not a failure of the guard.
- Do not run your own probes against Anthropic from the real IP while the bridge is off; that is exactly what the guard prevents.
