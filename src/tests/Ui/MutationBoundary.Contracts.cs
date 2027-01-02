using System;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  public static int RunMutationBoundaryContracts(string productAssembly=null) {
   try {
    int started=NetworkLifetime.Started;
    using(var form=new MainForm(true)) {
     form.JournalReader=()=>null;form.Show();Application.DoEvents();form.SmokeState("active");
     bool refused=false;
     try{Pump(form.MutationEntryForTest("fixture-unsupported"));}catch(InvalidOperationException e){refused=e.Message.Contains("mutation hook");}
     Check(refused,"mutation boundary: default smoke admission refuses before the live action path");
     bool silentChecked=false;form.CanRepairSilently=()=>{silentChecked=true;return false;};
     var repair=form.AutoRepairAsync(new HealthReport{Code="fixture"});Pump(repair);
     Check(!repair.Result&&!silentChecked,"mutation boundary: default smoke auto-repair is refused before privilege checks");
     int mutations=0;string action=null;bool repairFlag=false;
     var completion=new TaskCompletionSource<bool>();
     form.MutateHook=(a,r)=>{mutations++;action=a;repairFlag=r;return completion.Task;};
     form.SetBusyForTest(true);
     var running=form.MutationEntryForTest("fixture-unsupported",true);
     Check(mutations==1&&action=="fixture-unsupported"&&repairFlag&&!running.IsCompleted,
      "mutation boundary: the stand override retains its pre-admission position and asynchronous result");
     completion.SetResult(true);Pump(running);
     form.MutateHook=(_,_)=>null;bool nullRejected=false;
     try{Pump(form.MutationEntryForTest("fixture-unsupported"));}catch(NullReferenceException){nullRejected=true;}
     Check(nullRejected,"mutation boundary: an invalid configured task cannot fall through to live work");
     form.SetBusyForTest(false);form.SmokeState("active");
     form.MutateHook=(_,_)=>{mutations++;return Task.CompletedTask;};
     int before=mutations;Pump(form.ProfileApplyEntryForTest());
     Check(mutations==before,"mutation boundary: a mutation override alone does not admit smoke profile application");
     int profiles=0;form.ApplyProfileHook=()=>{profiles++;return Task.CompletedTask;};
     Pump(form.ProfileApplyEntryForTest());
     Check(profiles==1&&mutations==before,"mutation boundary: profile application uses its own stand override");
     form.SetBusyForTest(true);Pump(form.ProfileApplyEntryForTest());form.SetBusyForTest(false);
     form.SmokeState("idle");Pump(form.ProfileApplyEntryForTest());
     Check(profiles==1,"mutation boundary: profile override still observes busy and active-route admission");
     string shown=null;form.ConsentPrompt=(title,detail)=>{shown=title+"|"+detail;return false;};
     Check(!form.ConsentEntryForTest("fixture-title","fixture-detail")&&shown=="fixture-title|fixture-detail",
      "mutation boundary: a declined consent override stays declined and receives the displayed boundary");
     form.ConsentPrompt=(_,_)=>true;
     Check(form.ConsentEntryForTest("fixture-title","fixture-detail"),"mutation boundary: explicit stand consent can be accepted");
     Check(NetworkLifetime.Started==started,"mutation boundary: all smoke overrides and refusals perform no live engine work");
    }
    var previous=Program.BeforeElevationSpawn;
    try {
     int calls=0;using var cancelled=new CancellationTokenSource();
     Program.BeforeElevationSpawn=()=>{calls++;cancelled.Cancel();};Program.ElevationHookEntryForTest();
     Check(calls==1&&cancelled.IsCancellationRequested,"mutation boundary: the stand pre-spawn callback preserves synchronous cancellation");
     Program.BeforeElevationSpawn=null;Program.ElevationHookEntryForTest();
     Check(calls==1,"mutation boundary: an unset stand pre-spawn callback does nothing");
    }finally{Program.BeforeElevationSpawn=previous;}
    // Existing semantic-consent tests redirect all registry writes to their unique test subkey.
    // No call to real Elevate/UAC is made by this command on the host.
    RunStage01TrustTests();
    if(productAssembly!=null)CheckMutationProductBoundary(productAssembly);
    Console.WriteLine("MUTATION_UI_BOUNDARY_PASS "+passed);return 0;
   }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
  }
  static void CheckMutationProductBoundary(string path) {
   using var stream=File.OpenRead(path);using var pe=new PEReader(stream);var metadata=pe.GetMetadataReader();
   var types=metadata.TypeDefinitions.Select(h=>metadata.GetTypeDefinition(h)).ToArray();
   foreach(string name in new[]{"MainForm","Program"}) {
    var type=types.Single(t=>metadata.GetString(t.Name)==name);
    var members=type.GetMethods().Select(h=>metadata.GetString(metadata.GetMethodDefinition(h).Name))
     .Concat(type.GetFields().Select(h=>metadata.GetString(metadata.GetFieldDefinition(h).Name))).ToArray();
    string[] forbidden={"MutateHook","ApplyProfileHook","ConsentPrompt","BeforeElevationSpawn","BeforeElevationSpawnForTests",
     "MutationOverrideAvailableForTests","OverrideMutationForTests","ProfileOverrideAvailableForTests","OverrideProfileApplyForTests",
     "OverrideConsentForTests","MutationEntryForTest","ProfileApplyEntryForTest","ConsentEntryForTest","ElevationHookEntryForTest"};
    Check(!members.Intersect(forbidden).Any(),"mutation product boundary: "+name+" contains no moved callback, test interception or new accessor");
   }
  }
 }
}
