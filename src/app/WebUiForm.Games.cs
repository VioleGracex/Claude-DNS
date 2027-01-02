// The Games page: installed games, the server names each one uses, and the addresses chosen for them.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 internal sealed partial class WebUiForm {
  sealed class GameRow { public List<GamePins.Candidate> Found; public string[] Now = Array.Empty<string>(); public bool Busy; public string Pick; }
  List<Games.Game> games; string gameSel = "", gamesOp = "";
  readonly Dictionary<string, GameRow> gameRows = new(StringComparer.OrdinalIgnoreCase);   // by server name, shared by games of one publisher
  readonly HashSet<string> deadPins = new(StringComparer.OrdinalIgnoreCase);
  object[] gamesFound = Array.Empty<object>();
  System.Windows.Forms.Timer pinTimer; bool pinCheckBusy;

  // "id|host,host,-host": names added to a game, and known ones the person took off (-)
  string[] HostsOf(Games.Game g) {
   var l = GamePins.KnownHosts(g.Name, g.Source).ToList();
   var line = (settings.GameHosts ?? new()).FirstOrDefault(x => x.StartsWith(g.Id + "|", StringComparison.Ordinal));
   foreach (var h in (line == null ? "" : line.Substring(g.Id.Length + 1)).Split(',', StringSplitOptions.RemoveEmptyEntries)) { if (h[0] == '-') l.Remove(h.Substring(1)); else if (!l.Contains(h)) l.Add(h); }
   return l.ToArray();
  }
  void SaveHosts(Games.Game g, IEnumerable<string> hosts) {
   var known = GamePins.KnownHosts(g.Name, g.Source); var now = hosts.Distinct().Take(40).ToArray();
   var parts = now.Except(known).Concat(known.Except(now).Select(h => "-" + h)).ToArray();
   settings.GameHosts ??= new(); settings.GameHosts.RemoveAll(x => x.StartsWith(g.Id + "|", StringComparison.Ordinal));
   if (parts.Length > 0) settings.GameHosts.Add(g.Id + "|" + string.Join(",", parts));
   settings.Save();
  }
  HashSet<string> GameHostSet() => new((games ?? new()).SelectMany(HostsOf), StringComparer.OrdinalIgnoreCase);
  GameRow RowOf(string host) { if (!gameRows.TryGetValue(host, out var r)) gameRows[host] = r = new GameRow(); return r; }

  // Sent apart from the main state: the list with its icons goes out only when it changed
  void PushGames(bool list = false, string toast = null, string tone = "info") {
   if (toast != null) FileLog.Write("TOAST", tone.ToUpperInvariant(), toast);
   if (web.CoreWebView2 == null || IsDisposed) return;
   var pins = GamePins.Current(); var ofGames = GameHostSet();
   foreach (var h in pins.Keys.Where(h => !ofGames.Contains(h)).ToArray()) pins.Remove(h);   // sites pinned from Check site live on the Hosts page
   var g = games?.FirstOrDefault(x => x.Id == gameSel);
   string json = JsonSerializer.Serialize(new {
    type = "games", op = gamesOp, ready = games != null, hidden = settings.HiddenGames?.Count ?? 0,
    list = !list || games == null ? null : games.Select(x => new { id = x.Id, name = x.Name, source = x.Source, dir = x.Dir, art = GameImage(x.Art, 300, 450), icon = GameIcon(x) }).ToArray(),
    counts = games?.ToDictionary(x => x.Id, x => { var h = HostsOf(x); return new[] { h.Length, h.Count(pins.ContainsKey) }; }),
    pins = pins.OrderBy(p => p.Key).Select(p => new { host = p.Key, ip = p.Value, dead = deadPins.Contains(p.Key) }).ToArray(),
    found = gamesFound,
    sel = g == null ? null : new { id = g.Id, hero = GameImage(g.Hero, 1200, 390), name = g.Name, source = g.Source, dir = g.Dir, exe = Path.GetFileName(g.Exe), rows = HostsOf(g).Select(h => {
     var r = RowOf(h); pins.TryGetValue(h, out string pin);
     return new { host = h, pin = pin ?? "", pick = r.Pick ?? pin ?? "", now = r.Now, busy = r.Busy, tested = r.Found != null, dead = deadPins.Contains(h),
      found = (r.Found ?? new()).Select(c => new { ip = c.Ip, ok = c.Ok, tunnel = c.Tunnel, ms = c.Ms, kbs = c.KBs, note = c.Note, from = string.Join(", ", c.From) }).ToArray() };
    }).ToArray() },
    toast = toast == null ? null : new { msg = toast, tone }
   });
   try { BeginInvoke((Action)(() => { try { web.CoreWebView2?.PostWebMessageAsJson(json); } catch { } })); } catch { }
  }

  // Pictures come from this PC only: the launcher's own cover, else the program's icon in its largest size
  readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> gameImages = new(StringComparer.OrdinalIgnoreCase);
  string GameImage(string path, int maxW, int maxH) => string.IsNullOrEmpty(path) ? "" : gameImages.GetOrAdd(path, p => {
   try {
    using var src = System.Drawing.Image.FromFile(p); double k = Math.Min(1, Math.Max((double)maxW / src.Width, (double)maxH / src.Height));
    using var bmp = new System.Drawing.Bitmap(Math.Max(1, (int)(src.Width * k)), Math.Max(1, (int)(src.Height * k)));
    using (var d = System.Drawing.Graphics.FromImage(bmp)) { d.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; d.DrawImage(src, 0, 0, bmp.Width, bmp.Height); }
    using var ms = new MemoryStream(); bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Jpeg);
    return "data:image/jpeg;base64," + Convert.ToBase64String(ms.ToArray());
   } catch { return ""; }
  });
  string GameIcon(Games.Game g) => gameImages.GetOrAdd("icon:" + g.Id + "|" + g.Exe, _ => {
   foreach (var file in new[] { g.Icon, g.Exe }) {
    if (string.IsNullOrEmpty(file)) continue;
    try { using var ico = System.Drawing.Icon.ExtractIcon(file, 0, 256); if (ico == null) continue; using var bmp = ico.ToBitmap(); using var ms = new MemoryStream(); bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png); return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray()); } catch { }
   }
   return ExtractIconDataUrl(g.Exe);
  });

  async Task ScanGamesAsync() {
   if (gamesOp != "") return;
   gamesOp = "scan"; PushGames();
   try {
    var manual = settings.ManualGames?.ToArray(); var hidden = new HashSet<string>(settings.HiddenGames ?? new());
    var found = await Task.Run(() => Games.FindAll(manual));
    games = found.Where(g => !hidden.Contains(g.Id)).ToList();
    var show = games; await Task.Run(() => Parallel.ForEach(show, g => { GameImage(g.Art, 300, 450); GameIcon(g); }));   // decode off the window thread
    PushLog("OK", $"Games: {games.Count} found");
   } catch (Exception ex) { PushLog("WARN", "Games: " + ex.Message); games ??= new(); } finally { gamesOp = ""; }
   PushGames(true);
  }

  async Task TestGameAsync(Games.Game g, bool again) {
   var hosts = HostsOf(g).Where(h => !RowOf(h).Busy && (again || RowOf(h).Found == null)).ToArray();
   if (hosts.Length == 0) { PushGames(); return; }
   foreach (var h in hosts) RowOf(h).Busy = true;
   PushGames();
   using var gate = new SemaphoreSlim(3);
   await Task.WhenAll(hosts.Select(async h => {
    var r = RowOf(h);
    await gate.WaitAsync();
    try {
     using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(GamePins.SpeedFile(h) == "" ? 40 : 150));   // speed tests wait for each other
     var t = Task.Run(() => GamePins.TestAsync(h, cts.Token)); var w = Task.Run(() => GamePins.WindowsAnswerAsync(h));
     r.Now = await w; r.Found = await t;
    } catch (Exception ex) { r.Found ??= new(); PushLog("WARN", "Games: " + h + ": " + ex.Message); }
    finally { r.Busy = false; gate.Release(); }
    if (!IsDisposed && !exiting) PushGames();
   }));
   // nothing chosen yet: offer the fastest servers, so one press of the button is enough
   var pins = GamePins.Current(); var all = HostsOf(g);
   if (all.All(h => RowOf(h).Pick == null && !pins.ContainsKey(h))) { foreach (var h in all) { string ip = GamePins.Pick(RowOf(h).Found ?? new(), "fast"); if (ip != "") RowOf(h).Pick = ip; } if (!IsDisposed && !exiting) PushGames(); }
  }

  async Task WritePinsAsync(Dictionary<string, string> want, string[] touched) {
   if (gamesOp != "") return;
   if (want.Count > GamePins.MaxPins) { PushGames(false, "Too many pinned addresses", "warn"); return; }
   gamesOp = "apply"; PushGames(); PushSiteIps();
   string msg; bool ok = false, flush = settings.AutoFlushDns;
   try {
    (ok, msg) = await Zapret.RunElevatedAsync(new[] { "gamehosts", GamePins.ToArg(want), flush ? "flush" : "noflush" });
    if (ok) {
     var now = GamePins.Current(); deadPins.RemoveWhere(h => !now.ContainsKey(h) || touched.Contains(h));
     var unused = new List<string>();   // does Windows really answer with the chosen address?
     bool again = flush;
     foreach (var h in touched) {
      var r = RowOf(h); r.Pick = null; r.Now = await Task.Run(() => GamePins.WindowsAnswerAsync(h));
      if (again && now.TryGetValue(h, out string want1) && !r.Now.Contains(want1)) {   // Windows needs a moment to read the file: clear once more and ask again
       again = false; await Task.Delay(700); r.Now = await Task.Run(() => { GamePins.FlushDns(); return GamePins.WindowsAnswerAsync(h); });
      }
      if (now.TryGetValue(h, out string ip) && !r.Now.Contains(ip)) unused.Add(h);
     }
     if (unused.Count > 0) { ok = false; msg = "The hosts file is written, but Windows still answers differently for " + unused[0] + ". Restart the program, or press Flush DNS in Settings."; }
     else if (flush) msg += ". DNS is flushed, new connections use this right away";
     else if (want.Count > 0) msg += ". Restart the program to use them";
    }
    PushLog(ok ? "OK" : "WARN", "Games: " + msg);
   } catch (Exception ex) { msg = ex.Message; PushLog("WARN", "Games: " + msg); } finally { gamesOp = ""; }
   PushGames(false, msg, ok ? "good" : "warn"); PushSiteIps(); PushHosts();
  }

  // A pinned server can be retired by the game's owner; the game then fails while DNS already knows the new one.
  async Task CheckPinsAsync() {
   if (pinCheckBusy || exiting) return;
   var pins = GamePins.Current(); if (pins.Count == 0) { deadPins.Clear(); return; }
   pinCheckBusy = true;
   try {
    var fresh = new List<string>(); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90)); using var gate = new SemaphoreSlim(3);
    await Task.WhenAll(pins.Select(async p => {
     await gate.WaitAsync();
     try { bool? a = await Task.Run(() => GamePins.AliveAsync(p.Key, p.Value, cts.Token)); if (a == true) deadPins.Remove(p.Key); else if (a == false && deadPins.Add(p.Key)) fresh.Add(p.Key); }
     catch { } finally { gate.Release(); }
    }));
    deadPins.RemoveWhere(h => !pins.ContainsKey(h));
    if (fresh.Count > 0) PushLog("WARN", "Games: pinned servers stopped answering: " + string.Join(", ", fresh));
    PushGames(false, fresh.Count > 0 ? "A pinned server stopped answering: " + fresh[0] + ". Open Hosts to change or remove it." : null, "warn");
   } finally { pinCheckBusy = false; }
  }
  void StartPinTimer() {
   if (pinTimer != null) return;
   pinTimer = new System.Windows.Forms.Timer { Interval = 10 * 60 * 1000 };
   pinTimer.Tick += async (_, __) => { try { await CheckPinsAsync(); } catch { } };
   pinTimer.Start(); _ = CheckPinsAsync();
  }

  async Task AddGameAsync(string exe) {
   var g = Games.FromExe(exe, "Added"); string id = Games.Merge(new[] { g }).FirstOrDefault()?.Id;
   if (id == null) { PushGames(false, "That does not look like a game program", "warn"); return; }
   settings.HiddenGames?.Remove(id);
   settings.ManualGames ??= new();
   if (!settings.ManualGames.Any(x => x.EndsWith("|" + exe, StringComparison.OrdinalIgnoreCase))) settings.ManualGames.Add(g.Name.Replace("|", " ") + "|" + exe);
   settings.Save(); gamesFound = Array.Empty<object>();
   await ScanGamesAsync();
   if (games?.FirstOrDefault(x => x.Id == id || Games.Under(exe, x.Dir)) is Games.Game n) { gameSel = n.Id; PushGames(false, n.Name + " added", "good"); await TestGameAsync(n, false); }
  }

  async Task HandleGamesAsync(string cmd, JsonElement root) {
   string S(string k) => root.TryGetProperty(k, out var e) && e.ValueKind == JsonValueKind.String ? (e.GetString() ?? "").Trim() : "";
   var g = games?.FirstOrDefault(x => x.Id == gameSel);
   switch (cmd) {
    case "games:open": if (games == null) await ScanGamesAsync(); else PushGames(true); await CheckPinsAsync(); break;
    case "games:scan": await ScanGamesAsync(); break;
    case "games:select":
     gameSel = S("id"); g = games?.FirstOrDefault(x => x.Id == gameSel);
     if (g == null) PushGames(); else await TestGameAsync(g, false);
     break;
    case "games:test": if (g != null) await TestGameAsync(g, true); break;
    case "games:find": {
     string q = S("q");
     if (q.Length < 2) gamesFound = Array.Empty<object>();
     else {
      if (installedApps.Count == 0) { try { installedApps = await Task.Run(ScanInstalledApps); } catch { } }
      gamesFound = installedApps.Where(a => a.Name.Contains(q, StringComparison.OrdinalIgnoreCase) && Games.LooksLikeGame(a.Name) && games?.Any(x => Games.Under(a.ExePath, x.Dir)) != true)
       .OrderBy(a => a.Name.Length).Take(6).Select(a => (object)new { name = a.Name, exe = a.ExePath, icon = ExtractIconDataUrl(a.ExePath) }).ToArray();
     }
     PushGames(); break;
    }
    case "games:addexe": if (File.Exists(S("exe"))) await AddGameAsync(S("exe")); break;
    case "games:browse": {
     using var dlg = new OpenFileDialog { Title = L.En ? "Choose the game's program (.exe)" : "Выберите программу игры (.exe)", Filter = "*.exe|*.exe", CheckFileExists = true };
     if (dlg.ShowDialog(this) == DialogResult.OK) await AddGameAsync(dlg.FileName);
     break;
    }
    case "games:hide":
     if (g == null) break;
     if (HostsOf(g).Any(GamePins.Current().ContainsKey)) { PushGames(false, "Turn this game off first", "warn"); break; }
     settings.HiddenGames ??= new(); settings.HiddenGames.Add(g.Id); settings.Save(); games.Remove(g); gameSel = "";
     PushGames(true, g.Name + " hidden from this list"); break;
    case "games:unhide": settings.HiddenGames?.Clear(); settings.Save(); await ScanGamesAsync(); break;
    case "games:detect": {
     if (g == null || gamesOp != "") break;
     gamesOp = "detect"; PushGames();
     (string[] Hosts, int Ips, bool Running) seen;
     try { seen = await Task.Run(() => GamePins.Seen(g)); } finally { gamesOp = ""; }
     var have = HostsOf(g); var add = seen.Hosts.Except(have).ToArray();
     if (add.Length > 0) SaveHosts(g, have.Concat(add));
     PushGames(false, !seen.Running ? g.Name + " is not running. Start it, go online, then press Find its servers" : add.Length > 0 ? $"{add.Length} new servers found" : seen.Ips > 0 ? $"{g.Name} has {seen.Ips} connections, but no new server names" : g.Name + " has no internet connections right now", add.Length > 0 ? "good" : "warn");
     await TestGameAsync(g, false); break;
    }
    case "games:addhost": {
     if (g == null) break;
     string h = DirectApps.CleanDomain(S("host")) ?? S("host"), bad = GamePins.Refuse(h, "8.8.8.8");
     if (bad != null) { PushGames(false, bad, "warn"); break; }
     SaveHosts(g, HostsOf(g).Append(h)); await TestGameAsync(g, false); break;
    }
    case "games:delhost":
     if (g == null) break;
     if (GamePins.Current().ContainsKey(S("host"))) { PushGames(false, "Turn this game off first", "warn"); break; }
     RowOf(S("host")).Pick = null; SaveHosts(g, HostsOf(g).Where(h => h != S("host"))); PushGames(); break;
    case "games:pick": {
     string h = S("host"), ip = S("ip"); if (g == null || !HostsOf(g).Contains(h)) break;
     string bad = ip == "" ? null : GamePins.Refuse(h, ip);
     if (bad == null) RowOf(h).Pick = ip;
     PushGames(false, bad, "warn"); break;
    }
    case "games:mode": {
     if (g == null) break;
     int n = 0; string mode = S("mode"); var hosts = HostsOf(g);
     foreach (var h in hosts) { var r = RowOf(h); if (mode == "normal") { r.Pick = ""; continue; } string ip = GamePins.Pick(r.Found ?? new(), mode); if (ip != "") { r.Pick = ip; n++; } else if (mode == "tunnel") r.Pick = ""; }
     PushGames(false, mode == "normal" || n > 0 ? null : mode == "tunnel" ? "No smart DNS relays this game's servers" : "No server passed the check", "warn"); break;
    }
    case "games:apply": {
     if (g == null) break;
     var want = GamePins.Current(); var hosts = HostsOf(g).Where(h => RowOf(h).Pick != null).ToArray();
     foreach (var h in hosts) { if (RowOf(h).Pick == "") want.Remove(h); else want[h] = RowOf(h).Pick; }
     await WritePinsAsync(want, hosts); break;
    }
    case "games:undo": {
     var want = GamePins.Current(); var gone = S("host") != "" ? new[] { S("host") } : root.TryGetProperty("all", out _) ? want.Keys.Where(GameHostSet().Contains).ToArray() : g != null ? HostsOf(g) : Array.Empty<string>();
     foreach (var h in gone) want.Remove(h);
     await WritePinsAsync(want, gone); break;
    }
   }
  }
 }
}
