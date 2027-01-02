using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace AntigravityGeminiDns {
 // Bundled zapret-discord-youtube 2.0.0 (zapret2 core, MIT; WinDivert LGPLv3/GPLv2).
 // Discord/YouTube are blocked by DPI, which DNS cannot fix; winws2 + WinDivert rewrite the packets.
 //
 // The official release zip is embedded unmodified and hash-checked. AI DNS never runs its .bat files and never
 // shows a console: it reads the winws2 command line from the chosen strategy exactly like the pack's own
 // service.bat does, then runs winws2 as the Windows service "AiDnsZapret" from Program Files (admin-only
 // writable, so a SYSTEM service never executes user-writable files). Interactive users may start/stop that
 // service without a prompt; installing, switching strategy and testing go through one hidden elevated
 // "AiDns.exe --zapret …" run.
 internal static class Zapret {
  public const string Version = "2.0.0";
  const string ZipSha = "D684DD566FF286A4C4FC5615E06455058859F01E98142E2853468A9509AC3D70";
  const string Root = "zapret-discord-youtube-2.0.0/";
  public const string ServiceName = "AiDnsZapret";
  public static readonly string[] YtModes = { "disabled", "ws-disorder", "ws-disorder2", "ws-fake" };
  public static readonly string[] GameModes = { "off", "all", "tcp", "udp" };

  public static string InstallDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "AI DNS", "zapret", Version);
  public static string DataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AI DNS", "zapret");
  public static string TestFile => Path.Combine(DataDir, "tests.json");
  static string OpFile(string id) => Path.Combine(DataDir, "op-" + id + ".json");

  // ---------- the embedded pack ----------
  static byte[] pack;
  static readonly object packGate = new();
  public static byte[] Pack() {
   lock (packGate) {
    if (pack != null) return pack;
    using var s = typeof(Zapret).Assembly.GetManifestResourceStream("engines.zapret.zip") ?? throw new InvalidOperationException("No zapret pack in this build");
    using var ms = new MemoryStream(); s.CopyTo(ms);
    var bytes = ms.ToArray();
    if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(ZipSha, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("zapret pack failed its hash check");
    return pack = bytes;
   }
  }

  static ZipArchive OpenPack() => new ZipArchive(new MemoryStream(Pack(), false), ZipArchiveMode.Read);

  static string ReadEntry(string rel) {
   using var z = OpenPack();
   var e = z.GetEntry(Root + rel) ?? throw new FileNotFoundException(rel);
   using var r = new StreamReader(e.Open(), Encoding.UTF8);
   return r.ReadToEnd();
  }

  static List<string> names;
  // strategy names in the pack's own order (digits padded, like service.bat)
  public static List<string> StrategyNames() {
   if (names != null) return names;
   try {
    using var z = OpenPack();
    names = z.Entries
     .Where(e => e.FullName.StartsWith(Root, StringComparison.Ordinal) && !e.FullName.Substring(Root.Length).Contains('/'))
     .Select(e => e.Name).Where(n => Regex.IsMatch(n, @"^general.*\.bat$", RegexOptions.IgnoreCase))
     .Select(n => n.Substring(0, n.Length - 4))
     .OrderBy(n => Regex.Replace(n, @"\d+", m => m.Value.PadLeft(8, '0')), StringComparer.OrdinalIgnoreCase)
     .ToList();
   } catch { names = new List<string>(); }
   return names;
  }

  public static bool IsStrategy(string name) => !string.IsNullOrWhiteSpace(name) && StrategyNames().Contains(name, StringComparer.Ordinal);

  // ---------- command line, as service.bat builds it ----------
  // ---------- VPN / Tor revive layer: igareck "Golden" zapret2 strategies (GPL-3.0, github.com/igareck/anti-dpi-for-russia) ----------
  // Appended as the LAST profile, so the Discord/YouTube profiles keep priority and every other TLS ClientHello
  // (VPN servers on any port, Tor bridges, sites outside the lists) gets the chosen desync.
  public sealed record VpnStrategy(int Id, string Name, string[] Args);
  static List<VpnStrategy> vpnCache;
  public static List<VpnStrategy> VpnStrategies() {
   if (vpnCache != null) return vpnCache;
   var list = new List<VpnStrategy>();
   try {
    using var s = typeof(Zapret).Assembly.GetManifestResourceStream("engines.igareck.golden.tsv");
    using var r = new StreamReader(s, Encoding.UTF8);
    string line;
    while ((line = r.ReadLine()) != null) {
     var f = line.Split('\t');
     if (f.Length < 3 || !int.TryParse(f[0], out int id)) continue;
     var args = f.Skip(2).Select(VpnArg).ToArray();
     if (args.Any(a => a == null)) continue;
     list.Add(new VpnStrategy(id, f[1], args));
    }
   } catch { }
   return vpnCache = list;
  }

  // Only the zapret2 options these strategies use, never anything that names a file or program. Lua string literals become
  // [[long strings]] and the assert message is dropped, so no argument needs quotes or spaces on the service command line.
  static string VpnArg(string a) {
   a = a.Trim();
   if (a.StartsWith("--lua-init=", StringComparison.Ordinal)) {
    a = Regex.Replace(a, @",'[^']*'\)$", ")");
    a = Regex.Replace(a, @"'([^'\]\[]*)'", "[[$1]]");
   }
   if (!Regex.IsMatch(a, @"^--(payload|lua-desync|lua-init)=[A-Za-z0-9_=:,.+\-()\[\]]+$")) return null;
   if (a.StartsWith("--lua-init=@", StringComparison.Ordinal)) return null;
   return a;
  }

  public static VpnStrategy VpnById(int id) => id <= 0 ? null : VpnStrategies().FirstOrDefault(v => v.Id == id);

  static string AddVpnLayer(string args, int vpn) {
   var v = VpnById(vpn);
   if (v == null) return args;
   args = Regex.Replace(args, @"--wf-tcp-out=\S+", "--wf-tcp-out=1-65535");
   var init = string.Join(" ", v.Args.Where(a => a.StartsWith("--lua-init=")));
   if (init.Length > 0) {
    int at = args.IndexOf("zapret-antidpi.lua\"", StringComparison.OrdinalIgnoreCase);
    if (at < 0) throw new InvalidDataException("zapret-antidpi.lua is not loaded by this strategy");
    at += "zapret-antidpi.lua\"".Length;
    args = args.Insert(at, " " + init);
   }
   var body = string.Join(" ", v.Args.Where(a => !a.StartsWith("--lua-init=")));
   return args + " --new --name=VpnRevive --filter-tcp=1-65535 --import=h " + body;
  }

  public static string BuildArgs(string strategy, string ytMode, string gameMode, string dir, int vpn) =>
   AddVpnLayer(BuildArgs(strategy, ytMode, gameMode, dir), vpn);

  public static string BuildArgs(string strategy, string ytMode, string gameMode, string dir) {
   if (!IsStrategy(strategy)) throw new ArgumentException("Unknown strategy: " + strategy);
   if (!YtModes.Contains(ytMode)) ytMode = "ws-disorder";
   if (!GameModes.Contains(gameMode)) gameMode = "off";
   string bin = Path.Combine(dir, "bin") + "\\", lists = Path.Combine(dir, "lists") + "\\", lua = Path.Combine(dir, "lua") + "\\";

   string gTcp = "12", gUdp = "12";   // "12" = disabled, exactly like service.bat
   if (gameMode == "all" || gameMode == "tcp") gTcp = "1024-65535";
   if (gameMode == "all" || gameMode == "udp") gUdp = "1024-65535";

   string ytOptions = "", ytProfile = "";
   if (ytMode != "disabled") {
    string actions = ytMode switch {
     "ws-fake" => "--lua-desync=fake:blob=gz:tcp_seq=-10000:tcp_ack=-66000:ip_id=zero:repeats=5 --lua-desync=multidisorder:pos=1,midsld:ip_id=zero",
     "ws-disorder2" => "--lua-desync=multidisorder:pos=1,sld+2,midsld+2,endhost-3:ip_id=zero",
     _ => "--lua-desync=multidisorder:pos=1,midsld-1:ip_id=zero",
    };
    string extra = ytMode == "ws-fake" ? " --blob=gz:0x00000000" : "";
    ytOptions = $"--wf-tcp-empty=1 --ipcache-hostname=1 --lua-init=@\"{lua}wssize-compensate.lua\" --lua-init=@\"{lua}wssize-retry.lua\"{extra}";
    ytProfile = $"--name=GooglevideoWS --filter-tcp=443 --hostlist-domains=googlevideo.com --payload=all --in-range=-s1 --lua-desync=wssize_first_retry --lua-desync=wssize_compensate --in-range=x --lua-desync=wssize:wsize=1:scale=1 --payload=tls_client_hello {actions} --new";
   }

   var sb = new StringBuilder("--chdir --wf-raw-filter=@\"" + lists + BypassFile + "\"");   // Claude's packets never reach winws2
   int capture = 0;
   foreach (var raw in ReadEntry(strategy + ".bat").Replace("\r", "").Split('\n')) {
    string line = raw.Trim();
    if (line.Length == 0) continue;                       // for /f skips empty lines
    if (capture == 0) {
     if (!line.StartsWith("start ", StringComparison.OrdinalIgnoreCase)) continue;
     int at = line.IndexOf("winws2.exe\"", StringComparison.OrdinalIgnoreCase);
     if (at < 0) continue;
     line = line.Substring(at + "winws2.exe\"".Length);
     capture = 1;
    }
    bool more = line.EndsWith("^");
    if (more) line = line.Substring(0, line.Length - 1);
    line = line.Trim()
     .Replace("%BIN%", bin).Replace("%LISTS%", lists).Replace("%LUA%", lua)
     .Replace("%GameFilterTCP%", gTcp).Replace("%GameFilterUDP%", gUdp).Replace("%GameFilter%", gTcp)
     .Replace("%YoutubeWSOptions%", ytOptions).Replace("%YoutubeWSProfile%", ytProfile);
    if (line.Length > 0) sb.Append(' ').Append(line);
    if (!more) { capture = 2; break; }
   }
   if (capture != 2) throw new InvalidDataException("Could not read the winws2 command from " + strategy);
   if (sb.ToString().Contains('%')) throw new InvalidDataException("Unresolved variable in " + strategy);
   return Regex.Replace(sb.ToString(), @"\s{2,}", " ");
  }

  // ---------- state (no admin needed) ----------
  public sealed class Status {
   public bool PackOk, Installed, ServiceExists, Running, Autostart;
   public string State = "missing", Strategy = "", YtMode = "", GameMode = "", Foreign = "", Error = "";
   public int Vpn;
  }

  public static Status Query() {
   var st = new Status();
   try { Pack(); st.PackOk = true; } catch (Exception ex) { st.Error = ex.Message; }
   st.Installed = File.Exists(Path.Combine(InstallDir, "bin", "winws2.exe"));
   uint s = Scm.State(ServiceName, out uint startType);
   st.ServiceExists = s != 0;
   st.Running = s == Scm.RUNNING || s == Scm.START_PENDING;
   st.State = s switch { 0 => "missing", Scm.RUNNING => "running", Scm.START_PENDING => "starting", Scm.STOP_PENDING => "stopping", _ => "stopped" };
   st.Autostart = startType == Scm.AUTO_START;
   try {
    using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + ServiceName);
    st.Strategy = k?.GetValue("AiDnsStrategy") as string ?? "";
    st.YtMode = k?.GetValue("AiDnsYoutubeWS") as string ?? "";
    st.GameMode = k?.GetValue("AiDnsGameFilter") as string ?? "";
    st.Vpn = int.TryParse(k?.GetValue("AiDnsVpnRevive") as string, out int vr) ? vr : 0;
   } catch { }
   st.Foreign = ForeignInstance();
   return st;
  }

  // another zapret (the user's own folder or its "zapret" service) would fight with ours over WinDivert
  public static string ForeignInstance() {
   try {
    if (Scm.State("zapret", out _) == Scm.RUNNING) return "zapret service";
    int ours = Scm.Pid(ServiceName);
    foreach (var p in Process.GetProcessesByName("winws").Concat(Process.GetProcessesByName("winws2"))) {
     if (ours != 0 && p.Id == ours) continue;   // our own service: runs as SYSTEM, so its path is unreadable without admin
     string path = ProcPath(p);
     if (path.StartsWith(InstallDir, StringComparison.OrdinalIgnoreCase)) continue;
     return string.IsNullOrEmpty(path) ? p.ProcessName + ".exe (pid " + p.Id + ")" : path;
    }
   } catch { }
   return "";
  }

  // Start/Stop without a prompt (the service grants interactive users start/stop); false → needs elevation
  public static bool TryStartStop(bool start, out string detail) {
   detail = "";
   uint err = start ? Scm.Start(ServiceName) : Scm.Stop(ServiceName);
   if (err == 0) {
    for (int i = 0; i < 40; i++) {
     uint s = Scm.State(ServiceName, out _);
     if (start ? s == Scm.RUNNING : s == Scm.STOPPED) { detail = start ? "zapret running" : "zapret stopped"; return true; }
     if (start && s == Scm.STOPPED && i > 4) break;
     Thread.Sleep(250);
    }
    detail = start ? "The zapret service did not stay running" : "The zapret service did not stop";
    return false;
   }
   detail = new System.ComponentModel.Win32Exception((int)err).Message;
   return false;
  }

  // ---------- elevated runs (parent side) ----------
  public static async Task<(bool Ok, string Detail)> RunElevatedAsync(string[] args, Action onTick = null, CancellationToken ct = default) {
   string id = Guid.NewGuid().ToString("N");
   var psi = new ProcessStartInfo(Environment.ProcessPath) { UseShellExecute = true, Verb = Program.ElevationVerb, WindowStyle = ProcessWindowStyle.Hidden };
   psi.ArgumentList.Add("--zapret"); psi.ArgumentList.Add(id);
   foreach (var a in args) psi.ArgumentList.Add(a);
   Process p;
   try { p = Process.Start(psi); }
   catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { return (false, "Cancelled at the admin prompt"); }
   if (p == null) return (false, "Could not start the elevated helper");
   while (!p.HasExited) {
    try { await Task.Delay(700, ct); } catch (OperationCanceledException) { break; }
    onTick?.Invoke();
   }
   onTick?.Invoke();
   try {
    using var doc = JsonDocument.Parse(File.ReadAllText(OpFile(id)));
    var r = doc.RootElement;
    bool ok = r.GetProperty("ok").GetBoolean();
    string d = r.GetProperty("detail").GetString() ?? "";
    try { File.Delete(OpFile(id)); } catch { }
    return (ok, d);
   } catch { return (false, $"The elevated helper ended without a result (exit {(p.HasExited ? p.ExitCode : -1)})"); }
  }

  public sealed class TestRow {
   public string name { get; set; } = "";
   public int ok { get; set; }
   public int err { get; set; }
   public string discord { get; set; } = "";
   public string youtube { get; set; } = "";
   public string google { get; set; } = "";
   public string cloudflare { get; set; } = "";
   public string upload { get; set; } = "";   // YouTube takes a file (test data, no account)
   public string video { get; set; } = "";    // the video servers answer
   public string mode { get; set; } = "";     // the YouTube video mode these results belong to
   public int videoOk { get; set; }
   public int discordMs { get; set; }     // Discord's answer on an open connection; 0 = not measured
   public int discordOpen { get; set; }   // time to open a new connection and get the first answer
   public bool started { get; set; }
   public List<string> failed { get; set; } = new();
  }
  public sealed class TestReport {
   public string version { get; set; } = Version;
   public string time { get; set; } = "";
   public bool running { get; set; }
   public int index { get; set; }
   public int total { get; set; }
   public string current { get; set; } = "";
   public string ytMode { get; set; } = "";
   public string gameMode { get; set; } = "";
   public string best { get; set; } = "";
   public string bestMode { get; set; } = "";
   public bool slowLine { get; set; }   // the PC's own line was busy, so the delays say little about the strategies
   public List<TestRow> results { get; set; } = new();
  }

  public static TestReport ReadTests() {
   try {
    using var fs = new FileStream(TestFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    return JsonSerializer.Deserialize<TestReport>(fs);
   } catch { return null; }
  }

  // ---------- elevated side: AiDns.exe --zapret <id> <verb> … ----------
  public static int RunElevated(string[] args) {
   string id = args.Length > 1 && Regex.IsMatch(args[1], "^[a-f0-9]{32}$") ? args[1] : null;
   bool ok = false; string detail;
   try {
    if (id == null) throw new ArgumentException("bad operation id");
    Directory.CreateDirectory(DataDir);
    string verb = args.Length > 2 ? args[2] : "";
    switch (verb) {
     case "apply":   // apply <strategy> <ytMode> <gameMode> <autostart 0|1> [vpnRevive 0|1..45] [claude 0|1] [sites csv]
      if (args.Length > 8) SetClaudeMode(Arg(args, 8) == "1");
      if (args.Length > 9) { EnsureInstalled(); SetSites(ParseSites(Arg(args, 9))); }
      (ok, detail) = Apply(Arg(args, 3), Arg(args, 4), Arg(args, 5), Arg(args, 6) == "1", int.TryParse(Arg(args, 7), out int vr) ? vr : 0);
      break;
     case "sites":    // sites <csv>: extra blocked sites; winws2 restarts to read the new list
      EnsureInstalled();
      { var sites = ParseSites(Arg(args, 3)); bool changed = SetSites(sites);
        ok = !changed || Scm.State(ServiceName, out _) != Scm.RUNNING || ElevatedStartStop(true);
        detail = ok ? $"zapret now covers {sites.Length} extra site(s)" : "The site list was saved, but zapret did not restart"; }
      break;
     case "claude":   // claude <0|1>: 1 = zapret also handles Claude (fallback), 0 = Claude is excluded
      SetClaudeMode(Arg(args, 3) == "1");
      EnsureClaudeExclusions();
      ok = Scm.State(ServiceName, out _) != Scm.RUNNING || ElevatedStartStop(true);
      detail = ClaudeMode() ? "zapret now also handles Claude (fallback)" : "zapret no longer touches Claude";
      break;
     case "start":
      (ok, detail) = (ElevatedStartStop(true), "zapret running");
      if (!ok) detail = "The zapret service did not start";
      break;
     case "stop":
      (ok, detail) = (ElevatedStartStop(false), "zapret stopped");
      if (!ok) detail = "The zapret service did not stop";
      break;
     case "autostart":
      ok = Scm.SetStartType(ServiceName, Arg(args, 3) == "1" ? Scm.AUTO_START : Scm.DEMAND_START) == 0;
      detail = ok ? (Arg(args, 3) == "1" ? "zapret starts with Windows" : "zapret starts only from AI DNS") : "Could not change the start type";
      break;
     case "remove":
      (ok, detail) = Remove();
      break;
     case "test":     // test <ytMode> <gameMode> [strategy…]
      (ok, detail) = Test(Arg(args, 3), Arg(args, 4), args.Skip(5).ToArray());
      break;
     case "netrepair":   // netrepair <quick|setdns|deep> [arg]
      (ok, detail) = NetRepair.Elevated(Arg(args, 3), Arg(args, 4));
      break;
     case "adapterdns":  // adapterdns <ifIndex> <primary|dhcp> [alternate]
      (ok, detail) = AdapterDns.ElevatedSet(Arg(args, 3), Arg(args, 4), Arg(args, 5));
      break;
     case "directdns":  // directdns <servers csv> <domains csv>
      (ok, detail) = DirectApps.ElevatedApply(Arg(args, 3), Arg(args, 4));
      break;
     case "gamehosts":  // gamehosts <host=ip,…|->: the whole list of game addresses in the hosts file
      (ok, detail) = GamePins.ElevatedApply(Arg(args, 3), Arg(args, 4) != "noflush");
      break;
     case "hostsfile":  // hostsfile <file> <hash> <hash of the present hosts file>
      (ok, detail) = HostsFile.ElevatedSave(Arg(args, 3), Arg(args, 4), Arg(args, 5), Arg(args, 6) != "noflush");
      break;
     case "stopforeign":
      StopForeign();
      { string left = ForeignInstance(); ok = left == ""; detail = ok ? "The other zapret was stopped" : "Could not stop: " + left; }
      break;
     case "vpntest":  // vpntest <strategy> <ytMode> <gameMode> <targetsFile>
      (ok, detail) = VpnTest(Arg(args, 3), Arg(args, 4), Arg(args, 5), Arg(args, 6));
      break;
     default: detail = "unknown verb"; break;
    }
   } catch (Exception ex) { detail = ex.Message; }
   try { if (id != null) File.WriteAllText(OpFile(id), JsonSerializer.Serialize(new { ok, detail })); } catch { }
   return ok ? 0 : 1;
  }

  static string Arg(string[] a, int i) => i < a.Length ? a[i] : "";

  static void EnsureInstalled() {
   string dir = InstallDir, marker = Path.Combine(dir, ".pack-sha256");
   if (File.Exists(marker) && File.ReadAllText(marker).Trim() == ZipSha && File.Exists(Path.Combine(dir, "bin", "winws2.exe"))) return;
   if (Scm.State(ServiceName, out _) == Scm.RUNNING) ElevatedStartStop(false);
   Directory.CreateDirectory(dir);
   using (var z = OpenPack()) {
    foreach (var e in z.Entries) {
     if (!e.FullName.StartsWith(Root, StringComparison.Ordinal) || string.IsNullOrEmpty(e.Name)) continue;
     string rel = e.FullName.Substring(Root.Length);
     if (!(rel.StartsWith("bin/") || rel.StartsWith("lua/") || rel.StartsWith("lists/"))) continue;   // no .bat/.ps1 on disk
     string target = Path.GetFullPath(Path.Combine(dir, rel.Replace('/', '\\')));
     if (!target.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase)) continue;
     Directory.CreateDirectory(Path.GetDirectoryName(target));
     e.ExtractToFile(target, true);
    }
   }
   using (var s = typeof(Zapret).Assembly.GetManifestResourceStream("engines.zapret.NOTICES"))
    if (s != null) { using var f = File.Create(Path.Combine(dir, "THIRD-PARTY-NOTICES.txt")); s.CopyTo(f); }
   // the user list files service.bat creates on first run (winws2 refuses missing lists)
   string lists = Path.Combine(dir, "lists");
   void Seed(string name, string text) { string p = Path.Combine(lists, name); if (!File.Exists(p)) File.WriteAllText(p, text); }
   Seed("ipset-exclude-user.txt", "203.0.113.113/32\r\n");
   Seed("list-general-user.txt", "# Never leave this file empty\r\ndomain.example.abc\r\n");
   Seed("list-exclude-user.txt", "domain.example.abc\r\n");
   File.WriteAllText(marker, ZipSha);
  }

  // Full image path without PROCESS_VM_READ: MainModule fails for our own service's winws2 (runs as SYSTEM), which made it look "foreign".
  [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
  [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, System.Text.StringBuilder buf, ref int size);
  [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
  static string ProcPath(Process p) {
   try { string m = p.MainModule?.FileName; if (!string.IsNullOrEmpty(m)) return m; } catch { }
   IntPtr h = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, p.Id);
   if (h == IntPtr.Zero) return "";
   try { var sb = new System.Text.StringBuilder(1024); int n = sb.Capacity; return QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString(0, n) : ""; }
   finally { CloseHandle(h); }
  }

  static void StopForeign() {
   try { if (Scm.State("zapret", out _) == Scm.RUNNING) Scm.Stop("zapret"); } catch { }
   int ours = Scm.Pid(ServiceName);
   foreach (var p in Process.GetProcessesByName("winws").Concat(Process.GetProcessesByName("winws2"))) {
    if (ours != 0 && p.Id == ours) continue;
    string path = ProcPath(p);
    if (path.StartsWith(InstallDir, StringComparison.OrdinalIgnoreCase)) continue;
    try { p.Kill(); p.WaitForExit(3000); } catch { }
   }
  }

  static void EnableTcpTimestamps() {
   try {
    var p = Process.Start(new ProcessStartInfo("netsh", "interface tcp set global timestamps=enabled") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true });
    p?.WaitForExit(5000);
   } catch { }
  }

  static (bool, string) Apply(string strategy, string ytMode, string gameMode, bool autostart, int vpn) {
   if (!IsStrategy(strategy)) return (false, "Unknown strategy: " + strategy);
   if (vpn != 0 && VpnById(vpn) == null) return (false, "Unknown VPN revive strategy: " + vpn);
   EnsureInstalled();
   EnsureClaudeExclusions();
   StopForeign();
   EnableTcpTimestamps();
   string exe = Path.Combine(InstallDir, "bin", "winws2.exe");
   string cmd = "\"" + exe + "\" " + BuildArgs(strategy, ytMode, gameMode, InstallDir, vpn);
   uint err = Scm.CreateOrUpdate(ServiceName, "AI DNS · zapret (Discord/YouTube)", cmd, autostart ? Scm.AUTO_START : Scm.DEMAND_START);
   if (err != 0) return (false, "Service setup failed: " + new System.ComponentModel.Win32Exception((int)err).Message);
   using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + ServiceName, true)) {
    k?.SetValue("AiDnsStrategy", strategy); k?.SetValue("AiDnsYoutubeWS", ytMode); k?.SetValue("AiDnsGameFilter", gameMode); k?.SetValue("AiDnsVpnRevive", vpn.ToString());
    k?.SetValue("Description", "zapret2 DPI bypass for Discord and YouTube, managed by AI DNS");
   }
   if (!ElevatedStartStop(true)) return (false, $"winws2 did not stay running with {strategy}" + (vpn > 0 ? $" + VPN revive #{vpn}" : "") + " — try another strategy");
   return (true, $"zapret running: {strategy}" + (vpn > 0 ? $" + VPN revive #{vpn}" : ""));
  }

  // Extra sites the provider blocks by DPI (TCP opens, the TLS handshake is dropped). The bundled list covers only Discord,
  // YouTube and Cloudflare, so these go into list-general-user.txt as a marked block. Subdomains are matched by zapret itself.
  // Checked from a Russian line on 2026-12-22 (TLS dropped), plus social networks that are restricted off and on.
  // Not here: Telegram, whose addresses are blocked (no TCP at all), which zapret cannot fix.
  internal static readonly string[] DefaultSites = {
   // social networks and messengers
   "facebook.com", "instagram.com", "x.com", "linkedin.com", "itch.io", "whatsapp.com", "threads.com", "snapchat.com",
   "threads.net", "messenger.com", "bsky.app", "bsky.social", "bsky.network", "quora.com", "tiktok.com", "reddit.com", "pinterest.com", "tumblr.com",
   "viber.com", "signal.org", "line.me",
   // creators, media, games
   "patreon.com", "deviantart.com", "artstation.com", "medium.com", "substack.com", "soundcloud.com", "spotify.com", "dailymotion.com",
   "wattpad.com", "archiveofourown.org", "myanimelist.net", "goodreads.com", "roblox.com", "playstation.com", "chess.com",
   // news
   "bbc.com", "bbc.co.uk", "dw.com", "euronews.com", "voanews.com", "rferl.org", "svoboda.org", "currenttime.tv", "meduza.io", "novayagazeta.eu", "theins.ru", "tvrain.tv",
   // tools
   "proton.me", "torproject.org", "grammarly.com", "canva.com", "notion.so", "notion.com", "speedtest.net",
   // their asset, API and redirect domains (HelperSites)
   "fbcdn.net", "facebook.net", "fb.com", "cdninstagram.com", "twitter.com", "twimg.com", "t.co", "licdn.com", "itch.zone", "whatsapp.net", "wa.me",
   "sc-cdn.net", "snap.com", "quoracdn.net", "tiktokcdn.com", "tiktokv.com", "ttwstatic.com", "redd.it", "redditstatic.com", "redditmedia.com", "pinimg.com",
   "patreonusercontent.com", "deviantart.net", "wixmp.com", "substackcdn.com", "sndcdn.com", "scdn.co", "spotifycdn.com", "dmcdn.net", "rbxcdn.com", "bbci.co.uk", "ooklaserver.net"
  };
  // listed for zapret, but opening them directly proves nothing
  static readonly HashSet<string> HelperSites = new(DefaultSites.SkipWhile(d => d != "fbcdn.net").Concat(new[] { "bsky.social", "bsky.network", "threads.net", "notion.com" }), StringComparer.OrdinalIgnoreCase);
  internal const string PopularToken = "@popular";   // stands for DefaultSites in the helper's arguments and in settings
  const string SitesBegin = "# AI DNS sites - begin", SitesEnd = "# AI DNS sites - end";
  internal static string[] ParseSites(string text) {
   var list = new List<string>();
   foreach (var raw in (text ?? "").Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) {
    if (raw == PopularToken) { list.AddRange(DefaultSites.Where(d => !list.Contains(d))); continue; }
    string h = SiteDoctor.NormalizeHost(raw);
    if (h.StartsWith("www.")) h = h.Substring(4);
    if (h.Length > 253 || !Regex.IsMatch(h, @"^([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z][a-z0-9-]{1,62}$")) continue;
    if (ClaudeHosts.Any(c => h == c || h.EndsWith("." + c))) continue;   // Claude has its own switch
    if (!list.Contains(h)) list.Add(h);
    if (list.Count >= 400) break;
   }
   return list.ToArray();
  }
  static string SitesFile(string dir) => Path.Combine(dir ?? InstallDir, "lists", "list-general-user.txt");
  internal static bool SetSites(string[] sites, string dir = null) => SetMarkedBlock(SitesFile(dir), SitesBegin, SitesEnd, sites, "domain.example.abc");
  // What the installed zapret really has (readable without admin).
  internal static string[] InstalledSites(string dir = null) {
   var list = new List<string>(); bool inside = false;
   try {
    foreach (var l in File.ReadAllLines(SitesFile(dir))) {
     if (l.Trim() == SitesBegin) inside = true;
     else if (l.Trim() == SitesEnd) inside = false;
     else if (inside && l.Trim() != "") list.Add(l.Trim());
    }
   } catch { }
   return list.ToArray();
  }
  internal static string[] CheckableSites(IEnumerable<string> sites) => sites.Where(s => !HelperSites.Contains(s)).Take(80).ToArray();
  // For the strategy test (3 probes each, every strategy): the user's own sites and the biggest built-in ones.
  static IEnumerable<string> StrategyTestSites() {
   var all = CheckableSites(InstalledSites());
   return all.Except(DefaultSites).Take(8).Concat(all.Intersect(DefaultSites).Take(8));
  }
  // www. when it exists: that is the name browsers end up on, and the filter may treat the two names differently
  static string SiteUrl(string s) {
   try { if (System.Net.Dns.GetHostAddresses("www." + s).Length > 0) return "https://www." + s + "/"; } catch { }
   return "https://" + s + "/";
  }
  // Do the sites open right now? Real HTTPS request each, no proxy.
  internal static async Task<List<(string Site, bool Ok)>> CheckSitesAsync(IEnumerable<string> sites) {
   var list = CheckableSites(sites);
   var ok = await Task.WhenAll(list.Select(s => Task.Run(() => ProbeOne(SiteUrl(s), SslProtocols.None))));
   return list.Select((s, i) => (s, ok[i])).ToList();
  }

  // Claude/Anthropic traffic is never touched by zapret: its fake/disorder packets and the ipset-all profile can make
  // Anthropic's hosts see the connection differently (split paths, resets). Their hosts and Anthropic's own IP ranges
  // go into the user exclude lists as a marked block, rewritten on every Apply.
  internal static readonly string[] ClaudeHosts = { "claude.ai", "claude.com", "anthropic.com", "claudeusercontent.com", "clau.de" };
  internal static readonly string[] ClaudeIpRanges = { "160.79.104.0/23", "2607:6bc0::/48" };
  const string ClaudeBegin = "# AI DNS Claude - begin", ClaudeEnd = "# AI DNS Claude - end";
  internal static bool SetMarkedBlock(string file, string begin, string end, string[] lines, string placeholder) {
   var keep = new List<string>(); bool inside = false;
   foreach (var l in File.Exists(file) ? File.ReadAllLines(file) : Array.Empty<string>()) {
    if (l.Trim() == begin) { inside = true; continue; }
    if (l.Trim() == end) { inside = false; continue; }
    if (!inside) keep.Add(l);
   }
   while (keep.Count > 0 && keep[^1].Trim() == "") keep.RemoveAt(keep.Count - 1);
   if (keep.Count == 0 && lines.Length == 0) keep.Add(placeholder);   // winws2 refuses an empty list
   if (lines.Length > 0) { keep.Add(begin); keep.AddRange(lines); keep.Add(end); }
   string text = string.Join(Environment.NewLine, keep) + Environment.NewLine;
   if (File.Exists(file) && File.ReadAllText(file) == text) return false;
   File.WriteAllText(file, text);
   return true;
  }
  // The fallback switch lives with the service (HKLM, like the strategy), so the elevated guard task sees the same choice.
  internal static bool ClaudeMode() { try { using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + ServiceName); return (k?.GetValue("AiDnsClaude") as string) == "1"; } catch { return false; } }
  static void SetClaudeMode(bool on) { try { using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + ServiceName, true); k?.SetValue("AiDnsClaude", on ? "1" : "0"); } catch { } }
  // The lists above only stop zapret from changing Claude's packets after it has read the host name, and through the bridge
  // Claude goes to a smart DNS proxy, not to Anthropic's own addresses. So the addresses Claude really uses are also left
  // out of the WinDivert capture filter: the driver then never hands those packets to winws2 at all.
  internal const string BypassFile = "claude-bypass.txt";
  static readonly string[] BypassHosts = { "claude.ai", "claude.com", "api.anthropic.com", "console.anthropic.com", "a-api.anthropic.com", "statsig.anthropic.com" };
  const int BypassMax = 12;   // WinDivert limits the filter length
  internal static string[] ResolveClaudeIps() {
   var tasks = BypassHosts.Select(h => System.Net.Dns.GetHostAddressesAsync(h, System.Net.Sockets.AddressFamily.InterNetwork)).ToArray();
   foreach (var t in tasks) _ = t.ContinueWith(x => _ = x.Exception, TaskContinuationOptions.OnlyOnFaulted);   // a late failure is expected
   try { Task.WaitAll(tasks, 8000); } catch { }
   return tasks.Where(t => t.IsCompletedSuccessfully).SelectMany(t => t.Result).Select(a => a.ToString()).Where(BypassableIp).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToArray();
  }
  static bool BypassableIp(string ip) => Regex.IsMatch(ip, @"^\d{1,3}(\.\d{1,3}){3}$") && !Regex.IsMatch(ip, @"^(0|10|127|169\.254|192\.168|22[4-9]|2[3-5]\d)\.");
  internal static string BypassFilter(IEnumerable<string> ips) {
   // a test on a missing header field is false in WinDivert, hence the "ipv6 or"
   var sb = new StringBuilder("(ipv6 or ((ip.DstAddr < 160.79.104.0 or ip.DstAddr > 160.79.105.255) and (ip.SrcAddr < 160.79.104.0 or ip.SrcAddr > 160.79.105.255)");
   foreach (var ip in ips) sb.Append($" and ip.DstAddr != {ip} and ip.SrcAddr != {ip}");
   return sb.Append("))").ToString();
  }
  internal static string[] BypassedIps(string dir = null) {
   try { return Regex.Matches(File.ReadAllText(Path.Combine(dir ?? InstallDir, "lists", BypassFile)), @"ip\.DstAddr != ([\d.]+)").Select(m => m.Groups[1].Value).ToArray(); } catch { return Array.Empty<string>(); }
  }
  internal static bool WriteBypass(string dir, bool handle, string[] ips) {
   string file = Path.Combine(dir, "lists", BypassFile), text = "true";
   if (!handle) {
    var known = BypassedIps(dir);
    if (File.Exists(file) && known.Length > 0 && ips.All(known.Contains)) return false;
    text = BypassFilter(ips.Concat(known).Distinct().Take(BypassMax));   // earlier addresses stay: proxies rotate
   }
   if (File.Exists(file) && File.ReadAllText(file) == text) return false;
   File.WriteAllText(file, text);
   return true;
  }
  // The installed service was set up with the capture bypass (older versions were not).
  internal static bool ServiceHasBypass() {
   try { using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + ServiceName); return (k?.GetValue("ImagePath") as string ?? "").Contains(BypassFile, StringComparison.OrdinalIgnoreCase); } catch { return false; }
  }
  // True when zapret, as set up now, leaves every address Claude uses alone.
  internal static bool ClaudeBypassCurrent() {
   if (ClaudeMode()) return true;
   if (!ServiceHasBypass()) return false;
   var known = BypassedIps();
   return ResolveClaudeIps().All(ip => known.Contains(ip) || ip.StartsWith("160.79.104.") || ip.StartsWith("160.79.105."));
  }
  internal static bool EnsureClaudeExclusions(string dir = null, bool? zapretHandlesClaude = null, string[] claudeIps = null) {
   try {
    string lists = Path.Combine(dir ?? InstallDir, "lists");
    if (!Directory.Exists(lists)) return false;
    bool handle = zapretHandlesClaude ?? ClaudeMode();
    bool a = SetMarkedBlock(Path.Combine(lists, "list-exclude-user.txt"), ClaudeBegin, ClaudeEnd, handle ? Array.Empty<string>() : ClaudeHosts, "domain.example.abc");
    bool b = SetMarkedBlock(Path.Combine(lists, "ipset-exclude-user.txt"), ClaudeBegin, ClaudeEnd, handle ? Array.Empty<string>() : ClaudeIpRanges, "203.0.113.113/32");
    bool c = WriteBypass(dir ?? InstallDir, handle, claudeIps ?? (dir == null && !handle ? ResolveClaudeIps() : Array.Empty<string>()));
    return a || b || c;
   } catch { return false; }
  }

  // Elevated callers (guard task, an elevated AI DNS): add the Claude block to an already installed zapret and restart
  // winws2 if it is running, so a zapret set up by an older version stops touching Claude without a manual Restart.
  internal static string RefreshClaudeExclusions() {
   try {
    if (!Directory.Exists(Path.Combine(InstallDir, "lists"))) return "";
    bool changed = EnsureClaudeExclusions();
    if (Scm.State(ServiceName, out uint startType) == Scm.RUNNING && !ServiceHasBypass()) {   // set up by an older version
     var st = Query();
     if (!IsStrategy(st.Strategy)) return "";
     var r = Apply(st.Strategy, st.YtMode, st.GameMode, startType == Scm.AUTO_START, st.Vpn);
     return r.Item1 ? "zapret now bypasses Claude completely (restarted)" : r.Item2;
    }
    if (!changed) return "";
    if (Scm.State(ServiceName, out _) == Scm.RUNNING) return ElevatedStartStop(true) ? "zapret now skips Claude (restarted)" : "zapret list updated; restart it from the Unblock page";
    return "zapret will skip Claude";
   } catch { return ""; }
  }

  // Direct apps: keep a marked block of domains in list-exclude-user.txt; restart winws2 if it is running so it re-reads the list.
  const string DirectBegin = "# AI DNS direct apps - begin", DirectEnd = "# AI DNS direct apps - end";
  internal static string SetDirectExclusions(string[] domains) {
   try {
    string file = Path.Combine(InstallDir, "lists", "list-exclude-user.txt");
    if (!File.Exists(file)) return "";
    var keep = new List<string>(); bool inside = false;
    foreach (var l in File.ReadAllLines(file)) {
     if (l.Trim() == DirectBegin) { inside = true; continue; }
     if (l.Trim() == DirectEnd) { inside = false; continue; }
     if (!inside) keep.Add(l);
    }
    while (keep.Count > 0 && keep[^1].Trim() == "") keep.RemoveAt(keep.Count - 1);
    if (keep.Count == 0) keep.Add("domain.example.abc");   // winws2 refuses an empty list
    if (domains.Length > 0) { keep.Add(DirectBegin); keep.AddRange(domains); keep.Add(DirectEnd); }
    string text = string.Join(Environment.NewLine, keep) + Environment.NewLine;
    if (File.ReadAllText(file) == text) return "";
    File.WriteAllText(file, text);
    if (Scm.State(ServiceName, out _) == Scm.RUNNING) return ElevatedStartStop(true) ? "; zapret restarted and skips them" : "; zapret did not restart — start it again from the zapret page";
    return "; zapret will skip them";
   } catch (Exception ex) { return "; zapret list not updated: " + ex.Message; }
  }

  static bool ElevatedStartStop(bool start) {
   uint s = Scm.State(ServiceName, out _);
   if (s == 0) return !start;
   if (!start && s == Scm.STOPPED) return true;
   if (start && s == Scm.RUNNING) { Scm.Stop(ServiceName); WaitState(Scm.STOPPED, 8000); }
   if (start) Scm.Start(ServiceName); else Scm.Stop(ServiceName);
   bool ok = WaitState(start ? Scm.RUNNING : Scm.STOPPED, 8000);
   if (ok && start) { Thread.Sleep(1200); ok = Scm.State(ServiceName, out _) == Scm.RUNNING; }   // died on bad args?
   return ok;
  }

  static bool WaitState(uint want, int ms) {
   var sw = Stopwatch.StartNew();
   while (sw.ElapsedMilliseconds < ms) { if (Scm.State(ServiceName, out _) == want) return true; Thread.Sleep(200); }
   return false;
  }

  static (bool, string) Remove() {
   if (Scm.State(ServiceName, out _) != 0) { ElevatedStartStop(false); Scm.Delete(ServiceName); }
   try { if (Directory.Exists(InstallDir)) Directory.Delete(InstallDir, true); } catch (Exception ex) { return (false, "Service removed; files left: " + ex.Message); }
   return (true, "zapret removed");
  }

  // ---------- strategy test (elevated): every strategy as a hidden winws2 process, probed like the pack's tester ----------
  static (bool, string) Test(string ytMode, string gameMode, string[] only) {
   EnsureInstalled();
   EnsureClaudeExclusions();
   var list = (only.Length > 0 ? only.Where(IsStrategy) : StrategyNames()).ToList();
   if (list.Count == 0) return (false, "No strategies to test");
   bool wasRunning = Scm.State(ServiceName, out _) == Scm.RUNNING;
   if (wasRunning) ElevatedStartStop(false);
   StopForeign();
   EnableTcpTimestamps();
   var targets = Targets();
   targets.AddRange(StrategyTestSites().Select(s => ("Site " + s, SiteUrl(s))));   // the user's extra sites count too
   var report = new TestReport { running = true, total = list.Count, ytMode = ytMode, gameMode = gameMode, time = DateTime.Now.ToString("yyyy-MM-dd HH:mm") };
   try {
    for (int i = 0; i < list.Count; i++) {
     report.index = i; report.current = list[i]; SaveReport(report);
     var row = new TestRow { name = list[i], mode = ytMode };
     string problem = RunHidden(list[i], ytMode, gameMode, () => { Probe(targets, row); if (row.discord is "ok" or "partial") (row.discordMs, row.discordOpen) = MeasureDiscord().GetAwaiter().GetResult(); });
     row.started = problem == null;
     if (problem != null) { row.err = targets.Count * 3; row.failed.Add(problem); }
     report.results.Add(row);
     SetBest(report);
     SaveReport(report);
    }
    // The YouTube mode only changes the way to the video servers, so it is tried for the best methods, not for all of them.
    report.index = list.Count;
    report.slowLine |= Line.Measure().Slow;
    TuneVideo(report.results, YtModes, (name, mode) => {
     report.current = name + " · " + mode; SaveReport(report);
     int ok = 0;
     return RunHidden(name, mode, gameMode, () => ok = ProbeVideo(targets)) == null ? ok : 0;
    });
   } finally {
    report.running = false; report.index = list.Count; report.current = "";
    SetBest(report);
    SaveReport(report);
    if (wasRunning) ElevatedStartStop(true);
   }
   return (true, string.IsNullOrEmpty(report.best) ? "Test finished — no strategy passed" : $"Test finished — best: {report.best}");
  }

  // Runs winws2 hidden with these settings while the probe looks. null = it ran; otherwise why not.
  static string RunHidden(string strategy, string ytMode, string gameMode, Action probe) {
   string bin = Path.Combine(InstallDir, "bin");
   Process p = null;
   try {
    p = Process.Start(new ProcessStartInfo(Path.Combine(bin, "winws2.exe"), BuildArgs(strategy, ytMode, gameMode, InstallDir)) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = bin, RedirectStandardOutput = true, RedirectStandardError = true });
    p.OutputDataReceived += (_, __) => { }; p.ErrorDataReceived += (_, __) => { };
    p.BeginOutputReadLine(); p.BeginErrorReadLine();
    Thread.Sleep(2500);
    if (p.HasExited) return "winws2 exited at start";
    probe();
    return null;
   } catch (Exception ex) { return ex.Message; }
   finally { try { if (p != null && !p.HasExited) { p.Kill(); p.WaitForExit(3000); } } catch { } }
  }

  // For the three best methods: other YouTube modes until the best method also reaches the video servers.
  internal static void TuneVideo(List<TestRow> rows, string[] modes, Func<string, string, int> videoChecks) {
   foreach (var row in Ranked(rows).Take(3).ToList()) {
    if (Ranked(rows).First().video == "ok") return;
    if (row.video is "" or "ok") continue;
    foreach (var mode in modes.Where(m => m != row.mode)) {
     if (videoChecks(row.name, mode) < 3) continue;
     int had = row.video == "partial" ? row.videoOk : 0;
     row.ok += 3 - had; row.err -= 3 - had; row.videoOk = 3; row.video = "ok"; row.mode = mode;
     row.failed.Remove(VideoKey);
     row.youtube = row.failed.Any(f => f.StartsWith("YouTube", StringComparison.OrdinalIgnoreCase)) ? "partial" : "ok";
     break;
    }
   }
  }
  static void SetBest(TestReport r) { r.best = Best(r.results); r.bestMode = r.results.FirstOrDefault(x => x.name == r.best)?.mode ?? ""; }


  // ---------- VPN revive auto test (elevated): current strategy alone, then + each Golden layer; TLS handshakes to VPN servers ----------
  public static string VpnTestFile => Path.Combine(DataDir, "vpntests.json");
  public sealed class VpnRow { public int id { get; set; } public string name { get; set; } = ""; public int ok { get; set; } public int total { get; set; } public bool started { get; set; } }
  public sealed class VpnReport {
   public string time { get; set; } = ""; public bool running { get; set; } public int index { get; set; } public int total { get; set; }
   public int targets { get; set; } public int baseline { get; set; } = -1; public int best { get; set; } public string strategy { get; set; } = "";
   public List<VpnRow> results { get; set; } = new();
  }
  public static VpnReport ReadVpnTests() {
   try { using var fs = new FileStream(VpnTestFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); return JsonSerializer.Deserialize<VpnReport>(fs); } catch { return null; }
  }
  static void SaveVpn(VpnReport r) { try { string tmp = VpnTestFile + ".tmp"; File.WriteAllText(tmp, JsonSerializer.Serialize(r)); File.Move(tmp, VpnTestFile, true); } catch { } }

  static (bool, string) VpnTest(string strategy, string ytMode, string gameMode, string targetsFile) {
   if (!IsStrategy(strategy)) return (false, "Unknown strategy: " + strategy);
   var targets = new List<(string Host, int Port, string Sni)>();
   try {
    foreach (var l in File.ReadAllLines(targetsFile)) {
     var f = l.Split(' ');
     if (f.Length >= 2 && Regex.IsMatch(f[0], @"^[A-Za-z0-9.\-:\[\]]+$") && int.TryParse(f[1], out int port) && port > 0 && port < 65536)
      targets.Add((f[0].Trim('[', ']'), port, f.Length > 2 ? f[2] : ""));
     if (targets.Count >= 40) break;
    }
   } catch (Exception ex) { return (false, "Could not read the server list: " + ex.Message); }
   if (targets.Count == 0) return (false, "No VPN servers to test — paste your configs or refresh the public list first");
   EnsureInstalled();
   EnsureClaudeExclusions();
   bool wasRunning = Scm.State(ServiceName, out _) == Scm.RUNNING;
   if (wasRunning) ElevatedStartStop(false);
   StopForeign();
   EnableTcpTimestamps();
   var ids = new List<int> { 0 }; ids.AddRange(VpnStrategies().Select(v => v.Id));
   var rep = new VpnReport { running = true, total = ids.Count, targets = targets.Count, strategy = strategy, time = DateTime.Now.ToString("yyyy-MM-dd HH:mm") };
   string bin = Path.Combine(InstallDir, "bin"), exe = Path.Combine(bin, "winws2.exe");
   try {
    for (int i = 0; i < ids.Count; i++) {
     rep.index = i; SaveVpn(rep);
     var row = new VpnRow { id = ids[i], name = ids[i] == 0 ? "Off (no revive)" : VpnById(ids[i]).Name, total = targets.Count };
     Process p = null;
     try {
      var psi = new ProcessStartInfo(exe, BuildArgs(strategy, ytMode, gameMode, InstallDir, ids[i])) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = bin, RedirectStandardOutput = true, RedirectStandardError = true };
      p = Process.Start(psi);
      p.OutputDataReceived += (_, __) => { }; p.ErrorDataReceived += (_, __) => { };
      p.BeginOutputReadLine(); p.BeginErrorReadLine();
      Thread.Sleep(2000);
      row.started = !p.HasExited;
      if (row.started) {
       var tasks = targets.Select(t => HandshakeAsync(t.Host, t.Port, t.Sni)).ToArray();
       Task.WaitAll(tasks, 15000);
       row.ok = tasks.Count(t => t.IsCompletedSuccessfully && t.Result);
      }
     } catch { }
     finally { try { if (p != null && !p.HasExited) { p.Kill(); p.WaitForExit(3000); } } catch { } }
     rep.results.Add(row);
     if (row.id == 0) rep.baseline = row.ok;
     var top = rep.results.Where(r => r.id > 0 && r.started).OrderByDescending(r => r.ok).ThenBy(r => r.id).FirstOrDefault();
     rep.best = top != null && top.ok > Math.Max(rep.baseline, 0) ? top.id : 0;
     SaveVpn(rep);
    }
   } finally {
    rep.running = false; rep.index = ids.Count; SaveVpn(rep);
    if (wasRunning) ElevatedStartStop(true);
   }
   return (true, rep.best > 0 ? $"VPN test finished — best: #{rep.best}" : "VPN test finished — revive did not help, keep it Off");
  }

  static async Task<bool> HandshakeAsync(string host, int port, string sni) {
   using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
   try {
    using var tcp = new System.Net.Sockets.TcpClient();
    await tcp.ConnectAsync(host, port, cts.Token);
    using var ssl = new System.Net.Security.SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
    await ssl.AuthenticateAsClientAsync(new System.Net.Security.SslClientAuthenticationOptions {
     TargetHost = string.IsNullOrWhiteSpace(sni) ? host : sni, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
     CertificateRevocationCheckMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck }, cts.Token);
    return true;
   } catch { return false; }
  }

  // Among methods that do the same (one site more or less is chance), the one where Discord opens and answers fastest.
  internal static string Best(List<TestRow> rows) {
   var top = Ranked(rows).FirstOrDefault();
   if (top == null) return "";
   if (top.discordMs <= 0) return top.name;
   return Ranked(rows).Where(r => r.discordMs > 0 && r.ok >= top.ok - 3 && r.discord == top.discord && r.upload == top.upload && r.video == top.video)
    .OrderBy(r => (r.discordMs + r.discordOpen) / 50).First().name;
  }
  // Checks passed; uploading and video count double, because a method without them is no use for YouTube.
  static IEnumerable<TestRow> Ranked(List<TestRow> rows) => rows.Where(r => r.started && r.ok > 0)
    .OrderByDescending(r => r.ok + (r.upload == "ok" ? 3 : 0) + (r.video == "ok" ? 3 : 0))
    .ThenBy(r => r.discord == "ok" ? 0 : r.discord == "partial" ? 1 : 2)
    .ThenBy(r => r.name.Length);

  static void SaveReport(TestReport r) {
   try { string tmp = TestFile + ".tmp"; File.WriteAllText(tmp, JsonSerializer.Serialize(r)); File.Move(tmp, TestFile, true); } catch { }
  }

  static List<(string Key, string Url)> Targets() {
   var list = new List<(string, string)>();
   try {
    foreach (var raw in ReadEntry("utils/targets.txt").Split('\n')) {
     var m = Regex.Match(raw.Trim(), "^(\\w+)\\s*=\\s*\"(https?://[^\"]+)\"");
     if (m.Success) list.Add((m.Groups[1].Value, m.Groups[2].Value));
    }
   } catch { }
   if (list.Count == 0) list.AddRange(new[] { ("DiscordMain", "https://discord.com"), ("DiscordGateway", "https://gateway.discord.gg"), ("YouTubeWeb", "https://www.youtube.com"), ("GoogleMain", "https://www.google.com") });
   if (!list.Any(t => t.Item1 == VideoKey)) list.Add((VideoKey, "https://redirector.googlevideo.com"));
   list.Add((UploadKey, "https://upload.youtube.com/upload/studio"));
   return list;
  }

  // HTTP/1.1, TLS 1.2 and TLS 1.3 for every target, no proxy (the pack's tester uses curl -I --noproxy * the same way)
  static void Probe(List<(string Key, string Url)> targets, TestRow row) {
   var results = new System.Collections.Concurrent.ConcurrentBag<(string Key, bool Ok)>();
   var tasks = new List<Task>();
   foreach (var t in targets)
    foreach (var proto in new[] { SslProtocols.None, SslProtocols.Tls12, SslProtocols.Tls13 })
     tasks.Add(Task.Run(async () => results.Add((t.Key, t.Key == UploadKey ? await ProbeUpload(t.Url, proto) : await ProbeOne(t.Url, proto, t.Key == VideoKey ? VideoSeconds : 6)))));
   Task.WaitAll(tasks.ToArray(), 20000);
   var all = results.ToList();
   // a probe that never finished is a failure: without this a hanging site was missing from the failed list and looked fine
   foreach (var g in targets.Select(t => t.Key).Distinct().ToList())
    for (int n = all.Count(x => x.Key == g); n < 3 * targets.Count(t => t.Key == g); n++) all.Add((g, false));
   row.ok = all.Count(x => x.Ok); row.err = targets.Count * 3 - row.ok;
   string Verdict(string prefix) {
    var r = all.Where(x => x.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
    if (r.Count == 0) return "";
    int ok = r.Count(x => x.Ok);
    return ok == r.Count ? "ok" : ok == 0 ? "fail" : "partial";
   }
   row.discord = Verdict("Discord"); row.youtube = Verdict("YouTube"); row.google = Verdict("Google"); row.cloudflare = Verdict("Cloudflare");
   row.upload = Verdict(UploadKey); row.video = Verdict(VideoKey); row.videoOk = all.Count(x => x.Key == VideoKey && x.Ok);
   row.failed = all.Where(x => !x.Ok).Select(x => x.Key).Distinct().ToList();
  }

  internal const string DiscordUrl = "https://gateway.discord.gg/";
  // (answer on an open connection, opening a new one) in ms, the middle of several; (0, 0) = no answer
  internal static async Task<(int Answer, int Open)> MeasureDiscord(string url = DiscordUrl, int rounds = 2) {
   var opens = new List<int>(); var answers = new List<int>();
   for (int i = 0; i < rounds; i++) {
    try {
     using var c = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(4), ConnectCallback = AnthropicRoute.Connect() }) { Timeout = TimeSpan.FromSeconds(6) };
     for (int n = 0; n < 4; n++) {
      var sw = Stopwatch.StartNew();
      using var req = new HttpRequestMessage(HttpMethod.Head, url) { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
      using var resp = await c.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
      (n == 0 ? opens : answers).Add(Math.Max(1, (int)sw.ElapsedMilliseconds));
     }
    } catch { }
   }
   return answers.Count == 0 ? (0, 0) : (Middle(answers), Middle(opens));
  }
  static int Middle(List<int> v) { v.Sort(); return v[v.Count / 2]; }

  const string VideoKey = "YouTubeVideoRedirect", UploadKey = "YouTubeUpload";
  const int VideoSeconds = 12;   // the "Youtube WS" modes make the start of a video connection slow on purpose
  static int ProbeVideo(List<(string Key, string Url)> targets) {
   string url = targets.First(t => t.Key == VideoKey).Url;
   var tasks = new[] { SslProtocols.None, SslProtocols.Tls12, SslProtocols.Tls13 }.Select(p => Task.Run(() => ProbeOne(url, p, VideoSeconds))).ToArray();
   Task.WaitAll(tasks, 20000);
   return tasks.Count(t => t.IsCompletedSuccessfully && t.Result);
  }

  // Sends 256 KB of zeros to YouTube's upload server, without an account: it takes them all and answers "bad request".
  // A blocked or frozen upload never gets that answer.
  internal const int UploadBytes = 256 * 1024;
  internal static async Task<bool> ProbeUpload(string url, SslProtocols proto, int seconds = 15) {
   try {
    var h = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(6), PooledConnectionLifetime = TimeSpan.Zero, ConnectCallback = AnthropicRoute.Connect() };
    if (proto != SslProtocols.None) h.SslOptions.EnabledSslProtocols = proto;
    using var c = new HttpClient(h) { Timeout = TimeSpan.FromSeconds(seconds) };
    using var req = new HttpRequestMessage(HttpMethod.Post, url) { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact, Content = new ByteArrayContent(new byte[UploadBytes]) };
    using var resp = await c.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
    return true;
   } catch { return false; }
  }

  static async Task<bool> ProbeOne(string url, SslProtocols proto, int seconds = 6) {
   try {
    var h = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(3), PooledConnectionLifetime = TimeSpan.Zero, ConnectCallback = AnthropicRoute.Connect() };
    if (proto != SslProtocols.None) h.SslOptions.EnabledSslProtocols = proto;
    using var c = new HttpClient(h) { Timeout = TimeSpan.FromSeconds(seconds) };
    using var req = new HttpRequestMessage(HttpMethod.Head, url) { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
    using var resp = await c.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
    return true;   // any HTTP answer means the TLS session got through
   } catch { return false; }
  }
 }

 // The PC's own line: a full or badly negotiated one makes everything slow, whatever the strategy.
 internal sealed record Line(int RouterMs, int LinkMbps, bool Wired, double UpMbps, double DownMbps) {
  public bool Slow => RouterMs >= 100;
  public static readonly Line None = new(-1, 0, false, 0, 0);
  public static Line Measure() {
   try {
    var nic = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
     .Where(n => n.NetworkInterfaceType is System.Net.NetworkInformation.NetworkInterfaceType.Ethernet or System.Net.NetworkInformation.NetworkInterfaceType.GigabitEthernet or System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211)
     .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up)
     .Select(n => (Nic: n, Gw: n.GetIPProperties().GatewayAddresses.Select(g => g.Address).FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !a.Equals(IPAddress.Any))))
     .Where(x => x.Gw != null).OrderByDescending(x => x.Nic.GetIPStatistics().BytesReceived).FirstOrDefault();
    if (nic.Nic == null) return None;
    var a = nic.Nic.GetIPStatistics(); var sw = Stopwatch.StartNew(); var ms = new List<int>();
    using (var ping = new System.Net.NetworkInformation.Ping())
     for (int i = 0; i < 5; i++) {
      var r = ping.Send(nic.Gw, 1500);
      if (r.Status == System.Net.NetworkInformation.IPStatus.Success) ms.Add((int)r.RoundtripTime);
      Thread.Sleep(200);
     }
    var b = nic.Nic.GetIPStatistics(); double s = sw.Elapsed.TotalSeconds * 1e6 / 8;
    ms.Sort();
    return new Line(ms.Count == 0 ? -1 : ms[ms.Count / 2], (int)(nic.Nic.Speed / 1_000_000), nic.Nic.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211,
     Math.Round((b.BytesSent - a.BytesSent) / s, 1), Math.Round((b.BytesReceived - a.BytesReceived) / s, 1));
   } catch { return None; }
  }
 }

 // Minimal Service Control Manager interop (sc.exe would need fragile binPath quoting).
 internal static class Scm {
  public const uint STOPPED = 1, START_PENDING = 2, STOP_PENDING = 3, RUNNING = 4;
  public const uint AUTO_START = 2, DEMAND_START = 3;
  const uint SC_MANAGER_CONNECT = 0x1, SC_MANAGER_ALL_ACCESS = 0xF003F, SERVICE_ALL_ACCESS = 0xF01FF;
  const uint SERVICE_QUERY_CONFIG = 0x1, SERVICE_QUERY_STATUS = 0x4, SERVICE_START = 0x10, SERVICE_STOP = 0x20;
  const uint SERVICE_WIN32_OWN_PROCESS = 0x10, SERVICE_ERROR_NORMAL = 1, SERVICE_NO_CHANGE = 0xFFFFFFFF;
  // default service DACL, plus start (RP) / stop (WP) for interactive users
  const string Sddl = "D:(A;;CCLCSWRPWPDTLOCRRC;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWRPWPLOCRRC;;;IU)(A;;CCLCSWLOCRRC;;;SU)";

  [StructLayout(LayoutKind.Sequential)] struct SERVICE_STATUS { public uint Type, State, Controls, Win32Exit, SpecificExit, CheckPoint, WaitHint; }
  [StructLayout(LayoutKind.Sequential)] struct QUERY_SERVICE_CONFIG { public uint Type, StartType, ErrorControl; public IntPtr Bin, Group; public uint Tag; public IntPtr Deps, User, Display; }

  [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr OpenSCManager(string m, string db, uint access);
  [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr OpenService(IntPtr scm, string name, uint access);
  [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr CreateService(IntPtr scm, string name, string display, uint access, uint type, uint start, uint err, string bin, string group, IntPtr tag, string deps, string user, string pwd);
  [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool ChangeServiceConfig(IntPtr svc, uint type, uint start, uint err, string bin, string group, IntPtr tag, string deps, string user, string pwd, string display);
  [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool StartService(IntPtr svc, int n, string[] args);
  [DllImport("advapi32.dll", SetLastError = true)] static extern bool ControlService(IntPtr svc, uint ctl, ref SERVICE_STATUS st);
  [DllImport("advapi32.dll", SetLastError = true)] static extern bool QueryServiceStatus(IntPtr svc, ref SERVICE_STATUS st);
  [DllImport("advapi32.dll", SetLastError = true)] static extern bool QueryServiceConfig(IntPtr svc, IntPtr buf, uint size, out uint needed);
  [DllImport("advapi32.dll", SetLastError = true)] static extern bool DeleteService(IntPtr svc);
  [DllImport("advapi32.dll", SetLastError = true)] static extern bool CloseServiceHandle(IntPtr h);
  [DllImport("advapi32.dll", SetLastError = true)] static extern bool SetServiceObjectSecurity(IntPtr svc, uint info, IntPtr sd);
  [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string sddl, uint rev, out IntPtr sd, out uint size);
  [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr h);

  static uint Err() => (uint)Marshal.GetLastWin32Error();

  [StructLayout(LayoutKind.Sequential)] struct SERVICE_STATUS_PROCESS { public uint Type, State, Controls, Win32Exit, SpecificExit, CheckPoint, WaitHint, ProcessId, Flags; }
  [DllImport("advapi32.dll", SetLastError = true)] static extern bool QueryServiceStatusEx(IntPtr svc, int level, ref SERVICE_STATUS_PROCESS buf, int size, out int needed);
  // process id of a running service (0 if none); needs only SERVICE_QUERY_STATUS
  public static int Pid(string name) {
   IntPtr scm = OpenSCManager(null, null, SC_MANAGER_CONNECT); if (scm == IntPtr.Zero) return 0;
   try {
    IntPtr svc = OpenService(scm, name, SERVICE_QUERY_STATUS); if (svc == IntPtr.Zero) return 0;
    try { var st = new SERVICE_STATUS_PROCESS(); return QueryServiceStatusEx(svc, 0, ref st, Marshal.SizeOf<SERVICE_STATUS_PROCESS>(), out _) ? (int)st.ProcessId : 0; }
    finally { CloseServiceHandle(svc); }
   } finally { CloseServiceHandle(scm); }
  }

  public static uint State(string name, out uint startType) {
   startType = 0;
   IntPtr scm = OpenSCManager(null, null, SC_MANAGER_CONNECT); if (scm == IntPtr.Zero) return 0;
   try {
    IntPtr svc = OpenService(scm, name, SERVICE_QUERY_STATUS | SERVICE_QUERY_CONFIG);
    if (svc == IntPtr.Zero) svc = OpenService(scm, name, SERVICE_QUERY_STATUS);
    if (svc == IntPtr.Zero) return 0;
    try {
     var st = new SERVICE_STATUS();
     if (!QueryServiceStatus(svc, ref st)) return 0;
     QueryServiceConfig(svc, IntPtr.Zero, 0, out uint need);
     if (need > 0) {
      IntPtr buf = Marshal.AllocHGlobal((int)need);
      try { if (QueryServiceConfig(svc, buf, need, out _)) startType = Marshal.PtrToStructure<QUERY_SERVICE_CONFIG>(buf).StartType; }
      finally { Marshal.FreeHGlobal(buf); }
     }
     return st.State;
    } finally { CloseServiceHandle(svc); }
   } finally { CloseServiceHandle(scm); }
  }

  static uint WithService(string name, uint access, Func<IntPtr, bool> act) {
   IntPtr scm = OpenSCManager(null, null, SC_MANAGER_CONNECT); if (scm == IntPtr.Zero) return Err();
   try {
    IntPtr svc = OpenService(scm, name, access); if (svc == IntPtr.Zero) return Err();
    try { return act(svc) ? 0 : Err(); } finally { CloseServiceHandle(svc); }
   } finally { CloseServiceHandle(scm); }
  }

  public static uint Start(string name) {
   uint e = WithService(name, SERVICE_START, s => StartService(s, 0, null));
   return e == 1056 ? 0 : e;   // already running
  }
  public static uint Stop(string name) {
   uint e = WithService(name, SERVICE_STOP, s => { var st = new SERVICE_STATUS(); return ControlService(s, 1, ref st); });
   return e == 1062 ? 0 : e;   // not running
  }
  public static uint Delete(string name) => WithService(name, SERVICE_ALL_ACCESS, s => DeleteService(s));
  public static uint SetStartType(string name, uint start) => WithService(name, SERVICE_ALL_ACCESS, s => ChangeServiceConfig(s, SERVICE_NO_CHANGE, start, SERVICE_NO_CHANGE, null, null, IntPtr.Zero, null, null, null, null));

  public static uint CreateOrUpdate(string name, string display, string binPath, uint start) {
   IntPtr scm = OpenSCManager(null, null, SC_MANAGER_ALL_ACCESS); if (scm == IntPtr.Zero) return Err();
   try {
    IntPtr svc = OpenService(scm, name, SERVICE_ALL_ACCESS);
    if (svc == IntPtr.Zero) {
     svc = CreateService(scm, name, display, SERVICE_ALL_ACCESS, SERVICE_WIN32_OWN_PROCESS, start, SERVICE_ERROR_NORMAL, binPath, null, IntPtr.Zero, null, null, null);
     if (svc == IntPtr.Zero) return Err();
    } else if (!ChangeServiceConfig(svc, SERVICE_WIN32_OWN_PROCESS, start, SERVICE_ERROR_NORMAL, binPath, null, IntPtr.Zero, null, null, null, display)) {
     uint e = Err(); CloseServiceHandle(svc); return e;
    }
    try {
     if (ConvertStringSecurityDescriptorToSecurityDescriptor(Sddl, 1, out IntPtr sd, out _)) {
      try { SetServiceObjectSecurity(svc, 4 /* DACL */, sd); } finally { LocalFree(sd); }
     }
     return 0;
    } finally { CloseServiceHandle(svc); }
   } finally { CloseServiceHandle(scm); }
  }
 }
}
