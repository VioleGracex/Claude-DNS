using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 // Downloads a VPN subscription when the VPN client cannot (home ISP poisons the panel's DNS or resets the TLS).
 // Tries several routes and stops at the first one that returns a usable list. Nothing is sent anywhere else;
 // the list stays in memory until the user copies or saves it.
 internal static class SubFetch {
  public sealed class Step { public string route { get; set; } = ""; public bool ok { get; set; } public string detail { get; set; } = ""; public int ms { get; set; } }
  public sealed class Result { public List<Step> steps { get; set; } = new(); public string body = ""; public int count { get; set; } public string route { get; set; } = ""; public string[] protocols { get; set; } = Array.Empty<string>(); }

  static readonly (string Name, string Doh)[] Resolvers = {
   ("Cloudflare DoH (1.1.1.1)", "https://1.1.1.1/dns-query"),
   ("Google DoH (8.8.8.8)", "https://8.8.8.8/dns-query"),
   ("Smart DNS (luma.dagami.ru)", "https://luma.dagami.ru/dns-query"),
  };

  public static async Task<Result> FetchAsync(string url, string userAgent, Action<Result> progress, CancellationToken ct) {
   var r = new Result();
   if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != "https" && u.Scheme != "http")) { r.steps.Add(new Step { route = "Check link", detail = "Not an http(s) subscription link" }); return r; }
   string ua = string.IsNullOrWhiteSpace(userAgent) ? "v2rayN/7.10" : userAgent;

   // 1. direct, Windows DNS, no proxy
   if (await Try(r, "Direct (Windows DNS)", () => Get(u, ua, null, false, ct), progress)) return r;
   // 2..4. resolve the panel through encrypted DNS, connect to that address directly
   foreach (var (name, doh) in Resolvers) {
    if (IPAddress.TryParse(u.Host, out _)) break;
    List<IPAddress> ips;
    try { ips = await DohA(doh, u.IdnHost, ct); } catch (Exception ex) { r.steps.Add(new Step { route = "Resolve via " + name, detail = Short(ex) }); progress?.Invoke(r); continue; }
    if (ips.Count == 0) { r.steps.Add(new Step { route = "Resolve via " + name, detail = "no address" }); progress?.Invoke(r); continue; }
    var ip = ips[0];
    if (await Try(r, $"Via {name} → {ip}", () => Get(u, ua, ip, false, ct), progress)) return r;
   }
   // 5. through the system proxy (a running VPN client's local port)
   if (await Try(r, "Through the system proxy", () => Get(u, ua, null, true, ct), progress)) return r;
   return r;
  }

  static async Task<bool> Try(Result r, string route, Func<Task<string>> get, Action<Result> progress) {
   var sw = Stopwatch.StartNew(); var st = new Step { route = route };
   r.steps.Add(st); progress?.Invoke(r);
   try {
    string body = await get();
    st.ms = (int)sw.ElapsedMilliseconds;
    var lines = Decode(body);
    if (lines.Count == 0) { st.detail = body.Length == 0 ? "empty answer" : "answer is not a subscription (" + Math.Min(body.Length, 99999) + " bytes)"; progress?.Invoke(r); return false; }
    st.ok = true; st.detail = $"{lines.Count} configs in {st.ms} ms";
    r.body = string.Join("\n", lines) + "\n"; r.count = lines.Count; r.route = route;
    r.protocols = lines.Select(l => l.Substring(0, l.IndexOf("://", StringComparison.Ordinal))).GroupBy(x => x).Select(g => g.Key + " ×" + g.Count()).ToArray();
    progress?.Invoke(r);
    return true;
   } catch (Exception ex) { st.ms = (int)sw.ElapsedMilliseconds; st.detail = Short(ex); progress?.Invoke(r); return false; }
  }

  static string Short(Exception ex) {
   var e = ex is AggregateException a && a.InnerException != null ? a.InnerException : ex;
   while (e.InnerException != null && e is HttpRequestException) e = e.InnerException;
   return e is TaskCanceledException or OperationCanceledException ? "timed out" : e.GetType().Name.Replace("Exception", "") + ": " + e.Message.Split('\n')[0];
  }

  static async Task<string> Get(Uri u, string ua, IPAddress pin, bool proxy, CancellationToken ct) {
   var h = new SocketsHttpHandler { UseProxy = proxy, ConnectTimeout = TimeSpan.FromSeconds(8), AutomaticDecompression = DecompressionMethods.All, AllowAutoRedirect = true };
   if (pin != null) h.ConnectCallback = async (ctx, token) => {
    var s = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
    try { await s.ConnectAsync(new IPEndPoint(pin, ctx.DnsEndPoint.Port), token); return new NetworkStream(s, true); } catch { s.Dispose(); throw; }
   };
   using var c = new HttpClient(h) { Timeout = TimeSpan.FromSeconds(20) };
   using var req = new HttpRequestMessage(HttpMethod.Get, u);
   req.Headers.UserAgent.ParseAdd(ua);
   using var resp = await c.SendAsync(req, ct);
   if (!resp.IsSuccessStatusCode) throw new HttpRequestException("HTTP " + (int)resp.StatusCode);
   var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
   if (bytes.Length > 8_000_000) throw new InvalidOperationException("answer too large");
   return Encoding.UTF8.GetString(bytes);
  }

  static readonly string[] Schemes = { "vless", "vmess", "trojan", "ss", "ssr", "hysteria2", "hy2", "hysteria", "tuic", "wireguard", "wg", "socks", "http", "https", "anytls", "naive+https" };

  // plain list, or base64 of a plain list
  public static List<string> Decode(string body) {
   var lines = Links(body);
   if (lines.Count > 0) return lines;
   string t = new string((body ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray()).Replace('-', '+').Replace('_', '/');
   if (t.Length < 8) return lines;
   t = t.PadRight(t.Length + (4 - t.Length % 4) % 4, '=');
   try { return Links(Encoding.UTF8.GetString(Convert.FromBase64String(t))); } catch { return lines; }
  }
  static List<string> Links(string s) => (s ?? "").Replace("\r", "").Split('\n').Select(l => l.Trim())
   .Where(l => { int i = l.IndexOf("://", StringComparison.Ordinal); return i > 0 && Schemes.Contains(l.Substring(0, i).ToLowerInvariant()) && !l.StartsWith("http", StringComparison.OrdinalIgnoreCase); }).ToList();

  static async Task<List<IPAddress>> DohA(string doh, string name, CancellationToken ct) {
   var q = new List<byte> { 0, 0, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
   foreach (var l in name.Split('.')) { q.Add((byte)l.Length); q.AddRange(Encoding.ASCII.GetBytes(l)); }
   q.AddRange(new byte[] { 0, 0, 1, 0, 1 });
   string b64 = Convert.ToBase64String(q.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
   using var c = new HttpClient(new SocketsHttpHandler { UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(6) }) { Timeout = TimeSpan.FromSeconds(8) };
   using var req = new HttpRequestMessage(HttpMethod.Get, doh + "?dns=" + b64);
   req.Headers.Accept.ParseAdd("application/dns-message");
   var b = await (await c.SendAsync(req, ct)).Content.ReadAsByteArrayAsync(ct);
   var ips = new List<IPAddress>();
   if (b.Length < 12) return ips;
   int an = (b[6] << 8) | b[7], p = Skip(b, 12) + 4;
   for (int i = 0; i < an && p + 10 <= b.Length; i++) {
    p = Skip(b, p);
    int type = (b[p] << 8) | b[p + 1], len = (b[p + 8] << 8) | b[p + 9]; p += 10;
    if (type == 1 && len == 4 && p + 4 <= b.Length) { var ip = new IPAddress(new[] { b[p], b[p + 1], b[p + 2], b[p + 3] }); if (Program.PublicIp(ip.ToString())) ips.Add(ip); }
    p += len;
   }
   return ips;
  }
  static int Skip(byte[] b, int p) { while (p < b.Length) { int l = b[p]; if (l == 0) return p + 1; if ((l & 0xC0) == 0xC0) return p + 2; p += l + 1; } return p; }
 }
}
