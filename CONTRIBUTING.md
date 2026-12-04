# Contributing

Issues and pull requests may be written in Russian or English. For suspected security vulnerabilities, follow [SECURITY.md](SECURITY.md) instead of posting public details.

## Build and Verification

Requirements: Windows 10 (1809+) or Windows 11 x64, Windows PowerShell 5.1, the .NET SDK pinned in [global.json](global.json), NuGet access (or populated local runtime packs cache), and at least 10 GiB free space on build/temp drives. An interactive, non-elevated desktop is required for UI/DPI verification. The compiled app itself is self-contained and needs no separately installed .NET runtime.

Run from the repository root:

```powershell
# Fast offline check (test build, --self-test, static ownership/manifest/cleanup invariants)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\src\tools\test.ps1 -Mode FAST

# Full STANDARD offline gate (27 steps — matches GitHub Actions .github/workflows/build.yml)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\src\tools\test.ps1 -Mode STANDARD

# Release build alone
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\src\app\Build.ps1
```

Build output goes to `src\.work\build\AntigravityGeminiDns.exe`; logs and receipts stay under `src\.work\`. Pass `-Dotnet` or set `AGDNS_DOTNET` if the SDK is outside `PATH`. See [docs/BUILD.md](docs/BUILD.md) and [docs/TESTING.md](docs/TESTING.md) for all 4 test runner modes (`FAST`, `STANDARD`, `RELEASE`, `EXTENDED`), packaging, and field-testing boundaries.

Offline tests use synthetic responses, temporary files, loopback sockets, tripwire guards, and the disposable `HKCU:\Software\AgDnsTest` key (do not store personal data there). They verify that live Windows DNS policy, the ownership journal, and real autostart remain untouched. Never run live UAC mutations (`--enable`, `--restore`, `--resolve-conflicts`, `--integration`, or un-sandboxed `--patcher-apply`) in ordinary CI or without a dedicated test environment.

## Pull Requests

1. Start a focused branch from `main`; keep unrelated changes out.
2. Inspect existing invariants in [src/OWNERSHIP.md](src/OWNERSHIP.md) and [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md), make the smallest compatible change, and run the affected checks (`test.ps1 -Mode STANDARD` for engine, packaging, UI, or SDK changes).
3. Describe the problem, resulting behavior, exact commands/results, and any untested native scenarios in the PR. Include UI screenshots when relevant and keep Russian/English documentation synchronized.

Do not commit build outputs, ZIP archives, logs, local settings, credentials, internal session reports, or signing material. Do not weaken provider trust, certificate validation, ownership/CAS invariants, or licensing incidentally. This project intentionally has zero third-party `PackageReference` entries.
