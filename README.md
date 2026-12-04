# Claude DNS (`ClaudeDns.exe`)

Portable Windows 10 (1809+) / Windows 11 x64 selective DNS/DoH bridge for **Claude CLI (Claude Code)**, **Claude Desktop**, and **Anthropic/Claude browser services**.

Adapted from [`narechiyaprincess/Antigravity-Gemini-DNS`](https://github.com/narechiyaprincess/Antigravity-Gemini-DNS), retargeted to **.NET 9.0**, stripped of the Antigravity-only binary patcher, and **100% isolated** so it can run side-by-side with `AntigravityGeminiDns.exe` without state or NRPT rule collisions.

---

## Supported Services & Target Domains

Configured in [`src/app/profiles.json`](src/app/profiles.json):

| UI Toggle | CLI Flag | Target Domains / NRPT Namespaces | Purpose |
| --- | --- | --- | --- |
| **Claude CLI** *(default: ON)* | `--cli` / `--claude-cli` | `api.anthropic.com`, `platform.claude.com`, `console.anthropic.com`, `claude.ai` | Claude Code CLI inference API, OAuth login, Console token exchange |
| **Claude Desktop** *(default: ON)* | `--desktop` / `--claude-desktop` | `claude.com`, `sso.claude.com`, `downloads.claude.ai`, `assets-proxy.anthropic.com` | Claude Desktop sign-in, SSO, auto-updates, static UI assets |
| **Browser** *(default: OFF)* | `--browser` | `.anthropic.com`, `.claude.ai`, `.claude.com`, `.claudeusercontent.com` | Browser access and Claude Artifacts (`*.claudeusercontent.com`) |

---

## Side-by-Side Isolation

All identifiers are isolated from `Antigravity-Gemini-DNS`:

- **User data:** `%LocalAppData%\ClaudeDnsBridge\`
- **Machine state & journal:** `%ProgramData%\ClaudeDnsBridge\`
- **Protected elevated copy:** `%ProgramFiles%\Claude DNS\ClaudeDns.exe`
- **NRPT ownership tags:** `Comment = ClaudeDns:<owner>`, `DisplayName = ClaudeDns <owner>`
- **AltHosts fallback markers:** `# CLAUDEDNS_ALT_HOSTS_BEGIN` .. `# CLAUDEDNS_ALT_HOSTS_END`
- **Firewall rule group:** `Claude DNS` (`CLAUDEDNS-Compat-*`)
- **Autostart Run / Task:** `ClaudeDnsBridge` / `Claude DNS Elevated Logon`
- **Config export schema:** `claudedns-config`
- **Upstream auto-updater:** disabled so upstream Gemini releases never overwrite `ClaudeDns.exe`.

---

## Build from Source

Requires Windows 10/11 x64, Windows PowerShell 5.1, and **.NET 9.0 SDK** (`9.0.300+`).

```powershell
# Build Release portable single-file EXE
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\src\app\Build.ps1

# Verify version & embedded script SHA-256 integrity
.\src\.work\build\ClaudeDns.exe --version
.\src\.work\build\ClaudeDns.exe --verify-scripts

# Read-only diagnostics & live DoH/TLS benchmark against Claude domains
.\src\.work\build\ClaudeDns.exe --profiles-list
.\src\.work\build\ClaudeDns.exe --doctor
.\src\.work\build\ClaudeDns.exe --benchmark --no-history
```

The portable executable is built to `src\.work\build\ClaudeDns.exe`.
