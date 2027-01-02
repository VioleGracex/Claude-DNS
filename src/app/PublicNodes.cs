using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 // LAST RESORT ONLY. Free public VPN servers collected by third parties: nobody knows who runs them and they can log traffic.
 // Every fetch is followed by a live check; only servers that answered that check are kept, shown or exported.
 // Server links carry credentials (public ones, but still) so they are never written to the app log.
 internal static class PublicNodes {
  public sealed class Source { public string Id, Name; public string[] Urls; }
  public static readonly Source[] Sources = {
   new Source { Id = "igareck-mobile", Name = "igareck · Russia black-list (mobile)", Urls = new[] {
    "https://raw.githubusercontent.com/igareck/vpn-configs-for-russia/refs/heads/main/BLACK_VLESS_RUS_mobile.txt",
    "https://cdn.jsdelivr.net/gh/igareck/vpn-configs-for-russia@main/BLACK_VLESS_RUS_mobile.txt" } },
   new Source { Id = "igareck-ss", Name = "igareck · Russia black-list (SS + all)", Urls = new[] {
    "https://raw.githubusercontent.com/igareck/vpn-configs-for-russia/refs/heads/main/BLACK_SS%2BAll_RUS.txt",
    "https://cdn.jsdelivr.net/gh/igareck/vpn-configs-for-russia@main/BLACK_SS%2BAll_RUS.txt" } },
   new Source { Id = "awesome-vpn", Name = "awesome-vpn · daily public nodes", Urls = new[] {
    "https://raw.githubusercontent.com/awesome-vpn/awesome-vpn/master/all",
    "https://cdn.jsdelivr.net/gh/awesome-vpn/awesome-vpn@master/all" } },
  };

  public sealed class Node {
   public string uri { get; set; } = "";
   public string proto { get; set; } = "";
   public string host { get; set; } = "";
   public int port { get; set; }
   public string security { get; set; } = "";   // tls / reality / none
   public string sni { get; set; } = "";
   public string name { get; set; } = "";
   public string source { get; set; } = "";
   public int ms { get; set; }
   public string check { get; set; } = "";      // "tls" = TLS handshake done, "tcp" = port answered
  }

  public sealed class Report {
   public string time { get; set; } = "";
   public bool running { get; set; }
   public int fetched { get; set; }
   public int tested { get; set; }
   public int skippedUdp { get; set; }
   public int done { get; set; }
   public string error { get; set; } = "";
   public Dictionary<string, int> perSource { get; set; } = new();
   public List<Node> alive { get; set; } = new();
  }

  public const int KeepBest = 150;
  static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppIdentity.StorageName, "public-nodes");
  static string CacheFile => Path.Combine(Dir, "alive.json");

  public static Report Load() {
   try { if (File.Exists(CacheFile)) return JsonSerializer.Deserialize<Report>(File.ReadAllText(CacheFile)) ?? new Report(); } catch { }
   return new Report();
  }

  static void Save(Report r) {
   try { Directory.CreateDirectory(Dir); File.WriteAllText(CacheFile, JsonSerializer.Serialize(r)); } catch { }
  }

  // ---------- fetch ----------
  static async Task<string> FetchAsync(Source s, CancellationToken ct) {
   foreach (var url in s.Urls) {
    try {
     using var http = new HttpClient(new SocketsHttpHandler { UseProxy = true, AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(20) };
     http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0");
     string body = await http.GetStringAsync(url, ct);
     if (!string.IsNullOrWhiteSpace(body)) return body;
    } catch when (!ct.IsCancellationRequested) { }
   }
   return null;
  }

  static IEnumerable<string> Lines(string body) {
   string t = body.Trim();
   if (!t.Contains("://")) {   // whole-file base64 subscription
    try { t = Encoding.UTF8.GetString(Convert.FromBase64String(PadB64(t.Replace("\n", "").Replace("\r", "")))); } catch { return Array.Empty<string>(); }
   }
   return t.Replace("\r", "").Split('\n').Select(x => x.Trim()).Where(x => x.Length > 8 && !x.StartsWith("#") && x.Contains("://"));
  }

  static string PadB64(string s) {
   s = s.Replace('-', '+').Replace('_', '/');
   return s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
  }

  // ---------- parse ----------
  public static Node Parse(string uri, string source) {
   try {
    int sep = uri.IndexOf("://", StringComparison.Ordinal);
    if (sep <= 0) return null;
    string scheme = uri.Substring(0, sep).ToLowerInvariant();
    var n = new Node { uri = uri, proto = scheme == "hy2" ? "hysteria2" : scheme, source = source };
    int hash = uri.IndexOf('#');
    if (hash > 0) { n.name = Uri.UnescapeDataString(uri.Substring(hash + 1)); }
    if (scheme == "vmess") {
     string b = uri.Substring(sep + 3); if (hash > 0) b = b.Substring(0, b.IndexOf('#') >= 0 ? b.IndexOf('#') : b.Length);
     using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(PadB64(b))));
     var r = doc.RootElement;
     string S(string k) => r.TryGetProperty(k, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString()) : "";
     n.host = S("add"); n.port = int.TryParse(S("port"), out int p) ? p : 0;
     n.security = S("tls") == "tls" ? "tls" : "none"; n.sni = S("sni"); if (n.sni == "") n.sni = S("host");
     if (n.name == "") n.name = S("ps");
    } else if (scheme == "ss") {
     string rest = uri.Substring(sep + 3); if (rest.Contains('#')) rest = rest.Substring(0, rest.IndexOf('#'));
     if (rest.Contains('?')) rest = rest.Substring(0, rest.IndexOf('?'));
     if (!rest.Contains('@')) rest = Encoding.UTF8.GetString(Convert.FromBase64String(PadB64(rest.TrimEnd('/'))));
     var u = new Uri("ss://x@" + rest.Substring(rest.LastIndexOf('@') + 1).TrimEnd('/'));
     n.host = u.Host.Trim('[', ']'); n.port = u.Port; n.security = "none";
    } else {
     var u = new Uri(uri);
     n.host = u.Host.Trim('[', ']'); n.port = u.Port;
     var q = System.Web.HttpUtility.ParseQueryString(u.Query);
     n.security = (q["security"] ?? (scheme == "trojan" ? "tls" : "none")).ToLowerInvariant();
     n.sni = q["sni"] ?? q["peer"] ?? q["host"] ?? "";
    }
    if (string.IsNullOrWhiteSpace(n.host) || n.port <= 0 || n.port > 65535) return null;
    if (IPAddress.TryParse(n.host, out var ip) && (IPAddress.IsLoopback(ip) || IsPrivate(ip))) return null;
    if (n.sni == "" && !IPAddress.TryParse(n.host, out _)) n.sni = n.host;
    return n;
   } catch { return null; }
  }

  static bool IsPrivate(IPAddress ip) {
   if (ip.AddressFamily != AddressFamily.InterNetwork) return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal;
   var b = ip.GetAddressBytes();
   return b[0] == 10 || b[0] == 0 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254) || b[0] >= 224;
  }

  static bool IsUdpOnly(string proto) => proto is "tuic" or "hysteria2" or "hysteria" or "wireguard" or "wg";

  // ---------- live check ----------
  // TLS / REALITY servers must finish a real TLS handshake; plain servers (Shadowsocks, no-TLS VLESS/VMess) must accept a
  // TCP connection. UDP-only protocols (TUIC, Hysteria 2) cannot be checked without a proxy core, so they are dropped.
  static async Task<bool> ProbeAsync(Node n, CancellationToken ct) {
   var sw = System.Diagnostics.Stopwatch.StartNew();
   using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
   cts.CancelAfter(TimeSpan.FromSeconds(4));
   try {
    using var tcp = new TcpClient();
    await tcp.ConnectAsync(n.host, n.port, cts.Token);
    if (n.security is "tls" or "reality" or "xtls") {
     using var ssl = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
     await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions {
      TargetHost = string.IsNullOrWhiteSpace(n.sni) ? n.host : n.sni,
      EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
      CertificateRevocationCheckMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck,
     }, cts.Token);
     n.check = "tls";
    } else n.check = "tcp";
    n.ms = (int)sw.ElapsedMilliseconds;
    return true;
   } catch { return false; }
  }

  // Fetch every source, de-duplicate, check each server live and keep only the ones that answered (fastest first).
  public static async Task<Report> RefreshAsync(Action<Report> progress, CancellationToken ct) {
   var r = new Report { running = true, time = DateTime.Now.ToString("yyyy-MM-dd HH:mm") };
   var all = new List<Node>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   foreach (var s in Sources) {
    string body = await FetchAsync(s, ct);
    int count = 0;
    if (body != null) foreach (var line in Lines(body)) {
     var n = Parse(line, s.Id);
     if (n == null || !seen.Add(n.proto + "|" + n.host + "|" + n.port)) continue;
     all.Add(n); count++;
    }
    r.perSource[s.Id] = body == null ? -1 : count;
   }
   r.fetched = all.Count;
   if (all.Count == 0) {
    r.running = false; r.error = "Could not download any server list (GitHub and jsDelivr both failed)";
    var old = Load(); if (old.alive.Count > 0) { old.error = r.error + " — showing the last checked list from " + old.time; return old; }
    return r;
   }
   var testable = all.Where(n => !IsUdpOnly(n.proto)).ToList();
   r.skippedUdp = all.Count - testable.Count;
   r.tested = testable.Count;
   progress?.Invoke(r);
   var alive = new System.Collections.Concurrent.ConcurrentBag<Node>();
   using var gate = new SemaphoreSlim(64);
   int done = 0;
   var tasks = testable.Select(async n => {
    await gate.WaitAsync(ct);
    try { if (await ProbeAsync(n, ct)) alive.Add(n); }
    finally {
     gate.Release();
     if (Interlocked.Increment(ref done) % 25 == 0) { r.done = done; progress?.Invoke(r); }
    }
   }).ToList();
   await Task.WhenAll(tasks);
   r.done = done;
   // prefer real TLS handshakes over bare open ports, then speed
   r.alive = alive.OrderBy(n => n.check == "tls" ? 0 : 1).ThenBy(n => n.ms).Take(KeepBest).ToList();
   r.running = false;
   if (r.alive.Count == 0) r.error = "No server answered the live check from this network";
   Save(r);
   return r;
  }

  // Plain list (one link per line): Happ, v2rayN, v2rayNG, NekoBox and Hiddify all import it from the clipboard.
  public static string ExportText(Report r, int max) => string.Join("\n", r.alive.Take(max).Select(n => n.uri)) + "\n";
 }
}
