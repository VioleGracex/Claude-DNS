using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace AntigravityGeminiDns {
 // Windows adapter IPv4 DNS (the "Preferred / Alternate DNS server" boxes): read without admin, change through the elevated helper.
 internal static class AdapterDns {
  public sealed class Adapter {
   public int index { get; set; }
   public string id { get; set; } = "";
   public string name { get; set; } = "";
   public string desc { get; set; } = "";
   public string kind { get; set; } = "";
   public bool up { get; set; }
   public bool primary { get; set; }       // has a default gateway (carries internet traffic)
   public bool dhcp { get; set; }          // DNS obtained automatically
   public string[] dns { get; set; } = Array.Empty<string>();
   public string gateway { get; set; } = "";
  }

  public sealed record Preset(string Id, string Name, string Primary, string Alternate, string Kind, string Note);

  public static readonly Preset[] Builtin = {
   new("auto", "Automatic (router / DHCP)", "", "", "auto", "Windows default. Uses whatever your router or provider hands out."),
   new("cloudflare", "Cloudflare", "1.1.1.1", "1.0.0.1", "fast", "Fast, private, no filtering. Does not unblock geo-restricted AI services."),
   new("google", "Google", "8.8.8.8", "8.8.4.4", "fast", "Reliable worldwide. No filtering, no geo unblock."),
   new("quad9", "Quad9", "9.9.9.9", "149.112.112.112", "secure", "Blocks known malware domains."),
   new("adguard", "AdGuard", "94.140.14.14", "94.140.15.15", "secure", "Blocks ads and trackers for every app."),
   new("yandex", "Yandex", "77.88.8.8", "77.88.8.1", "fast", "Fast inside Russia/CIS. No geo unblock."),
   new("comss", "Comss", "212.109.195.93", "", "fast", "Checked 2026-12-08: answers Claude and Google with their real addresses, so it does NOT unblock Claude or Antigravity."),
   new("xbox", "Xbox-DNS", "111.88.96.50", "111.88.96.51", "fast", "Checked 2026-12-08: blocks Claude (answers 0.0.0.0) and gives Google real addresses. Games only."),
   // Plain-DNS addresses of AI DNS's own bridge resolvers (answered port 53 when checked 2026-12-08). Same smart answers as the bridge, but for every app,
   // and unencrypted: a provider can see or rewrite plain DNS, so the bridge (DoH) stays the safer choice.
   new("luma", "Dagami Luma (smart DNS)", "91.218.247.249", "178.18.158.197", "smart", "Same server as the luma.dagami.ru bridge profile; alternate is Bezmezhau Sync. Unblocks Claude and Antigravity/Gemini."),
   new("bezmezhau", "Bezmezhau (smart DNS)", "178.18.158.197", "31.58.216.201", "smart", "Same servers as the sync.bezmezhau.com / dns.bezmezhau.com bridge profiles."),
   new("geohide", "GeoHide (smart DNS)", "193.233.112.88", "143.20.64.192", "smart", "Same servers as the geohide.ru bridge profiles. ChatGPT, Claude, Gemini, Grok."),
   new("pereval", "Pereval (smart DNS)", "153.80.200.170", "", "smart", "Same server as the free.pereval.top bridge profile."),
   new("webshift", "WebShift (smart DNS)", "31.31.207.68", "", "smart", "Same server as the d.webshiftvpn.ru bridge profile."),
   new("wlrus", "WLRus (smart DNS)", "95.85.240.254", "138.124.254.134", "smart", "Same servers as the dns.wlrus.cfd bridge profile."),
   new("geodema", "Geodema (smart DNS, Claude only)", "2.27.169.10", "2.27.169.11", "smart", "Same servers as the dns.geodema.love bridge profile. Free tier unblocks Claude only; Google/Gemini get their real (region-blocked) addresses."),
   new("magic", "MagicDNS (smart DNS)", "217.144.190.216", "109.120.187.249", "smart", "Same servers as the api.magicinfo.art bridge profile. Checked 2026-12-09: these addresses answer only encrypted DNS (DoH), not plain port 53, on some networks; if the test says \"no answer\", use the api.magicinfo.art bridge profile instead."),
  };

  // bridge profile id -> plain-DNS preset with the same servers
  public static Preset ForProfile(string profileId) {
   string id = (profileId ?? "").ToLowerInvariant();
   string key = id == "luma.dagami.ru" ? "luma" : id.Contains("bezmezhau") ? "bezmezhau" : id.Contains("geohide") && !id.StartsWith("us.") ? "geohide"
    : id == "free.pereval.top" ? "pereval" : id == "d.webshiftvpn.ru" ? "webshift" : id == "dns.wlrus.cfd" ? "wlrus" : id == "dns.geodema.love" ? "geodema" : id == "api.magicinfo.art" ? "magic" : "";
   return key == "" ? null : Builtin.FirstOrDefault(p => p.Id == key);
  }

  public static List<Adapter> List() {
   var list = new List<Adapter>();
   foreach (var ni in NetworkInterface.GetAllNetworkInterfaces()) {
    if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
    IPInterfaceProperties p; IPv4InterfaceProperties v4;
    try { p = ni.GetIPProperties(); v4 = p.GetIPv4Properties(); } catch { continue; }
    if (v4 == null) continue;
    var a = new Adapter {
     index = v4.Index, id = ni.Id, name = ni.Name, desc = ni.Description, up = ni.OperationalStatus == OperationalStatus.Up,
     kind = ni.NetworkInterfaceType switch { NetworkInterfaceType.Wireless80211 => "Wi-Fi", NetworkInterfaceType.Ethernet => "Ethernet", _ => ni.NetworkInterfaceType.ToString() },
     dns = p.DnsAddresses.Where(x => x.AddressFamily == AddressFamily.InterNetwork).Select(x => x.ToString()).ToArray(),
     gateway = p.GatewayAddresses.Select(g => g.Address).FirstOrDefault(g => g.AddressFamily == AddressFamily.InterNetwork && !g.Equals(IPAddress.Any))?.ToString() ?? "",
    };
    a.primary = a.up && a.gateway.Length > 0;
    a.dhcp = string.IsNullOrWhiteSpace(StaticNameServer(ni.Id));
    if (!a.up && a.dns.Length == 0 && a.kind != "Wi-Fi" && a.kind != "Ethernet") continue;
    list.Add(a);
   }
   return list.OrderByDescending(a => a.primary).ThenByDescending(a => a.up).ThenBy(a => a.name).ToList();
  }

  // What the provider/router hands out (DHCP), even when a static DNS (e.g. a smart DNS) is typed into the adapter.
  // Falls back to the router itself, which forwards to the provider. Used for "Automatic" direct apps.
  public static (string[] Servers, string Source) ProviderDns() {
   foreach (var a in List().Where(x => x.primary)) {
    try {
     using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\" + a.id);
     var d = ((k?.GetValue("DhcpNameServer") as string) ?? "").Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries).Where(ValidIp).Distinct().Take(2).ToArray();
     if (d.Length > 0) return (d, a.name);
    } catch { }
    if (ValidIp(a.gateway)) return (new[] { a.gateway }, a.name + " router");
   }
   return (Array.Empty<string>(), "");
  }

  static string StaticNameServer(string id) {
   try {
    using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\" + id);
    return k?.GetValue("NameServer") as string ?? "";
   } catch { return ""; }
  }

  public static bool ValidIp(string s) => s != null && System.Text.RegularExpressions.Regex.IsMatch(s, @"^((25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.){3}(25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)$") && s != "0.0.0.0" && s != "255.255.255.255";

  // ---------- elevated: netsh by interface index ----------
  public static (bool, string) ElevatedSet(string idx, string primary, string alternate) {
   if (!int.TryParse(idx, out int index) || index <= 0) return (false, "Bad adapter index");
   bool auto = primary == "dhcp";
   if (!auto && !ValidIp(primary)) return (false, "Bad preferred DNS address");
   if (!auto && alternate.Length > 0 && !ValidIp(alternate)) return (false, "Bad alternate DNS address");
   string r = auto
    ? Netsh($"interface ipv4 set dnsservers name={index} source=dhcp")
    : Netsh($"interface ipv4 set dnsservers name={index} source=static address={primary} register=primary validate=no");
   if (r != null) return (false, r);
   if (!auto && alternate.Length > 0) { r = Netsh($"interface ipv4 add dnsservers name={index} address={alternate} index=2 validate=no"); if (r != null) return (false, r); }
   Netsh("interface ip delete arpcache");
   try { using var f = Process.Start(new ProcessStartInfo("ipconfig", "/flushdns") { CreateNoWindow = true, UseShellExecute = false }); f?.WaitForExit(5000); } catch { }
   return (true, auto ? "DNS set to automatic" : $"DNS set to {primary}" + (alternate.Length > 0 ? " / " + alternate : ""));
  }

  static string Netsh(string args) {
   try {
    var psi = new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, "netsh.exe"), args) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    using var p = Process.Start(psi);
    string o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
    p.WaitForExit(15000);
    return p.ExitCode == 0 ? null : ("netsh: " + o.Trim());
   } catch (Exception ex) { return ex.Message; }
  }

  // ---------- test: plain UDP DNS queries straight to the server ----------
  public sealed class TestResult {
   public string server { get; set; } = "";
   public int answered { get; set; }
   public int total { get; set; }
   public int ms { get; set; } = -1;
   public int bogus { get; set; }          // 0.0.0.0 / 127.x / private answers (blocked or hijacked)
   public List<string> failed { get; set; } = new();
  }

  public static readonly string[] TestDomains = { "google.com", "youtube.com", "cloudflare.com", "chatgpt.com", "claude.ai", "gemini.google.com" };

  public static async Task<TestResult> TestAsync(string server, CancellationToken ct) {
   var r = new TestResult { server = server, total = TestDomains.Length };
   if (!ValidIp(server)) return r;
   var times = new List<int>();
   var tasks = TestDomains.Select(async d => {
    var sw = Stopwatch.StartNew();
    var ips = await QueryA(server, d, ct);
    return (d, ips, (int)sw.ElapsedMilliseconds);
   }).ToArray();
   foreach (var (d, ips, ms) in await Task.WhenAll(tasks)) {
    if (ips == null) { r.failed.Add(d); continue; }
    r.answered++; times.Add(ms);
    if (ips.Count == 0 || ips.Any(Bogus)) { r.bogus++; r.failed.Add(d + " (blocked)"); }
   }
   if (times.Count > 0) r.ms = (int)times.OrderBy(x => x).ElementAt(times.Count / 2);
   return r;
  }

  internal static bool Bogus(IPAddress ip) {
   var b = ip.GetAddressBytes();
   return b[0] == 0 || b[0] == 127 || b[0] == 10 || (b[0] == 192 && b[1] == 168) || (b[0] == 172 && b[1] >= 16 && b[1] < 32);
  }

  // null = no answer; empty list = answered without A records
  internal static async Task<List<IPAddress>> QueryA(string server, string name, CancellationToken ct) {
   try {
    using var udp = new UdpClient(AddressFamily.InterNetwork);
    var id = (ushort)Random.Shared.Next(1, 65535);
    var q = new List<byte> { (byte)(id >> 8), (byte)id, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
    foreach (var label in name.Split('.')) { q.Add((byte)label.Length); q.AddRange(System.Text.Encoding.ASCII.GetBytes(label)); }
    q.AddRange(new byte[] { 0, 0, 1, 0, 1 });
    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
    cts.CancelAfter(2500);
    for (int attempt = 0; attempt < 2; attempt++) {
     await udp.SendAsync(q.ToArray(), new IPEndPoint(IPAddress.Parse(server), 53), cts.Token);
     try {
      using var once = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
      once.CancelAfter(1200);
      var res = await udp.ReceiveAsync(once.Token);
      var b = res.Buffer;
      if (b.Length < 12 || b[0] != (byte)(id >> 8) || b[1] != (byte)id) continue;
      int an = (b[6] << 8) | b[7], pos = 12;
      pos = Skip(b, pos) + 4;
      var ips = new List<IPAddress>();
      for (int i = 0; i < an && pos + 10 <= b.Length; i++) {
       pos = Skip(b, pos);
       int type = (b[pos] << 8) | b[pos + 1], len = (b[pos + 8] << 8) | b[pos + 9];
       pos += 10;
       if (type == 1 && len == 4 && pos + 4 <= b.Length) ips.Add(new IPAddress(new[] { b[pos], b[pos + 1], b[pos + 2], b[pos + 3] }));
       pos += len;
      }
      return ips;
     } catch (OperationCanceledException) when (!cts.IsCancellationRequested) { }
    }
    return null;
   } catch { return null; }
  }

  static int Skip(byte[] b, int pos) {
   while (pos < b.Length) {
    int l = b[pos];
    if (l == 0) return pos + 1;
    if ((l & 0xC0) == 0xC0) return pos + 2;
    pos += l + 1;
   }
   return pos;
  }
 }
}
