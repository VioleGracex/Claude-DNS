[Русский](../TROUBLESHOOTING.md) · [English](TROUBLESHOOTING.md)

# Troubleshooting AGDNS 1.2.0

[README](README.md) · [Technical Guide](TECHNICAL.md) · [Report a bug](https://github.com/narechiyaprincess/Antigravity-Gemini-DNS/issues/new/choose)

---

## 1. The App Does Not Start or the Bridge Fails to Connect

- **Check requirements:** Windows 11 x64 or Windows 10 x64 build **17763 (1809)**+, Windows PowerShell 5.1, working CIM/WMI, and a running `Dnscache` (DNS Client) service. No separate .NET runtime is needed.
- **Administrator rights (UAC):** connecting, disconnecting, and resolving system conflicts require UAC. On `UAC_CANCELLED` or `ELEVATION_EXPIRED` (if the UAC prompt was approved after the deadline), nothing is written — simply retry.
- **`WMI_NOT_RESPONDING`:** CIM/WMI preflight did not respond, so no mutation started. Check the Windows `Winmgmt` service and retry.
- **`DNS_SERVICE_STOPPED`:** the Windows DNS Client service (`Dnscache`) is stopped; NRPT rules require it. Start `Dnscache` and retry.
- **Windows 10 and `DOH_UNSUPPORTED_BY_OS`:** native OS DoH cmdlets do not exist on Windows 10. AGDNS 1.2.0 handles this automatically by switching to Plain DNS over NRPT and cascading to scoped `hosts` mode (`DoH + TLS`) if port 53 is unavailable. If `NRPT_UNSUPPORTED_BY_OS` appears, verify that the `DnsClient` module is available in Windows PowerShell 5.1.
- **`OPERATION_LOCK_ACL_FAILED`:** failed to harden `operation.lock` ACL to `SYSTEM` + `Administrators` only. Do not loosen `%ProgramData%\AntigravityDnsUnlocker` permissions manually; check antivirus or `%ProgramData%` policies.

---

## 2. Providers Fail Measurement

1. Open **Test**, run **Test** on your current network, and inspect errors in **Logs**. Availability depends on your ISP and current network conditions.
2. If all 10 primary profiles fail, expand **Reserve pool (12)** and test the reserve providers.
3. Experimental profiles are never auto-selected until a fresh benchmark marks them **Works**.
4. Never disable TLS validation or install untrusted root certificates. If a provider fails TLS, pick another working profile.
5. To probe a custom HTTPS DoH URL (hostname, not IP literal), use the CLI:
   ```powershell
   .\AntigravityGeminiDns.exe --network --template "https://example.org/dns-query" --servers "203.0.113.10" | Out-Host
   ```

---

## 3. Network Conflicts: VPN, Zapret, Firewall, GPO, Proxy, Browser

Run **Diagnostics** (Doctor) or click **Resolve…** when a conflict banner appears on **Bridge**:

- **`NRPT_CONFLICT` / `AG_UNLOCKER_NRPT_V2` (`ag_dns.exe`):** third-party NRPT rules or another unlocker overlap the target domains. Use **Resolve…** to back them up (`conflict-backup.json`) and remove them temporarily (rolled back automatically on disconnect), or use the adaptive **Bridge partially connected** mode (`PARTIAL_BRIDGE_ACTIVE`) for non-overlapping targets.
- **`NRPT_GPO_CONFLICT` / `VPN_KILLSWITCH_BLOCKING` (AmneziaVPN, etc.):** domain Group Policy or a strict VPN kill switch overrides local NRPT (`HardPolicy`) and is never disabled by AGDNS. Use the offered scoped **`hosts`** fallback (`ALT_HOSTS_ACTIVE`, `# AGDNS_ALT_HOSTS_BEGIN..END`) or configure split tunneling in your VPN client.
- **`FIREWALL_BLOCKED`:**
  - When `DefaultOutboundAction=Block` is active, **Resolve…** can add scoped Allow rules for the selected DoH (443) or Plain DNS (53) without disabling Windows Firewall.
  - Explicit third-party Outbound Block rules (`HardPolicy`) are never disabled automatically — adjust them manually in Windows Firewall if intended.
- **`ZAPRET_INTERFERENCE`:** `winws`/Zapret is interfering with DoH traffic. **Resolve…** can add provider domains/IPs to `exclude-user` with backup (`conflict-user-backup.json`).
- **`DEAD_LOCAL_PROXY`:** an unreachable loopback proxy (`127.0.0.1:...`) is active in Windows or IDE settings. **Resolve…** can clean it up with a backup.
- **Browser Secure DNS:** when **Browser** is enabled, browser-level DoH bypasses Windows NRPT. Pick your browser in **Settings → Browser for Google** and set its Secure DNS to system DNS (AGDNS never modifies browser config files).

---

## 4. Patch Tab Issues

- **`NoVerifiedRuleForBuild`:** your installed Antigravity, Antigravity IDE, or `agy` build does not match a verified signature. The patcher refuses to write anything so it cannot corrupt your client.
- **`TARGET_IN_USE`:** close all running Antigravity / IDE / `agy` processes and retry.
- **`REPARSE_POINT_REJECTED`:** target path or a parent directory is a symlink/junction. Point to the real target path without reparse points.
- **`StaleAfterUpdate`:** the client updated and overwrote the patched file. Run **Scan** and **Dry-Run** again.
- **SmartScreen warning / `InvalidOrTampered` signature:** patching signed binaries (`agy.exe`, `language_server.exe`) removes their Authenticode signature. Click **Restore original** anytime to restore the exact SHA-256 backup from `%ProgramData%\AntigravityDnsUnlocker\patcher\backups\`.
- **HTTP 403/500 despite green bridge & patch:** the patcher only removes local client-side region checks and never bypasses server account restrictions or quota errors.

---

## 5. Upgrading from 1.1.0 and Self-Updater Errors

- **Upgrading `1.1.0 → 1.2.0`:** manual only (`1.1.0` had no built-in updater). Disconnect the bridge in `1.1.0`, confirm restoration, exit from the tray, and replace the EXE with `1.2.0`. Settings and the `JC-1` journal carry over automatically.
- **`TARGET_NOT_WRITABLE`:** the EXE lives in a protected folder (`C:\Program Files\...`). Move it to a writable user folder or update manually via **Open release ↗**.
- **`CHECKSUM_MISMATCH` / `CHECKSUM_MISSING` / `UNSAFE_REDIRECT`:** the download failed SHA-256 verification or redirected outside allowed GitHub hosts; the existing EXE remains untouched.
- **`RELAUNCH_FAILED` / rollback:** the updated EXE failed to launch or exited non-zero within 1.5 s; AGDNS rolled back automatically and logged details to `%LocalAppData%\AntigravityDnsUnlocker\last-update-error.log`.

---

## 6. Disconnecting, Recovery, and Emergency Rollback

- Always use **Disconnect** / **Restore** and approve UAC. Closing the window, exiting the tray, or deleting the EXE does not remove Windows NRPT/DoH rules.
- **Never delete** `%ProgramData%\AntigravityDnsUnlocker\state.json`, `conflict-backup.json`, or `patcher\patcher-journal.json` manually while active, and never wipe all NRPT rules blindly.
- **`DOH_CHANGED_INDEPENDENTLY` / `NRPT_CONFLICT` during rollback:** another app or admin modified the entry after AGDNS; rollback refuses to overwrite it and retains the backup.
- **`RESTORE_UNCONFIRMED` / `RECOVERY_REQUIRED`:** follow the generated recovery steps in the UI or via CLI:
  ```powershell
  .\AntigravityGeminiDns.exe --recovery-instructions - | Out-Host
  ```
  If normal restoration is unavailable, export embedded `EmergencyRestore.ps1` (`--export-scripts <dir>`) and run it elevated.

---

## 7. Logs and Safe Support Reports

Open **Test → Logs → Support report** and review the editable preview before sharing. Automatic redaction masks tokens and auth headers, but still remove personal paths, host/network names, and private URLs before filing an [issue](https://github.com/narechiyaprincess/Antigravity-Gemini-DNS/issues/new/choose). Never attach raw `settings.json`, `state.json`, `conflict-backup.json`, or `patcher-journal.json`. For suspected vulnerabilities, follow [SECURITY.md](../../SECURITY.md).
