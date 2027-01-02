<p align="center">
  <img src="assets/brand/app-icon.png" width="96" alt="AI DNS icon">
</p>

<h1 align="center">AI DNS</h1>

<p align="center">
  Opens Claude, ChatGPT, Gemini and other blocked services through Smart DNS, and keeps Claude offline when your location is not safe.<br>
  Windows 10 (1809+) and 11 x64 · Android 8.0+ · English and Russian
</p>

Current version: **2.5.0**, the same number on Windows and Android. There are no ready-made downloads yet: [build it from source](#build-from-source).

AI DNS is **not a VPN**. Only the services you choose go through the DNS server you pick; everything else keeps its normal route.

---

## Windows app

One portable EXE, no .NET installation needed. Pages in the left menu:

| Page | What it does |
| --- | --- |
| **Bridge** | Turns the route for the chosen services on and off, and launches your apps |
| **Test** | Measures the Smart DNS servers and shows which ones open Claude and the other AI services |
| **Telegram** | Local proxy for Telegram without a VPN, with the delay of every route |
| **Unblock** | Discord, YouTube, social networks and other sites through zapret. Tests the strategies and starts the best one. Shows the Discord delay in ms |
| **Revive** | Help for VPN and Tor that stopped connecting, and **Repair internet** for when nothing opens after a VPN or DNS change |
| **System DNS** | Sets the DNS of your network adapters from ready presets |
| **Direct apps** | Apps that skip AI DNS and use normal DNS |
| **Games** | Finds installed games and launchers, and picks the best server address for each |
| **Hosts** | Shows, checks and edits the Windows `hosts` file |
| **Settings** | Start with Windows, start with admin rights, location protection, site check, busy ports |

The window can be resized by any edge or corner, down to 760×480.

### Claude protection

Claude is not available in every country, and connecting from an unsupported one can put an account at risk. AI DNS therefore checks first and connects second:

- It finds your country through Cloudflare **before** anything is sent to Anthropic. If Claude would connect directly from an unsupported or unknown country, nothing is sent and Claude is blocked.
- If the route looks safe but Anthropic does not answer the location check, Claude is not blocked.
- The block is a Windows Firewall rule on Claude's connections. Claude itself is never closed.
- The direct path to Anthropic stays shut when your own IP is in an unsupported country, so a dropped VPN or bridge does not expose it.
- With **Start with admin rights** on, a scheduled task checks every 5 minutes while AI DNS is closed.
- Claude bypasses zapret unless you turn that on yourself.

Setting the block needs administrator rights. Without them AI DNS shows a **Reopen as admin** button, and Claude may not be blocked.

---

## Android app

- One large power button and four switches: Claude, Gemini, ChatGPT and Discord.
- Pick a server from the list, let the app find the fastest, or add one by IP address. `85.209.148.147` (Pereval) is already in the list.
- The app shows whether the chosen server works and its delay in ms.
- It uses Android's VPN permission to answer DNS requests on the phone.

After updating the app, press the power button again: Android turns the VPN off during an update.

---

## Before you use it

- **DNS servers are run by third parties.** They see which of the chosen sites you open, and the traffic may pass through their proxy. It stays encrypted, so they cannot read your chats or passwords.
- **A server added by plain IP is not encrypted.** Your provider can see or change its answers; the app warns you about this.
- **No account guarantee.** A working connection does not mean that a service will accept your account or region.
- **The EXE is not signed**, so Windows SmartScreen may warn on the first start.
- **Turn the bridge off before deleting the app.** Closing the window does not remove active DNS rules.

Settings and logs are kept in `%LocalAppData%\ClaudeDnsBridge\`, and the record used to undo changes in `%ProgramData%\ClaudeDnsBridge\`.

---

## Build from source

**Windows** needs Windows x64, Windows PowerShell 5.1 and the .NET SDK 9.0.300 or a later 9.0 version:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\src\app\Build.ps1
```

The result is `src\.work\build\AiDns-v<version>.exe`, a self-contained single file (`PublishTrimmed=false`). The build first runs the Claude block tests and stops if any of them fails.

**Android** needs JDK 21 and the Android SDK:

```powershell
cd android
.\gradlew.bat testDebugUnitTest assembleRelease
```

The result is in `android\app\build\outputs\apk\release\`. Signing uses your own `android\keystore.properties`, which is not in the repository.

**Tests:** `src\tests\Build-Tests.ps1` builds a separate test program, `AntigravityGeminiDns.exe`. Run it with `--block-test`, `--games-test`, `--install-test` or `--self-test`.

**Command line:** `AiDns-v<version>.exe --help` lists every command, for example `--status`, `--doctor`, `--benchmark` and `--restore`.

---

AI DNS started as a fork of [Antigravity-Gemini-DNS](https://github.com/narechiyaprincess/Antigravity-Gemini-DNS). [MIT License](LICENSE).
