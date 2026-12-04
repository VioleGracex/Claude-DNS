using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  internal static int RunLegacyExpiredAdmissionContracts() {
   if(!Program.IsAdmin())throw new InvalidOperationException("Disposable admin fixture required");
   string root=Path.Combine(Path.GetTempPath(),"agdns-af01-expired-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
   string previousRoot=PendingElevation.Root;var previousReceipt=PendingElevation.ReceiptPath;var previousPath=ReceiptHold.PathFor;var previousLocation=Program.MutationReceiptLocation;
   var stdout=Console.Out;var encoding=Console.OutputEncoding;bool core=Program.Core,gemini=Program.Gemini,google=Program.Google;int passed=0;
   try {
    PendingElevation.Root=root;PendingElevation.ReceiptPath=id=>Path.Combine(root,"receipts","operation-"+id+".json");ReceiptHold.PathFor=PendingElevation.ReceiptPath;Program.MutationReceiptLocation=PendingElevation.ReceiptPath;
    foreach(int age in new[]{1,600})foreach(bool repair in new[]{false,true}) {
     string id=Guid.NewGuid().ToString("N");var expiry=DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.AddSeconds(-age).ToUnixTimeMilliseconds());PendingElevation.Mark(id,"enable",expiry);
     using var output=new StringWriter();Console.SetOut(output);
     var args=new[]{"--enable","--trust-proxy","--operation-id",id,"--not-after-ms",expiry.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture)};
     if(repair)args=args.Concat(new[]{"--repair"}).ToArray();
     int result=Program.Main(args);using var receipt=JsonDocument.Parse(File.ReadAllText(PendingElevation.ReceiptPath(id)));
     if(result==0||!output.ToString().Contains("ELEVATION_EXPIRED",StringComparison.Ordinal)||!PendingElevation.Terminal(receipt.RootElement,id,"enable")||PendingElevation.Inspect()!=PendingElevation.State.None||ReceiptHold.Admitted)
      throw new Exception("AF01_EXPIRED_FAIL age="+age+" repair="+repair);
     passed++;stdout.WriteLine("AF01_EXPIRED_PASS actual elevated Main terminal expiry age="+age+" repair="+repair);
    }
    foreach(bool repair in new[]{false,true}) {
     string other=Guid.NewGuid().ToString("N"),own=Guid.NewGuid().ToString("N");var expiry=DateTimeOffset.UtcNow.AddMinutes(2);PendingElevation.Mark(other,"enable",expiry);PendingElevation.Mark(own,"enable",expiry);
     string otherPath=Path.Combine(root,"pending-"+other+".json"),before=File.ReadAllText(otherPath);
     using var output=new StringWriter();Console.SetOut(output);
     var args=new[]{"--enable","--trust-proxy","--operation-id",own,"--not-after-ms",expiry.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture)};
     if(repair)args=args.Concat(new[]{"--repair"}).ToArray();
     int result=Program.Main(args);using var receipt=JsonDocument.Parse(File.ReadAllText(PendingElevation.ReceiptPath(own)));
     if(result==0||!output.ToString().Contains("OPERATION_IN_PROGRESS",StringComparison.Ordinal)||!PendingElevation.Terminal(receipt.RootElement,own,"enable")||File.ReadAllText(otherPath)!=before||File.Exists(Path.Combine(root,"pending-"+own+".json"))||ReceiptHold.Admitted)
      throw new Exception("AF01_REFUSAL_FAIL repair="+repair);
     PendingElevation.Clear(other);passed++;stdout.WriteLine("AF01_EXPIRED_PASS actual elevated Main refusal finalizes own and preserves other repair="+repair);
    }
    foreach(string action in new[]{"enable","restore"}) {
     string id=Guid.NewGuid().ToString("N");
     PendingElevation.Mark(id,action,DateTimeOffset.UtcNow.AddMinutes(1));
     string path=Path.Combine(root,"pending-"+id+".json");
     File.WriteAllText(path,"{broken");
     using var output=new StringWriter();Console.SetOut(output);
     int result=Program.Main(new[]{"--"+action,"--operation-id",id});
     if(result!=Program.MutationAdmissionRejectedExit||!output.ToString().Contains("DURABLE_ADMISSION_FAILED",StringComparison.Ordinal)||ReceiptHold.Admitted||File.Exists(PendingElevation.ReceiptPath(id)))
      throw new Exception("AF01_PRE_ENGINE_REFUSAL_FAIL "+action);
     PendingElevation.Clear(id);passed++;stdout.WriteLine("AF01_PRE_ENGINE_REFUSAL_PASS "+action);
    }
    stdout.WriteLine("AF01_EXPIRED_PASS total="+passed);return 0;
   }finally{Console.SetOut(stdout);Console.OutputEncoding=encoding;Program.Core=core;Program.Gemini=gemini;Program.Google=google;PendingElevation.Root=previousRoot;PendingElevation.ReceiptPath=previousReceipt;ReceiptHold.PathFor=previousPath;Program.MutationReceiptLocation=previousLocation;}
  }
  internal static int RunLegacyAdmissionContracts() {
   // Run only in the protected disposable Basic User session. Main negatives must
   // return before WMI/UAC; the spawn hook additionally prevents any elevation.
   if(Program.IsAdmin())throw new InvalidOperationException("Disposable Basic User required");
   string root=Path.Combine(Path.GetTempPath(),"agdns-af01-"+Guid.NewGuid().ToString("N"));
   string previousRoot=PendingElevation.Root;var previousReceipt=PendingElevation.ReceiptPath;var previousSpawn=Program.BeforeElevationSpawn;
   var stdout=Console.Out;var encoding=Console.OutputEncoding;bool core=Program.Core,gemini=Program.Gemini,google=Program.Google;
   int passed=0;void Assert(bool value,string name){if(!value)throw new Exception("AF01_FAIL "+name);passed++;stdout.WriteLine("AF01_PASS "+name);}
   Directory.CreateDirectory(root);
   try {
    PendingElevation.Root=root;PendingElevation.ReceiptPath=id=>Path.Combine(root,"receipt-"+id+".json");
    int spawns=0;Program.BeforeElevationSpawn=()=>{spawns++;throw new InvalidOperationException("AF01 unexpected privileged spawn");};
    foreach(string scenario in new[]{"missing-busy","missing-expired","corrupt-marker","corrupt-receipt","started","locked"}) {
     string id=Guid.NewGuid().ToString("N");var until=DateTimeOffset.UtcNow.AddMinutes(scenario=="missing-expired"?-10:2);
     PendingElevation.Mark(id,"enable",until);string marker=Path.Combine(root,"pending-"+id+".json"),receipt=PendingElevation.ReceiptPath(id);
     if(scenario=="corrupt-marker")File.WriteAllText(marker,"{broken");
     if(scenario=="corrupt-receipt")File.WriteAllText(receipt,"{broken");
     if(scenario=="started"||scenario=="locked")File.WriteAllText(receipt,"{\"Status\":\"Started\"}");
     using var held=scenario=="locked"?new FileStream(receipt,FileMode.Open,FileAccess.ReadWrite,FileShare.Read):null;
     string before=File.ReadAllText(marker);int count=Directory.GetFiles(root).Length;
     foreach(bool repair in new[]{false,true}) {
      using var output=new StringWriter();Console.SetOut(output);
      var args=repair?new[]{"--enable","--repair","--trust-proxy"}:new[]{"--enable","--trust-proxy"};
      var clock=System.Diagnostics.Stopwatch.StartNew();int result=Program.Main(args);clock.Stop();
      stdout.WriteLine("AF01_TIMING main-return-ms="+clock.Elapsed.TotalMilliseconds.ToString("F3",System.Globalization.CultureInfo.InvariantCulture)+" scenario="+scenario+" repair="+repair);
      string expected=scenario=="missing-busy"||scenario=="locked"?"OPERATION_IN_PROGRESS":"PREVIOUS_CHILD_OR_RECOVERY_UNCONFIRMED";
      Assert(result!=0&&output.ToString().Contains(expected,StringComparison.Ordinal)&&spawns==0&&Directory.GetFiles(root).Length==count&&File.ReadAllText(marker)==before,scenario+" actual Main repair="+repair);
      var direct=Program.Elevate("enable",repair:repair).GetAwaiter().GetResult();
      Assert(direct.Code!=0&&direct.Output.Contains(expected,StringComparison.Ordinal)&&spawns==0,scenario+" direct Elevate repair="+repair);
     }
     Assert(Program.EnableAdmission("restore")==null&&Program.EnableAdmission("status")==null&&Program.EnableAdmission("diagnose")==null,scenario+" restore/read-only admission retained");
     held?.Dispose();PendingElevation.Clear(id);if(File.Exists(receipt))File.Delete(receipt);
    }
    string own=Guid.NewGuid().ToString("N");var expiry=DateTimeOffset.UtcNow.AddMinutes(2);PendingElevation.Mark(own,"enable",expiry);
    Assert(Program.EnableAdmission("enable",own,expiry.ToUnixTimeMilliseconds())==null,"exact inherited parent admission accepted");
    using(var output=new StringWriter()) {
     Console.SetOut(output);
     int result=Program.Main(new[]{"--enable","--trust-proxy","--operation-id",own,"--not-after-ms",expiry.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture)});
     Assert(result!=0&&output.ToString().Contains("OPERATION_IN_PROGRESS",StringComparison.Ordinal)&&spawns==0,"unelevated Main cannot omit supplied own ID");
    }
    Assert(Program.EnableAdmission("enable",own,expiry.ToUnixTimeMilliseconds()+1)!=null,"different deadline refused");
    Assert(PendingElevation.InspectPrior(own,"restore",expiry.ToUnixTimeMilliseconds())!=PendingElevation.State.None,"different action refused");
    Assert(Program.EnableAdmission("enable",Guid.NewGuid().ToString("N"),expiry.ToUnixTimeMilliseconds())!=null,"different identity refused");
    File.WriteAllText(PendingElevation.ReceiptPath(own),"{\"Status\":\"Started\"}");
    Assert(Program.EnableAdmission("enable",own,expiry.ToUnixTimeMilliseconds())!=null,"inherited Started receipt never omitted");
    File.Delete(PendingElevation.ReceiptPath(own));
    string other=Guid.NewGuid().ToString("N");PendingElevation.Mark(other,"enable",expiry);
    Assert(Program.EnableAdmission("enable",own,expiry.ToUnixTimeMilliseconds())!=null,"own admission cannot hide other pending operation");
    PendingElevation.Clear(other);PendingElevation.Clear(own);
    Assert(Program.EnableAdmission("enable")==null,"clean enable admission retained");
    stdout.WriteLine("AF01_PASS total="+passed+" privilegedSpawns="+spawns);return 0;
   }finally{Console.SetOut(stdout);Console.OutputEncoding=encoding;Program.Core=core;Program.Gemini=gemini;Program.Google=google;PendingElevation.Root=previousRoot;PendingElevation.ReceiptPath=previousReceipt;Program.BeforeElevationSpawn=previousSpawn;}
  }
  static void RunDurableReceiptContracts() {
   var missingPowerShell=Path.Combine(Path.GetTempPath(),"agdns-missing-"+Guid.NewGuid().ToString("N"),"powershell.exe");
   var launch=Program.StartEngineProcess(new System.Diagnostics.ProcessStartInfo(missingPowerShell){UseShellExecute=false,CreateNoWindow=true});
   using(var failure=JsonDocument.Parse(launch.Failure)) {
    Check(launch.Process==null&&failure.RootElement.GetProperty("Code").GetString()=="ENGINE_START_FAILED"&&
     LiveAssistedBackend.NoChangeRefusal(1,launch.Failure),"missing PowerShell returns a serializable no-change refusal");
   }
   foreach(string output in new[]{"","null","[]","WARNING: provider output\r\n{\"State\":\"DNS active\"}"}) {
    var normalized=Program.MutationEngineResult("enable",0,output,"synthetic stderr");
    using var failure=JsonDocument.Parse(normalized.Output);
    Check(normalized.Code==1&&failure.RootElement.GetProperty("Code").GetString()=="ENGINE_ERROR"&&
     failure.RootElement.GetProperty("Reason").GetString()=="INVALID_ENGINE_RESPONSE",
     "completed writer with invalid stdout yields a serializable failure receipt");
   }
   foreach(var sample in new[]{
    (Action:"enable",Code:1,Json:"{\"State\":\"Failed (restorable)\",\"Code\":\"NRPT_CONFLICT\"}"),
    (Action:"restore",Code:0,Json:"{\"Result\":\"No-op\"}")}) {
    Check(Program.MutationEngineResult(sample.Action,sample.Code,sample.Json,null)==(sample.Code,sample.Json),
     "writer preserves canonical "+sample.Action+" response and exit");
   }
   using(var connect=JsonDocument.Parse(Recovery.ConnectUnconfirmedJson("CHILD_COMPLETION_UNCONFIRMED",null))) {
    Check(connect.RootElement.GetProperty("Code").GetString()=="RECOVERY_REQUIRED"&&
     connect.RootElement.GetProperty("Reason").GetString()=="CHILD_COMPLETION_UNCONFIRMED",
     "unconfirmed connect preserves its reason and does not report a restore attempt");
   }
   string id=new string('d',32);bool valid=true;
   bool Terminal(string json){using var doc=JsonDocument.Parse(json);return PendingElevation.Terminal(doc.RootElement,id,"restore");}
   valid&=Terminal(JsonSerializer.Serialize(new{OperationId=id,Action="restore",Quiescent=true,ExitCode=0}));
   valid&=Terminal(JsonSerializer.Serialize(new{OperationId=id,Action="restore",Quiescent=true,ExitCode=1460}));
   foreach(string json in new[]{
    JsonSerializer.Serialize(new{OperationId=new string('e',32),Action="restore",Quiescent=true,ExitCode=0}),
    JsonSerializer.Serialize(new{OperationId=id,Action="enable",Quiescent=true,ExitCode=0}),
    JsonSerializer.Serialize(new{OperationId=id,Action="restore",Quiescent=false,ExitCode=0}),
    JsonSerializer.Serialize(new{OperationId=id,Action="restore",Quiescent="true",ExitCode=0}),
    JsonSerializer.Serialize(new{OperationId=id,Action="restore",Quiescent=true,ExitCode="0"}),
    JsonSerializer.Serialize(new{OperationId=id,Action="restore",Quiescent=true,ExitCode=0.5}),
    JsonSerializer.Serialize(new{OperationId=id,Action="restore",Quiescent=true,ExitCode=long.MaxValue}),
    JsonSerializer.Serialize(new{OperationId=id,Action="restore",ExitCode=0}),
    JsonSerializer.Serialize(new{OperationId=id,Action="restore",Quiescent=true}),
    JsonSerializer.Serialize(new{OperationId=23,Action="restore",Quiescent=true,ExitCode=0}),"null","[]"})valid&=!Terminal(json);
   Check(valid,"B1-02 compiled terminal receipt exact identity/action/quiescence/integer behavior");
   var flags=System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static;
   var elevate=typeof(Program).GetMethod("Elevate",flags);
   var machine=elevate.GetCustomAttributes(typeof(System.Runtime.CompilerServices.AsyncStateMachineAttribute),false).Cast<System.Runtime.CompilerServices.AsyncStateMachineAttribute>().Single().StateMachineType;
   var elevateIl=B003IL(machine.GetMethod("MoveNext",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Public));
   bool identity=elevateIl.Any(x=>x.Operand is System.Reflection.MethodBase m&&m.DeclaringType==typeof(PendingElevation)&&m.Name=="Terminal");
   Check(identity,"B1-02 compiled Elevate consumes terminal identity predicate");
   var saveIl=B003IL(typeof(Program).GetMethod("SaveMutation",flags));
   int finish=Array.FindIndex(saveIl,x=>x.Operand is System.Reflection.MethodBase m&&m.DeclaringType==typeof(ReceiptHold)&&m.Name=="TryFinish");
   int clear=Array.FindIndex(saveIl,x=>x.Operand is System.Reflection.MethodBase m&&m.DeclaringType==typeof(PendingElevation)&&m.Name=="Clear");
   bool retained=finish>=0&&clear>finish&&!saveIl.Any(x=>x.Operand is System.Reflection.MethodBase m&&((m.DeclaringType==typeof(File)&&m.Name=="Delete")||(m.DeclaringType==typeof(Directory)&&m.Name=="GetFiles")));
   Check(retained,"B1-02 compiled final receipt precedes marker retirement and retains unacknowledged proof");
   Check(valid&&identity&&retained,"B1-02 terminal identity and retained proof contracts");
  }
  sealed class DurableFaultStream:MemoryStream {
   internal string Fault;
   public override void Write(ReadOnlySpan<byte> buffer) {
    if(Fault=="write")throw new IOException("Injected full disk (not a physical disk exhaustion test)");
    base.Write(Fault=="truncate"?buffer.Slice(0,buffer.Length/2):buffer);
   }
   public override int Read(Span<byte> buffer){if(Fault=="read")throw new IOException("Injected readback failure");return base.Read(buffer);}
   public override int Read(byte[] buffer,int offset,int count){if(Fault=="read")throw new IOException("Injected readback failure");return base.Read(buffer,offset,count);}
  }
  static void RunDurableOperationFaultContracts() {
   const string text="{\"OperationId\":\"0123456789abcdef0123456789abcdef\",\"Status\":\"Started\",\"Text\":\"Проверка\"}";
   using(var stream=new DurableFaultStream()) {
    bool flushed=false;DurableOperationIO.WriteChecked(stream,text,()=>flushed=true);
    Check(flushed&&Encoding.UTF8.GetString(stream.ToArray())==text,"durable shared writer: exact UTF8 bytes, flush and readback pass");
   }
   foreach(string fault in new[]{"write","flush","truncate","read"}) {
    using var stream=new DurableFaultStream{Fault=fault};bool rejected=false;
    try{DurableOperationIO.WriteChecked(stream,text,()=>{if(fault=="flush")throw new IOException("Injected flush failure");});}catch(IOException){rejected=true;}
    Check(rejected,"durable shared writer rejects injected "+fault+" failure (synthetic stream; not physical full disk)");
   }
   using(var unstarted=new System.Diagnostics.Process())
    Check(!Recovery.TerminateChild(unstarted).GetAwaiter().GetResult(),"durable child drain: unstarted handle cannot prove terminal exit");
   using(var child=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Program.PowerShell,"-NoProfile -NonInteractive -Command Start-Sleep -Seconds 30"){UseShellExecute=false,CreateNoWindow=true})) {
    Check(child!=null,"durable child drain: owned sleep fixture starts");
    if(child!=null) {
     bool terminal=Recovery.TerminateChild(child).GetAwaiter().GetResult();
     Check(terminal&&child.HasExited,"durable actual child drain: killed owned PowerShell has confirmed terminal exit");
    }
   }
  }
  // v1.2.0 S02-T04: an elevation whose end the window did not see survives a restart (per-user marker + held Started receipt).
  static void RunPersistedElevationContracts() {
   RunDurableOperationFaultContracts();
   string root=Path.Combine(Path.GetTempPath(),"agdns-pending-"+Guid.NewGuid().ToString("N"));
   string markers=Path.Combine(root,"user"),receipts=Path.Combine(root,"machine");Directory.CreateDirectory(markers);Directory.CreateDirectory(receipts);
   string savedRoot=PendingElevation.Root;var savedReceipt=PendingElevation.ReceiptPath;
   PendingElevation.Root=markers;PendingElevation.ReceiptPath=id=>Path.Combine(receipts,"operation-"+id+".json");
   try {
    var now=DateTimeOffset.UtcNow;string Id()=>Guid.NewGuid().ToString("N");
    string Receipt(string id)=>PendingElevation.ReceiptPath(id);bool Marked(string id)=>File.Exists(Path.Combine(markers,"pending-"+id+".json"));
    void Clean(){foreach(var f in Directory.GetFiles(markers))File.Delete(f);foreach(var f in Directory.GetFiles(receipts))File.Delete(f);}
    bool LiveQuiet(){using var live=new LiveAssistedBackend();return live.RecoveryQuiescent(CancellationToken.None).GetAwaiter().GetResult();}
    void StartupRecovery(string scenario,bool expected=true) {
     // This fixture runs on the async contracts' pool worker, without a WinForms message pump.
     // Creating a Control can install a WindowsFormsSynchronizationContext there; do not let it
     // capture the following coordinator fixtures' asynchronous continuations.
     var context=SynchronizationContext.Current;
     try{using var form=new MainForm(true);form.JournalReader=()=>null;form.AdoptPendingForTest();Check(form.RecoveryNeeded==expected,"pending elevation actual startup hint: "+scenario);}
     finally{SynchronizationContext.SetSynchronizationContext(context);}
     Check(ReferenceEquals(SynchronizationContext.Current,context),"pending elevation startup fixture restores caller synchronization context: "+scenario);
    }
    // A missing receipt cannot prove that a delayed child never started or that its PowerShell child has exited.
    string a=Id();PendingElevation.Mark(a,"enable",now.AddSeconds(165));
    Check(PendingElevation.Inspect(now)==PendingElevation.State.Busy&&Marked(a),"pending elevation: no receipt within the wait (UAC may still be answered) is Busy");
    Check(PendingElevation.Inspect(now.AddSeconds(165)+PendingElevation.StartGrace+TimeSpan.FromSeconds(1))==PendingElevation.State.Unresolved&&Marked(a),"pending elevation: elapsed time without a receipt retains uncertainty");
    Check(!LiveQuiet(),"pending elevation live recovery: missing receipt never proves quiescence");
    StartupRecovery("marker still inside UAC window",false);PendingElevation.ClearResolved();Check(Marked(a),"pending elevation: reconciliation cannot erase a missing receipt");
    Clean();
    // Only this exact operation/action and an explicitly quiescent integer terminal exit resolve the marker.
    string b=Id();PendingElevation.Mark(b,"enable",now.AddSeconds(165));File.WriteAllText(Receipt(b),JsonSerializer.Serialize(new{OperationId=b,Action="enable",Quiescent=true,ExitCode=0}));
    Check(PendingElevation.Inspect(now)==PendingElevation.State.None&&!Marked(b),"pending elevation: a final receipt resolves it");
    foreach(string bad in new[]{
     JsonSerializer.Serialize(new{OperationId=Id(),Action="enable",Quiescent=true,ExitCode=0}),
     JsonSerializer.Serialize(new{OperationId=b,Action="restore",Quiescent=true,ExitCode=0}),
     JsonSerializer.Serialize(new{OperationId=b,Action="enable",Quiescent=false,ExitCode=0}),
     JsonSerializer.Serialize(new{OperationId=b,Action="enable",Quiescent=true,ExitCode="0"}),
     JsonSerializer.Serialize(new{OperationId=b,Action="enable",ExitCode=0}),"{broken","","{\"OperationId\":\""+b+"\""}) {
     Clean();PendingElevation.Mark(b,"enable",now.AddMinutes(-10));File.WriteAllText(Receipt(b),bad);
     Check(PendingElevation.Inspect(now)==PendingElevation.State.Unresolved&&Marked(b),"pending elevation: mismatched/corrupt/nonterminal receipt retained: "+bad);
     Check(!LiveQuiet(),"pending elevation live recovery: invalid receipt cannot admit restore");
     PendingElevation.ClearResolved();Check(Marked(b),"pending elevation: clear requires terminal identity");
    }
    StartupRecovery("truncated receipt");
    // a Started receipt: held by a live child = Busy; released without a final result = Unresolved until a verified restore
    Clean();string c=Id();PendingElevation.Mark(c,"restore",now.AddSeconds(45));
    using(var held=new FileStream(Receipt(c),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.Read)){
     var started=Encoding.UTF8.GetBytes("{\"OperationId\":\""+c+"\",\"Status\":\"Started\"}");held.Write(started,0,started.Length);held.Flush(true);
     Check(PendingElevation.Inspect(now)==PendingElevation.State.Busy,"pending elevation: a Started receipt held open by the child is Busy");
     Check(!LiveQuiet(),"pending elevation live recovery: held Started blocks restore");
     PendingElevation.ClearResolved();Check(Marked(c),"pending elevation: a verified restore never drops the marker of a child that still runs");
    }
    Check(PendingElevation.Inspect(now.AddMinutes(10))==PendingElevation.State.Unresolved&&Marked(c),"pending elevation: a child that ended without its final receipt is Unresolved, even long after the wait");
    PendingElevation.ClearResolved();Check(Marked(c)&&PendingElevation.Inspect(now)==PendingElevation.State.Unresolved,"pending elevation: unlocked Started retains uncertainty without terminal child proof");
    Check(!LiveQuiet(),"pending elevation live recovery: unlocked Started is not proof of terminal PowerShell exit");
    StartupRecovery("unlocked Started");
    // an unreadable marker is never taken as resolved
    Clean();File.WriteAllText(Path.Combine(markers,"pending-"+Id()+".json"),"{broken");
    Check(PendingElevation.Inspect(now)==PendingElevation.State.Unresolved,"pending elevation: an unreadable marker fails closed as Unresolved");
    Check(!LiveQuiet(),"pending elevation live recovery: corrupt marker blocks reconciliation");
    StartupRecovery("corrupt marker");
    Clean();
    // Real exclusive handles exercise sharing failures rather than replacing Inspect with a mock.
    string locked=Id();PendingElevation.Mark(locked,"enable",now.AddMinutes(-10));File.WriteAllText(Receipt(locked),"{broken");
    using(var held=new FileStream(Receipt(locked),FileMode.Open,FileAccess.ReadWrite,FileShare.None))
     Check(PendingElevation.Inspect(now)==PendingElevation.State.Busy&&Marked(locked),"pending elevation: sharing denied receipt remains busy");
    Clean();
    string denied=Id();PendingElevation.Mark(denied,"restore",now.AddMinutes(-10));File.WriteAllText(Receipt(denied),"{broken");
    var deniedFile=new FileInfo(Receipt(denied));var originalAcl=deniedFile.GetAccessControl();var deniedAcl=deniedFile.GetAccessControl();
    deniedAcl.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User,FileSystemRights.ReadData,AccessControlType.Deny));
    try {
     deniedFile.SetAccessControl(deniedAcl);bool deniedRead=false;
     try{File.ReadAllText(Receipt(denied));}catch(UnauthorizedAccessException){deniedRead=true;}
     Check(deniedRead,"pending elevation: fixture enforces actual receipt access denied");
     Check(PendingElevation.Inspect(now)==PendingElevation.State.Unresolved&&Marked(denied)&&!LiveQuiet(),"pending elevation: actual access denied never resolves or admits restore");
     PendingElevation.ClearResolved();Check(Marked(denied),"pending elevation: access denied prevents marker cleanup");
    }finally{deniedFile.SetAccessControl(originalAcl);}
    Clean();
    // Checked durable admission fails before Process.Start: the requested marker root is an existing file.
    string blockedRoot=Path.Combine(root,"not-a-directory");File.WriteAllText(blockedRoot,"retain");PendingElevation.Root=blockedRoot;
    try {
     bool threw=false;try{PendingElevation.Mark(Id(),"enable",now.AddMinutes(1));}catch(IOException){threw=true;}
     Check(threw,"pending elevation: marker IO failure is observable to caller");
     bool launched=false;var unknown=Program.Elevate("enable",started:()=>launched=true).GetAwaiter().GetResult();
     Check(unknown.Code!=0&&unknown.Output.Contains("PREVIOUS_CHILD_OR_RECOVERY_UNCONFIRMED",StringComparison.Ordinal)&&!launched,"pending elevation actual Elevate: unreadable prior admission blocks enable before marker IO/spawn");
     var refused=Program.Elevate("restore",started:()=>launched=true).GetAwaiter().GetResult();
     Check(refused.Code!=0&&refused.Output.Contains("DURABLE_ADMISSION_FAILED",StringComparison.Ordinal)&&!launched,"pending elevation actual Elevate: failed marker admission refuses before privileged child");
     var expired=Program.Elevate("restore",started:()=>launched=true,requestedNotAfterMs:now.AddMinutes(-1).ToUnixTimeMilliseconds()).GetAwaiter().GetResult();
     Check(expired.Code!=0&&expired.Output.Contains("ELEVATION_EXPIRED",StringComparison.Ordinal)&&!launched,"pending elevation actual Elevate: supplied expired deadline is refused before marker IO/spawn");
     Check(File.ReadAllText(blockedRoot)=="retain","pending elevation: failed admission preserves existing root file");
    }finally{PendingElevation.Root=markers;}
    // Exercise the real non-admin CLI entry point; an expired request exits before WMI/admission/UAC.
    Check(!Program.IsAdmin(),"pending elevation actual Main expiry fixture requires disposable basic user");
    if(!Program.IsAdmin()) {
     bool core=Program.Core,gemini=Program.Gemini,google=Program.Google;var stdout=Console.Out;var encoding=Console.OutputEncoding;
     using var captured=new StringWriter();
     try {
      Console.SetOut(captured);
      int cli=Program.Main(new[]{"--restore","--not-after-ms",DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture)});
      Check(cli!=0&&captured.ToString().Contains("ELEVATION_EXPIRED",StringComparison.Ordinal)&&Directory.GetFiles(markers).Length==0,"pending elevation actual Main: expired restore refuses before WMI, marker or privileged spawn");
     }finally{Console.OutputEncoding=encoding;Console.SetOut(stdout);Program.Core=core;Program.Gemini=gemini;Program.Google=google;}
    }
    // CreateNew must preserve evidence instead of overwriting an existing admission.
    string duplicate=Id();PendingElevation.Mark(duplicate,"restore",now.AddMinutes(1));string preimage=File.ReadAllText(Path.Combine(markers,"pending-"+duplicate+".json"));bool duplicateFailed=false;
    try{PendingElevation.Mark(duplicate,"enable",now.AddMinutes(2));}catch(IOException){duplicateFailed=true;}
    Check(duplicateFailed&&File.ReadAllText(Path.Combine(markers,"pending-"+duplicate+".json"))==preimage,"pending elevation: duplicate admission refuses and preserves exact marker preimage");
    Clean();
    foreach(string action in new[]{"enable","restore","integration"}) {
     string supplied=Id(),path=Path.Combine(markers,"pending-"+supplied+".json");
     PendingElevation.EnsureMarked(supplied,action,now.AddMinutes(1));
     using(var marker=JsonDocument.Parse(File.ReadAllText(path)))
      Check(marker.RootElement.GetProperty("OperationId").GetString()==supplied&&marker.RootElement.GetProperty("Action").GetString()==action,"pending supplied operation ID: checked fresh admission "+action);
     string inherited=File.ReadAllText(path);PendingElevation.EnsureMarked(supplied,action,now.AddMinutes(2));
     Check(File.ReadAllText(path)==inherited,"pending supplied operation ID: inherited marker retained byte-for-byte "+action);
     Clean();
     foreach(string invalid in new[]{
      JsonSerializer.Serialize(new{OperationId=Id(),Action=action,NotAfterUtc=now.AddMinutes(1)}),
      JsonSerializer.Serialize(new{OperationId=supplied,Action="unexpected",NotAfterUtc=now.AddMinutes(1)}),"{broken"}) {
      File.WriteAllText(path,invalid);bool rejected=false;
      try{PendingElevation.EnsureMarked(supplied,action,now.AddMinutes(1));}catch(Exception ex) when(ex is IOException||ex is JsonException){rejected=true;}
      Check(rejected&&File.ReadAllText(path)==invalid,"pending supplied operation ID: mismatched/corrupt inherited admission refuses without replacement "+action);
      Clean();
     }
    }
    bool integrationStarted=false;var expiredIntegration=Program.Elevate("integration",started:()=>integrationStarted=true,requestedNotAfterMs:DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeMilliseconds()).GetAwaiter().GetResult();
    Check(expiredIntegration.Code!=0&&expiredIntegration.Output.Contains("ELEVATION_EXPIRED",StringComparison.Ordinal)&&!integrationStarted&&Directory.GetFiles(markers).Length==0,"pending integration actual Elevate: original expired deadline refuses before durable admission or privileged spawn");
    var beforeSpawn=Program.BeforeElevationSpawn;
    using(var cancelled=new CancellationTokenSource()) {
     bool reached=false,launched=false,threw=false;
     try {
      Program.BeforeElevationSpawn=()=>{reached=Directory.GetFiles(markers).Length==1;cancelled.Cancel();};
      try{Program.Elevate("restore",cancellationToken:cancelled.Token,started:()=>launched=true).GetAwaiter().GetResult();}catch(OperationCanceledException){threw=true;}
      Check(reached&&threw&&!launched&&Directory.GetFiles(markers).Length==0,"pending actual Elevate: cancellation after durable admission but before spawn clears only its own marker");
     }finally{Program.BeforeElevationSpawn=beforeSpawn;}
    }
   } finally {PendingElevation.Root=savedRoot;PendingElevation.ReceiptPath=savedReceipt;try{Directory.Delete(root,true);}catch{}}
   // the coordinator: Unresolved from disk latches recovery without an in-memory preimage; Busy refuses without latching
   {
    var f=new CloseoutRecoveryFixture{Persisted=PendingElevation.State.Unresolved};var c=new AssistedCoordinator(f,()=>f.Inner.Now);var request=AssistedRequestFixture();
    var connect=c.Run(request,AcceptAssisted).GetAwaiter().GetResult();
    Check(connect.Outcome==AssistedOutcome.RecoveryRequired&&c.RecoveryPending&&f.Inner.Applies==0,"persisted latch: an unresolved elevation from an earlier window allows no connect after a restart");
    f.Quiet=true;f.Inner.Child=new(0,"RESTORED_RECEIPT",true,true);
    var restore=c.Run(request with{Mode=AssistedMode.Disable},null).GetAwaiter().GetResult();
    Check(restore.Outcome==AssistedOutcome.DisabledVerified&&restore.Code=="RECOVERY_ALREADY_RESTORED_VERIFIED"&&!c.RecoveryPending&&f.Inner.Disables==0&&f.ClearedPersisted==1,"persisted latch: no bridge on the system: Restore verifies that and clears the latch, also on disk, without an elevation");
   }
   {
    var f=new CloseoutRecoveryFixture{Persisted=PendingElevation.State.Unresolved};var c=new AssistedCoordinator(f,()=>f.Inner.Now);var request=AssistedRequestFixture();
    f.Inner.State=f.Inner.State with{Phase="Active",Active=true};
    c.Run(request,AcceptAssisted).GetAwaiter().GetResult();
    f.Quiet=true;f.Inner.Child=new(0,"RESTORED_RECEIPT",true,true);
    var restore=c.Run(request with{Mode=AssistedMode.Disable},null).GetAwaiter().GetResult();
    Check(restore.Outcome==AssistedOutcome.DisabledVerified&&!c.RecoveryPending&&f.Inner.Disables==1&&f.ClearedPersisted==1,"persisted latch: a bridge left by the earlier window is restored through the guarded path, although this window has no preimage of its own");
   }
   {
    var f=new CloseoutRecoveryFixture{Persisted=PendingElevation.State.Busy};var c=new AssistedCoordinator(f,()=>f.Inner.Now);var request=AssistedRequestFixture();
    var connect=c.Run(request,AcceptAssisted).GetAwaiter().GetResult();
    Check(connect.Outcome==AssistedOutcome.Refused&&connect.Code=="OPERATION_IN_PROGRESS"&&!c.RecoveryPending&&f.Inner.Applies==0,"persisted latch: an elevation still running elsewhere refuses without latching");
    f.Persisted=PendingElevation.State.None;f.Inner.Child=new(0,"APPLIED",true,true);c.Run(request,AcceptAssisted).GetAwaiter().GetResult();
    Check(f.Inner.Applies==1,"persisted latch: once it ended the next connect proceeds");
   }
   {
    var f=new CloseoutRecoveryFixture{Persisted=PendingElevation.State.Unresolved};var c=new AssistedCoordinator(f,()=>f.Inner.Now);
    Check(c.RecoveryPending,"persisted latch: constructor adopts unresolved state before any operation");
    f.Persisted=PendingElevation.State.None;c.AdoptPersistedUncertainty();
    Check(!c.RecoveryPending,"persisted latch: resolved elsewhere (another window restored) releases only a latch that came from disk");
   }
  }
 }
}
