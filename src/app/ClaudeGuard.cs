using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace AntigravityGeminiDns {
 public static class ClaudeGuard {
  [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
  static extern bool QueryFullProcessImageNameW(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

  internal static string TryGetProcessPath(Process p) {
   try {
    var sb = new StringBuilder(1024);
    int len = sb.Capacity;
    if (QueryFullProcessImageNameW(p.Handle, 0, sb, ref len) && len > 0) {
     return sb.ToString(0, len);
    }
   } catch { }
   try {
    return p.MainModule?.FileName;
   } catch {
    return null;
   }
  }

  internal static bool IsClaudeProcess(string processName, string exePath) {
   if (string.IsNullOrWhiteSpace(processName)) return false;
   string name = processName.Trim();
   if (string.Equals(name, "ClaudeDns", StringComparison.OrdinalIgnoreCase) || AppInfo.IsOwnExeName(name)) return false;

   if (!string.IsNullOrWhiteSpace(exePath)) {
    string full = exePath.Replace('/', '\\');
    string file = Path.GetFileName(full);
    if (string.Equals(file, "ClaudeDns.exe", StringComparison.OrdinalIgnoreCase) || AppInfo.IsOwnExeName(Path.GetFileNameWithoutExtension(file))) return false;
    if (string.Equals(file, "claude.exe", StringComparison.OrdinalIgnoreCase)) return true;
    if (full.IndexOf(@"\AnthropicClaude\", StringComparison.OrdinalIgnoreCase) >= 0) return true;
    if (full.IndexOf(@"\claude-desktop\", StringComparison.OrdinalIgnoreCase) >= 0) return true;
    if (full.IndexOf(@"\WindowsApps\Claude_", StringComparison.OrdinalIgnoreCase) >= 0) return true;
    return false;
   }

   // Fallback when path cannot be read (e.g. different integrity level): match exact process name "Claude" / "claude"
   return string.Equals(name, "claude", StringComparison.OrdinalIgnoreCase);
  }

  public static string[] CloseRunningClaude() {
   var closed = new List<string>();
   int selfPid = Environment.ProcessId;
   foreach (var proc in Process.GetProcesses()) {
    using (proc) {
     try {
      if (proc.Id == selfPid) continue;
      string pname = proc.ProcessName;
      if (pname.IndexOf("claude", StringComparison.OrdinalIgnoreCase) < 0) continue;
      string path = TryGetProcessPath(proc);
      if (!IsClaudeProcess(pname, path)) continue;
      try {
       proc.Kill(entireProcessTree: true);
      } catch {
       proc.Kill();
      }
      closed.Add(string.IsNullOrWhiteSpace(path) ? pname : Path.GetFileName(path));
     } catch { }
    }
   }
   return closed.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
  }

  public static string[] DiscoverClaudeExecutables() {
   var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   void AddIfExists(string path) {
    try {
     if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) {
      found.Add(Path.GetFullPath(path));
     }
    } catch { }
   }

   try {
    string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    string progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

    // Claude Desktop standard & Squirrel/Electron paths
    string anthropicDir = Path.Combine(localApp, "AnthropicClaude");
    AddIfExists(Path.Combine(anthropicDir, "claude.exe"));
    if (Directory.Exists(anthropicDir)) {
     foreach (string sub in Directory.EnumerateDirectories(anthropicDir, "app-*")) {
      AddIfExists(Path.Combine(sub, "claude.exe"));
      AddIfExists(Path.Combine(sub, "Claude.exe"));
     }
    }
    AddIfExists(Path.Combine(localApp, @"Programs\claude-desktop\Claude.exe"));
    AddIfExists(Path.Combine(localApp, @"Programs\Claude\Claude.exe"));
    AddIfExists(Path.Combine(progFiles, @"Claude\Claude.exe"));

    // Claude Desktop MSIX / Microsoft Store package paths
    try {
     string winApps = Path.Combine(progFiles, "WindowsApps");
     if (Directory.Exists(winApps)) {
      foreach (string pkgDir in Directory.EnumerateDirectories(winApps, "Claude_*")) {
       AddIfExists(Path.Combine(pkgDir, @"app\Claude.exe"));
       AddIfExists(Path.Combine(pkgDir, "Claude.exe"));
      }
     }
    } catch { }

    // Claude Desktop bundled Claude Code CLI binaries
    try {
     string claudeData = Path.Combine(localApp, "Claude-Data");
     if (Directory.Exists(claudeData)) {
      foreach (string profileDir in Directory.EnumerateDirectories(claudeData, "claude_*")) {
       string ccRoot = Path.Combine(profileDir, "claude-code");
       if (!Directory.Exists(ccRoot)) continue;
       foreach (string verDir in Directory.EnumerateDirectories(ccRoot)) {
        AddIfExists(Path.Combine(verDir, "claude.exe"));
        foreach (string hashDir in Directory.EnumerateDirectories(verDir)) {
         AddIfExists(Path.Combine(hashDir, "claude.exe"));
        }
       }
      }
     }
    } catch { }

    // Claude CLI (Claude Code) paths
    AddIfExists(Path.Combine(userProfile, @".local\bin\claude.exe"));
    AddIfExists(Path.Combine(appData, @"npm\claude.exe"));
    AddIfExists(Path.Combine(localApp, @"Programs\claude\claude.exe"));

    foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')) {
     if (string.IsNullOrWhiteSpace(dir)) continue;
     AddIfExists(Path.Combine(dir.Trim(), "claude.exe"));
    }
   } catch { }

   // Also include any currently running Claude executable paths
   int selfPid = Environment.ProcessId;
   foreach (var proc in Process.GetProcesses()) {
    using (proc) {
     try {
      if (proc.Id == selfPid) continue;
      if (proc.ProcessName.IndexOf("claude", StringComparison.OrdinalIgnoreCase) < 0) continue;
      string path = TryGetProcessPath(proc);
      if (IsClaudeProcess(proc.ProcessName, path)) AddIfExists(path);
     } catch { }
    }
   }

   return found.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
  }
 }
}
