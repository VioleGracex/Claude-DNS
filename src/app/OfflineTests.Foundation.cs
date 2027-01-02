using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  // Process fixtures and smoke forms only: no network, registry or native policy writes.
  public static int RunFoundationContracts() {
   try {
    Task.Run(RunSessionFoundation).GetAwaiter().GetResult();
    RunFoundationUi();RunEngineChannelTests();
    using(var transport=new LiveTransport()) {
     var client=typeof(LiveTransport).GetMethod("Client",BindingFlags.Instance|BindingFlags.NonPublic);
     var one=new ProfileSpec{Id="same-id",Template="https://one.invalid/dns-query"};
     var two=new ProfileSpec{Id="same-id",Template="https://two.invalid:8443/dns-query"};
     var first=client.Invoke(transport,new object[]{one,"192.0.2.1"});
     Check(ReferenceEquals(first,client.Invoke(transport,new object[]{one,"192.0.2.1"}))&&!ReferenceEquals(first,client.Invoke(transport,new object[]{two,"192.0.2.1"})),"transport: pooling preserves endpoint and port isolation at same pin");
    }
    Console.WriteLine("FOUNDATION_PASS "+passed);return 0;
   }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
  }
  static async Task RunSessionFoundation() {
   int before=NetworkLifetime.Started;
   Task<string> Fixture(string value,int delay=0,int budget=5000,CancellationToken ct=default)=>
    NetworkLifetime.Run<string>("session-fixture",new{Value=value,Delay=delay},budget,ct);
   using(var scope=NetworkLifetime.OpenSession()) {
    Check(await Fixture("first\nsecond")=="first\nsecond","session: compact frame round-trips embedded newline");
    Check(await Fixture(new string('x',65536))==new string('x',65536),"session: large frame stays one bounded protocol line");
    using(var cancel=new CancellationTokenSource()) {
     var blocked=Fixture("blocked",30000,10000,cancel.Token);var quick=Fixture("healthy");
     Check(await quick.WaitAsync(TimeSpan.FromSeconds(3))=="healthy"&&!blocked.IsCompleted,"session: slow first request cannot block healthy sibling");
     cancel.Cancel();bool cancelled=false;try{await blocked;}catch(OperationCanceledException){cancelled=true;}
     Check(cancelled,"session: caller cancellation never publishes late success");
    }
    var expired=Enumerable.Range(0,8).Select(async _=>{try{await Fixture("expired",30000,100);return false;}catch(OperationCanceledException){return true;}}).ToArray();
    Check((await Task.WhenAll(expired)).All(x=>x),"session: expired active and queued requests are refused");
    Check(await Fixture("after-timeouts").WaitAsync(TimeSpan.FromSeconds(3))=="after-timeouts","session: expired queue does not starve next intent");
    using(var nested=NetworkLifetime.OpenSession())Check(await Fixture("nested")=="nested","session: nested owner reuses worker");
    Check(await Fixture("after-nested")=="after-nested","session: nested disposal cannot close outer owner");
    var oldScope=Program.InScope(false,true,false,()=>NetworkLifetime.Run<string>("scope-fixture",new{Delay=100},5000));
    var newScope=Program.InScope(true,false,true,()=>NetworkLifetime.Run<string>("scope-fixture",new{Delay=0},5000));
    Check(await oldScope=="False/True/False"&&await newScope=="True/False/True","session: compensation and concurrent requests keep their own service scope");
    Check(NetworkLifetime.Started-before==1,"session: whole operation uses exactly one child");
   }
   Check(NetworkLifetime.Active==0&&NetworkLifetime.Started==NetworkLifetime.Drained,"session: disposal confirms process exit before idle0");
   var both=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);int owners=0;
   async Task<string> Independent(string name) {
    using var scope=NetworkLifetime.OpenSession();if(Interlocked.Increment(ref owners)==2)both.TrySetResult(true);
    await both.Task.WaitAsync(TimeSpan.FromSeconds(5));return await Fixture(name);
   }
   var names=await Task.WhenAll(Task.Run(()=>Independent("a")),Task.Run(()=>Independent("b")));
   Check(names.SequenceEqual(new[]{"a","b"}),"session: concurrent independent owners return their own replies");
   Check(NetworkLifetime.Active==0&&NetworkLifetime.Started==NetworkLifetime.Drained,"session: independent operation scopes both drain");
   // Exercise the actual Write catch after EOF; Dispose must release its scope even with closed=true.
   using(var process=new Process{StartInfo=new ProcessStartInfo(Environment.ProcessPath){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true}}) {
    process.StartInfo.ArgumentList.Add("--network-worker");process.StartInfo.ArgumentList.Add("--session");process.Start();process.StandardInput.Close();await process.WaitForExitAsync();
    var attached=new EngineChannel.Attached(process);var owned=NetworkLifetime.OpenSession();
    typeof(EngineChannel.Attached).GetField("session",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(attached,owned);
    typeof(EngineChannel.Attached).GetMethod("Write",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(attached,new object[]{new{Id=1,Ok=true}});
    attached.Dispose();attached.Dispose();
    Check(NetworkLifetime.Active==0&&NetworkLifetime.Started==NetworkLifetime.Drained,"channel: broken pipe drains owned worker, disposal idempotent");
   }
   using var text=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(new string('a',NetworkLifetime.ProtocolBytes+1)));
   bool bounded=false;try{NetworkWorker.ReadLineBounded(new StreamReader(text));}catch(InvalidDataException){bounded=true;}
   Check(bounded,"session: oversized protocol input is refused");
  }
  static void RunFoundationUi() {
   bool english=L.En;L.En=false;
   try {
    using var form=new MainForm(true);form.JournalReader=()=>"{\"Phase\":\"Active\"}";
    foreach(var code in new[]{"CONNECTION_SELECTION_TIMEOUT","ALL_PROVIDERS_UNAVAILABLE","EXPLICIT_TRUST_DECLINED","CANCELLED_BEFORE_MUTATION"}) {
     form.SmokeState("active");var context=form.CaptureDiagnosticContext();form.SetBusyForTest(true);
     var outcome=new AssistedResult(code=="CANCELLED_BEFORE_MUTATION"?AssistedOutcome.CancelledNoChange:AssistedOutcome.Refused,code,false,"NONE",null);
     form.PresentUnchangedOutcome(outcome,context.Revision,"synthetic-network");
     if(code=="CONNECTION_SELECTION_TIMEOUT"||code=="ALL_PROVIDERS_UNAVAILABLE")form.ShowConnectionUnavailable(outcome);
     form.SetBusyForTest(false);
     Check(form.BridgeActive&&form.StatusText=="Мост подключён"&&form.BridgeText=="Отключить мост","UI: outcome preparation retains active bridge on "+code);
    }
    form.SmokeState("active");var stale=form.CaptureDiagnosticContext();form.InvalidateNetworkEvidence();
    form.PresentUnchangedOutcome(new AssistedResult(AssistedOutcome.Refused,"CONNECTION_SELECTION_TIMEOUT",false,"NONE",null),stale.Revision,"synthetic-network");
    Check(!form.BridgeActive,"UI: no-write refusal cannot resurrect stale network evidence");
    form.SmokeState("active");var changed=form.CaptureDiagnosticContext();
    form.PresentUnchangedOutcome(new AssistedResult(AssistedOutcome.Refused,"CONNECTION_SELECTION_TIMEOUT",true,"NONE",null),changed.Revision,"synthetic-network");
    Check(!form.BridgeActive,"UI: changed outcome never takes no-write preservation path");
    form.SmokeState("active");var unknown=form.CaptureDiagnosticContext();
    form.PresentUnchangedOutcome(new AssistedResult(AssistedOutcome.Refused,"CONNECTION_SELECTION_TIMEOUT",false,"NONE",null),unknown.Revision,null);
    Check(!form.BridgeActive,"UI: unknown network context cannot preserve active evidence");
   }finally{L.En=english;}
  }
 }
}
