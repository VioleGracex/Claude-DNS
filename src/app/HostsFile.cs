// The whole Windows hosts file: read, save as one piece, and keep the earlier versions.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace AntigravityGeminiDns {
 internal static class HostsFile {
  public const int MaxBytes = 8 * 1024 * 1024, Keep = 20;
  public sealed class Snapshot { public bool Exists; public byte[] Bytes = Array.Empty<byte>(); public string Text = "", Hash = "-"; public bool Utf8 = true, Bom; }

  public static string HashOf(byte[] b) => b == null ? "-" : Convert.ToHexString(SHA256.HashData(b));
  internal static Snapshot Read(string path = null) {
   path ??= SiteDoctor.HostsPath; var s = new Snapshot(); if (!File.Exists(path)) return s;
   s.Exists = true; s.Bytes = File.ReadAllBytes(path); s.Hash = HashOf(s.Bytes);
   if (s.Bytes.Length > MaxBytes) throw new IOException("The hosts file is larger than 8 MB");
   if (Utf16(s.Bytes)) throw new IOException("The hosts file is saved as UTF-16, which Windows does not read. Save it as plain text first.");
   s.Bom = s.Bytes.Length >= 3 && s.Bytes[0] == 0xEF && s.Bytes[1] == 0xBB && s.Bytes[2] == 0xBF;
   try { s.Text = new UTF8Encoding(false, true).GetString(s.Bytes, s.Bom ? 3 : 0, s.Bytes.Length - (s.Bom ? 3 : 0)); }
   catch (DecoderFallbackException) { s.Utf8 = false; s.Text = Encoding.Latin1.GetString(s.Bytes); }   // an old code page: every byte stays what it was
   return s;
  }
  static bool Utf16(byte[] b) => b.Length >= 2 && (b[0] == 0xFF && b[1] == 0xFE || b[0] == 0xFE && b[1] == 0xFF);
  // the edited text in the encoding the file already has
  internal static byte[] Encode(string text, Snapshot like) {
   if (text.Contains('\0')) throw new ArgumentException("The text contains characters a hosts file cannot have");
   if (!like.Utf8) { if (text.Any(c => c > 0xFF)) throw new ArgumentException("This hosts file uses an old encoding. Use Latin letters in new comments."); return Encoding.Latin1.GetBytes(text); }
   var b = new UTF8Encoding(false).GetBytes(text); return like.Bom ? new byte[] { 0xEF, 0xBB, 0xBF }.Concat(b).ToArray() : b;
  }
  // Names the Bridge and the Claude guard look after: lines that are already there may stay or go, new ones or changed ones may not come in.
  internal static string Refuse(string before, string after) {
   var had = new HashSet<string>(All(before).Select(e => e.Host + " " + e.Ip), StringComparer.OrdinalIgnoreCase);
   foreach (var e in All(after)) {
    if (had.Contains(e.Host + " " + e.Ip)) continue;
    if (AnthropicRoute.IsAnthropicName(e.Host) || DirectApps.BridgeOwned(e.Host)) return e.Host + " belongs to the Bridge and cannot be pinned";
    if (IPAddress.TryParse(e.Ip, out var ip) && AppProbe.IsDirectAnthropicIp(ip)) return e.Ip + " belongs to Claude and cannot be pinned";
   }
   return null;
  }
  // every active name, repeated ones too
  internal static IEnumerable<(string Host, string Ip)> All(string text) {
   foreach (var raw in (text ?? "").Split('\n')) {
    int h = raw.IndexOf('#'); var f = (h >= 0 ? raw.Substring(0, h) : raw).Trim('\uFEFF').Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
    if (f.Length > 1) foreach (var n in f.Skip(1)) yield return (n.ToLowerInvariant().TrimEnd('.'), f[0]);
   }
  }

  // Written beside the file and swapped in whole, then read back. next = null deletes the file.
  internal static void Swap(string path, byte[] next) {
   bool there = File.Exists(path); FileAttributes at = there ? File.GetAttributes(path) : FileAttributes.Normal;
   bool ro = there && (at & FileAttributes.ReadOnly) != 0; string tmp = path + ".aidns-new";
   if (ro) File.SetAttributes(path, at & ~FileAttributes.ReadOnly);
   try {
    if (next == null) File.Delete(path);
    else {
     Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(tmp, next);
     if (there) File.Replace(tmp, path, null); else File.Move(tmp, path);
    }
    if (next == null ? File.Exists(path) : !File.Exists(path) || !File.ReadAllBytes(path).SequenceEqual(next)) throw new IOException("The hosts file did not keep the change. An antivirus may protect it.");
   } finally {
    try { File.Delete(tmp); } catch { }
    if (ro && File.Exists(path)) File.SetAttributes(path, at);
   }
  }

  // ---------- earlier versions ----------
  public static string HistoryDir => Path.Combine(Zapret.DataDir, "hosts-history");
  internal static void Remember(string path, string dir) {
   if (!File.Exists(path)) return;
   byte[] now = File.ReadAllBytes(path); Directory.CreateDirectory(dir);
   var old = Files(dir); if (old.Length > 0 && File.ReadAllBytes(old[0]).SequenceEqual(now)) return;
   File.WriteAllBytes(Path.Combine(dir, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".txt"), now);
   foreach (var f in Files(dir).Skip(Keep)) File.Delete(f);
  }
  internal static string[] Files(string dir) => !Directory.Exists(dir) ? Array.Empty<string>() : Directory.GetFiles(dir, "*.txt").Where(f => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f), @"^\d{8}-\d{6}-\d{3}\.txt$")).OrderByDescending(f => f, StringComparer.Ordinal).ToArray();

  // ---------- elevated: AiDns.exe --zapret <id> hostsfile <file with the new text> <its hash> <hash of the hosts file it was made from> [noflush] ----------
  public static (bool, string) ElevatedSave(string file, string hash, string basedOn, bool flush = true) {
   string r = Save(SiteDoctor.HostsPath, file, hash, basedOn, HistoryDir);
   if (flush) GamePins.FlushDns();
   return (true, r);
  }
  internal static string Save(string path, string file, string hash, string basedOn, string history) {
   if (new FileInfo(file).Length > MaxBytes) throw new ArgumentException("The text is larger than 8 MB");
   byte[] next = File.ReadAllBytes(file);
   if (HashOf(next) != hash) throw new InvalidOperationException("The text changed on its way to the admin helper. Nothing was saved.");
   var now = Read(path);
   if (now.Hash != basedOn) throw new InvalidOperationException("The hosts file was changed by another program meanwhile. Nothing was saved.");
   string bad = Refuse(now.Text, Encoding.Latin1.GetString(next)); if (bad != null) throw new ArgumentException(bad);
   if (Utf16(next)) throw new ArgumentException("The text contains characters a hosts file cannot have");
   Remember(path, history); Swap(path, next);
   return "Hosts file saved";
  }
 }

 // What the last check found for each line ("name address"), kept between starts so the Hosts page has an answer at once.
 internal sealed class HostsStatus {
  public sealed class Item { public bool ok { get; set; } public int ms { get; set; } public string note { get; set; } = ""; public long at { get; set; } }   // at = Unix milliseconds
  public const long Fresh = 5 * 60_000, KeepFor = 30L * 86_400_000;
  readonly string file; public Dictionary<string, Item> Items { get; } = new(StringComparer.OrdinalIgnoreCase);
  public static string DefaultFile => Path.Combine(AppSettings.UserDataDir, "hosts-status.json");
  public HostsStatus(string path) {
   file = path;
   try { if (File.Exists(path)) foreach (var (k, v) in System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, Item>>(File.ReadAllText(path)) ?? new()) if (v != null) Items[k] = v; } catch { }   // unreadable = nothing known yet
  }
  public static string Key(string host, string ip) => host.ToLowerInvariant() + " " + ip;
  // Oldest first; a result from the future (the clock was changed) is not trusted
  public List<(string Host, string Ip)> Due(IEnumerable<(string Host, string Ip)> lines, long now, bool all, int max) =>
   lines.Distinct().Select(e => (E: e, At: Items.TryGetValue(Key(e.Host, e.Ip), out var i) && i.at <= now ? i.at : 0)).Where(x => all || now - x.At >= Fresh).OrderBy(x => x.At).Take(max).Select(x => x.E).ToList();
  public void Save(IEnumerable<(string Host, string Ip)> lines, long now) {
   var live = new HashSet<string>(lines.Select(e => Key(e.Host, e.Ip)), StringComparer.OrdinalIgnoreCase);
   foreach (var k in Items.Where(x => !live.Contains(x.Key) || now - x.Value.at > KeepFor).Select(x => x.Key).ToArray()) Items.Remove(k);
   try { Directory.CreateDirectory(Path.GetDirectoryName(file)!); string tmp = file + ".tmp"; File.WriteAllText(tmp, System.Text.Json.JsonSerializer.Serialize(Items)); File.Move(tmp, file, true); } catch (Exception ex) { FileLog.Write("HOSTS", "WARN", "check results not kept: " + ex.Message); }
  }
 }
}
