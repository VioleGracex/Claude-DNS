// The Hosts page (the whole hosts file) and the "best addresses" part of Check site.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 internal sealed partial class WebUiForm {
  string ipsHost = "", ipsNote = ""; bool ipsBusy; List<GamePins.Candidate> ipsFound; int ipsRun;
  bool hostsBusy, hostsCheckBusy; readonly HostsStatus hostsStatus = new(HostsStatus.DefaultFile); readonly HashSet<string> hostsRunning = new(StringComparer.OrdinalIgnoreCase);

  void PostJson(object o) {
   if (web.CoreWebView2 == null || IsDisposed) return;
   string json = JsonSerializer.Serialize(o);
   try { BeginInvoke((Action)(() => { try { web.CoreWebView2?.PostWebMessageAsJson(json); } catch { } })); } catch { }
  }
  static object Toast(string msg, string tone) => msg == null ? null : new { msg, tone };

  // ---------- Check site: which addresses can serve it ----------
  void PushSiteIps() {
   GamePins.Current().TryGetValue(ipsHost, out string pin);
   PostJson(new { type = "siteips", host = ipsHost, busy = ipsBusy, applying = gamesOp == "apply", note = ipsNote, pin = pin ?? "", best = GamePins.Pick(ipsFound ?? new(), "fast"),
    rows = (ipsFound ?? new()).Select(c => new { ip = c.Ip, ok = c.Ok, tunnel = c.Tunnel, ms = c.Ms, kbs = c.KBs, note = c.Note, from = string.Join(", ", c.From) }).ToArray() });
  }
  async Task FindSiteIpsAsync(string host) {
   int run = ++ipsRun; ipsHost = host; ipsFound = null; ipsNote = GamePins.Refuse(host, "8.8.8.8") ?? ""; ipsBusy = ipsNote == "";
   PushSiteIps(); if (!ipsBusy) return;
   List<GamePins.Candidate> l = null;
   try { using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40)); l = await Task.Run(() => GamePins.TestAsync(host, cts.Token)); }
   catch (Exception ex) { PushLog("WARN", "Best addresses: " + ex.Message); }
   if (run != ipsRun) return;
   ipsBusy = false; ipsFound = l ?? new(); PushSiteIps();
  }
  // A site and its www name usually live together: the second name follows when the same server proves it serves that too.
  static string Twin(string host) => host.StartsWith("www.", StringComparison.Ordinal) ? host.Substring(4) : host.Count(c => c == '.') == 1 ? "www." + host : "";
  async Task PinSiteAsync(string host, string ip) {
   var want = GamePins.Current(); var touched = new List<string> { host }; string twin = Twin(host);
   if (ip == "") { if (twin != "" && want.TryGetValue(twin, out var t) && want.TryGetValue(host, out var h) && t == h) { want.Remove(twin); touched.Add(twin); } want.Remove(host); }
   else {
    string bad = GamePins.Refuse(host, ip); if (bad != null) { PushGames(false, bad, "warn"); return; }
    want[host] = ip;
    if (twin != "" && GamePins.Refuse(twin, ip) == null && !HostsFile.All(HostsFile.Read().Text).Any(e => e.Host == twin && !want.ContainsKey(twin))) {
     var c = new GamePins.Candidate { Ip = ip }; using var cts = new CancellationTokenSource(9000);
     try { await Task.Run(() => GamePins.ProbeAsync(twin, c, cts.Token)); } catch { }
     if (c.Ok) { want[twin] = ip; touched.Add(twin); }
    }
   }
   await WritePinsAsync(want, touched.ToArray());
  }

  // ---------- Hosts page ----------
  void PushHosts(string toast = null, string tone = "info", bool saved = false) {
   if (toast != null) FileLog.Write("TOAST", tone.ToUpperInvariant(), toast);
   HostsFile.Snapshot s = null; string error = "";
   try { s = HostsFile.Read(); } catch (Exception ex) { error = ex.Message; }
   string[] old = Array.Empty<string>(); try { old = HostsFile.Files(HostsFile.HistoryDir); } catch { }
   PostJson(new { type = "hosts", path = SiteDoctor.HostsPath, exists = s?.Exists ?? true, text = s?.Text ?? "", hash = s?.Hash ?? "", error, busy = hostsBusy, checking = hostsCheckBusy, saved, running = hostsRunning.ToArray(), status = hostsStatus.Items,
    history = old.Select(f => new { id = Path.GetFileName(f), time = File.GetLastWriteTime(f).ToString("dd.MM.yyyy HH:mm"), size = new FileInfo(f).Length }).ToArray(), toast = Toast(toast, tone) });
  }
  async Task SaveHostsAsync(string text, string hash) {
   if (hostsBusy) return;
   string tmp = null, msg; bool ok = false;
   try {
    var now = HostsFile.Read();
    if (now.Hash != hash) { PushHosts("The hosts file was changed by another program meanwhile. Nothing was saved.", "warn"); return; }
    string bad = HostsFile.Refuse(now.Text, text); if (bad != null) { PushHosts(bad, "warn"); return; }
    byte[] next = HostsFile.Encode(text, now);
    if ((now.Exists || text == "") && next.SequenceEqual(now.Bytes)) { PushHosts(saved: true); return; }
    hostsBusy = true; PushHosts();
    tmp = Path.Combine(Path.GetTempPath(), "aidns-hosts-" + Guid.NewGuid().ToString("N") + ".txt"); File.WriteAllBytes(tmp, next);
    (ok, msg) = await Zapret.RunElevatedAsync(new[] { "hostsfile", tmp, HostsFile.HashOf(next), now.Hash, settings.AutoFlushDns ? "flush" : "noflush" });
    if (ok && settings.AutoFlushDns) msg += ". DNS is flushed, new connections use this right away";
   } catch (Exception ex) { msg = ex.Message; } finally { hostsBusy = false; if (tmp != null) try { File.Delete(tmp); } catch { } }
   PushLog(ok ? "OK" : "WARN", "Hosts: " + msg);
   PushHosts(msg, ok ? "good" : "warn", ok); PushGames();
  }
  // Lines that can be checked: switched on, a real server address, and not one the Bridge or Claude's guard looks after
  static List<(string Host, string Ip)> CheckableHosts() {
   try { return HostsFile.All(HostsFile.Read().Text).Where(e => IPAddress.TryParse(e.Ip, out var a) && !IPAddress.IsLoopback(a) && AdapterDns.ValidIp(e.Ip) && GamePins.Refuse(e.Host, e.Ip) == null).Distinct().ToList(); } catch { return new(); }
  }
  void PushHostsStatus() => PostJson(new { type = "hostsstatus", checking = hostsCheckBusy, running = hostsRunning.ToArray(), status = hostsStatus.Items });
  static async Task<bool> OnlineAsync(CancellationToken ct) {
   foreach (var server in new[] { "8.8.8.8", "1.1.1.1", "77.88.8.8" }) try { if ((await AdapterDns.QueryA(server, "example.com", ct))?.Count > 0) return true; } catch { }
   return false;
  }
  // by hand: every line, with a message. By itself (page open): only results older than 5 minutes, quietly.
  async Task CheckHostsAsync(bool byHand) {
   if (hostsCheckBusy) return;
   var lines = CheckableHosts(); long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
   var due = hostsStatus.Due(lines, Now(), byHand, 60);
   if (due.Count == 0) { if (byHand) PushHosts("There are no addresses to check"); return; }
   hostsCheckBusy = true; hostsRunning.UnionWith(due.Select(e => HostsStatus.Key(e.Host, e.Ip))); PushHostsStatus();
   using var gate = new SemaphoreSlim(6); using var cts = CancellationTokenSource.CreateLinkedTokenSource(lifeCts.Token); cts.CancelAfter(90_000);
   int bad = 0, done = 0; Task<bool> online = null;
   try {
    await Task.WhenAll(due.Select(async e => {
     string key = HostsStatus.Key(e.Host, e.Ip);
     await gate.WaitAsync();
     try {
      GamePins.Candidate c = null;
      for (int i = 0; i < 2 && !cts.IsCancellationRequested; i++) {   // one lost packet is no dead server
       c = new GamePins.Candidate { Ip = e.Ip }; var x = c;
       try { await Task.Run(() => GamePins.ProbeAsync(e.Host, x, cts.Token)); } catch { }
       if (c.Ok || c.Ms >= 0) break;
      }
      if (c == null || cts.IsCancellationRequested) return;   // cut off: the earlier result stays
      if (!c.Ok && c.Ms < 0 && !await (online ??= OnlineAsync(cts.Token))) return;   // no internet says nothing about this server
      if (!c.Ok) bad++;
      done++; hostsStatus.Items[key] = new HostsStatus.Item { ok = c.Ok, ms = c.Ms, note = c.Ok ? "" : c.Note == "" ? "No answer" : c.Note, at = Now() };
     } finally { gate.Release(); hostsRunning.Remove(key); if (!exiting) PushHostsStatus(); }
    }));
   } finally { hostsCheckBusy = false; hostsRunning.Clear(); hostsStatus.Save(lines, Now()); }
   if (exiting) return;
   PushHostsStatus();
   if (byHand) { if (done == 0) PushHosts("No internet, so the addresses were not checked", "warn"); else PushHosts(bad == 0 ? $"{done} addresses checked, all work" : $"{bad} of {done} addresses do not work", bad == 0 ? "good" : "warn"); }
  }

  async Task HandleHostsAsync(string cmd, JsonElement root) {
   string S(string k) => root.TryGetProperty(k, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : "";
   switch (cmd) {
    case "hostsfile:open": PushHosts(); break;
    case "hostsfile:save": await SaveHostsAsync(S("text"), S("hash")); break;
    case "hostsfile:check": await CheckHostsAsync(true); break;
    case "hostsfile:refresh": if (Visible && WindowState != System.Windows.Forms.FormWindowState.Minimized) await CheckHostsAsync(false); break;
    case "hostsfile:version": {
     string f = HostsFile.Files(HostsFile.HistoryDir).FirstOrDefault(x => Path.GetFileName(x) == S("id"));
     if (f != null) PostJson(new { type = "hostsversion", text = HostsFile.Read(f).Text }); break;
    }
    case "hostsfile:best": {
     string h = DirectApps.CleanDomain(S("host")) ?? S("host"), ip = "", bad = GamePins.Refuse(h, "8.8.8.8");
     if (bad == null) { try { using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40)); ip = GamePins.Pick(await Task.Run(() => GamePins.TestAsync(h, cts.Token)), "fast"); } catch { } if (ip == "") bad = "No server passed the check"; }
     PostJson(new { type = "hostsbest", host = h, ip, toast = Toast(bad, "warn") }); break;
    }
    case "hostsfile:pin": await PinSiteAsync(S("host"), S("ip")); break;
    case "hostsfile:ips": if (S("host") != "") await FindSiteIpsAsync(S("host")); break;
   }
  }
 }
}
