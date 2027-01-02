using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace AntigravityGeminiDns {
 // Optional startup with administrator rights: ONE Windows (UAC) confirmation creates a logon task for the current user that runs a protected copy of this exe
 // with the highest available privileges, so connecting and disconnecting need no further prompts. UAC itself is never touched. Switching it off deletes the task.
 // The task never points at the user-writable exe: a same-user program could replace that file and be run elevated at the next logon. The copy lives in
 // %ProgramFiles%, which only administrators can write; the elevated step refuses a folder that ordinary users can write to.
 public enum ElevatedStartupState { Off, On, Stale, Unknown }
 public sealed record ElevatedStartupInfo(ElevatedStartupState State,string Exe,string Detail);
 public interface IElevatedStartupBackend {
  Task<ElevatedStartupInfo> QueryAsync(CancellationToken token);
  Task<int> EnableAsync(CancellationToken token);
  Task<int> DisableAsync(CancellationToken token);
 }
 public static class ElevatedStartup {
  public const string TaskName="AI DNS Elevated Logon";
  // Companion task: the protected copy runs "--guard-check" at logon and every 5 minutes, so Claude stays blocked on an
  // unsafe path while AI DNS is closed. Created and removed together with the logon task; its failure never fails them.
  public const string GuardTaskName="AI DNS Claude Guard";
  public const int Ok=0,Failed=1,NotAdmin=2,AccountMismatch=3,BadSource=4,CopyFailed=5,UnsafeFolder=6,TaskFailed=7,VerifyFailed=8,Cancelled=1223;
  public static string InstallDir=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"AI DNS");
  public static string InstalledExe=>Path.Combine(InstallDir,"AiDns.exe");
  public static string Sha256(string path){using var s=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);return Convert.ToHexString(SHA256.HashData(s));}
  // Accept both local/AD domain SIDs (S-1-5-21-...) and Microsoft Entra ID / Azure AD SIDs (S-1-12-1-...).
  internal static bool ValidSid(string sid){try{var s=new SecurityIdentifier(sid);return s.Value==sid&&(sid.StartsWith("S-1-5-21-",StringComparison.Ordinal)||sid.StartsWith("S-1-12-1-",StringComparison.Ordinal));}catch{return false;}}
  static string ResolveUserSid(string value){
   if(string.IsNullOrWhiteSpace(value))return null;
   string trimmed=value.Trim();
   if(ValidSid(trimmed))return trimmed;
   try{
    var translated=new NTAccount(trimmed).Translate(typeof(SecurityIdentifier)) as SecurityIdentifier;
    return translated!=null&&ValidSid(translated.Value)?translated.Value:null;
   }catch{return null;}
  }
  static bool SameAccount(string value,string sid){
   string resolved=ResolveUserSid(value);
   return resolved!=null&&ValidSid(sid)&&string.Equals(resolved,sid,StringComparison.OrdinalIgnoreCase);
  }
  // The exe path goes into an XML element and a command line: absolute, an .exe, no quotes or control characters.
  internal static bool ValidExePath(string exe)=>!string.IsNullOrWhiteSpace(exe)&&Path.IsPathFullyQualified(exe)&&string.Equals(Path.GetExtension(exe),".exe",StringComparison.OrdinalIgnoreCase)&&!exe.Any(c=>c=='"'||c=='<'||c=='>'||char.IsControl(c));
  internal static string BuildTaskXml(string sid,string exe) {
   if(!ValidSid(sid))throw new ArgumentException("SID");if(!ValidExePath(exe))throw new ArgumentException("EXE");
   XNamespace ns="http://schemas.microsoft.com/windows/2004/02/mit/task";
   var doc=new XDocument(new XDeclaration("1.0","UTF-16",null),new XElement(ns+"Task",new XAttribute("version","1.4"),
    new XElement(ns+"RegistrationInfo",new XElement(ns+"Description","Claude DNS: starts the protected copy with administrator rights at logon (created once with one Windows confirmation; remove it in the program's settings).")),
    new XElement(ns+"Triggers",new XElement(ns+"LogonTrigger",new XElement(ns+"Enabled","true"),new XElement(ns+"UserId",sid),new XElement(ns+"Delay","PT5S"))),
    new XElement(ns+"Principals",new XElement(ns+"Principal",new XAttribute("id","Author"),new XElement(ns+"UserId",sid),new XElement(ns+"LogonType","InteractiveToken"),new XElement(ns+"RunLevel","HighestAvailable"))),
    new XElement(ns+"Settings",new XElement(ns+"MultipleInstancesPolicy","IgnoreNew"),new XElement(ns+"DisallowStartIfOnBatteries","false"),new XElement(ns+"StopIfGoingOnBatteries","false"),
     new XElement(ns+"AllowHardTerminate","true"),new XElement(ns+"StartWhenAvailable","false"),new XElement(ns+"ExecutionTimeLimit","PT0S"),new XElement(ns+"Enabled","true")),
    new XElement(ns+"Actions",new XAttribute("Context","Author"),new XElement(ns+"Exec",new XElement(ns+"Command",exe),new XElement(ns+"Arguments","--minimized")))));
   using var sw=new Utf16StringWriter();doc.Save(sw);return sw.ToString();
  }
  internal static string BuildGuardTaskXml(string sid,string exe,DateTime startLocal) {
   if(!ValidSid(sid))throw new ArgumentException("SID");if(!ValidExePath(exe))throw new ArgumentException("EXE");
   XNamespace ns="http://schemas.microsoft.com/windows/2004/02/mit/task";
   var doc=new XDocument(new XDeclaration("1.0","UTF-16",null),new XElement(ns+"Task",new XAttribute("version","1.4"),
    new XElement(ns+"RegistrationInfo",new XElement(ns+"Description","AI DNS: keeps Claude Desktop/CLI blocked in Windows Firewall on an unsafe connection while AI DNS is closed (never closes Claude). Remove it by turning off 'Start with admin rights'.")),
    new XElement(ns+"Triggers",
     new XElement(ns+"LogonTrigger",new XElement(ns+"Enabled","true"),new XElement(ns+"UserId",sid),new XElement(ns+"Delay","PT1M")),
     new XElement(ns+"TimeTrigger",new XElement(ns+"Repetition",new XElement(ns+"Interval","PT5M"),new XElement(ns+"StopAtDurationEnd","false")),new XElement(ns+"StartBoundary",startLocal.ToString("yyyy-MM-dd'T'HH:mm:ss",System.Globalization.CultureInfo.InvariantCulture)),new XElement(ns+"Enabled","true"))),
    new XElement(ns+"Principals",new XElement(ns+"Principal",new XAttribute("id","Author"),new XElement(ns+"UserId",sid),new XElement(ns+"LogonType","InteractiveToken"),new XElement(ns+"RunLevel","HighestAvailable"))),
    new XElement(ns+"Settings",new XElement(ns+"MultipleInstancesPolicy","IgnoreNew"),new XElement(ns+"DisallowStartIfOnBatteries","false"),new XElement(ns+"StopIfGoingOnBatteries","false"),
     new XElement(ns+"AllowHardTerminate","true"),new XElement(ns+"StartWhenAvailable","true"),new XElement(ns+"ExecutionTimeLimit","PT10M"),new XElement(ns+"Hidden","true"),new XElement(ns+"Enabled","true")),
    new XElement(ns+"Actions",new XAttribute("Context","Author"),new XElement(ns+"Exec",new XElement(ns+"Command",exe),new XElement(ns+"Arguments","--guard-check")))));
   using var sw=new Utf16StringWriter();doc.Save(sw);return sw.ToString();
  }
  static string GuardTaskCommand(bool create,string sid,string xmlFile) {
   if(!ValidSid(sid))throw new ArgumentException("SID");
   string command=create?"$xml=[IO.File]::ReadAllText("+PsLiteral(xmlFile)+");$null=$f.RegisterTask("+PsLiteral(GuardTaskName)+",$xml,6,"+PsLiteral(sid)+",$null,3,$null);":
    "try{$f.DeleteTask("+PsLiteral(GuardTaskName)+",0)}catch{if($_.Exception.HResult -ne -2147024894){throw}};";
   return "try{$s=New-Object -ComObject 'Schedule.Service';$s.Connect();$f=$s.GetFolder('\\');"+command+"exit 0}catch{[Console]::Error.Write($_.Exception.Message);exit 1}";
  }
  // Best effort: the logon task is the contract; a missing guard task only loses the closed-app guard.
  static void EnsureGuardTask(string sid,string dir,string exe){
   string xmlFile=Path.Combine(dir,"guard-task.xml");
   try{File.WriteAllText(xmlFile,BuildGuardTaskXml(sid,exe,DateTime.Now.AddMinutes(1)),Encoding.Unicode);Run(GuardTaskCommand(true,sid,xmlFile),30000);}
   catch{}finally{try{File.Delete(xmlFile);}catch{}}
  }
  // Running as the elevated protected copy with the logon task on: make sure the guard task exists (one quick query when it does).
  public static void EnsureGuardTaskIfOn(){
   try{
    if(!Program.IsAdmin()||!string.Equals(Path.GetFullPath(Environment.ProcessPath??""),Path.GetFullPath(InstalledExe),StringComparison.OrdinalIgnoreCase))return;
    string sid=WindowsIdentity.GetCurrent().User.Value;
    if(Query(InstalledExe).State!=ElevatedStartupState.On)return;
    var probe=Run("try{$s=New-Object -ComObject 'Schedule.Service';$s.Connect();$null=$s.GetFolder('\\').GetTask("+PsLiteral(GuardTaskName)+");exit 0}catch{exit 2}",20000);
    if(probe.Code==2)EnsureGuardTask(sid,InstallDir,InstalledExe);
   }catch{}
  }
  // Starts the protected copy now through its logon task (no UAC: the task already holds the rights). The new elevated window
  // replaces this one (single instance), so "Start with admin rights" takes effect at once instead of at the next sign-in.
  public static bool RunNow(){
   try{return Run("try{$s=New-Object -ComObject 'Schedule.Service';$s.Connect();$null=$s.GetFolder('\\').GetTask("+PsLiteral(TaskName)+").Run($null);exit 0}catch{exit 1}",20000).Code==0;}catch{return false;}
  }
  static void RemoveGuardTask(string sid){try{Run(GuardTaskCommand(false,sid,null),20000);}catch{}}
  sealed class Utf16StringWriter:StringWriter{public override Encoding Encoding=>Encoding.Unicode;}
  // What a registered task really does, read back from its XML: the program, the privilege level and the account.
  internal static (string Exe,bool Highest,string Sid,bool Enabled)? ParseTaskXml(string xml) {
   try {
    var root=XDocument.Parse(xml).Root;XNamespace ns="http://schemas.microsoft.com/windows/2004/02/mit/task";
    if(root?.Name!=ns+"Task")return null;
    XElement One(XElement parent,string name)=>parent?.Elements(ns+name).SingleOrDefault();
    bool Fields(XElement element,params string[] names)=>element!=null&&element.Elements().All(e=>names.Contains(e.Name.LocalName)&&e.Name.Namespace==ns)&&element.Elements().GroupBy(e=>e.Name).All(g=>g.Count()==1);
    var actions=One(root,"Actions");var principals=One(root,"Principals");var triggers=One(root,"Triggers");var settings=One(root,"Settings");
    if(actions?.Elements().Count()!=1||principals?.Elements().Count()!=1||triggers?.Elements().Count()!=1||settings==null)return null;
    var exec=One(actions,"Exec");var principal=One(principals,"Principal");var trigger=One(triggers,"LogonTrigger");
    if(!Fields(exec,"Command","Arguments","WorkingDirectory")||!Fields(principal,"UserId","LogonType","RunLevel")||!Fields(trigger,"Enabled","UserId","Delay"))return null;
    string sid=ResolveUserSid(One(principal,"UserId")?.Value);
    if(!ValidSid(sid)||One(principal,"LogonType")?.Value!="InteractiveToken"||!SameAccount(One(trigger,"UserId")?.Value,sid)||One(trigger,"Delay")?.Value!="PT5S"||
     string.Equals(One(trigger,"Enabled")?.Value,"false",StringComparison.OrdinalIgnoreCase)||actions.Attribute("Context")?.Value!=principal.Attribute("id")?.Value||principal.Attribute("id")==null)return null;
    string command=One(exec,"Command")?.Value?.Trim().Trim('"');string args=One(exec,"Arguments")?.Value?.Trim()??"";
    if(!ValidExePath(command)||!string.IsNullOrWhiteSpace(One(exec,"WorkingDirectory")?.Value))return null;
    bool highest=string.Equals(principal?.Element(ns+"RunLevel")?.Value,"HighestAvailable",StringComparison.OrdinalIgnoreCase);
    bool enabled=!string.Equals(One(settings,"Enabled")?.Value,"false",StringComparison.OrdinalIgnoreCase);
    if(args!="--minimized")return null;   // not the task this program creates
    return (command,highest,sid,enabled);
   }catch{return null;}
  }
  internal readonly record struct TaskLookup(bool Success,string Xml);
  // schtasks uses the same nonzero exit for missing tasks and query failures. The COM
  // lookup distinguishes only FILE_NOT_FOUND; access/service/timeout errors stay unknown.
  static TaskLookup ReadTask() {
   // Asked in this process first: milliseconds. Starting PowerShell for it ran out of time on a busy PC, and the switch showed "off".
   try{return ReadTaskHere();}catch{}
   string script="$ErrorActionPreference='Stop';[Console]::OutputEncoding=New-Object Text.UTF8Encoding $false;try{$s=New-Object -ComObject 'Schedule.Service';$s.Connect();$f=$s.GetFolder('\\');try{$t=$f.GetTask('"+TaskName+"');[Console]::Out.Write($t.Xml);exit 0}catch{$e=$_.Exception;while($e.InnerException){$e=$e.InnerException};if($e.HResult -eq -2147024894){exit 2};throw}}catch{exit 1}";
   var r=Run(script,20000);
   return r.Code==0&&!string.IsNullOrWhiteSpace(r.Out)?new(true,r.Out):r.Code==2?new(true,null):new(false,null);
  }
  internal static TaskLookup ReadTaskHere() {
   dynamic service=null,folder=null,task=null;
   try {
    service=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true));service.Connect();folder=service.GetFolder("\\");
    try{task=folder.GetTask(TaskName);}catch(Exception ex) when(ex.HResult==unchecked((int)0x80070002)){return new(true,null);}
    string xml=(string)task.Xml;
    if(string.IsNullOrWhiteSpace(xml))throw new InvalidDataException("TASK_XML_EMPTY");
    return new(true,xml);
   }finally{foreach(object o in new object[]{task,folder,service})if(o!=null)try{System.Runtime.InteropServices.Marshal.FinalReleaseComObject(o);}catch{}}
  }
  static bool OwnedTask(string xml,string sid) {
   var task=ParseTaskXml(xml);return task!=null&&task.Value.Highest&&task.Value.Sid==sid&&string.Equals(task.Value.Exe,InstalledExe,StringComparison.OrdinalIgnoreCase);
  }
  // Both the protected-copy write and task mutation sit behind this gate. Tests inject
  // only the lookup and mutation callback, without touching Windows tasks or files.
  internal static int WithOwnedTask(string sid,Func<TaskLookup> query,Func<bool,int> mutate) {
   if(!ValidSid(sid))return AccountMismatch;
   TaskLookup read;try{read=query();}catch{return TaskFailed;}
   if(!read.Success)return TaskFailed;
   if(read.Xml!=null&&!OwnedTask(read.Xml,sid))return VerifyFailed;
   return mutate(read.Xml!=null);
  }
  // Pure decision: given the registered task (or none) and the hash of the protected copy and of the running exe, what is the state.
  internal static ElevatedStartupInfo Decide(string sid,(string Exe,bool Highest,string Sid,bool Enabled)? task,string installedHash,string ownHash,bool queryFailed) {
   if(queryFailed)return new(ElevatedStartupState.Unknown,null,"QUERY_FAILED");
   if(task==null)return new(ElevatedStartupState.Off,null,"NO_TASK");
   var t=task.Value;
   if(!t.Highest||!t.Enabled||t.Sid!=sid||!string.Equals(t.Exe,InstalledExe,StringComparison.OrdinalIgnoreCase))return new(ElevatedStartupState.Off,t.Exe,"FOREIGN_OR_INACTIVE_TASK");
   if(installedHash==null)return new(ElevatedStartupState.Stale,t.Exe,"COPY_MISSING");
   if(ownHash!=null&&!string.Equals(installedHash,ownHash,StringComparison.OrdinalIgnoreCase))return new(ElevatedStartupState.Stale,t.Exe,"COPY_DIFFERS");
   return new(ElevatedStartupState.On,t.Exe,"OK");
  }
  static (int Code,string Out) Run(string script,int timeoutMs) {
   var result=StartupProcess.Run(script,timeoutMs).GetAwaiter().GetResult();return(result.Code,result.Out);
  }
  static string PsLiteral(string value)=>"'"+value.Replace("'","''")+"'";
  internal static string TaskCommand(bool create,string sid,string xmlFile,bool replace) {
   if(!ValidSid(sid))throw new ArgumentException("SID");
   string command=create?
    "$xml=[IO.File]::ReadAllText("+PsLiteral(xmlFile??throw new ArgumentNullException(nameof(xmlFile)))+");$null=$f.RegisterTask("+PsLiteral(TaskName)+",$xml,"+(replace?6:2)+","+PsLiteral(sid)+",$null,3,$null);":
    "$f.DeleteTask("+PsLiteral(TaskName)+",0);";
   return "try{$s=New-Object -ComObject 'Schedule.Service';$s.Connect();$f=$s.GetFolder('\\');"+command+"exit 0}catch{[Console]::Error.Write($_.Exception.Message);exit 1}";
  }
  static int RunMutation(StartupProtocol.Session session,string script,int timeoutMs) {
   int remaining=session.Remaining(timeoutMs);session.ServicePending=true;
   return Run(script,remaining).Code;
  }
  public static ElevatedStartupInfo Query(string ownExe) {
   string sid;try{sid=WindowsIdentity.GetCurrent().User.Value;}catch{return new(ElevatedStartupState.Unknown,null,"IDENTITY");}
   try {
    var r=ReadTask();
    if(!r.Success)return Decide(sid,null,null,null,true);
    if(r.Xml==null)return Decide(sid,null,null,null,false);
    // Our program is named in it but it cannot be read right now (an account name Windows did not resolve): not proof that it is off.
    var task=ParseTaskXml(r.Xml);if(task==null)return new(r.Xml.Contains(InstalledExe,StringComparison.OrdinalIgnoreCase)?ElevatedStartupState.Unknown:ElevatedStartupState.Off,null,"UNRECOGNISED_TASK");
    string installed=File.Exists(InstalledExe)?Sha256(InstalledExe):null;string own=string.IsNullOrEmpty(ownExe)||!File.Exists(ownExe)?null:Sha256(ownExe);
    return Decide(sid,task,installed,own,false);
   }catch{return Decide(sid,null,null,null,true);}
  }
  // the elevated step (runs in a copy started with "runas": the single UAC confirmation)
  internal static bool UsersCanWrite(DirectorySecurity sec) {
   try {
    if(sec==null)return true;
    var owner=sec.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
    if(owner==null||(owner.Value!="S-1-5-18"&&owner.Value!="S-1-5-32-544"&&owner.Value!="S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"))return true;
    var rules=sec.GetAccessRules(true,true,typeof(SecurityIdentifier));
    var trusted=new[]{"S-1-5-18","S-1-5-32-544","S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"};
    const FileSystemRights write=FileSystemRights.WriteData|FileSystemRights.AppendData|FileSystemRights.CreateFiles|FileSystemRights.CreateDirectories|FileSystemRights.Delete|FileSystemRights.ChangePermissions|FileSystemRights.TakeOwnership|FileSystemRights.DeleteSubdirectoriesAndFiles|FileSystemRights.WriteExtendedAttributes|FileSystemRights.WriteAttributes;
    const uint genericWrite=0x50000000u; // GENERIC_WRITE | GENERIC_ALL
    foreach(FileSystemAccessRule r in rules) {
     if(r.AccessControlType!=AccessControlType.Allow)continue;
     // Windows Program Files inherits CREATOR OWNER (S-1-3-0) with InheritOnly + GENERIC_ALL.
     // An InheritOnly CREATOR OWNER ACE grants no rights on the folder itself and cannot grant write to ordinary users who lack create rights.
     if(string.Equals(r.IdentityReference.Value,"S-1-3-0",StringComparison.OrdinalIgnoreCase)&&(r.PropagationFlags&PropagationFlags.InheritOnly)!=0)continue;
     bool hasWrite=(r.FileSystemRights&write)!=0||(((uint)r.FileSystemRights)&genericWrite)!=0;
     if(hasWrite&&!trusted.Contains(r.IdentityReference.Value,StringComparer.OrdinalIgnoreCase))return true;
    }
    return false;
   }catch{return true;}
  }
  internal static bool UsersCanWrite(string dir) {
   try {
    return UsersCanWrite(new DirectoryInfo(dir).GetAccessControl());
   }catch{return true;}
  }
  static bool EnsureProtectedInstallDir(string dir) {
   try {
    if(!Directory.Exists(dir))ScriptStore.CreateProtected(dir);
    var di=new DirectoryInfo(dir);di.Refresh();
    if(!di.Exists||(di.Attributes&FileAttributes.ReparsePoint)!=0||UsersCanWrite(di.GetAccessControl()))return false;
    di.SetAccessControl(ScriptStore.BuildProtectedAcl(true));
    di.Refresh();
    return (di.Attributes&FileAttributes.ReparsePoint)==0&&!UsersCanWrite(di.GetAccessControl());
   }catch{return false;}
  }
  internal static int WithExclusiveFile(string path,Func<int> mutation) {
   FileStream held;
   try {
    if(File.Exists(path)&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)return UnsafeFolder;
    held=new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
   }catch(IOException){return TaskFailed;}catch(UnauthorizedAccessException){return UnsafeFolder;}
   using(held)return mutation();
  }
  static int WithMutationLock(Func<int> mutation) {
   if(!EnsureProtectedInstallDir(InstallDir))return UnsafeFolder;
   // The protected lock file stays in place. Deleting a held lock would let a
   // second process open another file and overlap the task/copy transaction.
   return WithExclusiveFile(Path.Combine(InstallDir,"startup.lock"),mutation);
  }
  internal static bool CopyMatches(string path,string expectedHash) {
   try{return !string.IsNullOrEmpty(expectedHash)&&File.Exists(path)&&Sha256(path)==expectedHash;}catch{return false;}
  }
  public static int RunCli(string[] args) {
   try {
    if(args.Length==3&&args[0]=="--elevated-startup-xml"){Console.Out.Write(BuildTaskXml(args[1],args[2]));return Ok;}   // prints the task text only: no system change, used to check it against Windows
    if(args.Length==0||(args[0]!="--elevated-startup-enable"&&args[0]!="--elevated-startup-disable"))return Failed;
    if(args.Length==2){Console.Error.WriteLine("STARTUP_PROTOCOL_REQUIRED");return StartupProtocol.Required;}
    if(args.Length!=6||args[2]!="--startup-operation-id"||args[4]!="--startup-not-after-ms"||
     !long.TryParse(args[5],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out long notAfter))return Failed;
    bool enable=args[0]=="--elevated-startup-enable";if(!enable&&args[0]!="--elevated-startup-disable")return Failed;
    if(!Program.IsAdmin())return NotAdmin;
    string sid=args[1];string me=WindowsIdentity.GetCurrent().User.Value;
    if(!ValidSid(sid)||sid!=me)return AccountMismatch;   // the confirmation must come from the same account that asked
    var store=StartupProtocol.OpenStore();var request=store.LoadPending();
    if(request.Id!=args[3]||request.Sid!=sid||request.NotAfterMs!=notAfter||request.Action!=(enable?"startup-enable":"startup-disable"))return StartupProtocol.Required;
    return StartupProtocol.Child(store,request,session=>{
     session.Check();return WithOwnedTask(sid,ReadTask,_=>{session.Check();return WithMutationLock(()=>enable?Enable(sid,session):Disable(sid,session));});
    });
   }catch(Exception ex){Console.Error.WriteLine("ELEVATED_STARTUP_FAILED: "+ex.GetType().Name);return Failed;}
  }
  static int Enable(string sid,StartupProtocol.Session session)=>WithOwnedTask(sid,ReadTask,_=>EnableOwned(sid,session));
  static int EnableOwned(string sid,StartupProtocol.Session session) {
   session.Check();
   string src=Environment.ProcessPath;
   if(!ValidExePath(src)||!File.Exists(src)||!AppIdentity.ProductNames.Contains(AutostartHelper.ProductOf(src)??"",StringComparer.Ordinal))return BadSource;
   // AG-P0-05: Prevent UAC image-swap LPE — verify the bytes read from ProcessPath match the kernel-mapped running image.
   byte[] srcBytes;
   try {
    using(var fs=new FileStream(src,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))using(var ms=new MemoryStream()){fs.CopyTo(ms);srcBytes=ms.ToArray();}
    ScriptStore.CheckRunningImage(srcBytes,ScriptStore.RunningImagePath());
   }catch{return BadSource;}
   string dir=InstallDir;string dest=InstalledExe;
   if(!EnsureProtectedInstallDir(dir))return UnsafeFolder;
   bool selfIsCopy=string.Equals(Path.GetFullPath(src),Path.GetFullPath(dest),StringComparison.OrdinalIgnoreCase);
   string expectedHash=ScriptStore.Sha256(srcBytes);
   if(!selfIsCopy) {
    string hash=expectedHash;string temp=dest+".new";
    try {
     session.Check();
     File.Delete(temp);
     using(var to=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,FileOptions.WriteThrough)){to.Write(srcBytes,0,srcBytes.Length);to.Flush(true);}
     if(Sha256(temp)!=hash)throw new IOException("HASH");
     session.Check();
     File.Move(temp,dest,true);   // fails while the protected copy itself is running: reported, nothing else has changed yet
    }catch(Exception ex){try{File.Delete(temp);}catch{}if(ex is StartupProtocol.Refused)throw;return CopyFailed;}
   }
   string xmlFile=Path.Combine(dir,"logon-task.xml");
   try {
    session.Check();
    File.WriteAllText(xmlFile,BuildTaskXml(sid,dest),Encoding.Unicode);   // written inside the protected folder before the owned command reads it
    int create=WithOwnedTask(sid,ReadTask,exists=>RunMutation(session,TaskCommand(true,sid,xmlFile,exists),30000)==0?Ok:TaskFailed);
    if(create!=Ok)return create;
   }finally{try{File.Delete(xmlFile);}catch{}}
   var back=ReadTask();
   // An unexpected readback is unconfirmed. Do not delete a task that may have
   // changed independently after creation, especially when the read itself failed.
   int verified=back.Success&&back.Xml!=null&&OwnedTask(back.Xml,sid)&&ParseTaskXml(back.Xml).Value.Enabled&&CopyMatches(dest,expectedHash)?Ok:VerifyFailed;
   if(verified==Ok){session.ServicePending=false;EnsureGuardTask(sid,dir,dest);}return verified;
  }
  static int Disable(string sid,StartupProtocol.Session session)=>WithOwnedTask(sid,ReadTask,exists=>DisableOwned(sid,exists,session));
  static int DisableOwned(string sid,bool exists,StartupProtocol.Session session) {
   RemoveGuardTask(sid);
   if(!exists)return Ok;   // no task proves no ownership of a leftover protected copy
   int deleted=WithOwnedTask(sid,ReadTask,present=>!present?Ok:RunMutation(session,TaskCommand(false,sid,null,false),20000)==0?Ok:TaskFailed);
   if(deleted!=Ok)return deleted;
   var after=ReadTask();if(!after.Success||after.Xml!=null)return VerifyFailed;
   session.ServicePending=false;
   try{session.Check();if(File.Exists(InstalledExe))File.Delete(InstalledExe);}catch{/* in use/expired: best-effort copy cleanup */}
   return Ok;
  }
 }
 // The window's side: asks Windows for the confirmation (runas), waits for the elevated step and reads the task back.
 public sealed class LiveElevatedStartupBackend:IElevatedStartupBackend,IStartupChangeBackend {
  public Task<ElevatedStartupInfo> QueryAsync(CancellationToken token)=>Task.Run(()=>StartupProtocol.OpenStore().Reconcile()?
   ElevatedStartup.Query(Environment.ProcessPath):new ElevatedStartupInfo(ElevatedStartupState.Unknown,null,"STARTUP_OPERATION_UNCONFIRMED"),token);
  public Task<int> ChangeAsync(bool enable,bool fromAutostartOff,CancellationToken token)=>StartupProtocol.Change(enable,fromAutostartOff,token);
  public Task<int> EnableAsync(CancellationToken token)=>ChangeAsync(true,false,token);
  public Task<int> DisableAsync(CancellationToken token)=>ChangeAsync(false,false,token);
 }
}
