// "Who uses which port": every listening TCP port and bound UDP port with its process, plus packet filters
// (zapret/GoodbyeDPI use WinDivert and hold no port). Read through GetExtendedTcpTable/UdpTable, not netstat,
// whose output is localized. No admin needed; process paths of SYSTEM services may stay hidden.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;

namespace AntigravityGeminiDns {
 public sealed class PortRow {
  public string proto { get; set; } = "";
  public int port { get; set; }
  public string bind { get; set; } = "";     // localhost | all | address
  public int pid { get; set; }
  public string process { get; set; } = "";
  public string label { get; set; } = "";    // what it is, when known
  public string group { get; set; } = "";    // ours | proxy | dns | windows | other
 }
 public sealed class PortReport {
  public string time { get; set; } = "";
  public List<PortRow> rows { get; set; } = new();
  public List<string> filters { get; set; } = new();   // packet filters running (no port)
 }

 public static class PortUsage {
  [DllImport("iphlpapi.dll", SetLastError = true)] static extern uint GetExtendedTcpTable(IntPtr tbl, ref int size, bool sort, int af, int cls, uint reserved);
  [DllImport("iphlpapi.dll", SetLastError = true)] static extern uint GetExtendedUdpTable(IntPtr tbl, ref int size, bool sort, int af, int cls, uint reserved);
  const int AF_INET = 2, AF_INET6 = 23, TCP_TABLE_OWNER_PID_LISTENER = 3, UDP_TABLE_OWNER_PID = 1;

  // well-known ports of the tools people run next to AI DNS
  static readonly Dictionary<int, string> KnownPorts = new() {
   [53] = "DNS", [1080] = "SOCKS proxy", [1443] = "Telegram MTProto proxy (default)", [2080] = "sing-box / Hiddify / NekoRay",
   [2081] = "sing-box / NekoRay (HTTP)", [7890] = "Clash / Mihomo", [7891] = "Clash (SOCKS)", [7897] = "Clash Verge",
   [10808] = "v2rayN (SOCKS)", [10809] = "v2rayN (HTTP)", [10810] = "v2rayN", [12334] = "Hiddify", [8080] = "HTTP proxy",
   [8888] = "HTTP proxy", [9050] = "Tor", [9150] = "Tor Browser", [41641] = "Tailscale", [51820] = "WireGuard",
  };
  static readonly Dictionary<string, string> KnownProcs = new(StringComparer.OrdinalIgnoreCase) {
   ["tg-ws-proxy"] = "Telegram proxy", ["tg-ws-proxy-rs"] = "Telegram proxy", ["NetZapret"] = "NetZapret", ["v2rayN"] = "v2rayN",
   ["xray"] = "Xray core", ["v2ray"] = "V2Ray core", ["sing-box"] = "sing-box", ["mihomo"] = "Mihomo (Clash)", ["clash"] = "Clash",
   ["clash-verge"] = "Clash Verge", ["verge-mihomo"] = "Clash Verge", ["Hiddify"] = "Hiddify", ["HiddifyCli"] = "Hiddify",
   ["nekoray"] = "NekoRay", ["nekobox"] = "NekoBox", ["Happ"] = "Happ", ["tor"] = "Tor", ["AmneziaVPN"] = "AmneziaVPN",
   ["AmneziaVPN-service"] = "AmneziaVPN", ["tailscaled"] = "Tailscale", ["wireguard"] = "WireGuard", ["dnscrypt-proxy"] = "dnscrypt-proxy",
   ["AdGuardHome"] = "AdGuard Home", ["AdGuard"] = "AdGuard", ["Telegram"] = "Telegram Desktop", ["Discord"] = "Discord",
  };
  static readonly HashSet<string> WindowsProcs = new(StringComparer.OrdinalIgnoreCase) {
   "System", "svchost", "lsass", "wininit", "services", "spoolsv", "Idle", "smss", "csrss", "winlogon", "System Idle Process", "MsMpEng", "SearchHost", "msedgewebview2",
  };

  public static PortReport Scan(int ourTgPort) {
   var rep = new PortReport { time = DateTime.Now.ToString("HH:mm:ss") };
   var raw = new List<(string proto, IPAddress addr, int port, int pid)>();
   raw.AddRange(Tcp(AF_INET)); raw.AddRange(Tcp(AF_INET6)); raw.AddRange(Udp(AF_INET)); raw.AddRange(Udp(AF_INET6));
   var names = new Dictionary<int, string>();
   string Name(int pid) {
    if (names.TryGetValue(pid, out var n)) return n;
    try { n = pid == 0 ? "Idle" : pid == 4 ? "System" : Process.GetProcessById(pid).ProcessName; } catch { n = "pid " + pid; }
    return names[pid] = n;
   }
   int self = Environment.ProcessId;
   // one row per proto+port+pid (v4 and v6 binds of the same listener collapse)
   foreach (var g in raw.GroupBy(r => (r.proto, r.port, r.pid))) {
    var binds = g.Select(x => x.addr).ToList();
    string bind = binds.Any(a => a.Equals(IPAddress.Any) || a.Equals(IPAddress.IPv6Any)) ? "all"
     : binds.All(IPAddress.IsLoopback) ? "localhost" : string.Join(", ", binds.Select(a => a.ToString()).Distinct());
    string proc = Name(g.Key.pid);
    var row = new PortRow { proto = g.Key.proto, port = g.Key.port, pid = g.Key.pid, process = proc, bind = bind };
    KnownProcs.TryGetValue(proc, out var procLabel);
    KnownPorts.TryGetValue(g.Key.port, out var portLabel);
    if (g.Key.pid == self || proc.StartsWith("AiDns", StringComparison.OrdinalIgnoreCase)) { row.group = "ours"; row.label = "AI DNS"; }
    else if (proc.StartsWith("tg-ws-proxy", StringComparison.OrdinalIgnoreCase)) {
     row.group = "ours"; row.label = g.Key.port == ourTgPort ? "AI DNS Telegram proxy" : "Telegram proxy (another copy — NetZapret?)";
     if (g.Key.port != ourTgPort) row.group = "proxy";
    }
    else if (procLabel != null) { row.group = "proxy"; row.label = procLabel + (portLabel != null && g.Key.port != 53 ? " · " + portLabel : ""); }
    else if (g.Key.port == 53) { row.group = "dns"; row.label = WindowsProcs.Contains(proc) ? "Windows DNS service" : "Local DNS server"; }
    else if (WindowsProcs.Contains(proc)) { row.group = "windows"; row.label = portLabel ?? "Windows"; }
    else { row.group = "other"; row.label = portLabel ?? ""; }
    rep.rows.Add(row);
   }
   // drop UDP ephemeral client sockets of browsers/Windows (noise); keep anything known or listening
   rep.rows = rep.rows
    .Where(r => r.proto == "TCP" || r.port < 49152 || r.group == "ours" || r.group == "proxy")
    .OrderBy(r => r.group switch { "ours" => 0, "proxy" => 1, "dns" => 2, "other" => 3, _ => 4 })
    .ThenBy(r => r.port).ThenBy(r => r.proto).ToList();

   foreach (var (exe, label) in new[] { ("winws2", "zapret 2 (winws2)"), ("winws", "zapret (winws)"), ("goodbyedpi", "GoodbyeDPI"), ("NetZapret", "NetZapret") }) {
    foreach (var p in SafeProcs(exe)) rep.filters.Add($"{label} · pid {p}");
   }
   return rep;
  }

  // who holds a TCP port right now (for the Telegram Port field); null when free
  public static PortRow Holder(int port) {
   try { return Scan(-1).rows.FirstOrDefault(r => r.proto == "TCP" && r.port == port); } catch { return null; }
  }

  static IEnumerable<int> SafeProcs(string name) {
   Process[] ps; try { ps = Process.GetProcessesByName(name); } catch { yield break; }
   foreach (var p in ps) { int id; try { id = p.Id; } catch { continue; } finally { p.Dispose(); } yield return id; }
  }

  static int Port(uint netOrder) => (int)(((netOrder & 0xFF) << 8) | ((netOrder >> 8) & 0xFF));

  static List<(string, IPAddress, int, int)> Tcp(int af) => Table(af, true);
  static List<(string, IPAddress, int, int)> Udp(int af) => Table(af, false);

  static List<(string, IPAddress, int, int)> Table(int af, bool tcp) {
   var list = new List<(string, IPAddress, int, int)>();
   int size = 0;
   uint Call(IntPtr p) => tcp ? GetExtendedTcpTable(p, ref size, false, af, TCP_TABLE_OWNER_PID_LISTENER, 0) : GetExtendedUdpTable(p, ref size, false, af, UDP_TABLE_OWNER_PID, 0);
   Call(IntPtr.Zero);
   if (size <= 0) return list;
   IntPtr buf = Marshal.AllocHGlobal(size + 4096); size += 4096;
   try {
    if (Call(buf) != 0) return list;
    int n = Marshal.ReadInt32(buf);
    // row layouts: TCP v4 {state,localAddr,localPort,remoteAddr,remotePort,pid}=24; UDP v4 {localAddr,localPort,pid}=12
    // TCP v6 {localAddr[16],scope,localPort,remoteAddr[16],scope,remotePort,state,pid}=56; UDP v6 {localAddr[16],scope,localPort,pid}=28
    int rowSize = af == AF_INET ? (tcp ? 24 : 12) : (tcp ? 56 : 28);
    IntPtr row = buf + 4;
    for (int i = 0; i < n; i++, row += rowSize) {
     IPAddress addr; int port, pid;
     if (af == AF_INET) {
      int o = tcp ? 4 : 0;
      addr = new IPAddress(BitConverter.GetBytes(Marshal.ReadInt32(row + o)));
      port = Port((uint)Marshal.ReadInt32(row + o + 4));
      pid = Marshal.ReadInt32(row + (tcp ? 20 : 8));
     } else {
      var b = new byte[16]; Marshal.Copy(row, b, 0, 16);
      addr = new IPAddress(b);
      port = Port((uint)Marshal.ReadInt32(row + 20));
      pid = Marshal.ReadInt32(row + (tcp ? 52 : 24));
     }
     list.Add((tcp ? "TCP" : "UDP", addr, port, pid));
    }
   } finally { Marshal.FreeHGlobal(buf); }
   return list;
  }
 }
}
