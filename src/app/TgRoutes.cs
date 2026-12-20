// Telegram route latency: times the TCP connect and TLS handshake of every route tg-ws-proxy can use,
// so "works sometimes / only messages / slow" has a number. Direct WebSocket covers DC2/DC4 only; DC1/3/5
// and much media depend on the Cloudflare domains (and the optional Worker), which networks block or throttle.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 public sealed class TgRouteRow {
  public string route { get; set; } = "";   // shown name
  public string kind { get; set; } = "";    // direct | cloudflare | worker
  public string usedFor { get; set; } = "";
  public string host { get; set; } = "";
  public int tcpMs { get; set; } = -1;
  public int tlsMs { get; set; } = -1;
  public bool ok { get; set; }
  public string error { get; set; } = "";
 }
 public sealed class TgRouteReport {
  public string time { get; set; } = "";
  public List<TgRouteRow> rows { get; set; } = new();
  public string verdict { get; set; } = "";
  public string tone { get; set; } = "muted";
 }

 public static class TgRoutes {
  const string DirectIp = "149.154.167.220";   // same --dc-ip tier TgProxyManager passes
  static readonly string[] FallbackCf = { "pclead.co.uk", "offshor.co.uk", "cakeisalie.co.uk", "noskomnadzor.co.uk", "lovetrue.co.uk", "sorokdva.co.uk" };
  const int MaxCf = 6, TimeoutMs = 5000;

  // CF domains the engine printed at startup: "    pclead.co.uk (kws{N}.pclead.co.uk subdomains)"
  internal static List<string> CfDomainsFromLog(IEnumerable<string> log) {
   var list = new List<string>();
   foreach (var l in log ?? Array.Empty<string>()) {
    var m = Regex.Match(l, @"\s([a-z0-9][a-z0-9.\-]+\.[a-z]{2,})\s+\(kws\{N\}\.", RegexOptions.IgnoreCase);
    if (m.Success && !list.Contains(m.Groups[1].Value, StringComparer.OrdinalIgnoreCase)) list.Add(m.Groups[1].Value.ToLowerInvariant());
   }
   return list;
  }

  public static async Task<TgRouteReport> ProbeAsync(IEnumerable<string> engineLog, string worker, CancellationToken ct) {
   var cf = CfDomainsFromLog(engineLog);
   if (cf.Count == 0) cf.AddRange(FallbackCf);
   var jobs = new List<(TgRouteRow Row, string ConnectHost, string Sni)> {
    (new TgRouteRow { route = "Direct · DC2", kind = "direct", usedFor = "Chats and media on DC2", host = DirectIp }, DirectIp, "kws2.web.telegram.org"),
    (new TgRouteRow { route = "Direct · DC4", kind = "direct", usedFor = "Chats and media on DC4", host = DirectIp }, DirectIp, "kws4.web.telegram.org"),
   };
   foreach (var d in cf.Take(MaxCf)) {
    string h = "kws1." + d;
    jobs.Add((new TgRouteRow { route = "Cloudflare · " + d, kind = "cloudflare", usedFor = "DC1/3/5, fallback for all", host = h }, h, h));
   }
   if (!string.IsNullOrWhiteSpace(worker))
    jobs.Add((new TgRouteRow { route = "Worker · " + worker, kind = "worker", usedFor = "Your private route", host = worker }, worker, worker));

   await Task.WhenAll(jobs.Select(j => ProbeBestOfTwo(j.Row, j.ConnectHost, j.Sni, ct)));
   var rep = new TgRouteReport { time = DateTime.Now.ToString("HH:mm:ss"), rows = jobs.Select(j => j.Row).ToList() };
   (rep.verdict, rep.tone) = Verdict(rep.rows);
   return rep;
  }

  static async Task ProbeBestOfTwo(TgRouteRow row, string host, string sni, CancellationToken ct) {
   for (int i = 0; i < 2; i++) {
    var r = await ProbeOnce(host, sni, ct);
    if (r.ok && (!row.ok || r.tls < row.tlsMs)) { row.ok = true; row.tcpMs = r.tcp; row.tlsMs = r.tls; row.error = ""; }
    else if (!row.ok) { row.tcpMs = r.tcp; row.error = r.err; }
   }
  }

  static async Task<(bool ok, int tcp, int tls, string err)> ProbeOnce(string host, string sni, CancellationToken ct) {
   int tcp = -1;
   using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
   cts.CancelAfter(TimeoutMs);
   try {
    IPAddress ip;
    if (!IPAddress.TryParse(host, out ip)) {
     IPAddress[] addrs;
     try { addrs = await Dns.GetHostAddressesAsync(host, cts.Token); } catch { return (false, -1, -1, "DNS failed"); }
     ip = addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addrs.FirstOrDefault();
     if (ip == null) return (false, -1, -1, "DNS failed");
    }
    using var sock = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
    var sw = Stopwatch.StartNew();
    try { await sock.ConnectAsync(new IPEndPoint(ip, 443), cts.Token); }
    catch (OperationCanceledException) { return (false, -1, -1, "TCP timeout"); }
    catch (SocketException ex) { return (false, -1, -1, ex.SocketErrorCode == SocketError.ConnectionRefused ? "TCP refused" : "TCP " + ex.SocketErrorCode); }
    tcp = (int)sw.ElapsedMilliseconds;
    using var ns = new NetworkStream(sock, true);
    // timing only: no data is sent, so accept whatever certificate comes back (a MITM shows up as a TLS failure elsewhere)
    using var ssl = new SslStream(ns, false, (_, __, ___, ____) => true);
    sw.Restart();
    try {
     await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = sni, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 }, cts.Token);
    } catch (OperationCanceledException) { return (false, tcp, -1, "TLS timeout (SNI blocked?)"); }
    catch (Exception) { return (false, tcp, -1, "TLS reset (DPI)"); }
    return (true, tcp, (int)sw.ElapsedMilliseconds + tcp, "");
   } catch (OperationCanceledException) { return (false, tcp, -1, "Timeout"); }
   catch (Exception ex) { return (false, tcp, -1, ex.Message); }
  }

  internal static (string, string) Verdict(List<TgRouteRow> rows) {
   var direct = rows.Where(r => r.kind == "direct").ToList();
   var cf = rows.Where(r => r.kind != "direct").ToList();
   int dOk = direct.Count(r => r.ok), cOk = cf.Count(r => r.ok);
   int dBest = direct.Where(r => r.ok).Select(r => r.tlsMs).DefaultIfEmpty(-1).Min();
   int cBest = cf.Where(r => r.ok).Select(r => r.tlsMs).DefaultIfEmpty(-1).Min();
   if (dOk == 0 && cOk == 0) return ("No route reaches Telegram — the proxy cannot work on this network right now. Use a VPN, or set your own Cloudflare Worker.", "warn");
   if (cOk == 0) return ($"Direct DC2/DC4 works ({dBest} ms), every Cloudflare route fails: chats on DC2/DC4 are fine, but accounts and media on DC1/3/5 stall. Try Port-80 fallback or your own Worker.", "warn");
   if (dOk == 0) return ($"Direct route blocked, Cloudflare works ({cBest} ms): everything goes the slow way. Expect delays on media.", "warn");
   int worst = rows.Where(r => r.ok).Max(r => r.tlsMs);
   if (cf.Count > cOk) return ($"Direct {dBest} ms · Cloudflare {cBest} ms · {cf.Count - cOk} of {cf.Count} Cloudflare routes fail — the proxy skips them, but a first try on a dead one adds a delay.", "info");
   return (worst > 600 ? $"All routes work but some are slow (up to {worst} ms)." : $"All routes work · direct {dBest} ms · Cloudflare {cBest} ms.", worst > 600 ? "info" : "good");
  }
 }
}
