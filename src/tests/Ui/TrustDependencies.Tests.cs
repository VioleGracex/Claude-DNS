using System;
using System.Security.Cryptography.X509Certificates;

namespace AntigravityGeminiDns {
 public static partial class ScriptStore {
  internal static Func<string> ImagePathProvider=RunningImagePath;
  static partial void OverrideImagePathForTests(ref bool handled,ref string path){handled=true;path=ImagePathProvider();}
  internal static string ImagePathEntryForTest()=>ImagePath();
 }
 public static partial class CertRevocation {
  internal static Func<X509Certificate2,RevocationVerdict> Checker=Live;
  internal static Func<DateTime> Now=()=>DateTime.UtcNow;
  static partial void OverrideRevocationForTests(X509Certificate2 cert,ref bool handled,ref RevocationVerdict verdict){handled=true;verdict=Checker(cert);}
  static partial void OverrideRevocationTimeForTests(ref bool handled,ref DateTime now){handled=true;now=Now();}
  internal static void Forget()=>seen.Clear();
  internal static DateTime RevocationTimeEntryForTest()=>RevocationNow();
 }
}
