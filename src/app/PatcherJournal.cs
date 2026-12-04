using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace AntigravityGeminiDns {
 public sealed class PatcherException : IOException {
  public string Code { get; }
  public PatcherException(string code, string message, Exception inner = null)
   : base(message ?? code, inner) {
   Code = code;
  }
 }

 // Handle-based reparse point and atomic file primitives shared across Patcher modules.
 // Opens files/directories with FILE_FLAG_OPEN_REPARSE_POINT and validates FileAttributeTagInfo
 // on the open handle to prevent symlink/junction TOCTOU attacks.
 internal static class PatcherNativeIo {
  const uint GENERIC_READ = 0x80000000;
  const uint GENERIC_WRITE = 0x40000000;
  const uint FILE_READ_ATTRIBUTES = 0x0080;
  const uint FILE_SHARE_READ = 0x00000001;
  const uint FILE_SHARE_WRITE = 0x00000002;
  const uint FILE_SHARE_DELETE = 0x00000004;
  const uint CREATE_NEW = 1;
  const uint OPEN_EXISTING = 3;
  const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;
  const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x00000400;
  const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
  const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
  const uint FILE_FLAG_WRITE_THROUGH = 0x80000000;
  const uint TH32CS_SNAPPROCESS = 0x00000002;
  const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
  const int FileAttributeTagInfo = 9;
  const int ERROR_ACCESS_DENIED = 5;
  const int ERROR_SHARING_VIOLATION = 32;
  const int ERROR_LOCK_VIOLATION = 33;
  const int ERROR_HANDLE_DISK_FULL = 39;
  const int ERROR_DISK_FULL = 112;

  [StructLayout(LayoutKind.Sequential)]
  struct FILE_ATTRIBUTE_TAG_INFO {
   public uint FileAttributes;
   public uint ReparseTag;
  }

  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
  struct PROCESSENTRY32W {
   public uint dwSize;
   public uint cntUsage;
   public uint th32ProcessID;
   public IntPtr th32DefaultHeapID;
   public uint th32ModuleID;
   public uint cntThreads;
   public uint th32ParentProcessID;
   public int pcPriClassBase;
   public uint dwFlags;
   [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
   public string szExeFile;
  }

  [DllImport("kernel32.dll", SetLastError = true)]
  static extern SafeFileHandle CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

  [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
  static extern bool Process32FirstW(SafeFileHandle hSnapshot, ref PROCESSENTRY32W lppe);

  [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
  static extern bool Process32NextW(SafeFileHandle hSnapshot, ref PROCESSENTRY32W lppe);

  [DllImport("kernel32.dll", SetLastError = true)]
  static extern SafeFileHandle OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

  [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
  static extern bool QueryFullProcessImageNameW(SafeFileHandle hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

  internal static List<(uint Pid, string Name, string Path)> FindRunningProcessesUsingPath(
   string targetPath,
   bool includeParentElectronApp = false,
   bool includeUpdater = false
  ) {
   var hits = new List<(uint Pid, string Name, string Path)>();
   if (string.IsNullOrWhiteSpace(targetPath)) return hits;
   string canonicalTarget;
   try { canonicalTarget = Path.GetFullPath(targetPath); } catch { return hits; }

   string appRoot = null;
   if (includeParentElectronApp) {
    // Walk up from ...\resources\app\out\main.js (or ...\resources\app\main.js) to the Electron install root containing the host .exe.
    string dir = Path.GetDirectoryName(canonicalTarget);
    for (int depth = 0; depth < 4 && !string.IsNullOrEmpty(dir); depth++) {
     string name = Path.GetFileName(dir);
     if (string.Equals(name, "resources", StringComparison.OrdinalIgnoreCase)) {
      appRoot = Path.GetDirectoryName(dir);
      break;
     }
     dir = Path.GetDirectoryName(dir);
    }
    if (!string.IsNullOrEmpty(appRoot)) appRoot = appRoot.TrimEnd('\\') + "\\";
   }

   string localApp = null;
   if (includeUpdater) {
    try { localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); } catch { }
   }

   uint currentPid = (uint)Environment.ProcessId;
   try {
    using var snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (snap == null || snap.IsInvalid) return hits;
    var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
    if (!Process32FirstW(snap, ref entry)) return hits;
    var sb = new StringBuilder(1024);
    do {
     if (entry.th32ProcessID == 0 || entry.th32ProcessID == currentPid) continue;
     string procPath = null;
     try {
      using var proc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, entry.th32ProcessID);
      if (proc != null && !proc.IsInvalid) {
       sb.Clear();
       uint len = (uint)sb.Capacity;
       if (QueryFullProcessImageNameW(proc, 0, sb, ref len) && len > 0) {
        procPath = sb.ToString(0, (int)len);
       }
      }
     } catch { }
     if (string.IsNullOrEmpty(procPath)) continue;

     bool matched = string.Equals(procPath, canonicalTarget, StringComparison.OrdinalIgnoreCase);
     if (!matched && !string.IsNullOrEmpty(appRoot) && procPath.StartsWith(appRoot, StringComparison.OrdinalIgnoreCase)) {
      matched = true;
     }
     if (!matched && includeUpdater && !string.IsNullOrEmpty(localApp) &&
         procPath.StartsWith(localApp, StringComparison.OrdinalIgnoreCase) &&
         procPath.IndexOf("antigravity", StringComparison.OrdinalIgnoreCase) >= 0 &&
         procPath.IndexOf("-updater\\pending\\", StringComparison.OrdinalIgnoreCase) >= 0) {
      matched = true;
     }
     if (matched) {
      hits.Add((entry.th32ProcessID, entry.szExeFile ?? Path.GetFileName(procPath), procPath));
     }
    } while (Process32NextW(snap, ref entry));
   } catch { }
   return hits;
  }

  [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
  static extern SafeFileHandle CreateFileW(
   string lpFileName,
   uint dwDesiredAccess,
   uint dwShareMode,
   IntPtr lpSecurityAttributes,
   uint dwCreationDisposition,
   uint dwFlagsAndAttributes,
   IntPtr hTemplateFile);

  [DllImport("kernel32.dll", SetLastError = true)]
  static extern bool GetFileInformationByHandleEx(
   SafeFileHandle hFile,
   int FileInformationClass,
   out FILE_ATTRIBUTE_TAG_INFO lpFileInformation,
   int dwBufferSize);

  internal static void AssertHandleNotReparse(SafeFileHandle handle, string path, bool expectDirectory) {
   if (handle == null || handle.IsInvalid) {
    throw new PatcherException(PatcherCodes.ReadFailed, "Invalid handle for " + path);
   }
   if (!GetFileInformationByHandleEx(handle, FileAttributeTagInfo, out var info, Marshal.SizeOf<FILE_ATTRIBUTE_TAG_INFO>())) {
    int err = Marshal.GetLastWin32Error();
    throw new PatcherException(PatcherCodes.ReadFailed, $"Failed to inspect handle attributes for {path} (Win32={err})", new Win32Exception(err));
   }
   if ((info.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0) {
    throw new PatcherException(PatcherCodes.SymlinkOrReparseRejected, "Symlink or reparse point refused: " + path);
   }
   bool isDir = (info.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0;
   if (expectDirectory && !isDir) {
    throw new PatcherException(PatcherCodes.ReadFailed, "Expected directory but found file: " + path);
   }
   if (!expectDirectory && isDir) {
    throw new PatcherException(PatcherCodes.ReadFailed, "Expected file but found directory: " + path);
   }
  }

  // Walks every existing path segment from root down to fullPath (or parent if allowMissingTail)
  // using FILE_FLAG_OPEN_REPARSE_POINT + GetFileInformationByHandleEx.
  internal static void VerifyNoReparseInPath(string fullPath, bool allowMissingTail = false) {
   string canonical = Path.GetFullPath(fullPath);
   string root = Path.GetPathRoot(canonical);
   if (string.IsNullOrEmpty(root)) throw new ArgumentException("Path must be rooted: " + fullPath);

   var segments = new List<string>();
   string cur = canonical;
   while (!string.IsNullOrEmpty(cur) && !string.Equals(cur, root, StringComparison.OrdinalIgnoreCase)) {
    segments.Add(cur);
    cur = Path.GetDirectoryName(cur);
   }
   segments.Reverse();

   // Check root directory attributes (e.g. C:\) when accessible.
   using (var rootHandle = CreateFileW(root, FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero)) {
    if (!rootHandle.IsInvalid) {
     AssertHandleNotReparse(rootHandle, root, expectDirectory: true);
    }
   }

   for (int i = 0; i < segments.Count; i++) {
    string seg = segments[i];
    bool isLast = i == segments.Count - 1;
    bool existsDir = Directory.Exists(seg);
    bool existsFile = !existsDir && File.Exists(seg);
    if (!existsDir && !existsFile) {
     // Even a dangling symlink/junction may have ReparsePoint attribute without Directory/File.Exists returning true.
     using var probe = CreateFileW(seg, FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
     if (!probe.IsInvalid) {
      if (GetFileInformationByHandleEx(probe, FileAttributeTagInfo, out var tag, Marshal.SizeOf<FILE_ATTRIBUTE_TAG_INFO>()) &&
          (tag.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0) {
       throw new PatcherException(PatcherCodes.SymlinkOrReparseRejected, "Symlink or reparse point refused: " + seg);
      }
     }
     if (allowMissingTail) return;
     throw new FileNotFoundException("Path segment missing: " + seg, seg);
    }

    uint flags = FILE_FLAG_OPEN_REPARSE_POINT | (existsDir ? FILE_FLAG_BACKUP_SEMANTICS : 0);
    using var h = CreateFileW(seg, FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, IntPtr.Zero, OPEN_EXISTING, flags, IntPtr.Zero);
    if (h.IsInvalid) {
     int err = Marshal.GetLastWin32Error();
     if (err == ERROR_ACCESS_DENIED) throw new UnauthorizedAccessException("Access denied inspecting path: " + seg);
     if (allowMissingTail && isLast) return;
     throw new PatcherException(PatcherCodes.ReadFailed, $"Cannot inspect path {seg} (Win32={err})", new Win32Exception(err));
    }
    AssertHandleNotReparse(h, seg, expectDirectory: existsDir);
   }
  }

  internal static byte[] ReadAllBytesSafe(string fullPath, out string sha256) {
   string canonical = Path.GetFullPath(fullPath);
   VerifyNoReparseInPath(canonical, allowMissingTail: false);

   var h = CreateFileW(canonical, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_DELETE, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
   if (h.IsInvalid) {
    int err = Marshal.GetLastWin32Error();
    if (err == ERROR_SHARING_VIOLATION || err == ERROR_LOCK_VIOLATION) {
     h.Dispose();
     // Retry read with full share if another reader/writer permits read-sharing during scan, still verifying handle reparse bit.
     h = CreateFileW(canonical, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
     if (h.IsInvalid) {
      int err2 = Marshal.GetLastWin32Error();
      h.Dispose();
      if (err2 == ERROR_ACCESS_DENIED) throw new UnauthorizedAccessException("Access denied reading: " + canonical);
      if (err2 == ERROR_SHARING_VIOLATION || err2 == ERROR_LOCK_VIOLATION) throw new PatcherException(PatcherCodes.TargetInUse, "Target file is exclusively locked by another process: " + canonical, new Win32Exception(err2));
      throw new PatcherException(PatcherCodes.ReadFailed, $"Cannot open {canonical} (Win32={err2})", new Win32Exception(err2));
     }
    } else {
     h.Dispose();
     if (err == ERROR_ACCESS_DENIED) throw new UnauthorizedAccessException("Access denied reading: " + canonical);
     throw new PatcherException(PatcherCodes.ReadFailed, $"Cannot open {canonical} (Win32={err})", new Win32Exception(err));
    }
   }

   using (h) {
    AssertHandleNotReparse(h, canonical, expectDirectory: false);
    using var fs = new FileStream(h, FileAccess.Read, 65536, isAsync: false);
    if (fs.Length > 512L * 1024 * 1024) {
     throw new PatcherException(PatcherCodes.ReadFailed, "Target file exceeds 512 MiB safety limit: " + canonical);
    }
    byte[] data = new byte[fs.Length];
    int offset = 0;
    while (offset < data.Length) {
     int read = fs.Read(data, offset, data.Length - offset);
     if (read <= 0) break;
     offset += read;
    }
    if (offset != data.Length) Array.Resize(ref data, offset);
    sha256 = Sha256Hex(data);
    return data;
   }
  }

  internal static string Sha256Hex(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

  internal static (bool InUse, bool NeedsElevation) ProbeWriteAccess(string fullPath) {
   string canonical = Path.GetFullPath(fullPath);
   VerifyNoReparseInPath(canonical, allowMissingTail: false);

   using var h = CreateFileW(canonical, GENERIC_READ | GENERIC_WRITE, 0, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
   if (!h.IsInvalid) {
    AssertHandleNotReparse(h, canonical, expectDirectory: false);
    return (false, false);
   }
   int err = Marshal.GetLastWin32Error();
   if (err == ERROR_SHARING_VIOLATION || err == ERROR_LOCK_VIOLATION) {
    return (true, false);
   }
   if (err == ERROR_ACCESS_DENIED) {
    // On Windows, running PE executables frequently fail GENERIC_WRITE with ERROR_ACCESS_DENIED (5)
    // due to mapped image sections rather than ERROR_SHARING_VIOLATION (32).
    if (FindRunningProcessesUsingPath(canonical, includeParentElectronApp: false, includeUpdater: false).Count > 0) {
     return (true, false);
    }
    // Distinguish user lacking ACL write rights vs DOS ReadOnly attribute.
    bool hasAclWrite = CurrentUserCanWritePath(canonical);
    if (hasAclWrite) {
     try {
      if ((File.GetAttributes(canonical) & FileAttributes.ReadOnly) != 0) {
       return (false, false);
      }
     } catch { }
    }
    return (false, !hasAclWrite);
   }
   throw new PatcherException(PatcherCodes.ReadFailed, $"Write probe failed on {canonical} (Win32={err})", new Win32Exception(err));
  }

  internal static bool CurrentUserCanWritePath(string filePath) {
   try {
    if (Program.IsAdmin()) return true;
    using var identity = WindowsIdentity.GetCurrent();
    if (identity == null) return false;
    string dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
    bool canFile = File.Exists(filePath) && HasAccess(new FileInfo(filePath).GetAccessControl(), identity, FileSystemRights.WriteData | FileSystemRights.AppendData);
    bool canDir = !string.IsNullOrEmpty(dir) && Directory.Exists(dir) && HasAccess(new DirectoryInfo(dir).GetAccessControl(), identity, FileSystemRights.CreateFiles | FileSystemRights.WriteData);
    return canFile && canDir;
   } catch (UnauthorizedAccessException) {
    return false;
   } catch {
    return false;
   }
  }

  static bool HasAccess(FileSystemSecurity security, WindowsIdentity identity, FileSystemRights required) {
   var sids = new HashSet<string>(StringComparer.Ordinal);
   if (identity.User != null) sids.Add(identity.User.Value);
   if (identity.Groups != null) {
    foreach (var g in identity.Groups) sids.Add(g.Value);
   }
   FileSystemRights allowed = 0;
   FileSystemRights denied = 0;
   foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier))) {
    if ((rule.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;
    string sid = rule.IdentityReference.Value;
    if (!sids.Contains(sid)) continue;
    if (rule.AccessControlType == AccessControlType.Deny) denied |= rule.FileSystemRights;
    else if (rule.AccessControlType == AccessControlType.Allow) allowed |= rule.FileSystemRights;
   }
   return (denied & required) == 0 && (allowed & required) == required;
  }

  internal static void AtomicWriteNewOrReplace(string targetPath, byte[] data, string expectedSha256, Func<string, bool> beforeReplaceTestHook = null) {
   string canonical = Path.GetFullPath(targetPath);
   string dir = Path.GetDirectoryName(canonical) ?? throw new ArgumentException("Target has no parent directory.");
   VerifyNoReparseInPath(dir, allowMissingTail: false);

   if (File.Exists(canonical)) {
    VerifyNoReparseInPath(canonical, allowMissingTail: false);
   }

   // Best-effort sweep of stale orphaned temp files (>10 min old) from interrupted prior writes.
   try {
    string prefix = "." + Path.GetFileName(canonical) + ".";
    DateTime cutoff = DateTime.UtcNow.AddMinutes(-10);
    foreach (string orphan in Directory.GetFiles(dir, prefix + "*.agdns.tmp")) {
     try {
      var attrs = File.GetAttributes(orphan);
      if ((attrs & FileAttributes.ReparsePoint) != 0) continue;
      if (File.GetLastWriteTimeUtc(orphan) < cutoff) File.Delete(orphan);
     } catch { }
    }
   } catch { }

   string tempPath = Path.Combine(dir, "." + Path.GetFileName(canonical) + "." + Guid.NewGuid().ToString("N") + ".agdns.tmp");
   try {
    using (var h = CreateFileW(tempPath, GENERIC_READ | GENERIC_WRITE, 0, IntPtr.Zero, CREATE_NEW, FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_WRITE_THROUGH, IntPtr.Zero)) {
     if (h.IsInvalid) {
      int err = Marshal.GetLastWin32Error();
      if (err == ERROR_ACCESS_DENIED) throw new UnauthorizedAccessException("Cannot create staging file in " + dir);
      if (err == ERROR_DISK_FULL || err == ERROR_HANDLE_DISK_FULL) {
       throw new PatcherException(PatcherCodes.InsufficientSpace, L.T("Недостаточно места на диске для записи файла."), new Win32Exception(err));
      }
      throw new PatcherException(PatcherCodes.ReadFailed, $"Cannot create staging file {tempPath} (Win32={err})", new Win32Exception(err));
     }
     AssertHandleNotReparse(h, tempPath, expectDirectory: false);
     using var fs = new FileStream(h, FileAccess.ReadWrite, 65536, isAsync: false);
     try {
      fs.Write(data, 0, data.Length);
      fs.Flush(true);
     } catch (IOException ex) when ((ex.HResult & 0xffff) == ERROR_DISK_FULL || (ex.HResult & 0xffff) == ERROR_HANDLE_DISK_FULL) {
      throw new PatcherException(PatcherCodes.InsufficientSpace, L.T("Недостаточно места на диске для записи файла."), ex);
     }

     if (beforeReplaceTestHook != null && !beforeReplaceTestHook(tempPath)) {
      throw new PatcherException(PatcherCodes.PostWriteVerifyFailed, "Staged temp write aborted by validation hook.");
     }

     fs.Position = 0;
     string actualTempHash = Convert.ToHexString(SHA256.HashData(fs));
     if (!string.Equals(actualTempHash, expectedSha256, StringComparison.OrdinalIgnoreCase)) {
      throw new PatcherException(PatcherCodes.PostWriteVerifyFailed, "Staging temp file SHA-256 verification failed before replace.");
     }
    }

    bool wasReadOnly = false;
    try {
     if (File.Exists(canonical)) {
      VerifyNoReparseInPath(canonical, allowMissingTail: false);
      var attrs = File.GetAttributes(canonical);
      if ((attrs & FileAttributes.ReadOnly) != 0) {
       wasReadOnly = true;
       File.SetAttributes(canonical, attrs & ~FileAttributes.ReadOnly);
      }
      File.Replace(tempPath, canonical, null, ignoreMetadataErrors: true);
     } else {
      File.Move(tempPath, canonical, overwrite: true);
     }
    } catch (IOException ex) when ((ex.HResult & 0xffff) == ERROR_SHARING_VIOLATION || (ex.HResult & 0xffff) == ERROR_LOCK_VIOLATION || (ex.HResult & 0xffff) == 1175 || (ex.HResult & 0xffff) == 1176) {
     throw new PatcherException(PatcherCodes.TargetInUse, "Target file became locked before atomic replace: " + canonical, ex);
    } finally {
     if (wasReadOnly && File.Exists(canonical)) {
      try { File.SetAttributes(canonical, File.GetAttributes(canonical) | FileAttributes.ReadOnly); } catch { }
     }
    }
   } finally {
    try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
   }
  }
 }

 public sealed class PatchJournalEntry {
  public PatchTargetId TargetId { get; set; }
  public string TargetPath { get; set; }
  public string Phase { get; set; }
  public string RuleId { get; set; }
  public string Version { get; set; }
  public string OrigHash { get; set; }
  public string PatchedHash { get; set; }
  public long OrigSize { get; set; }
  public long PatchedSize { get; set; }
  public string CreatedUtc { get; set; }
  public string UpdatedUtc { get; set; }
  public string LastErrorCode { get; set; }
 }

 public sealed class PatchJournalDocument {
  public int Schema { get; set; } = 1;
  public long Generation { get; set; }
  public string WriterVersion { get; set; } = AppInfo.Version;
  public List<PatchJournalEntry> Entries { get; set; } = new List<PatchJournalEntry>();
 }

 internal sealed record PatchJournalSnapshot(
  PatchJournalDocument Document,
  string FileSha256,
  long Generation
 );

 public sealed class PatchJournal {
  const string SystemSid = "S-1-5-18";
  const string AdminsSid = "S-1-5-32-544";
  static readonly Regex Sha256Regex = new Regex("^[A-F0-9]{64}$", RegexOptions.Compiled);

  public static string DefaultVaultRoot => Path.Combine(
   Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
   AppIdentity.StorageName,
   "patcher"
  );

  public static string UserVaultRoot => Path.Combine(
   Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
   AppIdentity.StorageName,
   "patcher"
  );

  internal static bool CanWriteVaultWithoutElevation(string vaultRoot) {
   try {
    string root = Path.GetFullPath(string.IsNullOrWhiteSpace(vaultRoot) ? DefaultVaultRoot : vaultRoot);
    PatcherNativeIo.VerifyNoReparseInPath(root, allowMissingTail: true);
    bool isUserVault = string.Equals(root, Path.GetFullPath(UserVaultRoot), StringComparison.OrdinalIgnoreCase);
    // Never walk up to %ProgramData%: creating %ProgramData%\AntigravityDnsUnlocker non-elevated
    // makes it user-owned and breaks ScriptStore/Engine SYSTEM+Administrators ownership checks.
    if (!Directory.Exists(root)) {
     if (!isUserVault) return false;
     string userBase = Path.GetDirectoryName(root);
     if (string.IsNullOrWhiteSpace(userBase)) return false;
     PatcherNativeIo.VerifyNoReparseInPath(userBase, allowMissingTail: true);
     string probeDir = Directory.Exists(userBase) ? userBase : Path.GetDirectoryName(userBase);
     if (string.IsNullOrWhiteSpace(probeDir) || !Directory.Exists(probeDir)) return false;
     string userProbe = Path.Combine(probeDir, ".agdns-vault-probe-" + Guid.NewGuid().ToString("N"));
     using (new FileStream(userProbe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
     return true;
    }
    string probe = Path.Combine(root, ".agdns-vault-probe-" + Guid.NewGuid().ToString("N"));
    using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
    return true;
   } catch {
    return false;
   }
  }

  internal static string ResolveEffectiveVaultRoot(string explicitVaultRoot, string targetPath) {
   if (!string.IsNullOrWhiteSpace(explicitVaultRoot)) return Path.GetFullPath(explicitVaultRoot);

   bool userWritableTarget = !string.IsNullOrWhiteSpace(targetPath) && PatcherNativeIo.CurrentUserCanWritePath(targetPath);
   if (Program.IsAdmin()) {
    if (!string.IsNullOrWhiteSpace(targetPath) && Directory.Exists(UserVaultRoot)) {
     try {
      bool inDefault = new PatchJournal(DefaultVaultRoot, enforceProtectedAcl: false).FindEntryReadOnly(targetPath) != null;
      bool inUser = new PatchJournal(UserVaultRoot, enforceProtectedAcl: false).FindEntryReadOnly(targetPath) != null;
      if (inUser && !inDefault) return UserVaultRoot;
     } catch { }
    }
    return DefaultVaultRoot;
   }

   if (userWritableTarget) {
    try {
     if (Directory.Exists(DefaultVaultRoot)) {
      var defaultEntry = new PatchJournal(DefaultVaultRoot, enforceProtectedAcl: false).FindEntryReadOnly(targetPath);
      if (defaultEntry != null && !string.Equals(defaultEntry.Phase, "Restored", StringComparison.OrdinalIgnoreCase)) {
       return DefaultVaultRoot;
      }
     }
    } catch { }
    if (CanWriteVaultWithoutElevation(DefaultVaultRoot)) return DefaultVaultRoot;
    return UserVaultRoot;
   }

   return DefaultVaultRoot;
  }

  public string VaultRoot { get; }
  public string BackupsDirectory => Path.Combine(VaultRoot, "backups");
  public string ReceiptsDirectory => Path.Combine(VaultRoot, "receipts");
  public string JournalPath => Path.Combine(VaultRoot, "patcher-journal.json");
  public string LockPath => Path.Combine(VaultRoot, "patcher.lock");
  public bool EnforceProtectedAcl { get; }

  public PatchJournal(string vaultRoot = null, bool? enforceProtectedAcl = null) {
   VaultRoot = Path.GetFullPath(string.IsNullOrWhiteSpace(vaultRoot) ? DefaultVaultRoot : vaultRoot);
   bool isDefaultMachineRoot = string.Equals(VaultRoot, Path.GetFullPath(DefaultVaultRoot), StringComparison.OrdinalIgnoreCase);
   EnforceProtectedAcl = enforceProtectedAcl ?? (isDefaultMachineRoot && Program.IsAdmin());
  }

  public void EnsureInitialized() {
   if (EnforceProtectedAcl) {
    string parent = Path.GetDirectoryName(VaultRoot);
    if (!string.IsNullOrEmpty(parent)) EnsureProtectedDirectory(parent);
    EnsureProtectedDirectory(VaultRoot);
    EnsureProtectedDirectory(BackupsDirectory);
    EnsureProtectedDirectory(ReceiptsDirectory);
   } else {
    PatcherNativeIo.VerifyNoReparseInPath(VaultRoot, allowMissingTail: true);
    Directory.CreateDirectory(VaultRoot);
    Directory.CreateDirectory(BackupsDirectory);
    Directory.CreateDirectory(ReceiptsDirectory);
    PatcherNativeIo.VerifyNoReparseInPath(VaultRoot, allowMissingTail: false);
    PatcherNativeIo.VerifyNoReparseInPath(BackupsDirectory, allowMissingTail: false);
   }
  }

  internal static void EnsureProtectedDirectory(string path) {
   PatcherNativeIo.VerifyNoReparseInPath(path, allowMissingTail: true);
   try {
    ScriptStore.EnsureProtectedDirectory(path);
   } catch (IOException ex) when (ex.Message.StartsWith("BIN_DIR_REPARSE_POINT", StringComparison.Ordinal)) {
    throw new PatcherException(PatcherCodes.SymlinkOrReparseRejected, ex.Message, ex);
   } catch (IOException ex) when (ex.Message.StartsWith("BIN_DIR_UNTRUSTED", StringComparison.Ordinal)) {
    throw new PatcherException(PatcherCodes.VaultUntrustedAcl, ex.Message, ex);
   }
   VerifyVaultDirectoryTrust(path);
  }

  internal static void VerifyVaultDirectoryTrust(string path) {
   PatcherNativeIo.VerifyNoReparseInPath(path, allowMissingTail: false);
   var di = new DirectoryInfo(path);
   var acl = di.GetAccessControl();
   var owner = acl.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
   if (owner == null || (owner.Value != SystemSid && owner.Value != AdminsSid)) {
    throw new PatcherException(PatcherCodes.VaultUntrustedAcl, "Vault directory owner is not SYSTEM or Administrators: " + path);
   }
   const FileSystemRights writeRights = FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.Delete |
                                        FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions |
                                        FileSystemRights.TakeOwnership;
   foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier))) {
    string sid = rule.IdentityReference.Value;
    if (rule.AccessControlType == AccessControlType.Allow &&
        ((rule.FileSystemRights & writeRights) != 0 || ((uint)rule.FileSystemRights & 0x50000000u) != 0) &&
        sid != SystemSid && sid != AdminsSid) {
     throw new PatcherException(PatcherCodes.VaultUntrustedAcl, "Vault directory grants write permissions to non-admin SID: " + sid);
    }
   }
  }

  public IDisposable AcquireLock(TimeSpan? timeout = null) {
   EnsureInitialized();
   PatcherNativeIo.VerifyNoReparseInPath(LockPath, allowMissingTail: true);
   var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.Zero);
   while (true) {
    try {
     return new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    } catch (IOException ex) when ((ex.HResult & 0xffff) == 32 || (ex.HResult & 0xffff) == 33) {
     if (DateTime.UtcNow >= deadline) {
      throw new PatcherException(PatcherCodes.PatcherLockContention, "Another patcher operation holds patcher.lock.", ex);
     }
     System.Threading.Thread.Sleep(25);
    }
   }
  }

  // Read-only view: never creates %ProgramData% folders or mutates state when vault doesn't exist yet.
  internal PatchJournalSnapshot ReadSnapshotReadOnly() {
   if (!Directory.Exists(VaultRoot)) {
    return new PatchJournalSnapshot(new PatchJournalDocument(), "", 0);
   }
   PatcherNativeIo.VerifyNoReparseInPath(VaultRoot, allowMissingTail: false);
   if (EnforceProtectedAcl) VerifyVaultDirectoryTrust(VaultRoot);
   if (!File.Exists(JournalPath)) {
    return new PatchJournalSnapshot(new PatchJournalDocument(), "", 0);
   }
   byte[] bytes = PatcherNativeIo.ReadAllBytesSafe(JournalPath, out string sha);
   string text = new UTF8Encoding(false, true).GetString(bytes);
   var doc = JsonSerializer.Deserialize<PatchJournalDocument>(text, PatcherJson.Options);
   if (doc == null || doc.Schema != 1 || doc.Entries == null) {
    throw new PatcherException(PatcherCodes.VaultCasMismatch, "Patcher journal format or schema is invalid.");
   }
   return new PatchJournalSnapshot(doc, sha, doc.Generation);
  }

  public PatchJournalDocument ReadReadOnly() => ReadSnapshotReadOnly().Document;

  public PatchJournalEntry FindEntryReadOnly(string targetPath) {
   if (string.IsNullOrWhiteSpace(targetPath)) return null;
   string full = Path.GetFullPath(targetPath);
   var doc = ReadSnapshotReadOnly().Document;
   return doc.Entries.FirstOrDefault(e => string.Equals(e.TargetPath, full, StringComparison.OrdinalIgnoreCase));
  }

  public bool HasVerifiedBackup(string origHash) {
   if (string.IsNullOrWhiteSpace(origHash) || !Sha256Regex.IsMatch(origHash.ToUpperInvariant())) return false;
   string path = BackupPathFor(origHash.ToUpperInvariant());
   if (!File.Exists(path)) return false;
   try {
    PatcherNativeIo.ReadAllBytesSafe(path, out string actualSha);
    return string.Equals(actualSha, origHash, StringComparison.OrdinalIgnoreCase);
   } catch {
    return false;
   }
  }

  public string BackupPathFor(string origHash) {
   string upper = (origHash ?? "").Trim().ToUpperInvariant();
   if (!Sha256Regex.IsMatch(upper)) throw new ArgumentException("Invalid SHA-256 hash: " + origHash, nameof(origHash));
   return Path.Combine(BackupsDirectory, upper + ".bin");
  }

  public void StoreBackup(byte[] origBytes, string origHash) {
   EnsureInitialized();
   string upper = (origHash ?? "").Trim().ToUpperInvariant();
   if (!Sha256Regex.IsMatch(upper)) throw new ArgumentException("Invalid SHA-256 hash.", nameof(origHash));
   string actualHash = PatcherNativeIo.Sha256Hex(origBytes);
   if (!string.Equals(actualHash, upper, StringComparison.OrdinalIgnoreCase)) {
    throw new PatcherException(PatcherCodes.VaultCasMismatch, "Backup payload SHA-256 does not match expected origHash.");
   }

   string dest = BackupPathFor(upper);
   if (File.Exists(dest)) {
    PatcherNativeIo.ReadAllBytesSafe(dest, out string existingSha);
    if (!string.Equals(existingSha, upper, StringComparison.OrdinalIgnoreCase)) {
     throw new PatcherException(PatcherCodes.VaultCasMismatch, "Existing vault backup failed SHA-256 integrity verification: " + dest);
    }
    return;
   }
   PatcherNativeIo.AtomicWriteNewOrReplace(dest, origBytes, upper);
  }

  public byte[] ReadVerifiedBackup(string origHash) {
   string upper = (origHash ?? "").Trim().ToUpperInvariant();
   if (!Sha256Regex.IsMatch(upper)) {
    throw new PatcherException(PatcherCodes.NoBackupAvailable, "Backup hash is missing or malformed.");
   }
   string path = BackupPathFor(upper);
   if (!File.Exists(path)) {
    throw new PatcherException(PatcherCodes.NoBackupAvailable, "Vault backup file not found for hash " + upper);
   }
   byte[] bytes = PatcherNativeIo.ReadAllBytesSafe(path, out string actualSha);
   if (!string.Equals(actualSha, upper, StringComparison.OrdinalIgnoreCase)) {
    throw new PatcherException(PatcherCodes.VaultCasMismatch, $"Vault backup hash mismatch: expected {upper}, actual {actualSha}.");
   }
   return bytes;
  }

  internal PatchJournalSnapshot CommitCas(PatchJournalSnapshot expected, Action<PatchJournalDocument> mutate) {
   EnsureInitialized();
   var current = ReadSnapshotReadOnly();
   if (!string.Equals(current.FileSha256, expected.FileSha256, StringComparison.OrdinalIgnoreCase) ||
       current.Generation != expected.Generation) {
    throw new PatcherException(
     PatcherCodes.VaultCasMismatch,
     $"Journal CAS mismatch: expected gen={expected.Generation} ({expected.FileSha256}), actual gen={current.Generation} ({current.FileSha256})."
    );
   }

   var nextDoc = new PatchJournalDocument {
    Schema = 1,
    Generation = current.Generation + 1,
    WriterVersion = AppInfo.Version,
    Entries = current.Document.Entries.Select(CloneEntry).ToList()
   };
   mutate(nextDoc);

   string json = JsonSerializer.Serialize(nextDoc, PatcherJson.Options);
   byte[] bytes = new UTF8Encoding(false).GetBytes(json);
   string nextSha = PatcherNativeIo.Sha256Hex(bytes);
   PatcherNativeIo.AtomicWriteNewOrReplace(JournalPath, bytes, nextSha);
   return new PatchJournalSnapshot(nextDoc, nextSha, nextDoc.Generation);
  }

  internal static PatchJournalEntry CloneEntry(PatchJournalEntry e) => new PatchJournalEntry {
   TargetId = e.TargetId,
   TargetPath = e.TargetPath,
   Phase = e.Phase,
   RuleId = e.RuleId,
   Version = e.Version,
   OrigHash = e.OrigHash,
   PatchedHash = e.PatchedHash,
   OrigSize = e.OrigSize,
   PatchedSize = e.PatchedSize,
   CreatedUtc = e.CreatedUtc,
   UpdatedUtc = e.UpdatedUtc,
   LastErrorCode = e.LastErrorCode
  };

  internal static void UpsertEntry(PatchJournalDocument doc, PatchJournalEntry entry) {
   string canonical = Path.GetFullPath(entry.TargetPath);
   entry.TargetPath = canonical;
   int idx = doc.Entries.FindIndex(x => string.Equals(x.TargetPath, canonical, StringComparison.OrdinalIgnoreCase));
   if (idx >= 0) doc.Entries[idx] = entry;
   else doc.Entries.Add(entry);
  }
 }

 // Separate UAC elevation latch completely independent from DNS PendingElevation/operation.lock.
 public static class PatcherPendingLatch {
  public enum LatchState { None, Busy, Unresolved }

  static readonly Regex MarkerName = new Regex(@"^patcher-pending-([a-f0-9]{32})\.json$", RegexOptions.CultureInvariant);
  static readonly Regex IdRegex = new Regex("^[a-f0-9]{32}$", RegexOptions.Compiled);
  internal static readonly TimeSpan StartGrace = TimeSpan.FromSeconds(30);

  public static string DefaultPendingRoot => Path.Combine(
   Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
   AppIdentity.StorageName,
   "patcher-pending"
  );

  public static string DefaultReceiptRoot => Path.Combine(
   PatchJournal.DefaultVaultRoot,
   "receipts"
  );

  static bool ValidAction(string action) => action == "patcher-apply" || action == "patcher-restore";

  public static string MarkerPath(string pendingRoot, string id) {
   string root = string.IsNullOrWhiteSpace(pendingRoot) ? DefaultPendingRoot : Path.GetFullPath(pendingRoot);
   return Path.Combine(root, "patcher-pending-" + id + ".json");
  }

  public static string ReceiptPath(string receiptRoot, string id) {
   string root = string.IsNullOrWhiteSpace(receiptRoot) ? DefaultReceiptRoot : Path.GetFullPath(receiptRoot);
   return Path.Combine(root, "patcher-receipt-" + id + ".json");
  }

  static DateTimeOffset CurrentBootUtc() => DateTimeOffset.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);

  public static void Mark(string id, string action, DateTimeOffset notAfter, string pendingRoot = null, PatchTargetId? targetId = null) {
   if (!IdRegex.IsMatch(id ?? "") || !ValidAction(action)) {
    throw new ArgumentException("Invalid patcher pending operation identity or action.");
   }
   string root = string.IsNullOrWhiteSpace(pendingRoot) ? DefaultPendingRoot : Path.GetFullPath(pendingRoot);
   PatcherNativeIo.VerifyNoReparseInPath(root, allowMissingTail: true);
   Directory.CreateDirectory(root);
   string marker = MarkerPath(root, id);
   PatcherNativeIo.VerifyNoReparseInPath(marker, allowMissingTail: true);
   string text = JsonSerializer.Serialize(new {
    OperationId = id,
    Action = action,
    TargetId = targetId?.ToString(),
    StartedUtc = DateTimeOffset.UtcNow,
    BootUtc = CurrentBootUtc(),
    NotAfterUtc = notAfter
   });
   using var fs = new FileStream(marker, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 4096, FileOptions.WriteThrough);
   DurableOperationIO.WriteChecked(fs, text, () => fs.Flush(true));
  }

  public static void ClearForTarget(PatchTargetId targetId, string pendingRoot = null) {
   string pRoot = string.IsNullOrWhiteSpace(pendingRoot) ? DefaultPendingRoot : Path.GetFullPath(pendingRoot);
   if (!Directory.Exists(pRoot)) return;
   try {
    foreach (string marker in Directory.GetFiles(pRoot, "patcher-pending-*.json")) {
     var m = MarkerName.Match(Path.GetFileName(marker));
     if (!m.Success) continue;
     try {
      using var doc = JsonDocument.Parse(File.ReadAllText(marker));
      if (doc.RootElement.TryGetProperty("TargetId", out var tidEl) && tidEl.ValueKind == JsonValueKind.String &&
          string.Equals(tidEl.GetString(), targetId.ToString(), StringComparison.OrdinalIgnoreCase)) {
       Clear(m.Groups[1].Value, pRoot);
      }
     } catch { }
    }
   } catch { }
  }

  static bool IsFromPreviousBoot(JsonElement root, DateTimeOffset now) {
   if (!root.TryGetProperty("BootUtc", out var bootEl) || bootEl.ValueKind != JsonValueKind.String) return false;
   if (!bootEl.TryGetDateTimeOffset(out var markerBoot)) return false;
   var currentBoot = CurrentBootUtc();
   return (currentBoot - markerBoot).TotalSeconds > 120 && now >= currentBoot;
  }

  public static void Clear(string id, string pendingRoot = null) {
   try {
    string path = MarkerPath(pendingRoot, id);
    if (File.Exists(path)) File.Delete(path);
   } catch { }
  }

  internal static bool IsTerminalReceipt(JsonElement root, string id, string action) =>
   root.ValueKind == JsonValueKind.Object &&
   root.TryGetProperty("OperationId", out var op) && op.ValueKind == JsonValueKind.String && op.GetString() == id &&
   root.TryGetProperty("Action", out var act) && act.ValueKind == JsonValueKind.String && act.GetString() == action &&
   root.TryGetProperty("Quiescent", out var quiet) && quiet.ValueKind == JsonValueKind.True &&
   root.TryGetProperty("ExitCode", out var exit) && exit.ValueKind == JsonValueKind.Number && exit.TryGetInt32(out _);

  public static LatchState Inspect(string pendingRoot = null, string receiptRoot = null, DateTimeOffset? now = null, string omitId = null, PatchTargetId? targetId = null) =>
   InspectCore(pendingRoot, receiptRoot, now, omitId, null, targetId);

  internal static LatchState InspectWithReceipt(string pendingRoot, string receiptRoot, ReceiptSession admittedReceipt, PatchTargetId? targetId = null) =>
   InspectCore(pendingRoot, receiptRoot, null, null, admittedReceipt, targetId);

  static LatchState InspectCore(string pendingRoot, string receiptRoot, DateTimeOffset? now, string omitId, ReceiptSession admittedReceipt, PatchTargetId? filterTarget) {
   var at = now ?? DateTimeOffset.UtcNow;
   string pRoot = string.IsNullOrWhiteSpace(pendingRoot) ? DefaultPendingRoot : Path.GetFullPath(pendingRoot);
   string rRoot = string.IsNullOrWhiteSpace(receiptRoot) ? DefaultReceiptRoot : Path.GetFullPath(receiptRoot);
   if (!Directory.Exists(pRoot)) return LatchState.None;

   bool busy = false;
   bool unresolved = false;
   string[] markers;
   try {
    PatcherNativeIo.VerifyNoReparseInPath(pRoot, allowMissingTail: false);
    markers = Directory.GetFiles(pRoot, "patcher-pending-*.json");
   } catch {
    return LatchState.Unresolved;
   }

   foreach (string marker in markers) {
    var m = MarkerName.Match(Path.GetFileName(marker));
    if (!m.Success) continue;
    string id = m.Groups[1].Value;
    string action;
    DateTimeOffset notAfter;
    string markerTarget = null;
    bool priorBoot = false;
    try {
     using var doc = JsonDocument.Parse(File.ReadAllText(marker));
     var root = doc.RootElement;
     if (root.GetProperty("OperationId").GetString() != id) throw new JsonException("Marker id mismatch");
     action = root.GetProperty("Action").GetString();
     if (!ValidAction(action)) throw new JsonException("Marker action invalid");
     notAfter = root.GetProperty("NotAfterUtc").GetDateTimeOffset();
     if (root.TryGetProperty("TargetId", out var tidEl) && tidEl.ValueKind == JsonValueKind.String) {
      markerTarget = tidEl.GetString();
     }
     priorBoot = IsFromPreviousBoot(root, at);
    } catch {
     unresolved = true;
     continue;
    }

    if (filterTarget.HasValue && !string.IsNullOrWhiteSpace(markerTarget) &&
        !string.Equals(markerTarget, filterTarget.Value.ToString(), StringComparison.OrdinalIgnoreCase)) {
     continue;
    }

    string receipt = ReceiptPath(rRoot, id);
    if (admittedReceipt?.OwnsApplyReceipt(id, action, pRoot, receipt) == true) continue;
    if (!File.Exists(receipt)) {
     if (string.Equals(id, omitId, StringComparison.Ordinal)) continue;
     if (priorBoot) { Clear(id, pRoot); continue; }
     if (at <= notAfter + StartGrace) busy = true;
     else unresolved = true;
     continue;
    }

    try {
     string text;
     using (var fs = new FileStream(receipt, FileMode.Open, FileAccess.Read, FileShare.None))
     using (var sr = new StreamReader(fs, Encoding.UTF8)) {
      text = sr.ReadToEnd();
     }
     using var doc = JsonDocument.Parse(text);
     if (IsTerminalReceipt(doc.RootElement, id, action) || priorBoot) Clear(id, pRoot);
     else unresolved = true;
    } catch (IOException ex) when ((ex.HResult & 0xffff) == 32 || (ex.HResult & 0xffff) == 33) {
     busy = true;
    } catch {
     unresolved = true;
    }
   }

   return busy ? LatchState.Busy : unresolved ? LatchState.Unresolved : LatchState.None;
  }

  internal sealed class ReceiptSession : IDisposable {
   FileStream stream;
   readonly string id;
   readonly string action;
   readonly string pendingRoot;
   bool finished;

   ReceiptSession(FileStream stream, string id, string action, string pendingRoot) {
    this.stream = stream;
    this.id = id;
    this.action = action;
    this.pendingRoot = pendingRoot;
   }

   internal bool OwnsApplyReceipt(string markerId, string markerAction, string markerRoot, string receiptPath) =>
    stream != null && !finished && action == "patcher-apply" && action == markerAction && id == markerId &&
    string.Equals(markerRoot, string.IsNullOrWhiteSpace(pendingRoot) ? DefaultPendingRoot : Path.GetFullPath(pendingRoot), StringComparison.OrdinalIgnoreCase) &&
    string.Equals(Path.GetFullPath(stream.Name), Path.GetFullPath(receiptPath), StringComparison.OrdinalIgnoreCase);

   public static ReceiptSession Begin(string id, string action, PatchJournal journal, string pendingRoot = null) {
    if (!IdRegex.IsMatch(id ?? "") || !ValidAction(action)) {
     throw new ArgumentException("Invalid patcher operation id or action.");
    }
    journal.EnsureInitialized();
    string receipt = ReceiptPath(journal.ReceiptsDirectory, id);
    PatcherNativeIo.VerifyNoReparseInPath(receipt, allowMissingTail: true);
    var fs = new FileStream(receipt, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 4096, FileOptions.WriteThrough);
    try {
     string started = JsonSerializer.Serialize(new {
      OperationId = id,
      Status = "Started",
      Action = action,
      StartedUtc = DateTimeOffset.UtcNow
     });
     DurableOperationIO.WriteChecked(fs, started, () => fs.Flush(true));
     return new ReceiptSession(fs, id, action, pendingRoot);
    } catch {
     fs.Dispose();
     throw;
    }
   }

   public string Finish(int exitCode, PatchOperationResult result) {
    if (stream == null || finished) throw new InvalidOperationException("Receipt session already closed.");
    var payload = new {
     OperationId = id,
     Action = action,
     Quiescent = true,
     ExitCode = exitCode,
     Result = result
    };
    string text = JsonSerializer.Serialize(payload, PatcherJson.Options);
    byte[] bytes = new UTF8Encoding(false).GetBytes(text);
    stream.SetLength(0);
    stream.Seek(0, SeekOrigin.Begin);
    stream.Write(bytes, 0, bytes.Length);
    stream.Flush(true);
    finished = true;
    stream.Dispose();
    stream = null;
    Clear(id, pendingRoot);
    return text;
   }

   public void Dispose() {
    if (stream != null) {
     stream.Dispose();
     stream = null;
    }
   }
  }
 }
}
