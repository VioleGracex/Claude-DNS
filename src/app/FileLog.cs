using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace AntigravityGeminiDns {
 // Full persistent log: %LOCALAPPDATA%\ClaudeDnsBridge\logs\aidns-YYYY-MM-DD.log.
 // Every app event, toast, UI command, raw engine output and crash goes here (the chatty TG proxy lines go to aidns-tg-*.log),
 // so a session can be handed over for a fix. Secrets (32+ hex runs, proxy secrets) are masked.
 // Files rotate at 20 MB (.1, .2 ...) and are kept for 14 days.
 // Lines are written by a thread of their own: the window and the Telegram proxy never wait for the disk. Flush() where the program may end.
 internal static class FileLog {
  public static bool Enabled;   // on in the real window only; self-tests write nothing
  static readonly object gate = new();
  const long MaxBytes = 20L * 1024 * 1024;
  const int KeepDays = 14;
  static bool pruned;

  internal static string FolderForTests;
  public static string Folder => FolderForTests ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppIdentity.StorageName, "logs");
  public static string CurrentFile => Path.Combine(Folder, $"aidns-{DateTime.Now:yyyy-MM-dd}.log");

  static readonly System.Collections.Generic.HashSet<string> secrets = new();
  // values that must never reach the file (e.g. the TG proxy secret); hashes and operation ids stay readable
  public static void AddSecret(string value) { if (!string.IsNullOrEmpty(value) && value.Length >= 8) lock (secrets) secrets.Add(value); }

  static string Mask(string s) {
   if (string.IsNullOrEmpty(s)) return s ?? "";
   s = Regex.Replace(s, @"secret=(dd|ee)?[0-9a-fA-F]{16,}", "secret=<hidden>");
   s = Regex.Replace(s, @"(--secret\s+)[0-9a-fA-F]{16,}", "$1<hidden>");
   string[] list; lock (secrets) list = secrets.ToArray();   // not the file lock: that one is held while the disk works
   foreach (var v in list) s = s.Replace(v, "<hidden>", StringComparison.OrdinalIgnoreCase);
   return s;
  }

  public static void Write(string source, string level, string msg) {
   if (!Enabled) return;
   try {
    string text = Mask(msg ?? "").Replace("\r\n", "\n").TrimEnd();
    // multi-line payloads (raw engine JSON, stack traces) stay readable: continuation lines are indented
    text = text.Replace("\n", "\n" + new string(' ', 34));
    string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level,-5} {source,-6} {text}{Environment.NewLine}";
    string path = source == "TG" ? Path.Combine(Folder, $"aidns-tg-{DateTime.Now:yyyy-MM-dd}.log") : CurrentFile;
    lock (waiting) {
     if (waiting.Count >= MaxWaiting) { lost++; return; }   // the disk stands still: memory must not grow without end
     waiting.Enqueue((path, line));
     if (writer == null) { AppDomain.CurrentDomain.ProcessExit += (_, _) => Flush(); writer = new System.Threading.Thread(WriteLoop) { IsBackground = true, Name = "AI DNS log" }; writer.Start(); }
     System.Threading.Monitor.Pulse(waiting);
    }
    if (level == "CRASH") Flush();
   } catch { }
  }

  const int MaxWaiting = 20000;
  static readonly System.Collections.Generic.Queue<(string Path, string Line)> waiting = new();
  static System.Threading.Thread writer; static int lost;
  static void WriteLoop() {
   while (true) {
    lock (waiting) while (waiting.Count == 0) System.Threading.Monitor.Wait(waiting);
    Flush();
    System.Threading.Thread.Sleep(200);   // lines that come close together share one write
   }
  }
  // Writes everything still waiting, in order. Takes the lines inside the file lock, so two callers cannot swap them.
  public static void Flush() {
   try {
    lock (gate) {
     (string Path, string Line)[] now; int gone;
     lock (waiting) { now = waiting.ToArray(); waiting.Clear(); gone = lost; lost = 0; }
     if (now.Length == 0) return;
     Directory.CreateDirectory(Folder);
     if (!pruned) { pruned = true; Prune(); }
     foreach (var part in now.GroupBy(x => x.Path)) try {
      var fi = new FileInfo(part.Key);
      if (fi.Exists && fi.Length > MaxBytes) Rotate(part.Key);
      File.AppendAllText(part.Key, string.Concat(part.Select(x => x.Line)) + (gone > 0 ? $"({gone} lines were not written: the disk did not keep up){Environment.NewLine}" : ""), new UTF8Encoding(false));
     } catch { }
    }
   } catch { }
  }

  public static void Exception(string source, string where, Exception e) => Write(source, "CRASH", where + ": " + e);

  static void Rotate(string path) {
   for (int i = 9; i >= 1; i--) {
    string from = i == 1 ? path : path + "." + (i - 1), to = path + "." + i;
    try { if (File.Exists(to)) File.Delete(to); if (File.Exists(from)) File.Move(from, to); } catch { }
   }
  }

  static void Prune() {
   try {
    foreach (var f in Directory.GetFiles(Folder, "aidns-*.log*"))
     if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-KeepDays)) try { File.Delete(f); } catch { }
   } catch { }
  }

  // last N lines of today's log, used by "Copy report"
  public static string Tail(int lines) {
   try {
    Flush();
    lock (gate) {
     if (!File.Exists(CurrentFile)) return "";
     using var fs = new FileStream(CurrentFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
     using var sr = new StreamReader(fs, Encoding.UTF8);
     var all = sr.ReadToEnd().Split('\n');
     return string.Join("\n", all.Skip(Math.Max(0, all.Length - lines)));
    }
   } catch { return ""; }
  }
 }
}
