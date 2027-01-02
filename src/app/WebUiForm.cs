using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

namespace AntigravityGeminiDns {
 internal sealed partial class WebUiForm : EdgeResizeForm {
  const int WM_NCLBUTTONDOWN = 0xA1;
  const int HTCAPTION = 0x2;

  [DllImport("user32.dll")] static extern bool ReleaseCapture();
  [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
  [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

  readonly WebView2 web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(9, 10, 13) };
  readonly CancellationTokenSource lifeCts = new CancellationTokenSource();
  readonly List<object> logs = new List<object>();
  readonly Dictionary<string, string> iconCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

  AppSettings settings;
  NotifyIcon tray;
  RegisteredWaitHandle showWait;
  bool exiting;
  bool bridgeActive;
  bool busy;
  bool pendingApply;
  string activeProxyIp = "";
  string appliedProfile = "";
  BenchRun lastBench;
  // live benchmark overlay (profile id -> partial result) while a run is in progress
  readonly object benchLock = new object();
  readonly Dictionary<string, ProfileResult> liveBench = new Dictionary<string, ProfileResult>(StringComparer.OrdinalIgnoreCase);
  readonly HashSet<string> liveBenchDone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  int liveBenchTotal;
  long lastBenchPushTicks;
  bool benchRunning;
  // cached system snapshots, refreshed off the UI thread by the live timer
  EnvReport cachedEnv;
  HashSet<string> cachedRunning;
  string lastLiveSignature = "";
  bool liveTickInFlight;
  System.Windows.Forms.Timer liveTimer;
  // Claude guard: closes Claude and installs the firewall lock whenever the bridge or the location is not safe.
  // Runs even while the window is hidden in the tray — the guard must never depend on the UI being visible.
  System.Windows.Forms.Timer guardTimer;
  readonly ClaudeLocationMonitor locationMon = new ClaudeLocationMonitor { LockOwned = GuardCheck.TakeLocationLockMarker(), NoPrompts = Program.IsAdmin() };
  bool killSwitchActive, statusKnown, guardLocking, guardTicking;
  string guardPending;   // "add" / "remove" while the user's own firewall change (and its admin prompt) is in progress: the button shows it
  string guardAuto = ""; DateTime guardSinceUtc;   // "lock" / "unlock" / "shield": a step AI DNS takes by itself; only the status line shows it
  DateTime lastGuardToastUtc = DateTime.MinValue;
  // last patcher dry-run / apply / restore report, shown inline in the Route page
  // v1.8: Telegram proxy supervisor, routed namespaces (for Site Doctor + hosts conflicts), last site check
  TgProxyManager tg;
  // bundled zapret 2.0.0 (Discord/YouTube DPI unblock)
  Zapret.Status zapretStatus = new Zapret.Status();
  Zapret.TestReport zapretTests;
  Line lineNow; int discordNow; bool lineBusy;   // live delay on the Unblock page
  Zapret.VpnReport vpnTests = Zapret.ReadVpnTests();
  PublicNodes.Report pubNodes = PublicNodes.Load();
  bool pubBusy;
  string zapretOp = "";   // "", apply, start, stop, test, remove, autostart
  List<string> bridgeTargets = new List<string>();
  List<SiteDoctor.HostsEntry> hostsConflicts = new List<SiteDoctor.HostsEntry>();
  object lastSiteCheck;
  bool siteCheckRunning;
  TgRouteReport tgRoutes; bool tgRoutesBusy;
  PortReport portScan; bool portScanBusy;
  NetReport netReport; string netBusy = "";
  static readonly string[] DefaultAiNamespaces = { "claude.ai", "claude.com", "anthropic.com", "gemini.google.com", "googleapis.com" };
  readonly Dictionary<string, object> patchReports = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
  List<PatchTargetStatus> patchStatuses = new List<PatchTargetStatus>();
  List<BrowserInfo> detectedBrowsers = new List<BrowserInfo>();
  sealed class InstalledAppItem { public string Name = "", ExePath = ""; }
  List<InstalledAppItem> installedApps = new List<InstalledAppItem>();

  public static bool CanUseWebView2() {
   try {
    string ver = CoreWebView2Environment.GetAvailableBrowserVersionString();
    return !string.IsNullOrWhiteSpace(ver);
   } catch {
    return false;
   }
  }

  public WebUiForm(bool startHidden = false) {
   settings = AppSettings.Load();
   settings.NormalizeProfileIdentity();
   L.En = settings.UiLanguage != "ru";   // engine/patcher messages follow the web UI language (English unless Russian is chosen)
   SyncProgramFlagsFromSettings();

   Text = AppIdentity.Name;
   StartPosition = FormStartPosition.CenterScreen;
   BackColor = ShellColor(settings.UiTheme);
   // Never larger than the screen: on a small monitor the edges would be out of reach.
   var room = (Screen.PrimaryScreen ?? Screen.AllScreens[0]).WorkingArea.Size;
   SetSmallest(new Size(760, 480));
   Size = new Size(Math.Min(1440, room.Width), Math.Min(810, room.Height));
   DoubleBuffered = true;
   try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath); } catch { }

   Controls.Add(web);
   SetupTray();
   Load += async (_, __) => await InitWebViewAsync();
   FormClosing += OnClosingForm;

   if (startHidden && settings.StartHidden) {
    WindowState = FormWindowState.Minimized;
    ShowInTaskbar = false;
   }
  }

  protected override void OnHandleCreated(EventArgs e) {
   base.OnHandleCreated(e);
   try {
    int dark = 1;
    DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
    int corner = 2; // DWMWCP_ROUND
    DwmSetWindowAttribute(Handle, 33, ref corner, sizeof(int));
   } catch { }
  }

  // The strip around the page that the window is resized by has the page's own colour (--shell-bg in ui/index.html).
  static Color ShellColor(string theme) => theme switch {
   "nordic" => Color.FromArgb(0x0D, 0x0F, 0x14),
   "tactical" => Color.FromArgb(0x07, 0x09, 0x0C),
   "mica" => Color.FromArgb(0x0F, 0x12, 0x19),
   _ => Color.FromArgb(0x09, 0x0A, 0x0D)
  };

  void SetupTray() {
   tray = new NotifyIcon {
    Text = AppIdentity.Name,
    Visible = true,
    Icon = Icon ?? SystemIcons.Shield
   };
   var menu = new ContextMenuStrip();
   menu.Items.Add("Open AI DNS", null, (_, __) => RestoreWindow());
   menu.Items.Add("Exit", null, (_, __) => { exiting = true; Close(); });
   tray.ContextMenuStrip = menu;
   tray.DoubleClick += (_, __) => RestoreWindow();
  }

  public void RegisterShowEvent(EventWaitHandle showEvent) {
   showWait = ThreadPool.RegisterWaitForSingleObject(showEvent, (_, __) => {
    try { if (!IsDisposed && IsHandleCreated) BeginInvoke((Action)RestoreWindow); } catch { }
   }, null, -1, false);
  }

  void RestoreWindow() {
   ShowInTaskbar = true;
   Show();
   if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
   Activate();
   BringToFront();
  }

  void OnClosingForm(object s, FormClosingEventArgs e) {
   if (!exiting && e.CloseReason == CloseReason.UserClosing && settings.CloseToTray && tray != null) {
    e.Cancel = true;
    Hide();
    return;
   }
   try { showWait?.Unregister(null); } catch { }
   try { liveTimer?.Stop(); liveTimer?.Dispose(); liveTimer = null; pinTimer?.Dispose(); pinTimer = null; } catch { }
   try { guardTimer?.Stop(); guardTimer?.Dispose(); guardTimer = null; locationMon.Dispose(); } catch { }
   try { tg?.Dispose(); tg = null; } catch { }
   try { lifeCts.Cancel(); } catch { }
   if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; }
  }

  void SyncProgramFlagsFromSettings() {
   // Claude Desktop and its installer need claude.ai (a core host): without it the download link answers 403.
   Program.Core = settings.Core || settings.Gemini;
   Program.Ide = settings.Ide;
   Program.Cli = settings.Cli;
   Program.Gemini = settings.Gemini;
   Program.Discord = settings.Discord;
   bool anyBrowser = settings.BrowserStates != null && settings.BrowserStates.Count > 0
    ? settings.BrowserStates.Values.Any(v => v)
    : settings.Google;
   settings.Google = anyBrowser;
   Program.Google = anyBrowser;
   Program.KillSwitchEnabled = settings.GuardClaude;
   if (!busy) ServiceDns.Spec = ServiceDns.ValidSpec(settings.ServiceDnsApplied) ? settings.ServiceDnsApplied ?? "" : "";
  }

  void PushLog(string level, string msg) {
   FileLog.Write("APP", level, msg);
   lock (logs) {
    logs.Insert(0, new { time = DateTime.Now.ToString("HH:mm:ss"), level, msg });
    if (logs.Count > 200) logs.RemoveRange(200, logs.Count - 200);
   }
  }

  // Checks and copies files: never on the window's thread.
  // One at a time and in order, as they were on the window's thread.
  readonly SemaphoreSlim tgGate = new(1, 1);
  Task StartTgAsync() => TgStepAsync(() => tg.StartAsync(settings));
  Task StopTgAsync() => TgStepAsync(() => { tg.Stop(); return Task.CompletedTask; });
  async Task TgStepAsync(Func<Task> step) { await tgGate.WaitAsync(); try { await Task.Run(step); } finally { tgGate.Release(); } }
  Task InitTgProxyAsync() {
   tg = new TgProxyManager((lvl, m) => PushLog(lvl, m), OnTgChanged);
   return Task.Run(InitTgProxy);
  }
  void InitTgProxy() {
   // the engine ships inside AiDns.exe: install/repair it from there first (no NetZapret needed)
   var bundled = tg.EnsureBundled();
   if (!bundled.Ok) PushLog("WARN", "TG Proxy: " + bundled.Detail);
   string exe = TgProxyManager.ResolveEngine(settings);
   tg.InspectEngine(exe);
   if (exe == null) {
    // first run: adopt a local NetZapret copy silently only when it is the verified release
    string found = TgProxyManager.CandidateSources().FirstOrDefault();
    if (found != null) {
     var probe = new TgProxyManager(null, null); probe.InspectEngine(found);
     if (probe.EngineVerified) { var r = tg.Import(found); PushLog(r.Ok ? "OK" : "WARN", r.Detail + " from " + Path.GetDirectoryName(found)); }
    }
   }
   if (TgProxyManager.ResolveEngine(settings) == null) tg.InspectEngine(null);
   if (settings.TgProxyEnabled) _ = StartTgAsync();
  }

  void RefreshZapretNow() {
   try { zapretStatus = Zapret.Query(); } catch { }
   try { zapretTests = Zapret.ReadTests(); } catch { }
  }

  List<PublicNodes.Node> MineServers() {
   var list = new List<PublicNodes.Node>();
   foreach (var line in (settings.ZapretVpnMine ?? "").Split((char)10)) {
    var u = line.Trim(); if (u.Length == 0) continue;
    PublicNodes.Node n = null; try { n = PublicNodes.Parse(u, "mine"); } catch { }
    if (n == null) { var m = System.Text.RegularExpressions.Regex.Match(u, @"^([A-Za-z0-9.\-]+):(\d{1,5})$"); if (m.Success) n = new PublicNodes.Node { host = m.Groups[1].Value, port = int.Parse(m.Groups[2].Value) }; }
    if (n != null && !string.IsNullOrEmpty(n.host) && n.port > 0 && !list.Any(x => x.host == n.host && x.port == n.port)) list.Add(n);
    if (list.Count >= 20) break;
   }
   return list;
  }

  string ZapretSelected() {
   if (Zapret.IsStrategy(settings.ZapretStrategy)) return settings.ZapretStrategy;
   if (Zapret.IsStrategy(zapretStatus.Strategy)) return zapretStatus.Strategy;
   if (zapretTests != null && Zapret.IsStrategy(zapretTests.best)) return zapretTests.best;
   return Zapret.StrategyNames().FirstOrDefault() ?? "general";
  }

  readonly Dictionary<string, AppProbe.Result> liveStatus = new();
  bool statusLoopStarted;
  bool statusBusy; DateTime statusAt = DateTime.MinValue;
  object appBest; bool appBestBusy;
  readonly Dictionary<string, Dictionary<string, AppProbe.Result>> adnsVerdicts = new();

  object Health(string appId) {
   string k = AppProbe.KeyForApp(appId);
   if (k == "" || !liveStatus.TryGetValue(k, out var r)) return null;
   return new { r.verdict, r.detail, r.ms, r.time, label = AppProbe.Get(k)?.Label ?? k };
  }

  async Task RefreshStatusAsync() {
   if (statusBusy) return;
   statusBusy = true; PushState();
   try {
    var res = await Task.WhenAll(AppProbe.Services.Select(s => AppProbe.CheckSystemAsync(s, lifeCts.Token)));
    foreach (var r in res) liveStatus[r.key] = r;
    statusAt = DateTime.Now;
   } catch { } finally { statusBusy = false; PushState(); }
  }

  async Task StatusLoopAsync() {
   try { await Task.Delay(4000, lifeCts.Token); } catch { return; }
   while (!lifeCts.IsCancellationRequested) {
    try { if (!busy && Seen) await RefreshStatusAsync(); } catch { }   // hidden: SeenChanged asks when the window comes back
    try { await Task.Delay(TimeSpan.FromSeconds(90), lifeCts.Token); } catch { return; }
   }
  }

  SubFetch.Result subRes; bool subBusy;   // subscription link and list stay in memory only (the link carries the user's token)
  LiveCatalog.Snapshot liveCat = LiveCatalog.Load();
  bool liveCatBusy;
  async Task LiveCatRefreshAsync() {
   if (liveCatBusy) return;
   liveCatBusy = true; PushState();
   try { var s = await LiveCatalog.RefreshAsync(lifeCts.Token); if (s.entries.Count > 0 || liveCat == null) liveCat = s; else liveCat.error = s.error; PushLog(s.error == "" ? "INFO" : "WARN", s.error == "" ? $"Smart DNS catalog: {s.entries.Count} endpoints" : s.error); }
   catch { } finally { liveCatBusy = false; PushState(); }
  }

  List<AdapterDns.Adapter> adnsList;
  readonly Dictionary<string, AdapterDns.TestResult> adnsTests = new();
  bool adnsBusy; string adnsTestTime = "";

  object BuildAdnsState() {
   if (adnsList == null) { try { adnsList = AdapterDns.List(); } catch { adnsList = new(); } }
   var presets = AdapterDns.Builtin.Select(p => new { id = p.Id, name = p.Name, primary = p.Primary, alternate = p.Alternate, kind = p.Kind, note = p.Note, custom = false }).ToList();
   int i = 0;
   foreach (var line in settings.AdapterDnsPresets ?? new List<string>()) {
    var f = line.Split('|'); i++;
    if (f.Length >= 2 && AdapterDns.ValidIp(f[1])) presets.Add(new { id = "c" + i, name = f[0], primary = f[1], alternate = f.Length > 2 ? f[2] : "", kind = "custom", note = "Your preset", custom = true });
   }
   return new {
    busy = adnsBusy, testTime = adnsTestTime,
    adapters = adnsList.Select(a => new { a.index, a.name, a.desc, a.kind, a.up, a.primary, a.dhcp, a.dns, a.gateway }).ToArray(),
    presets,
    tests = adnsTests.Values.Select(t => new { t.server, t.answered, t.total, t.ms, t.bogus, t.failed,
     apps = adnsVerdicts.TryGetValue(t.server, out var av) ? av.Select(kv => new { key = kv.Key, label = AppProbe.Get(kv.Key)?.Label ?? kv.Key, kv.Value.verdict, kv.Value.detail }).ToArray() : null }).ToArray(),
   };
  }

  bool directBusy; DirectApps.RunApp[] directProcs = Array.Empty<DirectApps.RunApp>();

  string DirectIcon(DirectApps.Entry e) {
   string exe = e.exe;
   if (string.IsNullOrEmpty(exe)) { var t = DirectApps.TemplateFor(e.name); if (t != null) exe = DirectApps.TemplateExeCached(t); }
   if (string.IsNullOrEmpty(exe)) exe = directProcs.FirstOrDefault(r => string.Equals(r.name, e.name, StringComparison.OrdinalIgnoreCase) || string.Equals(r.proc, e.name, StringComparison.OrdinalIgnoreCase))?.exe;
   return ExtractIconDataUrl(exe);
  }

  object BuildServiceDnsState() {
   var entries = ServiceDns.Parse(settings.ServiceDns);
   string want = "";
   try { want = ServiceDns.BuildSpec(entries, Program.Targets); } catch { }
   return new {
    pending = bridgeActive && want != (settings.ServiceDnsApplied ?? ""),
    bridgeActive,
    profile = settings.Profile ?? "",
    services = entries.Select(e => {
     var svc = ServiceDns.Services.First(s => s.Id == e.Id);
     string note = ""; string[] eff = null;
     try { eff = ServiceDns.ServersFor(e, out note); } catch { }
     return new { id = e.Id, name = svc.Name, mode = e.Mode, servers = e.Servers, note, effective = eff ?? Array.Empty<string>(), domains = ServiceDns.NamespacesOf(e.Id).Length };
    }).ToArray(),
   };
  }

  object BuildDirectState() {
   if (settings.DirectApplied == "" && settings.DirectDns == "1.1.1.1,1.0.0.1") settings.DirectDns = "auto";   // v2.0.9 default, never applied
   var list = DirectApps.Parse(settings.DirectApps);
   var servers = DirectServers(out string source);
   var active = DirectApps.ActiveDomains(list);
   string sig = DirectApps.Signature(servers, active);
   string mode = settings.DirectDns == "auto" ? "auto" : DirectApps.DnsChoices.FirstOrDefault(c => string.Join(",", new[] { c.P1, c.P2 }) == settings.DirectDns).Id ?? "custom";
   var added = new HashSet<string>(list.Select(e => e.name), StringComparer.OrdinalIgnoreCase);
   return new {
    busy = directBusy, mode, servers, source,
    custom = DirectApps.Servers(settings.DirectDns == "auto" ? "" : settings.DirectDns),
    choices = DirectApps.DnsChoices.Select(c => new { id = c.Id, name = c.Name, p1 = c.P1, p2 = c.P2 }).ToArray(),
    apps = list.Select(e => new { e.name, e.on, e.domains, e.exe, icon = DirectIcon(e), bridged = e.domains.Count(DirectApps.BridgeOwned), bridgedList = e.domains.Where(DirectApps.BridgeOwned).ToArray() }).ToArray(),
    active = active.Length,
    pending = sig != settings.DirectApplied && !(active.Length == 0 && settings.DirectApplied == ""),
    applied = settings.DirectApplied != "" && sig == settings.DirectApplied,
    templates = DirectApps.Templates.Select(t => new { id = t.Id, name = t.Name, domains = t.Domains, icon = ExtractIconDataUrl(DirectApps.TemplateExeCached(t)), added = added.Contains(t.Name) }).ToArray(),
    yours = (settings.CustomApps ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.ExePath)).Select(c => new {
     id = c.Id, name = c.Name, proc = Path.GetFileNameWithoutExtension(c.ExePath), icon = ExtractIconDataUrl(c.ExePath),
     added = list.Any(e => string.Equals(e.exe, c.ExePath, StringComparison.OrdinalIgnoreCase) || string.Equals(e.name, c.Name, StringComparison.OrdinalIgnoreCase)) }).ToArray(),
    running = directProcs.Where(r => !added.Contains(r.name) && !added.Contains(r.proc)).Take(24).Select(r => new { r.proc, r.name, icon = ExtractIconDataUrl(r.exe) }).ToArray(),
   };
  }

  void DirectStore(List<DirectApps.Entry> list) { settings.DirectApps = list.Select(DirectApps.Serialize).ToList(); settings.Save(); }

  object BuildPubState() {
   var r = pubNodes ?? new PublicNodes.Report();
   return new {
    ack = settings.PublicNodesAcknowledged, busy = pubBusy, time = r.time, fetched = r.fetched, tested = r.tested, skippedUdp = r.skippedUdp,
    done = r.done, error = r.error ?? "", alive = r.alive.Count, tls = r.alive.Count(n => n.check == "tls"),
    sources = PublicNodes.Sources.Select(s => new { id = s.Id, name = s.Name, count = r.perSource != null && r.perSource.TryGetValue(s.Id, out int c) ? c : 0 }).ToArray(),
    top = r.alive.Take(10).Select(n => new { name = string.IsNullOrWhiteSpace(n.name) ? n.host : (n.name.Length > 48 ? n.name.Substring(0, 48) + "…" : n.name), proto = n.proto, sec = n.security, ms = n.ms, check = n.check }).ToArray()
   };
  }

  bool PubStale() =>
   pubNodes == null || pubNodes.alive.Count == 0 || !DateTime.TryParse(pubNodes.time, out var t) || (DateTime.Now - t).TotalHours >= 3;

  async Task PubRefreshAsync() {
   if (pubBusy) return;
   pubBusy = true;
   pubNodes = new PublicNodes.Report { running = true, time = pubNodes?.time ?? "" };
   PushState("Downloading public server lists and checking every server live…");
   try {
    var last = DateTime.MinValue;
    var r = await Task.Run(() => PublicNodes.RefreshAsync(p => {
     if ((DateTime.Now - last).TotalMilliseconds < 700) return;
     last = DateTime.Now;
     BeginInvoke(new Action(() => { pubNodes = p; PushState(); }));
    }, CancellationToken.None));
    pubNodes = r;
    PushLog(r.alive.Count > 0 ? "OK" : "WARN", $"public servers: {r.fetched} downloaded, {r.tested} checked, {r.alive.Count} alive ({r.skippedUdp} UDP-only skipped){(string.IsNullOrEmpty(r.error) ? "" : " — " + r.error)}");
    PushState(r.alive.Count > 0 ? $"{r.alive.Count} public servers answered the live check" : (r.error ?? "No server answered"), r.alive.Count > 0 ? "good" : "warn");
   } catch (Exception ex) {
    pubNodes = PublicNodes.Load();
    PushState("Public servers: " + ex.Message, "warn");
   } finally { pubBusy = false; PushState(); }
  }

  object BuildZapretState() {
   var st = zapretStatus; var t = zapretTests;
   var rows = new Dictionary<string, Zapret.TestRow>(StringComparer.Ordinal);
   if (t?.results != null) foreach (var r in t.results) rows[r.name] = r;
   var names = Zapret.StrategyNames();
   var ordered = rows.Count == 0 ? names : names.OrderByDescending(n => n == t.best).ThenByDescending(n => rows.TryGetValue(n, out var r) && r.started ? r.ok : -1).ThenBy(n => names.IndexOf(n)).ToList();
   string sel = ZapretSelected();
   bool pending = st.Running && (st.Strategy != sel || st.YtMode != settings.ZapretYtMode || st.GameMode != settings.ZapretGameFilter || st.Vpn != settings.ZapretVpnRevive);
   return new {
    packOk = st.PackOk, version = Zapret.Version, installed = st.Installed, serviceExists = st.ServiceExists, running = st.Running, state = st.State,
    autostart = settings.ZapretAutostart, forClaude = settings.ZapretForClaude, sites = settings.ZapretSites ?? "", popularSites = settings.ZapretPopularSites, popularCount = Zapret.CheckableSites(Zapret.DefaultSites).Length, popularNames = string.Join(", ", Zapret.CheckableSites(Zapret.DefaultSites)), sitesSaved = !st.Installed || Zapret.InstalledSites().SequenceEqual(ZapretSiteList()), siteCheck = zapretSiteCheck.Select(x => new { site = x.Site, ok = x.Ok }).ToArray(), current = st.Strategy, selected = sel, pending,
    ytMode = settings.ZapretYtMode, gameMode = settings.ZapretGameFilter, appliedYt = st.YtMode, appliedGame = st.GameMode,
    vpn = settings.ZapretVpnRevive, appliedVpn = st.Vpn,
    vpnStrategies = Zapret.VpnStrategies().Select(v => new { id = v.Id, name = v.Name }).ToArray(),
    vpnMine = MineServers().Count, vpnMineText = settings.ZapretVpnMine ?? "",
    vpnTest = vpnTests == null ? null : new { time = vpnTests.time, running = zapretOp == "vpntest" && vpnTests.running, index = vpnTests.index, total = vpnTests.total,
     targets = vpnTests.targets, baseline = vpnTests.baseline, best = vpnTests.best, strategy = vpnTests.strategy,
     results = vpnTests.results.Select(r => new { id = r.id, ok = r.ok, total = r.total, started = r.started }).ToArray() },
    foreign = st.Foreign, op = zapretOp, error = st.Error,
    best = t?.best ?? "", bestMode = t?.bestMode ?? "", slowLine = t?.slowLine ?? false,
    line = lineNow == null ? null : new { discord = discordNow, router = lineNow.RouterMs, link = lineNow.LinkMbps, wired = lineNow.Wired, up = lineNow.UpMbps, down = lineNow.DownMbps, slow = lineNow.Slow },
    testsTime = t?.time ?? "", testRunning = zapretOp == "test" && t != null && t.running,
    testIndex = t?.index ?? 0, testTotal = t?.total ?? 0, testCurrent = t?.current ?? "",
    discordRunning = (cachedRunning ?? new HashSet<string>()).Contains("Discord"),
    strategies = ordered.Select(n => {
     rows.TryGetValue(n, out var r);
     return new { name = n, tested = r != null, started = r?.started ?? false, ok = r?.ok ?? 0, total = r == null ? 0 : r.ok + r.err,
      discord = r?.discord ?? "", youtube = r?.youtube ?? "", google = r?.google ?? "", cloudflare = r?.cloudflare ?? "", upload = r?.upload ?? "", video = r?.video ?? "", ms = r?.discordMs ?? 0, open = r?.discordOpen ?? 0, best = t != null && n == t.best };
    }).ToArray()
   };
  }

  // one zapret action at a time; elevated ones run hidden ("AiDns.exe --zapret …") behind a single UAC prompt
  // What the helper gets: the token keeps the command line short; ParseSites expands it.
  string ZapretSitesArg() => string.Join(",", (settings.ZapretPopularSites ? new[] { Zapret.PopularToken } : Array.Empty<string>()).Concat(Zapret.ParseSites(settings.ZapretSites)));
  string[] ZapretSiteList() => Zapret.ParseSites(ZapretSitesArg());
  List<(string Site, bool Ok)> zapretSiteCheck = new List<(string Site, bool Ok)>();
  async Task CheckZapretSitesAsync() {
   if (zapretOp != "") return;
   zapretOp = "sitecheck"; PushState("Checking whether the sites open…");
   try { zapretSiteCheck = await Zapret.CheckSitesAsync(ZapretSiteList()); }
   catch (Exception ex) { PushLog("WARN", "zapret sites: " + ex.Message); }
   finally { zapretOp = ""; }
   var bad = zapretSiteCheck.Where(x => !x.Ok).Select(x => x.Site).ToList();
   string msg = zapretSiteCheck.Count == 0 ? "No sites to check" : bad.Count == 0 ? "All extra sites open" : $"{zapretSiteCheck.Count - bad.Count} of {zapretSiteCheck.Count} sites open. Still blocked: " + string.Join(", ", bad.Take(6)) + (bad.Count > 6 ? "…" : "") + " — try Test all and the best strategy; if none opens them, the provider blocks their addresses and only a VPN helps";
   PushLog(bad.Count == 0 ? "OK" : "WARN", "zapret sites: " + msg);
   PushState(msg, bad.Count == 0 ? "good" : "warn");
  }

  async Task ZapretActionAsync(string op, string busyText, Func<Task<(bool Ok, string Detail)>> act) {
   if (zapretOp != "") return;
   zapretOp = op;
   PushState(busyText);
   (bool Ok, string Detail) r;
   try { r = await act(); } catch (Exception ex) { r = (false, ex.Message); }
   await Task.Run(RefreshZapretNow);
   InvalidateSystemSnapshot();
   zapretOp = "";
   PushLog(r.Ok ? "OK" : "WARN", "zapret: " + r.Detail);
   PushState(r.Detail, r.Ok ? "good" : "warn");
  }

  Task<(bool Ok, string Detail)> ZapretApply(string name) =>
   Zapret.RunElevatedAsync(new[] { "apply", name, settings.ZapretYtMode, settings.ZapretGameFilter, settings.ZapretAutostart ? "1" : "0", settings.ZapretVpnRevive.ToString(), settings.ZapretForClaude ? "1" : "0", ZapretSitesArg() });

    object BuildTgState() {
   if (tg == null) return null;
   string lan = settings.TgProxyAllowLan ? Slow("lanIp", 30, () => new[] { TgProxyManager.DetectLanIp() }).FirstOrDefault() ?? "" : "";
   return new {
    enabled = settings.TgProxyEnabled,
    state = tg.State,
    detail = tg.Detail,
    running = tg.IsRunning,
    port = settings.TgProxyPort,
    allowLan = settings.TgProxyAllowLan,
    useSysProxy = settings.TgProxyUseSystemProxy,
    httpFallback = settings.TgProxyCfHttpFallback,
    worker = settings.TgProxyWorkerDomain ?? "",
    sysProxy = TgProxyManager.SystemProxyUri(probe: false) ?? "",   // registry only: this runs on the UI thread
    lanIp = lan,
    listen = tg.ListenAddress,
    hasLocalLink = !string.IsNullOrWhiteSpace(tg.LocalLink),
    hasLanLink = !string.IsNullOrWhiteSpace(tg.LanLink),
    engineInstalled = TgProxyManager.ResolveEngine(settings) != null,
    engineVersion = tg.EngineVersion,
    engineVerified = tg.EngineVerified,
    engineSha = string.IsNullOrWhiteSpace(tg.EngineSha) ? "" : tg.EngineSha.Substring(0, 12),
    candidates = TgProxyManager.ResolveEngine(settings) == null ? TgProxyManager.CandidateSources().Take(3).ToArray() : Array.Empty<string>(),
    uptime = tg.StartedAt.HasValue ? (int)(DateTime.Now - tg.StartedAt.Value).TotalSeconds : 0,
    telegramRunning = (cachedRunning ?? new HashSet<string>()).Contains("Telegram"),
    log = tg.LogSnapshot(160)
   };
  }

  IReadOnlyCollection<string> RoutedNamespaces() => bridgeTargets.Count > 0 ? bridgeTargets : DefaultAiNamespaces;

  async Task InitWebViewAsync() {
   try {
    string userData = Path.Combine(AppSettings.UserDataDir, "webview2");
    Directory.CreateDirectory(userData);
    var env = await CoreWebView2Environment.CreateAsync(null, userData);
    await web.EnsureCoreWebView2Async(env);
    web.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
    web.CoreWebView2.Settings.AreDevToolsEnabled = false;
    web.CoreWebView2.Settings.IsStatusBarEnabled = false;
    web.CoreWebView2.Settings.IsZoomControlEnabled = false;
    web.CoreWebView2.WebMessageReceived += OnWebMessage;

    string html = LoadEmbeddedHtml();
    web.NavigateToString(html);

    PushLog("INFO", $"AI DNS v{AppInfo.Version} initialized");
    // the Telegram proxy does not depend on bridge/patcher state, so it starts before the (slow) first refresh
    try { await InitTgProxyAsync(); } catch (Exception ex) { PushLog("WARN", "TG Proxy init: " + ex.Message); }
   try { await Task.Run(RefreshZapretNow); PushLog("INFO", $"zapret {Zapret.Version} bundled ({Zapret.StrategyNames().Count} strategies) · service {zapretStatus.State}" + (string.IsNullOrEmpty(zapretStatus.Foreign) ? "" : $" · another zapret is running: {zapretStatus.Foreign}")); } catch { }
    var startupLook = RefreshElevatedAsync();
    await RefreshAllBackendStateAsync();
    StartLiveTimer();
    StartGuardTimer();
    _ = KeepAdminRightsAsync(startupLook);
    if (Program.IsAdmin()) _ = Task.Run(() => { string z = Zapret.RefreshClaudeExclusions(); if (z.Length > 0) BeginInvoke(() => PushLog("OK", z)); });
   } catch (Exception ex) {
    UiDiag.Paint("WebUiForm.Init", ex);
    MessageBox.Show(this, "WebView2 failed to initialize: " + ex.Message, AppIdentity.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
   }
  }

  static string LoadEmbeddedHtml() {
   var asm = Assembly.GetExecutingAssembly();
   using var s = asm.GetManifestResourceStream("ui.index.html");
   if (s == null) return "<html><body style='background:#090A0D;color:#fff;font-family:sans-serif;padding:24px'>Missing embedded ui.index.html</body></html>";
   using var r = new StreamReader(s);
   return r.ReadToEnd();
  }

  async Task RefreshAllBackendStateAsync() {
   try {
    detectedBrowsers = await Task.Run(() => BrowserCatalog.Detect(new LiveBrowserEnv()));
    if (settings.BrowserStates == null) settings.BrowserStates = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
    foreach (var b in detectedBrowsers) {
     if (!settings.BrowserStates.ContainsKey(b.Id)) settings.BrowserStates[b.Id] = settings.Google;
    }

    var runs = await Task.Run(() => Benchmark.LoadHistory());
    lastBench = runs.LastOrDefault(r => !r.Synthetic);

    var statusRes = await Task.Run(() => Program.Engine("status", cancellationToken: lifeCts.Token));
    ParseBridgeStatus(statusRes.Output);

    try {
     var scan = await Task.Run(() => PatchScanner.Scan(BuildPatchScanOptions()));
     patchStatuses = scan.ToList();
    } catch { }

    _ = Task.Run(() => {
     try { installedApps = ScanInstalledApps(); } catch { }
    });
    if (!statusLoopStarted) { statusLoopStarted = true; _ = StatusLoopAsync(); }
   } catch (Exception ex) {
    PushLog("WARN", "State refresh warning: " + ex.Message);
   }
   PushState();
  }

  void ParseBridgeStatus(string json) {
   if (string.IsNullOrWhiteSpace(json)) return;
   try {
    using var doc = JsonDocument.Parse(json);
    var root = doc.RootElement;
    killSwitchActive = root.TryGetProperty("KillSwitchActive", out var ksa) && ksa.ValueKind == JsonValueKind.True;
    statusKnown = true;
    if (root.TryGetProperty("Active", out var a) && a.ValueKind == JsonValueKind.True) bridgeActive = true;
    else if (root.TryGetProperty("State", out var st) && (st.GetString() ?? "").IndexOf("Active", StringComparison.OrdinalIgnoreCase) >= 0) bridgeActive = true;
    else bridgeActive = false;

    if (root.TryGetProperty("ProfileName", out var pn) && pn.ValueKind == JsonValueKind.String) appliedProfile = pn.GetString() ?? "";
    if (root.TryGetProperty("ProxyIp", out var ip) && ip.ValueKind == JsonValueKind.String) activeProxyIp = ip.GetString() ?? "";
    else if (root.TryGetProperty("Servers", out var sv) && sv.ValueKind == JsonValueKind.Array) {
     activeProxyIp = sv.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? "";
    }
    if (!bridgeActive) appliedProfile = "";
    if (root.TryGetProperty("Targets", out var tgs) && tgs.ValueKind == JsonValueKind.Array) {
     var list = tgs.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
     if (list.Count > 0) bridgeTargets = list;
    }
   } catch { }
  }

  PatchScanOptions BuildPatchScanOptions() {
   var map = new Dictionary<PatchTargetId, string>();
   if (!string.IsNullOrWhiteSpace(settings.PatchAntigravityPath)) map[PatchTargetId.Antigravity] = settings.PatchAntigravityPath;
   if (!string.IsNullOrWhiteSpace(settings.PatchClaudeDesktopPath)) map[PatchTargetId.ClaudeDesktop] = settings.PatchClaudeDesktopPath;
   if (!string.IsNullOrWhiteSpace(settings.PatchClaudeCliPath)) map[PatchTargetId.ClaudeCli] = settings.PatchClaudeCliPath;
   return new PatchScanOptions { IncludeHostPaths = true, TargetPathOverrides = map };
  }

  PatchExecutionOptions BuildPatchExecOptions() {
   var map = new Dictionary<PatchTargetId, string>();
   if (!string.IsNullOrWhiteSpace(settings.PatchAntigravityPath)) map[PatchTargetId.Antigravity] = settings.PatchAntigravityPath;
   if (!string.IsNullOrWhiteSpace(settings.PatchClaudeDesktopPath)) map[PatchTargetId.ClaudeDesktop] = settings.PatchClaudeDesktopPath;
   if (!string.IsNullOrWhiteSpace(settings.PatchClaudeCliPath)) map[PatchTargetId.ClaudeCli] = settings.PatchClaudeCliPath;
   return new PatchExecutionOptions { IncludeHostPaths = true, AllowElevation = true, TargetPathOverrides = map };
  }

  string ExtractIconDataUrl(string exePath) {
   if (string.IsNullOrWhiteSpace(exePath)) return "";
   if (iconCache.TryGetValue(exePath, out string cached)) return cached;
   try {
    if (!File.Exists(exePath)) return "";
    using var ico = Icon.ExtractAssociatedIcon(exePath);
    if (ico == null) return "";
    using var bmp = ico.ToBitmap();
    using var ms = new MemoryStream();
    bmp.Save(ms, ImageFormat.Png);
    string url = "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    iconCache[exePath] = url;
    return url;
   } catch {
    return "";
   }
  }

  string ResolveProfileLabel(string appId) {
   if (settings.AppProfiles != null && settings.AppProfiles.TryGetValue(appId, out string p) && !string.IsNullOrWhiteSpace(p) && p != "auto")
    return p;
   return "auto";
  }

  static HashSet<string> SnapshotRunningProcesses() {
   var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   try {
    foreach (var p in Process.GetProcesses()) {
     using (p) {
      try { if (!string.IsNullOrWhiteSpace(p.ProcessName)) set.Add(p.ProcessName); } catch { }
     }
    }
   } catch { }
   return set;
  }

  // Cline lives inside VS Code (extension saoudrizwan.claude-dev) or as the npm "cline" CLI; the card launches its host editor.
  static string FindClineHost() {
   try {
    string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    foreach (var c in new[] {
     Path.Combine(local, @"Cline\cline-app.exe"),
     Path.Combine(local, @"Programs\Cline\cline-app.exe"),
     Path.Combine(local, @"Programs\Microsoft VS Code\Code.exe"),
     Path.Combine(pf, @"Microsoft VS Code\Code.exe"),
     Path.Combine(local, @"Programs\cursor\Cursor.exe"),
     Path.Combine(local, @"Programs\Windsurf\Windsurf.exe") })
     if (File.Exists(c)) return c;
    string npmCline = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"npm\cline.cmd");
    if (File.Exists(npmCline)) return npmCline;
   } catch { }
   return "";
  }

  static bool IsAppRunning(string id, string exePath, HashSet<string> running) {
   if (running == null || running.Count == 0) return false;
   if (!string.IsNullOrWhiteSpace(exePath)) {
    string name = Path.GetFileNameWithoutExtension(exePath);
    if (!string.IsNullOrWhiteSpace(name) && running.Contains(name)) return true;
   }
   return id switch {
    "antigravity" => running.Contains("Antigravity") || running.Contains("language_server"),
    "claude-desktop" => running.Contains("Claude") || running.Contains("claude"),
    "claude-cli" => running.Contains("claude"),
    "cline" => running.Contains("cline-app") || running.Contains("cline-cli") || running.Contains("cline"),
    "discord" => running.Contains("Discord"),
    "browser:brave" => running.Contains("brave"),
    "browser:chrome" => running.Contains("chrome"),
    "browser:edge" => running.Contains("msedge"),
    "browser:firefox" => running.Contains("firefox"),
    "browser:opera" => running.Contains("opera"),
    "browser:vivaldi" => running.Contains("vivaldi"),
    _ => false
   };
  }

  List<object> BuildAppCards() {
   var hidden = new HashSet<string>(settings.HiddenApps ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
   var running = cachedRunning ?? new HashSet<string>();
   var cards = new List<object>();

   PatchTargetStatus FindPatch(PatchTargetId id) => patchStatuses.FirstOrDefault(p => p.TargetId == id);

   void AddBuiltIn(string id, string name, string category, string domains, bool enabled, string exePath, PatchTargetStatus patch) {
    if (hidden.Contains(id)) return;
    string launch = (settings.AppLaunchPaths != null && settings.AppLaunchPaths.TryGetValue(id, out string lp) && !string.IsNullOrWhiteSpace(lp)) ? lp : exePath;
    bool patched = patch?.State == PatchState.Patched;
    bool needsPatch = patch != null && patch.State == PatchState.Unpatched;
    bool routed = enabled && bridgeActive && !pendingApply;
    string badgeText = !enabled ? "Off" : (patched ? (routed ? "Patched · Routed" : "Patched") : (needsPatch ? "Needs patch" : (routed ? "Routed" : (bridgeActive ? "Pending apply" : "Ready"))));
    string badgeTone = !enabled ? "muted" : (patched ? "good" : (needsPatch ? "warn" : (routed ? "good" : (bridgeActive ? "warn" : "info"))));
    cards.Add(new {
     id, name, category, domains, enabled,
     isRunning = IsAppRunning(id, launch, running),
     exePath = launch ?? "",
     patchPath = patch?.TargetPath ?? launch ?? "",
     patchTargetId = patch != null ? patch.TargetId.ToString() : "",
     patched, needsPatch,
     routable = true,
     hasPatcher = patch != null,
     patchState = patch != null ? patch.State.ToString() : "",
     patchStateLabel = patch?.StateLabel ?? "",
     patchMessage = patch?.Message ?? "",
     patchVersion = patch?.Version ?? "",
     canApplyPatch = patch?.CanApply ?? false,
     canDryRun = patch?.CanDryRun ?? false,
     canRestore = patch?.CanRestore ?? false,
     patchUpdated = patch?.UpdatedSinceLastPatch ?? false,
     patchReport = patch != null && patchReports.TryGetValue(patch.TargetId.ToString(), out var rep) ? rep : null,
     backupVerified = patch?.HasVaultBackup ?? false,
     profileId = ResolveProfileLabel(id),
     iconDataUrl = ExtractIconDataUrl(launch),
     badgeText, badgeTone,
     health = Health(id),
     removable = id != "antigravity" && id != "claude-desktop" && id != "claude-cli" && id != "cline"
    });
   }

   string agExe = AppIcons.FindBuiltInExe(0, null, null);
   string cdExe = AppIcons.FindBuiltInExe(1, null, null);
   string ccExe = ClaudeGuard.DiscoverClaudeExecutables().FirstOrDefault(c =>
    c.IndexOf(@"\.local\bin\", StringComparison.OrdinalIgnoreCase) >= 0 ||
    c.IndexOf(@"\npm\", StringComparison.OrdinalIgnoreCase) >= 0) ?? "";
   string dcExe = AppIcons.FindBuiltInExe(3, null, null);
   string clExe = FindClineHost();

   AddBuiltIn("antigravity", "Antigravity", "ai", "daily-cloudcode-pa.googleapis.com · gemini.google.com", settings.Ide, agExe, FindPatch(PatchTargetId.Antigravity));
   AddBuiltIn("claude-desktop", "Claude Desktop", "ai", "claude.com · sso.claude.com · api.anthropic.com", settings.Gemini, cdExe, FindPatch(PatchTargetId.ClaudeDesktop));
   AddBuiltIn("claude-cli", "Claude CLI", "ai", "api.anthropic.com · claude.ai", settings.Cli, ccExe, FindPatch(PatchTargetId.ClaudeCli));
   AddBuiltIn("cline", "Cline", "ai", "api.anthropic.com · claude.ai (Anthropic provider)", settings.Cline, clExe, FindPatch(PatchTargetId.Cline));

   // Standalone card for EVERY detected installed browser!
   foreach (var b in detectedBrowsers) {
    string bid = "browser:" + b.Id;
    if (hidden.Contains(bid)) continue;
    bool on = settings.BrowserStates != null && settings.BrowserStates.TryGetValue(b.Id, out bool bv) ? bv : settings.Google;
    cards.Add(new {
     id = bid,
     browserId = b.Id,
     name = b.Name,
     category = "browser",
     domains = "claude.ai · gemini.google.com · chatgpt.com · .openai.com",
     enabled = on,
     isRunning = IsAppRunning(bid, b.Exe, running),
     exePath = b.Exe ?? "",
     patchPath = b.Exe ?? "",
     patchTargetId = "",
     patched = false,
     needsPatch = false,
     routable = true,
     hasPatcher = false,
     backupVerified = false,
     profileId = ResolveProfileLabel(bid),
     health = Health(bid),
     iconDataUrl = ExtractIconDataUrl(b.Exe),
     badgeText = !on ? "Off" : (bridgeActive && !pendingApply ? "Routed" : (bridgeActive ? "Pending apply" : "Ready")),
     badgeTone = !on ? "muted" : (bridgeActive && !pendingApply ? "good" : (bridgeActive ? "warn" : "info")),
     removable = true
    });
   }

   AddBuiltIn("discord", "Discord", "comms", "discord.com · gateway.discord.gg", settings.Discord, dcExe, null);

   if (settings.CustomApps != null) {
    foreach (var c in settings.CustomApps) {
     cards.Add(new {
      id = "custom:" + c.Id,
      name = c.Name,
      category = "custom",
      // NRPT routes DNS namespaces, not processes: a custom .exe has no AI domains,
      // so this card is a launcher + running tracker and never changes routing.
      domains = "Launcher only · no DNS domains assigned",
      enabled = c.Enabled,
      isRunning = IsAppRunning("custom:" + c.Id, c.ExePath, running),
      exePath = c.ExePath ?? "",
      patchPath = c.ExePath ?? "",
      patchTargetId = "",
      patched = false,
      needsPatch = false,
      routable = false,
      hasPatcher = false,
      backupVerified = false,
      profileId = "auto",
      iconDataUrl = ExtractIconDataUrl(c.ExePath),
      badgeText = "Launcher only",
      badgeTone = "muted",
      removable = true
     });
    }
   }

   return cards;
  }

  List<object> BuildProfiles() {
   var list = new List<object>();
   var benchById = (lastBench?.Results ?? Array.Empty<ProfileResult>())
    .GroupBy(r => r.Id ?? "", StringComparer.OrdinalIgnoreCase)
    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
   HashSet<string> probing = null, finished = null;
   if (benchRunning) {
    lock (benchLock) {
     foreach (var kv in liveBench) benchById[kv.Key] = kv.Value;
     finished = new HashSet<string>(liveBenchDone, StringComparer.OrdinalIgnoreCase);
     probing = new HashSet<string>(liveBench.Keys.Where(k => !liveBenchDone.Contains(k)), StringComparer.OrdinalIgnoreCase);
    }
   }

   foreach (var p in ProfileCatalog.BuiltIn.Profiles) {
    benchById.TryGetValue(p.Id, out var r);
    string liveState = !benchRunning ? "" : (probing.Contains(p.Id) ? "probing" : (finished.Contains(p.Id) ? "done" : "queued"));
    int totalDom = r?.Domains?.Length ?? 0;
    int okDom = r?.Domains?.Count(d => d.Resolved && d.TlsOk) ?? 0;
    int covPct = totalDom > 0 ? (int)Math.Round(100.0 * okDom / totalDom) : (r != null && r.Attempts > 0 ? (int)Math.Round(r.Availability * 100) : -1);
    string status = r == null ? "untested" : (r.DomainsOk || (r.Alive && covPct >= 90) ? "healthy" : (r.Alive || covPct > 0 ? "partial" : "unreachable"));

    list.Add(new {
     id = p.Id,
     host = p.Id,
     template = p.Template ?? "",
     servers = p.Servers ?? Array.Empty<string>(),
     region = p.Experimental ? "Reserve" : "Primary",
     reserve = p.Experimental,
     status,
     coveragePct = covPct,
     coverageRatio = totalDom > 0 ? $"{okDom}/{totalDom}" : (r != null ? $"{r.Successes}/{r.Attempts}" : "—"),
     medianPing = r != null && r.MedianMs >= 0 ? (long?)r.MedianMs : null,
     p95Ping = r != null && r.P95Ms >= 0 ? (long?)r.P95Ms : null,
     tlsHandshake = r != null && r.TlsMs >= 0 ? (long?)r.TlsMs : null,
     minPing = r != null && r.Samples != null && r.Samples.Length > 0 ? (long?)r.Samples[0] : null,
     maxPing = r != null && r.WorstMs >= 0 ? (long?)r.WorstMs : null,
     // onBridge = what the engine actually applied; selected = what the next Apply will use.
     onBridge = bridgeActive && string.Equals(appliedProfile, p.Id, StringComparison.OrdinalIgnoreCase),
     selected = string.Equals(settings.Profile, p.Id, StringComparison.OrdinalIgnoreCase),
     isWinner = lastBench != null && string.Equals(lastBench.Winner, p.Id, StringComparison.OrdinalIgnoreCase),
     plain = AdapterDns.ForProfile(p.Id) is { } pp ? new { primary = pp.Primary, alternate = pp.Alternate } : null,
     cat = LiveCatalog.For(liveCat, p.Id) is { } ce ? new { status = ce.status, reach = ce.reach, services = ce.services } : null,
     liveState
    });
   }
   return list;
  }

  // Called only by PushState (WebUiForm.Smooth.cs). Runs on the window's thread: nothing in here may wait for Windows, the disk or the network.
  void PushNow(string toastMsg, string toastTone) {
   var env = cachedEnv ?? new EnvReport();   // read by the live timer, off this thread
   int benchDone, benchTotal;
   lock (benchLock) { benchDone = liveBenchDone.Count; benchTotal = liveBenchTotal; }
   var payload = new {
    type = "state",
    version = AppInfo.Version,
    theme = string.IsNullOrWhiteSpace(settings.UiTheme) ? "obsidian" : settings.UiTheme,
    bridgeActive,
    busy,
    bridgeStep, bridgeSince = new DateTimeOffset(bridgeStepUtc == default ? DateTime.UtcNow : bridgeStepUtc, TimeSpan.Zero).ToUnixTimeMilliseconds(),
    pendingApply,
    activeProfile = settings.Profile,
    appliedProfile,
    benchWinner = lastBench?.Winner ?? "",
    benchRunning,
    benchDone,
    benchTotal,
    activeProxyIp,
    guardActive = killSwitchActive,              // the real Windows Firewall state, never the setting
    guardEnabled = settings.GuardClaude,
    // Not answered yet, or Windows could not say: what the last look found, never "off"
    elevated = new { state = (elevatedInfo == null || elevatedInfo.State == ElevatedStartupState.Unknown ? (settings.StartupTaskSeen ? ElevatedStartupState.On : ElevatedStartupState.Unknown) : elevatedInfo.State).ToString(), busy = elevatedBusy, admin = Program.IsAdmin() },
    guardPending, guardAuto = guardLocking ? guardAuto : "", guardSince = new DateTimeOffset(guardSinceUtc == default ? DateTime.UtcNow : guardSinceUtc, TimeSpan.Zero).ToUnixTimeMilliseconds(), guardRules,
    guardIncident = locationMon.RecentIncident is GuardIncident gi ? new { time = gi.Local.ToString("HH:mm"), reason = gi.Reason, @protected = gi.Protected } : null,
    guardLocation = settings.GuardLocation,
    blockedCountries = string.Join(", ", ClaudeLocationGuard.NormalizeCountries(settings.BlockedCountries).OrderBy(x => x)),
    anthropicUnsupported = string.Join(", ", ClaudeLocationGuard.AnthropicUnsupported),
    anthropicSource = ClaudeLocationGuard.SupportedListSource,
    locationChecking = checkingShown = locationMon.Checking || rechecking,
    claudeSafe = ClaudeSafe, guardShield = shieldMode is ShieldMode.Full or ShieldMode.Vpn, guardLockError = lockError,
    claudeBlockReason = ClaudeSafe ? "" : ClaudeBlockReason(),
    location = locationMon.Verdict == null ? null : new { safe = locationMon.Verdict.Safe, summary = locationMon.Verdict.Summary, reason = locationMon.Verdict.Reason, code = locationMon.Verdict.Code },
    env = new {
     vpnOrProxyActive = env.VpnOrProxyActive,
     hasOverlap = env.HasOverlap,
     hasConflict = env.HasConflict,
     proxyServer = env.ProxyServer,
     proxyOwner = env.ProxyOwner,
     proxyBypassedForAi = env.ProxyBypassedForAi,
     vpnSource = env.VpnSource,
     workingViaVpn = env.WorkingViaVpn,
     bannerText = env.BannerText,
     detailText = env.DetailText
    },
    settings = new {
     closeToTray = settings.CloseToTray,
     startHidden = settings.StartHidden,
     autoFailover = settings.AutoFailover,
     autoFlushDns = settings.AutoFlushDns,
     autostart = AutostartHelper.StartsWithWindows(elevatedInfo?.State, settings.StartupTaskSeen, AutostartHelper.PlainEntryWorks()),
     language = settings.Language
    },
    apps = BuildAppCards(),
    profiles = BuildProfiles(),
    logs = SnapshotLogs(),
    tg = BuildTgState(),
    zapret = BuildZapretState(),
    pub = BuildPubState(),
    adns = BuildAdnsState(),
    direct = BuildDirectState(),
    svcdns = BuildServiceDnsState(),
    status = new { busy = statusBusy, time = statusAt == DateTime.MinValue ? "" : statusAt.ToString("HH:mm:ss"),
     items = AppProbe.Services.Where(s => liveStatus.ContainsKey(s.Key)).Select(s => { var r = liveStatus[s.Key]; return new { key = s.Key, label = s.Label, r.verdict, r.detail, r.ms }; }).ToArray() },
    appBest = appBest, appBestBusy,
    sub = subRes == null && !subBusy ? null : new { busy = subBusy, steps = subRes?.steps.Select(x => new { x.route, x.ok, x.detail, x.ms }).ToArray(), count = subRes?.count ?? 0, route = subRes?.route ?? "", protocols = subRes?.protocols ?? Array.Empty<string>() },
    smartCat = liveCat == null ? null : new { liveCat.time, liveCat.error, busy = liveCatBusy, stale = LiveCatalog.Stale(liveCat),
     fresh = liveCat.entries.Where(e => e.ours == "" && e.status != "retired").Select(e => new { e.name, e.protocol, e.url, e.status, e.reach, e.services }).ToArray(),
     matched = liveCat.entries.Count(e => e.ours != "") },
    lang = settings.UiLanguage == "ru" ? "ru" : "en",
    hostsConflicts = hostsConflicts.Select(h => new { host = h.Host, ip = h.Ip, line = h.Line }).ToArray(),
    siteCheck = lastSiteCheck,
    siteCheckRunning,
    tgRoutes, tgRoutesBusy,
    ports = portScan, portsBusy = portScanBusy,
    net = netReport, netBusy,
    toast = toastMsg != null ? new { msg = toastMsg, tone = toastTone } : null
   };
   string json = JsonSerializer.Serialize(payload);
   lastLiveSignature = LiveSignature(cachedRunning, env);
   try { BeginInvoke((Action)(() => { try { web.CoreWebView2?.PostWebMessageAsJson(json); } catch { } })); } catch { }
  }

  object[] SnapshotLogs() { lock (logs) return logs.Take(150).ToArray(); }

  // ---- Live refresh: running pills, Launch buttons and VPN/proxy banners stay current without user action.
  void StartLiveTimer() {
   if (liveTimer != null) return;
   liveTimer = new System.Windows.Forms.Timer { Interval = 4000 };
   liveTimer.Tick += async (_, __) => await LiveTickAsync();
   liveTimer.Start();
   _ = LiveTickAsync();
   StartPinTimer();
  }

  async Task LiveTickAsync() {
   if (liveTickInFlight || busy || exiting || IsDisposed || web.CoreWebView2 == null) return;
   if (!Seen) return;
   liveTickInFlight = true;
   try {
    bool active = bridgeActive;
    var ns = RoutedNamespaces().ToArray();
    var snap = await Task.Run(() => (Running: SnapshotRunningProcesses(), Env: EnvironmentInspector.Inspect(active, false, ""), Hosts: SiteDoctor.ConflictsWith(ns)));
    if (IsDisposed || busy) return;
    cachedRunning = snap.Running;
    cachedEnv = snap.Env;
    string hostsSig = string.Join(",", snap.Hosts.Select(h => h.Host + "=" + h.Ip));
    bool hostsChanged = hostsSig != string.Join(",", hostsConflicts.Select(h => h.Host + "=" + h.Ip));
    hostsConflicts = snap.Hosts;
    string zBefore = zapretStatus.State + zapretStatus.Strategy + zapretStatus.Foreign + (zapretTests?.time ?? "");
    if (zapretOp == "") { await Task.Run(RefreshZapretNow); if (zBefore != zapretStatus.State + zapretStatus.Strategy + zapretStatus.Foreign + (zapretTests?.time ?? "")) hostsChanged = true; }
    if (hostsChanged || LiveSignature(snap.Running, snap.Env) != lastLiveSignature) PushState();
   } catch { } finally { liveTickInFlight = false; }
  }

  string LiveSignature(HashSet<string> running, EnvReport env) {
   var sb = new System.Text.StringBuilder();
   if (env != null) sb.Append(env.VpnOrProxyActive).Append('|').Append(env.HasOverlap).Append('|').Append(env.ProxyOwner).Append('|').Append(env.HasConflict).Append('|').Append(env.ProxyBypassedForAi).Append('|').Append(env.VpnSource).Append('|').Append(env.ProxyServer).Append('#');
   if (running != null) {
    // only the processes the cards care about
    foreach (string n in new[] { "Antigravity", "language_server", "Claude", "claude", "Discord", "brave", "chrome", "msedge", "firefox", "opera", "vivaldi", "Telegram", "winws", "winws2" })
     sb.Append(running.Contains(n) ? '1' : '0');
    if (settings.CustomApps != null)
     foreach (var c in settings.CustomApps) sb.Append(running.Contains(Path.GetFileNameWithoutExtension(c.ExePath ?? "")) ? '1' : '0');
    foreach (var b in detectedBrowsers) sb.Append(running.Contains(Path.GetFileNameWithoutExtension(b.Exe ?? "")) ? '1' : '0');
   }
   return sb.ToString();
  }

  void InvalidateSystemSnapshot() { _ = LiveTickAsync(); }

  async void OnWebMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e) {
   try {
    using var doc = JsonDocument.Parse(e.WebMessageAsJson);
    var root = doc.RootElement;
    string cmd = root.TryGetProperty("cmd", out var c) ? c.GetString() : "";
    if (cmd != "init" && cmd != "window:drag" && cmd != "apps:search") {
     string raw = e.WebMessageAsJson;
     FileLog.Write("UI", "CMD", raw.Length > 400 ? raw.Substring(0, 400) + "…" : raw);
    }
    switch (cmd) {
     case "init":
      PushState();
      break;
     case "tgproxy:toggle": {
      settings.TgProxyEnabled = !settings.TgProxyEnabled;
      settings.Save();
      if (settings.TgProxyEnabled) await StartTgAsync(); else await StopTgAsync();
      PushState(settings.TgProxyEnabled ? (tg.IsRunning ? "TG Proxy is on" : tg.Detail) : "TG Proxy is off", settings.TgProxyEnabled && !tg.IsRunning && tg.State != "Starting" ? "warn" : "good");
      break;
     }
     case "tgproxy:restart":
      await StopTgAsync();
      if (settings.TgProxyEnabled) await StartTgAsync();
      PushState("TG Proxy restarted");
      break;
     case "tgproxy:setLan": {
      settings.TgProxyAllowLan = root.GetProperty("value").GetBoolean();
      settings.Save();
      if (tg.IsRunning) { await StopTgAsync(); await StartTgAsync(); }
      PushState(settings.TgProxyAllowLan ? "LAN access on — phones on your Wi-Fi can use the LAN link (Windows Firewall may ask once)" : "LAN access off — local only");
      break;
     }
     case "tgproxy:setSysProxy": {
      settings.TgProxyUseSystemProxy = root.GetProperty("value").GetBoolean();
      settings.Save();
      if (tg.IsRunning) { await StopTgAsync(); await StartTgAsync(); }
      PushState(settings.TgProxyUseSystemProxy ? "Telegram proxy will go through the Windows system proxy/VPN when it is on" : "Telegram proxy connects directly");
      break;
     }
     case "tgproxy:setHttpFallback": {
      settings.TgProxyCfHttpFallback = root.GetProperty("value").GetBoolean();
      settings.Save();
      if (tg.IsRunning) { await StopTgAsync(); await StartTgAsync(); }
      PushState(settings.TgProxyCfHttpFallback ? "Port-80 fallback on — timed-out Cloudflare routes retry over plain HTTP" : "Port-80 fallback off — Cloudflare routes use TLS only");
      break;
     }
     case "tgproxy:setWorker": {
      string raw = root.TryGetProperty("value", out var wv) ? (wv.GetString() ?? "") : "";
      string host = TgProxyManager.NormalizeWorkerDomain(raw);
      if (!string.IsNullOrWhiteSpace(raw) && host == null) { PushState("That is not a valid domain — paste e.g. my-tg.yourname.workers.dev", "warn"); break; }
      settings.TgProxyWorkerDomain = host ?? "";
      settings.Save();
      if (tg.IsRunning) { await StopTgAsync(); await StartTgAsync(); }
      PushState(host == null ? "Own Cloudflare Worker removed" : $"Own Cloudflare Worker set: {host}", host == null ? "info" : "good");
      break;
     }
     case "tgproxy:setPort": {
      int port = root.GetProperty("value").GetInt32();
      if (port < 1024 || port > 65535) { PushState("Port must be between 1024 and 65535", "warn"); break; }
      if (port != settings.TgProxyPort) {
       var holder = await Task.Run(() => PortUsage.Holder(port));
       if (holder != null) { PushState($"Port {port} is already used by {holder.process} (pid {holder.pid}){(holder.label != "" ? " — " + holder.label : "")}. Pick another.", "warn"); break; }
      }
      settings.TgProxyPort = port;
      settings.Save();
      if (tg.IsRunning) { await StopTgAsync(); await StartTgAsync(); }
      PushState($"TG Proxy port set to {port}");
      break;
     }
     case "tgproxy:newSecret":
      settings.TgProxySecret = "";
      TgProxyManager.EnsureSecret(settings);
      if (tg.IsRunning) { await StopTgAsync(); await StartTgAsync(); }
      PushState("New proxy secret generated — reconnect Telegram with the new link", "good");
      break;
     case "tgproxy:connect": {
      if (!tg.IsRunning) { settings.TgProxyEnabled = true; settings.Save(); await StartTgAsync(); }
      if (string.IsNullOrWhiteSpace(tg.LocalLink)) { PushState(tg.Detail == "" ? "TG Proxy is not running" : tg.Detail, "warn"); break; }
      try {
       Process.Start(new ProcessStartInfo { FileName = tg.LocalLink, UseShellExecute = true });
       PushLog("OK", "Opened tg://proxy link in Telegram Desktop");
       PushState("Telegram opened — confirm \"Connect proxy\" in Telegram", "good");
      } catch (Exception ex) { PushState("Could not open Telegram (is Telegram Desktop installed?): " + ex.Message, "warn"); }
      break;
     }
     case "tgproxy:copyLink": {
      string kind = root.TryGetProperty("kind", out var kEl) ? kEl.GetString() : "local";
      string link = kind == "lan" ? tg.LanLink : tg.LocalLink;
      if (string.IsNullOrWhiteSpace(link)) { PushState("Start the proxy first", "warn"); break; }
      try { Clipboard.SetText(link); PushState(kind == "lan" ? "LAN link copied — send it to your phone" : "Link copied", "good"); } catch (Exception ex) { PushState("Clipboard error: " + ex.Message, "warn"); }
      break;
     }
     case "tgproxy:import": {
      string src = root.TryGetProperty("path", out var pEl2) ? pEl2.GetString() : "";
      if (string.IsNullOrWhiteSpace(src)) {
       using var dlg = new OpenFileDialog { Title = "Select tg-ws-proxy.exe (e.g. NetZapret\\engines\\tg-ws-proxy)", Filter = "tg-ws-proxy.exe|tg-ws-proxy.exe|Executables (*.exe)|*.exe", CheckFileExists = true };
       if (dlg.ShowDialog(this) != DialogResult.OK) break;
       src = dlg.FileName;
      }
      var r = tg.Import(src);
      if (r.Ok && settings.TgProxyEnabled) await StartTgAsync();
      PushState(r.Detail, r.Ok ? (tg.EngineVerified ? "good" : "warn") : "warn");
      break;
     }
     case "zapret:start": {
      string name = root.TryGetProperty("name", out var zn) && Zapret.IsStrategy(zn.GetString()) ? zn.GetString() : ZapretSelected();
      if (root.TryGetProperty("yt", out var zy) && Zapret.YtModes.Contains(zy.GetString())) settings.ZapretYtMode = zy.GetString();   // the mode the test found for it
      settings.ZapretStrategy = name; settings.Save();
      var zs = zapretStatus;
      bool sameConfig = zs.ServiceExists && zs.Installed && zs.Strategy == name && zs.YtMode == settings.ZapretYtMode && zs.GameMode == settings.ZapretGameFilter && zs.Vpn == settings.ZapretVpnRevive
       && await Task.Run(Zapret.ClaudeBypassCurrent);   // otherwise set it up again with Claude's present address
      if (sameConfig && !zs.Running) {
       // already installed with these settings: start the service directly (users may), elevate only if refused
       await ZapretActionAsync("start", $"Starting zapret: {name}…", async () => {
        bool ok = await Task.Run(() => Zapret.TryStartStop(true, out _));
        return ok ? (true, $"zapret running: {name}") : await Zapret.RunElevatedAsync(new[] { "start" });
       });
      } else {
       await ZapretActionAsync("apply", $"Switching zapret to {name} — approve the admin prompt…", () => ZapretApply(name));
      }
      break;
     }
     case "zapret:stop":
      await ZapretActionAsync("stop", "Stopping zapret…", async () => {
       bool ok = await Task.Run(() => Zapret.TryStartStop(false, out _));
       return ok ? (true, "zapret stopped") : await Zapret.RunElevatedAsync(new[] { "stop" });
      });
      break;
     case "zapret:stopForeign":
      await ZapretActionAsync("stopForeign", "Stopping the other zapret — approve the admin prompt…", () => Zapret.RunElevatedAsync(new[] { "stopforeign" }));
      break;
     case "zapret:select": {
      string name = root.TryGetProperty("name", out var zn2) ? zn2.GetString() : "";
      if (Zapret.IsStrategy(name)) { settings.ZapretStrategy = name; settings.Save(); PushState(); }
      break;
     }
     case "zapret:line": {
      // asked by the Unblock page while it is open; a running test measures for itself
      if (lineBusy || zapretOp != "" || !Visible || WindowState == FormWindowState.Minimized) break;
      lineBusy = true;
      try {
       var l = Task.Run(Line.Measure); var d = Task.Run(() => Zapret.MeasureDiscord(Zapret.DiscordUrl, 1));
       await Task.WhenAll(l, d);
       lineNow = l.Result; discordNow = d.Result.Answer; PushState();
      } finally { lineBusy = false; }
      break;
     }
     case "zapret:setYt": {
      string v = root.TryGetProperty("value", out var yv) ? yv.GetString() : "";
      if (Zapret.YtModes.Contains(v)) { settings.ZapretYtMode = v; settings.Save(); PushState(zapretStatus.Running ? "YouTube mode saved — press Apply to use it" : null); }
      break;
     }
     case "zapret:setGame": {
      string v = root.TryGetProperty("value", out var gv) ? gv.GetString() : "";
      if (Zapret.GameModes.Contains(v)) { settings.ZapretGameFilter = v; settings.Save(); PushState(zapretStatus.Running ? "Game filter saved — press Apply to use it" : null); }
      break;
     }
     case "zapret:setVpn": {
      int v = root.TryGetProperty("value", out var vv) && vv.TryGetInt32(out int vi) ? vi : -1;
      if (v == 0 || Zapret.VpnById(v) != null) {
       settings.ZapretVpnRevive = v; settings.Save();
       PushState(zapretStatus.Running ? "VPN revive saved — press Apply to use it" : (v == 0 ? "VPN revive off" : $"VPN revive #{v} will be used on the next Start"));
      }
      break;
     }
     case "zapret:sites": {
      if (root.TryGetProperty("popular", out var pop)) settings.ZapretPopularSites = pop.GetBoolean();
      if (root.TryGetProperty("value", out var sv)) settings.ZapretSites = string.Join(", ", Zapret.ParseSites((sv.GetString() ?? "").Replace(Zapret.PopularToken, "")).Except(Zapret.DefaultSites));
      settings.Save();
      var sites = ZapretSiteList();
      zapretSiteCheck.Clear();
      if (!zapretStatus.Installed) { PushState("Sites saved — press Start to use them", "good"); break; }
      if (!Zapret.InstalledSites().SequenceEqual(sites))
       await ZapretActionAsync("sites", "Adding the sites to zapret — approve the admin prompt…", () => Zapret.RunElevatedAsync(new[] { "sites", ZapretSitesArg() }));
      if (Zapret.InstalledSites().SequenceEqual(sites)) await CheckZapretSitesAsync();
      break;
     }
     case "zapret:setClaude": {
      settings.ZapretForClaude = root.GetProperty("value").GetBoolean(); settings.Save();
      if (zapretStatus.Installed || zapretStatus.ServiceExists) {
       await ZapretActionAsync("autostart", settings.ZapretForClaude ? "Letting zapret carry Claude — approve the admin prompt…" : "Excluding Claude from zapret — approve the admin prompt…", () => Zapret.RunElevatedAsync(new[] { "claude", settings.ZapretForClaude ? "1" : "0" }));
       locationMon.Invalidate(); _ = GuardTickAsync(true);   // the path may have changed: ask Anthropic again
      } else PushState();
      break;
     }
     case "zapret:setAutostart": {
      settings.ZapretAutostart = root.GetProperty("value").GetBoolean(); settings.Save();
      if (zapretStatus.ServiceExists)
       await ZapretActionAsync("autostart", "Updating the zapret service — approve the admin prompt…", () => Zapret.RunElevatedAsync(new[] { "autostart", settings.ZapretAutostart ? "1" : "0" }));
      else PushState();
      break;
     }
     case "zapret:vpnMine": {
      settings.ZapretVpnMine = root.TryGetProperty("text", out var mt) ? (mt.GetString() ?? "") : ""; settings.Save();
      PushState($"{MineServers().Count} of your server(s) saved for the test");
      break;
     }
     case "zapret:vpnTest": {
      var targets = MineServers();
      foreach (var n in (pubNodes?.alive ?? new List<PublicNodes.Node>()).Where(n => n.security is "tls" or "reality" or "xtls")) {
       if (targets.Count >= 30) break;
       if (!targets.Any(x => x.host == n.host && x.port == n.port)) targets.Add(n);
      }
      if (targets.Count == 0) { PushState("Paste your VPN configs or refresh the public server list first"); break; }
      string tf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppIdentity.StorageName, "vpn-targets.txt");
      Directory.CreateDirectory(Path.GetDirectoryName(tf));
      File.WriteAllLines(tf, targets.Select(n => n.host + " " + n.port + " " + (string.IsNullOrWhiteSpace(n.sni) ? "" : n.sni.Replace(" ", ""))));
      await ZapretActionAsync("vpntest", $"Testing {Zapret.VpnStrategies().Count} VPN revive strategies on {targets.Count} servers — approve the admin prompt (~3 min)…", () =>
       Zapret.RunElevatedAsync(new[] { "vpntest", ZapretSelected(), settings.ZapretYtMode, settings.ZapretGameFilter, tf }, onTick: () => {
        try { BeginInvoke((Action)(() => { vpnTests = Zapret.ReadVpnTests(); PushState(); })); } catch { }
       }));
      vpnTests = Zapret.ReadVpnTests();
      if (vpnTests != null && !vpnTests.running) {
       settings.ZapretVpnRevive = vpnTests.best; settings.Save();
       PushState(vpnTests.best > 0 ? $"Auto picked VPN revive #{vpnTests.best} — press Start / Apply to use it" : "Revive did not help on these servers — kept Off");
      }
      break;
     }
     case "zapret:test": {
      // optional "names": only test the strategies the user ticked; empty = every strategy
      var picked = new List<string>();
      if (root.TryGetProperty("names", out var zns) && zns.ValueKind == JsonValueKind.Array)
       picked = zns.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String)
        .Select(x => x.GetString()).Where(Zapret.IsStrategy).Distinct(StringComparer.Ordinal).ToList();
      int count = picked.Count > 0 ? picked.Count : Zapret.StrategyNames().Count;
      string which = picked.Count > 0 ? $"{count} selected" : $"all {count}";
      var testArgs = new List<string> { "test", settings.ZapretYtMode, settings.ZapretGameFilter };
      testArgs.AddRange(picked);
      await ZapretActionAsync("test", $"Testing {which} zapret strategies — approve the admin prompt (takes a few minutes)…", () =>
       Zapret.RunElevatedAsync(testArgs.ToArray(), onTick: () => {
        try { BeginInvoke((Action)(() => { zapretTests = Zapret.ReadTests(); PushState(); })); } catch { }
       }));
      break;
     }
     case "zapret:remove":
      await ZapretActionAsync("remove", "Removing zapret — approve the admin prompt…", () => Zapret.RunElevatedAsync(new[] { "remove" }));
      break;
     case "tgproxy:clearLog":
      tg.ClearLog();
      break;
     case "tgproxy:probe": {
      if (tgRoutesBusy) break;
      tgRoutesBusy = true; PushState();
      try {
       var logSnap = tg?.LogSnapshot(400) ?? Array.Empty<string>();
       string worker = TgProxyManager.NormalizeWorkerDomain(settings.TgProxyWorkerDomain);
       tgRoutes = await Task.Run(() => TgRoutes.ProbeAsync(logSnap, worker, lifeCts.Token));
       PushLog(tgRoutes.tone == "good" ? "OK" : "INFO", "Telegram routes: " + string.Join(" · ", tgRoutes.rows.Select(r => r.route + " " + (r.ok ? r.tlsMs + " ms" : r.error))));
      } catch (Exception ex) { PushLog("WARN", "Telegram route check failed: " + ex.Message); }
      finally { tgRoutesBusy = false; PushState(); }
      break;
     }
     case "net:flush": {
      if (netBusy != "") break;
      netBusy = "flush"; PushState(Program.IsAdmin() ? "Flushing DNS…" : "Flushing DNS — approve the admin prompt…");
      try {
       var (ok, d) = await Zapret.RunElevatedAsync(new[] { "netrepair", "flush" }, null, lifeCts.Token);
       PushLog(ok ? "OK" : "WARN", d); PushState(d, ok ? "good" : "warn");
      } catch (Exception ex) { PushState("DNS flush failed: " + ex.Message, "warn"); }
      finally { netBusy = ""; PushState(); }
      break;
     }
     case "net:check": {
      if (netBusy != "") break;
      netBusy = "check"; PushState();
      try { netReport = await Task.Run(() => NetRepair.CheckAsync(bridgeActive, lifeCts.Token)); PushLog(netReport.online ? "OK" : "WARN", "Internet check: " + netReport.verdict); }
      catch (Exception ex) { PushLog("WARN", "Internet check failed: " + ex.Message); }
      finally { netBusy = ""; PushState(); }
      break;
     }
     case "net:quick": {
      if (netBusy != "") break;
      netBusy = "quick"; PushState("Repairing — approve the admin prompt…");
      var steps = new List<string>();
      try {
       var before = netReport ?? await Task.Run(() => NetRepair.CheckAsync(bridgeActive, lifeCts.Token));
       if (bridgeActive) { await ApplyBridgeAsync(false); steps.Add(bridgeActive ? "Could not turn the bridge off" : "Turned the AI DNS bridge off (its rules removed)"); }
       var (args, userSteps) = NetRepair.PrepareQuick(before);
       steps.AddRange(userSteps);
       var (ok, d) = await Zapret.RunElevatedAsync(args, null, lifeCts.Token);
       steps.AddRange(ok ? d.Split("; ") : new[] { "Admin part skipped: " + d });
       foreach (var s in steps) PushLog("INFO", "Repair: " + s);
       await Task.Delay(1500);   // let DHCP/DNS settle before checking again
       netReport = await Task.Run(() => NetRepair.CheckAsync(bridgeActive, lifeCts.Token));
       netReport.steps = steps;
       PushState(netReport.online ? "Repair done — internet works" : "Repair done, still offline — see the checks", netReport.online ? "good" : "warn");
      } catch (Exception ex) { PushLog("WARN", "Repair failed: " + ex.Message); PushState("Repair failed: " + ex.Message, "warn"); }
      finally { netBusy = ""; PushState(); }
      break;
     }
     case "net:undo": {
      if (netBusy != "") break;
      netBusy = "undo"; PushState("Undoing the repair — approve the admin prompt if asked…");
      try {
       var (ok, d) = await Task.Run(() => NetRepair.Undo(a => Zapret.RunElevatedAsync(a, null, lifeCts.Token).GetAwaiter().GetResult()));
       PushLog(ok ? "OK" : "WARN", d);
       netReport = await Task.Run(() => NetRepair.CheckAsync(bridgeActive, lifeCts.Token));
       PushState(d, ok ? "good" : "warn");
      } catch (Exception ex) { PushState("Undo failed: " + ex.Message, "warn"); }
      finally { netBusy = ""; PushState(); }
      break;
     }
     case "net:deep": {
      if (netBusy != "") break;
      netBusy = "deep"; PushState("Resetting the network stack — approve the admin prompt…");
      try {
       var (ok, d) = await Zapret.RunElevatedAsync(new[] { "netrepair", "deep" }, null, lifeCts.Token);
       PushLog(ok ? "OK" : "WARN", "Deep repair: " + d);
       if (netReport != null) { netReport.rebootNeeded = ok; netReport.steps = new List<string> { d }; }
       else netReport = new NetReport { time = DateTime.Now.ToString("HH:mm:ss"), rebootNeeded = ok, verdict = d, tone = ok ? "info" : "warn", steps = new List<string> { d } };
       PushState(d, ok ? "info" : "warn");
      } catch (Exception ex) { PushState("Deep repair failed: " + ex.Message, "warn"); }
      finally { netBusy = ""; PushState(); }
      break;
     }
     case "net:reboot":
      try { Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/r /t 5 /c \"AI DNS: finishing the network reset\"") { CreateNoWindow = true, UseShellExecute = false }); PushState("Restarting in 5 seconds…", "info"); }
      catch (Exception ex) { PushState("Could not restart: " + ex.Message, "warn"); }
      break;
     case "net:browser": {
      string url = root.TryGetProperty("url", out var uEl) ? uEl.GetString() ?? "" : "";
      if (url == "chrome://net-internals/#dns" || url == "about:networking#dns") { try { Clipboard.SetText(url); PushState("Copied " + url + " — paste it into the address bar", "good"); } catch { } }
      break;
     }
     case "ports:scan": {
      if (portScanBusy) break;
      portScanBusy = true; PushState();
      try {
       int tgPort = settings.TgProxyPort;
       portScan = await Task.Run(() => PortUsage.Scan(tgPort));
      } catch (Exception ex) { PushLog("WARN", "Port scan failed: " + ex.Message); }
      finally { portScanBusy = false; PushState(); }
      break;
     }
     case "doctor:checkSite": {
      if (siteCheckRunning) break;
      string q = root.TryGetProperty("query", out var qEl2) ? qEl2.GetString() ?? "" : "";
      siteCheckRunning = true;
      PushState();
      try {
       bool active = bridgeActive;
       var ns = RoutedNamespaces().ToArray();
       var res = await Task.Run(() => SiteDoctor.CheckAsync(q, ns, active, lifeCts.Token));
       lastSiteCheck = new {
        host = res.Host, verdict = res.Verdict, tone = res.Tone, summary = res.Summary, action = res.Action, actionLabel = res.ActionLabel,
        routed = res.Routed, elapsedMs = res.ElapsedMs, time = DateTime.Now.ToString("HH:mm:ss"),
        steps = res.Steps.Select(st => new { id = st.Id, title = st.Title, tone = st.Tone, summary = st.Summary, details = st.Details }).ToArray()
       };
       PushLog(res.Tone == "good" ? "OK" : "INFO", $"Site check {res.Host}: {res.Verdict}");
       if (res.Host != "") _ = FindSiteIpsAsync(res.Host);
      } catch (Exception ex) {
       PushLog("WARN", "Site check failed: " + ex.Message);
      } finally {
       siteCheckRunning = false;
       PushState();
      }
      break;
     }
     case "hosts:open":
      try { Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = "/select,\"" + SiteDoctor.HostsPath + "\"", UseShellExecute = true }); } catch { }
      break;
     case "logs:openFolder":
      try {
       Directory.CreateDirectory(FileLog.Folder);
       string target = File.Exists(FileLog.CurrentFile) ? "/select,\"" + FileLog.CurrentFile + "\"" : "\"" + FileLog.Folder + "\"";
       Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = target, UseShellExecute = true });
      } catch (Exception ex) { PushState("Cannot open log folder: " + ex.Message, "warn"); }
      break;
     case "logs:clear":
      lock (logs) logs.Clear();
      PushState();
      break;
     case "logs:copy": {
      var sb = new System.Text.StringBuilder();
      sb.AppendLine($"AI DNS v{AppInfo.Version} · {DateTime.Now:yyyy-MM-dd HH:mm:ss} · bridge {(bridgeActive ? "active" : "off")} · resolver {appliedProfile}");
      sb.AppendLine("--- app log ---");
      foreach (var l in SnapshotLogs().Reverse()) sb.AppendLine(JsonSerializer.Serialize(l));
      if (tg != null) { sb.AppendLine("--- tg-ws-proxy ---"); foreach (var l in tg.LogSnapshot(300)) sb.AppendLine(l); }
      sb.AppendLine("--- full log (last 400 lines of " + Path.GetFileName(FileLog.CurrentFile) + ") ---");
      sb.AppendLine(FileLog.Tail(400));
      string text = System.Text.RegularExpressions.Regex.Replace(sb.ToString(), @"[0-9a-fA-F]{32,}", "<hex>");   // secrets/hashes
      text = text.Replace(Environment.UserName, "<user>");
      try { Clipboard.SetText(text); PushState("Sanitized log copied to clipboard", "good"); } catch (Exception ex) { PushState("Clipboard error: " + ex.Message, "warn"); }
      break;
     }
     case "patch:clearReport": {
      string t = root.TryGetProperty("patchTargetId", out var tEl) ? tEl.GetString() ?? "" : "";
      patchReports.Remove(t);
      PushState();
      break;
     }
     case "window:minimize":
      WindowState = FormWindowState.Minimized;
      break;
     case "window:maximize":
      WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
      break;
     case "window:close":
      Close();
      break;
     case "app:reopenAdmin":
      if (Program.IsAdmin()) break;
      PushState(L.En ? "Approve the Windows prompt…" : "Подтвердите запрос Windows…");
      if (await Task.Run(AdminReopen.Start)) { exiting = true; Close(); }
      else PushState(L.En ? "Not reopened — the prompt was declined" : "Не перезапущено — запрос отклонён", "warn");
      break;
     case "window:exit":
      exiting = true;
      Close();
      break;
     case "window:drag":
      ReleaseCapture();
      SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
      break;
     case "theme:set": {
      string theme = root.GetProperty("theme").GetString() ?? "obsidian";
      settings.UiTheme = theme;
      BackColor = ShellColor(theme);
      settings.Save();
      PushState("Theme switched to " + theme);
      break;
     }
     case "app:toggle": {
      string id = root.GetProperty("id").GetString() ?? "";
      ToggleApp(id);
      break;
     }
     case "app:profile":
     case "profile:select": {
      // Windows NRPT holds ONE resolver for every routed namespace, so this is a bridge-wide choice.
      if (busy) break;
      string prof = root.GetProperty("profileId").GetString() ?? "";
      if (prof == "auto") prof = lastBench?.Winner ?? "";
      if (string.IsNullOrWhiteSpace(prof) || ProfileCatalog.BuiltIn.Find(prof) == null) {
       PushState("No benchmark winner yet — run Re-optimize first", "warn");
       break;
      }
      settings.Profile = prof;
      settings.Save();
      pendingApply = bridgeActive && !string.Equals(appliedProfile, prof, StringComparison.OrdinalIgnoreCase);
      PushLog("INFO", $"Bridge resolver selected: {prof}");
      PushState(pendingApply ? $"{prof} selected for all routed apps — Apply to switch" : (bridgeActive ? $"{prof} is already on the bridge" : $"{prof} selected — it is used when the bridge turns on"));
      break;
     }
     case "app:launch": {
      string id = root.GetProperty("id").GetString() ?? "";
      string path = root.TryGetProperty("path", out var pEl) ? pEl.GetString() : "";
      LaunchApp(id, path);
      _ = Task.Delay(1800).ContinueWith(_ => { try { BeginInvoke((Action)(async () => { lastLiveSignature = ""; await LiveTickAsync(); })); } catch { } });
      break;
     }
     case "app:remove": {
      string id = root.GetProperty("id").GetString() ?? "";
      RemoveApp(id);
      break;
     }
     case "settings:setLanguage": {
      string lv = root.TryGetProperty("value", out var lg) ? lg.GetString() : "en";
      settings.UiLanguage = lv == "ru" ? "ru" : "en"; settings.Save();
      L.En = settings.UiLanguage != "ru";
      PushState(settings.UiLanguage == "ru" ? "Interface language: Russian" : "Interface language: English", "good");
      // patcher texts come from a disk scan: refresh them afterwards, so the switch itself never waits for it
      string scanLang = settings.UiLanguage;
      try {
       var scanned = (await Task.Run(() => PatchScanner.Scan(BuildPatchScanOptions()))).ToList();
       if (!IsDisposed && scanLang == settings.UiLanguage) { patchStatuses = scanned; PushState(); }
      } catch { }
      break;
     }
     case "pub:ack":
      settings.PublicNodesAcknowledged = root.TryGetProperty("value", out var pa) && pa.GetBoolean(); settings.Save();
      PushState(settings.PublicNodesAcknowledged ? "Public servers unlocked — use them only when nothing else works" : "Public servers locked");
      break;
     case "status:refresh":
      await RefreshStatusAsync();
      break;
     case "app:bestFor": {
      if (appBestBusy) break;
      string aid = root.TryGetProperty("id", out var ai) ? ai.GetString() ?? "" : "";
      string key = AppProbe.KeyForApp(aid);
      var svc = AppProbe.Get(key);
      if (svc == null) { PushState("This app has no live check yet", "warn"); break; }
      appBestBusy = true; appBest = new { appId = aid, label = svc.Label, rows = Array.Empty<object>() }; PushState($"Testing every resolver for {svc.Label}…");
      try {
       var profs = ProfileCatalog.BuiltIn.Profiles.ToList();
       using var gate = new SemaphoreSlim(8);
       var res = await Task.WhenAll(profs.Select(async p => {
        await gate.WaitAsync();
        try { return (p, await AppProbe.CheckWithResolverAsync(svc, AppProbe.Doh(p.Template, p.Servers), lifeCts.Token)); } finally { gate.Release(); }
       }));
       var rows = res.OrderBy(x => x.Item2.verdict == "works" ? 0 : 1).ThenBy(x => x.Item2.ms < 0 ? int.MaxValue : x.Item2.ms)
        .Select(x => (object)new { profile = x.p.Id, x.Item2.verdict, x.Item2.detail, x.Item2.ms, onBridge = bridgeActive && string.Equals(appliedProfile, x.p.Id, StringComparison.OrdinalIgnoreCase) }).ToArray();
       int ok = res.Count(x => x.Item2.verdict == "works");
       appBest = new { appId = aid, label = svc.Label, time = DateTime.Now.ToString("HH:mm:ss"), rows };
       PushLog("INFO", $"Best resolver for {svc.Label}: {ok}/{profs.Count} work" + (ok > 0 ? ", fastest " + ((dynamic)rows[0]).profile : ""));
      } catch (Exception ex) { PushLog("WARN", "Best-for-app test failed: " + ex.Message); }
      finally { appBestBusy = false; PushState(); }
      break;
     }
     case "sub:fetch": {
      if (subBusy) break;
      string url = root.TryGetProperty("url", out var su) ? (su.GetString() ?? "").Trim() : "";
      string ua = root.TryGetProperty("ua", out var sa) ? (sa.GetString() ?? "").Trim() : "";
      subBusy = true; subRes = new SubFetch.Result(); PushState();
      try {
       subRes = await SubFetch.FetchAsync(url, ua, r => { try { BeginInvoke((Action)(() => { subRes = r; PushState(); })); } catch { } }, lifeCts.Token);
       PushLog(subRes.count > 0 ? "OK" : "WARN", subRes.count > 0 ? $"Subscription fetched: {subRes.count} configs via {subRes.route}" : "Subscription fetch failed on every route");
      } finally { subBusy = false; PushState(subRes.count > 0 ? $"Got {subRes.count} configs — Copy, then Import from clipboard in your VPN app" : "No route could download the subscription", subRes.count > 0 ? "good" : "warn"); }
      break;
     }
     case "sub:copy":
      if (subRes == null || subRes.count == 0) break;
      try { Clipboard.SetText(subRes.body); PushState($"{subRes.count} configs copied — in Happ / v2rayN use Import from clipboard", "good"); } catch (Exception ex) { PushState("Clipboard error: " + ex.Message, "warn"); }
      break;
     case "sub:save": {
      if (subRes == null || subRes.count == 0) break;
      using var dlg = new SaveFileDialog { FileName = $"subscription-{DateTime.Now:yyyyMMdd-HHmm}.txt", Filter = "Subscription list (*.txt)|*.txt", Title = "Save subscription" };
      if (dlg.ShowDialog(this) == DialogResult.OK) { File.WriteAllText(dlg.FileName, subRes.body); PushState($"Saved {subRes.count} configs", "good"); }
      break;
     }
     case "cat:refresh":
      await LiveCatRefreshAsync();
      break;
     case string hc when hc.StartsWith("hostsfile:", StringComparison.Ordinal):
      await HandleHostsAsync(hc, root);
      break;
     case string gc when gc.StartsWith("games:", StringComparison.Ordinal):
      await HandleGamesAsync(gc, root);
      break;
     case "direct:refresh":
      directProcs = await Task.Run(() => { foreach (var t in DirectApps.Templates) DirectApps.TemplateExe(t); return DirectApps.RunningApps(); });
      PushState();
      break;
     case "direct:save": {
      if (root.TryGetProperty("apps", out var ap) && ap.ValueKind == System.Text.Json.JsonValueKind.Array) {
       var list = new List<DirectApps.Entry>();
       foreach (var de0 in ap.EnumerateArray().Take(50)) {
        string n = de0.TryGetProperty("name", out var ne) ? (ne.GetString() ?? "").Trim() : "";
        bool on = !de0.TryGetProperty("on", out var oe) || oe.ValueKind != System.Text.Json.JsonValueKind.False;
        string exe = de0.TryGetProperty("exe", out var xe) ? (xe.GetString() ?? "") : "";
        var ds = de0.TryGetProperty("domains", out var de) && de.ValueKind == System.Text.Json.JsonValueKind.Array
         ? de.EnumerateArray().Select(x => DirectApps.CleanDomain(x.GetString())).Where(x => x != null).Distinct().Take(100).ToArray() : Array.Empty<string>();
        if (n == "" && ds.Length == 0) continue;
        list.Add(new DirectApps.Entry { name = n == "" ? ds[0] : n, on = on, domains = ds, exe = exe });
       }
       DirectStore(list);
      }
      if (root.TryGetProperty("mode", out var mo)) {
       string m = mo.GetString() ?? "auto";
       var ch = DirectApps.DnsChoices.FirstOrDefault(c => c.Id == m);
       if (m == "auto") settings.DirectDns = "auto";
       else if (ch.Id != null) settings.DirectDns = ch.P1 + "," + ch.P2;
       else if (root.TryGetProperty("servers", out var sv) && sv.ValueKind == System.Text.Json.JsonValueKind.Array) {
        var ips = sv.EnumerateArray().Select(x => (x.GetString() ?? "").Trim()).Where(AdapterDns.ValidIp).Distinct().Take(2).ToArray();
        if (ips.Length > 0) settings.DirectDns = string.Join(",", ips);
       }
       settings.Save();
      }
      PushState();
      break;
     }
     case "direct:add": {
      if (directBusy) break;
      var list = DirectApps.Parse(settings.DirectApps);
      string tid = root.TryGetProperty("tpl", out var te) ? te.GetString() ?? "" : "";
      string proc = root.TryGetProperty("proc", out var pe2) ? pe2.GetString() ?? "" : "";
      var tpl = DirectApps.Templates.FirstOrDefault(t => t.Id == tid);
      if (tpl != null) {
       if (!list.Any(e => e.name == tpl.Name)) list.Add(new DirectApps.Entry { name = tpl.Name, domains = tpl.Domains, exe = DirectApps.TemplateExeCached(tpl) });
       DirectStore(list); PushState(tpl.Name + " added — press Apply", "good"); break;
      }
      string cid = root.TryGetProperty("custom", out var ce) ? ce.GetString() ?? "" : "";
      var ca = cid == "" ? null : settings.CustomApps?.FirstOrDefault(c => c.Id == cid);
      DirectApps.RunApp ra;
      if (ca != null) {
       // an app added on the Bridge page: detect from its process if it runs, else use a known list, else add it empty
       string pn = Path.GetFileNameWithoutExtension(ca.ExePath ?? "");
       ra = new DirectApps.RunApp { proc = pn, name = ca.Name, exe = ca.ExePath ?? "" };
       if (System.Diagnostics.Process.GetProcessesByName(pn).Length == 0) {
        if (list.Any(e => string.Equals(e.exe, ra.exe, StringComparison.OrdinalIgnoreCase) || string.Equals(e.name, ca.Name, StringComparison.OrdinalIgnoreCase))) { PushState("Start " + ca.Name + " and use it for a moment, then press Detect", "warn"); break; }
        var kt = DirectApps.TemplateFor(pn) ?? DirectApps.TemplateFor(ca.Name);
        if (!list.Any(e => string.Equals(e.exe, ra.exe, StringComparison.OrdinalIgnoreCase) || string.Equals(e.name, ca.Name, StringComparison.OrdinalIgnoreCase)))
         list.Add(new DirectApps.Entry { name = ca.Name, domains = kt?.Domains ?? Array.Empty<string>(), exe = ra.exe });
        DirectStore(list);
        PushState(kt != null ? ca.Name + " added with its known domains — press Apply" : ca.Name + " added. It isn't running, so type the domains it uses (or start it and click it under Running now)", kt != null ? "good" : "warn");
        break;
       }
      } else ra = directProcs.FirstOrDefault(r => r.proc == proc);
      if (ra == null) { PushState("That app is no longer running — refresh the list", "warn"); break; }
      directBusy = true; PushState("Looking at " + ra.name + "'s connections…");
      DirectApps.DetectResult dr = null;
      try { dr = await DirectApps.DetectAsync(ra.proc); } finally { directBusy = false; }
      var tp = DirectApps.TemplateFor(ra.proc);
      var entry = new DirectApps.Entry { name = ca?.Name ?? tp?.Name ?? ra.name, domains = dr?.domains ?? Array.Empty<string>(), exe = ra.exe };
      var ex = list.FirstOrDefault(e => string.Equals(e.name, entry.name, StringComparison.OrdinalIgnoreCase) || (entry.exe != "" && string.Equals(e.exe, entry.exe, StringComparison.OrdinalIgnoreCase)));
      if (ex != null) { ex.domains = ex.domains.Concat(entry.domains).Distinct().ToArray(); if (ex.exe == "") ex.exe = ra.exe; } else list.Add(entry);
      DirectStore(list);
      PushState(entry.domains.Length > 0 ? $"{entry.name}: found {entry.domains.Length} domains — check them, then Apply" : $"{entry.name} added, but no domains were found — type the ones it uses", entry.domains.Length > 0 ? "good" : "warn");
      break;
     }
     case "svc:save": {
      string sid = root.TryGetProperty("id", out var sidEl) ? sidEl.GetString() ?? "" : "";
      if (!ServiceDns.Services.Any(s => s.Id == sid)) break;
      string mode = root.TryGetProperty("mode", out var mEl) ? mEl.GetString() ?? "bridge" : "bridge";
      var srv = root.TryGetProperty("servers", out var sEl) && sEl.ValueKind == JsonValueKind.Array ? sEl.EnumerateArray().Select(x => x.GetString() ?? "").ToArray() : Array.Empty<string>();
      var bad = srv.Where(x => !string.IsNullOrWhiteSpace(x) && !ServiceDns.IsIp(x)).ToArray();
      if (bad.Length > 0) { PushState("Not an IP address: " + bad[0], "warn"); break; }
      var entries = ServiceDns.Parse(settings.ServiceDns);
      var en = entries.First(x => x.Id == sid);
      en.Mode = mode is "bridge" or "custom" or "system" ? mode : "bridge";
      en.Servers = ServiceDns.CleanServers(srv);
      settings.ServiceDns = entries.Where(x => x.Mode != "bridge" || x.Servers.Length > 0).Select(ServiceDns.Serialize).ToList();
      settings.Save();
      PushState();
      break;
     }
     case "svc:apply":
      await ApplyBridgeAsync(true);
      break;
     case "direct:apply": {
      if (directBusy) break;
      var list = DirectApps.Parse(settings.DirectApps);
      var servers = DirectApps.ResolveServers(settings.DirectDns, out _); var domains = DirectApps.ActiveDomains(list);
      if (domains.Length > 0 && servers.Length == 0) { PushState(settings.DirectDns == "auto" ? "Could not find your provider's DNS — pick Cloudflare or Google instead" : "Pick a DNS server first", "warn"); break; }
      directBusy = true; PushState("Applying direct apps — approve the admin prompt…");
      try {
       var (ok, detail) = await Zapret.RunElevatedAsync(new[] { "directdns", servers.Length > 0 ? string.Join(",", servers) : "-", domains.Length > 0 ? string.Join(",", domains) : "-" });
       if (ok) { settings.DirectApplied = domains.Length == 0 ? "" : DirectApps.Signature(servers, domains); settings.Save(); }
       PushLog(ok ? "OK" : "WARN", "Direct apps: " + detail);
       directBusy = false; PushState(detail, ok ? "good" : "warn");
      } finally { directBusy = false; }
      break;
     }
     case "adns:refresh":
      adnsList = await Task.Run(AdapterDns.List);
      PushState();
      break;
     case "adns:set": {
      if (adnsBusy) break;
      int idx = root.TryGetProperty("index", out var ie) && ie.TryGetInt32(out int iv) ? iv : 0;
      string p1 = root.TryGetProperty("primary", out var pe) ? (pe.GetString() ?? "").Trim() : "";
      string p2 = root.TryGetProperty("alternate", out var ae) ? (ae.GetString() ?? "").Trim() : "";
      bool auto = p1 == "" || p1 == "dhcp";
      if (idx <= 0 || (!auto && !AdapterDns.ValidIp(p1)) || (p2 != "" && !AdapterDns.ValidIp(p2))) { PushState("Enter valid IPv4 addresses (like 1.1.1.1)"); break; }
      adnsBusy = true; PushState("Changing adapter DNS — approve the admin prompt…");
      try {
       var (ok, detail) = await Zapret.RunElevatedAsync(new[] { "adapterdns", idx.ToString(), auto ? "dhcp" : p1, auto ? "" : p2 });
       PushLog(ok ? "OK" : "WARN", "Adapter DNS: " + detail);
       adnsList = await Task.Run(AdapterDns.List);
       adnsBusy = false; PushState(detail);
      } finally { adnsBusy = false; }
      break;
     }
     case "adns:test": {
      if (adnsBusy) break;
      var servers = new HashSet<string>();
      foreach (var p in AdapterDns.Builtin) { if (p.Primary != "") servers.Add(p.Primary); if (p.Alternate != "") servers.Add(p.Alternate); }
      foreach (var line in settings.AdapterDnsPresets ?? new List<string>()) foreach (var x in line.Split('|').Skip(1)) if (AdapterDns.ValidIp(x)) servers.Add(x);
      foreach (var a in adnsList ?? new()) foreach (var d in a.dns) if (AdapterDns.ValidIp(d)) servers.Add(d);
      if (root.TryGetProperty("extra", out var ex) && ex.ValueKind == System.Text.Json.JsonValueKind.Array) foreach (var x in ex.EnumerateArray()) { var v = x.GetString() ?? ""; if (AdapterDns.ValidIp(v)) servers.Add(v); }
      adnsBusy = true; PushState();
      try {
       var res = await Task.WhenAll(servers.Select(s => AdapterDns.TestAsync(s, lifeCts.Token)));
       adnsTests.Clear(); foreach (var r in res) adnsTests[r.server] = r;
       adnsVerdicts.Clear();
       var keys = new[] { "claude", "antigravity", "gemini", "chatgpt", "codex" };
       var vres = await Task.WhenAll(servers.Where(s => adnsTests[s].answered > 0).SelectMany(s => keys.Select(async k => (s, k, await AppProbe.CheckWithResolverAsync(AppProbe.Get(k), AppProbe.PlainDns(s), lifeCts.Token)))));
       foreach (var (s, k, r) in vres) { if (!adnsVerdicts.TryGetValue(s, out var d)) adnsVerdicts[s] = d = new(); d[k] = r; }
       adnsTestTime = DateTime.Now.ToString("HH:mm:ss");
      } finally { adnsBusy = false; PushState($"Tested {servers.Count} DNS servers"); }
      break;
     }
     case "adns:savePreset": {
      string n = root.TryGetProperty("name", out var ne) ? (ne.GetString() ?? "").Replace("|", " ").Trim() : "";
      string p1 = root.TryGetProperty("primary", out var pe) ? (pe.GetString() ?? "").Trim() : "";
      string p2 = root.TryGetProperty("alternate", out var ae) ? (ae.GetString() ?? "").Trim() : "";
      if (!AdapterDns.ValidIp(p1) || (p2 != "" && !AdapterDns.ValidIp(p2))) { PushState("Enter valid IPv4 addresses first"); break; }
      if (n == "") n = p1;
      settings.AdapterDnsPresets.RemoveAll(l => l.Split('|')[0] == n);
      settings.AdapterDnsPresets.Add(n + "|" + p1 + "|" + p2); settings.Save();
      PushState("Preset saved: " + n);
      break;
     }
     case "adns:deletePreset": {
      string n = root.TryGetProperty("name", out var ne) ? ne.GetString() ?? "" : "";
      settings.AdapterDnsPresets.RemoveAll(l => l.Split('|')[0] == n); settings.Save();
      PushState("Preset removed");
      break;
     }
     case "pub:refresh":
      if (!settings.PublicNodesAcknowledged) { PushState("Accept the warning first", "warn"); break; }
      await PubRefreshAsync();
      break;
     case "pub:copy": {
      if (!settings.PublicNodesAcknowledged) { PushState("Accept the warning first", "warn"); break; }
      if (PubStale()) await PubRefreshAsync();   // never hand out a list that has not been re-checked recently
      if (pubNodes == null || pubNodes.alive.Count == 0) { PushState("No working public servers right now", "warn"); break; }
      int max = root.TryGetProperty("max", out var pm) && pm.TryGetInt32(out int mv) ? Math.Clamp(mv, 1, PublicNodes.KeepBest) : 30;
      try { Clipboard.SetText(PublicNodes.ExportText(pubNodes, max)); PushState($"{Math.Min(max, pubNodes.alive.Count)} working servers copied — in Happ/v2rayN use Import from clipboard", "good"); }
      catch (Exception ex) { PushState("Clipboard error: " + ex.Message, "warn"); }
      break;
     }
     case "pub:save": {
      if (!settings.PublicNodesAcknowledged) { PushState("Accept the warning first", "warn"); break; }
      if (PubStale()) await PubRefreshAsync();   // never hand out a list that has not been re-checked recently
      if (pubNodes == null || pubNodes.alive.Count == 0) { PushState("No working public servers right now", "warn"); break; }
      using var dlg = new SaveFileDialog { FileName = $"public-servers-{DateTime.Now:yyyyMMdd-HHmm}.txt", Filter = "Subscription list (*.txt)|*.txt", Title = "Save working public servers" };
      if (dlg.ShowDialog(this) == DialogResult.OK) {
       File.WriteAllText(dlg.FileName, PublicNodes.ExportText(pubNodes, PublicNodes.KeepBest));
       PushState($"Saved {pubNodes.alive.Count} working servers", "good");
      }
      break;
     }
     case "clip:copy": {
      string text = root.TryGetProperty("text", out var ct) ? (ct.GetString() ?? "") : "";
      string what = root.TryGetProperty("what", out var cw) ? (cw.GetString() ?? "Text") : "Text";
      if (text.Length == 0 || text.Length > 4096) break;
      try { Clipboard.SetText(text); PushState($"{what} copied", "good"); } catch (Exception ex) { PushState("Clipboard error: " + ex.Message, "warn"); }
      break;
     }
     case "app:openFolder": {
      string p = root.TryGetProperty("path", out var op) ? (op.GetString() ?? "") : "";
      try {
       if (File.Exists(p)) Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + Path.GetFullPath(p) + "\"") { UseShellExecute = true });
       else if (Directory.Exists(p)) Process.Start(new ProcessStartInfo("explorer.exe", "\"" + Path.GetFullPath(p) + "\"") { UseShellExecute = true });
       else PushState("That path does not exist", "warn");
      } catch (Exception ex) { PushState("Could not open the folder: " + ex.Message, "warn"); }
      break;
     }
     case "app:autodetect":
      await RunAutoDetectAsync();
      break;
     case "app:add":
      AddCustomAppInteractive();
      break;
     case "app:addDetected": {
      string name = root.GetProperty("name").GetString() ?? "";
      string exePath = root.GetProperty("exePath").GetString() ?? "";
      AddDetectedApp(name, exePath);
      break;
     }
     case "apps:search": {
      string q = root.TryGetProperty("query", out var qEl) ? (qEl.GetString() ?? "") : "";
      HandleSearchInstalledApps(q);
      break;
     }
     case "app:browsePath": {
      string id = root.GetProperty("id").GetString() ?? "";
      BrowseAppPath(id);
      break;
     }
     case "bridge:toggle":
      await ApplyBridgeAsync(!bridgeActive);
      break;
     case "bridge:apply":
      await ApplyBridgeAsync(true);
      break;
     case "route:applyForApp": {
      string id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() : "";
      if (!string.IsNullOrWhiteSpace(id)) SetAppEnabled(id, true);
      await ApplyBridgeAsync(true);
      break;
     }
     case "profile:use": {
      string pid = root.GetProperty("profileId").GetString() ?? "";
      if (!string.IsNullOrWhiteSpace(pid)) {
       settings.Profile = pid;
       settings.Save();
       await ApplyBridgeAsync(true);
      }
      break;
     }
     case "benchmark:run":
      await RunBenchmarkAsync();
      break;
     case "patch:apply":
      await RunPatchActionAsync(root.GetProperty("patchTargetId").GetString(), "apply");
      break;
     case "patch:dryrun":
      await RunPatchActionAsync(root.GetProperty("patchTargetId").GetString(), "dryrun");
      break;
     case "patch:restore":
      await RunPatchActionAsync(root.GetProperty("patchTargetId").GetString(), "restore");
      break;
     case "guard:toggle":
      await ToggleGuardAsync();
      break;
     case "startup:elevated":
      await SwitchElevatedAsync(root.GetProperty("value").GetBoolean());
      break;
     case "guard:location":
      settings.GuardLocation = !settings.GuardLocation;
      settings.Save();
      locationMon.Reset();
      PushLog("INFO", L.En ? "Location guard " + (settings.GuardLocation ? "on" : "off") : "Защита местоположения " + (settings.GuardLocation ? "включена" : "выключена"));
      PushState(settings.GuardLocation ? "Location guard is on" : "Location guard is off", "info");
      _ = GuardTickAsync(true);
      break;
     case "guard:recheck":
      // Ask Anthropic again right now (the user's "Recheck now"): a new verdict replaces the old one at once.
      await RecheckLocationAsync();
      break;
     case "guard:countries": {
      string raw = root.TryGetProperty("value", out var cv) ? cv.GetString() ?? "" : "";
      var set = ClaudeLocationGuard.NormalizeCountries(new[] { raw });
      settings.BlockedCountries = set.OrderBy(x => x).ToList();   // extras on top of Anthropic's unsupported list; empty is valid
      settings.Save();
      locationMon.Reset();
      PushState("Blocked countries: " + settings.BlockedCountries.Count, "good");
      _ = GuardTickAsync(true);
      break;
     }
     case "proxy:bypass": {
      bool cur = EnvironmentInspector.IsProxyBypassedForAi();
      var res = EnvironmentInspector.SetProxyBypassForAi(!cur);
      InvalidateSystemSnapshot();
      PushLog(res.Ok ? "OK" : "WARN", res.Detail);
      PushState(res.Detail, res.Ok ? "good" : "warn");
      break;
     }
     case "settings:update": {
      string key = root.GetProperty("key").GetString() ?? "";
      bool val = root.GetProperty("value").GetBoolean();
      if (key == "closeToTray") settings.CloseToTray = val;
      else if (key == "startHidden") settings.StartHidden = val;
      else if (key == "autoFlushDns") settings.AutoFlushDns = val;
      else if (key == "autoFailover") settings.AutoFailover = val;
      else if (key == "autostart") { await SwitchAutostartAsync(val); break; }
      settings.Save();
      PushState("Saved settings");
      break;
     }
    }
   } catch (Exception ex) {
    FileLog.Exception("UI", "web message handler", ex);
    PushLog("WARN", "Action error: " + ex.Message);
    PushState(ex.Message, "warn");
   }
  }

  void ToggleApp(string id) {
   if (id == "antigravity") { settings.Ide = !settings.Ide; settings.Core = settings.Ide || settings.Cli || settings.Cline; }
   else if (id == "claude-desktop") settings.Gemini = !settings.Gemini;
   else if (id == "claude-cli") { settings.Cli = !settings.Cli; settings.Core = settings.Ide || settings.Cli || settings.Cline; }
   else if (id == "cline") { settings.Cline = !settings.Cline; settings.Core = settings.Ide || settings.Cli || settings.Cline; }
   else if (id == "discord") settings.Discord = !settings.Discord;
   else if (id.StartsWith("browser:")) {
    string bid = id.Substring("browser:".Length);
    bool cur = settings.BrowserStates.TryGetValue(bid, out bool v) ? v : settings.Google;
    settings.BrowserStates[bid] = !cur;
    settings.SetSelectedBrowsers(settings.BrowserStates.Where(kv => kv.Value).Select(kv => kv.Key));
   } else if (id.StartsWith("custom:")) {
    string cid = id.Substring("custom:".Length);
    var c = settings.CustomApps?.FirstOrDefault(x => x.Id == cid);
    if (c != null) c.Enabled = !c.Enabled;
   }
   SyncProgramFlagsFromSettings();
   settings.Save();
   if (id.StartsWith("custom:")) { PushState("Launcher cards do not change DNS routing"); return; }
   // with the bridge off there is nothing to re-apply yet; the next connect uses the new selection
   pendingApply = bridgeActive;
   PushState(bridgeActive ? "Updated app selection — click Apply Routes to commit" : "Updated app selection — used when the bridge turns on");
  }

  void RemoveApp(string id) {
   if (id.StartsWith("custom:")) {
    string cid = id.Substring("custom:".Length);
    settings.CustomApps?.RemoveAll(x => x.Id == cid);
   } else {
    if (settings.HiddenApps == null) settings.HiddenApps = new List<string>();
    if (!settings.HiddenApps.Contains(id, StringComparer.OrdinalIgnoreCase)) settings.HiddenApps.Add(id);
    if (id.StartsWith("browser:")) {
     string bid = id.Substring("browser:".Length);
     settings.BrowserStates[bid] = false;
     SyncProgramFlagsFromSettings();
    } else if (id == "discord") {
     settings.Discord = false;
     SyncProgramFlagsFromSettings();
    }
   }
   settings.Save();
   PushState("Removed app card (use Auto-detect to restore)");
  }

  async Task RunAutoDetectAsync() {
   settings.HiddenApps?.Clear();
   // a stale or IDE launch path saved for the Antigravity card would keep showing the IDE icon; re-detect it
   if (settings.AppLaunchPaths != null && settings.AppLaunchPaths.TryGetValue("antigravity", out string agOv)) {
    string agApp = AppIcons.FindAntigravityAppExe();
    if (!File.Exists(agOv) || (AppIcons.IsAntigravityIde(agOv) && agApp != null && !AppIcons.IsAntigravityIde(agApp))) {
     settings.AppLaunchPaths.Remove("antigravity");
     PushLog("INFO", $"Antigravity path reset to the desktop app: {agApp}");
    }
   }
   detectedBrowsers = await Task.Run(() => BrowserCatalog.Detect(new LiveBrowserEnv()));
   foreach (var b in detectedBrowsers) {
    if (!settings.BrowserStates.ContainsKey(b.Id)) settings.BrowserStates[b.Id] = settings.Google;
   }
   try {
    var scan = await Task.Run(() => PatchScanner.Scan(BuildPatchScanOptions()));
    patchStatuses = scan.ToList();
   } catch { }
   settings.Save();
   PushLog("OK", $"Auto-detected {detectedBrowsers.Count} standalone browser(s) and local AI apps");
   PushState($"Detected {detectedBrowsers.Count} browser(s) & all local AI apps", "good");
  }

  void AddDetectedApp(string name, string exePath) {
   if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) {
    PushState("Executable not found on disk", "warn");
    return;
   }
   settings.CustomApps ??= new List<AppSettings.CustomAppEntry>();
   var existing = settings.CustomApps.FirstOrDefault(x => string.Equals(x.ExePath, exePath, StringComparison.OrdinalIgnoreCase));
   if (existing != null) {
    existing.Enabled = true;
    settings.Save();
    PushState($"{existing.Name} is already in Connections", "info");
    return;
   }
   string cleanName = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(exePath) : name.Trim();
   settings.CustomApps.Add(new AppSettings.CustomAppEntry {
    Id = Guid.NewGuid().ToString("N").Substring(0, 8),
    Name = cleanName,
    ExePath = exePath,
    Enabled = true
   });
   settings.Save();
   PushLog("OK", $"Added installed app: {cleanName} ({exePath})");
   PushState($"Added {cleanName} to Connections", "good");
  }

  void HandleSearchInstalledApps(string query) {
   if (web.CoreWebView2 == null || IsDisposed) return;
   string q = (query ?? "").Trim();
   if (q.Length < 1) {
    string emptyJson = JsonSerializer.Serialize(new { type = "searchResults", query = q, items = Array.Empty<object>() });
    try { BeginInvoke((Action)(() => { try { web.CoreWebView2?.PostWebMessageAsJson(emptyJson); } catch { } })); } catch { }
    return;
   }
   if (installedApps.Count == 0) {
    try { installedApps = ScanInstalledApps(); } catch { }
   }
   var existingExes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   foreach (var b in detectedBrowsers) if (!string.IsNullOrWhiteSpace(b.Exe)) existingExes.Add(b.Exe);
   if (settings.CustomApps != null) foreach (var c in settings.CustomApps) if (!string.IsNullOrWhiteSpace(c.ExePath)) existingExes.Add(c.ExePath);

   var matches = installedApps
    .Where(a => !existingExes.Contains(a.ExePath) &&
     (a.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
      Path.GetFileName(a.ExePath).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0))
    .OrderByDescending(a => a.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase))
    .ThenBy(a => a.Name.Length)
    .Take(8)
    .Select(a => new {
     name = a.Name,
     exePath = a.ExePath,
     exeName = Path.GetFileName(a.ExePath),
     iconDataUrl = ExtractIconDataUrl(a.ExePath)
    })
    .ToArray();

   string json = JsonSerializer.Serialize(new { type = "searchResults", query = q, items = matches });
   try { BeginInvoke((Action)(() => { try { web.CoreWebView2?.PostWebMessageAsJson(json); } catch { } })); } catch { }
  }

  static List<InstalledAppItem> ScanInstalledApps() {
   var byExe = new Dictionary<string, InstalledAppItem>(StringComparer.OrdinalIgnoreCase);
   static bool IsNoiseExe(string path) {
    string f = Path.GetFileName(path ?? "").ToLowerInvariant();
    if (!f.EndsWith(".exe")) return true;
    return f.StartsWith("unins") || f.Contains("uninstall") || f.StartsWith("setup") || f.StartsWith("install")
     || f == "update.exe" || f == "squirrel.exe" || f == "crashpad_handler.exe" || f == "elevated.exe"
     || f == "aidns.exe" || f.StartsWith("aidns-v") || f == "claudedns.exe";
   }
   void TryAdd(string name, string exe) {
    try {
     if (string.IsNullOrWhiteSpace(exe)) return;
     exe = Environment.ExpandEnvironmentVariables(exe.Trim().Trim('"'));
     int comma = exe.IndexOf(',');
     if (comma > 0) exe = exe.Substring(0, comma).Trim().Trim('"');
     if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || IsNoiseExe(exe) || !File.Exists(exe)) return;
     string full = Path.GetFullPath(exe);
     if (byExe.ContainsKey(full)) return;
     string disp = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(full) : name.Trim();
     byExe[full] = new InstalledAppItem { Name = disp, ExePath = full };
    } catch { }
   }

   // 1. Start Menu & Desktop .lnk shortcuts (finds Telegram, Steam, Spotify, Cursor, VS Code, etc.)
   try {
    var shellType = Type.GetTypeFromProgID("WScript.Shell");
    dynamic shell = shellType != null ? Activator.CreateInstance(shellType) : null;
    if (shell != null) {
     var dirs = new[] {
      Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Start Menu\Programs"),
      Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows\Start Menu\Programs"),
      Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
     };
     foreach (string d in dirs) {
      if (string.IsNullOrEmpty(d) || !Directory.Exists(d)) continue;
      foreach (string lnk in Directory.EnumerateFiles(d, "*.lnk", SearchOption.AllDirectories)) {
       try {
        string lnkName = Path.GetFileNameWithoutExtension(lnk);
        if (lnkName.IndexOf("uninstall", StringComparison.OrdinalIgnoreCase) >= 0) continue;
        dynamic sc = shell.CreateShortcut(lnk);
        string target = sc?.TargetPath as string;
        TryAdd(lnkName, target);
       } catch { }
      }
     }
    }
   } catch { }

   // 2. Windows App Paths registry
   foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine }) {
    try {
     using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths", false);
     if (key == null) continue;
     foreach (string sub in key.GetSubKeyNames()) {
      try {
       using var sk = key.OpenSubKey(sub, false);
       string val = sk?.GetValue(null) as string;
       TryAdd(Path.GetFileNameWithoutExtension(sub), val);
      } catch { }
     }
    } catch { }
   }

   // 3. Uninstall registry (DisplayName + DisplayIcon / InstallLocation)
   foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine }) {
    foreach (string sub in new[] { @"Software\Microsoft\Windows\CurrentVersion\Uninstall", @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" }) {
     try {
      using var key = root.OpenSubKey(sub, false);
      if (key == null) continue;
      foreach (string name in key.GetSubKeyNames()) {
       try {
        using var app = key.OpenSubKey(name, false);
        string disp = app?.GetValue("DisplayName") as string;
        if (string.IsNullOrWhiteSpace(disp)) continue;
        string icon = app.GetValue("DisplayIcon") as string;
        if (!string.IsNullOrWhiteSpace(icon)) TryAdd(disp, icon);
        else {
         string loc = app.GetValue("InstallLocation") as string;
         if (!string.IsNullOrWhiteSpace(loc) && Directory.Exists(loc)) {
          string firstExe = Directory.EnumerateFiles(loc, "*.exe", SearchOption.TopDirectoryOnly).FirstOrDefault(f => !IsNoiseExe(f));
          if (firstExe != null) TryAdd(disp, firstExe);
         }
        }
       } catch { }
      }
     } catch { }
    }
   }

   // 4. Common direct portable/user installs (Telegram Desktop, etc.)
   try {
    string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    TryAdd("Telegram Desktop", Path.Combine(appData, @"Telegram Desktop\Telegram.exe"));
    string progs = Path.Combine(localApp, "Programs");
    if (Directory.Exists(progs)) {
     foreach (string dir in Directory.EnumerateDirectories(progs)) {
      try {
       foreach (string exe in Directory.EnumerateFiles(dir, "*.exe", SearchOption.TopDirectoryOnly))
        TryAdd(Path.GetFileName(dir), exe);
      } catch { }
     }
    }
   } catch { }

   return byExe.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
  }

  void AddCustomAppInteractive() {
   using var dlg = new OpenFileDialog {
    Title = "Select Application Executable (.exe)",
    Filter = "Applications (*.exe)|*.exe|All files (*.*)|*.*",
    CheckFileExists = true
   };
   if (dlg.ShowDialog(this) != DialogResult.OK) return;
   string exe = dlg.FileName;
   string name = Path.GetFileNameWithoutExtension(exe);
   try {
    var vi = FileVersionInfo.GetVersionInfo(exe);
    if (!string.IsNullOrWhiteSpace(vi.ProductName)) name = vi.ProductName.Trim();
   } catch { }
   settings.CustomApps ??= new List<AppSettings.CustomAppEntry>();
   settings.CustomApps.Add(new AppSettings.CustomAppEntry {
    Id = Guid.NewGuid().ToString("N").Substring(0, 8),
    Name = name,
    ExePath = exe,
    Enabled = true
   });
   settings.Save();
   PushLog("OK", $"Added custom app: {name} ({exe})");
   PushState($"Added {name}", "good");
  }

  void BrowseAppPath(string id) {
   using var dlg = new OpenFileDialog {
    Title = "Select Executable or Config Path",
    Filter = "Executables & Configs (*.exe;*.json)|*.exe;*.json|All files (*.*)|*.*",
    CheckFileExists = true
   };
   if (dlg.ShowDialog(this) != DialogResult.OK) return;
   settings.AppLaunchPaths[id] = dlg.FileName;
   if (id == "antigravity") settings.PatchAntigravityPath = dlg.FileName;
   else if (id == "claude-desktop") settings.PatchClaudeDesktopPath = dlg.FileName;
   else if (id == "claude-cli") settings.PatchClaudeCliPath = dlg.FileName;
   settings.Save();
   PushState("Updated target path", "good");
  }

  void LaunchApp(string id, string path) {
   try {
    bool isClaude = id == "claude-desktop" || id == "claude-cli" || (!string.IsNullOrWhiteSpace(path) && ClaudeGuard.IsClaudeProcess(Path.GetFileNameWithoutExtension(path), path));
    if (isClaude && settings.GuardClaude && !ClaudeSafe) {
     _ = GuardTickAsync(true);   // starts, but its connections stay blocked until the bridge/location is safe
     PushLog("WARN", "Claude started with its connections blocked: " + ClaudeBlockReason());
    }
    if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) {
     Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
     PushLog("OK", $"Launched {Path.GetFileName(path)}");
     PushState($"Launched {Path.GetFileName(path)}", "good");
     return;
    }
    if (id == "claude-desktop") {
     // Fallback to Windows Start Menu / MSIX AppUserModelId if Store-installed
     Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = @"shell:AppsFolder\Claude_pzs8sxrjxfjjc!Claude", UseShellExecute = true });
     PushState("Launched Claude Desktop", "good");
     return;
    }
    PushState("Executable not found — click Browse to set path", "warn");
   } catch (Exception ex) {
    PushState("Launch failed: " + ex.Message, "warn");
   }
  }

  void SetAppEnabled(string id, bool on) {
   if (id == "antigravity") { settings.Ide = on; settings.Core = settings.Ide || settings.Cli || settings.Cline; }
   else if (id == "claude-desktop") settings.Gemini = on;
   else if (id == "claude-cli") { settings.Cli = on; settings.Core = settings.Ide || settings.Cli || settings.Cline; }
   else if (id == "cline") { settings.Cline = on; settings.Core = settings.Ide || settings.Cli || settings.Cline; }
   else if (id == "discord") settings.Discord = on;
   else if (id.StartsWith("browser:")) {
    string bid = id.Substring("browser:".Length);
    settings.BrowserStates[bid] = on;
    settings.SetSelectedBrowsers(settings.BrowserStates.Where(kv => kv.Value).Select(kv => kv.Key));
   } else if (id.StartsWith("custom:")) {
    string cid = id.Substring("custom:".Length);
    var c = settings.CustomApps?.FirstOrDefault(x => x.Id == cid);
    if (c != null) c.Enabled = on;
   }
   SyncProgramFlagsFromSettings();
   settings.Save();
  }

  internal static string FriendlyBridgeError(string err) {
   string e = err ?? "";
   if (e.Contains("DOH_NO_VALIDATED_ENDPOINT")) return "this DNS did not answer encrypted (DoH) queries from your network — it may be down or blocked right now";
   if (e.Contains("TARGET_TLS_FAILURE")) return "the DNS answered, but some AI sites did not open through it (TLS on port 443 failed) — set those services to their own DNS in the app page, or pick another profile";
   if (e.Contains("DNS_TIMEOUT_OR_UNREACHABLE")) return "this DNS did not answer";
   if (e.Contains("NRPT_NOT_EFFECTIVE")) return "Windows did not use the new rules — try again";
   if (RanOutOfTime(0, e)) return "Windows did not finish in time, the PC is very busy right now. Try again";
   if (e.Contains("OPERATION_IN_PROGRESS") || e.Contains("OPERATION_LOCK")) return "the previous step is still running, wait a moment and try again";
   if (e.Contains("PREVIOUS_CHILD_OR_RECOVERY")) return "an earlier step was cut off. Restart the PC once, then try again";
   if (e.Contains("UAC_CANCELLED") || e.Contains("ELEVATION_EXPIRED") || e.Contains("1223")) return "the admin prompt was cancelled";
   if (e.Contains("ELEVATION_START_FAILED")) return "Windows did not start the admin step. Try again";
   int colon = e.IndexOf(": ", StringComparison.Ordinal);
   return colon > 0 && colon < 60 ? e.Substring(colon + 2) : e;
  }
  static string ExtractEngineError(string output, int code) {
   if (!string.IsNullOrWhiteSpace(output)) {
    try {
     using var doc = JsonDocument.Parse(output);
     var r = doc.RootElement;
     string c = r.TryGetProperty("Code", out var ce) ? ce.GetString() : "";
     string d = r.TryGetProperty("Detail", out var de) ? de.GetString() : (r.TryGetProperty("State", out var se) ? se.GetString() : "");
     if (!string.IsNullOrWhiteSpace(c) || !string.IsNullOrWhiteSpace(d))
      return string.IsNullOrWhiteSpace(d) ? c : (string.IsNullOrWhiteSpace(c) ? d : $"{c}: {d}");
    } catch { }
   }
   return $"Bridge action failed (code {code})";
  }

  async Task RunBenchmarkAsync() {
   if (busy) return;
   busy = true;
   PushState("Benchmarking all DNS resolvers (DoH + TLS)...");
   try {
    var specs = ProfileCatalog.BuiltIn.Profiles
     .Select(p => new ProfileSpec { Id = p.Id, Slot = p.Experimental ? "reserve" : "primary", Servers = p.Servers, Template = p.Template, Experimental = p.Experimental, Reserve = p.Experimental })
     .ToList();
    var opts = new BenchOptions { Attempts = 4, TotalBudgetMs = 12000 };
    lock (benchLock) { liveBench.Clear(); liveBenchDone.Clear(); liveBenchTotal = specs.Count; }
    benchRunning = true;
    PushState();
    var progress = new BenchProgressSink(OnBenchProgress);
    using var live = new LiveTransport();
    var run = await Task.Run(() => Benchmark.RunAsync(specs, opts, live, progress, lifeCts.Token));
    if (run.Results.Any(r => r.Attempts > 0)) {
     Benchmark.AppendHistory(run);
     lastBench = run;
     PushLog("OK", $"Benchmark finished: winner {run.Winner ?? "none"} ({run.DurationMs} ms)");
     PushState($"Benchmark complete — best: {run.Winner ?? "checked"}", "good");
    } else {
     PushLog("WARN", "Benchmark produced no measurements (offline?)");
     PushState("Benchmark produced no measurements — check your connection", "warn");
    }
   } catch (Exception ex) {
    PushLog("WARN", "Benchmark error: " + ex.Message);
    PushState("Benchmark failed: " + ex.Message, "warn");
   } finally {
    benchRunning = false;
    lock (benchLock) { liveBench.Clear(); liveBenchDone.Clear(); liveBenchTotal = 0; }
    busy = false;
    PushState();
   }
  }

  // Progress<T> would capture the UI context too late (RunAsync runs inside Task.Run), so relay explicitly.
  sealed class BenchProgressSink : IProgress<BenchProgress> {
   readonly Action<BenchProgress> cb;
   public BenchProgressSink(Action<BenchProgress> cb) { this.cb = cb; }
   public void Report(BenchProgress value) { try { cb(value); } catch { } }
  }

  void OnBenchProgress(BenchProgress p) {
   if (p == null || string.IsNullOrWhiteSpace(p.ProfileId)) return;
   bool force;
   lock (benchLock) {
    if (p.Partial != null) liveBench[p.ProfileId] = p.Partial;
    else if (!liveBench.ContainsKey(p.ProfileId)) liveBench[p.ProfileId] = null;
    if (p.ProfileFinished) liveBenchDone.Add(p.ProfileId);
    force = p.ProfileFinished;
   }
   // throttle: per-attempt updates at most ~6/s, finished-profile updates always
   long now = Environment.TickCount64;
   if (!force && now - Interlocked.Read(ref lastBenchPushTicks) < 160) return;
   Interlocked.Exchange(ref lastBenchPushTicks, now);
   try { if (!IsDisposed && IsHandleCreated) BeginInvoke((Action)(() => { if (benchRunning) PushState(); })); } catch { }
  }

  async Task RunPatchActionAsync(string targetIdStr, string mode) {
   if (busy || !Enum.TryParse<PatchTargetId>(targetIdStr, out var tid)) return;
   busy = true;
   PushState($"Running patch {mode}...");
   try {
    var st = patchStatuses.FirstOrDefault(x => x.TargetId == tid) ?? await Task.Run(() => PatchScanner.ScanTarget(tid, BuildPatchScanOptions()));
    var rule = st?.AvailableRules.FirstOrDefault(r => r.Compatible) ?? st?.AvailableRules.FirstOrDefault();
    string key = tid.ToString();
    string time = DateTime.Now.ToString("HH:mm:ss");
    if (mode == "dryrun") {
     var plan = await Task.Run(() => PatchExecutor.PreviewDryRun(tid, rule?.RuleId, BuildPatchExecOptions()));
     string msg = plan.Success ? $"Dry-Run OK: {plan.Message}" : $"Dry-Run: {plan.Message}";
     var lines = new List<string> {
      "Rule:       " + (plan.RuleId ?? "—"),
      "Target:     " + (plan.TargetPath ?? "—"),
      "Version:    " + (string.IsNullOrWhiteSpace(plan.Version) ? "unknown" : plan.Version) + (string.IsNullOrWhiteSpace(plan.Architecture) ? "" : " · " + plan.Architecture),
      "SHA-256:    " + ShortSha(plan.OriginalSha256) + "  →  " + ShortSha(plan.PredictedSha256),
      "Size:       " + plan.OriginalSize.ToString("N0") + " → " + plan.PredictedSize.ToString("N0") + " bytes",
      "Changes:    " + (plan.Hunks.IsDefaultOrEmpty ? "none" : plan.Hunks.Length + " site(s): " + string.Join(", ", plan.Hunks.Select(h => h.SiteId + "@0x" + h.Offset.ToString("X")))),
      "Elevation:  " + (plan.RequiresElevation ? "required (UAC prompt)" : "not required"),
      "In use:     " + (plan.TargetInUse ? "YES — close the app before applying" : "no"),
      "Backup:     " + (plan.HasVaultBackup ? "vault backup present" : "will be created before writing")
     };
     if (!plan.CacheDirectoriesToClear.IsDefaultOrEmpty) lines.Add("Cache:      " + plan.CacheDirectoriesToClear.Length + " Electron cache folder(s) will be cleared");
     if (!string.IsNullOrWhiteSpace(plan.ReasonCode)) lines.Add("Code:       " + plan.ReasonCode);
     patchReports[key] = new { kind = "Dry-Run", ok = plan.Success, time, message = plan.Message ?? "", lines };
     PushLog(plan.Success ? "OK" : "WARN", msg);
     PushState(plan.Success ? "Dry-Run finished — see the report below" : "Dry-Run found a blocker — see the report below", plan.Success ? "good" : "warn");
    } else if (mode == "apply") {
     if (rule == null) { PushState("No applicable patch rule for this target", "warn"); return; }
     var res = await PatchExecutor.ApplyAsync(tid, rule.RuleId, st.CurrentSha256, BuildPatchExecOptions(), lifeCts.Token);
     string m = res.Message ?? (res.Success ? "Patched cleanly" : "Patch failed");
     patchReports[key] = new { kind = "Apply", ok = res.Success, time, message = m, lines = new List<string>() };
     PushLog(res.Success ? "OK" : "WARN", m);
     PushState(res.Success ? "Binary patched cleanly" : m, res.Success ? "good" : "warn");
    } else if (mode == "restore") {
     var res = await PatchExecutor.RestoreAsync(tid, BuildPatchExecOptions(), lifeCts.Token);
     string m = res.Message ?? (res.Success ? "Original restored" : "Restore failed");
     patchReports[key] = new { kind = "Restore", ok = res.Success, time, message = m, lines = new List<string>() };
     PushLog(res.Success ? "OK" : "WARN", m);
     PushState(res.Success ? "Original binary restored" : m, res.Success ? "good" : "warn");
    }
    var updated = await Task.Run(() => PatchScanner.ScanTarget(tid, BuildPatchScanOptions()));
    patchStatuses.RemoveAll(x => x.TargetId == tid);
    if (updated != null) patchStatuses.Add(updated);
   } catch (Exception ex) {
    PushLog("WARN", "Patcher error: " + ex.Message);
    PushState(ex.Message, "warn");
   } finally {
    busy = false;
    PushState();
   }
  }

  static string ShortSha(string sha) => string.IsNullOrWhiteSpace(sha) ? "—" : (sha.Length > 16 ? sha.Substring(0, 8) + "…" + sha.Substring(sha.Length - 8) : sha);

  bool ClaudeSafe => statusKnown && locationMon.SafeFor(bridgeActive, false, settings.GuardLocation);
  string ClaudeBlockReason() => !statusKnown ? "bridge state not read yet" : locationMon.Reason(bridgeActive, false, settings.GuardLocation, L.En);

  void StartGuardTimer() {
   if (guardTimer != null) return;
   guardTimer = new System.Windows.Forms.Timer { Interval = 1500 };
   guardTimer.Tick += async (_, __) => { Beat(); if (ShowRequest.Take()) RestoreWindow(); await GuardTickAsync(false); };
   guardTimer.Start();
  }

  // The bridge can move Claude to another address while zapret runs: with admin rights the bypass follows by itself.
  bool bypassChecking, bypassWarned;
  async Task CheckClaudeBypassAsync() {
   if (bypassChecking || zapretOp != "" || !zapretStatus.Running) return;
   bypassChecking = true;
   try {
    if (await Task.Run(Zapret.ClaudeBypassCurrent)) { bypassWarned = false; return; }
    if (zapretOp != "" || IsDisposed) return;
    if (Program.IsAdmin()) {
     string z = await Task.Run(Zapret.RefreshClaudeExclusions);
     if (z.Length > 0 && !IsDisposed) PushLog("OK", z);
    } else if (!bypassWarned) {
     bypassWarned = true;
     PushState("Claude's address changed: press Restart on the Unblock page so zapret keeps bypassing it", "warn");
    }
   } catch { } finally { bypassChecking = false; }
  }

  bool rechecking, checkingShown;
  // One location check, logged when the outcome changed. Null when none was due.
  async Task<LocationVerdict> CheckLocationAsync(bool force) {
   string before = locationMon.Verdict?.Summary;
   var r = await locationMon.TickAsync(bridgeActive, settings.BlockedCountries, force, lifeCts.Token);
   if (r == null || IsDisposed || exiting) return null;
   _ = CheckClaudeBypassAsync();
   var v = r.Value.Verdict;
   if (r.Value.Changed) PushLog(v.Safe ? "OK" : "WARN", (L.En ? (v.Safe ? "Location guard: " : "Location guard: BLOCKED — ") : (v.Safe ? "Защита местоположения: " : "Защита местоположения: БЛОК — ")) + v.Summary + (v.Safe ? "" : " · " + v.Reason));
   if (r.Value.Changed || rechecking || (v.Code != "LOCATION_OK" && DateTime.UtcNow - lastDetailUtc > TimeSpan.FromMinutes(1))) await LogGuardDetailAsync(v);
   var was = locationMon.TakeResolved();
   if (was != null) PushLog(was.Protected ? "OK" : "WARN", (L.En ? "Location guard: the problem from " : "Защита местоположения: проблема от ") + was.Local.ToString("HH:mm:ss") + (L.En ? " is over (" : " устранена (") + was.Reason + ") " + (was.Protected ? (L.En ? "Claude was blocked meanwhile." : "Claude был заблокирован на это время.") : (L.En ? "Claude was NOT blocked meanwhile." : "Claude в это время НЕ был заблокирован.")));
   if (r.Value.Changed && !v.Safe && !rechecking) PushState("Claude's connection will be blocked: " + v.Reason, "warn");
   else if (r.Value.Changed || was != null || checkingShown || before != v.Summary) PushState();   // also ends a "Checking…" already on screen
   return v;
  }

  // The evidence behind a verdict, so a log alone shows which part of the path was wrong.
  DateTime lastDetailUtc = DateTime.MinValue, lastFirewallUtc = DateTime.MinValue;
  async Task LogGuardDetailAsync(LocationVerdict v) {
   lastDetailUtc = DateTime.UtcNow;
   string dns = await Task.Run(() => {
    try {
     return string.Join("; ", System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
      .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up && n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
      .Select(n => (n.Name, Dns: string.Join(",", n.GetIPProperties().DnsAddresses))).Where(n => n.Dns != "").Select(n => n.Name + "=" + n.Dns));
    } catch { return "?"; }
   });
   var fw = await Task.Run(ClaudeFirewall.Read);
   FileLog.Write("GUARD", v.Code == "LOCATION_OK" ? "INFO" : "WARN", $"{v.Code}: {v.Detail}\nDNS servers: {dns}\nbridge={(bridgeActive ? appliedProfile : "off")} zapret={zapretStatus.State} {zapretStatus.Strategy} firewall lock={fw?.Lock.ToString() ?? "?"} shield={fw?.Shield.ToString() ?? "?"} (app thinks locked={killSwitchActive}) admin={Program.IsAdmin()}");
  }

  // A lock step that timed out may still land later, and the background guard can lock too. What the firewall holds decides,
  // so a lock nobody remembers is found and removed once the path is good.
  ShieldMode? shieldMode; string lockError = ""; DateTime lastShieldTryUtc = DateTime.MinValue, lastShieldOkUtc = DateTime.MinValue; GuardStep lastShieldOk;
  // What to do next, decided by the tested GuardPlan from what is known now.
  GuardStep NextGuardStep() {
   var v = locationMon.Verdict;
   var want = settings.GuardLocation ? GuardPlan.Want(v?.Route, ClaudeLocationGuard.EffectiveBlocked(settings.BlockedCountries)) : null;
   return GuardPlan.Next(new GuardFacts(settings.GuardClaude, bridgeActive, ClaudeSafe, v?.Safe == false, killSwitchActive, shieldMode ?? (bridgeActive ? ShieldMode.Full : want ?? ShieldMode.Off), want, v?.Exposed == true));
  }
  // Sets how open the direct road to Anthropic is. Without admin rights Windows asks, so a declined prompt is not repeated for 15 minutes.
  async Task SetShieldAsync(GuardStep step) {
   if (busy || guardLocking || guardPending != null || DateTime.UtcNow - lastShieldTryUtc < (Program.IsAdmin() ? TimeSpan.FromSeconds(30) : TimeSpan.FromMinutes(15))) return;
   // Set a moment ago and already "wrong" again: do not repeat it all day long.
   if (step == lastShieldOk && DateTime.UtcNow - lastShieldOkUtc < TimeSpan.FromMinutes(5)) return;
   lastShieldTryUtc = DateTime.UtcNow; guardLocking = true; guardAuto = "shield"; guardSinceUtc = DateTime.UtcNow; PushState();
   try {
    string action = GuardPlan.Action(step);
    var took = System.Diagnostics.Stopwatch.StartNew();
    var res = await Program.Elevate(action, cancellationToken: lifeCts.Token);
    FileLog.Write("ENGINE", res.Code == 0 ? "OK" : "ERROR", $"{action} exit={res.Code} in {took.Elapsed.TotalSeconds:0.0}s" + (res.Code == 0 ? "" : "\n" + res.Output));
    lastFirewallUtc = DateTime.MinValue;
    locationMon.Invalidate();
    if (res.Code != 0) return;
    lastShieldOk = step; lastShieldOkUtc = DateTime.UtcNow;
    lastShieldTryUtc = DateTime.MinValue;   // it worked: the next change (a VPN going up or down) may follow at once
    PushLog("OK", step == GuardStep.ShieldFull ? (L.En ? "Claude guard: direct connections to Anthropic are blocked, only the safe route works" : "Защита Claude: прямые соединения с Anthropic заблокированы, работает только безопасный путь")
                : step == GuardStep.ShieldVpn ? (L.En ? "Claude guard: Anthropic is reachable only through your VPN; if it drops, nothing gets out" : "Защита Claude: Anthropic доступен только через ваш VPN; если он отключится, наружу ничего не уйдёт")
                                              : (L.En ? "Claude guard: your own address is in an allowed country, direct connections to Anthropic are open" : "Защита Claude: ваш адрес в разрешённой стране, прямые соединения с Anthropic открыты"));
    await ReadGuardRulesAsync();
   } finally { guardLocking = false; if (!IsDisposed && !exiting) PushState(); }
  }
  async Task SyncFirewallStateAsync() {
   if (guardLocking || guardPending != null || busy || DateTime.UtcNow - lastFirewallUtc < TimeSpan.FromSeconds(10)) return;
   lastFirewallUtc = DateTime.UtcNow;
   var fw = await Task.Run(ClaudeFirewall.Read);
   if (fw == null || IsDisposed || exiting || guardLocking || guardPending != null || busy) return;
   bool locked = fw.Value.Lock > 0;
   int rules = fw.Value.Lock + fw.Value.Shield; bool changed = rules != guardRules || shieldMode != fw.Value.Mode;
   shieldMode = fw.Value.Mode; guardRules = rules;
   if (locked == killSwitchActive) { if (changed) PushState(); return; }
   if (!settings.GuardClaude) { killSwitchActive = locked; PushState(); return; }
   killSwitchActive = locked;
   if (locked) { locationMon.MarkLocked(); locationMon.LastUnlockTryUtc = DateTime.MinValue; }
   PushLog("WARN", locked ? (L.En ? "Claude guard: found a firewall block on Claude the app did not know about; it is removed once the connection is verified" : "Защита Claude: найден блок Claude, о котором программа не знала; он снимется, когда соединение подтвердится")
                          : (L.En ? "Claude guard: the firewall block on Claude is gone" : "Защита Claude: блока Claude в брандмауэре больше нет"));
   PushState();
  }

  // "Recheck now": always runs a fresh check and always says how it ended, also when nothing changed.
  async Task RecheckLocationAsync() {
   if (rechecking || exiting || IsDisposed) return;
   if (!settings.GuardClaude || !settings.GuardLocation) { PushState(L.En ? "Location guard is off" : "Защита местоположения выключена", "warn"); return; }
   if (busy || !statusKnown) { PushState(L.En ? "AI DNS is busy — press Recheck again when it finishes" : "AI DNS занят — нажмите «Проверить сейчас», когда он закончит", "warn"); return; }
   rechecking = true;
   string msg = null, kind = "warn";
   try {
    PushState(L.En ? "Checking what Anthropic sees…" : "Проверяю, что видит Anthropic…", "info");
    LocationVerdict v = null;
    for (var until = DateTime.UtcNow.AddSeconds(45); v == null && DateTime.UtcNow < until; ) {
     while (locationMon.Checking && DateTime.UtcNow < until) await Task.Delay(100, lifeCts.Token);   // an older check may have used the old path
     v = await CheckLocationAsync(true);
    }
    msg = (L.En ? "Recheck: " : "Проверка: ") + (v == null ? (L.En ? "no result, try again" : "нет результата, попробуйте ещё раз") : v.Summary + (v.Code == "LOCATION_OK" ? "" : " · " + v.Reason));
    kind = v?.Code == "LOCATION_OK" ? "good" : "warn";
   } catch (OperationCanceledException) when (lifeCts.IsCancellationRequested) {
   } catch (Exception ex) { msg = (L.En ? "Recheck failed: " : "Проверка не удалась: ") + ex.Message; }
   finally {
    rechecking = false;
    if (!IsDisposed && !exiting) { if (msg != null) PushLog(kind == "good" ? "OK" : "WARN", msg); PushState(msg, kind); }
   }
   _ = GuardTickAsync(false);
  }

  async Task GuardTickAsync(bool force) {
   if (guardTicking || exiting || IsDisposed || !statusKnown) return;
   guardTicking = true;
   try {
    if (!settings.GuardClaude) { await SyncFirewallStateAsync(); return; }   // rules left behind stay visible, so they can be removed
    // The location is checked with or without the bridge: a working connection from an allowed location is not blocked just
    // because the bridge is off (without the bridge it must be positively verified).
    if (settings.GuardLocation && !busy) {
     await CheckLocationAsync(force);
    }
    await SyncFirewallStateAsync();
    var step = NextGuardStep();
    // Not awaited: an open admin prompt must not stop the location checks (each of these runs one at a time by itself).
    if (step == GuardStep.Lock || (step == GuardStep.None && !ClaudeSafe)) _ = LockClaudeFirewallAsync(bridgeActive);   // already locked: only covers new Claude programs
    else if (step is GuardStep.ShieldFull or GuardStep.ShieldVpn or GuardStep.ShieldOff) _ = SetShieldAsync(step);
    else if (step == GuardStep.Unlock && !busy && !guardLocking && guardPending == null && locationMon.UnlockDue()) {
     // Path verified good and the right rule for direct traffic in place: remove the lock on Claude's programs.
     locationMon.LastUnlockTryUtc = DateTime.UtcNow;
     guardLocking = true; guardAuto = "unlock"; guardSinceUtc = DateTime.UtcNow; PushState();
     try {
      var took = System.Diagnostics.Stopwatch.StartNew();
      var res = await Program.Elevate(GuardPlan.Action(step), cancellationToken: lifeCts.Token);
      lastFirewallUtc = DateTime.MinValue;
      FileLog.Write("ENGINE", res.Code == 0 ? "OK" : "ERROR", $"unlock exit={res.Code} in {took.Elapsed.TotalSeconds:0.0}s" + (res.Code == 0 ? "" : "\n" + res.Output));
      if (res.Code == 0) DnsCache.ForgetClaude();   // Claude must not reuse an address from the bad moment
      locationMon.LastUnlockFailed = res.Code != 0;
      if (res.Code != 0) PushLog("WARN", (L.En ? "Claude guard: lock not removed (code " : "Защита Claude: блок не снят (код ") + res.Code + (L.En ? "). Press \"Remove Block Rule\" or turn on \"Start with admin rights\"." : "). Нажмите «Снять правило» или включите «Запуск с правами администратора»."));
      if (res.Code == 0) { locationMon.LockOwned = false; killSwitchActive = false; PushLog("OK", L.En ? "Claude guard: connection verified — Claude's firewall lock removed" : "Защита Claude: соединение проверено — блок брандмауэра для Claude снят"); }
     } catch (OperationCanceledException) { throw; } catch { locationMon.LastUnlockFailed = true; }
     finally { await ReadGuardRulesAsync(); guardLocking = false; if (!IsDisposed && !exiting) PushState(); }
    }
   } catch (OperationCanceledException) {
   } catch (Exception ex) {
    PushLog("WARN", "Claude guard: " + ex.Message);
   } finally { guardTicking = false; }
  }

  // "Start with admin rights": one UAC prompt creates the logon task (+ the closed-app Claude guard task). Afterwards AI DNS
  // runs elevated, so blocking Claude needs no prompt. Turning it on restarts AI DNS with the rights right away.
  ElevatedStartupInfo elevatedInfo; bool elevatedBusy;
  readonly LiveElevatedStartupBackend elevatedBackend = new LiveElevatedStartupBackend();
  async Task RefreshElevatedAsync() {
   for (int attempt = 0; ; attempt++) {   // right after sign-in Windows may not answer yet: ask again before believing "unknown"
    try { elevatedInfo = await elevatedBackend.QueryAsync(lifeCts.Token); } catch { elevatedInfo = new ElevatedStartupInfo(ElevatedStartupState.Unknown, null, "QUERY_FAILED"); }
    if (elevatedInfo.State != ElevatedStartupState.Unknown || attempt == 2 || exiting || IsDisposed) break;
    try { await Task.Delay(1500, lifeCts.Token); } catch { break; }
   }
   if (elevatedInfo.State == ElevatedStartupState.Unknown) PushLog("WARN", $"Startup task: Windows did not say ({elevatedInfo.Detail}); showing the last known state");
   bool seen = AutostartHelper.HasTask(elevatedInfo.State, settings.StartupTaskSeen);
   if (seen != settings.StartupTaskSeen) { settings.StartupTaskSeen = seen; settings.Save(); }
   if (!IsDisposed && !exiting) PushState();
  }
  // "Start with Windows". The admin logon task also starts AI DNS, so switching this off removes that task too.
  async Task SwitchAutostartAsync(bool want) {
   if (elevatedBusy) return;
   if (elevatedInfo == null || elevatedInfo.State == ElevatedStartupState.Unknown) await RefreshElevatedAsync();
   if (elevatedBusy) return;
   var task = elevatedInfo.State;
   if (task is ElevatedStartupState.On or ElevatedStartupState.Stale) {
    if (!want) await SwitchElevatedAsync(false, true); else PushState();
    return;
   }
   bool ok = task != ElevatedStartupState.Unknown && (want ? AutostartHelper.EnableForCurrent(Environment.ProcessPath, out _) : AutostartHelper.SetEnabled(false));
   PushState(ok ? "Saved settings" : L.En ? "Start with Windows was not changed. Try again." : "Запуск вместе с Windows не изменён. Попробуйте ещё раз.", ok ? "info" : "warn");
  }
  // Admin rights are set up, but for an older version of AI DNS: update that copy now (one prompt, none when already admin),
  // so this and every later start has them.
  async Task KeepAdminRightsAsync(Task startupLook) {
   await startupLook;
   if (elevatedInfo != null && string.IsNullOrWhiteSpace(settings.AutostartPath)) { AutostartHelper.Settle(elevatedInfo.State, Environment.ProcessPath); PushState(); }
   if (elevatedInfo?.State != ElevatedStartupState.Stale || !Version.TryParse(AppInfo.Version, out var own)) return;
   if (Version.TryParse(AdminHandoff.InstalledVersion(), out var installed) && installed >= own) return;
   PushLog("INFO", $"Admin-rights copy is v{installed}, this is v{own}: updating it");
   await SwitchElevatedAsync(true);
  }
  async Task SwitchElevatedAsync(bool want, bool noStartAtAll = false) {
   if (elevatedBusy) return;
   elevatedBusy = true; PushState(want ? "Approve the Windows admin prompt to start AI DNS with admin rights…" : "Approve the Windows admin prompt to remove the admin-rights startup…", "info");
   int code;
   try { code = await elevatedBackend.ChangeAsync(want, noStartAtAll, lifeCts.Token); }
   catch (Exception ex) { code = ElevatedStartup.Failed; PushLog("WARN", "Start with admin rights: " + ex.Message); }
   finally { elevatedBusy = false; }
   await RefreshElevatedAsync();
   if (code == ElevatedStartup.Ok) {
    PushLog("OK", want ? (L.En ? "Start with admin rights is on: Claude is blocked without prompts and guarded while AI DNS is closed." : "Запуск с правами администратора включён: Claude блокируется без запросов и защищён, когда AI DNS закрыт.")
                       : noStartAtAll ? (L.En ? "AI DNS no longer starts with Windows." : "AI DNS больше не запускается вместе с Windows.")
                       : (L.En ? "Start with admin rights is off." : "Запуск с правами администратора выключен."));
    if (want && !Program.IsAdmin() && elevatedInfo?.State == ElevatedStartupState.On) {
     PushState(L.En ? "Restarting AI DNS with admin rights…" : "Перезапуск AI DNS с правами администратора…", "good");
     if (Visible) ShowRequest.Leave();
     if (!ElevatedStartup.RunNow()) PushLog("WARN", L.En ? "Could not restart now; AI DNS starts with admin rights at the next sign-in." : "Не удалось перезапустить сейчас; AI DNS запустится с правами администратора при следующем входе.");
    } else PushState();
   } else {
    string msg = code == ElevatedStartup.Cancelled ? (L.En ? "Admin prompt declined — nothing changed." : "Запрос администратора отклонён — ничего не изменено.") : (L.En ? "Start with admin rights not changed (code " + code + ")." : "Запуск с правами администратора не изменён (код " + code + ").");
    PushLog("WARN", msg); PushState(msg, "warn");
   }
  }

  void ShowTrayWarning(string text) {
   try { if (tray != null && settings.Notify) tray.ShowBalloonTip(4000, AppIdentity.Name, text, ToolTipIcon.Warning); } catch { }
  }

  // The firewall lock is what keeps Claude offline while AI DNS is closed, so it is installed whenever Claude is unsafe —
  // at startup, after a failed enable, after a network change — not only when the user flips the toggle.
  async Task LockClaudeFirewallAsync(bool forLocation) {
   if (guardLocking || guardPending != null || busy || exiting || IsDisposed || !settings.GuardClaude) return;
   if (!locationMon.LockDue(killSwitchActive)) return;
   guardLocking = true; guardAuto = "lock"; guardSinceUtc = locationMon.LastLockTryUtc = DateTime.UtcNow;
   PushState();
   try {
    SyncProgramFlagsFromSettings();
    var took = System.Diagnostics.Stopwatch.StartNew();
    var res = await Program.LockClaudeAsync(lifeCts.Token);
    FileLog.Write("ENGINE", res.Code == 0 ? "OK" : "ERROR", $"killswitch-lock exit={res.Code} in {took.Elapsed.TotalSeconds:0.0}s\n{res.Output}");
    // The firewall itself decides whether Claude is blocked, not the step's own answer; a failed step gets a second, simpler way.
    var fwNow = await Task.Run(ClaudeFirewall.Read);
    bool blocked = fwNow == null ? res.Code == 0 : fwNow.Value.Lock > 0;
    // Also when only some programs were refused: the second way covers every one it can.
    if ((!blocked || res.Code != 0) && await Task.Run(ClaudeFirewall.EmergencyLock)) { blocked = true; FileLog.Write("GUARD", "WARN", "the engine did not block Claude completely; blocked with plain firewall commands instead"); }
    lastFirewallUtc = DateTime.MinValue;
    locationMon.LastLockFailed = !blocked;
    if (blocked) {
     lockError = ""; killSwitchActive = true; locationMon.MarkLocked();
     if (forLocation && bridgeActive) locationMon.LockOwned = true;
     string why = ClaudeBlockReason();
     PushLog("OK", L.En ? "Claude guard: Claude's connections blocked in Windows Firewall (" + why + "). The app stays open." : "Защита Claude: соединения Claude заблокированы в брандмауэре (" + why + "). Приложение не закрывается.");
     if (DateTime.UtcNow - lastGuardToastUtc > TimeSpan.FromSeconds(10)) { lastGuardToastUtc = DateTime.UtcNow; ShowTrayWarning((L.En ? "Claude's connection blocked — " : "Соединение Claude заблокировано — ") + why); }
    } else {
     lockError = ExtractEngineError(res.Output, res.Code);
     PushLog("WARN", L.En ? "Claude guard: Claude is NOT blocked — the firewall step failed (" + lockError + "). " + (Program.IsAdmin() ? "Trying again in 30 seconds." : "Press \"Reopen as admin\" so AI DNS can block it by itself.")
      : "Защита Claude: Claude НЕ заблокирован — шаг брандмауэра не удался (" + lockError + "). " + (Program.IsAdmin() ? "Повтор через 30 секунд." : "Нажмите «Перезапустить с правами администратора», чтобы AI DNS блокировал сам."));
    }
    PushState();
   } catch { locationMon.LastLockFailed = true; }
   finally { await ReadGuardRulesAsync(); guardLocking = false; if (!IsDisposed && !exiting) PushState(); }
  }

  // What the firewall holds right now; the button and the status line follow this, never the setting alone.
  int guardRules;
  async Task ReadGuardRulesAsync() {
   var fw = await Task.Run(ClaudeFirewall.Read);
   if (fw == null) return;
   guardRules = fw.Value.Lock + fw.Value.Shield; shieldMode = fw.Value.Mode; killSwitchActive = fw.Value.Lock > 0; lastFirewallUtc = DateTime.UtcNow;
  }
  // The button. Rules still in the firewall are removed first, also when the setting already says off.
  async Task ToggleGuardAsync() {
   if (busy || guardPending != null) return;
   bool was = settings.GuardClaude, next = !(was || guardRules > 0);
   guardPending = next ? "add" : "remove"; guardSinceUtc = DateTime.UtcNow;
   PushState();
   string msg = null, kind = "good"; bool mine = false;
   try {
    // An automatic step still running ends first (no new one starts meanwhile), so it cannot put a rule back afterwards.
    for (var until = DateTime.UtcNow.AddSeconds(90); guardLocking && DateTime.UtcNow < until; ) await Task.Delay(100, lifeCts.Token);
    if (busy) { msg = L.En ? "AI DNS is busy. Try again when it finishes" : "AI DNS занят. Повторите, когда он закончит"; kind = "warn"; return; }
    busy = mine = true;
    settings.GuardClaude = next; Program.KillSwitchEnabled = next; settings.Save();
    string action = !next ? "killswitch-off" : bridgeActive ? "killswitch-shield" : "killswitch-lock";
    var took = System.Diagnostics.Stopwatch.StartNew();
    var res = await Program.Elevate(action, cancellationToken: lifeCts.Token);
    FileLog.Write("ENGINE", res.Code == 0 ? "OK" : "ERROR", $"{action} exit={res.Code} in {took.Elapsed.TotalSeconds:0.0}s (button)\n{res.Output}");
    await ReadGuardRulesAsync();
    bool done = next ? res.Code == 0 : guardRules == 0;   // the firewall decides, not the step's own answer
    if (done) {
     if (next && killSwitchActive) locationMon.MarkLocked();
     msg = !next ? "Block rule removed" : killSwitchActive ? "Block rule added. Claude is blocked until the connection is verified" : "Block rule added";
     PushLog("OK", msg);
    } else {
     settings.GuardClaude = was; Program.KillSwitchEnabled = was; settings.Save();
     msg = ExtractEngineError(res.Output, res.Code); kind = "warn";
     PushLog("WARN", "Anthropic Block rule: " + msg);
    }
   } catch (OperationCanceledException) when (lifeCts.IsCancellationRequested) {
   } catch (Exception ex) { msg = ex.Message; kind = "warn"; PushLog("WARN", ex.Message); }
   finally {
    if (mine) busy = false;
    guardPending = null;
    if (!IsDisposed && !exiting) PushState(msg, kind);
   }
  }
 }
}
