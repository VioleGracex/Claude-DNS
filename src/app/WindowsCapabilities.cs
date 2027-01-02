using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace AntigravityGeminiDns {
 // Runtime OS version, build, and system-capability detection for unified Windows 10 + Windows 11 support.
 // Never assumes Windows 11 unconditionally: inspects actual OS build and runtime engine capability flags.
 internal static class WindowsCapabilities {
  // Minimum targeted Windows 10 build: 1809 (17763) for DarkMode_Explorer, DWM dark mode, PerMonitorV2, .NET 10, NRPT.
  // Recommended Windows 10 build: 2004–22H2 (19041–19045).
  // Native OS DoH cmdlets (Add/Get/Remove-DnsClientDohServerAddress) shipped in Windows 11 (22000+) / Server 2022 (20348+).
  public const int MinSupportedWin10Build = 17763;
  public const int Win10_2004Build = 19041;
  public const int Win11FirstBuild = 22000;
  public const int Server2022Build = 20348;

  const int DwmwaUseImmersiveDarkModeOld = 19; // Win10 1809–1909 (17763–18363)
  const int DwmwaUseImmersiveDarkMode = 20;    // Win10 2004+ (19041+) & Win11
  const int DwmwaWindowCornerPreference = 33;  // Win11 22000+
  const int DwmwaBorderColor = 34;             // Win11 22000+
  const int DwmwaCaptionColor = 35;            // Win11 22000+
  const int DwmwaTextColor = 36;               // Win11 22000+

  [DllImport("dwmapi.dll")]
  static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

#if TESTS
  static int? overrideBuild;
  static bool? overrideDohSupported;
  static bool? overrideNrptSupported;

  internal static void OverrideForTests(int? build, bool? dohSupported = null, bool? nrptSupported = null) {
   overrideBuild = build;
   overrideDohSupported = dohSupported;
   overrideNrptSupported = nrptSupported;
  }

  public static Version OsVersion => Environment.OSVersion.Version;
  public static int OsBuild => overrideBuild ?? OsVersion.Build;
  public static bool IsWindows11 => OsBuild >= Win11FirstBuild;
  public static bool IsWindows10 => OsBuild >= 10240 && OsBuild < Win11FirstBuild;
  public static bool IsSupportedOs => OsBuild >= MinSupportedWin10Build;

  // Static default before Engine.ps1 reports live Get-Command probing; Engine snapshot DohSupported always wins at runtime.
  public static bool DefaultNativeDohSupported => overrideDohSupported ?? (OsBuild >= Win11FirstBuild);
  public static bool DefaultNrptSupported => overrideNrptSupported ?? (OsBuild >= 10240);

  // Runtime engine-reported capability cache (populated from status/prepare snapshots).
  static int runtimeDohState = -1; // -1 unknown, 0 false, 1 true
  static int runtimeNrptState = -1;

  public static bool NativeDohSupported =>
   overrideDohSupported ?? (runtimeDohState >= 0 ? runtimeDohState == 1 : DefaultNativeDohSupported);

  public static bool NrptSupported =>
   overrideNrptSupported ?? (runtimeNrptState >= 0 ? runtimeNrptState == 1 : DefaultNrptSupported);
#else
  public static Version OsVersion => Environment.OSVersion.Version;
  public static int OsBuild => OsVersion.Build;
  public static bool IsWindows11 => OsBuild >= Win11FirstBuild;
  public static bool IsWindows10 => OsBuild >= 10240 && OsBuild < Win11FirstBuild;
  public static bool IsSupportedOs => OsBuild >= MinSupportedWin10Build;

  // Static default before Engine.ps1 reports live Get-Command probing; Engine snapshot DohSupported always wins at runtime.
  public static bool DefaultNativeDohSupported => OsBuild >= Win11FirstBuild;
  public static bool DefaultNrptSupported => OsBuild >= 10240;

  // Runtime engine-reported capability cache (populated from status/prepare snapshots).
  static int runtimeDohState = -1; // -1 unknown, 0 false, 1 true
  static int runtimeNrptState = -1;

  public static bool NativeDohSupported =>
   runtimeDohState >= 0 ? runtimeDohState == 1 : DefaultNativeDohSupported;

  public static bool NrptSupported =>
   runtimeNrptState >= 0 ? runtimeNrptState == 1 : DefaultNrptSupported;
#endif

  public static void UpdateFromEngineSnapshot(bool? dohSupported, bool? nrptSupported) {
   if (dohSupported.HasValue) System.Threading.Volatile.Write(ref runtimeDohState, dohSupported.Value ? 1 : 0);
   if (nrptSupported.HasValue) System.Threading.Volatile.Write(ref runtimeNrptState, nrptSupported.Value ? 1 : 0);
  }

  public static bool SupportsDwmRoundedCorners => IsWindows11;
  public static bool SupportsDwmBorderColor => IsWindows11;
  public static bool SupportsDwmCaptionColor => IsWindows11;
  public static System.Net.Http.HttpVersionPolicy DohHttpVersionPolicy =>
   IsWindows11 ? System.Net.Http.HttpVersionPolicy.RequestVersionExact : System.Net.Http.HttpVersionPolicy.RequestVersionOrLower;
  public static int DarkModeDwmAttribute => OsBuild >= Win10_2004Build ? DwmwaUseImmersiveDarkMode : OsBuild >= MinSupportedWin10Build ? DwmwaUseImmersiveDarkModeOld : 0;

  public static string OsDisplayLabel =>
   (IsWindows11 ? "Windows 11" : IsWindows10 ? "Windows 10" : "Windows") + " (build " + OsBuild + ")";

  public static void ApplyDarkChrome(IntPtr handle, Color? captionColor = null, Color? textColor = null) {
   if (handle == IntPtr.Zero) return;
   try {
    int one = 1;
    int darkAttr = DarkModeDwmAttribute;
    if (darkAttr != 0) DwmSetWindowAttribute(handle, darkAttr, ref one, 4);
    if (SupportsDwmCaptionColor) {
     if (captionColor.HasValue) {
      int cap = ColorTranslator.ToWin32(captionColor.Value);
      DwmSetWindowAttribute(handle, DwmwaCaptionColor, ref cap, 4);
     }
     if (textColor.HasValue) {
      int txt = ColorTranslator.ToWin32(textColor.Value);
      DwmSetWindowAttribute(handle, DwmwaTextColor, ref txt, 4);
     }
    }
   } catch { }
  }

  // Applies Windows 11 rounded corners + border color to popup windows.
  // Returns true if DWM applied native rounded border; returns false on Windows 10 so callers draw a crisp 1px border.
  public static bool ApplyPopupChrome(IntPtr handle, Color borderColor) {
   if (handle == IntPtr.Zero || !SupportsDwmRoundedCorners) return false;
   try {
    int round = 2; // DWMWCP_ROUND
    int r1 = DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference, ref round, 4);
    int border = ColorTranslator.ToWin32(borderColor);
    int r2 = DwmSetWindowAttribute(handle, DwmwaBorderColor, ref border, 4);
    return r1 == 0 && r2 == 0;
   } catch {
    return false;
   }
  }
 }
}
