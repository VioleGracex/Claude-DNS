# Location guard

With or without the bridge, AI DNS first asks Cloudflare where this PC (and the system proxy) is. Only over a way that is not known to be bad it then asks Anthropic's edge which IP/country it sees (Cloudflare `/cdn-cgi/trace` on claude.ai/api/console + an unauthenticated `api.anthropic.com/v1/models` gate). A Claude name that points straight at Anthropic from a blocked or unknown country blocks without sending anything. A check that cannot run is "OK (unconfirmed)", which allows Claude only with the bridge.

## Sub-features

- `loc-verdict` logs `Location guard: OK|BLOCKED · Anthropic sees <CC> (<ip>) · local <CC> (<ip>)`.
- `loc-block` covers: blocked country, local/CGNAT IP, Tor, real IP exposed, own country unknown, API 403. Any of these means the firewall lock.
- `loc-countries` is the editable `BlockedCountries` list (the user's extras; Anthropic's 15 unsupported countries are always blocked).
- `loc-ask-order`: Anthropic is never contacted from a bad place. Proven by [claude-block](claude-block.md).

## How to get to it (user POV)

- WebView2 UI: Settings view, "Location Guard (what Anthropic sees)", toggle `#tgGuardLocation`, status `#guardLocState`, list `#guardCountries` + Save.
- WinForms UI: Settings, toggle "Block Claude on a bad location" (`tgGeo`), row "Blocked countries: N" (`geoRow`) with the last verdict.

## Driving it with aidns-verify

Preconditions:

- `powershell -NoProfile -ExecutionPolicy Bypass -File .claude\skills\verify-aidns\aidns-verify.ps1 doctor` passes. `GuardLocation=true`.

- **Latest verdict.** Run `powershell -NoProfile -ExecutionPolicy Bypass -File .claude\skills\verify-aidns\aidns-verify.ps1 journey location-guard`. PASS when the user's instance logged a verdict today. Evidence: `log-location-guard.txt`.
- **Consistency.** An `OK` verdict must coincide with KillSwitch=0 in `firewall.txt`; a `BLOCKED` verdict with KillSwitch>0 (unless the log says the lock was declined).
- **Decision logic.** Run the `claude-block` journey and cite `block-matrix.txt`.

## Gotchas

- Before v2.2.1, "location not verified yet" closed Claude on every network change. A log line `Claude guard: closed … location not verified yet` from that era is not a current regression.
- Verdicts are logged only on change, so today's log can be empty while the guard works. Report "no verdict today", not a failure of the guard.
- Do not run your own probes against Anthropic from the real IP while the bridge is off; that is exactly what the guard prevents.
