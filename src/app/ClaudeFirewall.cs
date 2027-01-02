using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AntigravityGeminiDns {
 // What Windows Firewall really holds for Claude, read straight from its registry store: no script, no admin rights, milliseconds.
 internal static class ClaudeFirewall {
  internal const string Store = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules";
  // Null when the store cannot be read (then nothing is concluded).
  public static (int Lock, int Shield, ShieldMode Mode)? Read() {
   try {
    using var k = Registry.LocalMachine.OpenSubKey(Store, false);
    if (k == null) return null;
    var rules = k.GetValueNames().Select(n => FirewallNative.Parse(n, k.GetValue(n) as string ?? "")).Where(r => r != null).Select(r => (r.Name, r.Text)).ToArray();
    var c = Count(rules); var way = AnthropicRoute.WayOut();
    return (c.Lock, c.Shield, ModeOf(rules, way.Id, way.Tunnel, AnthropicRoute.OtherWaysOut()));
   } catch { return null; }
  }
  // Second, independent way to block, used when the engine's own step fails: plain firewall commands, no engine script.
  internal static string EmergencyScript(System.Collections.Generic.IEnumerable<string> programs) {
   var sb = new System.Text.StringBuilder("$ErrorActionPreference='Continue';");
   void Rule(string name, string display, string rest) => sb.Append($"if(!(Get-NetFirewallRule -Name '{name}' -ErrorAction SilentlyContinue)){{New-NetFirewallRule -Name '{name}' -DisplayName '{display}' -Group 'Claude DNS' -Direction Outbound -Action Block -Enabled True -Profile Any {rest}|Out-Null}}else{{Enable-NetFirewallRule -Name '{name}'}};");
   foreach (var p in programs) {
    string tag = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(p.ToLowerInvariant())))[..12];
    Rule("CLAUDEDNS-KillSwitch-" + tag, "Claude DNS Kill-Switch (" + Path.GetFileName(p).Replace("'", "''") + ")", "-Program '" + p.Replace("'", "''") + "' -Protocol Any");
   }
   Rule("CLAUDEDNS-LeakShield-DirectIPv4", "Claude DNS Leak-Shield (Direct Anthropic IPv4 Block)", "-Protocol Any -RemoteAddress '160.79.104.0/23','35.190.46.17','34.54.194.141'");
   Rule("CLAUDEDNS-LeakShield-DirectIPv6", "Claude DNS Leak-Shield (Direct Anthropic IPv6 Block)", "-Protocol Any -RemoteAddress '2607:6bc0::/48','2600:1901:0:b25e::'");
   return sb.ToString();
  }
  // Needs admin rights. True when Windows Firewall really holds a block on Claude afterwards.
  public static bool EmergencyLock() {
   if (!Program.IsAdmin()) return false;
   try {
    string cmd = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(EmergencyScript(ClaudeGuard.DiscoverClaudeExecutables())));
    using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"), "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + cmd) { UseShellExecute = false, CreateNoWindow = true });
    p.WaitForExit(60000);
   } catch { }
   return Read()?.Lock > 0;
  }
  // Pure. What the rules for direct traffic amount to on this PC right now. Only a complete pair (IPv4 and IPv6) counts.
  internal static ShieldMode ModeOf(System.Collections.Generic.IEnumerable<(string Name, string Rule)> rules, string way, bool tunnel, System.Collections.Generic.IEnumerable<string> otherWays) {
   var on = rules.Where(r => r.Rule.Contains("|Active=TRUE|", StringComparison.OrdinalIgnoreCase)).ToList();
   string Rule(string part) => on.FirstOrDefault(r => r.Name.StartsWith("CLAUDEDNS-LeakShield-" + part, StringComparison.OrdinalIgnoreCase)).Rule;
   if (Rule("DirectIPv4")?.Contains("160.79.104.0") == true && Rule("DirectIPv6")?.Contains("2607:6bc0:", StringComparison.OrdinalIgnoreCase) == true) return ShieldMode.Full;
   string v4 = Rule("Vpn4-"), v6 = Rule("Vpn6-");
   if (v4 == null || v6 == null) return ShieldMode.Off;
   bool Closed(string id) => id.Length > 0 && v4.Contains(id, StringComparison.OrdinalIgnoreCase) && v6.Contains(id, StringComparison.OrdinalIgnoreCase);
   if (tunnel && Closed(way)) return ShieldMode.Full;        // the VPN in use now is on the closed list (another VPN before)
   if (otherWays.Any(o => !Closed(o)) || (!tunnel && !Closed(way))) return ShieldMode.Off;   // an adapter added since is open
   return ShieldMode.Vpn;
  }
  internal static (int Lock, int Shield) Count(System.Collections.Generic.IEnumerable<(string Name, string Rule)> rules) {
   var on = rules.Where(r => r.Rule.Contains("|Active=TRUE|", StringComparison.OrdinalIgnoreCase)).Select(r => r.Name).ToList();
   return (on.Count(n => n.StartsWith("CLAUDEDNS-KillSwitch-", StringComparison.OrdinalIgnoreCase)), on.Count(n => n.StartsWith("CLAUDEDNS-LeakShield-", StringComparison.OrdinalIgnoreCase)));
  }
 }

 internal static class DnsCache {
  // Clearing the whole cache needs admin rights (without them Windows reports success and clears nothing: checked with
  // cache-only lookups), so the button uses "netrepair flush". A single name can be cleared by anyone.
  [DllImport("dnsapi.dll", CharSet = CharSet.Unicode)] static extern bool DnsFlushResolverCacheEntry_W(string name);
  static readonly string[] ClaudeHosts = { "claude.ai", "www.claude.ai", "claude.com", "api.anthropic.com", "console.anthropic.com", "platform.claude.com", "statsig.anthropic.com", "a-api.anthropic.com", "mcp-proxy.anthropic.com", "downloads.claude.ai" };
  public static void ForgetClaude() { try { foreach (var h in ClaudeHosts) DnsFlushResolverCacheEntry_W(h); } catch { } }
 }

 // "Show the window" for a copy running with admin rights: a normal start may not signal its event, but it can leave this note.
 internal static class ShowRequest {
  static string Note => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppIdentity.StorageName, "show-window.request");
  public static void Leave() { try { Directory.CreateDirectory(Path.GetDirectoryName(Note)); File.WriteAllText(Note, ""); } catch { } }
  public static bool Take() {
   try {
    if (!File.Exists(Note)) return false;
    bool fresh = DateTime.UtcNow - File.GetLastWriteTimeUtc(Note) < TimeSpan.FromMinutes(1);
    File.Delete(Note);
    return fresh;
   } catch { return false; }
  }
 }

 // The "Reopen as admin" button: one Windows prompt, then this window hands over to a copy with admin rights.
 internal static class AdminReopen {
  internal const string Flag = "--reopen-after";
  // False when the prompt was declined: the current window simply stays.
  public static bool Start() {
   try { return Process.Start(new ProcessStartInfo(Environment.ProcessPath) { UseShellExecute = true, Verb = "runas", Arguments = Flag + " " + Environment.ProcessId }) != null; }
   catch (System.ComponentModel.Win32Exception) { return false; }
  }
  internal static void WaitFor(string pid) {
   try {
    using var p = Process.GetProcessById(int.Parse(pid));
    if (AppInfo.IsOwnExeName(p.ProcessName) && !p.WaitForExit(15000)) { p.Kill(); p.WaitForExit(3000); }
   } catch { }
  }
 }

 // Admin rights were set up ("Start with admin rights"), but this copy was opened normally: let the copy that has them run instead,
 // so no later action asks for them again.
 internal static class AdminHandoff {
  // Pure: the protected copy takes over when it is the same or a newer version; an older one is updated first (by the window).
  internal static bool Takes(ElevatedStartupState state, string installedVersion, string ownVersion) =>
   state == ElevatedStartupState.On || (state == ElevatedStartupState.Stale && Version.TryParse(installedVersion, out var i) && Version.TryParse(ownVersion, out var o) && i > o);
  internal static string InstalledVersion() {
   try { var v = FileVersionInfo.GetVersionInfo(ElevatedStartup.InstalledExe); return $"{v.FileMajorPart}.{v.FileMinorPart}.{v.FileBuildPart}"; } catch { return ""; }
  }
  // True when the copy with admin rights is running and this process should end.
  public static bool Try(bool minimized) {
   try {
    if (Program.IsAdmin() || !File.Exists(ElevatedStartup.InstalledExe)) return false;
    if (!Takes(ElevatedStartup.Query(Environment.ProcessPath).State, InstalledVersion(), AppInfo.Version)) return false;
    var before = Own();
    if (!minimized) ShowRequest.Leave();
    if (!ElevatedStartup.RunNow()) return false;
    for (int i = 0; i < 40; i++) {   // up to 10 s: only a copy that really runs may replace this one
     System.Threading.Thread.Sleep(250);
     var fresh = Own().Except(before).ToArray();
     if (fresh.Length == 0) continue;
     System.Threading.Thread.Sleep(1500);
     if (Own().Intersect(fresh).Any()) return true;
    }
    return before.Length > 0;   // it was already running (the task starts one copy only) and shows its window
   } catch { return false; }
  }
  static int[] Own() => Process.GetProcesses().Where(p => { using (p) try { return p.Id != Environment.ProcessId && AppInfo.IsOwnExeName(p.ProcessName); } catch { return false; } }).Select(p => p.Id).ToArray();
 }
}
