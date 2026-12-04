using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Runtime.InteropServices;
using System.Text;

namespace AntigravityGeminiDns {
 // The PowerShell engine ships inside the exe as resources. Before every launch it is materialised into a directory that
 // ordinary users cannot write to (elevated runs) and its SHA-256 is re-verified immediately before PowerShell starts.
 public static partial class ScriptStore {
  public static readonly string[] ScriptNames={"Engine.ps1","EmergencyRestore.ps1","Integration.ps1","profiles.json"};
  public const string ExeName="ClaudeDns.exe";
  const string SystemSid="S-1-5-18",AdminsSid="S-1-5-32-544",UsersSid="S-1-5-32-545";

  public sealed class Prepared {
   public string Directory;public string ExePath;public string Fingerprint;public bool Elevated;public string ExeSha256;
   public Dictionary<string,string> Hashes=new Dictionary<string,string>();
   public string Script(string name)=>Path.Combine(Directory,name);
  }

  // The exe that runs is the file the kernel mapped, whatever its name is now; Environment.ProcessPath is the name it was started under. A program of the user can rename the
  // running exe and put another file under the old name before the elevated copy is made: then the bytes read by name are not the program that was approved in the UAC prompt.
  [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern bool QueryFullProcessImageNameW(IntPtr process,int flags,StringBuilder name,ref int size);
  public static string RunningImagePath(){
   try{var sb=new StringBuilder(2048);int n=sb.Capacity;return QueryFullProcessImageNameW(System.Diagnostics.Process.GetCurrentProcess().Handle,0,sb,ref n)?sb.ToString(0,n):null;}
   catch{return null;}
  }
  static partial void OverrideImagePathForTests(ref bool handled,ref string path);
  static string ImagePath(){bool handled=false;string path=null;OverrideImagePathForTests(ref handled,ref path);return handled?path:RunningImagePath();}
  // Throws SCRIPT_TAMPERED when the file the kernel mapped does not hold the bytes that were read by name. A file that is
  // gone (portable run, the user deleted it after start) is nothing to compare. A file that still exists but cannot be
  // read is not "nothing to compare": a user who denies read on the renamed image and puts another file under the started
  // name would otherwise get that other file staged and named by autostart and the scheduled task. Only absence passes.
  public static void CheckRunningImage(byte[] readByName,string imagePath)=>CheckRunningImageHash(Sha256(readByName),imagePath);
  internal static void CheckRunningImage(byte[] readByName,string imagePath,string precomputedSha)=>CheckRunningImageHash(precomputedSha??Sha256(readByName),imagePath);
  internal static void CheckRunningImageHash(string readByNameHash,string imagePath) {
   if(string.IsNullOrEmpty(imagePath))return;
   string imageHash;
   try{imageHash=Sha256File(imagePath);}
   catch(Exception ex) when(ex is FileNotFoundException||ex is DirectoryNotFoundException){return;}
   catch(Exception ex){throw new IOException("SCRIPT_TAMPERED: the program file cannot be read to compare it with the one that was started; nothing was staged. Start the program again.",ex);}
   if(!string.Equals(imageHash,readByNameHash,StringComparison.OrdinalIgnoreCase))
    throw new IOException("SCRIPT_TAMPERED: the program file was replaced after it was started; nothing was staged. Start the program again.");
  }

  public static byte[] Embedded(string name) {
   using(var s=typeof(ScriptStore).Assembly.GetManifestResourceStream(name))
   using(var ms=new MemoryStream()) {
    if(s==null)throw new FileNotFoundException("Embedded resource missing: "+name);
    s.CopyTo(ms);return ms.ToArray();
   }
  }
  public static string Sha256(byte[] data)=>Convert.ToHexString(SHA256.HashData(data));
  public static string Sha256File(string path){using(var fs=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))return Convert.ToHexString(SHA256.HashData(fs));}
  // The staged exe is 52 MB and was hashed twice per engine start (staging + verify): ~100 MB of SHA-256 and a second full
  // read for every status read or enable, each of which starts the engine several times. A file that keeps its size and write
  // time cannot change without an administrator rewriting it through raw disk access, which is outside this threat model (that
  // administrator can replace the exe outright). Scripts are never cached: only the staged copy of this exe.
  static readonly System.Collections.Concurrent.ConcurrentDictionary<string,(long Length,long Ticks,string Sha)> StableHashes
   =new System.Collections.Concurrent.ConcurrentDictionary<string,(long,long,string)>(StringComparer.OrdinalIgnoreCase);
  internal static string Sha256FileStable(string path) {
   var info=new FileInfo(path);
   if(!info.Exists)return Sha256File(path);
   if(StableHashes.TryGetValue(info.FullName,out var known)&&known.Length==info.Length&&known.Ticks==info.LastWriteTimeUtc.Ticks)return known.Sha;
   string sha=Sha256File(path);
   StableHashes[info.FullName]=(info.Length,info.LastWriteTimeUtc.Ticks,sha);
   return sha;
  }
  public static Dictionary<string,string> EmbeddedHashes()=>ScriptNames.ToDictionary(n=>n,n=>Sha256(Embedded(n)));
  public static string Fingerprint(Dictionary<string,string> hashes)=>Sha256(Encoding.UTF8.GetBytes(string.Join("\n",ScriptNames.Select(n=>n+":"+hashes[n]))));

  public const string TestRootVariable="AGDNS_TEST_STAGING_ROOT";
  static bool ProcessElevated()=>new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
  // Explicit roots permit simulated elevated staging only in a non-elevated test process.
  internal static string ResolveRoot(bool elevated,bool processElevated,string rootOverride,string testRoot) {
   if(processElevated&&rootOverride!=null)throw new InvalidOperationException("ELEVATED_TEST_ROOT_FORBIDDEN");
   string selected=rootOverride??(!elevated&&!processElevated?testRoot:null);
   if(!string.IsNullOrEmpty(selected)){
    if(!Path.IsPathFullyQualified(selected))throw new ArgumentException("TEST_ROOT_MUST_BE_ABSOLUTE");
    return Path.GetFullPath(selected);
   }
   return elevated||processElevated
    ?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),AppIdentity.StorageName,"bin")
    :Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),AppIdentity.StorageName,"bin");
  }
  internal static void RemoveElevatedTestEnvironment(bool processElevated) {
   // Engine/Integration create their writer child only after Prepare; it must not inherit this test root.
   if(processElevated)Environment.SetEnvironmentVariable(TestRootVariable,null,EnvironmentVariableTarget.Process);
  }

  static void RejectTestReparsePath(string path) {
   for(string part=Path.GetFullPath(path);!string.IsNullOrEmpty(part);part=Path.GetDirectoryName(part)){
    try{if((File.GetAttributes(part)&FileAttributes.ReparsePoint)!=0)throw new IOException("TEST_STAGE_REPARSE_POINT: "+part);}
    catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
   }
  }

  // SYSTEM + Administrators: full control. Users: read/execute only. No inheritance from the parent.
  public static DirectorySecurity BuildProtectedAcl(bool withOwner=true) {
   var acl=new DirectorySecurity();acl.SetAccessRuleProtection(true,false);
   foreach(string sid in new[]{SystemSid,AdminsSid})acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid),FileSystemRights.FullControl,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
   acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(UsersSid),FileSystemRights.ReadAndExecute,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
   if(withOwner)acl.SetOwner(new SecurityIdentifier(AdminsSid));
   return acl;
  }
  // The directory is created with its protected rules in the same call: there is no moment when it exists with the parent's inherited, user-writable rights
  // (a program watching %ProgramData% could otherwise slip a file or a link in before the rules were applied). The owner is then set by EnsureProtectedDirectory as before.
  public static void CreateProtected(string path) {
   if(ProcessElevated()) {
    try { FileSystemAclExtensions.Create(new DirectoryInfo(path),BuildProtectedAcl(true));return; }
    catch(Exception ex) when(ex is UnauthorizedAccessException||ex is PrivilegeNotHeldException||ex is IOException) { if(Directory.Exists(path))return; }
   }
   FileSystemAclExtensions.Create(new DirectoryInfo(path),BuildProtectedAcl(false));
  }
  public static void EnsureProtectedDirectory(string path) {
   var di=new DirectoryInfo(path);
   if(!di.Exists)CreateProtected(path);
   di.Refresh();
   if((di.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("BIN_DIR_REPARSE_POINT: "+path);
   var owner=di.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
   if(owner==null||(owner.Value!=SystemSid&&owner.Value!=AdminsSid))throw new IOException("BIN_DIR_UNTRUSTED: owner of "+path+" is not SYSTEM/Administrators; remove it manually");
   di.SetAccessControl(BuildProtectedAcl());
  }

  // Writes of one staged file are serialised in this process: a status poll, a click and a second window can stage the
  // same directory at the same time, and two writers replacing one file must not fight over it.
  static readonly System.Collections.Concurrent.ConcurrentDictionary<string,object> WriteGates
   =new System.Collections.Concurrent.ConcurrentDictionary<string,object>(StringComparer.OrdinalIgnoreCase);
  // Another *process* can still hold the file open while this one replaces it. Then the bytes that sit there are checked:
  // a file that already holds exactly the verified bytes this write installs is success, anything else is refused after a
  // bounded number of attempts. A replace never installs unverified bytes either way.
  internal static void WriteVerified(string path,byte[] data,string expectedHash) {
   lock(WriteGates.GetOrAdd(path,_=>new object())) {
    string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
    File.WriteAllBytes(tmp,data);
    try {
     if(!string.Equals(Sha256File(tmp),expectedHash,StringComparison.OrdinalIgnoreCase))throw new IOException("SCRIPT_WRITE_VERIFY_FAILED: "+Path.GetFileName(path));
     // Under the lock: if another writer already installed exactly these bytes, replacing it again would only open a
     // window in which a concurrent Verify sees the file half-way replaced.
     if(ScriptIsCurrent(path,expectedHash))return;
     for(int attempt=0;;attempt++) {
      try{File.Move(tmp,path,true);return;}
      catch(Exception ex) when(ex is IOException||ex is UnauthorizedAccessException) {
       bool already=false;
       try{already=File.Exists(path)&&string.Equals(Sha256File(path),expectedHash,StringComparison.OrdinalIgnoreCase);}catch{}
       if(already)return;
       if(attempt>=10)throw;
       System.Threading.Thread.Sleep(Math.Min(120,15*(attempt+1)));
      }
     }
    } finally {try{if(File.Exists(tmp))File.Delete(tmp);}catch{}}   // a failed or superseded write leaves no temp copy behind
   }
  }

  // A staged file may be read while another operation replaces it: the reader drops its handle and the write below
  // settles the file. Any other failure is left to the write attempt, which verifies what it installs.
  static bool ScriptIsCurrent(string path,string expected) {
   try{return File.Exists(path)&&string.Equals(Sha256File(path),expected,StringComparison.OrdinalIgnoreCase);}
   catch(IOException){return false;}
  }
  static bool StableIsCurrent(string path,string expected) {
   try{return File.Exists(path)&&string.Equals(Sha256FileStable(path),expected,StringComparison.OrdinalIgnoreCase);}
   catch(IOException){return false;}
  }
  public static Prepared Prepare(bool elevated,string rootOverride=null,string exeSource=null) {
   bool processElevated=ProcessElevated();
   RemoveElevatedTestEnvironment(processElevated);
   string testRoot=Environment.GetEnvironmentVariable(TestRootVariable);
   string root=ResolveRoot(elevated,processElevated,rootOverride,testRoot);
   bool testOverride=rootOverride!=null||(!elevated&&!processElevated&&!string.IsNullOrEmpty(testRoot));
   elevated|=processElevated;
   bool protect=elevated&&rootOverride==null;
   if(testOverride)RejectTestReparsePath(root);
   if(protect){
    string state=Path.GetDirectoryName(root);
    EnsureProtectedDirectory(state);EnsureProtectedDirectory(root);
   }else Directory.CreateDirectory(root);
   var p=new Prepared{Elevated=elevated,Hashes=EmbeddedHashes()};
   p.Fingerprint=Fingerprint(p.Hashes);
   string exeSrc=exeSource??Environment.ProcessPath;
   string key=p.Fingerprint;
   byte[] exeBytes=null;
   if(elevated){
    if(string.IsNullOrEmpty(exeSrc)||!File.Exists(exeSrc))throw new FileNotFoundException("Cannot locate the running executable to stage it");
    using(var fs=new FileStream(exeSrc,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))using(var ms=new MemoryStream()){fs.CopyTo(ms);exeBytes=ms.ToArray();}
    p.ExeSha256=Sha256(exeBytes);key=p.ExeSha256;
    if(exeSource==null)CheckRunningImage(exeBytes,ImagePath(),p.ExeSha256);
   }
   p.Directory=Path.Combine(root,key.Substring(0,16).ToLowerInvariant());
   if(testOverride)RejectTestReparsePath(p.Directory);
   if(protect)EnsureProtectedDirectory(p.Directory);else Directory.CreateDirectory(p.Directory);
   foreach(string n in ScriptNames) {
    string path=p.Script(n);
    if(!ScriptIsCurrent(path,p.Hashes[n]))WriteVerified(path,Embedded(n),p.Hashes[n]);
   }
   if(elevated) {
    // The engine names its program in the autostart entry and checks the scheduled task against it. An elevated
    // PowerShell must not point autostart at a user-writable file, so the path it is given is a hash-verified copy
    // inside the protected directory. (Its network questions are answered by the starting process, not by this copy.)
    p.ExePath=Path.Combine(p.Directory,ExeName);
    if(!StableIsCurrent(p.ExePath,p.ExeSha256)) {
     try{WriteVerified(p.ExePath,exeBytes,p.ExeSha256);}catch(IOException e) when(e.Message.StartsWith("SCRIPT_WRITE_VERIFY_FAILED")){throw new IOException("EXE_COPY_VERIFY_FAILED");}
    }
   } else p.ExePath=exeSrc;
   Verify(p);
   if(protect)Cleanup(root,p.Directory,2);
   return p;
  }

  // Re-hash everything that is about to run. Called immediately before each PowerShell launch.
  public static void Verify(Prepared p) {
   foreach(string n in ScriptNames) {
    string path=p.Script(n);
    if(!File.Exists(path)||!string.Equals(Sha256File(path),p.Hashes[n],StringComparison.OrdinalIgnoreCase))throw new IOException("SCRIPT_TAMPERED: "+n);
   }
   if(p.Elevated&&(!File.Exists(p.ExePath)||!string.Equals(Sha256FileStable(p.ExePath),p.ExeSha256,StringComparison.OrdinalIgnoreCase)))throw new IOException("SCRIPT_TAMPERED: "+ExeName);
  }

  static void Cleanup(string root,string keep,int retain) {
   try {
    var old=new DirectoryInfo(root).GetDirectories().Where(d=>!string.Equals(d.FullName,keep,StringComparison.OrdinalIgnoreCase)&&System.Text.RegularExpressions.Regex.IsMatch(d.Name,"^[0-9a-f]{16}$")).OrderByDescending(d=>d.LastWriteTimeUtc).Skip(retain-1);
    foreach(var d in old)try{d.Delete(true);}catch{}
   }catch{}
  }

  public static void Export(string directory) {
   Directory.CreateDirectory(directory);var hashes=EmbeddedHashes();var sums=new StringBuilder();
   foreach(string n in ScriptNames){File.WriteAllBytes(Path.Combine(directory,n),Embedded(n));sums.AppendLine(hashes[n]+"  "+n);}
   File.WriteAllText(Path.Combine(directory,"SHA256SUMS.txt"),sums.ToString(),new UTF8Encoding(false));
  }
 }
}
