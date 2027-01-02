using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 internal interface IStartupChangeBackend {
  Task<int> ChangeAsync(bool enable,bool fromAutostartOff,CancellationToken token);
 }
 // Startup has its own admission and receipt namespace. DNS operation receipts cannot retire it.
 internal static partial class StartupProtocol {
  internal const int Required=9,Pending=10,Unconfirmed=11,Expired=1460;
  internal sealed record Request(string Id,string Action,string Sid,long NotAfterMs,string PlainExe,string Settlement) {
   internal bool Valid=>Guid.TryParseExact(Id,"N",out _)&&Id==Id.ToLowerInvariant()&&
    (Action=="startup-enable"||Action=="startup-disable")&&ElevatedStartup.ValidSid(Sid)&&
    NotAfterMs>0&&NotAfterMs<=253402300799999&&ElevatedStartup.ValidExePath(PlainExe)&&
    (Settlement=="off"||Action=="startup-disable"&&(Settlement=="plain"||Settlement=="keep"));
  }
  internal sealed record Receipt(Request Request,string Status,int? ExitCode,bool Quiescent);
  internal sealed record LaunchResult(int Code,bool NoChild);
  internal sealed class Refused:Exception {internal readonly int Code;internal Refused(int code):base("STARTUP_PROTOCOL_REFUSED_"+code){Code=code;}}
  static partial void OverrideStoreForTests(ref Store store);
  static partial void OverrideLaunchForTests(Store store,Request request,ProcessStartInfo info,ref bool handled,ref Task<LaunchResult> work);
  static partial void OverrideProtectionForTests(string path,bool file,ref bool handled);
  static partial void OverrideTrustForTests(string path,ref bool handled);
  static partial void OverrideSettlementForTests(Request request,ref bool handled,ref bool success);
  static partial void BeforeDurableWriteForTests(string path,FileStream stream);
  static partial void BeforeExitWaitForTests(Process process);
  static readonly ConcurrentDictionary<string,Task> retained=new();
  internal static Store OpenStore() {
   Store store=null;OverrideStoreForTests(ref store);
   return store??new Store(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),AppIdentity.StorageName,"startup"),
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),AppIdentity.StorageName,"startup"));
  }
  static void RejectReparse(string path) {
   for(string part=Path.GetFullPath(path);!string.IsNullOrEmpty(part);part=Path.GetDirectoryName(part)) {
    try{if((File.GetAttributes(part)&FileAttributes.ReparsePoint)!=0)throw new IOException("STARTUP_REPARSE_PATH");}
    catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
   }
  }
  static void Protect(string path,bool file) {
   bool handled=false;OverrideProtectionForTests(path,file,ref handled);if(handled)return;
   RejectReparse(path);
   if(!file){ScriptStore.EnsureProtectedDirectory(path);return;}
   var acl=new FileSecurity();acl.SetAccessRuleProtection(true,false);
   foreach(string sid in new[]{"S-1-5-18","S-1-5-32-544"})acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid),FileSystemRights.FullControl,AccessControlType.Allow));
   acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier("S-1-5-32-545"),FileSystemRights.ReadAndExecute,AccessControlType.Allow));
   acl.SetOwner(new SecurityIdentifier("S-1-5-32-544"));new FileInfo(path).SetAccessControl(acl);
  }
  static void TrustFile(string path,bool directory=false) {
   bool handled=false;OverrideTrustForTests(path,ref handled);if(handled)return;
   RejectReparse(path);FileSystemInfo file=directory?new DirectoryInfo(path):new FileInfo(path);if(!file.Exists)throw new IOException("STARTUP_RECEIPT_MISSING");
   FileSystemSecurity acl=directory?((DirectoryInfo)file).GetAccessControl():((FileInfo)file).GetAccessControl();string owner=((SecurityIdentifier)acl.GetOwner(typeof(SecurityIdentifier))).Value;
   if(owner!="S-1-5-18"&&owner!="S-1-5-32-544")throw new IOException("STARTUP_RECEIPT_OWNER");
   foreach(FileSystemAccessRule rule in acl.GetAccessRules(true,true,typeof(SecurityIdentifier))) {
    string sid=rule.IdentityReference.Value;
    const FileSystemRights writes=FileSystemRights.Write|FileSystemRights.Delete|FileSystemRights.DeleteSubdirectoriesAndFiles|FileSystemRights.ChangePermissions|FileSystemRights.TakeOwnership;
    if(rule.AccessControlType==AccessControlType.Allow&&((rule.FileSystemRights&writes)!=0||((uint)rule.FileSystemRights&0x50000000u)!=0)&&sid!="S-1-5-18"&&sid!="S-1-5-32-544")throw new IOException("STARTUP_RECEIPT_ACL");
   }
  }
  static string Read(string path) {
   RejectReparse(path);using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None);
   if(stream.Length>65536)throw new IOException("STARTUP_RECORD_LIMIT");
   using var reader=new StreamReader(stream,Encoding.UTF8);return reader.ReadToEnd();
  }
  static void WriteNew(string path,object value,bool protect=false) {
   RejectReparse(path);using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.Read,4096,FileOptions.WriteThrough);
   if(protect)Protect(path,true);
   BeforeDurableWriteForTests(path,stream);
   DurableOperationIO.WriteChecked(stream,JsonSerializer.Serialize(value),()=>stream.Flush(true));
  }
  // Called only while the corresponding admission gate is held. No age/count cleanup.
  static void Remove(string path){RejectReparse(path);File.Delete(path);}
  internal sealed class Store {
   internal readonly string UserRoot,ReceiptRoot;
   internal string PendingPath=>Path.Combine(UserRoot,"pending.json");
   internal string ActivePath=>Path.Combine(ReceiptRoot,"active.json");
   internal string ReceiptPath(Request request)=>Path.Combine(ReceiptRoot,"startup-"+request.Id+".json");
   internal string CancelPath(Request request)=>Path.Combine(UserRoot,"cancel-"+request.Id);
   internal Store(string userRoot,string receiptRoot){UserRoot=Path.GetFullPath(userRoot);ReceiptRoot=Path.GetFullPath(receiptRoot);}
   FileStream UserGate() {
    RejectReparse(UserRoot);Directory.CreateDirectory(UserRoot);string path=Path.Combine(UserRoot,"admission.lock");RejectReparse(path);
    return new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
   }
   internal Request LoadPending() {var request=JsonSerializer.Deserialize<Request>(Read(PendingPath));if(request==null||!request.Valid)throw new IOException("STARTUP_PENDING_INVALID");return request;}
   internal bool TryTerminal(Request request,out int code) {
    code=Unconfirmed;
    try{TrustFile(Path.GetDirectoryName(ReceiptRoot),true);TrustFile(ReceiptRoot,true);string path=ReceiptPath(request);TrustFile(path);var receipt=JsonSerializer.Deserialize<Receipt>(Read(path));
     if(receipt?.Request!=request||receipt.Status!="Terminal"||!receipt.Quiescent||receipt.ExitCode==null)return false;
     code=receipt.ExitCode.Value;return true;
    }catch{return false;}
   }
   bool ReconcileHeld() {
    if(!File.Exists(PendingPath))return true;
    var request=LoadPending();if(!TryTerminal(request,out int code))return false;
    if(code==ElevatedStartup.Ok&&!Settle(request))return false;
    Remove(PendingPath);return true;
   }
   internal bool Reconcile(){try{using var gate=UserGate();return ReconcileHeld();}catch{return false;}}
   internal bool Admit(Request request) {
    if(!request.Valid)throw new ArgumentException("STARTUP_REQUEST_INVALID");
    using var gate=UserGate();if(!ReconcileHeld())return false;
    WriteNew(PendingPath,request);return true;
   }
   internal void Check(Request request) {
    if(LoadPending()!=request)throw new Refused(Unconfirmed);
    if(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()>=request.NotAfterMs)throw new Refused(Expired);
    if(File.Exists(CancelPath(request)))throw new Refused(ElevatedStartup.Cancelled);
   }
   internal void Cancel(Request request) {
    // Immutable cancellation belongs only to this GUID. It never retires admission and must not
    // be lost just because another instance is inspecting the admission gate.
    if(!request.Valid)return;
    try{if(!File.Exists(CancelPath(request)))WriteNew(CancelPath(request),new{request.Id,Cancelled=true});}catch{}
   }
   internal void NoLaunch(Request request) {
    using var gate=UserGate();if(LoadPending()==request)Remove(PendingPath);
   }
   internal bool Complete(Request request,int childExit) {
    try{using var gate=UserGate();if(LoadPending()!=request||!TryTerminal(request,out int code)||code!=childExit)return false;return ReconcileHeld();}catch{return false;}
   }
   internal Session BeginChild(Request request) {
    if(LoadPending()!=request)throw new Refused(Unconfirmed);
    Protect(Path.GetDirectoryName(ReceiptRoot),false);Protect(ReceiptRoot,false);
    string gatePath=Path.Combine(ReceiptRoot,"admission.lock");RejectReparse(gatePath);
    using var gate=new FileStream(gatePath,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    if(File.Exists(ActivePath)) {
     TrustFile(ActivePath);var old=JsonSerializer.Deserialize<Request>(Read(ActivePath));
     if(old==null||!old.Valid||!TryTerminal(old,out _))throw new Refused(Unconfirmed);
     Remove(ActivePath);
    }
    WriteNew(ActivePath,request,true);
    return new Session(this,request);
   }
  }
  internal sealed class Session:IDisposable {
   internal readonly Store Store;internal readonly Request Request;readonly FileStream held;
   // A terminated Scheduler client does not prove service-side RPC completion. Only verified success clears this latch.
   internal bool ServicePending;
   internal Session(Store store,Request request) {
    Store=store;Request=request;string path=store.ReceiptPath(request);RejectReparse(path);
    held=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.Read,4096,FileOptions.WriteThrough);
    try{Protect(path,true);BeforeDurableWriteForTests(path,held);DurableOperationIO.WriteChecked(held,JsonSerializer.Serialize(new Receipt(request,"Started",null,false)),()=>held.Flush(true));}
    catch{held.Dispose();throw;}
   }
   internal void Check()=>Store.Check(Request);
   internal int Remaining(int maximum) {Check();return (int)Math.Max(1,Math.Min(maximum,Request.NotAfterMs-DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));}
   internal bool Finish(int code) {
    if(ServicePending)return false;
    held.SetLength(0);held.Position=0;BeforeDurableWriteForTests(Store.ReceiptPath(Request),held);DurableOperationIO.WriteChecked(held,JsonSerializer.Serialize(new Receipt(Request,"Terminal",code,true)),()=>held.Flush(true));return true;
   }
   public void Dispose()=>held.Dispose();
  }
  internal static int Child(Store store,Request request,Func<Session,int> mutation) {
   try {
    using var session=store.BeginChild(request);int code;
    try{session.Check();code=mutation(session);}catch(Refused ex){code=ex.Code;}catch{code=ElevatedStartup.Failed;}
    if(!session.Finish(code))return Unconfirmed;return code;
   }catch(Refused ex){return ex.Code;}catch{return Unconfirmed;}
  }
  static bool Settle(Request request) {
   bool handled=false,success=false;OverrideSettlementForTests(request,ref handled,ref success);if(handled)return success;
   return request.Settlement=="keep"|| (request.Settlement=="off"?AutostartHelper.SetEnabled(false):AutostartHelper.EnableForCurrent(request.PlainExe,out _));
  }
  internal static string Arguments(Request request)=>(request.Action=="startup-enable"?"--elevated-startup-enable":"--elevated-startup-disable")+" "+request.Sid+
   " --startup-operation-id "+request.Id+" --startup-not-after-ms "+request.NotAfterMs.ToString(CultureInfo.InvariantCulture);
  static Task<LaunchResult> Start(Store store,Request request,ProcessStartInfo info) {
   bool handled=false;Task<LaunchResult> work=null;OverrideLaunchForTests(store,request,info,ref handled,ref work);if(handled)return work??throw new IOException("STARTUP_TEST_LAUNCH_NULL");
   return Task.Run(async()=> {
    bool attempted=false;
    try {
     store.Check(request);attempted=true;using var process=Process.Start(info);
     if(process==null){store.NoLaunch(request);return new LaunchResult(ElevatedStartup.Failed,true);}
     PerfLog.ChildStarted(process);return new LaunchResult(await WaitForTerminal(process).ConfigureAwait(false),false);
    }catch(Win32Exception ex)when(ex.NativeErrorCode==1223){store.NoLaunch(request);return new LaunchResult(ElevatedStartup.Cancelled,true);}
    catch(Refused ex)when(!attempted){store.NoLaunch(request);return new LaunchResult(ex.Code,true);}
    catch{return new LaunchResult(Unconfirmed,false);}
   });
  }
  internal static async Task<int> WaitForTerminal(Process process) {
   while(true) {
    try{BeforeExitWaitForTests(process);await process.WaitForExitAsync().ConfigureAwait(false);if(process.HasExited)return process.ExitCode;}catch{}
    // Observation failure is uncertainty, not exit. Keep this exact handle; the parent cannot kill a runas writer.
    await Task.Delay(100).ConfigureAwait(false);
   }
  }
  static async Task Observe(string id,Task task) {try{await task.ConfigureAwait(false);}catch{}finally{retained.TryRemove(id,out _);}}
  internal static async Task<int> Parent(Store store,Request request,CancellationToken token) {
   token.ThrowIfCancellationRequested();
   if(!request.Valid)throw new ArgumentException("STARTUP_REQUEST_INVALID");
   if(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()>=request.NotAfterMs)return Expired;
   try{if(!store.Admit(request))return Pending;}catch{return Unconfirmed;}
   try{token.ThrowIfCancellationRequested();store.Check(request);}catch(OperationCanceledException){store.NoLaunch(request);throw;}catch(Refused ex){store.NoLaunch(request);return ex.Code;}
   using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
   stop.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(1,request.NotAfterMs-DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())));
   var info=new ProcessStartInfo(Environment.ProcessPath){UseShellExecute=true,Verb=Program.ElevationVerb,WindowStyle=ProcessWindowStyle.Hidden,Arguments=Arguments(request)};
   Task<LaunchResult> work;
   try{work=Start(store,request,info);}catch{return Unconfirmed;}
   retained[request.Id]=work;_=Observe(request.Id,work);
   try {
    var result=await work.WaitAsync(stop.Token).ConfigureAwait(false);
    if(result.NoChild)return result.Code;
    return store.Complete(request,result.Code)?result.Code:Unconfirmed;
   }catch(OperationCanceledException){store.Cancel(request);return Unconfirmed;}
   catch{store.Cancel(request);return Unconfirmed;}
  }
  internal static Task<int> Change(bool enable,bool fromAutostartOff,CancellationToken token) {
   token.ThrowIfCancellationRequested();string exe=Environment.ProcessPath;
   string settle=enable||fromAutostartOff?"off":Path.GetFullPath(exe).StartsWith(Path.GetFullPath(ElevatedStartup.InstallDir)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)?"keep":"plain";
   var request=new Request(Guid.NewGuid().ToString("N"),enable?"startup-enable":"startup-disable",WindowsIdentity.GetCurrent().User.Value,
    DateTimeOffset.UtcNow.AddSeconds(90).ToUnixTimeMilliseconds(),exe,settle);
   return Parent(OpenStore(),request,token);
  }
 }
}
