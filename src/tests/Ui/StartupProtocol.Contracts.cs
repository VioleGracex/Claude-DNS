using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  static StartupProtocol.Request StartupRequest(string action="startup-enable",string settlement="off",long? deadline=null)=>
   new(Guid.NewGuid().ToString("N"),action,"S-1-5-21-1-2-3-4",deadline??DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeMilliseconds(),Environment.ProcessPath,settlement);
  static StartupProtocol.Store StartupStore(string name) {
   string root=Path.Combine(StartupProtocol.FixtureRoot,name);Directory.CreateDirectory(root);
   return new StartupProtocol.Store(Path.Combine(root,"user"),Path.Combine(root,"protected"));
  }
  static void StartupReceiptFixture(StartupProtocol.Store store,StartupProtocol.Request request,StartupProtocol.Receipt receipt) {
   Directory.CreateDirectory(store.ReceiptRoot);File.WriteAllText(store.ReceiptPath(request),JsonSerializer.Serialize(receipt));
  }
  public static int RunStartupProtocolContracts(string productAssembly=null) {
   try {
    if(StartupProtocol.FixtureRoot!=null||StartupProtocol.RetainedForTest!=0)throw new Exception("Startup fixture must start fresh");
    string root=Path.Combine(Path.GetTempPath(),"agdns-startup-protocol-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
    Console.WriteLine("STARTUP_PROTOCOL_FIXTURE_RETAINED "+root);StartupProtocol.FixtureRoot=root;
    int launches=0,settlements=0;StartupProtocol.FixtureSettlement=_=>{settlements++;return true;};
    StartupProtocol.FixtureLaunch=(store,request,info)=>{launches++;throw new Exception("Unexpected launch");};
    try {
     var store=StartupStore("pre-cancel");using(var stop=new CancellationTokenSource()) {
      stop.Cancel();bool cancelled=false;try{StartupProtocol.Parent(store,StartupRequest(),stop.Token).GetAwaiter().GetResult();}catch(OperationCanceledException){cancelled=true;}
      Check(cancelled&&launches==0&&!File.Exists(store.PendingPath),"startup protocol: pre-cancel creates no admission or UAC work");
     }
     store=StartupStore("expired-before-launch");int code=StartupProtocol.Parent(store,StartupRequest(deadline:DateTimeOffset.UtcNow.AddSeconds(-1).ToUnixTimeMilliseconds()),default).GetAwaiter().GetResult();
     Check(code==StartupProtocol.Expired&&launches==0&&!File.Exists(store.PendingPath),"startup protocol: original expired deadline refuses before admission/UAC");
     foreach(string bad in new[]{"enable","restore","integration","startup-other"}) {
      bool refused=false;try{StartupProtocol.Parent(StartupStore("bad-"+bad),StartupRequest(bad),default).GetAwaiter().GetResult();}catch(ArgumentException){refused=true;}
      Check(refused&&launches==0,"startup protocol: DNS/unknown action cannot enter startup namespace "+bad);
     }
     store=StartupStore("corrupt-admission");Directory.CreateDirectory(store.UserRoot);File.WriteAllText(store.PendingPath,"truncated");
     code=StartupProtocol.Parent(store,StartupRequest(),default).GetAwaiter().GetResult();
     Check(code==StartupProtocol.Unconfirmed&&File.ReadAllText(store.PendingPath)=="truncated"&&launches==0,"startup protocol: corrupt/failed durable admission is retained and forbids launch");
     store=StartupStore("write-failure");StartupProtocol.FixtureWrite=(path,stream)=>{if(path==store.PendingPath){stream.Write(new byte[]{1,2,3});throw new IOException("Injected durable admission write failure");}};
     try {
      code=StartupProtocol.Parent(store,StartupRequest(),default).GetAwaiter().GetResult();
      Check(code==StartupProtocol.Unconfirmed&&File.Exists(store.PendingPath)&&new FileInfo(store.PendingPath).Length==3&&launches==0,"startup protocol: failed partial durable write retains bytes and forbids UAC");
     }finally{StartupProtocol.FixtureWrite=null;}
     store=StartupStore("late-cancel");var request=StartupRequest();var pending=new TaskCompletionSource<StartupProtocol.LaunchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
     StartupProtocol.FixtureLaunch=(s,q,info)=>{
      launches++;Check(s.LoadPending()==q,"startup protocol: exact durable admission precedes launch callback");
      Check(info.UseShellExecute&&info.Verb=="runas"&&info.Arguments==StartupProtocol.Arguments(q)&&info.Arguments.Contains(q.NotAfterMs.ToString(System.Globalization.CultureInfo.InvariantCulture)),"startup protocol: fixed startup verb/SID/opID/original deadline carried to UAC");return pending.Task;};
     using(var stop=new CancellationTokenSource()) {
      var parent=StartupProtocol.Parent(store,request,stop.Token);
      try {
       Check(!parent.IsCompleted,"startup protocol: pending synchronous UAC launch does not block caller thread");stop.Cancel();
       code=parent.GetAwaiter().GetResult();
       Check(code==StartupProtocol.Unconfirmed&&File.Exists(store.PendingPath)&&File.Exists(store.CancelPath(request)),"startup protocol: cancel retains admission and writes durable child cancellation");
       int writes=0;int late=StartupProtocol.Child(store,request,_=>{writes++;return 0;});
       Check(late==ElevatedStartup.Cancelled&&writes==0,"startup protocol: approval after cancellation reaches terminal refusal before protected/task body");
       pending.SetResult(new(late,false));
       Check(store.TryTerminal(request,out int terminal)&&terminal==late,"startup protocol: cancelled late child leaves identity-matched terminal refusal");
       int before=settlements;Check(store.Reconcile()&&!File.Exists(store.PendingPath)&&settlements==before,"startup protocol: terminal refusal reconciles without ordinary Run settlement");
      }finally{pending.TrySetResult(new(StartupProtocol.Unconfirmed,false));parent.GetAwaiter().GetResult();pending.Task.GetAwaiter().GetResult();}
     }
     store=StartupStore("late-deadline");request=StartupRequest(deadline:DateTimeOffset.UtcNow.AddMilliseconds(500).ToUnixTimeMilliseconds());pending=new(TaskCreationOptions.RunContinuationsAsynchronously);
     StartupProtocol.FixtureLaunch=(s,q,info)=>{launches++;return pending.Task;};var clock=Stopwatch.StartNew();
     var timed=StartupProtocol.Parent(store,request,default);
     try {
      code=timed.GetAwaiter().GetResult();
      Check(code==StartupProtocol.Unconfirmed&&clock.ElapsedMilliseconds<3000&&store.LoadPending()==request,"startup protocol: original wall deadline includes unresolved UAC launch and preserves uncertainty");
      int writes=0;int late=StartupProtocol.Child(store,request,_=>{writes++;return 0;});
      Check(late==StartupProtocol.Expired&&writes==0,"startup protocol: late approval never resets deadline or executes mutation body");pending.SetResult(new(late,false));
      Check(store.Reconcile(),"startup protocol: late no-write terminal outcome can reconcile");
     }finally{pending.TrySetResult(new(StartupProtocol.Unconfirmed,false));timed.GetAwaiter().GetResult();}
     store=StartupStore("cancel-under-gate");request=StartupRequest();pending=new(TaskCreationOptions.RunContinuationsAsynchronously);
     StartupProtocol.FixtureLaunch=(s,q,info)=>pending.Task;
     using(var stop=new CancellationTokenSource()) {
      var parent=StartupProtocol.Parent(store,request,stop.Token);
      try {
       using(var gate=new FileStream(Path.Combine(store.UserRoot,"admission.lock"),FileMode.Open,FileAccess.ReadWrite,FileShare.None)) {
        stop.Cancel();code=parent.GetAwaiter().GetResult();
        Check(code==StartupProtocol.Unconfirmed&&File.Exists(store.CancelPath(request)),"startup protocol: held admission gate cannot drop durable cancellation");
       }
       int writes=0;int late=StartupProtocol.Child(store,request,_=>{writes++;return 0;});
       Check(late==ElevatedStartup.Cancelled&&writes==0,"startup protocol: cancellation during lock contention still refuses late mutation");pending.SetResult(new(late,false));
      }finally{pending.TrySetResult(new(StartupProtocol.Unconfirmed,false));parent.GetAwaiter().GetResult();}
     }
     store=StartupStore("terminal-identity");request=StartupRequest();Check(store.Admit(request),"startup protocol: fresh admission created");
     int initialSettlements=settlements;
     foreach(var receipt in new[]{new StartupProtocol.Receipt(request with{Id=Guid.NewGuid().ToString("N")},"Terminal",0,true),new(request with{Action="startup-disable"},"Terminal",0,true),new(request with{NotAfterMs=request.NotAfterMs+1},"Terminal",0,true),new(request,"Started",null,false),new(request,"Terminal",0,false)}) {
      StartupReceiptFixture(store,request,receipt);Check(!store.Reconcile()&&File.Exists(store.PendingPath)&&settlements==initialSettlements,"startup protocol: mismatched/nonterminal receipt cannot retire uncertainty "+receipt.Status+receipt.Quiescent);
     }
     StartupReceiptFixture(store,request,new(request,"Terminal",0,true));StartupProtocol.FixtureTrusted=false;
     Check(!store.Reconcile()&&File.Exists(store.PendingPath),"startup protocol: untrusted receipt cannot acknowledge mutation");StartupProtocol.FixtureTrusted=true;
     Check(!store.Complete(request,7)&&File.Exists(store.PendingPath),"startup protocol: parent exit code must match terminal receipt");
     Check(store.Complete(request,0)&&settlements==initialSettlements+1&&!File.Exists(store.PendingPath),"startup protocol: matching terminal success settles ordinary Run before marker retirement");
     Check(store.Reconcile()&&settlements==initialSettlements+1,"startup protocol: reconciliation does not replay acknowledged settlement");
     store=StartupStore("denied");request=StartupRequest();StartupProtocol.FixtureLaunch=(s,q,info)=>{s.NoLaunch(q);return Task.FromResult(new StartupProtocol.LaunchResult(ElevatedStartup.Cancelled,true));};
     code=StartupProtocol.Parent(store,request,default).GetAwaiter().GetResult();
     Check(code==ElevatedStartup.Cancelled&&!File.Exists(store.PendingPath),"startup protocol: definite UAC denial retires only its unstarted admission");
     store=StartupStore("concurrent-admission");int concurrentLaunches=0;var released=new TaskCompletionSource<StartupProtocol.LaunchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
     StartupProtocol.FixtureLaunch=(s,q,info)=>{Interlocked.Increment(ref concurrentLaunches);return released.Task;};
     var first=Task.Run(()=>StartupProtocol.Parent(store,StartupRequest(),default));var second=Task.Run(()=>StartupProtocol.Parent(store,StartupRequest(),default));
     try {
      if(!SpinWait.SpinUntil(()=>Volatile.Read(ref concurrentLaunches)>0,5000))throw new Exception("Concurrent admission did not launch fixture");
      Check(concurrentLaunches==1,"startup protocol: simultaneous app instances admit exactly one launch");
     }finally{released.TrySetResult(new(StartupProtocol.Unconfirmed,false));Task.WhenAll(first,second).GetAwaiter().GetResult();}
     Check(concurrentLaunches==1&&File.Exists(store.PendingPath),"startup protocol: failed concurrent launch keeps one durable unresolved admission");
     foreach(string policy in new[]{"off","plain","keep"}) {
      store=StartupStore("settlement-"+policy);request=StartupRequest("startup-disable",policy);Check(store.Admit(request),"startup protocol: captured settlement admission "+policy);
      int child=StartupProtocol.Child(store,request,_=>0);StartupProtocol.Request seen=null;StartupProtocol.FixtureSettlement=q=>{seen=q;return false;};
      Check(child==0&&!store.Reconcile()&&seen==request&&File.Exists(store.PendingPath),"startup protocol: failed settlement retains exact restart intent "+policy);
      StartupProtocol.FixtureSettlement=q=>{seen=q;return true;};
      var restarted=new StartupProtocol.Store(store.UserRoot,store.ReceiptRoot);
      Check(restarted.Reconcile()&&seen.Settlement==policy&&!File.Exists(store.PendingPath),"startup protocol: restart completes captured confirmed settlement "+policy);
     }
     store=StartupStore("rpc-uncertainty");request=StartupRequest();Check(store.Admit(request),"startup protocol: service uncertainty admission");
     code=StartupProtocol.Child(store,request,session=>{session.ServicePending=true;return ElevatedStartup.TaskFailed;});
     Check(code==StartupProtocol.Unconfirmed&&!store.TryTerminal(request,out _)&&!store.Reconcile(),"startup protocol: terminated/failed Scheduler client cannot publish quiescent terminal receipt");
     Check(!new StartupProtocol.Store(store.UserRoot,store.ReceiptRoot).Admit(StartupRequest()),"startup protocol: restart/retry excluded even after original client ended");
     var other=new StartupProtocol.Store(Path.Combine(root,"other-user"),store.ReceiptRoot);var next=StartupRequest();other.Admit(next);int otherWrites=0;
     code=StartupProtocol.Child(other,next,_=>{otherWrites++;return 0;});
     Check(code==StartupProtocol.Unconfirmed&&otherWrites==0,"startup protocol: protected machine latch excludes another user after uncertain Scheduler work");
     store=StartupStore("held-started");request=StartupRequest();store.Admit(request);
     using(var session=store.BeginChild(request))Check(!store.TryTerminal(request,out _)&&!store.Reconcile(),"startup protocol: held Started receipt cannot be mistaken for terminal");
     Check(!store.Reconcile(),"startup protocol: abandoned Started receipt is not cleared by elapsed time or wrapper exit");
     store=StartupStore("terminal-write-failure");request=StartupRequest();store.Admit(request);int writeCalls=0;
     StartupProtocol.FixtureWrite=(path,stream)=>{if(path==store.ReceiptPath(request)&&++writeCalls==2){stream.WriteByte(1);throw new IOException("Injected terminal flush/readback failure");}};
     try {
      code=StartupProtocol.Child(store,request,_=>0);
      Check(code==StartupProtocol.Unconfirmed&&!store.TryTerminal(request,out _)&&!store.Reconcile(),"startup protocol: failed terminal write cannot retire uncertainty or settle Run");
     }finally{StartupProtocol.FixtureWrite=null;}
     Check(ElevatedStartup.RunCli(new[]{"--elevated-startup-enable","S-1-5-21-1-2-3-4"})==StartupProtocol.Required,"startup protocol: legacy SID-only mutation route refuses without startup protocol");
     Check(ElevatedStartup.RunCli(new[]{"--elevated-startup-enable"})==ElevatedStartup.Failed&&ElevatedStartup.RunCli(new[]{"--elevated-startup-other","x"})==ElevatedStartup.Failed,"startup protocol: malformed and unknown CLI refusals remain compatible");
     bool language=L.En;try{L.En=true;foreach(int status in new[]{StartupProtocol.Pending,StartupProtocol.Unconfirmed,StartupProtocol.Expired})
      Check(!MainForm.ElevatedMessage(status).Any(c=>c>='\u0400'&&c<='\u04ff'),"startup protocol: new error guidance has English translation "+status);
     }finally{L.En=language;}
     RunStartupProtocolUiContext();
     RunStartupExitObservationContract();
     if(productAssembly!=null)CheckStartupProtocolProduct(productAssembly);
     Console.WriteLine("STARTUP_PROTOCOL_BOUNDARY_PASS "+passed);return 0;
    }finally {
     if(!SpinWait.SpinUntil(()=>StartupProtocol.RetainedForTest==0,5000))throw new Exception("Startup fixture observers must drain before restoring routing");
     StartupProtocol.FixtureStore=null;StartupProtocol.FixtureLaunch=null;StartupProtocol.FixtureSettlement=null;StartupProtocol.FixtureWrite=null;StartupProtocol.FixtureWait=null;StartupProtocol.FixtureTrusted=true;StartupProtocol.FixtureRoot=null;
    }
   }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
  }
  sealed class StartupContextBackend:IElevatedStartupBackend,IStartupChangeBackend {
   internal readonly TaskCompletionSource<int> Completion=new(TaskCreationOptions.RunContinuationsAsynchronously);
   internal bool Enable,FromAutostartOff;internal int Calls;
   public Task<int> ChangeAsync(bool enable,bool fromAutostartOff,CancellationToken token){Calls++;Enable=enable;FromAutostartOff=fromAutostartOff;return Completion.Task;}
   public Task<int> EnableAsync(CancellationToken token)=>throw new Exception("Startup context lost");
   public Task<int> DisableAsync(CancellationToken token)=>throw new Exception("Startup context lost");
   public Task<ElevatedStartupInfo> QueryAsync(CancellationToken token)=>Task.FromResult(new ElevatedStartupInfo(ElevatedStartupState.Off,null,"FIXTURE"));
  }
  static void RunStartupProtocolUiContext() {
   string key=@"Software\AgDnsTest\StartupProtocol-"+Guid.NewGuid().ToString("N"),old=AutostartHelper.KeyName;bool created=false;
   try {
    using(var prior=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key,false))if(prior!=null)throw new IOException("Fresh startup GUID key required");
    using(var opened=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(key)){if(opened==null)throw new IOException("GUID registry fixture failed");created=true;}
    AutostartHelper.KeyName=key;AutostartHelper.SetEnabled(true,Environment.ProcessPath);
    using var form=new MainForm(true);var backend=new StartupContextBackend();form.ElevatedBackend=backend;form.Notice=_=>{};
    var change=form.SwitchElevatedAsync(false,true);
    try {
     Check(backend.Calls==1&&!backend.Enable&&backend.FromAutostartOff&&!change.IsCompleted,"startup protocol UI: specialized backend captures disable-from-autostart-off intent");
     // A protocol backend settles before returning its success. UI must not repeat this write.
     AutostartHelper.SetEnabled(false);form.Dispose();backend.Completion.SetResult(0);Pump(change);
     Check(!AutostartHelper.IsEnabled(Environment.ProcessPath),"startup protocol UI: confirmed ordinary Run settlement survives UI disposal");
    }finally{backend.Completion.TrySetResult(1);Pump(change);}
    using var laterForm=new MainForm(true);laterForm.Show();System.Windows.Forms.Application.DoEvents();
    var laterBackend=new StartupContextBackend();laterForm.ElevatedBackend=laterBackend;laterForm.Notice=_=>{};
    var stale=laterForm.SwitchElevatedAsync(true,false);
    try {
     AutostartHelper.SetEnabled(false);laterBackend.Completion.SetResult(0);
     // A second confirmed disable restores ordinary Run before the first UI continuation resumes.
     AutostartHelper.SetEnabled(true,Environment.ProcessPath);Pump(stale);
     Check(AutostartHelper.IsEnabled(Environment.ProcessPath),"startup protocol UI: queued old success cannot overwrite newer confirmed Run settlement");
    }finally{laterBackend.Completion.TrySetResult(1);Pump(stale);}
   }finally{AutostartHelper.KeyName=old;if(created)Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(key,false);}
  }
  static void RunStartupExitObservationContract() {
   using var child=Process.Start(new ProcessStartInfo(Program.PowerShell,"-NoProfile -NonInteractive -Command Start-Sleep -Seconds 30"){UseShellExecute=false,CreateNoWindow=true})??throw new IOException("Owned sleep fixture failed");
   _=child.Handle;int observations=0;
   StartupProtocol.FixtureWait=process=>{if(!ReferenceEquals(process,child))throw new Exception("Unexpected process wait");if(Interlocked.Increment(ref observations)==1)throw new IOException("Injected exit observation failure");};
   var wait=StartupProtocol.WaitForTerminal(child);
   try {
    Check(!wait.IsCompleted&&!child.HasExited,"startup protocol: failed exit observation retains exact live child ownership");
    child.Kill();int code=wait.GetAwaiter().GetResult();
    Check(child.HasExited&&code==child.ExitCode&&observations>=2,"startup protocol: observation retry returns only after exact owned child is terminal");
   }finally{try{if(!child.HasExited)child.Kill();}catch{}wait.GetAwaiter().GetResult();StartupProtocol.FixtureWait=null;}
  }
  static void CheckStartupProtocolProduct(string file) {
   var context=new AssemblyLoadContext("startup-protocol-"+Guid.NewGuid().ToString("N"),true);
   try {
    var assembly=context.LoadFromAssemblyPath(Path.GetFullPath(file));var protocol=assembly.GetType("AntigravityGeminiDns.StartupProtocol",true);
    const BindingFlags flags=BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public;
    var members=protocol.GetFields(flags).Select(f=>f.Name).Concat(protocol.GetMethods(flags).Select(m=>m.Name)).ToArray();
    Check(!members.Any(n=>n.StartsWith("Fixture",StringComparison.Ordinal)||n.Contains("ForTests")||n=="get_RetainedForTest"),"startup protocol product: injection fields/partial hooks/fixture paths absent");
    Check(assembly.GetType("AntigravityGeminiDns.OfflineTests",false)==null,"startup protocol product: safe fixtures absent");
    var live=assembly.GetType("AntigravityGeminiDns.LiveElevatedStartupBackend",true);
    Check(B003IL(live.GetMethod("ChangeAsync",flags|BindingFlags.Instance)).Any(i=>i.Operand is MethodBase m&&m.DeclaringType==protocol&&m.Name=="Change"),"startup protocol product: actual backend uses startup protocol");
    var child=assembly.GetType("AntigravityGeminiDns.ElevatedStartup",true).GetMethod("RunCli",flags);
    Check(B003IL(child).Any(i=>i.Operand is MethodBase m&&m.DeclaringType==protocol&&m.Name=="Child"),"startup protocol product: actual child enters receipt/deadline protocol");
   }finally{context.Unload();}
  }
 }
}
