using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace AntigravityGeminiDns {
 // The guard's firewall steps through Windows' own firewall interface, inside this process. The engine script does the same through
 // PowerShell's firewall commands, which take 40-75 seconds on a busy PC with many rules: the step then ran out of time, again and again.
 // Whatever cannot be done here (or is not confirmed by the firewall's own store) returns null, and the engine script does it.
 internal static class FirewallNative {
  internal sealed record Rule(string Id, string Name, string Display, string App, bool Active, string Text);
  internal sealed record Spec(string Display, string App, int Protocol, string Ports, string Addresses);
  internal interface IStore { List<Rule> Rules(); void Add(Spec s); void Remove(string display); }

  internal const string V4 = "160.79.104.0/23,35.190.46.17,34.54.194.141", V6 = "2607:6bc0::/48,2600:1901:0:b25e::";
  const string Lock = "CLAUDEDNS-KillSwitch-", Shield = "CLAUDEDNS-LeakShield-", DV4 = Shield + "DirectIPv4", DV6 = Shield + "DirectIPv6", Quic = Shield + "QUIC-";
  const string LockText = "Claude DNS Kill-Switch (", QuicText = "Claude DNS Leak-Shield QUIC UDP/443 (";
  const string V4Text = "Claude DNS Leak-Shield (Direct Anthropic IPv4 Block)", V6Text = "Claude DNS Leak-Shield (Direct Anthropic IPv6 Block)";

  static string Field(string text, string key) { int i = text.IndexOf("|" + key + "=", StringComparison.OrdinalIgnoreCase); if (i < 0) return ""; i += key.Length + 2; int e = text.IndexOf('|', i); return e < 0 ? text[i..] : text[i..e]; }
  internal static string Tag(string exe) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(exe.ToLowerInvariant())))[..12];
  // Windows gives a rule made through this interface an id of its own; the engine's rules carry a name. Both get the same name here
  // (Engine.ps1 Get-OwnFirewallRules does the same). Null: not one of ours.
  internal static string NameOf(string id, string text) {
   if (id.StartsWith("CLAUDEDNS-", StringComparison.OrdinalIgnoreCase)) return id;
   if (Field(text, "EmbedCtxt") != "Claude DNS" || Field(text, "Action") != "Block" || Field(text, "Dir") != "Out") return null;
   string d = Field(text, "Name");
   return d.StartsWith(LockText, StringComparison.Ordinal) ? Lock + Tag(Field(text, "App")) : d.StartsWith(QuicText, StringComparison.Ordinal) ? Quic + Tag(Field(text, "App")) : d == V4Text ? DV4 : d == V6Text ? DV6 : null;
  }
  internal static Rule Parse(string id, string text) { string n = NameOf(id, text); return n == null ? null : new Rule(id, n, Field(text, "Name"), Field(text, "App"), text.Contains("|Active=TRUE|", StringComparison.OrdinalIgnoreCase), text); }

  static bool Is(Rule r, string prefix) => r.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
  static bool Covers(IEnumerable<Rule> rules, string prefix, string exe) => rules.Any(r => r.Active && Is(r, prefix) && string.Equals(r.App, exe, StringComparison.OrdinalIgnoreCase));
  static bool Direct(IEnumerable<Rule> rules, string name, params string[] parts) => rules.Any(r => r.Active && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase) && parts.All(p => r.Text.Contains(p, StringComparison.OrdinalIgnoreCase)));
  static bool Full(IEnumerable<Rule> rules) => Direct(rules, DV4, "160.79.104.0", "35.190.46.17", "34.54.194.141") && Direct(rules, DV6, "2607:6bc0:", "2600:1901:0:b25e:");

  // Pure apart from the store. True only when the store itself shows the wanted end state.
  internal static bool Apply(string action, IStore store, Func<string[]> programs, CancellationToken stop, int settleMs = 3000) {
   bool Settled(Func<List<Rule>, bool> done) {
    for (var t = Stopwatch.StartNew(); ; Thread.Sleep(50)) { if (done(store.Rules())) return true; if (t.ElapsedMilliseconds >= settleMs) return false; }
   }
   void Add(Spec s) { stop.ThrowIfCancellationRequested(); try { store.Add(s); } catch (Exception ex) when (ex is not OperationCanceledException) { } }   // one refused program must not leave the others open
   bool Clear(params string[] prefixes) {
    bool Ours(Rule r) => prefixes.Any(p => Is(r, p));
    for (int round = 0; round < 3; round++) {
     var left = store.Rules().Where(Ours).ToList();
     if (left.Count == 0) return true;
     foreach (var r in left) { stop.ThrowIfCancellationRequested(); try { store.Remove(r.Display); } catch (Exception ex) when (ex is not OperationCanceledException) { } }
     if (Settled(all => !all.Any(Ours))) return true;
    }
    return false;
   }
   bool Block(string[] exes) {
    var have = store.Rules();
    foreach (var exe in exes) if (!Covers(have, Lock, exe)) Add(new Spec(LockText + Path.GetFileName(exe) + ")", exe, 256, null, null));
    return Settled(all => all.Any(r => r.Active && Is(r, Lock)) && exes.All(e => Covers(all, Lock, e)));
   }
   bool Close(string[] exes) {
    var have = store.Rules();
    if (!Full(have)) {
     if (!Direct(have, DV4, "160.79.104.0", "35.190.46.17", "34.54.194.141")) { if (have.Any(r => Is(r, DV4))) try { store.Remove(V4Text); } catch { } Add(new Spec(V4Text, null, 256, null, V4)); }
     if (!Direct(have, DV6, "2607:6bc0:", "2600:1901:0:b25e:")) { if (have.Any(r => Is(r, DV6))) try { store.Remove(V6Text); } catch { } Add(new Spec(V6Text, null, 256, null, V6)); }
    }
    foreach (var exe in exes) if (!Covers(have, Quic, exe)) Add(new Spec(QuicText + Path.GetFileName(exe) + ")", exe, 17, "443", null));
    if (!Settled(Full)) return false;
    return Clear(Shield + "Vpn");   // closed on every adapter now: the narrower VPN rules are no longer needed
   }
   switch (action) {
    case "killswitch-lock": { var exes = programs(); if (exes.Length == 0) return false; bool locked = Block(exes); return Close(exes) && locked; }
    case "killswitch-refresh": return !store.Rules().Any(r => r.Active && Is(r, Lock)) || Block(programs());
    case "killswitch-unlock": return Clear(Lock);
    case "killswitch-shield": return Close(programs());
    case "killswitch-unshield": return Clear(Shield);
    case "killswitch-off": return Clear(Lock, Shield);
    default: return false;   // -vpnshield and -on need more than the firewall: the engine
   }
  }

  internal static bool Knows(string action) => action is "killswitch-lock" or "killswitch-refresh" or "killswitch-unlock" or "killswitch-shield" or "killswitch-unshield" or "killswitch-off";
  static readonly SemaphoreSlim one = new(1, 1);
  // Null: not done here, let the engine do it. Needs admin rights.
  public static async Task<(int Code, string Output)?> TryAsync(string action, CancellationToken ct) {
   if (!Knows(action) || !Program.IsAdmin()) return null;
   using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(25000);
   var t = Stopwatch.StartNew(); string why = "not confirmed";
   try {
    await one.WaitAsync(limit.Token);
    var work = Task.Run(() => {
     try {
      var before = action == "killswitch-refresh" ? LockCount() : -1;
      if (!Apply(action, new Com(), Programs, limit.Token)) return false;
      if (action == "killswitch-lock" || (before >= 0 && LockCount() > before)) ResetConnections();
      return true;
     } finally { one.Release(); }
    });
    if (await work.WaitAsync(limit.Token)) {
     var fw = ClaudeFirewall.Read();
     return (0, JsonSerializer.Serialize(new { State = "Firewall updated", Code = "FIREWALL_OK", Step = action, KillSwitchActive = fw?.Lock > 0, LeakShieldActive = fw?.Shield > 0, Ms = t.ElapsedMilliseconds }, Program.JsonOptions));
    }
   } catch (OperationCanceledException) { ct.ThrowIfCancellationRequested(); why = "took too long"; }
   catch (Exception ex) { why = ex.Message; }
   FileLog.Write("GUARD", "WARN", $"{action}: Windows' firewall interface did not finish ({why}, {t.ElapsedMilliseconds} ms); using the engine script");
   return null;
  }
  static int LockCount() => ClaudeFirewall.Read()?.Lock ?? 0;

  internal sealed class Com : IStore {
   public List<Rule> Rules() {
    using var k = Registry.LocalMachine.OpenSubKey(ClaudeFirewall.Store, false) ?? throw new IOException("firewall store not readable");
    return k.GetValueNames().Select(n => Parse(n, k.GetValue(n) as string ?? "")).Where(r => r != null).ToList();
   }
   static void With(Action<dynamic> use) {
    dynamic policy = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2", true)), rules = null;
    try { rules = policy.Rules; use(rules); }
    finally { if (rules != null) Marshal.FinalReleaseComObject(rules); Marshal.FinalReleaseComObject(policy); }
   }
   public void Add(Spec s) => With(rules => {
    dynamic r = Build(s);
    try { rules.Add(r); } finally { Marshal.FinalReleaseComObject(r); }
   });
   // Only an object in memory; nothing changes until it is added.
   internal static object Build(Spec s) {
    dynamic r = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FWRule", true));
     r.Name = s.Display; r.Grouping = "Claude DNS"; r.Direction = 2; r.Action = 0; r.Profiles = 0x7FFFFFFF; r.Protocol = s.Protocol;
     if (s.App != null) r.ApplicationName = s.App;
     if (s.Ports != null) r.RemotePorts = s.Ports;
     if (s.Addresses != null) r.RemoteAddresses = s.Addresses;
     r.Enabled = true;
    return r;
   }
   public void Remove(string display) => With(rules => rules.Remove(display));
  }

  // Every installed Claude program of every user of this PC, running or not (the same places the engine looks in).
  static string[] Programs() {
   var found = new HashSet<string>(ClaudeGuard.DiscoverClaudeExecutables(), StringComparer.OrdinalIgnoreCase);
   try {
    var deep = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 6 };
    foreach (var home in Directory.EnumerateDirectories(Path.Combine(Path.GetPathRoot(Environment.SystemDirectory), "Users"))) {
     string la = Path.Combine(home, @"AppData\Local");
     foreach (var f in new[] { Path.Combine(la, @"Programs\claude-desktop\Claude.exe"), Path.Combine(la, @"Programs\Claude\Claude.exe"), Path.Combine(home, @".local\bin\claude.exe"), Path.Combine(home, @"AppData\Roaming\npm\claude.exe") }) if (File.Exists(f)) found.Add(Path.GetFullPath(f));
     foreach (var root in new[] { Path.Combine(la, "AnthropicClaude"), Path.Combine(la, "Claude-Data") }) try { if (Directory.Exists(root)) foreach (var f in Directory.EnumerateFiles(root, "claude.exe", deep).Take(200)) found.Add(f); } catch { }
    }
   } catch { }
   return found.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
  }

  // Claude keeps running; only its already open IPv4 connections are cut (new ones are stopped by the rules).
  [StructLayout(LayoutKind.Sequential)] struct TcpRow { public uint State, LocalAddr, LocalPort, RemoteAddr, RemotePort; }
  [DllImport("iphlpapi.dll")] static extern int SetTcpEntry(ref TcpRow row);
  [DllImport("iphlpapi.dll")] static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int af, int cls, uint reserved);
  static void ResetConnections() {
   try {
    var ids = new HashSet<uint>();
    foreach (var p in Process.GetProcesses()) using (p) try { if (p.ProcessName.Contains("claude", StringComparison.OrdinalIgnoreCase) && ClaudeGuard.IsClaudeProcess(p.ProcessName, ClaudeGuard.TryGetProcessPath(p))) ids.Add((uint)p.Id); } catch { }
    if (ids.Count == 0) return;
    int size = 0; GetExtendedTcpTable(IntPtr.Zero, ref size, false, 2, 5, 0); size += 4096;
    IntPtr mem = Marshal.AllocHGlobal(size);
    try {
     if (GetExtendedTcpTable(mem, ref size, false, 2, 5, 0) != 0) return;
     for (int i = 0, n = Marshal.ReadInt32(mem); i < n; i++) {
      IntPtr at = mem + 4 + i * 24;
      var row = Marshal.PtrToStructure<TcpRow>(at);
      if (row.State != 5 || !ids.Contains((uint)Marshal.ReadInt32(at + 20)) || (row.RemoteAddr & 0xFF) == 127) continue;
      row.State = 12; SetTcpEntry(ref row);
     }
    } finally { Marshal.FreeHGlobal(mem); }
   } catch { }
  }
 }
}
