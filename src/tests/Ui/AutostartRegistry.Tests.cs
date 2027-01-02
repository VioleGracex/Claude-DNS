using System;
using System.Text.RegularExpressions;

namespace AntigravityGeminiDns {
 public static partial class AutostartHelper {
  public static string KeyName=ResolveFixtureKey(Environment.GetEnvironmentVariable("AGDNS_TEST_RUN_KEY"));
  internal static string ResolveFixtureKey(string value)=>value!=null&&Regex.IsMatch(value,@"^Software\\AgDnsTest\\RegistryRouting-[a-f0-9]{32}\z",RegexOptions.CultureInvariant)?value:null;
  internal static bool ValidCliFixtureKey()=>ResolveFixtureKey(KeyName)!=null;
  static partial void OverrideRegistryKeyForTests(ref string key)=>key=KeyName!=null&&KeyName.StartsWith(@"Software\AgDnsTest\",StringComparison.OrdinalIgnoreCase)&&!KeyName.Contains("..")?KeyName:null;
 }
}
