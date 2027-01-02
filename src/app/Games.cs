// Finds the games installed on this PC: every launcher's own records, Windows' list of games it has seen running,
// and the usual "Games" folders. Read-only and offline.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace AntigravityGeminiDns {
 internal static class Games {
  public sealed class Game {
   public string Id = "", Name = "", Source = "", Dir = "", Exe = "", Art = "", Hero = "", Icon = "";   // pictures the launcher keeps on this PC, "" = none
  }
  // Steam keeps its library pictures per game, some of them in a folder named after a checksum
  internal static string SteamArt(string steamDir, string appId, params string[] names) {
   try {
    string d = Path.Combine(steamDir, @"appcache\librarycache", appId); if (appId == "" || !Directory.Exists(d)) return "";
    var all = Directory.GetFiles(d, "*.jpg", SearchOption.AllDirectories);
    return names.Select(n => all.FirstOrDefault(f => Path.GetFileName(f).Equals(n, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(f => f != null) ?? "";
   } catch { return ""; }
  }

  // ---------- launcher file formats (pure) ----------
  // "key" "value" pairs of Valve's text format, in file order
  internal static IEnumerable<(string Key, string Value)> Vdf(string text) =>
   Regex.Matches(text ?? "", "\"((?:[^\"\\\\]|\\\\.)*)\"[ \\t]+\"((?:[^\"\\\\]|\\\\.)*)\"").Select(m => (m.Groups[1].Value, m.Groups[2].Value.Replace("\\\\", "\\").Replace("\\\"", "\"")));
  internal static string[] SteamLibraries(string vdf) => Vdf(vdf).Where(x => x.Key == "path").Select(x => x.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
  internal static (string Id, string Name, string Dir) SteamManifest(string acf) {
   string F(string k) => Vdf(acf).FirstOrDefault(x => x.Key.Equals(k, StringComparison.OrdinalIgnoreCase)).Value ?? "";
   return (F("appid"), F("name"), F("installdir"));
  }
  internal static Game EpicItem(string json) {
   try {
    using var d = JsonDocument.Parse(json); var r = d.RootElement;
    string S(string k) => r.TryGetProperty(k, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : "";
    bool game = r.TryGetProperty("AppCategories", out var c) && c.ValueKind == JsonValueKind.Array && c.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String && x.GetString() == "games");
    if (!game || S("InstallLocation") == "" || S("DisplayName") == "") return null;
    string dir = S("InstallLocation").Replace('/', '\\'), exe = S("LaunchExecutable").Replace('/', '\\');
    return new Game { Name = S("DisplayName"), Source = "Epic", Dir = dir, Exe = exe == "" ? "" : Path.Combine(dir, exe) };
   } catch { return null; }
  }
  internal static string RiotPath(string yaml) {
   var m = Regex.Match(yaml ?? "", "^product_install_full_path:\\s*\"?([^\"\\r\\n]+)", RegexOptions.Multiline);
   return m.Success ? m.Groups[1].Value.Trim().Replace('/', '\\') : "";
  }

  // Programs that launchers list beside games, and the launchers themselves
  static readonly Regex NotGame = new(@"redistributable|steamworks|steam linux runtime|^proton\b|steamvr|soundtrack|dedicated server|\bSDK\b|wallpaper engine|^blender|makehuman|vroid|aseprite|krita|\bOBS\b|unreal engine|^UE_\d|unity hub|^unity \d|godot|rpg maker|3dmark|benchmark|soundpad|rivatuner|fps monitor|lossless scaling|borderless gaming|crosshair|voicemod|discord|spotify|launcher$|^steam$|battle\.net$|ubisoft connect|hoyoplay|epic games|ea app|ea desktop|riot client|gog galaxy|geforce|gryphlink|google chrome|firefox|brave|\bedge\b|telegram|\bVLC\b|photoshop|visual studio", RegexOptions.IgnoreCase | RegexOptions.Compiled);
  internal static bool LooksLikeGame(string name) => !string.IsNullOrWhiteSpace(name) && !NotGame.IsMatch(name.Trim());
  static readonly Regex HelperExe = new(@"unins|setup|install|crash|report|redist|vcredist|dxwebsetup|helper|service|updat|patcher|cefprocess|webview|browser|easyanticheat|eac|battleye|beservice|touchup|cleanup|ffmpeg|config|server|editor|benchmark|dotnet|desktop-runtime|start_protected|unitycrash", RegexOptions.IgnoreCase | RegexOptions.Compiled);

  // <game>\Binaries\Win64\x.exe, <game>\Bin64\x.exe, <game>\Content\x.exe -> <game>
  internal static string RootOf(string exe) {
   string d = Path.GetDirectoryName(exe) ?? "";
   while (true) {
    string leaf = Path.GetFileName(d), up = Path.GetDirectoryName(d);
    if (string.IsNullOrEmpty(up) || string.IsNullOrEmpty(leaf)) return d;
    if (Regex.IsMatch(leaf, @"^(win(64|32|dows|gdk)|x64|x86|x86_64|bin(32|64|aries)?|system|game|content|retail|release|shipping)$", RegexOptions.IgnoreCase)) {
     bool ue = leaf.Equals("Binaries", StringComparison.OrdinalIgnoreCase); d = up;
     // Unreal: <game>\<Project>\Binaries: the folder above is the project, the game is one higher when the Engine folder lies beside it
     if (ue && Directory.Exists(Path.Combine(Path.GetDirectoryName(d) ?? d, "Engine"))) d = Path.GetDirectoryName(d);
    } else return d;
   }
  }

  static string Key(string dir) { try { return Path.GetFullPath(dir).TrimEnd('\\').ToLowerInvariant(); } catch { return ""; } }
  internal static string NameKey(string n) => Regex.Replace((n ?? "").ToLowerInvariant(), @"[^\p{L}\p{Nd}]+", "");
  internal static bool Under(string path, string dir) { string p = Key(path), d = Key(dir); return d.Length > 3 && (p == d || p.StartsWith(d + "\\", StringComparison.Ordinal)); }

  // One entry per game: the same folder, a folder inside another game's, or the same name found twice is one game. Earlier = more trusted.
  internal static List<Game> Merge(IEnumerable<Game> found) {
   var res = new List<Game>();
   foreach (var g in found) {
    if (g == null || !LooksLikeGame(g.Name) || Key(g.Dir).Length <= 3) continue;
    var same = res.FirstOrDefault(r => Under(g.Dir, r.Dir) || Under(r.Dir, g.Dir) || NameKey(r.Name) == NameKey(g.Name));
    if (same != null) { if (same.Exe == "" && Under(g.Exe, same.Dir)) same.Exe = g.Exe; continue; }
    g.Name = Regex.Replace(g.Name.Replace("™", "").Replace("®", "").Replace("|", " "), @"\s+", " ").Trim(); g.Id = Key(g.Dir);
    res.Add(g);
   }
   return res.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
  }

  // The program that is the game: the largest .exe that is no installer or helper. Bounded, so a huge folder cannot hold the search up.
  internal static string MainExe(string dir) {
   string best = ""; long size = 0; int looked = 0;
   var q = new Queue<(string Dir, int Depth)>(); q.Enqueue((dir, 0));
   while (q.Count > 0 && looked < 600) {
    var (d, depth) = q.Dequeue(); looked++;
    try {
     foreach (var f in new DirectoryInfo(d).EnumerateFiles("*.exe")) if (f.Length > size && !HelperExe.IsMatch(f.Name)) { best = f.FullName; size = f.Length; }
     if (depth < 4) foreach (var s in Directory.EnumerateDirectories(d)) if (!Regex.IsMatch(Path.GetFileName(s), "redist|^Engine$|^Content$|_Data$|^\\.", RegexOptions.IgnoreCase) || (depth == 0 && Path.GetFileName(s).Equals("Content", StringComparison.OrdinalIgnoreCase))) q.Enqueue((s, depth + 1));
    } catch { }
   }
   return best;
  }

  // ---------- where to look ----------
  static IEnumerable<Game> Try(Func<IEnumerable<Game>> f) { try { return f().ToList(); } catch (Exception ex) { FileLog.Write("GAMES", "WARN", "one source could not be read: " + ex.Message); return Array.Empty<Game>(); } }

  internal static IEnumerable<Game> FromSteam(string steamDir) {
   string vdf = Path.Combine(steamDir ?? "", @"steamapps\libraryfolders.vdf");
   if (string.IsNullOrEmpty(steamDir) || !File.Exists(vdf)) yield break;
   foreach (var lib in SteamLibraries(File.ReadAllText(vdf)).Append(steamDir).Distinct(StringComparer.OrdinalIgnoreCase)) {
    string apps = Path.Combine(lib, "steamapps"); if (!Directory.Exists(apps)) continue;
    foreach (var f in Directory.EnumerateFiles(apps, "appmanifest_*.acf")) {
     string text; try { text = File.ReadAllText(f); } catch { continue; }
     var (id, name, dir) = SteamManifest(text);
     string full = Path.Combine(apps, "common", dir);
     if (name != "" && dir != "" && Directory.Exists(full)) yield return new Game { Name = name, Source = "Steam", Dir = full, Art = SteamArt(steamDir, id, "library_600x900.jpg", "library_capsule.jpg"), Hero = SteamArt(steamDir, id, "library_hero.jpg") };
    }
   }
  }
  internal static IEnumerable<Game> FromEpic(string manifests) => !Directory.Exists(manifests) ? Array.Empty<Game>()
   : Directory.EnumerateFiles(manifests, "*.item").Select(f => { try { return EpicItem(File.ReadAllText(f)); } catch { return null; } }).Where(g => g != null && Directory.Exists(g.Dir));
  internal static IEnumerable<Game> FromRiot(string metadata) {
   if (!Directory.Exists(metadata)) yield break;
   var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["league_of_legends"] = "League of Legends", ["valorant"] = "VALORANT", ["bacon"] = "Legends of Runeterra", ["lion"] = "2XKO" };
   foreach (var y in Directory.EnumerateFiles(metadata, "*.product_settings.yaml", SearchOption.AllDirectories)) {
    string id = Path.GetFileName(y).Split('.')[0], dir = "";
    try { dir = RiotPath(File.ReadAllText(y)); } catch { }
    if (dir != "" && names.TryGetValue(id, out string n) && Directory.Exists(dir)) yield return new Game { Name = n, Source = "Riot", Dir = dir, Icon = Directory.EnumerateFiles(Path.GetDirectoryName(y), "*.ico").FirstOrDefault() ?? "" };
   }
  }
  static IEnumerable<(RegistryKey Key, string Sub)> Subs(RegistryKey root, string path) {
   using var k = root.OpenSubKey(path); if (k == null) yield break;
   foreach (var n in k.GetSubKeyNames()) { using var s = k.OpenSubKey(n); if (s != null) yield return (s, n); }
  }
  static string Str(RegistryKey k, string v) => (k.GetValue(v) as string ?? "").Trim().Trim('"');
  static IEnumerable<Game> FromGog() {
   foreach (var (k, _) in Subs(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\GOG.com\Games"))
    if (Str(k, "DEPENDSON") == "" && Directory.Exists(Str(k, "PATH"))) yield return new Game { Name = Str(k, "GAMENAME"), Source = "GOG", Dir = Str(k, "PATH"), Exe = Str(k, "EXE") };
  }
  static IEnumerable<Game> FromUbisoft() {
   foreach (var (k, _) in Subs(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs")) {
    string d = Str(k, "InstallDir").Replace('/', '\\').TrimEnd('\\');
    if (Directory.Exists(d)) yield return new Game { Name = Path.GetFileName(d), Source = "Ubisoft", Dir = d };
   }
  }
  // Uninstall entries of publishers whose launchers keep no simple list of their own
  static readonly (Regex Publisher, string Source)[] Publishers = {
   (new(@"blizzard|activision", RegexOptions.IgnoreCase), "Battle.net"), (new(@"electronic arts", RegexOptions.IgnoreCase), "EA"), (new(@"ubisoft", RegexOptions.IgnoreCase), "Ubisoft"),
   (new(@"hoyoverse|mihoyo|cognosphere", RegexOptions.IgnoreCase), "HoYoPlay"), (new(@"rockstar games", RegexOptions.IgnoreCase), "Rockstar"), (new(@"wargaming|lesta", RegexOptions.IgnoreCase), "Wargaming"),
   (new(@"gaijin", RegexOptions.IgnoreCase), "Gaijin"), (new(@"kuro games", RegexOptions.IgnoreCase), "Kuro"), (new(@"gryphline", RegexOptions.IgnoreCase), "Gryphline"), (new(@"battlestate", RegexOptions.IgnoreCase), "Battlestate"),
   (new(@"roblox", RegexOptions.IgnoreCase), "Roblox"), (new(@"^mojang", RegexOptions.IgnoreCase), "Minecraft") };
  static IEnumerable<Game> FromUninstall() {
   const string u = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", w = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";
   foreach (var (root, path) in new[] { (Registry.LocalMachine, u), (Registry.LocalMachine, w), (Registry.CurrentUser, u) })
    foreach (var (k, _) in Subs(root, path)) {
     string pub = Str(k, "Publisher"), dir = Str(k, "InstallLocation").Replace('/', '\\').TrimEnd('\\');
     string src = Publishers.FirstOrDefault(p => p.Publisher.IsMatch(pub)).Source;
     if (src != null && dir != "" && Directory.Exists(dir)) yield return new Game { Name = Str(k, "DisplayName"), Source = src, Dir = dir };
    }
  }
  // Windows' Game Bar notes every program it took for a game: this finds games of any launcher, and those without one
  static IEnumerable<Game> FromGameBar() {
   foreach (var (k, _) in Subs(Registry.CurrentUser, @"System\GameConfigStore\Children")) {
    string exe = Str(k, "MatchedExeFullPath");
    if (exe != "" && File.Exists(exe) && !exe.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase)) yield return FromExe(exe, "Windows");
   }
  }
  internal static Game FromExe(string exe, string source, string name = null) {
   string root = RootOf(exe), folder = Path.GetFileName(root);
   if (string.IsNullOrWhiteSpace(name)) {
    string product = ""; try { product = (FileVersionInfo.GetVersionInfo(exe).ProductName ?? "").Trim(); } catch { }
    // engine templates leave names like "UnrealEngine" or "BootstrapPackagedGame" behind; the folder says more
    bool junk = product.Length < 3 || product.Length > 60 || NameKey(product) is "unrealengine" or "bootstrappackagedgame" or "unity" or "unityplayer" or "electron" or "nwjs" or "game" or "microsoftwindowsoperatingsystem" or "productname";
    name = junk ? (folder.Length > 2 ? folder : Path.GetFileNameWithoutExtension(exe)) : product;
   }
   return new Game { Name = name, Source = source, Dir = root, Exe = exe };
  }
  static IEnumerable<Game> FromFolders() {
   foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
    foreach (var (folder, src) in new[] { ("XboxGames", "Xbox"), ("Games", "Folder"), ("Игры", "Folder") }) {
     string p = Path.Combine(drive.RootDirectory.FullName, folder); if (!Directory.Exists(p)) continue;
     string[] subs; try { subs = Directory.GetDirectories(p); } catch { continue; }
     foreach (var d in subs) {
      if (Path.GetFileName(d).Equals("GameSave", StringComparison.OrdinalIgnoreCase)) continue;
      string exe = MainExe(d); if (exe != "") yield return new Game { Name = Path.GetFileName(d), Source = src, Dir = d, Exe = exe };
     }
    }
  }

  // The Epic launcher itself: its download servers count for every Epic game and for Unreal Engine
  static IEnumerable<Game> FromEpicLauncher() {
   using var k = Registry.ClassesRoot.OpenSubKey(@"com.epicgames.launcher\shell\open\command"); string cmd = k?.GetValue("") as string ?? "";
   foreach (var exe in new[] { Regex.Match(cmd, "[A-Za-z]:\\\\[^\"]+?\\.exe").Value }.Concat(new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles }.SelectMany(p => new[] { "Win64", "Win32" }.Select(w => Path.Combine(Environment.GetFolderPath(p), @"Epic Games\Launcher\Portal\Binaries", w, "EpicGamesLauncher.exe")))))
    if (exe != "" && File.Exists(exe)) { yield return new Game { Id = "epic-launcher", Name = "Epic Games Launcher", Source = "Epic", Dir = Path.GetDirectoryName(exe), Exe = exe }; yield break; }
  }

  static string SteamDir() { using var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"); string s = k == null ? "" : Str(k, "SteamPath"); if (s != "") return s.Replace('/', '\\'); using var m = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam"); return m == null ? "" : Str(m, "InstallPath"); }

  // manual: "name|exe" lines the person added
  public static List<Game> FindAll(IEnumerable<string> manual) {
   string data = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
   var all = new List<Game>();
   var mine = Manual(manual);
   all.AddRange(mine);
   all.AddRange(Try(() => FromSteam(SteamDir())));
   all.AddRange(Try(() => FromEpic(Path.Combine(data, @"Epic\EpicGamesLauncher\Data\Manifests"))));
   all.AddRange(Try(() => FromRiot(Path.Combine(data, @"Riot Games\Metadata"))));
   all.AddRange(Try(FromGog)); all.AddRange(Try(FromUbisoft)); all.AddRange(Try(FromUninstall)); all.AddRange(Try(FromGameBar)); all.AddRange(Try(FromFolders));
   var list = Merge(all);
   System.Threading.Tasks.Parallel.ForEach(list.Where(g => g.Exe == "" || !File.Exists(g.Exe)), new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 4 }, g => g.Exe = MainExe(g.Dir));
   list.InsertRange(0, Try(FromEpicLauncher));
   list.RemoveAll(g => g.Exe == "");   // a folder left behind by an uninstalled game
   return list;
  }
  internal static List<Game> Manual(IEnumerable<string> lines) => (lines ?? Array.Empty<string>()).Select(l => l.Split('|')).Where(f => f.Length == 2 && File.Exists(f[1])).Select(f => FromExe(f[1], "Added", f[0])).ToList();
 }
}
