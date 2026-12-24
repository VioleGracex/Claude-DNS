using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace AntigravityGeminiDns {
 // "Why won't this site open?" — checks the four layers that usually explain it, in order:
 // hosts file, DNS (system/NRPT answer vs a public resolver), the Windows system proxy, and a real HTTPS request
 // both direct and through that proxy. Read-only: it never changes the system.
 internal static class SiteDoctor {
  internal sealed class Step {
   public string Id = "", Title = "", Tone = "muted", Summary = "";
   public List<string> Details = new List<string>();
  }
  internal sealed class Result {
   public string Host = "", Verdict = "", Tone = "info", Summary = "", Action = "", ActionLabel = "";
   public bool Routed;
   public List<Step> Steps = new List<Step>();
   public long ElapsedMs;
  }
  internal sealed class HostsEntry { public string Host = "", Ip = ""; public int Line; }

  public static string HostsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"drivers\etc\hosts");

  public static List<HostsEntry> ReadHosts() {
   var list = new List<HostsEntry>();
   try {
    int n = 0;
    foreach (string raw in File.ReadAllLines(HostsPath)) {
     n++;
     string line = raw; int hash = line.IndexOf('#'); if (hash >= 0) line = line.Substring(0, hash);
     var parts = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
     if (parts.Length < 2 || !IPAddress.TryParse(parts[0], out _)) continue;
     for (int i = 1; i < parts.Length; i++) list.Add(new HostsEntry { Ip = parts[0], Host = parts[i].ToLowerInvariant(), Line = n });
    }
   } catch { }
   return list;
  }

  // hosts entries that override a domain AI DNS routes (exact name or a subdomain of a routed namespace)
  public static List<HostsEntry> ConflictsWith(IEnumerable<string> namespaces) {
   var ns = namespaces.Select(x => (x ?? "").Trim().TrimStart('.').ToLowerInvariant()).Where(x => x.Length > 0).Distinct().ToList();
   if (ns.Count == 0) return new List<HostsEntry>();
   return ReadHosts().Where(h => ns.Any(n => h.Host == n || h.Host.EndsWith("." + n))).ToList();
  }

  public static string NormalizeHost(string input) {
   string s = (input ?? "").Trim();
   if (s.Length == 0) return "";
   if (!s.Contains("://")) s = "https://" + s;
   if (Uri.TryCreate(s, UriKind.Absolute, out var u) && !string.IsNullOrWhiteSpace(u.Host)) return u.IdnHost.ToLowerInvariant().TrimEnd('.');
   return "";
  }

  static bool IsLoopbackOrNull(IPAddress a) => IPAddress.IsLoopback(a) || a.Equals(IPAddress.Any) || a.Equals(IPAddress.IPv6Any);

  static async Task<List<IPAddress>> PublicResolveAsync(string host, CancellationToken ct) {
   // Cloudflare DoH JSON API addressed by IP, so the system resolver (and NRPT) are not involved
   var res = new List<IPAddress>();
   using var h = new HttpClient(new SocketsHttpHandler { UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(4) }) { Timeout = TimeSpan.FromSeconds(6) };
   using var req = new HttpRequestMessage(HttpMethod.Get, "https://1.1.1.1/dns-query?name=" + Uri.EscapeDataString(host) + "&type=A");
   req.Headers.Accept.ParseAdd("application/dns-json");
   using var resp = await h.SendAsync(req, ct);
   string json = await resp.Content.ReadAsStringAsync(ct);
   using var doc = JsonDocument.Parse(json);
   if (doc.RootElement.TryGetProperty("Answer", out var ans))
    foreach (var a in ans.EnumerateArray())
     if (a.TryGetProperty("type", out var t) && t.GetInt32() == 1 && IPAddress.TryParse(a.GetProperty("data").GetString(), out var ip)) res.Add(ip);
   return res;
  }

  sealed class Probe { public bool Ok; public int Status; public string Error = ""; public long Ms; }

  static async Task<Probe> HttpsProbeAsync(string host, IWebProxy proxy, CancellationToken ct) {
   var sw = Stopwatch.StartNew();
   var pr = new Probe();
   if (proxy != null && AnthropicRoute.IsAnthropicName(host) && !await ClaudeLocationGuard.ProxyAllowedAsync(proxy, ct)) { pr.Error = "not sent: the proxy is not known to leave from an allowed country"; return pr; }
   try {
    var handler = new SocketsHttpHandler { UseProxy = proxy != null, Proxy = proxy, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(5), ConnectCallback = AnthropicRoute.Connect() };
    using var h = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(7) };
    h.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AiDns-SiteCheck");
    using var resp = await h.GetAsync("https://" + host + "/", HttpCompletionOption.ResponseHeadersRead, ct);
    pr.Status = (int)resp.StatusCode;
    // any HTTP answer proves DNS + TCP + TLS worked; 451 is a legal block page
    pr.Ok = pr.Status != 451;
    if (pr.Status == 451) pr.Error = "HTTP 451 (blocked for legal reasons)";
   } catch (TaskCanceledException) when (!ct.IsCancellationRequested) {
    pr.Error = "timed out";
   } catch (HttpRequestException ex) {
    pr.Error = Describe(ex);
   } catch (Exception ex) {
    pr.Error = ex.Message;
   }
   pr.Ms = sw.ElapsedMilliseconds;
   return pr;
  }

  static string Describe(Exception ex) {
   var inner = ex;
   while (inner.InnerException != null) inner = inner.InnerException;
   if (inner is SocketException se) return se.SocketErrorCode switch {
    SocketError.ConnectionReset => "connection reset (typical of DPI/ISP blocking)",
    SocketError.ConnectionRefused => "connection refused",
    SocketError.TimedOut => "connect timed out",
    SocketError.HostNotFound => "name not resolved",
    _ => se.SocketErrorCode.ToString()
   };
   if (inner is System.Security.Authentication.AuthenticationException) return "TLS handshake failed (" + inner.Message + ")";
   if (inner is IOException) return "connection dropped during TLS (" + inner.Message + ")";
   return inner.Message;
  }

  internal static (bool Enabled, string Server, string Override) ReadSystemProxy() {
   try {
    using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", false);
    bool en = key?.GetValue("ProxyEnable") is int v && v == 1;
    return (en, key?.GetValue("ProxyServer") as string ?? "", key?.GetValue("ProxyOverride") as string ?? "");
   } catch { return (false, "", ""); }
  }

  internal static string ProxyUriFor(string server) {
   // "host:port" or "http=host:port;https=host:port;socks=..."
   string s = server.Trim();
   if (s.Contains("=")) {
    var map = s.Split(';').Select(x => x.Split('=')).Where(x => x.Length == 2).ToDictionary(x => x[0].Trim().ToLowerInvariant(), x => x[1].Trim());
    if (map.TryGetValue("https", out var v) || map.TryGetValue("http", out v)) s = v;
    else if (map.TryGetValue("socks", out v)) return "socks5://" + v;
   }
   return s.Contains("://") ? s : "http://" + s;
  }

  static bool Bypassed(string host, string overrides) {
   foreach (string raw in (overrides ?? "").Split(';')) {
    string p = raw.Trim().ToLowerInvariant();
    if (p.Length == 0) continue;
    if (p == "<local>") { if (!host.Contains('.')) return true; continue; }
    string rx = "^" + Regex.Escape(p).Replace(@"\*", ".*") + "$";
    if (Regex.IsMatch(host, rx)) return true;
   }
   return false;
  }

  public static async Task<Result> CheckAsync(string input, IReadOnlyCollection<string> routedNamespaces, bool bridgeActive, CancellationToken ct) {
   var sw = Stopwatch.StartNew();
   var r = new Result { Host = NormalizeHost(input) };
   if (r.Host == "") { r.Verdict = "Enter a site"; r.Tone = "warn"; r.Summary = "Type a domain or URL, e.g. claude.ai or https://parsewave.ai/page"; return r; }
   string host = r.Host;
   var ns = (routedNamespaces ?? Array.Empty<string>()).Select(x => x.Trim().TrimStart('.').ToLowerInvariant()).Where(x => x != "").ToList();
   string matchNs = ns.FirstOrDefault(n => host == n || host.EndsWith("." + n));
   r.Routed = bridgeActive && matchNs != null;

   // 1. hosts
   var hostsStep = new Step { Id = "hosts", Title = "Hosts file" };
   var hostsHit = ReadHosts().Where(h => h.Host == host).ToList();
   if (hostsHit.Count > 0) {
    hostsStep.Tone = "warn";
    hostsStep.Summary = $"Overridden → {hostsHit[0].Ip}";
    foreach (var e in hostsHit) hostsStep.Details.Add($"line {e.Line}: {e.Ip} {e.Host}");
    hostsStep.Details.Add("Windows uses this before any DNS — AI DNS and VPN DNS are both ignored for this name.");
   } else { hostsStep.Tone = "good"; hostsStep.Summary = "No override"; }
   r.Steps.Add(hostsStep);

   // 2. DNS: what Windows (incl. NRPT) answers vs a public resolver
   var dnsStep = new Step { Id = "dns", Title = "DNS" };
   var sysTask = Task.Run(async () => { try { return (await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, ct)).ToList(); } catch { return null; } });
   var pubTask = Task.Run(async () => { try { return await PublicResolveAsync(host, ct); } catch { return null; } });
   var sys = await sysTask; var pub = await pubTask;
   string Fmt(List<IPAddress> l) => l == null ? "failed" : (l.Count == 0 ? "no A records" : string.Join(", ", l.Take(3).Select(a => a.ToString())) + (l.Count > 3 ? "…" : ""));
   dnsStep.Details.Add("Windows answer: " + Fmt(sys) + (r.Routed ? $"   (via AI DNS — NRPT rule {matchNs})" : ""));
   dnsStep.Details.Add("Public (1.1.1.1): " + Fmt(pub));
   bool sysOk = sys != null && sys.Count > 0;
   bool hijack = sysOk && sys.All(IsLoopbackOrNull) && hostsHit.Count == 0;
   bool differs = sysOk && pub != null && pub.Count > 0 && !sys.Any(a => pub.Contains(a));
   if (!sysOk && (pub == null || pub.Count == 0)) { dnsStep.Tone = "warn"; dnsStep.Summary = "Name does not resolve anywhere"; }
   else if (!sysOk) { dnsStep.Tone = "warn"; dnsStep.Summary = "Windows cannot resolve it, 1.1.1.1 can"; }
   else if (hijack) { dnsStep.Tone = "warn"; dnsStep.Summary = "Resolves to loopback/0.0.0.0 (blocked)"; }
   else if (differs && r.Routed) { dnsStep.Tone = "good"; dnsStep.Summary = "Smart DNS answer (proxied IP)"; }
   else if (differs) { dnsStep.Tone = "info"; dnsStep.Summary = "Windows answer differs from public DNS"; dnsStep.Details.Add("Another DNS (VPN, router or ISP) is answering for this name."); }
   else { dnsStep.Tone = "good"; dnsStep.Summary = r.Routed ? "Routed, but same IP as public DNS" : "Same as public DNS (origin IP)"; }
   if (!r.Routed) dnsStep.Details.Add(matchNs != null ? "AI DNS has a rule for this domain, but the bridge is off." : "Not an AI DNS domain — it resolves normally, not through Smart DNS.");
   r.Steps.Add(dnsStep);

   // 3. system proxy
   var proxyStep = new Step { Id = "proxy", Title = "System proxy" };
   var sp = ReadSystemProxy();
   bool proxyApplies = sp.Enabled && !string.IsNullOrWhiteSpace(sp.Server) && !Bypassed(host, sp.Override);
   if (!sp.Enabled || string.IsNullOrWhiteSpace(sp.Server)) { proxyStep.Tone = "good"; proxyStep.Summary = "Off"; }
   else if (!proxyApplies) { proxyStep.Tone = "good"; proxyStep.Summary = "On, but this site bypasses it"; proxyStep.Details.Add("Proxy " + sp.Server); }
   else { proxyStep.Tone = "info"; proxyStep.Summary = "Browsers & Electron apps send this site via " + sp.Server; }
   r.Steps.Add(proxyStep);

   // 4. HTTPS direct vs through the proxy
   var httpsStep = new Step { Id = "https", Title = "HTTPS reachability" };
   var directTask = HttpsProbeAsync(host, null, ct);
   Task<Probe> viaTask = proxyApplies ? HttpsProbeAsync(host, new WebProxy(ProxyUriFor(sp.Server)), ct) : Task.FromResult<Probe>(null);
   var direct = await directTask; var via = await viaTask;
   string P(Probe p) => p.Ok ? $"HTTP {p.Status} in {p.Ms} ms" : $"failed: {p.Error}";
   httpsStep.Details.Add("Direct: " + P(direct));
   if (via != null) httpsStep.Details.Add("Via system proxy: " + P(via));
   httpsStep.Tone = direct.Ok || (via?.Ok ?? false) ? "good" : "warn";
   httpsStep.Summary = direct.Ok ? (via == null || via.Ok ? "Reachable" : "Direct OK · proxy fails") : (via != null && via.Ok ? "Only through the proxy" : "Unreachable");
   r.Steps.Add(httpsStep);

   // verdict — most specific cause first
   bool aiDomain = matchNs != null;
   if (hostsHit.Count > 0 && !direct.Ok) {
    r.Verdict = "Hosts file overrides this site"; r.Tone = "warn";
    r.Summary = $"{HostsPath} pins {host} to {hostsHit[0].Ip}, which does not answer. Remove or fix that line (needs admin).";
    r.Action = "hosts:open"; r.ActionLabel = "Open hosts folder";
   } else if (hijack) {
    r.Verdict = "DNS blocks this site"; r.Tone = "warn";
    r.Summary = "Windows resolves it to a loopback/null address — an ad-blocker, VPN DNS or ISP filter is sinking the name.";
   } else if (direct.Ok && via != null && !via.Ok) {
    r.Verdict = "The system proxy breaks this site"; r.Tone = "warn";
    r.Summary = $"Direct HTTPS works ({P(direct)}), but through {sp.Server} it fails ({via.Error}). Apps that honour the system proxy (browsers, Claude Desktop) will fail.";
    if (aiDomain) { r.Action = "proxy:bypass"; r.ActionLabel = "Bypass proxy for AI domains"; }
    else r.Summary += $" Add {host} to the proxy's exceptions, or turn the proxy off.";
   } else if (!direct.Ok && via != null && via.Ok) {
    r.Verdict = "Blocked on your network — works only through the proxy/VPN"; r.Tone = "info";
    r.Summary = aiDomain ? "The proxy reaches it but a direct connection does not. Turn the AI DNS bridge on so this domain is routed through Smart DNS." : $"Direct connection fails ({direct.Error}). Smart DNS only covers AI domains; this site needs a VPN/tunnel.";
   } else if (!direct.Ok && (via == null || !via.Ok)) {
    if (!sysOk && (pub == null || pub.Count == 0)) { r.Verdict = "The domain does not exist or is down"; r.Tone = "warn"; r.Summary = "Neither Windows nor 1.1.1.1 can resolve it — check the spelling."; }
    else if (aiDomain && !bridgeActive) { r.Verdict = "Blocked — turn the AI DNS bridge on"; r.Tone = "warn"; r.Summary = $"Direct connection fails ({direct.Error}). AI DNS routes {matchNs} once the bridge is active."; r.Action = "bridge:apply"; r.ActionLabel = "Turn bridge on"; }
    else if (aiDomain) { r.Verdict = "Routed, but still unreachable"; r.Tone = "warn"; r.Summary = $"AI DNS routes it, yet HTTPS fails ({direct.Error}). Re-run the benchmark and switch to a healthier resolver."; r.Action = "benchmark:run"; r.ActionLabel = "Re-benchmark resolvers"; }
    else { r.Verdict = "Blocked on your network"; r.Tone = "warn"; r.Summary = $"Direct HTTPS fails ({direct.Error}). This is not an AI domain, so Smart DNS cannot help — it needs a VPN/tunnel."; }
   } else {
    r.Verdict = r.Routed ? "Works — routed through AI DNS" : "Works";
    r.Tone = "good";
    r.Summary = r.Routed ? $"Resolved by Smart DNS and reachable ({P(direct)})." : $"Reachable directly ({P(direct)})." + (aiDomain && !bridgeActive ? " The AI DNS bridge is off; it is not needed for this site right now." : "");
   }
   r.ElapsedMs = sw.ElapsedMilliseconds;
   return r;
  }
 }
}
