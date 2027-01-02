using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 // Live Smart DNS catalog from shurshick/SmartDNS_Manager (MIT), re-checked by its GitHub Actions every ~6 h.
 // Read-only: it only labels AI DNS's own built-in resolvers and lists endpoints AI DNS does not carry yet.
 // It never adds a resolver to the bridge (built-ins keep their pinned IPs and reviewed evidence).
 internal static class LiveCatalog {
  static readonly string[] Urls = {
   "https://raw.githubusercontent.com/shurshick/SmartDNS_Manager/main/manager/dns-ai/providers.json",
   "https://cdn.jsdelivr.net/gh/shurshick/SmartDNS_Manager@main/manager/dns-ai/providers.json",
  };

  public sealed class Entry {
   public string provider { get; set; } = "";
   public string name { get; set; } = "";
   public string protocol { get; set; } = "";
   public string url { get; set; } = "";
   public string status { get; set; } = "";     // confirmed / experimental / unavailable / retired
   public string reach { get; set; } = "";      // reachable / unreachable / ""
   public string[] services { get; set; } = Array.Empty<string>();
   public string ours { get; set; } = "";       // matching built-in profile id, if any
  }
  public sealed class Snapshot {
   public string time { get; set; } = "";
   public string error { get; set; } = "";
   public List<Entry> entries { get; set; } = new();
  }

  static string CacheFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppIdentity.StorageName, "smartdns-catalog.json");

  public static Snapshot Load() {
   try { var s = JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(CacheFile)); if (s != null) { Match(s); return s; } } catch { }
   return null;
  }

  public static bool Stale(Snapshot s) => s == null || !DateTime.TryParse(s.time, out var t) || (DateTime.Now - t).TotalHours >= 6;

  public static async Task<Snapshot> RefreshAsync(CancellationToken ct) {
   var snap = new Snapshot { time = DateTime.Now.ToString("yyyy-MM-dd HH:mm") };
   string body = null, err = "";
   using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
   http.DefaultRequestHeaders.UserAgent.ParseAdd("AiDns/" + (typeof(LiveCatalog).Assembly.GetName().Version?.ToString(3) ?? "0"));
   foreach (var u in Urls) {
    try { body = await http.GetStringAsync(u, ct); if (body.Length > 0 && body.Length < 2_000_000) break; body = null; }
    catch (Exception ex) { err = ex.Message; }
   }
   if (body == null) { snap.error = "Could not download the catalog: " + err; return snap; }
   try {
    using var doc = JsonDocument.Parse(body);
    foreach (var p in doc.RootElement.GetProperty("providers").EnumerateArray()) {
     if (p.TryGetProperty("enabled", out var en) && en.ValueKind == JsonValueKind.False) continue;
     string pid = Str(p, "id"), pname = Str(p, "name");
     if (!p.TryGetProperty("endpoints", out var eps)) continue;
     foreach (var e in eps.EnumerateArray()) {
      string url = Str(e, "url");
      if (url.Length == 0 || url.Length > 200) continue;
      snap.entries.Add(new Entry {
       provider = Clip(pid, 40), name = Clip(pname, 60), protocol = Clip(Str(e, "protocol"), 8), url = url,
       status = Clip(Str(e, "status"), 20), reach = Clip(Str(e, "reachability"), 20),
       services = e.TryGetProperty("services", out var sv) && sv.ValueKind == JsonValueKind.Array ? sv.EnumerateArray().Select(x => Clip(x.GetString() ?? "", 20)).Take(8).ToArray() : Array.Empty<string>(),
      });
      if (snap.entries.Count >= 300) break;
     }
    }
   } catch (Exception ex) { snap.error = "Catalog format changed: " + ex.Message; return snap; }
   Match(snap);
   try { Directory.CreateDirectory(Path.GetDirectoryName(CacheFile)); File.WriteAllText(CacheFile, JsonSerializer.Serialize(snap)); } catch { }
   return snap;
  }

  static string Str(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
  static string Clip(string s, int n) => s.Length > n ? s.Substring(0, n) : s;

  // https://host[:port]/path, compared without trailing slash and default port
  static string Key(string url) {
   if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) return "";
   return (u.IdnHost + (u.IsDefaultPort ? "" : ":" + u.Port) + u.AbsolutePath.TrimEnd('/')).ToLowerInvariant();
  }

  static void Match(Snapshot s) {
   var ours = new Dictionary<string, string>();
   foreach (var p in ProfileCatalog.BuiltIn.Profiles) { var k = Key(p.Template ?? ""); if (k.Length > 0) ours[k] = p.Id; }
   foreach (var e in s.entries) e.ours = e.protocol == "doh" && ours.TryGetValue(Key(e.url), out var id) ? id : "";
  }

  public static Entry For(Snapshot s, string profileId) =>
   s?.entries.FirstOrDefault(e => string.Equals(e.ours, profileId, StringComparison.OrdinalIgnoreCase));
 }
}
