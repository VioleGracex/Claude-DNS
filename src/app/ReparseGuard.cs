using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AntigravityGeminiDns {
 public sealed class PatcherException : IOException {
  public string Code { get; }
  public PatcherException(string code, string message, Exception inner = null)
   : base(message ?? code, inner) {
   Code = code;
  }
 }

 internal static class PatcherNativeIo {
  const uint FILE_READ_ATTRIBUTES = 0x0080;
  const uint FILE_SHARE_READ = 0x00000001;
  const uint FILE_SHARE_WRITE = 0x00000002;
  const uint FILE_SHARE_DELETE = 0x00000004;
  const uint OPEN_EXISTING = 3;
  const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;
  const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x00000400;
  const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
  const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
  const int FileAttributeTagInfo = 9;
  const int ERROR_ACCESS_DENIED = 5;

  [StructLayout(LayoutKind.Sequential)]
  struct FILE_ATTRIBUTE_TAG_INFO {
   public uint FileAttributes;
   public uint ReparseTag;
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
    throw new PatcherException("READ_FAILED", "Invalid handle for " + path);
   }
   if (!GetFileInformationByHandleEx(handle, FileAttributeTagInfo, out var info, Marshal.SizeOf<FILE_ATTRIBUTE_TAG_INFO>())) {
    int err = Marshal.GetLastWin32Error();
    throw new PatcherException("READ_FAILED", $"Failed to inspect handle attributes for {path} (Win32={err})", new Win32Exception(err));
   }
   if ((info.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0) {
    throw new PatcherException("SYMLINK_OR_REPARSE_REJECTED", "Symlink or reparse point refused: " + path);
   }
   bool isDir = (info.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0;
   if (expectDirectory && !isDir) {
    throw new PatcherException("READ_FAILED", "Expected directory but found file: " + path);
   }
   if (!expectDirectory && isDir) {
    throw new PatcherException("READ_FAILED", "Expected file but found directory: " + path);
   }
  }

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
     using var probe = CreateFileW(seg, FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
     if (!probe.IsInvalid) {
      if (GetFileInformationByHandleEx(probe, FileAttributeTagInfo, out var tag, Marshal.SizeOf<FILE_ATTRIBUTE_TAG_INFO>()) &&
          (tag.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0) {
       throw new PatcherException("SYMLINK_OR_REPARSE_REJECTED", "Symlink or reparse point refused: " + seg);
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
     throw new PatcherException("READ_FAILED", $"Cannot inspect path {seg} (Win32={err})", new Win32Exception(err));
    }
    AssertHandleNotReparse(h, seg, expectDirectory: existsDir);
   }
  }
 }
}
