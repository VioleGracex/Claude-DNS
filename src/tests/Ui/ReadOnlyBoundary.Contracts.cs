using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  sealed class ReadUiScope:IDisposable {
   readonly Action closed;internal ReadUiScope(Action closed){this.closed=closed;}
   public void Dispose()=>closed();
  }
  public static int RunReadOnlyBoundaryContracts(string productAssembly=null) {
   try {
    int started=NetworkLifetime.Started;
    using(var form=new MainForm(true)) {
     form.Show();Application.DoEvents();form.SmokeState("idle");
     Pump(form.MeasureProfilesForTest(true));Pump(form.RefreshForTest());
     Check(!form.ReadOnlyTestServices.CanMeasure&&!form.ReadOnlyTestServices.CanReadStatus&&NetworkLifetime.Started==started,
      "read UI: default smoke adapter admits no measurement or engine status work");
     int opens=0,closes=0,calls=0;
     form.ReadOnlyTestServices.ProfileScope=()=>{opens++;return new ReadUiScope(()=>closes++);};
     form.SpeedSource=async(t,s,ct)=>{calls++;await Task.Delay(20,ct);return new SpeedResult{Ms=37,Utc=DateTime.UtcNow};};
     Pump(form.MeasureProfilesForTest(true),4000);
     Check(calls>1&&opens==1&&closes==1&&NetworkLifetime.Started==started,
      "read UI: all profile jobs share one adapter-owned batch scope and release it without live fallback");
     form.SpeedSource=null;
     const string active="{\"State\":\"DNS active\",\"Active\":true,\"JournalPhase\":\"Active\",\"Servers\":[\"83.220.169.155\"],\"Template\":\"https://dns.comss.one/dns-query\"}";
     var fresh=new TaskCompletionSource<(int Code,string Output)>();form.StatusSource=_=>fresh.Task;
     var first=form.RefreshForTest();Check(!first.IsCompleted,"read UI: injected status stays asynchronous");
     fresh.SetResult((0,active));Pump(first);Check(form.BridgeActive,"read UI: current status publishes through the normal presenter");
     form.SmokeState("idle");
     var late=new TaskCompletionSource<(int Code,string Output)>();form.StatusSource=_=>late.Task;
     var second=form.RefreshForTest();form.SetBusyForTest(true);form.SetBusyForTest(false);
     late.SetResult((0,active));Pump(second);
     Check(!form.BridgeActive,"read UI: a user operation supersedes a delayed status answer");
     form.StatusSource=null;Pump(form.RefreshForTest());
     Check(NetworkLifetime.Started==started,"read UI: fake status never falls through to the live engine");
    }
    RunStage02ProfileNetworkTests();
    var live=new LiveReadOnlyUiServices();
    Check(!NetworkLifetime.HasSession&&NetworkLifetime.Active==0,"read UI: live-scope probe begins quiescent");
    started=NetworkLifetime.Started;
    using(live.OpenProfileMeasurementSession()) {
     Check(NetworkLifetime.HasSession,"read UI: the live batch scope belongs to the caller's async context");
     var inherited=Task.WhenAll(Enumerable.Range(0,3).Select(_=>Task.Run(()=>NetworkLifetime.HasSession))).GetAwaiter().GetResult();
     Check(inherited.All(x=>x),"read UI: parallel profile continuations inherit the batch session");
     Task.WhenAll(Enumerable.Range(0,3).Select(_=>live.MeasureProfileAsync("https://example.invalid/dns-query",Array.Empty<string>(),Program.Target,CancellationToken.None))).GetAwaiter().GetResult();
     Check(NetworkLifetime.Started==started+1,"read UI: profile adapter opens no additional worker inside its batch");
    }
    Check(!NetworkLifetime.HasSession&&NetworkLifetime.Active==0,"read UI: live batch disposal drains its worker");
    started=NetworkLifetime.Started;
    var empty=live.MeasureSingleAsync("https://example.invalid/dns-query",Array.Empty<string>(),Program.Target,CancellationToken.None).GetAwaiter().GetResult();
    Check(empty.Error=="NO_BRIDGE"&&NetworkLifetime.Started==started+1&&!NetworkLifetime.HasSession&&NetworkLifetime.Active==0,
     "read UI: single measurement owns and drains its worker without leaking scope to the caller");
    if(productAssembly!=null)CheckReadOnlyProductBoundary(productAssembly);
    Console.WriteLine("READ_ONLY_UI_BOUNDARY_PASS "+passed);return 0;
   }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
  }
  static void CheckReadOnlyProductBoundary(string path) {
   using var stream=File.OpenRead(path);using var pe=new PEReader(stream);var metadata=pe.GetMetadataReader();
   var types=metadata.TypeDefinitions.Select(h=>metadata.GetTypeDefinition(h)).ToArray();
   var names=types.Select(t=>metadata.GetString(t.Name)).ToArray();
   Check(!names.Contains("FakeReadOnlyUiServices")&&names.Contains("IReadOnlyUiServices")&&names.Contains("LiveReadOnlyUiServices"),
    "read UI boundary: product has only its contract and live adapter");
   var form=types.Single(t=>metadata.GetString(t.Name)=="MainForm");
   var members=form.GetMethods().Select(h=>metadata.GetString(metadata.GetMethodDefinition(h).Name))
    .Concat(form.GetProperties().Select(h=>metadata.GetString(metadata.GetPropertyDefinition(h).Name)))
    .Concat(form.GetFields().Select(h=>metadata.GetString(metadata.GetFieldDefinition(h).Name))).ToArray();
   Check(!members.Intersect(new[]{"SpeedSource","StatusSource","ReadOnlyTestServices","ConfigureReadOnlyTestServices","MeasureSpeedForTest","MeasureProfilesForTest","CurrentSpeed","RefreshForTest"}).Any(),
    "read UI boundary: product contains no mutable read seams or moved test accessors");
   var field=form.GetFields().Select(h=>metadata.GetFieldDefinition(h)).Single(f=>metadata.GetString(f.Name)=="readUi");
   Check((field.Attributes&FieldAttributes.InitOnly)!=0,"read UI boundary: product service reference is readonly");
  }
 }
}
