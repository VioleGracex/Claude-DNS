// Direct apps: chosen apps' domains skip every DNS trick AI DNS uses (Bridge, smart System DNS) and zapret.
// Windows has no per-process DNS, so an app is excluded through the domains it talks to:
//  - one NRPT rule (comment "AiDnsDirect") sends those domains to a plain resolver the person picks;
//  - the same domains go into zapret's list-exclude-user.txt so winws2 leaves their traffic alone.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 internal static class DirectApps {
  public const string RuleComment = "AiDnsDirect";

  public sealed record Template(string Id, string Name, string[] Domains, string[] Procs, string[] Find);
  public static readonly Template[] Templates = {
   new("github", "GitHub Desktop / Git", new[] { "github.com", "githubusercontent.com", "githubassets.com", "githubapp.com", "github.io", "ghcr.io" }, new[] { "githubdesktop", "github", "git", "git-remote-https", "gh" }, new[] { "GitHub Desktop" }),
   new("steam", "Steam", new[] { "steampowered.com", "steamcommunity.com", "steamstatic.com", "steamcontent.com", "steamserver.net" }, new[] { "steam", "steamwebhelper", "steamservice" }, new[] { "Steam" }),
   new("npm", "npm / Node.js", new[] { "npmjs.org", "npmjs.com", "nodejs.org" }, new[] { "node", "npm" }, new[] { "Node.js" }),
   new("pip", "Python pip", new[] { "pypi.org", "pythonhosted.org", "python.org" }, new[] { "python", "pythonw", "pip" }, new[] { "Python" }),
  };

  public sealed class Entry { public string name { get; set; } = ""; public bool on { get; set; } = true; public string[] domains { get; set; } = Array.Empty<string>(); public string exe { get; set; } = ""; }

  public static Template TemplateFor(string nameOrProc) {
   string k = (nameOrProc ?? "").ToLowerInvariant();
   return Templates.FirstOrDefault(t => t.Name.ToLowerInvariant() == k || t.Id == k || t.Procs.Contains(k));
  }

  // installed exe of a ready app (for its icon); looked up once
  static readonly Dictionary<string, string> tplExe = new();
  public static string TemplateExeCached(Template t) { lock (tplExe) return tplExe.TryGetValue(t.Id, out var hit) ? hit : ""; }
  public static string TemplateExe(Template t) {
   lock (tplExe) { if (tplExe.TryGetValue(t.Id, out var hit)) return hit; }
   string exe = null;
   try { exe = AppIcons.FindFromShortcuts(t.Find) ?? AppIcons.FindFromUninstallRegistry(t.Find); } catch { }
   lock (tplExe) tplExe[t.Id] = exe ?? "";
   return exe ?? "";
  }

  static readonly Regex DomainRx = new(@"^(?=.{3,253}$)([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z][a-z0-9-]{0,62}$", RegexOptions.Compiled);
  public static bool ValidDomain(string d) => d != null && DomainRx.IsMatch(d);

  // "*.github.com", "https://api.github.com/x", ".github.com " -> "github.com" style names; null when not a domain
  public static string CleanDomain(string s) {
   if (string.IsNullOrWhiteSpace(s)) return null;
   s = s.Trim().ToLowerInvariant();
   int sch = s.IndexOf("://", StringComparison.Ordinal); if (sch >= 0) s = s.Substring(sch + 3);
   int cut = s.IndexOfAny(new[] { '/', ':', '?', '#' }); if (cut >= 0) s = s.Substring(0, cut);
   s = s.TrimStart('*').Trim('.');
   return ValidDomain(s) ? s : null;
  }

  // settings line: "name|1|a.com,b.com"
  public static List<Entry> Parse(IEnumerable<string> lines) {
   var list = new List<Entry>();
   foreach (var l in lines ?? Enumerable.Empty<string>()) {
    var f = l.Split('|'); if (f.Length < 3) continue;
    var ds = f[2].Split(',').Select(CleanDomain).Where(x => x != null).Distinct().ToArray();
    list.Add(new Entry { name = f[0], on = f[1] == "1", domains = ds, exe = f.Length > 3 ? f[3] : "" });
   }
   return list;
  }
  public static string Serialize(Entry e) => (e.name ?? "").Replace("|", " ").Trim() + "|" + (e.on ? "1" : "0") + "|" + string.Join(",", e.domains ?? Array.Empty<string>()) + "|" + (e.exe ?? "").Replace("|", "");

  public static string[] ActiveDomains(IEnumerable<Entry> list) =>
   list.Where(e => e.on).SelectMany(e => e.domains).Select(CleanDomain).Where(x => x != null && !BridgeOwned(x)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToArray();

  // A direct rule equal to or below a Bridge namespace would win over the Bridge and break that AI app, so those stay with the Bridge.
  static string[] bridgeNs;
  public static bool BridgeOwned(string d) {
   if (bridgeNs == null) {
    try { var c = ProfileCatalog.BuiltIn; bridgeNs = c.TargetsForGoogle().Concat(c.DiscordTargets ?? Array.Empty<string>()).Select(t => t.Trim('.').ToLowerInvariant()).Where(t => t.Length > 0).Distinct().ToArray(); }
    catch { bridgeNs = Array.Empty<string>(); }
   }
   return bridgeNs.Any(t => d == t || d.EndsWith("." + t, StringComparison.Ordinal));
  }

  public static readonly (string Id, string Name, string P1, string P2)[] DnsChoices = {
   ("cloudflare", "Cloudflare", "1.1.1.1", "1.0.0.1"), ("google", "Google", "8.8.8.8", "8.8.4.4"), ("yandex", "Yandex", "77.88.8.8", "77.88.8.1"),
  };
  // settings.DirectDns: "auto" = what the provider/router hands out; otherwise "ip,ip"
  public static string[] ResolveServers(string setting, out string source) {
   source = "";
   if (string.IsNullOrWhiteSpace(setting) || setting == "auto") { var (sv, src) = AdapterDns.ProviderDns(); source = src; return sv; }
   return Servers(setting);
  }

  public static string[] Servers(string csv) => (csv ?? "").Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries).Where(AdapterDns.ValidIp).Distinct().Take(2).ToArray();

  // what was last applied, so the page can say "not applied yet"
  public static string Signature(string[] servers, string[] domains) => string.Join(",", servers) + "|" + string.Join(",", domains);

  // ---------- elevated (runs inside AiDns.exe --zapret <id> directdns <servers> <domains>) ----------
  public static (bool, string) ElevatedApply(string serversCsv, string domainsCsv) {
   var servers = Servers(serversCsv);
   var domains = (domainsCsv ?? "").Split(',').Select(CleanDomain).Where(x => x != null && !BridgeOwned(x)).Distinct().ToArray();
   if (domains.Length > 0 && servers.Length == 0) return (false, "Pick a direct DNS server first");
   var ps = new StringBuilder("$ErrorActionPreference='Stop';");
   ps.Append($"Get-DnsClientNrptRule | Where-Object {{ $_.Comment -eq '{RuleComment}' }} | ForEach-Object {{ Remove-DnsClientNrptRule -Name $_.Name -Force }};");
   if (domains.Length > 0) {
    string ns = string.Join(",", domains.SelectMany(d => new[] { "'" + d + "'", "'." + d + "'" }));
    string sv = string.Join(",", servers.Select(s => "'" + s + "'"));
    ps.Append($"Add-DnsClientNrptRule -Namespace @({ns}) -NameServers @({sv}) -Comment '{RuleComment}' -DisplayName 'AI DNS direct apps' | Out-Null;");
   }
   ps.Append("Clear-DnsClientCache;");
   string err = RunPs(ps.ToString(), 30000);
   if (err != null) return (false, "DNS rule: " + err);
   string z = Zapret.SetDirectExclusions(domains);
   return (true, domains.Length == 0 ? "Direct apps removed — all apps use normal DNS again" + z
                                      : $"{domains.Length} domains now go direct via {string.Join(" / ", servers)}" + z);
  }

  internal static string RunPs(string script, int timeoutMs, StringBuilder output = null) {
   try {
    var psi = new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
     "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script))) {
     CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
    using var p = Process.Start(psi);
    var so = p.StandardOutput.ReadToEndAsync(); var se = p.StandardError.ReadToEndAsync();
    if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return "timed out"; }
    output?.Append(so.Result);
    string e = se.Result.Trim();
    return p.ExitCode == 0 ? null : (e.Length > 0 ? e.Split('\n')[0].Trim() : "exit " + p.ExitCode);
   } catch (Exception ex) { return ex.Message; }
  }

  // ---------- detect (no admin): which names does a running app talk to ----------
  static readonly HashSet<string> SystemProcs = new(StringComparer.OrdinalIgnoreCase) { "svchost", "explorer", "TextInputHost", "ApplicationFrameHost", "ShellExperienceHost", "SearchHost", "StartMenuExperienceHost", "SystemSettings", "cmd", "conhost", "Taskmgr", "LockApp" };
  public sealed class RunApp { public string proc { get; set; } = ""; public string name { get; set; } = ""; public string exe { get; set; } = ""; }
  public static RunApp[] RunningApps() {
   var byProc = new Dictionary<string, RunApp>(StringComparer.OrdinalIgnoreCase);
   foreach (var p in Process.GetProcesses()) {
    try {
     if (p.MainWindowHandle == IntPtr.Zero || p.SessionId == 0 || SystemProcs.Contains(p.ProcessName) || p.ProcessName.StartsWith("AiDns", StringComparison.OrdinalIgnoreCase) || byProc.ContainsKey(p.ProcessName)) continue;
     string exe = ""; try { exe = p.MainModule?.FileName ?? ""; } catch { }
     string name = p.ProcessName;
     try { if (exe != "") { var d = FileVersionInfo.GetVersionInfo(exe).FileDescription; if (!string.IsNullOrWhiteSpace(d) && d.Length <= 40) name = d.Trim(); } } catch { }
     byProc[p.ProcessName] = new RunApp { proc = p.ProcessName, name = name, exe = exe };
    } catch { } finally { p.Dispose(); }
   }
   return byProc.Values.OrderBy(x => x.name, StringComparer.OrdinalIgnoreCase).ToArray();
  }

  public sealed class DetectResult { public string app { get; set; } = ""; public string[] domains { get; set; } = Array.Empty<string>(); public int ips { get; set; } public string error { get; set; } = ""; }

  public static Task<DetectResult> DetectAsync(string processName) => Task.Run(() => {
   var r = new DetectResult { app = processName ?? "" };
   if (processName == null || !Regex.IsMatch(processName, @"^[A-Za-z0-9 ._()-]{1,64}$")) { r.error = "Pick an app from the list"; return r; }
   string q = processName.Replace("'", "''");
   string script = "$ErrorActionPreference='SilentlyContinue';"
    + $"$ids=@(Get-Process -Name '{q}' | ForEach-Object Id);"
    + "if($ids.Count -eq 0){'!norun';exit};"
    + "$ips=@(Get-NetTCPConnection | Where-Object { $ids -contains $_.OwningProcess -and $_.RemoteAddress -notmatch '^(127\\.|0\\.0\\.0\\.0|::1?$|10\\.|192\\.168\\.)' } | ForEach-Object RemoteAddress | Sort-Object -Unique);"
    + "'#'+$ips.Count;"
    + "Get-DnsClientCache | Where-Object { $ips -contains $_.Data } | ForEach-Object Entry | Sort-Object -Unique";
   var sb = new StringBuilder();
   string err = RunPs(script, 20000, sb);
   var lines = sb.ToString().Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
   if (lines.Contains("!norun") && !Templates.Any(t => t.Procs.Contains(processName.ToLowerInvariant()))) { r.error = processName + " is not running — start it and use it for a moment, then Detect"; return r; }
   if (err != null && lines.Count == 0) { r.error = err; return r; }
   var cnt = lines.FirstOrDefault(x => x.StartsWith("#"));
   r.ips = cnt != null && int.TryParse(cnt.Substring(1), out int c) ? c : 0;
   var found = lines.Where(x => !x.StartsWith("#")).Select(CleanDomain).Where(x => x != null).Select(BaseDomain);
   // Windows' DNS cache is often empty (apps with their own resolver, or the cache was just flushed): fall back to the known lists
   var tpl = Templates.FirstOrDefault(t => t.Procs.Contains(processName.ToLowerInvariant()));
   if (tpl != null) found = found.Concat(tpl.Domains);
   r.domains = found.Distinct().OrderBy(x => x).ToArray();
   if (r.domains.Length == 0) r.error = r.ips == 0 ? processName + " has no open internet connections right now — use it for a moment, then Detect again"
                                                    : $"{processName} has {r.ips} connections, but Windows has no names for them — add its domains by hand with Add custom";
   return r;
  });

  // api.github.com -> github.com; keeps 3 labels for short second-level zones like co.uk / com.ru
  static string BaseDomain(string d) {
   var p = d.Split('.'); if (p.Length <= 2) return d;
   bool shortSld = p[^2].Length <= 3 && (p[^2] == "co" || p[^2] == "com" || p[^2] == "net" || p[^2] == "org" || p[^2] == "ac" || p[^2] == "gov");
   return string.Join(".", p.Skip(p.Length - (shortSld ? 3 : 2)));
  }
 }
}
