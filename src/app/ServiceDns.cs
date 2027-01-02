using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;

namespace AntigravityGeminiDns {
 // Per-service DNS (2.1.3). The Bridge's rules are per domain for the whole PC, so the choice is per service (every domain of Claude, of
 // Antigravity/Gemini, ...), not per program. A service can:
 //   bridge  - use the Bridge profile (default); optional fallback IPv4s are added after the profile's servers, so Windows asks them when the profile does not answer
 //   custom  - use its own primary + alternate DNS instead of the profile
 //   system  - use the provider/router DNS (what the adapter got from DHCP), i.e. as if the Bridge did not cover it
 // The engine still owns every rule (same journal, same checks); only the name servers of that service's rules differ.
 internal static class ServiceDns {
  public sealed record Service(string Id, string Name, string Icon);
  public static readonly Service[] Services = {
   new("claude", "Claude", "claude"),
   new("gemini", "Antigravity / Gemini", "gemini"),
   new("openai", "ChatGPT / Codex", "openai"),
   new("discord", "Discord", "discord"),
  };
  public sealed class Entry { public string Id = ""; public string Mode = "bridge"; public string[] Servers = Array.Empty<string>(); }

  // Set in the elevated helper from --service-dns, and in the window just before it starts the helper.
  public static string Spec = "";

  public static string ServiceOf(string ns) {
   string n = (ns ?? "").Trim('.').ToLowerInvariant();
   if (n.Contains("anthropic") || n.Contains("claude")) return "claude";
   if (n.Contains("openai") || n.Contains("chatgpt") || n.StartsWith("oai") || n.Contains(".oai")) return "openai";
   if (n.Contains("discord")) return "discord";
   return "gemini";
  }
  public static string[] NamespacesOf(string id) {
   var c = ProfileCatalog.BuiltIn;
   return c.Targets.Concat(c.GeminiTargets ?? Array.Empty<string>()).Concat(c.GoogleTargets ?? Array.Empty<string>()).Concat(c.DiscordTargets ?? Array.Empty<string>())
    .Where(t => ServiceOf(t) == id).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
  }

  public static bool IsIp(string s) => !string.IsNullOrWhiteSpace(s) && IPAddress.TryParse(s.Trim(), out var ip) && s.Trim() == ip.ToString() && !s.Contains('%');
  public static string[] CleanServers(IEnumerable<string> list) => (list ?? Array.Empty<string>()).Select(x => (x ?? "").Trim()).Where(IsIp).Distinct().Take(4).ToArray();

  // settings line: "id|mode|ip,ip"
  public static List<Entry> Parse(IEnumerable<string> lines) {
   var map = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
   foreach (var line in lines ?? Array.Empty<string>()) {
    var p = (line ?? "").Split('|');
    if (p.Length < 2 || !Services.Any(s => s.Id == p[0])) continue;
    string mode = p[1] is "bridge" or "custom" or "system" ? p[1] : "bridge";
    map[p[0]] = new Entry { Id = p[0], Mode = mode, Servers = CleanServers(p.Length > 2 ? p[2].Split(',') : Array.Empty<string>()) };
   }
   return Services.Select(s => map.TryGetValue(s.Id, out var e) ? e : new Entry { Id = s.Id }).ToList();
  }
  public static string Serialize(Entry e) => e.Id + "|" + e.Mode + "|" + string.Join(",", e.Servers ?? Array.Empty<string>());

  // The servers a service's rules get, or null when it simply follows the Bridge profile.
  public static string[] ServersFor(Entry e, out string note) {
   note = "";
   switch (e.Mode) {
    case "custom":
     if (e.Servers.Length == 0) { note = "no DNS entered"; return null; }
     return e.Servers;
    case "system":
     var (srv, source) = AdapterDns.ProviderDns();
     note = source;
     return srv != null && srv.Length > 0 ? CleanServers(srv) : null;
    default:
     return e.Servers.Length > 0 ? new[] { "BRIDGE" }.Concat(e.Servers).ToArray() : null;
   }
  }

  // The engine's -ServerOverrides value for these targets: "ns|ns=ip,ip;..."; empty when every service follows the profile.
  public static string BuildSpec(IEnumerable<Entry> entries, IEnumerable<string> targets) {
   var list = (targets ?? Array.Empty<string>()).ToArray();
   var parts = new List<string>();
   foreach (var e in entries ?? Array.Empty<Entry>()) {
    var srv = ServersFor(e, out _);
    if (srv == null || srv.Length == 0) continue;
    var ns = list.Where(t => ServiceOf(t) == e.Id).ToArray();
    if (ns.Length == 0) continue;
    parts.Add(string.Join("|", ns) + "=" + string.Join(",", srv));
   }
   return string.Join(";", parts);
  }
  public static bool ValidSpec(string spec) => string.IsNullOrEmpty(spec) || (spec.Length <= 4096 && spec.All(ch => char.IsLetterOrDigit(ch) || ".-|=,;:".IndexOf(ch) >= 0));

  // Hosts whose answers come from a service's own DNS (custom/system) are not part of the Bridge profile's checks. A bridge-with-fallback service stays checked.
  public static bool OwnDns(string host) {
   if (string.IsNullOrEmpty(Spec)) return false;
   string h = (host ?? "").Trim('.').ToLowerInvariant();
   foreach (var part in Spec.Split(';')) {
    var kv = part.Split('=');
    if (kv.Length != 2 || kv[1].Split(',').Contains("BRIDGE")) continue;
    foreach (var ns in kv[0].Split('|')) {
     string n = ns.ToLowerInvariant();
     if (n.StartsWith(".") ? (h == n.Substring(1) || h.EndsWith(n)) : h == n) return true;
    }
   }
   return false;
  }
  public static string Signature(string spec) => spec ?? "";
 }
}
