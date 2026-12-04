using System;

namespace AntigravityGeminiDns {
 public static partial class Program {
  internal static Action BeforeElevationSpawn;
  static partial void BeforeElevationSpawnForTests()=>BeforeElevationSpawn?.Invoke();
  internal static void ElevationHookEntryForTest()=>BeforeElevationSpawnForTests();
 }
}
