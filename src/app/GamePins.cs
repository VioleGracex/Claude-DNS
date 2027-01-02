// Game server addresses in the Windows hosts file: one name = one chosen IPv4 address, for the whole PC.
// Every line AI DNS writes carries its own tag, so undoing takes out exactly those lines and leaves the rest byte for byte.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 internal static class GamePins {
  public const string Tag = "# AIDNS_GAME";
  public const int MaxPins = 200;

  // ---------- names games are known to use (each one answered in public DNS on 2026-12-27) ----------
  static readonly string[] Riot = { "auth.riotgames.com", "entitlements.auth.riotgames.com", "clientconfig.rpg.riotgames.com", "sieve.services.riotcdn.net", "riot-client.secure.dyn.riotcdn.net", "ks-foundation.secure.dyn.riotcdn.net" };
  static readonly string[] Hoyo = { "sg-public-api.hoyoverse.com", "sg-hyp-api.hoyoverse.com" };
  static readonly string[] Epic = { "account-public-service-prod.ol.epicgames.com", "launcher-public-service-prod06.ol.epicgames.com", "api.epicgames.dev" };
  static readonly string[] EpicDownloads = { "egdownload.fastly-edge.com", "epicgames-download1.akamaized.net", "egs-cloudfront-chunks.epicgamescdn.com" };   // what the launcher's own log names
  // a public file on a download server: there the address is chosen by real download speed, not by ping
  internal static string SpeedFile(string host) => EpicDownloads.Contains(host) || host is "download.epicgames.com" or "fastly-download.epicgames.com" or "cloudflare.epicgamescdn.com" ? "/Builds/UnrealEngineLauncher/Installers/Win32/EpicInstaller-15.17.1.msi" : "";
  static readonly (string Name, string Source, string[] Hosts)[] Known = {
   ("league of legends|teamfight", "", Riot.Concat(new[] { "lol.secure.dyn.riotcdn.net", "lol.dyn.riotcdn.net", "euw-red.lol.sgp.pvp.net", "ru-red.lol.sgp.pvp.net" }).ToArray()),
   ("^valorant", "", Riot.Concat(new[] { "valorant.secure.dyn.riotcdn.net", "valorant.dyn.riotcdn.net", "glz-eu-1.eu.a.pvp.net", "pd.eu.a.pvp.net", "shared.eu.a.pvp.net" }).ToArray()),
   ("legends of runeterra", "", Riot.Append("bacon.secure.dyn.riotcdn.net").ToArray()),
   ("genshin", "", Hoyo.Concat(new[] { "dispatchosglobal.yuanshen.com", "autopatchhk.yuanshen.com" }).ToArray()),
   ("star ?rail", "", Hoyo.Concat(new[] { "globaldp-prod-os01.starrails.com", "autopatchos.starrails.com", "hkrpg-launcher-static.hoyoverse.com" }).ToArray()),
   ("zenless", "", Hoyo.Append("globaldp-prod-os01.zenlesszonezero.com").ToArray()),
   ("rocket league", "", Epic.Concat(new[] { "api.rlpp.psynet.gg", "config.psynet.gg" }).ToArray()),
   ("apex legends", "", new[] { "accounts.ea.com", "gateway.ea.com", "signin.ea.com", "r5-crossplay.r5prod.stryder.respawn.com" }),
   ("minecraft", "", new[] { "sessionserver.mojang.com", "api.minecraftservices.com", "launchermeta.mojang.com", "piston-data.mojang.com", "resources.download.minecraft.net" }),
   ("roblox", "", new[] { "clientsettings.roblox.com", "assetdelivery.roblox.com", "setup.rbxcdn.com" }),
   ("wuthering", "", new[] { "prod-alicdn-gamestarter.kurogame.com", "hw-pcdownload-aws.aki-game.net", "aki-gm-resources-back.aki-game.net" }),
   ("helldivers", "", new[] { "api.live.prod.thehelldiversgame.com" }),
   ("tarkov", "", new[] { "prod.escapefromtarkov.com", "launcher.escapefromtarkov.com" }),
   ("warframe", "", new[] { "api.warframe.com", "content.warframe.com" }),
   ("war thunder", "", new[] { "yupmaster.gaijinent.com" }),
   ("albion", "", new[] { "live.albiononline.com" }),
   ("rainbow six", "", new[] { "public-ubiservices.ubi.com" }),
   ("endfield", "", new[] { "launcher.gryphline.com" }),
   ("", "Battle.net", new[] { "eu.actual.battle.net", "eu.version.battle.net", "eu.patch.battle.net", "oauth.battle.net", "account.battle.net", "level3.blizzard.com" }),
   ("", "Epic", EpicDownloads.Concat(Epic).ToArray()), ("", "EA", new[] { "accounts.ea.com", "gateway.ea.com", "signin.ea.com" }), ("", "Ubisoft", new[] { "public-ubiservices.ubi.com" }), ("", "Riot", Riot),
  };
  public static string[] KnownHosts(string name, string source) {
   foreach (var k in Known) if (k.Name != "" ? Regex.IsMatch(name ?? "", k.Name, RegexOptions.IgnoreCase) : k.Source == source) return k.Hosts;
   return Array.Empty<string>();
  }

  // ---------- what may be pinned ----------
  // Claude's names are guarded elsewhere and the Bridge's names must stay with the Bridge: a hosts line would override both.
  public static string Refuse(string host, string ip) {
   if (!DirectApps.ValidDomain(host)) return "Not a server name: " + host;
   if (AnthropicRoute.IsAnthropicName(host) || DirectApps.BridgeOwned(host)) return host + " belongs to the Bridge and cannot be pinned";
   if (!AdapterDns.ValidIp(ip)) return "Not an IP address: " + ip;
   var a = IPAddress.Parse(ip); byte b = a.GetAddressBytes()[0];
   if (b == 0 || b == 127 || b >= 224) return ip + " is not a server address";
   if (AppProbe.IsDirectAnthropicIp(a)) return ip + " belongs to Claude and cannot be pinned";
   return null;
  }
  // "host=ip,host=ip" for the elevated helper
  public static string ToArg(IReadOnlyDictionary<string, string> pins) => pins.Count == 0 ? "-" : string.Join(",", pins.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value));
  public static Dictionary<string, string> FromArg(string arg) {
   var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
   if (string.IsNullOrEmpty(arg)) throw new ArgumentException("no list of addresses");
   if (arg == "-") return d;
   foreach (var p in arg.Split(',')) {
    var f = p.Split('='); if (f.Length != 2) throw new ArgumentException("bad address list");
    string bad = Refuse(f[0], f[1]); if (bad != null) throw new ArgumentException(bad);
    d[f[0]] = f[1];
   }
   if (d.Count > MaxPins) throw new ArgumentException("too many addresses (at most " + MaxPins + ")");
   return d;
  }

  // ---------- the hosts text (pure; one char = one byte, so foreign text of any encoding survives) ----------
  const string Head = Tag + "S_BEGIN: chosen in AI DNS, Games page";
  static bool Ours(string line) => line.TrimEnd('\r', ' ', '\t').EndsWith(Tag, StringComparison.Ordinal) || line.StartsWith(Tag + "S_", StringComparison.Ordinal);
  static List<string> SplitLines(string text) {
   var l = new List<string>(); int at = 0;
   while (at < text.Length) { int n = text.IndexOf('\n', at); if (n < 0) n = text.Length - 1; l.Add(text.Substring(at, n - at + 1)); at = n + 1; }
   return l;
  }
  // text without our lines; Created = AI DNS made the file and nothing else is in it now
  internal static (string Text, bool Created) Strip(string text) {
   var sb = new StringBuilder(); bool created = false;
   foreach (var raw in SplitLines(text)) {
    string line = raw.TrimEnd('\n').TrimEnd('\r');
    if (!Ours(line)) { sb.Append(raw); continue; }
    if (line.StartsWith(Head, StringComparison.Ordinal)) {
     if (line.EndsWith("(new file)", StringComparison.Ordinal)) created = true;
     if (line.EndsWith("(no line end)", StringComparison.Ordinal)) { if (sb.Length > 0 && sb[^1] == '\n') sb.Length--; if (sb.Length > 0 && sb[^1] == '\r') sb.Length--; }
    }
   }
   return (sb.ToString(), created && string.IsNullOrWhiteSpace(sb.ToString()));
  }
  // old = null: there is no hosts file. Result null: the file should not exist.
  internal static string Compose(string old, IReadOnlyDictionary<string, string> pins) {
   bool created = old == null; string rest = "";
   if (old != null) { bool c; (rest, c) = Strip(old); created = c; }
   if (pins.Count == 0) return created ? null : rest;
   var other = Entries(rest).ToDictionary(x => x.Host, x => x.Ip, StringComparer.OrdinalIgnoreCase);
   var clash = pins.Keys.FirstOrDefault(other.ContainsKey);
   if (clash != null) throw new InvalidOperationException($"{clash} already has its own line in the hosts file ({other[clash]}). Remove that line first.");
   string nl = rest.Contains('\n') && !rest.Contains("\r\n") ? "\n" : "\r\n";
   bool open = rest.Length > 0 && !rest.EndsWith('\n');
   var sb = new StringBuilder(rest); if (open) sb.Append(nl);
   sb.Append(Head).Append(created ? " (new file)" : open ? " (no line end)" : "").Append(nl);
   foreach (var p in pins.OrderBy(p => p.Key, StringComparer.Ordinal)) sb.Append(p.Value).Append(' ').Append(p.Key).Append(' ').Append(Tag).Append(nl);
   return sb.Append(Tag).Append("S_END").Append(nl).ToString();
  }
  internal static List<(string Host, string Ip)> Entries(string text) {
   var l = new List<(string, string)>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   foreach (var raw in SplitLines(text)) {
    int h = raw.IndexOf('#'); var f = (h >= 0 ? raw.Substring(0, h) : raw).Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
    if (f.Length > 1 && IPAddress.TryParse(f[0], out _)) foreach (var n in f.Skip(1)) if (seen.Add(n)) l.Add((n.ToLowerInvariant(), f[0]));
   }
   return l;
  }
  // our pins in the file now
  public static Dictionary<string, string> Current(string path = null) {
   var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
   try { foreach (var line in SplitLines(ReadRaw(path ?? SiteDoctor.HostsPath) ?? "").Where(x => Ours(x.TrimEnd('\n')))) foreach (var (h, ip) in Entries(line)) d[h] = ip; } catch { }
   return d;
  }
  static string ReadRaw(string path) => File.Exists(path) ? Encoding.Latin1.GetString(File.ReadAllBytes(path)) : null;

  // ---------- elevated: AiDns.exe --zapret <id> gamehosts <host=ip,…|-> ----------
  public static (bool, string) ElevatedApply(string arg, bool flush = true) {
   var pins = FromArg(arg);
   Write(SiteDoctor.HostsPath, pins, Path.Combine(Zapret.DataDir, "hosts-before-games.bak"), HostsFile.HistoryDir);
   if (flush) FlushDns();
   return (true, pins.Count == 0 ? "Addresses removed from the hosts file" : $"{pins.Count} addresses are in the hosts file");
  }
  internal static void Write(string path, IReadOnlyDictionary<string, string> pins, string backup, string history = null) {
   string old = ReadRaw(path);
   if (old != null && (old.StartsWith("\u00ff\u00fe", StringComparison.Ordinal) || old.StartsWith("\u00fe\u00ff", StringComparison.Ordinal))) throw new InvalidOperationException("The hosts file is saved as UTF-16, which Windows does not read. Save it as plain text first.");
   string text = Compose(old, pins);
   if (text == old) return;
   if (old != null && backup != null && !old.Contains(Tag, StringComparison.Ordinal)) { try { File.WriteAllBytes(backup, Encoding.Latin1.GetBytes(old)); } catch { } }
   if (history != null) { try { HostsFile.Remember(path, history); } catch { } }
   HostsFile.Swap(path, text == null ? null : Encoding.Latin1.GetBytes(text));
  }
  public static void FlushDns() { try { using var f = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "ipconfig.exe"), "/flushdns") { CreateNoWindow = true, UseShellExecute = false }); f?.WaitForExit(5000); } catch { } }

  // ---------- which addresses can serve a name ----------
  public sealed class Candidate { public string Ip = "", Note = ""; public bool Ok, Tunnel; public int Ms = -1, KBs = -1; public List<string> From = new(); }
  // The smart DNS services answer blocked names with their own relay: that address is the way through the tunnel for one name.
  static readonly string[] SmartIds = { "xbox", "geohide", "luma", "comss" };
  static bool SameNet(string a, string b) => a.Substring(0, a.LastIndexOf('.')) == b.Substring(0, b.LastIndexOf('.'));
  static async Task<HashSet<string>> RelaysAsync(string server, CancellationToken ct) {
   var r = new HashSet<string> { server };   // what this service answers for a name it is known to relay (names are looked up only, nothing connects)
   foreach (var ips in await Task.WhenAll(new[] { "chatgpt.com", "gemini.google.com" }.Select(n => AdapterDns.QueryA(server, n, ct)))) foreach (var ip in ips ?? new()) r.Add(ip.ToString());
   var real = await Task.WhenAll(new[] { "chatgpt.com", "gemini.google.com" }.Select(n => AdapterDns.QueryA("8.8.8.8", n, ct)));
   r.RemoveWhere(x => real.Any(l => l != null && l.Any(i => SameNet(i.ToString(), x))));
   return r;
  }

  public static async Task<List<Candidate>> LookupAsync(string host, CancellationToken ct) {
   var direct = DirectApps.DnsChoices.Select(c => (c.Name, Ip: c.P1)).Append(("Quad9", "9.9.9.9")).ToList();
   var own = AdapterDns.ProviderDns().Servers.FirstOrDefault(); if (own != null) direct.Insert(0, ("Your provider", own));
   var smart = SmartIds.Select(id => AdapterDns.Builtin.First(p => p.Id == id)).ToArray();
   var d = direct.Select(async s => (s.Item1, Ips: await AdapterDns.QueryA(s.Item2, host, ct), Relay: (HashSet<string>)null)).ToArray();
   var m = smart.Select(async p => (p.Name.Replace(" (smart DNS)", ""), Ips: await AdapterDns.QueryA(p.Primary, host, ct), Relay: await RelaysAsync(p.Primary, ct))).ToArray();
   var list = new List<Candidate>();
   foreach (var (name, ips, relay) in (await Task.WhenAll(d)).Concat(await Task.WhenAll(m)))
    foreach (var ip in (ips ?? new()).Where(i => !AdapterDns.Bogus(i) && !AppProbe.IsDirectAnthropicIp(i)).Take(4).Select(i => i.ToString())) {
     var c = list.FirstOrDefault(x => x.Ip == ip); if (c == null) list.Add(c = new Candidate { Ip = ip, Tunnel = relay != null && relay.Any(r => SameNet(r, ip)) });
     if (!c.From.Contains(name)) c.From.Add(name);
    }
   return list.Where(c => !c.Tunnel).Take(8).Concat(list.Where(c => c.Tunnel).Take(4)).ToList();
  }
  // Good = the server proves with its certificate that it serves this name. Speed is the time to connect.
  public static async Task ProbeAsync(string host, Candidate c, CancellationToken ct) {
   if (Refuse(host, c.Ip) is string bad) { c.Note = bad; return; }
   var t = await Probing.TlsAsync(c.Ip, 443, host, 4000, ct);
   if (t.Ok) {
    var again = await Probing.TlsAsync(c.Ip, 443, host, 4000, ct);
    c.Ok = true; c.Ms = (int)Math.Max(1, again.Ok ? Math.Min(t.ConnectMs, again.ConnectMs) : t.ConnectMs); return;
   }
   if (t.ConnectMs > 0) { c.Ms = (int)t.ConnectMs; c.Note = "Answers, but not for this name"; return; }
   int ping = await PingAsync(c.Ip); c.Ms = ping; c.Note = ping >= 0 ? "Answers ping only" : "No answer";
  }
  static async Task<int> PingAsync(string ip) { try { using var p = new Ping(); var r = await p.SendPingAsync(IPAddress.Parse(ip), 1500); return r.Status == IPStatus.Success ? (int)Math.Max(1, r.RoundtripTime) : -1; } catch { return -1; } }
  public static async Task<List<Candidate>> TestAsync(string host, CancellationToken ct) {
   var l = await LookupAsync(host, ct);
   using var gate = new SemaphoreSlim(4);
   await Task.WhenAll(l.Select(async c => { await gate.WaitAsync(ct); try { await ProbeAsync(host, c, ct); } finally { gate.Release(); } }));
   if (SpeedFile(host) is { Length: > 0 } file) await SpeedsAsync(host, file, l, ct);
   return Sort(l);
  }
  // One download at a time, two rounds: downloads side by side would only share the line.
  static readonly SemaphoreSlim SpeedGate = new(1);
  static async Task SpeedsAsync(string host, string file, List<Candidate> l, CancellationToken ct) {
   var run = l.Where(c => c.Ok).OrderBy(c => c.Tunnel).ThenBy(c => c.Ms).Take(5).ToArray(); var sum = new int[run.Length]; var bad = new bool[run.Length];
   await SpeedGate.WaitAsync(ct);
   try { for (int round = 0; round < 2; round++) for (int i = 0; i < run.Length; i++) { if (bad[i]) continue; int k = await Probing.SpeedAsync(run[i].Ip, host, file, 1500000, ct); if (k < 0) bad[i] = true; else sum[i] += k; } }
   catch (OperationCanceledException) { return; } finally { SpeedGate.Release(); }
   for (int i = 0; i < run.Length; i++) if (!bad[i]) run[i].KBs = sum[i] / 2;
  }
  internal static List<Candidate> Sort(IEnumerable<Candidate> l) => l.OrderByDescending(c => c.Ok).ThenBy(c => c.Tunnel).ThenByDescending(c => c.KBs).ThenBy(c => c.Ms < 0 ? int.MaxValue : c.Ms).ToList();
  // mode "tunnel": through a smart DNS relay; otherwise the fastest direct server, and the relay only when no direct one works
  internal static string Pick(IEnumerable<Candidate> l, string mode) {
   var ok = l.Where(c => c.Ok).OrderByDescending(c => c.KBs).ThenBy(c => c.Ms).ToList();
   return (mode == "tunnel" ? ok.FirstOrDefault(c => c.Tunnel) : ok.FirstOrDefault(c => !c.Tunnel) ?? ok.FirstOrDefault())?.Ip ?? "";
  }
  // null = cannot tell (no internet, or DNS itself is silent)
  public static async Task<bool?> AliveAsync(string host, string ip, CancellationToken ct) {
   for (int i = 0; i < 2; i++) { var c = new Candidate { Ip = ip }; await ProbeAsync(host, c, ct); if (c.Ok || c.Ms >= 0) return true; }
   return await AdapterDns.QueryA("1.1.1.1", host, ct) == null && await AdapterDns.QueryA("8.8.8.8", host, ct) == null ? null : false;
  }
  public static async Task<string[]> WindowsAnswerAsync(string host) { try { return (await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork)).Select(x => x.ToString()).ToArray(); } catch { return Array.Empty<string>(); } }

  // ---------- the running game: which names is it talking to ----------
  [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
  [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
  [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool QueryFullProcessImageNameW(IntPtr h, uint flags, StringBuilder name, ref uint size);
  // limited rights are enough, so games guarded by an anti-cheat answer too; nothing in the game is touched
  static string ImagePath(int pid) {
   IntPtr h = OpenProcess(0x1000, false, pid); if (h == IntPtr.Zero) return "";
   try { var sb = new StringBuilder(1024); uint n = 1024; return QueryFullProcessImageNameW(h, 0, sb, ref n) ? sb.ToString() : ""; } finally { CloseHandle(h); }
  }
  public static int[] RunningIds(Games.Game g) {
   var ids = new List<int>();
   foreach (var p in Process.GetProcesses()) using (p) { try { string path = ImagePath(p.Id); if (path != "" && Games.Under(path, g.Dir)) ids.Add(p.Id); } catch { } }
   return ids.ToArray();
  }
  public static (string[] Hosts, int Ips, bool Running) Seen(Games.Game g) {
   var ids = RunningIds(g); if (ids.Length == 0) return (Array.Empty<string>(), 0, false);
   var sb = new StringBuilder();
   DirectApps.RunPs("$ErrorActionPreference='SilentlyContinue';$ids=@(" + string.Join(",", ids) + ");"
    + "$ips=@(Get-NetTCPConnection | Where-Object { $ids -contains $_.OwningProcess -and $_.RemoteAddress -match '^\\d+\\.' -and $_.RemoteAddress -notmatch '^(127\\.|0\\.|10\\.|192\\.168\\.)' } | ForEach-Object RemoteAddress | Sort-Object -Unique);"
    + "'#'+$ips.Count;Get-DnsClientCache | Where-Object { $ips -contains $_.Data } | ForEach-Object Entry | Sort-Object -Unique", 20000, sb);
   var lines = sb.ToString().Split('\n').Select(x => x.Trim()).Where(x => x != "").ToList();
   int n = 0; int.TryParse(lines.FirstOrDefault(x => x[0] == '#')?.Substring(1), out n);
   return (lines.Where(x => x[0] != '#').Select(DirectApps.CleanDomain).Where(x => x != null && Refuse(x, "8.8.8.8") == null).Distinct().ToArray(), n, true);
  }
 }
}
