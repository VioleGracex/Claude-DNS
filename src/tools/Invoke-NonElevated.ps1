#requires -Version 5.1
<#
.SYNOPSIS
  Runs a command with a standard non-elevated user token (Medium IL).
  If the current process is already non-elevated, executes directly.
  If elevated (e.g. GitHub Actions windows-latest runneradmin), drops the Administrators
  group via Windows SAFER (SAFER_LEVELID_NORMALUSER) and propagates stdout/stderr and exit code.
#>
[CmdletBinding()]
param(
  [Parameter(Mandatory = $true)][string]$FilePath,
  [string]$ArgumentString = '',
  [string]$WorkingDirectory = ''
)
$ErrorActionPreference = 'Stop'

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
$workDir = if ($WorkingDirectory) { (Resolve-Path -LiteralPath $WorkingDirectory).Path } else { (Get-Location).Path }

$cs = @'
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

public static class AgdnsNonElevatedRunner {
  const uint SAFER_SCOPEID_USER = 2;
  const uint SAFER_LEVELID_NORMALUSER = 0x20000;
  const uint SAFER_LEVEL_OPEN = 1;
  const uint INFINITE = 0xFFFFFFFF;

  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
  struct STARTUPINFO {
    public int cb;
    public string lpReserved;
    public string lpDesktop;
    public string lpTitle;
    public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
    public short wShowWindow, cbReserved2;
    public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
  }

  [StructLayout(LayoutKind.Sequential)]
  struct PROCESS_INFORMATION {
    public IntPtr hProcess, hThread;
    public int dwProcessId, dwThreadId;
  }

  [DllImport("advapi32.dll", SetLastError = true)]
  static extern bool SaferCreateLevel(uint dwScopeId, uint dwLevelId, uint OpenFlags, out IntPtr pLevelHandle, IntPtr lpReserved);

  [DllImport("advapi32.dll", SetLastError = true)]
  static extern bool SaferComputeTokenFromLevel(IntPtr LevelHandle, IntPtr InAccessToken, out IntPtr OutAccessToken, uint dwFlags, IntPtr lpReserved);

  [DllImport("advapi32.dll", SetLastError = true)]
  static extern bool SaferCloseLevel(IntPtr hLevelHandle);

  [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
  static extern bool CreateProcessAsUserW(
    IntPtr hToken, string lpApplicationName, string lpCommandLine,
    IntPtr lpProcessAttributes, IntPtr lpThreadAttributes, bool bInheritHandles,
    uint dwCreationFlags, IntPtr lpEnvironment, string lpCurrentDirectory,
    ref STARTUPINFO lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

  [DllImport("kernel32.dll", SetLastError = true)]
  static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

  [DllImport("kernel32.dll", SetLastError = true)]
  static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

  [DllImport("kernel32.dll", SetLastError = true)]
  static extern bool CloseHandle(IntPtr hObject);

  public static int RunDirect(string filePath, string args, string workDir) {
    var psi = new ProcessStartInfo(filePath, args ?? "") {
      UseShellExecute = false,
      WorkingDirectory = workDir
    };
    using (var p = Process.Start(psi)) {
      p.WaitForExit();
      return p.ExitCode;
    }
  }

  public static int RunNormalUser(string filePath, string args, string workDir) {
    IntPtr level = IntPtr.Zero;
    IntPtr token = IntPtr.Zero;
    PROCESS_INFORMATION pi = new PROCESS_INFORMATION();
    try {
      if (!SaferCreateLevel(SAFER_SCOPEID_USER, SAFER_LEVELID_NORMALUSER, SAFER_LEVEL_OPEN, out level, IntPtr.Zero))
        throw new Win32Exception(Marshal.GetLastWin32Error(), "SaferCreateLevel failed");
      if (!SaferComputeTokenFromLevel(level, IntPtr.Zero, out token, 0, IntPtr.Zero))
        throw new Win32Exception(Marshal.GetLastWin32Error(), "SaferComputeTokenFromLevel failed");

      var si = new STARTUPINFO();
      si.cb = Marshal.SizeOf(typeof(STARTUPINFO));
      string cmdLine = "\"" + filePath + "\"" + (string.IsNullOrEmpty(args) ? "" : " " + args);
      if (!CreateProcessAsUserW(token, filePath, cmdLine, IntPtr.Zero, IntPtr.Zero, true, 0, IntPtr.Zero, workDir, ref si, out pi))
        throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateProcessAsUserW failed");

      WaitForSingleObject(pi.hProcess, INFINITE);
      uint exitCode = 1;
      if (!GetExitCodeProcess(pi.hProcess, out exitCode))
        throw new Win32Exception(Marshal.GetLastWin32Error(), "GetExitCodeProcess failed");
      return unchecked((int)exitCode);
    } finally {
      if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
      if (pi.hProcess != IntPtr.Zero) CloseHandle(pi.hProcess);
      if (token != IntPtr.Zero) CloseHandle(token);
      if (level != IntPtr.Zero) SaferCloseLevel(level);
    }
  }
}
'@

if (-not ('AgdnsNonElevatedRunner' -as [type])) {
  Add-Type -TypeDefinition $cs -Language CSharp
}

$resolvedExe = (Get-Command $FilePath -ErrorAction Stop | Select-Object -First 1).Source
if (-not $isAdmin) {
  $code = [AgdnsNonElevatedRunner]::RunDirect($resolvedExe, $ArgumentString, $workDir)
} else {
  $code = [AgdnsNonElevatedRunner]::RunNormalUser($resolvedExe, $ArgumentString, $workDir)
}
exit $code
