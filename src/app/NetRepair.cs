// "Repair internet": after a VPN, the bridge or a hand-set DNS is turned off, the internet often stays broken by
// what is left behind, not by the DNS cache: a system proxy pointing at a closed local port, a static adapter DNS
// that no longer answers, routes into a VPN adapter, stale caches. Check → snapshot → fix only what is broken → check again.
// Bridge NRPT rules are removed by the bridge's own owned restore (WebUiForm), never by a blanket delete here.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace AntigravityGeminiDns {
 public sealed class NetCheck {
  public string id { get; set; } = "";
  public string title { get; set; } = "";
  public string tone { get; set; } = "muted";   // good | warn | info | muted
  public string detail { get; set; } = "";
 }
 public sealed class NetReport {
  public string time { get; set; } = "";
  public bool online { get; set; }
  public string verdict { get; set; } = "";
  public string tone { get; set; } = "muted";
  public List<NetCheck> checks { get; set; } = new();
  public List<string> steps { get; set; } = new();   // what the last repair did
  public bool canUndo { get; set; }
  public string undoTime { get; set; } = "";
  public bool rebootNeeded { get; set; }
 }

 public static class NetRepair {
  static readonly Regex VpnAdapter = new(@"tun|tap|wintun|wireguard|happ|tailscale|amnezia|outline|openvpn|v2ray|xray|sing-?box|hiddify|clash|mihomo|nekoray|warp|zerotier|radmin|hamachi", RegexOptions.IgnoreCase);
  const string InetKey = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
  static string SnapshotFile => Path.Combine(AppSettings.UserDataDir, "netrepair-snapshot.json");

  // ---------------- snapshot (what Undo restores) ----------------
  public sealed class Snapshot {
   public string time { get; set; } = "";
   public int proxyEnable { get; set; }
   public string proxyServer { get; set; } = "";
   public string autoConfigUrl { get; set; } = "";
   public bool proxyChanged { get; set; }
   public List<AdapterDnsState> adapters { get; set; } = new();   // only adapters whose DNS the repair changed
  }
  public sealed class AdapterDnsState { public int index { get; set; } public string name { get; set; } = ""; public string[] dns { get; set; } = Array.Empty<string>(); }

  public static Snapshot ReadSnapshot() { try { return JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(SnapshotFile)); } catch { return null; } }
  static void SaveSnapshot(Snapshot s) { Directory.CreateDirectory(Path.GetDirectoryName(SnapshotFile)); File.WriteAllText(SnapshotFile, JsonSerializer.Serialize(s)); }
  public static void DropSnapshot() { try { File.Delete(SnapshotFile); } catch { } }

  // ---------------- system proxy (HKCU: done in the user's own process, not the elevated helper) ----------------
  public sealed class ProxyState { public bool on; public string server = ""; public string pac = ""; public string host = ""; public int port; public bool local; public bool alive = true; public string owner = ""; }
  public static ProxyState ReadProxy() {
   var st = new ProxyState();
   try {
    using var k = Registry.CurrentUser.OpenSubKey(InetKey);
    st.on = Convert.ToInt32(k?.GetValue("ProxyEnable") ?? 0) == 1;
    st.server = k?.GetValue("ProxyServer") as string ?? "";
    st.pac = k?.GetValue("AutoConfigURL") as string ?? "";
   } catch { }
   string target = st.on ? st.server : "";
   if (target.Contains('=')) target = target.Split(';').Select(x => x.Split('=')).Where(x => x.Length == 2).Select(x => x[1]).FirstOrDefault() ?? "";   // http=127.0.0.1:1080;https=…
   if (target.Length == 0 && st.pac.Length > 0 && Uri.TryCreate(st.pac, UriKind.Absolute, out var pu)) target = pu.Host + ":" + pu.Port;
   var m = Regex.Match(target, @"^(?:[a-z]+://)?\[?([^\]\s/]+?)\]?:(\d{1,5})", RegexOptions.IgnoreCase);
   if (m.Success) {
    st.host = m.Groups[1].Value; st.port = int.Parse(m.Groups[2].Value);
    st.local = st.host == "127.0.0.1" || st.host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || st.host == "::1";
    if (st.local) {
     var holder = PortUsage.Holder(st.port);
     st.alive = holder != null; st.owner = holder?.process ?? "";
    }
   }
   return st;
  }
  static void WriteProxy(int enable, string server, string pac) {
   using var k = Registry.CurrentUser.CreateSubKey(InetKey);
   k.SetValue("ProxyEnable", enable, RegistryValueKind.DWord);
   if (string.IsNullOrEmpty(server)) k.DeleteValue("ProxyServer", false); else k.SetValue("ProxyServer", server);
   if (string.IsNullOrEmpty(pac)) k.DeleteValue("AutoConfigURL", false); else k.SetValue("AutoConfigURL", pac);
   NotifyProxyChanged();
  }
  [System.Runtime.InteropServices.DllImport("wininet.dll", SetLastError = true)] static extern bool InternetSetOption(IntPtr h, int opt, IntPtr buf, int len);
  static void NotifyProxyChanged() { try { InternetSetOption(IntPtr.Zero, 39, IntPtr.Zero, 0); InternetSetOption(IntPtr.Zero, 37, IntPtr.Zero, 0); } catch { } }   // SETTINGS_CHANGED, REFRESH

  // ---------------- check (read-only) ----------------
  public static async Task<NetReport> CheckAsync(bool bridgeActive, CancellationToken ct) {
   var rep = new NetReport { time = DateTime.Now.ToString("HH:mm:ss") };
   var snap = ReadSnapshot();
   rep.canUndo = snap != null; rep.undoTime = snap?.time ?? "";

   // 1. web reachability through the normal Windows path (system proxy + system DNS), like a browser
   var web = await WebAsync(ct);
   rep.online = web.ok > 0;
   rep.checks.Add(new NetCheck { id = "web", title = "Websites", tone = web.ok == web.total ? "good" : web.ok > 0 ? "info" : "warn",
    detail = web.ok == web.total ? $"All {web.total} test sites open ({web.ms} ms)" : web.ok > 0 ? $"{web.ok} of {web.total} test sites open — {web.fail}" : "No test site opens — " + web.fail });

   // 2. system DNS vs. raw DNS to 1.1.1.1: tells "DNS is broken" from "no internet at all"
   var sys = await SysDnsAsync(ct);
   var raw = await AdapterDns.TestAsync("1.1.1.1", ct);
   bool rawOk = raw.answered > 0;
   rep.checks.Add(new NetCheck { id = "dns", title = "DNS", tone = sys.ok ? "good" : rawOk ? "warn" : "warn",
    detail = sys.ok ? $"Windows resolves names ({sys.ms} ms)" : rawOk ? "Windows cannot resolve names, but 1.1.1.1 answers directly — a broken DNS setting, not the line" : "No DNS answers at all — no connection to the internet (cable / Wi-Fi / router / VPN adapter)" });

   // 3. adapters: static DNS that does not answer, default route through a VPN adapter
   var adapters = AdapterDns.List().Where(a => a.up).ToList();
   foreach (var a in adapters.Where(a => !a.dhcp && a.dns.Length > 0)) {
    var t = await AdapterDns.TestAsync(a.dns[0], ct);
    bool ok = t.answered > 0;
    rep.checks.Add(new NetCheck { id = "adns:" + a.index, title = $"{a.name}: fixed DNS", tone = ok ? "info" : "warn",
     detail = ok ? $"{string.Join(", ", a.dns)} answers ({t.ms} ms) — kept" : $"{string.Join(", ", a.dns)} does not answer — will be set back to automatic" });
   }
   if (!adapters.Any(a => a.primary)) rep.checks.Add(new NetCheck { id = "gw", title = "Network", tone = "warn", detail = "No adapter has a default gateway — not connected to a router / Wi-Fi" });
   foreach (var ni in SafeNics().Where(n => n.OperationalStatus == OperationalStatus.Up && VpnAdapter.IsMatch(n.Name + " " + n.Description) && !Regex.IsMatch(n.Name + " " + n.Description, "teredo|isatap|6to4|pseudo-interface", RegexOptions.IgnoreCase))) {
    bool gw = false; try { gw = ni.GetIPProperties().GatewayAddresses.Any(g => !g.Address.Equals(IPAddress.Any) && !g.Address.Equals(IPAddress.IPv6Any)); } catch { }
    if (!gw) continue;   // no default route: not in the way
    rep.checks.Add(new NetCheck { id = "vpn:" + ni.Id, title = "VPN adapter: " + ni.Name, tone = gw ? (rep.online ? "info" : "warn") : "muted",
     detail = gw ? (rep.online ? "Up and carries a default route — fine while that VPN is connected" : "Up and carries a default route — if its VPN app is closed, traffic goes into a dead tunnel: reconnect the VPN or disable this adapter in Network Connections")
                 : "Up, no default route — not in the way" });
   }

   // 4. system proxy
   var px = ReadProxy();
   if (px.on || px.pac.Length > 0) {
    string what = px.on ? px.server : "PAC " + px.pac;
    rep.checks.Add(px.local && !px.alive
     ? new NetCheck { id = "proxy", title = "System proxy", tone = "warn", detail = $"{what} — nothing listens on port {px.port} (a closed VPN app left it on). Browsers fail until it is turned off" }
     : new NetCheck { id = "proxy", title = "System proxy", tone = "info", detail = $"{what}" + (px.local ? $" — {px.owner} is running, kept" : " — remote proxy, kept") });
   } else rep.checks.Add(new NetCheck { id = "proxy", title = "System proxy", tone = "good", detail = "Off" });

   // 5. bridge
   rep.checks.Add(new NetCheck { id = "bridge", title = "AI DNS bridge", tone = bridgeActive ? "info" : "good",
    detail = bridgeActive ? "On — its rules send AI domains to the bridge resolver; repair turns it off cleanly" : "Off — no AI DNS rules active" });

   (rep.verdict, rep.tone) = Verdict(rep);
   return rep;
  }

  static (string, string) Verdict(NetReport r) {
   var bad = r.checks.Where(c => c.tone == "warn").ToList();
   var web = r.checks.FirstOrDefault(c => c.id == "web");
   if (r.online && bad.Count == 0) return web != null && web.tone != "good" ? ("Internet works, but some test sites do not open — " + web.detail + ". Could be the site itself; Quick repair cannot unblock sites.", "info") : ("Internet works.", "good");
   if (r.online) return ("Internet works, with problems: " + string.Join("; ", bad.Select(b => b.title)) + ". Quick repair fixes these.", "info");
   if (bad.Any(b => b.id == "gw")) return ("Not connected to a network — check Wi-Fi / cable first. Repair cannot fix that.", "warn");
   return ("Internet is broken: " + string.Join("; ", bad.Select(b => b.title)) + ". Run Quick repair.", "warn");
  }

  static IEnumerable<NetworkInterface> SafeNics() { try { return NetworkInterface.GetAllNetworkInterfaces(); } catch { return Array.Empty<NetworkInterface>(); } }

  static async Task<(int ok, int total, int ms, string fail)> WebAsync(CancellationToken ct) {
   var urls = new[] { "http://www.msftconnecttest.com/connecttest.txt", "https://www.cloudflare.com/cdn-cgi/trace", "https://www.apple.com/library/test/success.html" };
   using var h = new HttpClient(new HttpClientHandler { UseProxy = true, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(7) };   // system proxy, like a browser
   var res = await Task.WhenAll(urls.Select(async u => {
    var sw = Stopwatch.StartNew();
    try { using var r = await h.GetAsync(u, HttpCompletionOption.ResponseHeadersRead, ct); return ((int)r.StatusCode < 500, (int)sw.ElapsedMilliseconds, ""); }
    catch (HttpRequestException ex) when (ex.InnerException is SocketException se) { return (false, -1, new Uri(u).Host + ": " + se.SocketErrorCode); }
    catch (TaskCanceledException) { return (false, -1, new Uri(u).Host + ": timeout"); }
    catch (Exception ex) { return (false, -1, new Uri(u).Host + ": " + (ex.InnerException?.Message ?? ex.Message)); }
   }));
   var okMs = res.Where(x => x.Item1).Select(x => x.Item2).ToList();
   return (okMs.Count, urls.Length, okMs.Count > 0 ? okMs.Min() : -1, string.Join(", ", res.Where(x => !x.Item1).Select(x => x.Item3)));
  }

  static async Task<(bool ok, int ms)> SysDnsAsync(CancellationToken ct) {
   foreach (var host in new[] { "www.google.com", "www.cloudflare.com", "www.microsoft.com" }) {
    var sw = Stopwatch.StartNew();
    try {
     using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(4000);
     var a = await Dns.GetHostAddressesAsync(host + ".", cts.Token);   // trailing dot: no suffix search
     if (a.Length > 0) return (true, (int)sw.ElapsedMilliseconds);
    } catch { }
   }
   return (false, -1);
  }

  // ---------------- quick repair (user part) ----------------
  // Returns the elevated arguments to run (or null when nothing needs admin) and records the snapshot.
  public static (string[] ElevatedArgs, List<string> Steps) PrepareQuick(NetReport before) {
   var steps = new List<string>();
   // a second repair keeps the first snapshot's originals, so Undo always goes back to the state before any repair
   var prev = ReadSnapshot();
   var snap = new Snapshot { time = DateTime.Now.ToString("yyyy-MM-dd HH:mm") };
   if (prev != null) { snap = prev; }
   else using (var k = Registry.CurrentUser.OpenSubKey(InetKey)) {
    snap.proxyEnable = Convert.ToInt32(k?.GetValue("ProxyEnable") ?? 0);
    snap.proxyServer = k?.GetValue("ProxyServer") as string ?? "";
    snap.autoConfigUrl = k?.GetValue("AutoConfigURL") as string ?? "";
   }
   var px = ReadProxy();
   if ((px.on || px.pac.Length > 0) && px.local && !px.alive) {
    if (!snap.proxyChanged) {   // record the values being replaced now (the first snapshot may predate them)
     using var k = Registry.CurrentUser.OpenSubKey(InetKey);
     snap.proxyEnable = Convert.ToInt32(k?.GetValue("ProxyEnable") ?? 0);
     snap.proxyServer = k?.GetValue("ProxyServer") as string ?? "";
     snap.autoConfigUrl = k?.GetValue("AutoConfigURL") as string ?? "";
    }
    WriteProxy(0, snap.proxyServer, "");
    snap.proxyChanged = true;
    steps.Add($"Turned off the dead system proxy ({(px.on ? px.server : px.pac)})");
   }
   var reset = new List<string>();
   foreach (var c in before.checks.Where(c => c.id.StartsWith("adns:") && c.tone == "warn")) {
    int idx = int.Parse(c.id.Substring(5));
    var a = AdapterDns.List().FirstOrDefault(x => x.index == idx);
    if (a == null) continue;
    if (!snap.adapters.Any(x => x.index == idx)) snap.adapters.Add(new AdapterDnsState { index = idx, name = a.name, dns = a.dns });
    reset.Add(idx.ToString());
   }
   SaveSnapshot(snap);
   return (new[] { "netrepair", "quick", reset.Count > 0 ? string.Join(",", reset) : "-" }, steps);
  }

  public static (bool, string) Undo(Func<string[], (bool, string)> runElevated) {
   var s = ReadSnapshot();
   if (s == null) return (false, "Nothing to undo");
   var done = new List<string>();
   if (s.proxyChanged) { WriteProxy(s.proxyEnable, s.proxyServer, s.autoConfigUrl); done.Add("system proxy restored"); }
   if (s.adapters.Count > 0) {
    string spec = string.Join(";", s.adapters.Select(a => a.index + "=" + (a.dns.Length == 0 ? "dhcp" : string.Join(",", a.dns.Take(2)))));
    var (ok, d) = runElevated(new[] { "netrepair", "setdns", spec });
    if (!ok) return (false, "Proxy restored, adapter DNS not: " + d);
    done.Add("adapter DNS restored (" + string.Join(", ", s.adapters.Select(a => a.name)) + ")");
   }
   DropSnapshot();
   return (true, done.Count > 0 ? "Undone: " + string.Join("; ", done) : "Nothing was changed, nothing to undo");
  }

  // ---------------- elevated side: AiDns.exe --zapret <id> netrepair <verb> … ----------------
  public static (bool, string) Elevated(string verb, string arg) {
   var done = new List<string>();
   switch (verb) {
    case "quick": {
     if (arg != "-" && arg.Length > 0)
      foreach (var s in arg.Split(',')) {
       var (ok, d) = AdapterDns.ElevatedSet(s, "dhcp", "");
       done.Add(ok ? $"adapter #{s}: DNS set to automatic" : $"adapter #{s}: {d}");
      }
     Run("ipconfig", "/flushdns"); done.Add("DNS cache flushed");
     Run("netsh", "interface ip delete arpcache"); Run("netsh", "interface ip delete destinationcache"); done.Add("ARP and route caches cleared");
     Run("ipconfig", "/renew", 30000); done.Add("DHCP lease renewed");
     Run("ipconfig", "/registerdns");
     return (true, string.Join("; ", done));
    }
    case "flush":
     return Run("ipconfig", "/flushdns") == null ? (false, "Could not flush the DNS cache") : (true, "DNS cache flushed");
    case "setdns": {   // idx=dhcp;idx=a,b
     foreach (var part in arg.Split(';', StringSplitOptions.RemoveEmptyEntries)) {
      var kv = part.Split('=');
      if (kv.Length != 2) continue;
      var srv = kv[1].Split(',');
      var (ok, d) = AdapterDns.ElevatedSet(kv[0], srv[0], srv.Length > 1 ? srv[1] : "");
      if (!ok) return (false, d);
      done.Add(d);
     }
     Run("ipconfig", "/flushdns");
     return (true, string.Join("; ", done));
    }
    case "deep": {
     Run("ipconfig", "/flushdns");
     string w = Run("netsh", "winsock reset"), i4 = Run("netsh", "int ipv4 reset"), i6 = Run("netsh", "int ipv6 reset");
     return (true, "Winsock and IP stack reset — restart the PC to finish" + (w == null || i4 == null ? " (some resets reported errors)" : ""));
    }
    default: return (false, "unknown netrepair verb");
   }
  }

  static string Run(string exe, string args, int timeout = 15000) {
   try {
    var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, exe + ".exe"), args) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    using var p = Process.Start(psi);
    string o = p.StandardOutput.ReadToEnd();
    p.WaitForExit(timeout);
    return p.ExitCode == 0 ? o : null;
   } catch { return null; }
  }
 }
}
