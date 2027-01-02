using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 // Keeps the window responsive: how often the page is sent a new state, what is read in the background, and what the bridge button shows.
 internal sealed partial class WebUiForm {
  // ---------- page updates ----------
  // One update rebuilds the whole page, so a burst becomes one, and a window nobody sees gets none until it is shown again.
  const int PushEveryMs = 150;
  long lastPushTicks = -PushEveryMs; bool pushQueued, pushMissed;
  bool Seen => Visible && WindowState != FormWindowState.Minimized;

  void PushState(string toastMsg = null, string toastTone = "info") {
   if (!string.IsNullOrEmpty(toastMsg)) FileLog.Write("TOAST", toastTone.ToUpperInvariant(), toastMsg);
   if (IsDisposed || web.CoreWebView2 == null) return;
   if (string.IsNullOrEmpty(toastMsg)) {
    if (!Seen) { pushMissed = true; return; }
    long wait = PushWait(Environment.TickCount64, lastPushTicks);
    if (wait > 0) { if (!pushQueued) { pushQueued = true; _ = PushLaterAsync((int)wait); } return; }
   }
   var took = Stopwatch.StartNew();
   pushMissed = false;
   PushNow(toastMsg, toastTone);
   lastPushTicks = Environment.TickCount64;
   if (took.ElapsedMilliseconds > 400) FileLog.Write("PERF", "WARN", $"window update took {took.ElapsedMilliseconds} ms");
  }
  internal static long PushWait(long now, long last) => Math.Max(0, PushEveryMs - (now - last));
  async Task PushLaterAsync(int ms) {
   try { await Task.Delay(ms, lifeCts.Token); } catch { return; }
   pushQueued = false;
   PushState();
  }

  protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); SeenChanged(); }
  protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); SeenChanged(); }
  bool wasSeen;
  void SeenChanged() {
   if (lifeCts == null || web == null || Seen == wasSeen) return;
   wasSeen = Seen;
   try { if (web.CoreWebView2 != null) web.CoreWebView2.MemoryUsageTargetLevel = Seen ? Microsoft.Web.WebView2.Core.CoreWebView2MemoryUsageTargetLevel.Normal : Microsoft.Web.WebView2.Core.CoreWebView2MemoryUsageTargetLevel.Low; } catch { }
   if (!Seen) return;
   if (pushMissed) PushState();
   _ = LiveTickAsync();
   if (statusLoopStarted && !busy && (DateTime.Now - statusAt).TotalSeconds > 90) _ = RefreshStatusAsync();
  }

  // ---------- Telegram proxy: its log can bring many lines a second; only its own part of the page follows them ----------
  int tgQueued;
  void OnTgChanged() {
   if (Interlocked.Exchange(ref tgQueued, 1) == 1) return;
   _ = Task.Delay(1000).ContinueWith(_ => {
    Interlocked.Exchange(ref tgQueued, 0);
    try { if (!IsDisposed && IsHandleCreated) BeginInvoke((Action)PushTg); } catch { }
   });
  }
  void PushTg() {
   if (IsDisposed || tg == null || web.CoreWebView2 == null) return;
   if (!Seen) { pushMissed = true; return; }
   try { web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "tg", tg = BuildTgState() })); } catch { }
  }

  // ---------- answers Windows may take long for: shown from memory, renewed in the background ----------
  readonly Dictionary<string, (string[] Value, long At, bool Busy)> slowReads = new();
  string[] Slow(string key, int seconds, Func<string[]> read) {
   if (slowReads.TryGetValue(key, out var e)) {
    if (!e.Busy && Environment.TickCount64 - e.At > seconds * 1000L) { slowReads[key] = (e.Value, e.At, true); _ = RenewAsync(key, e.Value, read); }
    return e.Value;
   }
   slowReads[key] = (Array.Empty<string>(), 0, true);
   _ = RenewAsync(key, null, read);
   return slowReads[key].Value;
  }
  async Task RenewAsync(string key, string[] old, Func<string[]> read) {
   string[] v = old ?? Array.Empty<string>();
   try { v = await Task.Run(read) ?? Array.Empty<string>(); } catch { }
   slowReads[key] = (v, Environment.TickCount64, false);
   if (old == null || !old.SequenceEqual(v)) PushState();
  }
  // first the name of the connection, then its DNS servers
  string[] DirectServers(out string source) {
   if (!string.IsNullOrWhiteSpace(settings.DirectDns) && settings.DirectDns != "auto") return DirectApps.ResolveServers(settings.DirectDns, out source);
   var v = Slow("providerDns", 30, () => { var s = DirectApps.ResolveServers("auto", out string from); return s.Prepend(from ?? "").ToArray(); });
   source = v.FirstOrDefault() ?? "";
   return v.Skip(1).ToArray();
  }

  // ---------- a window that stood still is written down, so the log shows when and how long ----------
  long lastBeat;
  void Beat() {
   long now = Environment.TickCount64, gap = now - lastBeat;
   if (lastBeat != 0 && gap > 8000) FileLog.Write("PERF", "WARN", $"the window did not react for {(gap - 1500) / 1000} s (or the PC slept)");
   lastBeat = now;
  }

  // ---------- bridge on / off ----------
  string bridgeStep = ""; DateTime bridgeStepUtc;   // "on" / "off" / "switch" while it runs: the button names the step and counts the seconds
  void BridgeStep(string step) { bridgeStep = step; bridgeStepUtc = DateTime.UtcNow; }

  // What the engine itself read back at the end of its step. False: it said nothing usable, ask it again.
  internal static bool BridgeReadback(bool connect, string output, out string status) {
   status = null;
   try {
    using var doc = JsonDocument.Parse(output);
    var r = doc.RootElement;
    if (!connect && (!r.TryGetProperty("Status", out r) || r.ValueKind != JsonValueKind.Object)) return false;
    if (!r.TryGetProperty("State", out var st) || st.ValueKind != JsonValueKind.String || !r.TryGetProperty("Active", out var a) || a.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return false;
    status = r.GetRawText();
    return true;
   } catch { return false; }
  }
  // Out of time says nothing about the result: the step may well have finished.
  internal static bool RanOutOfTime(int code, string error) => code == 1460 || (error ?? "").Contains("TIMEOUT", StringComparison.Ordinal) && !(error ?? "").Contains("DNS_TIMEOUT", StringComparison.Ordinal) || (error ?? "").Contains("UNCONFIRMED", StringComparison.Ordinal);

  async Task ReadBridgeAsync() {
   try { var st = await Task.Run(() => Program.Engine("status", cancellationToken: lifeCts.Token)); if (st.Code == 0) ParseBridgeStatus(st.Output); } catch { }
  }

  async Task ApplyBridgeAsync(bool connect) {
   if (busy) return;
   busy = true;
   BridgeStep(!connect ? "off" : bridgeActive ? "switch" : "on");
   PushState(connect ? "Applying DNS bridge rules..." : "Disconnecting DNS bridge...");
   try {
    SyncProgramFlagsFromSettings();
    var prof = ProfileCatalog.BuiltIn.Find(settings.Profile) ?? ProfileCatalog.BuiltIn.Profiles[0];
    string svcSpec = connect ? ServiceDns.BuildSpec(ServiceDns.Parse(settings.ServiceDns), Program.Targets) : "";
    ServiceDns.Spec = svcSpec;
    var took = Stopwatch.StartNew();
    // Off the window's thread: finding Claude's programs, the admin check and starting the step all read the disk first.
    var res = await Task.Run(() => connect
     ? Program.Elevate("enable", trust: true, servers: prof.Servers, template: prof.Template, profileName: prof.Id, cancellationToken: lifeCts.Token)
     : Program.Elevate("restore", cancellationToken: lifeCts.Token));
    FileLog.Write("ENGINE", res.Code == 0 ? "OK" : "ERROR", $"{(connect ? "enable" : "restore")} profile={prof.Id} exit={res.Code} in {took.Elapsed.TotalSeconds:0.0}s\n{res.Output}");
    string err = res.Code == 0 ? "" : ExtractEngineError(res.Output, res.Code);
    bool done = res.Code == 0;
    if (done) {
     bridgeActive = connect;
     appliedProfile = connect ? prof.Id : "";
     if (BridgeReadback(connect, res.Output, out string status)) ParseBridgeStatus(status); else await ReadBridgeAsync();
    } else {
     await ReadBridgeAsync();
     if (RanOutOfTime(res.Code, err)) done = connect ? bridgeActive && string.Equals(appliedProfile, prof.Id, StringComparison.OrdinalIgnoreCase) : statusKnown && !bridgeActive;
    }
    if (done) {
     pendingApply = false;
     settings.ServiceDnsApplied = svcSpec; settings.Save();
     PushLog("OK", (connect ? $"Bridge connected via {prof.Id}" : "Bridge disconnected cleanly") + $" ({took.Elapsed.TotalSeconds:0.0} s)");
     PushState(connect ? $"Connected via {prof.Id}" : "Bridge disconnected", "good");
     _ = Task.Delay(1500).ContinueWith(_ => { try { BeginInvoke((Action)(() => { _ = RefreshStatusAsync(); })); } catch { } });
    } else {
     ServiceDns.Spec = settings.ServiceDnsApplied ?? "";
     PushLog("WARN", err);
     string friendly = FriendlyBridgeError(err);
     if (connect) {
      // The engine puts the previous profile back when the new one fails its check: show that profile as selected again, so the page never looks like it switched by itself.
      if (bridgeActive && !string.IsNullOrEmpty(appliedProfile) && !string.Equals(appliedProfile, prof.Id, StringComparison.OrdinalIgnoreCase)) {
       settings.Profile = appliedProfile; settings.Save(); pendingApply = false;
       friendly = $"{prof.Id} did not pass the check ({friendly}). {appliedProfile} stays on the Bridge.";
      } else friendly = $"{prof.Id}: {friendly}";
     }
     PushState(friendly, "warn");
    }
   } catch (OperationCanceledException) {   // AI DNS is closing
   } catch (Exception ex) {
    PushLog("WARN", ex.Message);
    PushState(ex.Message, "warn");
   } finally {
    busy = false; bridgeStep = "";
    PushState();
    _ = LiveTickAsync();
   }
  }
 }
}
