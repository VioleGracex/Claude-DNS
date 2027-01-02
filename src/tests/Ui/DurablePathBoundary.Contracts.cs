using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  public static int RunDurablePathBoundaryContracts(string productAssembly=null) {
   try {
    RunDurableReceiptContracts();
    RunDurableOperationFaultContracts();
    string id=new string('a',32),machine=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),AppIdentity.StorageName,"operation-"+id+".json");
    string user=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),AppIdentity.StorageName);
    Check(Program.MutationReceiptPath(id)==machine&&PendingElevation.PendingReceiptEntryForTest(id)==machine&&ReceiptHold.HeldReceiptEntryForTest(id)==machine,
     "durable paths: stand retains the three original live path defaults");
    Check(PendingElevation.PendingRootEntryForTest==user,"durable paths: stand retains original user marker root");
    Check(!ReceiptHold.Admitted,"durable paths: no receipt admitted at fixture entry");
    string oldRoot=PendingElevation.Root;var oldPending=PendingElevation.ReceiptPath;var oldHeld=ReceiptHold.PathFor;var oldLocation=Program.MutationReceiptLocation;
    string fixture=Path.Combine(Path.GetTempPath(),"agdns-durable-path-"+Guid.NewGuid().ToString("N"));
    string markers=Path.Combine(fixture,"user"),receipts=Path.Combine(fixture,"machine");
    Directory.CreateDirectory(markers);Directory.CreateDirectory(receipts);
    Console.WriteLine("DURABLE_PATH_FIXTURE_RETAINED "+fixture);
    try {
     int calls=0;string received=null;
     Program.MutationReceiptLocation=x=>{calls++;received=x;return Path.Combine(receipts,"operation-"+x+".json");};
     string first=Program.MutationReceiptPath(id);
     Check(calls==1&&received==id&&first==Path.Combine(receipts,"operation-"+id+".json"),"durable paths: program forwards exact identity once");
     Check(PendingElevation.PendingReceiptEntryForTest(id)==first&&ReceiptHold.HeldReceiptEntryForTest(id)==first&&calls==3,
      "durable paths: default method-group delegates observe current program resolver");
     PendingElevation.ReceiptPath=x=>Path.Combine(receipts,"pending-"+x+".json");
     ReceiptHold.PathFor=x=>Path.Combine(receipts,"held-"+x+".json");
     Check(PendingElevation.PendingReceiptEntryForTest(id)!=first&&ReceiptHold.HeldReceiptEntryForTest(id)!=first&&PendingElevation.PendingReceiptEntryForTest(id)!=ReceiptHold.HeldReceiptEntryForTest(id),
      "durable paths: pending, held and program paths remain independently configurable");
     foreach(string kind in new[]{"program","pending","held"}) {
      Func<string,string> answer=x=>null;
      SetDurablePathFixture(kind,answer);
      Check(ReadDurablePathFixture(kind,id)==null,"durable paths: explicit null result retained for "+kind);
      SetDurablePathFixture(kind,x=>throw new IOException("fixture-path-failure"));bool threw=false;
      try{ReadDurablePathFixture(kind,id);}catch(IOException e){threw=e.Message=="fixture-path-failure";}
      Check(threw,"durable paths: path exception retained for "+kind);
      SetDurablePathFixture(kind,null);threw=false;
      try{ReadDurablePathFixture(kind,id);}catch(NullReferenceException){threw=true;}
      Check(threw,"durable paths: null delegate never falls through to owner paths for "+kind);
     }
     PendingElevation.Root=markers;PendingElevation.ReceiptPath=x=>Path.Combine(receipts,"operation-"+x+".json");
     var now=DateTimeOffset.UtcNow;PendingElevation.Mark(id,"enable",now.AddMinutes(1));
     string marker=Path.Combine(markers,"pending-"+id+".json"),before=File.ReadAllText(marker);
     Check(PendingElevation.Inspect(now)==PendingElevation.State.Busy&&File.Exists(marker),"durable paths: admitted marker with missing receipt is busy");
     Check(PendingElevation.Inspect(now.AddHours(1))==PendingElevation.State.Unresolved&&File.ReadAllText(marker)==before,"durable paths: elapsed time cannot erase admitted uncertainty");
     PendingElevation.ClearResolved();Check(File.ReadAllText(marker)==before,"durable paths: absent terminal receipt cannot reconcile marker");
     bool duplicate=false;try{PendingElevation.Mark(id,"restore",now.AddMinutes(2));}catch(IOException){duplicate=true;}
     Check(duplicate&&File.ReadAllText(marker)==before,"durable paths: duplicate CreateNew preserves exact admitted preimage");
     PendingElevation.EnsureMarked(id,"enable",now.AddMinutes(3));
     Check(File.ReadAllText(marker)==before,"durable paths: inherited admission retains original bytes and deadline");
     File.WriteAllText(PendingElevation.ReceiptPath(id),JsonSerializer.Serialize(new{OperationId=id,Action="restore",Quiescent=true,ExitCode=0}));
     Check(PendingElevation.Inspect(now)==PendingElevation.State.Unresolved&&File.Exists(marker),"durable paths: wrong action cannot retire admission");
     File.WriteAllText(PendingElevation.ReceiptPath(id),JsonSerializer.Serialize(new{OperationId=id,Action="enable",Quiescent=true,ExitCode=0}));
     PendingElevation.ClearResolved();
     Check(!File.Exists(marker)&&PendingElevation.Inspect(now)==PendingElevation.State.None,"durable paths: matching terminal identity retires only admitted marker");
     string other=new string('b',32);PendingElevation.Mark(other,"restore",now.AddMinutes(1));marker=Path.Combine(markers,"pending-"+other+".json");
     PendingElevation.ReceiptPath=x=>null;
     Check(PendingElevation.Inspect(now)==PendingElevation.State.Busy&&File.Exists(marker),"durable paths: null receipt answer retains pending operation");
     PendingElevation.ReceiptPath=x=>throw new IOException("fixture-read-path");bool pathFailed=false;
     try{PendingElevation.Inspect(now);}catch(IOException e){pathFailed=e.Message=="fixture-read-path";}
     Check(pathFailed&&File.Exists(marker),"durable paths: inspect path failure cannot report resolved");
     PendingElevation.ClearResolved();Check(File.Exists(marker),"durable paths: reconciliation path failure preserves admission");
     PendingElevation.Root=null;
     Check(PendingElevation.PendingRootEntryForTest==null&&PendingElevation.Inspect(now)==PendingElevation.State.Unresolved,"durable paths: explicit null root remains invalid and fails closed");
     PendingElevation.Root=Path.Combine(fixture,"not-a-directory");File.WriteAllText(PendingElevation.Root,"retain");
     Check(PendingElevation.Inspect(now)==PendingElevation.State.Unresolved,"durable paths: root file fails closed independently of receipt delegate");
     bool markerFailed=false;try{PendingElevation.Mark(new string('c',32),"restore",now.AddMinutes(1));}catch(IOException){markerFailed=true;}
     Check(markerFailed&&File.ReadAllText(PendingElevation.Root)=="retain","durable paths: marker admission failure preserves root file");
     ReceiptHold.PathFor=x=>throw new IOException("fixture-held-path");bool heldFailed=false;
     try{ReceiptHold.Begin(id,"enable");}catch(IOException e){heldFailed=e.Message=="fixture-held-path";}
     Check(heldFailed&&!ReceiptHold.Admitted,"durable paths: held path failure precedes protected-directory access and admission");
    }finally{PendingElevation.Root=oldRoot;PendingElevation.ReceiptPath=oldPending;ReceiptHold.PathFor=oldHeld;Program.MutationReceiptLocation=oldLocation;}
    if(productAssembly!=null) {
     CheckDurablePathProductBoundary(productAssembly,id,machine,user);
     CheckRecoveryUiProductBoundary(productAssembly);CheckMutationProductBoundary(productAssembly);
     CheckDiagnosticProductBoundary(productAssembly);CheckReadOnlyProductBoundary(productAssembly);CheckBrowserProductBoundary(productAssembly);
    }
    Console.WriteLine("DURABLE_PATH_BOUNDARY_PASS "+passed);return 0;
   }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
  }
  static void SetDurablePathFixture(string kind,Func<string,string> resolver) {
   if(kind=="program")Program.MutationReceiptLocation=resolver;else if(kind=="pending")PendingElevation.ReceiptPath=resolver;else ReceiptHold.PathFor=resolver;
  }
  static string ReadDurablePathFixture(string kind,string id)=>kind=="program"?Program.MutationReceiptPath(id):kind=="pending"?PendingElevation.PendingReceiptEntryForTest(id):ReceiptHold.HeldReceiptEntryForTest(id);
  static void CheckDurablePathProductBoundary(string file,string id,string machine,string user) {
   // Resolve paths only. Never invoke Main/Elevate/Mark/Begin or read the owner's marker directory.
   var context=new AssemblyLoadContext("durable-path-product-"+Guid.NewGuid().ToString("N"),true);
   try {
    var assembly=context.LoadFromAssemblyPath(Path.GetFullPath(file));const BindingFlags flags=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    Type TypeOf(string name)=>assembly.GetType("AntigravityGeminiDns."+name,true);
    string Read(string type,string method)=>(string)TypeOf(type).GetMethod(method,flags).Invoke(null,new object[]{id});
    foreach(var item in new[]{
     (Type:"Program",Forbidden:new[]{"MutationReceiptLocation","OverrideMutationReceiptForTests"}),
     (Type:"PendingElevation",Forbidden:new[]{"Root","ReceiptPath","OverridePendingRootForTests","OverridePendingReceiptForTests","get_PendingRootEntryForTest","PendingReceiptEntryForTest"}),
     (Type:"ReceiptHold",Forbidden:new[]{"PathFor","OverrideHeldReceiptForTests","HeldReceiptEntryForTest"})}) {
     var type=TypeOf(item.Type);var members=type.GetFields(flags).Select(x=>x.Name).Concat(type.GetMethods(flags).Select(x=>x.Name));
     Check(!members.Intersect(item.Forbidden).Any(),"durable product boundary: no injection field, test partial or accessor in "+item.Type);
    }
    Check(TypeOf("PendingElevation").GetField("LiveRoot",flags).IsInitOnly,"durable product boundary: live user root is initialized readonly");
    Check(Read("Program","MutationReceiptPath")==machine,"durable product boundary: actual product resolves protected machine receipt directly");
    Check(Read("PendingElevation","PendingReceipt")==machine&&Read("ReceiptHold","HeldReceipt")==machine,"durable product boundary: actual pending/held defaults use the same machine receipt");
    Check((string)TypeOf("PendingElevation").GetProperty("PendingRoot",flags).GetValue(null)==user,"durable product boundary: actual product retains per-user marker root");
   }finally{context.Unload();}
  }
 }
}
