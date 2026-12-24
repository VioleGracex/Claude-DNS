using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 // "Will this app work right now?" One real HTTPS request per service, no account data: an unauthenticated call that
 // a reachable, non-geo-blocked server answers with 401/200, and a blocked one answers with a region refusal or not at all.
 internal static class AppProbe {
  public sealed record Service(string Key, string Label, string Host, string Method, string Path);

  public static readonly Service[] Services = {
   new("claude", "Claude", "api.anthropic.com", "GET", "/v1/models"),
   new("antigravity", "Antigravity", "daily-cloudcode-pa.googleapis.com", "POST", "/v1internal:loadCodeAssist"),
   new("gemini", "Gemini API", "generativelanguage.googleapis.com", "GET", "/v1beta/models"),
   new("claudeweb", "claude.ai", "claude.ai", "GET", "/login"),
   new("chatgpt", "ChatGPT", "chatgpt.com", "GET", "/backend-api/models"),
   new("codex", "Codex / OpenAI API", "api.openai.com", "GET", "/v1/models"),
   new("discord", "Discord", "discord.com", "GET", "/api/v9/gateway"),
  };
  public static Service Get(string key) => Services.FirstOrDefault(s => s.Key == key);

  // which service decides whether an app card works
  public static string KeyForApp(string appId) =>
   appId == "antigravity" ? "antigravity" : appId is "claude-desktop" or "claude-cli" or "cline" ? "claude" : appId == "discord" ? "discord"
   : appId.StartsWith("browser:", StringComparison.Ordinal) ? "claudeweb" : "";

  public sealed class Result {
   public string key { get; set; } = "";
   public string verdict { get; set; } = "";   // works / region / blocked / dns / error
   public string detail { get; set; } = "";
   public int ms { get; set; } = -1;
   public string ip { get; set; } = "";
   public string time { get; set; } = "";
  }

  // resolve through Windows (NRPT bridge rules apply), then probe
  public static async Task<Result> CheckSystemAsync(Service s, CancellationToken ct) {
   IPAddress ip;
   try {
    var all = await Dns.GetHostAddressesAsync(s.Host, AddressFamily.InterNetwork, ct);
    ip = all.FirstOrDefault();
   } catch (Exception ex) { return new Result { key = s.Key, verdict = "dns", detail = "name not resolved: " + ex.Message, time = Now() }; }
   if (ip == null) return new Result { key = s.Key, verdict = "dns", detail = "no IPv4 address", time = Now() };
   return await ProbeAsync(s, ip, ct);
  }

  public static async Task<Result> CheckWithResolverAsync(Service s, Func<string, Task<List<IPAddress>>> resolve, CancellationToken ct) {
   List<IPAddress> ips;
   try { ips = await resolve(s.Host); } catch (Exception ex) { return new Result { key = s.Key, verdict = "dns", detail = "resolver failed: " + Short(ex), time = Now() }; }
   var ip = ips?.FirstOrDefault(x => Program.PublicIp(x.ToString()));
   if (ip == null) return new Result { key = s.Key, verdict = ips != null && ips.Count > 0 ? "region" : "dns", detail = ips != null && ips.Count > 0 ? "resolver blocks it (" + ips[0] + ")" : "no answer", time = Now() };
   return await ProbeAsync(s, ip, ct);
  }

  static string Now() => DateTime.Now.ToString("HH:mm:ss");
  static string Short(Exception ex) { var e = ex.InnerException ?? ex; return e is OperationCanceledException ? "timed out" : e.GetType().Name.Replace("Exception", ""); }

  // Anthropic's dedicated BYOIP/CDN ranges: if a Claude domain resolves here, the DNS is NOT proxying it.
  // Never connect directly so we don't leak the real IP or trigger region_unavailable.
  internal static IPAddress StandInForTests=null;   // tests treat a local address as "Anthropic", so no test ever addresses the real one
  static readonly IPAddress DownloadsV6 = IPAddress.Parse("2600:1901:0:b25e::");   // downloads.claude.ai
  public static bool IsDirectAnthropicIp(IPAddress ip) {
   if (ip == null) return false;
   if (StandInForTests != null && ip.Equals(StandInForTests)) return true;
   if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
   var b = ip.GetAddressBytes();
   if (ip.AddressFamily == AddressFamily.InterNetwork && b.Length == 4) {
    if (b[0] == 160 && b[1] == 79 && (b[2] == 104 || b[2] == 105)) return true; // 160.79.104.0/23
    if (b[0] == 35 && b[1] == 190 && b[2] == 46 && b[3] == 17) return true;    // downloads.claude.ai
    if (b[0] == 34 && b[1] == 54 && b[2] == 194 && b[3] == 141) return true;   // s-cdn.anthropic.com
    return false;
   }
   if (ip.AddressFamily == AddressFamily.InterNetworkV6 && b.Length == 16) {
    if (b[0] == 0x26 && b[1] == 0x07 && b[2] == 0x6b && b[3] == 0xc0 && b[4] == 0x00 && b[5] == 0x00) return true; // 2607:6bc0::/48
    if (ip.Equals(DownloadsV6)) return true;
   }
   return false;
  }

  public static async Task<Result> ProbeAsync(Service s, IPAddress ip, CancellationToken ct) {
   var r = new Result { key = s.Key, ip = ip.ToString(), time = Now() };
   if ((s.Key == "claude" || s.Key == "claudeweb") && IsDirectAnthropicIp(ip)) {
    r.verdict = "region";
    r.detail = "direct Anthropic IP (" + ip + ") — not proxied";
    return r;
   }
   var sw = Stopwatch.StartNew();
   using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
   cts.CancelAfter(TimeSpan.FromSeconds(9));
   try {
    using var tcp = new TcpClient();
    await tcp.ConnectAsync(ip, 443, cts.Token);
    using var ssl = new SslStream(tcp.GetStream(), false);
    await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = s.Host, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 }, cts.Token);
    string body = s.Method == "POST" ? "{}" : "";
    var req = $"{s.Method} {s.Path} HTTP/1.1\r\nHost: {s.Host}\r\nUser-Agent: Mozilla/5.0 AiDns-check\r\nAccept: */*\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}";
    await ssl.WriteAsync(Encoding.ASCII.GetBytes(req), cts.Token);
    var buf = new byte[32768]; int n = 0;
    while (n < buf.Length) { int k = await ssl.ReadAsync(buf.AsMemory(n), cts.Token); if (k == 0) break; n += k; if (n > 16000) break; }
    r.ms = (int)sw.ElapsedMilliseconds;
    string txt = Encoding.UTF8.GetString(buf, 0, n), low = txt.ToLowerInvariant();
    int status = txt.StartsWith("HTTP/") && txt.Length > 12 && int.TryParse(txt.Substring(9, 3), out int st) ? st : 0;
    bool region = low.Contains("unavailable-in-region") || low.Contains("unavailable in your region") || low.Contains("request not allowed")
     || low.Contains("region_unavailable") || low.Contains("x-claude-error-code: region_unavailable") || low.Contains("ip_not_in_allowed_range")
     || low.Contains("user location is not supported") || low.Contains("unsupported_country") || low.Contains("not available in your country")
     || (status == 403 && low.Contains("unable to load site") && low.Contains("using a vpn"));   // OpenAI's geo page for chatgpt.com
    if (region) { r.verdict = "region"; r.detail = "server refuses this region (HTTP " + status + ")"; }
    else if (status == 0) { r.verdict = "error"; r.detail = "no HTTP answer"; }
    else { r.verdict = "works"; r.detail = "HTTP " + status + " in " + r.ms + " ms"; }
   } catch (AuthenticationException) { r.verdict = "blocked"; r.detail = "TLS certificate is wrong (traffic is intercepted)"; }
   catch (OperationCanceledException) { r.verdict = "blocked"; r.detail = "connection hangs (DPI or dead proxy)"; }
   catch (Exception ex) { r.verdict = "blocked"; r.detail = (ex.InnerException ?? ex).Message.Split('\n')[0]; }
   if (r.ms < 0) r.ms = (int)sw.ElapsedMilliseconds;
   return r;
  }

  // ----- resolvers -----
  public static Func<string, Task<List<IPAddress>>> PlainDns(string server) => async host => {
   using var udp = new UdpClient(AddressFamily.InterNetwork);
   var q = Query(host);
   using var cts = new CancellationTokenSource(3000);
   await udp.SendAsync(q, new IPEndPoint(IPAddress.Parse(server), 53), cts.Token);
   var res = await udp.ReceiveAsync(cts.Token);
   return Parse(res.Buffer);
  };

  // DoH to a bridge profile: connect to its pinned server with the template's host name (same path the bridge uses)
  public static Func<string, Task<List<IPAddress>>> Doh(string template, string[] pins) => async host => {
   var u = new Uri(template);
   string b64 = Convert.ToBase64String(Query(host)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
   var h = new System.Net.Http.SocketsHttpHandler { UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(5) };
   var pin = pins?.Select(p => IPAddress.TryParse(p, out var a) ? a : null).FirstOrDefault(a => a != null);
   if (pin != null) h.ConnectCallback = async (ctx, token) => {
    var s = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
    try { await s.ConnectAsync(new IPEndPoint(pin, ctx.DnsEndPoint.Port), token); return new NetworkStream(s, true); } catch { s.Dispose(); throw; }
   };
   using var c = new System.Net.Http.HttpClient(h) { Timeout = TimeSpan.FromSeconds(7) };
   using var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, template + (template.Contains('?') ? "&" : "?") + "dns=" + b64);
   req.Headers.Accept.ParseAdd("application/dns-message");
   using var resp = await c.SendAsync(req);
   return Parse(await resp.Content.ReadAsByteArrayAsync());
  };

  static byte[] Query(string name) {
   var q = new List<byte> { (byte)Random.Shared.Next(256), (byte)Random.Shared.Next(256), 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
   foreach (var l in name.Split('.')) { q.Add((byte)l.Length); q.AddRange(Encoding.ASCII.GetBytes(l)); }
   q.AddRange(new byte[] { 0, 0, 1, 0, 1 });
   return q.ToArray();
  }
  static List<IPAddress> Parse(byte[] b) {
   var ips = new List<IPAddress>();
   if (b == null || b.Length < 12) return ips;
   int an = (b[6] << 8) | b[7], p = Skip(b, 12) + 4;
   for (int i = 0; i < an && p + 10 <= b.Length; i++) {
    p = Skip(b, p);
    int type = (b[p] << 8) | b[p + 1], len = (b[p + 8] << 8) | b[p + 9]; p += 10;
    if (type == 1 && len == 4 && p + 4 <= b.Length) ips.Add(new IPAddress(new[] { b[p], b[p + 1], b[p + 2], b[p + 3] }));
    p += len;
   }
   return ips;
  }
  static int Skip(byte[] b, int p) { while (p < b.Length) { int l = b[p]; if (l == 0) return p + 1; if ((l & 0xC0) == 0xC0) return p + 2; p += l + 1; } return p; }
 }
}
