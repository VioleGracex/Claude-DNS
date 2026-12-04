using System;
using System.IO;

namespace AntigravityGeminiDns {
 public static partial class Program {
  internal static Func<string,string> MutationReceiptLocation=id=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),AppIdentity.StorageName,"operation-"+id+".json");
  static partial void OverrideMutationReceiptForTests(string id,ref bool handled,ref string path){handled=true;path=MutationReceiptLocation(id);}
 }
 public static partial class PendingElevation {
  internal static string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),AppIdentity.StorageName);
  internal static Func<string,string> ReceiptPath=Program.MutationReceiptPath;
  static partial void OverridePendingRootForTests(ref string root)=>root=Root;
  static partial void OverridePendingReceiptForTests(string id,ref bool handled,ref string path){handled=true;path=ReceiptPath(id);}
  internal static string PendingRootEntryForTest=>PendingRoot;
  internal static string PendingReceiptEntryForTest(string id)=>PendingReceipt(id);
 }
 public static partial class ReceiptHold {
  internal static Func<string,string> PathFor=Program.MutationReceiptPath;
  static partial void OverrideHeldReceiptForTests(string id,ref bool handled,ref string path){handled=true;path=PathFor(id);}
  internal static string HeldReceiptEntryForTest(string id)=>HeldReceipt(id);
 }
}
