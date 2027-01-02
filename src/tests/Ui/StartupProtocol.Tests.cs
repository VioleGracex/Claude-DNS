using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 internal static partial class StartupProtocol {
  internal static string FixtureRoot;
  internal static Store FixtureStore;
  internal static Func<Store,Request,ProcessStartInfo,Task<LaunchResult>> FixtureLaunch;
  internal static Func<Request,bool> FixtureSettlement;
  internal static bool FixtureTrusted=true;
  internal static Action<string,FileStream> FixtureWrite;
  internal static Action<Process> FixtureWait;
  internal static int RetainedForTest=>retained.Count;
  static void FixturePath(string path) {
   if(FixtureRoot==null||!Path.GetFullPath(path).StartsWith(Path.GetFullPath(FixtureRoot)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new IOException("STARTUP_FIXTURE_PATH_REQUIRED");
  }
  static partial void OverrideStoreForTests(ref Store store)=>store=FixtureStore??throw new IOException("STARTUP_NATIVE_STORE_DISABLED_IN_STAND");
  static partial void OverrideLaunchForTests(Store store,Request request,ProcessStartInfo info,ref bool handled,ref Task<LaunchResult> work) {
   handled=true;FixturePath(store.UserRoot);FixturePath(store.ReceiptRoot);
   work=(FixtureLaunch??throw new IOException("STARTUP_NATIVE_LAUNCH_DISABLED_IN_STAND"))(store,request,info);
  }
  static partial void OverrideProtectionForTests(string path,bool file,ref bool handled) {
   FixturePath(path);handled=true;if(!file)Directory.CreateDirectory(path);
  }
  static partial void OverrideTrustForTests(string path,ref bool handled) {
   FixturePath(path);if(!FixtureTrusted)throw new IOException("Injected untrusted receipt");handled=true;
  }
  static partial void OverrideSettlementForTests(Request request,ref bool handled,ref bool success) {
   handled=true;success=(FixtureSettlement??throw new IOException("STARTUP_NATIVE_SETTLEMENT_DISABLED_IN_STAND"))(request);
  }
  static partial void BeforeDurableWriteForTests(string path,FileStream stream){FixturePath(path);FixtureWrite?.Invoke(path,stream);}
  static partial void BeforeExitWaitForTests(Process process)=>(FixtureWait??throw new IOException("STARTUP_OWNED_WAIT_FIXTURE_REQUIRED"))(process);
 }
}
