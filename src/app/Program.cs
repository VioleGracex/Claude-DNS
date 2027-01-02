using System;
using System.Linq;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 public sealed class Candidate {
  public string Server; public bool DohValidated; public bool PlainValidated; public bool TargetTlsFailed;
  public string[] TargetA; public string[] TargetAAAA;
  public Dictionary<string,string[]> TargetAnswers; public Dictionary<string,string[]> TargetAnswersV6;
  public Dictionary<string,string> TargetValidatedA;
  public Dictionary<string,string> TargetTls;
  public string PlainAssessment;
  public string DohTls; public string DohTlsV6; public string PlainTls;
  public string Ipv6Status;
  public Reply[] Probes;
 }
 // One version number: <Version> in the .csproj, read back from the assembly (window, --version, diagnostics, archive name).
 // Product identity. The display name, executable and assembly follow the product name. StorageName keeps the first releases' identifier
 // (Antigravity DNS Unlocker): data folders, the restore journal, the Run value, the trust key and the window mutex are shared with copies
 // already installed, so this version reads and cleans up what they wrote. See docs/COMPATIBILITY-IDENTIFIERS.md.
 public static class AppIdentity {
  public const string Name="AI DNS";
  public const string StorageName="ClaudeDnsBridge";
  public static readonly string[] ProductNames={Name,"Claude DNS",StorageName};
 }
 public static class AppInfo {
  public static string Version{get{
   var asm=System.Reflection.Assembly.GetEntryAssembly()??typeof(AppInfo).Assembly;
   string v=asm.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute),false).OfType<System.Reflection.AssemblyInformationalVersionAttribute>().Select(a=>a.InformationalVersion).FirstOrDefault()??asm.GetName().Version.ToString(3);
   int plus=v.IndexOf('+');return plus>0?v.Substring(0,plus):v;
  }}
  // For people (the "Инфо" page): "1.0" for 1.0.0; a patch release shows all three parts.
  public static string Display=>DisplayOf(Version);
  public static string DisplayOf(string v){var p=(v??"").Split('.');return p.Length==3&&p[2]=="0"?p[0]+"."+p[1]:v;}
  // Our own executable under any of its names: "AiDns" (staged/installed copies) or "AiDns-v1.8.0" (published builds).
  public static bool IsOwnExeName(string nameWithoutExtension){
   string n=(nameWithoutExtension??"").Trim();
   return n.Equals("AiDns",StringComparison.OrdinalIgnoreCase)||n.StartsWith("AiDns-v",StringComparison.OrdinalIgnoreCase);
  }
 }
 public static partial class AutostartHelper {
  const string RealKeyName=@"Software\Microsoft\Windows\CurrentVersion\Run";
  static partial void OverrideRegistryKeyForTests(ref string key);
  internal static string RegistryKeyName{get{string key=RealKeyName;OverrideRegistryKeyForTests(ref key);return key;}}
  public const string ValueName=AppIdentity.StorageName;   // the Run value keeps the first releases' name: an older copy's entry is recognised and replaced, not duplicated
  public static string ExtractPath(string v){
   v=v.Trim();
   if(v.StartsWith("\"")){int i=v.IndexOf('"',1);return i>0?v.Substring(1,i-1):v.Trim('"');}
   int sp=v.IndexOf(" --",StringComparison.Ordinal);return sp>0?v.Substring(0,sp):v;
  }
  // Path the autostart entry points at (null when there is no entry), whatever it is.
  public static string CurrentTarget() {
   try {
    using var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RegistryKeyName,false);
    var val=key?.GetValue(ValueName) as string;
    return string.IsNullOrWhiteSpace(val)?null:ExtractPath(val);
   }catch{return null;}
  }
  public static bool IsEnabled(string expectedPath=null) {
   try {
    using var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RegistryKeyName,false);
    if(key==null)return false;
    var val=key.GetValue(ValueName) as string;
    if(string.IsNullOrWhiteSpace(val))return false;
    string target=expectedPath??Environment.ProcessPath;
    if(string.IsNullOrWhiteSpace(target))return false;
    return SamePath(ExtractPath(val),target);   // the same comparison as everywhere else: normalised, case and quotes ignored
   }catch{return false;}
  }
  // Does AI DNS start with Windows? Either way counts: the plain Run entry, or the admin logon task (which replaces that entry).
  // An older copy's admin task (Stale) starts too. Not answered yet or failed: what the last look found.
  internal static bool StartsWithWindows(ElevatedStartupState? task,bool taskSeenBefore,bool plainEntry)=>
   plainEntry||HasTask(task,taskSeenBefore);
  internal static bool HasTask(ElevatedStartupState? task,bool seenBefore)=>
   task is null or ElevatedStartupState.Unknown?seenBefore:task is ElevatedStartupState.On or ElevatedStartupState.Stale;
  internal static bool PlainEntryWorks(){string t=CurrentTarget();return t!=null&&File.Exists(t);}
  // At start: with the admin task the plain entry would start a second copy, so it goes; without it the entry follows the copy in use.
  internal static void Settle(ElevatedStartupState task,string currentExe){
   if(task is ElevatedStartupState.On or ElevatedStartupState.Stale){if(CurrentTarget()!=null)SetEnabled(false);}
   else if(task==ElevatedStartupState.Off&&!RepointIfMissing(currentExe))RebindOwnCopy(currentExe);
  }
  public static bool SetEnabled(bool enable,string targetPath=null) {
   try {
    using var key=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RegistryKeyName);
    if(key==null)return false;
    if(enable){
     string exe=targetPath??Environment.ProcessPath;
     if(string.IsNullOrWhiteSpace(exe)||!Path.IsPathFullyQualified(exe)||exe.Contains('"')||!File.Exists(exe)||!string.Equals(Path.GetExtension(exe),".exe",StringComparison.OrdinalIgnoreCase))return false;
     key.SetValue(ValueName,$"\"{exe}\" --minimized",Microsoft.Win32.RegistryValueKind.String);
    }else{
     key.DeleteValue(ValueName,false);
    }
    return true;
   }catch{return false;}
  }
  public static bool SamePath(string a,string b) {
   try{return string.Equals(Path.GetFullPath(a.Trim().Trim('"')),Path.GetFullPath(b.Trim().Trim('"')),StringComparison.OrdinalIgnoreCase);}catch{return false;}
  }
  // The entry exists but its file is gone (the exe was moved or deleted): quietly point it at this copy. An entry whose file exists is another copy's and is left alone.
  public static bool RepointIfMissing(string currentExe) {
   try {
    string target=CurrentTarget();
    if(target==null||string.IsNullOrWhiteSpace(currentExe)||!File.Exists(currentExe)||File.Exists(target)||SamePath(target,currentExe))return false;
    // a drive or share that is not there right now (a USB stick, an offline share) does not mean the file is gone: the entry is left alone
    string root=Path.GetPathRoot(Path.GetFullPath(target));
    if(string.IsNullOrEmpty(root)||!Directory.Exists(root))return false;
    return SetEnabled(true,currentExe);
   }catch{return false;}
  }
  // A new build was started while the entry names another copy of this same program that still exists: the entry follows the copy the user runs now, silently.
  // Only a file whose ProductName is this program's is replaced; a foreign exe, a missing one (RepointIfMissing) and a switched-off autostart (no entry) are left alone.
  public static bool RebindOwnCopy(string currentExe) {
   try {
    string target=CurrentTarget();
    if(target==null||string.IsNullOrWhiteSpace(currentExe)||!File.Exists(currentExe)||!File.Exists(target)||SamePath(target,currentExe))return false;
    if(!AppIdentity.ProductNames.Contains(ProductOf(currentExe)??"",StringComparer.Ordinal)||!AppIdentity.ProductNames.Contains(ProductOf(target)??"",StringComparer.Ordinal))return false;
    return EnableForCurrent(currentExe,out _);
   }catch{return false;}
  }
  // Turning autostart on always names the running exe. Returns the file the entry named before when that is another copy that still exists (shown as «Прежняя копия»), else null.
  public static bool EnableForCurrent(string currentExe,out string previousCopy) {
   previousCopy=null;
   string old=CurrentTarget();
   if(!SetEnabled(true,currentExe))return false;
   if(old!=null&&!SamePath(old,currentExe)&&File.Exists(old))previousCopy=old;
   return true;
  }
  public static string ProductOf(string exe){try{return FileVersionInfo.GetVersionInfo(exe).ProductName;}catch{return null;}}
  public static bool IsRunning(string exe) {
   try {
    string want=Path.GetFullPath(exe);string name=Path.GetFileNameWithoutExtension(want);
    foreach(var p in Process.GetProcessesByName(name))using(p){try{if(string.Equals(p.MainModule?.FileName,want,StringComparison.OrdinalIgnoreCase))return true;}catch{return true;}}   // a process whose path cannot be read counts as running: nothing is deleted on a guess
    return false;
   }catch{return true;}
  }
  public enum CopyRemoval{Removed,AlreadyGone,NotOurs,Running,ThisCopy,Failed}
  // Deletes a previous copy of this program, and only that: the file must exist, carry this program's ProductName, not be the running exe and not be running.
  public static CopyRemoval RemovePreviousCopy(string path,string currentExe,Func<string,bool> isRunning=null) {
   try {
    if(string.IsNullOrWhiteSpace(path))return CopyRemoval.AlreadyGone;
    if(!File.Exists(path))return CopyRemoval.AlreadyGone;
    if(SamePath(path,currentExe))return CopyRemoval.ThisCopy;
    string product=ProductOf(currentExe);
    if(string.IsNullOrEmpty(product)||!AppIdentity.ProductNames.Contains(product,StringComparer.Ordinal)||!AppIdentity.ProductNames.Contains(ProductOf(path)??"",StringComparer.Ordinal))return CopyRemoval.NotOurs;
    if((isRunning??IsRunning)(path))return CopyRemoval.Running;
    File.Delete(path);
    return File.Exists(path)?CopyRemoval.Failed:CopyRemoval.Removed;
   }catch{return CopyRemoval.Failed;}
  }
  public static object GetStatus(string targetPath=null) {
   string exe=targetPath??Environment.ProcessPath??Path.Combine(AppContext.BaseDirectory,"AiDns.exe");
   bool enabled=IsEnabled(exe);
   string rawVal=null;
   try{using var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RegistryKeyName,false);rawVal=key?.GetValue(ValueName) as string;}catch{}
   return new{Enabled=enabled,NonElevated=true,EntryName=ValueName,RegistryKey=@"HKCU\"+RegistryKeyName,Target=exe,CurrentValue=rawVal};
  }
 }
 public sealed class ConflictActionOptions {
  public bool Stale,Nrpt,Hosts,Doh,Firewall,AltHosts,PermanentCleanup;
 }
 public static partial class Program {
  // Short deadline of the unelevated CIM pre-check that runs before any UAC prompt.
  public static readonly TimeSpan GuardDeadline=TimeSpan.FromSeconds(10);
  // enable/resolve-conflicts can validate DoH+TLS answers or re-apply policies; give them the full window.
  // Every firewall step the engine knows. One list for the window, the command line and the admin hand-over: a step missing in one of them cannot run.
  internal static readonly string[] KillSwitchActions={"killswitch-on","killswitch-off","killswitch-lock","killswitch-refresh","killswitch-unlock","killswitch-shield","killswitch-vpnshield","killswitch-unshield"};
  public static TimeSpan Deadline(string action)=>action=="enable"||action=="resolve-conflicts"?TimeSpan.FromSeconds(150):action=="diagnose"?TimeSpan.FromSeconds(90):action.StartsWith("killswitch-",StringComparison.Ordinal)?TimeSpan.FromSeconds(60):action=="restore"?TimeSpan.FromSeconds(90):TimeSpan.FromSeconds(30);
  // The window waits for the elevated child a little longer than the child's own engine deadline, so the child's timeout receipt is read instead of a bare "may still be running".
  public static readonly TimeSpan ElevationGrace=TimeSpan.FromSeconds(15);
  public static TimeSpan ElevationWait(string action)=>Deadline(action)+ElevationGrace;
  // Target domains and the default profile come from the embedded profiles.json only.
  // "Также для Gemini": the only way the target set grows. There is no way to name a host on the command line; the extra hosts come from the catalog (geminiTargets).
  static readonly AsyncLocal<int?> operationScope=new();
  static volatile bool selectedGemini,selectedGoogle,selectedCore=true,selectedIde,selectedCli,selectedDiscord;
  public static bool Gemini {get=>operationScope.Value is int mask?(mask&2)!=0:selectedGemini;set{if(operationScope.Value is int mask)operationScope.Value=value?mask|2:mask&~2;else selectedGemini=value;}}
  // "Браузер" (--browser): the catalog's Google suffixes. Suffixes are NRPT namespaces only; every check runs on Hosts. Independent of the other services.
  public static bool Google {get=>operationScope.Value is int mask?(mask&4)!=0:selectedGoogle;set{if(operationScope.Value is int mask)operationScope.Value=value?mask|4:mask&~4;else selectedGoogle=value;}}
  // "Antigravity": the core hosts. On unless --no-core; at least one of the services is always selected.
  public static bool Core {get=>operationScope.Value is int mask?(mask&1)!=0:selectedCore;set{if(operationScope.Value is int mask)operationScope.Value=value?mask|1:mask&~1;else selectedCore=value;}}
  // "Antigravity IDE" (--ide) and "CLI (agy)" (--cli): share the catalog's core hosts via EffectiveCore.
  public static bool Ide {get=>operationScope.Value is int mask?(mask&8)!=0:selectedIde;set{if(operationScope.Value is int mask)operationScope.Value=value?mask|8:mask&~8;else selectedIde=value;}}
  public static bool Cli {get=>operationScope.Value is int mask?(mask&16)!=0:selectedCli;set{if(operationScope.Value is int mask)operationScope.Value=value?mask|16:mask&~16;else selectedCli=value;}}
  public static bool Discord {get=>operationScope.Value is int mask?(mask&32)!=0:selectedDiscord;set{if(operationScope.Value is int mask)operationScope.Value=value?mask|32:mask&~32;else selectedDiscord=value;}}
  public static bool EffectiveCore=>Core||Ide||Cli;
  public static bool KillSwitchEnabled=true;
  public static string[] TargetsOf(bool core,bool gemini,bool google,bool discord=false){
   var catalog=ProfileCatalog.BuiltIn;var list=new List<string>();
   if(core)list.AddRange(catalog.Targets);
   if(gemini)list.AddRange(catalog.GeminiTargets??new string[0]);
   if(google)list.AddRange(catalog.GoogleTargets??new string[0]);
   if(discord)list.AddRange(catalog.DiscordTargets??new string[0]);
   return list.ToArray();
  }
  public static string[] TargetsOf(bool core,bool gemini,bool ide,bool cli,bool google,bool discord=false)=>TargetsOf(core||ide||cli,gemini,google,discord);
  public static string[] Targets=>TargetsOf(EffectiveCore,Gemini,Google,Discord);
  // Exact host names of the selection. With only the browser selected there is no exact name, so the provider is checked on the catalog's own hosts (all under the suffixes).
  public static string[] Hosts=>ProbeHostsForTargets(Targets);
  internal static string[] ProbeHostsForTargets(IEnumerable<string> targets){
   var list=targets?.ToArray()??Array.Empty<string>();
   var hosts=list.Where(t=>!ProfileCatalog.IsSuffix(t)).ToList();
   if(hosts.Count==0)return TargetsOf(true,true,false);
   var own=ServiceDnsProbe(hosts,list);if(own!=null)return own;
   // When browser Google scope (.google.com + .clients6.google.com + ...) is enabled without Gemini Desktop,
   // still probe Gemini web hosts so browser Gemini reachability is actually verified.
   if(HasGoogle(list)){
    foreach(string g in ProfileCatalog.BuiltIn.GeminiTargets??Array.Empty<string>()){
     if(!hosts.Contains(g,StringComparer.OrdinalIgnoreCase))hosts.Add(g);
    }
   }
   if(HasDiscord(list)){
    if(!hosts.Contains("discord.com",StringComparer.OrdinalIgnoreCase))hosts.Add("discord.com");
   }
   return hosts.ToArray();
  }
  // Per-service DNS: hosts of a service that uses its own DNS are not the Bridge profile's to answer, so the profile is not checked on them.
  static string[] ServiceDnsProbe(List<string> hosts,string[] list){
   if(string.IsNullOrEmpty(ServiceDns.Spec))return null;
   var all=new List<string>(hosts);
   if(HasGoogle(list))foreach(string g in ProfileCatalog.BuiltIn.GeminiTargets??Array.Empty<string>())if(!all.Contains(g,StringComparer.OrdinalIgnoreCase))all.Add(g);
   if(HasDiscord(list)&&!all.Contains("discord.com",StringComparer.OrdinalIgnoreCase))all.Add("discord.com");
   var kept=all.Where(h=>!ServiceDns.OwnDns(h)).ToArray();
   return kept.Length>0&&kept.Length<all.Count?kept:null;
  }
  public static bool HasCore(IEnumerable<string> targets)=>targets!=null&&ProfileCatalog.BuiltIn.Targets.Length>0&&ProfileCatalog.BuiltIn.Targets.All(g=>targets.Contains(g,StringComparer.OrdinalIgnoreCase));
  // A scope the engine and the native policy accept: a non-empty union of the catalog groups.
  public static bool IsKnownScope(IEnumerable<string> targets){
   if(targets==null)return false;var list=targets.ToArray();if(list.Length==0||list.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=list.Length)return false;
   var catalog=ProfileCatalog.BuiltIn;var all=new List<string>();
   foreach(var group in new[]{catalog.Targets,catalog.GeminiTargets??new string[0],catalog.GoogleTargets??new string[0],catalog.DiscordTargets??new string[0]}){
    if(group.Length==0)continue;int present=group.Count(x=>list.Contains(x,StringComparer.OrdinalIgnoreCase));
    if(present!=0&&present!=group.Length)return false;all.AddRange(group);
   }
   return list.All(t=>all.Contains(t,StringComparer.OrdinalIgnoreCase));
  }
  public static bool HasGoogle(IEnumerable<string> targets)=>targets!=null&&ProfileCatalog.BuiltIn.GoogleTargets.Length>0&&ProfileCatalog.BuiltIn.GoogleTargets.All(g=>targets.Contains(g,StringComparer.OrdinalIgnoreCase));
  public static bool HasGemini(IEnumerable<string> targets)=>targets!=null&&ProfileCatalog.BuiltIn.GeminiTargets.Length>0&&ProfileCatalog.BuiltIn.GeminiTargets.All(g=>targets.Contains(g,StringComparer.OrdinalIgnoreCase));
  public static bool HasDiscord(IEnumerable<string> targets)=>targets!=null&&ProfileCatalog.BuiltIn.DiscordTargets.Length>0&&ProfileCatalog.BuiltIn.DiscordTargets.All(g=>targets.Contains(g,StringComparer.OrdinalIgnoreCase));
  public static string Target=>Hosts[0];
  public static string[] Servers=>ProfileCatalog.BuiltIn.DefaultProfile.Servers;
  public static string DefaultTemplate=>ProfileCatalog.BuiltIn.DefaultProfile.Template;
  public static readonly JsonSerializerOptions JsonOptions=new JsonSerializerOptions{WriteIndented=true,IncludeFields=true};
  public static string PowerShell=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),@"WindowsPowerShell\v1.0\powershell.exe");
  // Every PowerShell this exe starts (the engine runs elevated) searches only the system's module folder: the inherited PSModulePath begins with the user's own
  // Documents folder (or whatever HKCU\Environment says), and a module there would be loaded the first time the script names a cmdlet of it.
  public static string SystemModulePath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),@"WindowsPowerShell\v1.0\Modules");
  public static ProcessStartInfo SystemModulesOnly(ProcessStartInfo info){info.Environment["PSModulePath"]=SystemModulePath;return info;}
  // The engine works on its own catalog scope, which can be wider than the current selection (a failed profile
  // switch puts the previous, wider bridge back). The service answers for exactly that scope: only it is live
  // while the answer is computed. Async-flow-local overrides isolate concurrent worker requests and
  // allow compensation to check a previous profile with a different scope in the same engine session.
  internal static T InScope<T>(bool core,bool gemini,bool google,Func<T> work) {
   var saved=operationScope.Value;operationScope.Value=(core?1:0)|(gemini?2:0)|(google?4:0);
   try{return work();}finally{operationScope.Value=saved;}
  }
  internal static async Task<T> InScopeAsync<T>(bool core,bool gemini,bool google,Func<Task<T>> work) {
   var saved=operationScope.Value;operationScope.Value=(core?1:0)|(gemini?2:0)|(google?4:0);
   try{return await work().ConfigureAwait(false);}finally{operationScope.Value=saved;}
  }
  [DllImport("kernel32.dll")]static extern bool FreeConsole();
#if !TESTS
  [DllImport("kernel32.dll")]static extern bool AttachConsole(uint processId);
  [DllImport("kernel32.dll")]static extern IntPtr GetStdHandle(int stream);
  [DllImport("kernel32.dll")]static extern bool SetStdHandle(int stream,IntPtr handle);
  [DllImport("kernel32.dll")]static extern uint GetFileType(IntPtr handle);
  static void AttachCommandLineConsole(){
   const int stdin=-10,stdout=-11,stderr=-12;
   IntPtr input=GetStdHandle(stdin),output=GetStdHandle(stdout),error=GetStdHandle(stderr);
   bool hasInput=GetFileType(input)!=0,hasOutput=GetFileType(output)!=0,hasError=GetFileType(error)!=0;
   if((hasInput&&hasOutput&&hasError)||!AttachConsole(uint.MaxValue))return;
   // Attaching may replace valid inherited streams. Keep each pipe or file the caller supplied.
   if(hasInput)SetStdHandle(stdin,input);
   if(hasOutput)SetStdHandle(stdout,output);
   if(hasError)SetStdHandle(stderr,error);
  }
#endif
  public static bool PublicIp(string value)=>AddressPolicy.ProviderAddress(value);
  internal static string ClassifyHttpsFailure(Exception ex) {
   for(var cur=ex;cur!=null;cur=cur.InnerException){
    if(cur is System.Security.Authentication.AuthenticationException||cur is System.Security.Cryptography.CryptographicException)return "HTTPS_TLS_FAILURE";
    if(cur is HttpRequestException hre&&hre.HttpRequestError==HttpRequestError.SecureConnectionError)return "HTTPS_TLS_FAILURE";
    if(cur is TimeoutException||cur is OperationCanceledException)return "HTTPS_TIMEOUT";
   }
   return "HTTPS_TCP_FAILURE";
  }
  internal static bool HasActiveIpv6Connectivity() {
   try{
    if(EvidenceContext.BestInterfaceFor(IPAddress.Parse("2606:4700:4700::1111"))<0)return false;
    foreach(var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()){
     if(nic.OperationalStatus!=System.Net.NetworkInformation.OperationalStatus.Up||nic.NetworkInterfaceType==System.Net.NetworkInformation.NetworkInterfaceType.Loopback)continue;
     var ipProps=nic.GetIPProperties();
     bool hasPublicV6=ipProps.UnicastAddresses.Any(a=>a.Address.AddressFamily==AddressFamily.InterNetworkV6&&!a.Address.IsIPv6LinkLocal&&!IPAddress.IsLoopback(a.Address)&&!a.Address.ToString().StartsWith("2001:0:",StringComparison.OrdinalIgnoreCase));
     if(hasPublicV6&&ipProps.GatewayAddresses.Any(g=>g.Address.AddressFamily==AddressFamily.InterNetworkV6))return true;
    }
   }catch{}
   return false;
  }
  internal static async Task<string> Tls(string ip,string host=null,CancellationToken ct=default) {
   host=host??Target;
   if(!AddressPolicy.ProtectedDestination(ip))return AnswerSanity.IsBogus(ip)?AnswerSanity.Code:"DNS_UNEXPECTED_ANSWER";
   var addr=IPAddress.Parse(ip);
   if(!NetworkLifetime.IsWorker&&!await AnthropicRoute.MayConnectAsync(addr,ct))return "ANTHROPIC_DIRECT_REFUSED";
   if(!NetworkLifetime.IsWorker&&!IPAddress.IsLoopback(addr)) {
    try{return await NetworkLifetime.Run<string>("head",new{Ip=ip,Host=host},6000,ct);}
    catch(NetworkAdmissionTimeoutException) when(!ct.IsCancellationRequested){return "NETWORK_ADMISSION_TIMEOUT";}
    catch(TimeoutException) when(!ct.IsCancellationRequested){return "HTTPS_TIMEOUT";}
    catch(OperationCanceledException) when(!ct.IsCancellationRequested){return "HTTPS_TIMEOUT";}
   }
   try {
    using(var handler=new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false}) {
     handler.SslOptions.RemoteCertificateValidationCallback=CertRevocation.Callback;
     handler.ConnectCallback=async (ctx,ct)=>{var s=new Socket(addr.AddressFamily,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};try{await s.ConnectAsync(addr,443,ct);return new NetworkStream(s,true);}catch{s.Dispose();throw;}};
     using(var client=new HttpClient(handler){Timeout=TimeSpan.FromSeconds(6)})using(var request=new HttpRequestMessage(HttpMethod.Head,"https://"+host+"/"))using(var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct))return "TLS_OK_HTTP_"+(int)response.StatusCode;
    }
   }catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
   catch(OperationCanceledException){return "HTTPS_TIMEOUT";}
   catch(Exception ex){return ClassifyHttpsFailure(ex);}
  }
  // A provider's answer for a Google host can list several proxy addresses and one of them may be down (GeoHide's pool did on 2026-10-11).
  // Validation passes when at least one of the first four answer addresses completes a certificate-valid TLS handshake for that host;
  // checking only the first address made enabling fail at random. All answer addresses must still be public (checked by the caller).
  static readonly AsyncLocal<System.Collections.Concurrent.ConcurrentDictionary<string,string>> validatedIpsScope=new();
  static async Task<string> FirstTls(string[] addresses,string host,CancellationToken ct) {
   var tested=addresses.Take(4).ToArray();
   var results=await Task.WhenAll(tested.Select(a=>Tls(a,host,ct)));
   for(int i=0;i<results.Length;i++)if(results[i].StartsWith("TLS_OK",StringComparison.Ordinal)){
    var bag=validatedIpsScope.Value;if(bag!=null)bag[host]=tested[i];
    return results[i];
   }
   return results.FirstOrDefault(r=>r=="NETWORK_ADMISSION_TIMEOUT")??results[0];
  }
  internal static async Task<Candidate> CheckCandidate(string ip,string template=null,bool includePlain=false,CancellationToken ct=default,IBenchTransport transport=null,Func<string[],string,CancellationToken,Task<string>> tlsProbe=null,Func<bool> ipv6Active=null) {
   if(!NetworkLifetime.IsWorker&&transport==null&&tlsProbe==null) {
    using var session=NetworkLifetime.OpenSession();
    // One batch per pin. The worker runs host/type queries concurrently and preserves every existing
    // DoH/TLS verdict. The envelope covers the original DNS + TLS phases (and explicit plain diagnostics).
    int envelopeMs=13000+(includePlain?(Hosts.Length+1)*6000:0);
    return await NetworkLifetime.Run<Candidate>("candidate",new{Ip=ip,Template=template??DefaultTemplate,IncludePlain=includePlain},envelopeMs,ct);
   }
   using var owner=CancellationTokenSource.CreateLinkedTokenSource(ct);ct=owner.Token;
   var owned=new List<Task>();
   Task<T> Track<T>(Task<T> work){owned.Add(work);return work;}
   using var live=new LiveTransport();
   transport??=live;
   try {
   var spec=new ProfileSpec{Id="preflight",Template=template??DefaultTemplate,Servers=new[]{ip}};
   var tasks=new List<Task<Reply>>();
   var allHosts=Hosts.Concat(new[]{"www.microsoft.com"}).ToArray();
   foreach(string h in allHosts)foreach(int type in new[]{1,28}) {
    if(includePlain) {
     tasks.Add(Track(Wire.ProbeAsync(h,type,ip,false,1800,ct)));tasks.Add(Track(Wire.ProbeAsync(h,type,ip,true,1800,ct)));
    }
    tasks.Add(Track(transport.QueryAsync(spec,ip,h,type,6000,ct)));
   }
   var replies=await Task.WhenAll(tasks);
   var d=replies.FirstOrDefault(r=>r.Host==Target&&r.Type==1&&r.Transport.StartsWith("DoH"));
   bool v6Live=(ipv6Active??HasActiveIpv6Connectivity)();
   var validatedIps=new System.Collections.Concurrent.ConcurrentDictionary<string,string>(StringComparer.OrdinalIgnoreCase);
   var prevValidatedBag=validatedIpsScope.Value;validatedIpsScope.Value=validatedIps;
   var tlsByHost=new Dictionary<string,Task<string>>();
   try {
   foreach(string host in Hosts){
    var h0=replies.FirstOrDefault(r=>r.Host==host&&r.Type==1&&r.Transport.StartsWith("DoH"));
    bool hasAddrs=h0!=null&&h0.Code=="DNS_OK"&&h0.Addresses!=null&&h0.Addresses.Length>0;
    if(!hasAddrs)tlsByHost[host]=Track(Task.FromResult("Not tested: "+(h0?.Code??"NO_DOH_REPLY")));
    else if(!h0.Addresses.All(AddressPolicy.ProtectedDestination))tlsByHost[host]=Track(Task.FromResult(AnswerSanity.Code));
    else tlsByHost[host]=Track((tlsProbe??FirstTls)(h0.Addresses,host,ct));
   }
   } finally { validatedIpsScope.Value=prevValidatedBag; }
   // Probe IPv6 TLS on all target hosts returning public AAAA when host IPv6 is active, or on the first AAAA host for diagnostics.
   var tls6ByHost=new Dictionary<string,Task<string>>();
   foreach(string host in Hosts){
    var h6=replies.FirstOrDefault(r=>r.Host==host&&r.Type==28&&r.Transport.StartsWith("DoH"));
    if(h6!=null&&h6.Code=="DNS_OK"&&h6.Addresses!=null&&h6.Addresses.Length>0&&h6.Addresses.All(AddressPolicy.ProtectedDestination)){
     if(v6Live||tls6ByHost.Count==0||string.Equals(host,Target,StringComparison.OrdinalIgnoreCase)){
      tls6ByHost[host]=Track(tlsProbe!=null?tlsProbe(new[]{h6.Addresses[0]},host,ct):Tls(h6.Addresses[0],host,ct));
     }
    }
   }
   string dt=await tlsByHost[Target];
   bool dohAllOk=d!=null&&d.Code=="DNS_OK"&&replies.Where(r=>r.Transport.StartsWith("DoH")&&r.Host!="www.microsoft.com").All(r=>r.Type==1?r.Code=="DNS_OK":(!v6Live||r.Code=="DNS_OK"||r.Code=="DNS_NODATA"));
   bool dValid=dohAllOk&&dt.StartsWith("TLS_OK");
   var targetTls=new Dictionary<string,string>();
   var targetValidatedA=new Dictionary<string,string>();
   bool hostsAnsweredPublic=true;
   var targetAnswers=new Dictionary<string,string[]>();
   foreach(string host in Hosts){
    var hd=replies.FirstOrDefault(r=>r.Host==host&&r.Type==1&&r.Transport.StartsWith("DoH"));
    bool answeredPublic=hd!=null&&hd.Code=="DNS_OK"&&hd.Addresses!=null&&hd.Addresses.Length>0&&hd.Addresses.All(AddressPolicy.ProtectedDestination);
    hostsAnsweredPublic&=answeredPublic;
    string hostTls=await tlsByHost[host];
    targetTls[host]=hostTls;
    bool tlsD=answeredPublic&&hostTls.StartsWith("TLS_OK");
    if(tlsD){
     if(validatedIps.TryGetValue(host,out var vip)&&!string.IsNullOrEmpty(vip))targetValidatedA[host]=vip;
     else if(hd?.Addresses!=null&&hd.Addresses.Length>0)targetValidatedA[host]=hd.Addresses[0];
    }
    dValid&=tlsD;
    targetAnswers[host]=dValid&&hd!=null&&hd.Addresses!=null?hd.Addresses:Array.Empty<string>();
   }
   bool targetTlsFailed=!dValid&&dohAllOk&&hostsAnsweredPublic&&targetTls.Values.Any(v=>!v.StartsWith("TLS_OK",StringComparison.Ordinal)&&!v.StartsWith("Not tested:",StringComparison.Ordinal)&&!v.StartsWith("DNS_",StringComparison.Ordinal)&&v!=AnswerSanity.Code);
   string[] targetA=dValid&&d!=null&&d.Addresses!=null?d.Addresses:Array.Empty<string>();

   var d6=replies.FirstOrDefault(r=>r.Host==Target&&r.Type==28&&r.Transport.StartsWith("DoH"));
   var targetAnswersV6=new Dictionary<string,string[]>();
   bool anyBogusV6=false;
   bool anyPublicV6=false;
   foreach(string host in Hosts){
    var hd6=replies.FirstOrDefault(r=>r.Host==host&&r.Type==28&&r.Transport.StartsWith("DoH"));
    targetAnswersV6[host]=hd6!=null&&hd6.Addresses!=null?hd6.Addresses:Array.Empty<string>();
    if(hd6!=null&&hd6.Code=="DNS_OK"&&hd6.Addresses!=null&&hd6.Addresses.Length>0){
     if(!hd6.Addresses.All(AddressPolicy.ProtectedDestination))anyBogusV6=true;
     else anyPublicV6=true;
    }
   }
   string[] targetAAAA=d6!=null&&d6.Addresses!=null?d6.Addresses:Array.Empty<string>();
   string dt6="Not tested: NODATA";
   string ipv6Status="NODATA (dual-stack clients fall back to validated IPv4)";
   if(anyBogusV6){
    dt6="DNS_UNEXPECTED_ANSWER: Bogon/private IPv6";
    ipv6Status="Warning: AAAA contains non-public IPv6 addresses";
    dValid=false;
   }else if(anyPublicV6&&tls6ByHost.Count>0){
    bool allV6Ok=true;
    string firstV6Fail=null;
    string targetV6Res=null;
    foreach(var kv in tls6ByHost){
     string res;
     try{res=await kv.Value;}
     catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
     catch(Exception ex){res=ex is OperationCanceledException?"HTTPS_TIMEOUT":ClassifyHttpsFailure(ex);}
     if(string.Equals(kv.Key,Target,StringComparison.OrdinalIgnoreCase))targetV6Res=res;
     if(!res.StartsWith("TLS_OK",StringComparison.Ordinal)){allV6Ok=false;firstV6Fail??=res;}
    }
    dt6=targetV6Res??firstV6Fail??"TLS_OK";
    if(allV6Ok){
     ipv6Status="Validated (IPv6 TLS passed)";
    }else if(v6Live){
     ipv6Status="IPV6_TARGET_TLS_FAILURE: AAAA present and host IPv6 is active, but IPv6 TLS returned "+(firstV6Fail??dt6);
     dValid=false;
    }else{
     ipv6Status="Warning: AAAA present but IPv6 TLS returned "+(firstV6Fail??dt6)+" (host IPv6 inactive/unreachable)";
    }
   }
   if(!dValid){
    targetA=Array.Empty<string>();
    foreach(string host in Hosts)targetAnswers[host]=Array.Empty<string>();
   }

   bool pValid=false;
   string pt="Not tested: standard preflight enforces encrypted DoH";
   string plainAssessment="Plaintext probes disabled in standard DoH preflight; explicit opt-in required";
   if(includePlain) {
    var u=replies.FirstOrDefault(r=>r.Host==Target&&r.Type==1&&r.Transport=="UDP");
    var tcp=replies.FirstOrDefault(r=>r.Host==Target&&r.Type==1&&r.Transport=="TCP");
    pt=u!=null&&u.Code=="DNS_OK"&&u.Addresses!=null&&u.Addresses.Length>0&&u.Addresses.All(AddressPolicy.ProtectedDestination)?await Tls(u.Addresses[0],ct:ct):"Not tested: "+(u?.Code??"NO_UDP_REPLY");
    pValid=u!=null&&u.Code=="DNS_OK"&&tcp!=null&&tcp.Code=="DNS_OK"&&pt.StartsWith("TLS_OK")&&u.Addresses!=null&&tcp.Addresses!=null&&u.Addresses.Order().SequenceEqual(tcp.Addresses.Order())&&replies.Where(r=>r.Transport=="UDP"||r.Transport=="TCP").All(r=>r.Type==1?r.Code=="DNS_OK":r.Code=="DNS_OK"||r.Code=="DNS_NODATA");
    bool same=d!=null&&u!=null&&d.Addresses!=null&&u.Addresses!=null&&d.Addresses.Order().SequenceEqual(u.Addresses.Order());
    foreach(string host in Hosts){
     var hd=replies.FirstOrDefault(r=>r.Host==host&&r.Type==1&&r.Transport.StartsWith("DoH"));
     var hu=replies.FirstOrDefault(r=>r.Host==host&&r.Type==1&&r.Transport=="UDP");
     var ht=replies.FirstOrDefault(r=>r.Host==host&&r.Type==1&&r.Transport=="TCP");
     bool tlsP=hu!=null&&hu.Code=="DNS_OK"&&hu.Addresses!=null&&hu.Addresses.Length>0&&hu.Addresses.All(AddressPolicy.ProtectedDestination)&&(await Tls(hu.Addresses[0],host,ct)).StartsWith("TLS_OK");
     pValid&=tlsP&&ht!=null&&ht.Code=="DNS_OK"&&hu.Addresses!=null&&ht.Addresses!=null&&hu.Addresses.Order().SequenceEqual(ht.Addresses.Order());
     same&=hd!=null&&hu!=null&&hd.Addresses!=null&&hu.Addresses!=null&&hd.Addresses.Order().SequenceEqual(hu.Addresses.Order());
    }
    if(dValid&&!same)pValid=false;
    if(pValid&&!dValid){
     // AG-P1-14: Populate TargetAnswers from validated UDP/TCP answers when DoH failed in explicit Plain DNS mode.
     targetA=u!=null&&u.Addresses!=null?u.Addresses:Array.Empty<string>();
     foreach(string host in Hosts){
      var hu=replies.FirstOrDefault(r=>r.Host==host&&r.Type==1&&r.Transport=="UDP");
      targetAnswers[host]=hu!=null&&hu.Addresses!=null?hu.Addresses:Array.Empty<string>();
     }
    }
    plainAssessment=dValid&&!same?"DNS_UNEXPECTED_ANSWER: UDP/TCP differ from pinned encrypted DoH; possible DNS interception/TUN":pValid?"Plaintext probes validated (diagnostic mode only)":"Plaintext validation failed";
   }

   ct.ThrowIfCancellationRequested();
   return new Candidate{Server=ip,DohValidated=dValid,PlainValidated=pValid,TargetTlsFailed=targetTlsFailed,TargetA=targetA,TargetAAAA=targetAAAA,TargetAnswers=targetAnswers,TargetAnswersV6=targetAnswersV6,TargetValidatedA=targetValidatedA,TargetTls=targetTls,DohTls=dt,DohTlsV6=dt6,PlainTls=pt,Ipv6Status=ipv6Status,Probes=replies,PlainAssessment=plainAssessment};
   } finally {
    owner.Cancel();
    // Every started host/IPv6 task remains owned even when an earlier sibling faults.
    try{await Task.WhenAll(owned);}catch{ /* Preserve the original result/fault after observing all siblings. */ }
   }
  }
  public static async Task<Candidate[]> NetworkCandidates(string[] servers=null,string template=null,bool includePlain=false,CancellationToken ct=default) {
   string[] targetServers=servers!=null&&servers.Length>0?servers:Servers;
   // One read-only worker for the whole preflight instead of one process per DNS/TLS query.
   using var session=NetworkLifetime.OpenSession();
   var results=await Task.WhenAll(targetServers.Select(ip=>CheckCandidate(ip,template,includePlain,ct)));
   ct.ThrowIfCancellationRequested();return results;
  }
  internal static string SummarizeIpv6(Candidate[] candidates,bool hostIpv6Active) {
   var list=candidates??Array.Empty<Candidate>();
   var v6Addrs=list.SelectMany(c=>(c.TargetAAAA??Array.Empty<string>()).Concat(c.TargetAnswersV6!=null?c.TargetAnswersV6.Values.SelectMany(v=>v??Array.Empty<string>()):Array.Empty<string>())).Where(s=>!string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
   if(v6Addrs.Length==0){
    return "DNS_NODATA: No AAAA records returned by resolver; dual-stack clients fall back to validated IPv4 path.";
   }
   bool anyBogus=list.Any(c=>(c.DohTlsV6??"").StartsWith("DNS_UNEXPECTED_ANSWER",StringComparison.Ordinal)||(c.Ipv6Status??"").Contains("non-public",StringComparison.OrdinalIgnoreCase));
   if(anyBogus){
    return "IPV6_BOGUS_ANSWER: Resolver returned non-public or bogus AAAA records ("+string.Join(", ",v6Addrs.Take(4))+").";
   }
   bool anyV6TlsOk=list.Any(c=>(c.DohTlsV6??"").StartsWith("TLS_OK",StringComparison.Ordinal));
   if(anyV6TlsOk){
    return "DUAL_STACK_ACTIVE: Resolver returned AAAA records ("+string.Join(", ",v6Addrs.Take(4))+") and IPv6 TLS handshake succeeded.";
   }
   string sampleErr=list.Select(c=>c.DohTlsV6).FirstOrDefault(s=>!string.IsNullOrWhiteSpace(s)&&!s.StartsWith("Not tested",StringComparison.Ordinal))??"HTTPS_TCP_FAILURE";
   if(hostIpv6Active){
    return "IPV6_TARGET_TLS_FAILURE: Resolver returned AAAA records ("+string.Join(", ",v6Addrs.Take(4))+"), host IPv6 is active, and IPv6 TLS failed ("+sampleErr+").";
   }
   return "IPV6_UNREACHABLE_FALLBACK_IPV4: Resolver returned AAAA records ("+string.Join(", ",v6Addrs.Take(4))+"), but host IPv6 is inactive/unreachable ("+sampleErr+"); clients fall back to validated IPv4.";
  }
  public static async Task<object> Network(string[] servers=null,string template=null,bool includePlain=false) {
   var candidates=await NetworkCandidates(servers,template,includePlain);
   string ipv6Report=SummarizeIpv6(candidates,HasActiveIpv6Connectivity());
   return new {Version=AppInfo.Version,TimestampUtc=DateTime.UtcNow,Resolver=!string.IsNullOrWhiteSpace(template)?template:DefaultTemplate,Target,Protocol="RFC8484 HTTP/2 with default TLS validation",Candidates=candidates,Ipv6=ipv6Report,Application="AUTH_REQUIRED_FOR_E2E_TEST",Trust="Provider can route selected TLS through its SNI proxy; deployed infrastructure not independently audited"};
  }
  internal static async Task<(ProcessStartInfo Info,Action Verify)> PrepareReaderLaunch(string[] servers,string template,string profileName,string[] targets,string nonce) {
   if(IsAdmin())throw new InvalidOperationException("READ_SESSION_ADMIN_FORBIDDEN");
   if(!IsKnownScope(targets)||!System.Text.RegularExpressions.Regex.IsMatch(nonce,"^[a-f0-9]{32}$"))throw new ArgumentException("READ_SESSION_SCOPE_INVALID");
   var staged=await Task.Run(()=>ScriptStore.Prepare(false));ScriptStore.Verify(staged);
   var info=SystemModulesOnly(new ProcessStartInfo(PowerShell){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8});
   foreach(string a in new[]{"-NoProfile","-NonInteractive","-ExecutionPolicy","Bypass","-File",staged.Script("Engine.ps1"),"-Action","prepare","-ReadOnlySession","-ReadSessionId",nonce,"-Targets",string.Join(",",targets)})info.ArgumentList.Add(a);
   if(servers?.Length>0){info.ArgumentList.Add("-Servers");info.ArgumentList.Add(string.Join(",",servers));}
   if(!string.IsNullOrWhiteSpace(template)){info.ArgumentList.Add("-Template");info.ArgumentList.Add(template);}
   if(!string.IsNullOrWhiteSpace(profileName)){info.ArgumentList.Add("-ProfileName");info.ArgumentList.Add(profileName);}
   return(info,()=>ScriptStore.Verify(staged));
  }
  public static async Task<(int Code,string Output)> Engine(string action,bool trust=false,bool plain=false,string[] servers=null,string template=null,string profileName=null,CancellationToken cancellationToken=default,TimeSpan? deadline=null,bool repair=false,string expectedRevision=null,string[] targetScope=null,long? expectedUntilMs=null,long? notAfterMs=null,string expectedRouteContext=null,string[] expectedRouteDestinations=null,ConflictActionOptions conflictOptions=null) {
   bool mutating=action=="enable"||action=="restore"||action=="resolve-conflicts"||action=="rollback-conflicts"||KillSwitchActions.Contains(action);
   if(mutating&&!ReceiptHold.Admitted)return(1,"{\"Code\":\"DURABLE_ADMISSION_FAILED\"}");
   if(FirewallNative.Knows(action)){var quick=await FirewallNative.TryAsync(action,cancellationToken);if(quick!=null)return quick.Value;}
   TimeSpan limit=deadline??Deadline(action);
   cancellationToken.ThrowIfCancellationRequested();
   ScriptStore.Prepared prepared;
   try{bool admin=IsAdmin();prepared=await Task.Run(()=>ScriptStore.Prepare(admin));ScriptStore.Verify(prepared);}
   catch(Exception ex){return(1,JsonSerializer.Serialize(new{State="Failed (restorable)",Code=ex.Message.StartsWith("SCRIPT_TAMPERED")?"SCRIPT_TAMPERED":"SCRIPT_STORE_FAILED",Detail=ex.Message},JsonOptions));}
   var info=SystemModulesOnly(new ProcessStartInfo(PowerShell){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8});
   // -WriterVersion: the engine stamps it into the journal, so an older program can tell that a newer one wrote the bridge.
   // -EngineService: the engine asks this process for its read-only network work (preflight, Windows resolver
   // answers, route context) over the two pipes above instead of starting this exe again for every question.
   foreach(string a in new[]{"-NoProfile","-NonInteractive","-ExecutionPolicy","Bypass","-File",prepared.Script("Engine.ps1"),"-Action",action,"-ExePath",prepared.ExePath,"-WriterVersion",AppInfo.Version,"-EngineService"})info.ArgumentList.Add(a);
   if(trust)info.ArgumentList.Add("-TrustProxy");if(plain)info.ArgumentList.Add("-Plain");if(repair&&action=="enable")info.ArgumentList.Add("-Repair");
   if(((action=="restore"||action=="enable")&&KillSwitchEnabled)||action=="killswitch-on"||action=="killswitch-lock"||action=="killswitch-shield"){
    info.ArgumentList.Add("-KillSwitch");
    string ksPaths=string.Join("|",ClaudeGuard.DiscoverClaudeExecutables());
    if(!string.IsNullOrEmpty(ksPaths)){info.ArgumentList.Add("-KillSwitchPaths");info.ArgumentList.Add(ksPaths);}
   }
   if(conflictOptions!=null&&(action=="resolve-conflicts"||action=="rollback-conflicts")){
    if(conflictOptions.Stale)info.ArgumentList.Add("-ResolveStale");
    if(conflictOptions.Nrpt)info.ArgumentList.Add("-ResolveNrpt");
    if(conflictOptions.Hosts)info.ArgumentList.Add("-ResolveHosts");
    if(conflictOptions.Doh)info.ArgumentList.Add("-ResolveDoh");
    if(conflictOptions.Firewall)info.ArgumentList.Add("-ResolveFirewall");
    if(conflictOptions.AltHosts)info.ArgumentList.Add("-AltHosts");
    if(conflictOptions.PermanentCleanup)info.ArgumentList.Add("-PermanentCleanup");
   }
   // Targets and the default profile are handed to the engine from the one catalog; the engine holds no copy of its own.
   if(targetScope!=null&&!IsKnownScope(targetScope))throw new ArgumentException("Unsupported native scope");
   info.ArgumentList.Add("-Targets");info.ArgumentList.Add(string.Join(",",targetScope??Targets));
   if((servers==null||servers.Length==0)&&string.IsNullOrWhiteSpace(template))servers=Servers;
   if(string.IsNullOrWhiteSpace(template))template=DefaultTemplate;
   if(servers!=null&&servers.Length>0){info.ArgumentList.Add("-Servers");info.ArgumentList.Add(string.Join(",",servers));}
   info.ArgumentList.Add("-Template");info.ArgumentList.Add(template);
   if(!string.IsNullOrWhiteSpace(profileName)){info.ArgumentList.Add("-ProfileName");info.ArgumentList.Add(profileName);}
   if(action=="enable"&&!string.IsNullOrEmpty(ServiceDns.Spec)){if(!ServiceDns.ValidSpec(ServiceDns.Spec))throw new ArgumentException("Invalid service DNS");info.ArgumentList.Add("-ServerOverrides");info.ArgumentList.Add(ServiceDns.Spec);}
   if(expectedRevision!=null){if(!System.Text.RegularExpressions.Regex.IsMatch(expectedRevision,"^[A-F0-9]{64}$")||expectedUntilMs==null)throw new ArgumentException("Invalid prepared native revision/window");info.ArgumentList.Add("-ExpectedRevision");info.ArgumentList.Add(expectedRevision);info.ArgumentList.Add("-ExpectedUntilMs");info.ArgumentList.Add(expectedUntilMs.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));}
   if(notAfterMs!=null){info.ArgumentList.Add("-NotAfterMs");info.ArgumentList.Add(notAfterMs.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));}
   if(expectedRevision!=null&&expectedRouteContext!=null){if(!System.Text.RegularExpressions.Regex.IsMatch(expectedRouteContext,"^[A-F0-9]{64}$"))throw new ArgumentException("Invalid prepared route context");info.ArgumentList.Add("-ExpectedRouteContext");info.ArgumentList.Add(expectedRouteContext);}
   if(expectedRouteDestinations!=null){info.ArgumentList.Add("-ExpectedRouteDestinations");info.ArgumentList.Add(PreparedRouteArgument(expectedRevision,expectedRouteContext,expectedRouteDestinations));}
   var launch=StartEngineProcess(info);
   if(launch.Process==null)return(1,launch.Failure);
   using(var p=launch.Process){
    PerfLog.ChildStarted(p);
    var stdout=p.StandardOutput.ReadToEndAsync();
    // Started before the first answer can be asked for: the channel drains stderr from here on.
    using var channel=new EngineChannel.Attached(p);
    using(var cts=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)){
     cts.CancelAfter(limit);
     try{
      await p.WaitForExitAsync(cts.Token);
      string output=await stdout;string err=channel.Errors;
      if(mutating)return MutationEngineResult(action,p.ExitCode,output,err);
      if(string.IsNullOrWhiteSpace(output))output=JsonSerializer.Serialize(new{State="Failed (restorable)",Code="ENGINE_ERROR",Detail=err},JsonOptions);
      return(p.ExitCode,output);
     }catch(OperationCanceledException){
      bool terminal=await Recovery.TerminateChild(p);
      if(!terminal)ReceiptHold.Uncertain=true;
      // The caller cancelled (window closed / operation replaced): that is not a Windows timeout and must never read as "WMI does not answer".
      if(cancellationToken.IsCancellationRequested)throw;
      return(1460,JsonSerializer.Serialize(new{State="Failed (restorable)",Code=terminal?"ENGINE_TIMEOUT":"ENGINE_TERMINATION_UNCONFIRMED",Detail=terminal?"Engine deadline elapsed; terminal exit confirmed":"Engine deadline elapsed; terminal exit is unconfirmed. Durable uncertainty retained."},JsonOptions));
     }
    }
   }
  }
  internal static (Process Process,string Failure) StartEngineProcess(ProcessStartInfo info) {
   static string Failure(string detail)=>JsonSerializer.Serialize(new{State="Not changed",Code="ENGINE_START_FAILED",Detail=detail},JsonOptions);
   try {
    var process=Process.Start(info);
    return process==null?(null,Failure("Could not start PowerShell process")):(process,null);
   }catch(System.ComponentModel.Win32Exception ex){return(null,Failure(ex.Message));}
  }
  internal static (int Code,string Output) MutationEngineResult(string action,int exitCode,string output,string error) {
   try {
    if(!string.IsNullOrWhiteSpace(output)){
     using var doc=JsonDocument.Parse(output);
     var root=doc.RootElement;
     if(root.ValueKind==JsonValueKind.Object&&
      ((root.TryGetProperty("State",out var state)&&state.ValueKind==JsonValueKind.String)||
       (action=="restore"&&root.TryGetProperty("Result",out var result)&&result.ValueKind==JsonValueKind.String)))return(exitCode,output);
    }
   }catch(JsonException){}
   static string Bounded(string text)=>text==null?null:text[..Math.Min(text.Length,2048)];
   return(exitCode==0?1:exitCode,JsonSerializer.Serialize(new{State="Failed (restorable)",Code="ENGINE_ERROR",
    Reason="INVALID_ENGINE_RESPONSE",EngineExitCode=exitCode,EngineOutput=Bounded(output),Detail=Bounded(error)},JsonOptions));
  }
  // Already running with admin rights: children inherit them, so Windows is never asked again.
  internal static string ElevationVerb=>IsAdmin()?"":"runas";
  static readonly Lazy<bool> admin=new(()=>new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator));   // a running program never gains or loses them
  internal static bool IsAdmin()=>admin.Value;
  static partial void OverrideMutationReceiptForTests(string id,ref bool handled,ref string path);
  static string MutationReceipt(string id){bool handled=false;string path=null;OverrideMutationReceiptForTests(id,ref handled,ref path);return handled?path:Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),AppIdentity.StorageName,"operation-"+id+".json");}
  internal static string MutationReceiptPath(string id)=>MutationReceipt(id);
  // `started` runs right after Windows created the elevated process, i.e. after the user confirmed the UAC prompt (the window says what is happening now).
  // The command line of the elevated child. --not-after-ms is the moment this window stops waiting: a UAC prompt left open can still be
  // approved later, and the child then refuses (ELEVATION_EXPIRED) instead of changing Windows unobserved.
  static string PreparedRouteArgument(string revision,string route,string[] destinations) {
   var addresses=RouteContext.CanonicalAddresses(destinations);
   if(string.IsNullOrEmpty(revision)||string.IsNullOrEmpty(route)||addresses==null||addresses.Any(a=>!PublicIp(a)))throw new ArgumentException("Invalid prepared route destinations");
   return string.Join(",",addresses);
  }
  internal static string QuoteWin32Arg(string value,bool alwaysQuote=true) {
   if(string.IsNullOrEmpty(value))return "\"\"";
   if(!alwaysQuote&&!value.Any(c=>char.IsWhiteSpace(c)||c=='"'||c=='\\'))return value;
   var sb=new StringBuilder("\"");
   int backslashes=0;
   foreach(char c in value) {
    if(c=='\\'){backslashes++;}
    else if(c=='"'){sb.Append('\\',backslashes*2+1);sb.Append('"');backslashes=0;}
    else{if(backslashes>0){sb.Append('\\',backslashes);backslashes=0;}sb.Append(c);}
   }
   if(backslashes>0)sb.Append('\\',backslashes*2);
   sb.Append('"');
   return sb.ToString();
  }
  internal static string ElevatedArguments(string action,bool trust,bool plain,string[] servers,string template,string profileName,bool repair,string expectedRevision,long? expectedUntilMs,string operationId,DateTimeOffset notAfter,string expectedRouteContext=null,string[] expectedRouteDestinations=null,ConflictActionOptions conflictOptions=null) {
   if(servers!=null&&servers.Any(s=>string.IsNullOrEmpty(s)||s.Contains('"')||s.Any(char.IsControl)||s.Any(char.IsWhiteSpace)))throw new ArgumentException("Invalid server argument");
   if(template!=null&&(template.Contains('"')||template.Any(char.IsControl)))throw new ArgumentException("Invalid template argument");
   if(profileName!=null&&(profileName.Contains('"')||profileName.Any(char.IsControl)))throw new ArgumentException("Invalid profile argument");
   if(expectedRouteContext!=null&&(expectedRouteContext.Contains('"')||expectedRouteContext.Any(char.IsControl)))throw new ArgumentException("Invalid route context argument");
   string srvArg=servers!=null&&servers.Length>0?" --servers "+string.Join(",",servers):"";
   string tmplArg=!string.IsNullOrWhiteSpace(template)?" --template "+QuoteWin32Arg(template):"";
   string profArg=!string.IsNullOrWhiteSpace(profileName)?" --profile "+QuoteWin32Arg(profileName):"";
   if(!ServiceDns.ValidSpec(ServiceDns.Spec))throw new ArgumentException("Invalid service DNS");
   if(action=="enable"&&!string.IsNullOrEmpty(ServiceDns.Spec))profArg+=" --service-dns "+ServiceDns.Spec;
   string conflictArgs=conflictOptions==null?"":
    (conflictOptions.Stale?" --resolve-stale":"")+(conflictOptions.Nrpt?" --resolve-nrpt":"")+(conflictOptions.Hosts?" --resolve-hosts":"")+
    (conflictOptions.Doh?" --resolve-doh":"")+(conflictOptions.Firewall?" --resolve-firewall":"")+(conflictOptions.AltHosts?" --alt-hosts":"")+(conflictOptions.PermanentCleanup?" --permanent-cleanup":"");
   return "--"+action+(trust?" --trust-proxy":"")+(plain?" --plain":"")+(repair&&action=="enable"?" --repair":"")+((action=="restore"||action=="enable")?(KillSwitchEnabled?" --killswitch":" --no-killswitch"):"")+conflictArgs+(Gemini?" --gemini":"")+(Google?" --browser":"")+(EffectiveCore?"":" --no-core")+srvArg+tmplArg+profArg+
    (expectedRevision!=null?" --prepared-revision "+expectedRevision+" --prepared-until-ms "+expectedUntilMs.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)+(expectedRouteContext!=null?" --route-expected "+expectedRouteContext:""):"")+" --operation-id "+operationId+
    " --not-after-ms "+notAfter.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture)+
    (expectedRouteDestinations==null?"":" --route-destinations "+PreparedRouteArgument(expectedRevision,expectedRouteContext,expectedRouteDestinations));
  }
  static partial void BeforeElevationSpawnForTests();
  internal static string EnableAdmission(string action,string inheritedId=null,long? inheritedNotAfterMs=null) {
   if(action!="enable"&&action!="resolve-conflicts"&&action!="rollback-conflicts")return null;
   var pending=PendingElevation.InspectPrior(inheritedId,action,inheritedNotAfterMs);
   return pending==PendingElevation.State.Busy?"OPERATION_IN_PROGRESS":pending==PendingElevation.State.Unresolved?"PREVIOUS_CHILD_OR_RECOVERY_UNCONFIRMED":null;
  }
  // Blocks Claude in Windows Firewall. Under "Start with admin rights" this window is already elevated, so no UAC prompt appears.
  public static Task<(int Code,string Output)> LockClaudeAsync(CancellationToken cancellationToken=default)=>Elevate("killswitch-lock",cancellationToken:cancellationToken);
  public static async Task<(int Code,string Output)> Elevate(string action,bool trust=false,bool plain=false,string[] servers=null,string template=null,string profileName=null,CancellationToken cancellationToken=default,bool repair=false,Action started=null,string expectedRevision=null,long? expectedUntilMs=null,long? requestedNotAfterMs=null,string expectedRouteContext=null,string[] expectedRouteDestinations=null,ConflictActionOptions conflictOptions=null) {
   cancellationToken.ThrowIfCancellationRequested();
   string admission=EnableAdmission(action);
   if(admission!=null)return(1,JsonSerializer.Serialize(new{State="Not changed",Code=admission},JsonOptions));
   if(expectedRevision!=null&&(!System.Text.RegularExpressions.Regex.IsMatch(expectedRevision,"^[A-F0-9]{64}$")||expectedUntilMs==null))throw new ArgumentException("Invalid prepared native revision/window");
   // With admin rights already here, the firewall steps need no second process.
   if(FirewallNative.Knows(action)){var quick=await FirewallNative.TryAsync(action,cancellationToken);if(quick!=null)return quick.Value;}
   string id=Guid.NewGuid().ToString("N");var notAfter=DateTimeOffset.UtcNow.Add(ElevationWait(action));
   if(requestedNotAfterMs!=null&&requestedNotAfterMs.Value<notAfter.ToUnixTimeMilliseconds())notAfter=DateTimeOffset.FromUnixTimeMilliseconds(requestedNotAfterMs.Value);
   if(DateTimeOffset.UtcNow>=notAfter)return(1,"{\"Code\":\"ELEVATION_EXPIRED\"}");
   var info=new ProcessStartInfo(Environment.ProcessPath){UseShellExecute=true,Verb=ElevationVerb,WindowStyle=ProcessWindowStyle.Hidden,
    Arguments=ElevatedArguments(action,trust,plain,servers,template,profileName,repair,expectedRevision,expectedUntilMs,id,notAfter,expectedRouteContext,expectedRouteDestinations,conflictOptions)};
   try {
    cancellationToken.ThrowIfCancellationRequested();
    // Marked before the UAC prompt, cleared only when the outcome is known: a restart of this window still knows about an unfinished child.
    try{PendingElevation.Mark(id,action,notAfter);}catch(Exception ex){return(1,JsonSerializer.Serialize(new{State="Not changed",Code="DURABLE_ADMISSION_FAILED",Detail=ex.Message},JsonOptions));}
    BeforeElevationSpawnForTests();
    if(cancellationToken.IsCancellationRequested){PendingElevation.Clear(id);cancellationToken.ThrowIfCancellationRequested();}
    Process p;
    try{p=await Task.Run(()=>Process.Start(info));}
    catch(System.ComponentModel.Win32Exception ex) when(ex.NativeErrorCode!=1223){
     PendingElevation.Clear(id);
     return(1,JsonSerializer.Serialize(new{State="Not changed",Code="ELEVATION_START_FAILED",NativeError=ex.NativeErrorCode},JsonOptions));
    }
    PerfLog.ChildStarted(p);
    try{
     if(p!=null)Recovery.TrackChild(p);
     if(p!=null)started?.Invoke();
     if(p==null){
      if(!File.Exists(MutationReceipt(id)))PendingElevation.Clear(id);
      return(1,JsonSerializer.Serialize(new{State="Failed (restorable)",Code="NO_MATCHING_OPERATION_RECEIPT",OperationId=id,ReceiptState="CHILD_HANDLE_UNAVAILABLE"},JsonOptions));
     }
     using(var cts=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)){
      cts.CancelAfter(ElevationWait(action));
      try{
       await p.WaitForExitAsync(cts.Token);
      }catch(OperationCanceledException){
       // A non-elevated parent cannot terminate an elevated child; it may still be finishing. Never claim otherwise.
       return(1460,JsonSerializer.Serialize(new{State="Failed (restorable)",Code="ELEVATION_TIMEOUT",Note="Waiting deadline ("+(int)ElevationWait(action).TotalSeconds+"s) elapsed; the elevated operation may still be running. Re-check status."},JsonOptions));
      }
     }
     int childExit=p.ExitCode;
     // This code is emitted only by this executable before it can launch an engine.
     // The parent has just observed its exact child exit, even if the receipt store was unavailable.
     if(childExit==MutationAdmissionRejectedExit&&(action=="enable"||action=="restore"||action=="resolve-conflicts"||action=="rollback-conflicts"||KillSwitchActions.Contains(action))){
      PendingElevation.Clear(id);
      return(1,JsonSerializer.Serialize(new{State="Not changed",Code="DURABLE_ADMISSION_FAILED",OperationId=id},JsonOptions));
     }
     string receiptState="IDENTITY_OR_EXIT_MISMATCH";
     try {
      string output=File.ReadAllText(MutationReceipt(id));
      using(var doc=JsonDocument.Parse(output)){
       if(PendingElevation.Terminal(doc.RootElement,id,action)&&doc.RootElement.GetProperty("ExitCode").GetInt32()==childExit)
        {PendingElevation.Clear(id);return(childExit,output);}
       if(doc.RootElement.ValueKind==JsonValueKind.Object&&doc.RootElement.TryGetProperty("Status",out var status)&&status.ValueKind==JsonValueKind.String&&status.GetString()=="Started")
        receiptState="STARTED_ONLY";
      }
     }catch(FileNotFoundException){receiptState="MISSING";}
     catch(DirectoryNotFoundException){receiptState="MISSING";}
     catch(JsonException){receiptState="INVALID_JSON";}
     catch(UnauthorizedAccessException){receiptState="ACCESS_DENIED";}
     catch(IOException){receiptState="READ_FAILED";}
     return(childExit==0?1:childExit,JsonSerializer.Serialize(new{State="Failed (restorable)",Code="NO_MATCHING_OPERATION_RECEIPT",
      OperationId=id,ReceiptState=receiptState,ChildExitCode=childExit,Note="Check actual status; this action's result is unknown"},JsonOptions));
    }finally{Recovery.ReleaseCompletedChildren();}
   }catch(System.ComponentModel.Win32Exception ex) when(ex.NativeErrorCode==1223){PendingElevation.Clear(id);return(1223,JsonSerializer.Serialize(new{State="Operation cancelled",Code="UAC_CANCELLED",Note="No elevated operation was started"},JsonOptions));}
  }
  public static string Receipt=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),AppIdentity.StorageName,"last-operation.json");
  static void SaveReport(string output) {Directory.CreateDirectory(Path.GetDirectoryName(Receipt));if(output.Length<=262144)File.WriteAllText(Receipt,output,new UTF8Encoding(false));}
  // Never reuse an engine or shell exit code for this pre-engine IPC result.
  internal const int MutationAdmissionRejectedExit=0x41474401;
  static string SaveMutation(string output,string id,int code) {
   if(!Guid.TryParseExact(id,"N",out _))throw new ArgumentException("Invalid operation ID");
   var data=JsonSerializer.Deserialize<Dictionary<string,JsonElement>>(output);data["OperationId"]=JsonSerializer.SerializeToElement(id);data["ExitCode"]=JsonSerializer.SerializeToElement(code);data["Action"]=JsonSerializer.SerializeToElement(ReceiptHold.Action);data["Quiescent"]=JsonSerializer.SerializeToElement(true);string text=JsonSerializer.Serialize(data,JsonOptions);
   string file=MutationReceipt(id);string directory=Path.GetDirectoryName(file);
   if(!Directory.Exists(directory))throw new IOException("Protected journal directory not initialized; operation receipt unavailable");
   if(!ReceiptHold.TryFinish(id,text))throw new IOException("No admitted operation receipt");
   PendingElevation.Clear(id);
   // A parent under another account can still need this receipt. Age/count does not prove acknowledgement;
   // retain terminal metadata rather than turn an unacknowledged operation into a missing-receipt latch.
   return text;
  }
  internal static async Task<(int Code,string Output)> RunAdmittedAdminMutationAsync(string action,bool trustProxy,bool plain,string[] servers,string template,string profileName,CancellationToken cancellationToken,bool repair=false,ConflictActionOptions conflictOptions=null,string expectedRevision=null,long? expectedUntilMs=null) {
   string id=Guid.NewGuid().ToString("N");
   DateTimeOffset deadline=DateTimeOffset.UtcNow.Add(ElevationWait(action));
   string admission=EnableAdmission(action,id,deadline.ToUnixTimeMilliseconds());
   if(admission!=null){
    string refusal=JsonSerializer.Serialize(new{State="Not changed",Code=admission},JsonOptions);
    try{PendingElevation.EnsureMarked(id,action,deadline);ReceiptHold.Begin(id,action);refusal=SaveMutation(refusal,id,1);}
    catch(Exception ex){ReceiptHold.ReleaseUncertain(id);return(MutationAdmissionRejectedExit,JsonSerializer.Serialize(new{State="Not changed",Code="DURABLE_ADMISSION_FAILED",Detail=ex.Message},JsonOptions));}
    return(1,refusal);
   }
   try{PendingElevation.EnsureMarked(id,action,deadline);ReceiptHold.Begin(id,action);}
   catch(Exception ex){ReceiptHold.ReleaseUncertain(id);return(MutationAdmissionRejectedExit,JsonSerializer.Serialize(new{State="Not changed",Code="DURABLE_ADMISSION_FAILED",Detail=ex.Message},JsonOptions));}
   try {
    var result=await Engine(action,trustProxy,plain,servers,template,profileName,cancellationToken,null,repair,expectedRevision,expectedUntilMs:expectedUntilMs,notAfterMs:deadline.ToUnixTimeMilliseconds(),conflictOptions:conflictOptions).ConfigureAwait(false);
    if(action=="restore"&&result.Code==1460)result=(1,Recovery.UnconfirmedJson("ENGINE_TIMEOUT",Recovery.ReadJournal()));
    if(result.Code==MutationAdmissionRejectedExit)result=(1,result.Output);
    string output=SaveMutation(result.Output,id,result.Code);
    return(result.Code,output);
   }catch(OperationCanceledException) {
    // AG-P0-08: Never leak static ReceiptHold.held when cancelled or faulted.
    if(!ReceiptHold.Uncertain){
     try{SaveMutation(JsonSerializer.Serialize(new{State="Not changed",Code="UAC_CANCELLED"},JsonOptions),id,1);}
     catch{ReceiptHold.ReleaseUncertain(id);}
    }else{ReceiptHold.ReleaseUncertain(id);}
    throw;
   }catch(Exception) {
    ReceiptHold.ReleaseUncertain(id);
    throw;
   }
  }
  // Built from the embedded, versioned profiles.json (ids, P-slots and aliases all resolve to the same pinned servers + DoH template).
  public static readonly Dictionary<string,(string[] Servers,string Template)> KnownProfiles=BuildKnownProfiles();
  static Dictionary<string,(string[] Servers,string Template)> BuildKnownProfiles() {
   var map=new Dictionary<string,(string[],string)>(StringComparer.OrdinalIgnoreCase);
   foreach(var p in ProfileCatalog.BuiltIn.Profiles) {
    var value=(p.Servers,p.Template);
    map[p.Id]=value;if(!string.IsNullOrEmpty(p.Slot))map[p.Slot]=value;
    foreach(string alias in p.Aliases??new string[0])map[alias]=value;
   }
   return map;
  }
  public static void ValidateCliArgs(string[] args) {
   if(args==null||args.Length==0)return;
   if(args.Any(a=>a.StartsWith("--prepared-",StringComparison.OrdinalIgnoreCase))) {
    int revision=Array.IndexOf(args,"--prepared-revision"),until=Array.IndexOf(args,"--prepared-until-ms");
    if(revision<0||until<0||revision+1>=args.Length||until+1>=args.Length||args.Count(a=>a.StartsWith("--prepared-",StringComparison.OrdinalIgnoreCase))!=2||
     !System.Text.RegularExpressions.Regex.IsMatch(args[revision+1],"^[A-F0-9]{64}$")||!long.TryParse(args[until+1],out _)||
     args.Count(a=>a=="--enable"||a=="--restore"||a=="--resolve-conflicts"||a=="--rollback-conflicts")!=1)throw new ArgumentException("Prepared native mutation requires canonical revision and expiry");
    var allowed=new[]{"--enable","--restore","--resolve-conflicts","--rollback-conflicts","--resolve-stale","--resolve-nrpt","--resolve-hosts","--resolve-doh","--resolve-firewall","--alt-hosts","--permanent-cleanup","--trust-proxy","--plain","--repair","--servers","--template","--profile","--operation-id","--prepared-revision","--prepared-until-ms","--not-after-ms","--route-expected","--route-destinations","--service-dns"};
    for(int i=0;i<args.Length;i++) {
     if(!allowed.Contains(args[i],StringComparer.Ordinal))throw new ArgumentException("Prepared native helper cannot mix other commands");
     if(new[]{"--servers","--template","--profile","--operation-id","--prepared-revision","--prepared-until-ms","--not-after-ms","--route-expected","--route-destinations","--service-dns"}.Contains(args[i],StringComparer.Ordinal))i++;
    }
   }
   if(args.Any(a=>a.StartsWith("--assisted-",StringComparison.OrdinalIgnoreCase))) {
    var commands=new[]{"--assisted-connect","--assisted-native","--assisted-direct","--assisted-disable","--assisted-do-nothing","--assisted-observe","--assisted-inspect","--assisted-contract-test"};
    if(!commands.Contains(args[0],StringComparer.Ordinal)||args.Count(a=>a.StartsWith("--assisted-",StringComparison.OrdinalIgnoreCase))!=1)throw new ArgumentException("Assisted commands must be standalone with canonical spelling");
    if(args.Count(a=>a=="--profile")>1||args.Count(a=>a=="--trust-proxy")>1||args.Count(a=>a=="--repair")>1)throw new ArgumentException("Duplicate assisted option");
    for(int i=1;i<args.Length;i++) {
     if(args[i]=="--profile"&&i+1<args.Length&&!args[i+1].StartsWith("--",StringComparison.Ordinal)){i++;continue;}
     if(args[i]=="--trust-proxy"&&(args[0]=="--assisted-connect"||args[0]=="--assisted-native"))continue;
     if(args[i]=="--repair"&&args[0]=="--assisted-native")continue;
     throw new ArgumentException("Unsupported argument for assisted command");
    }
    if((args[0]=="--assisted-contract-test"||args[0]=="--assisted-do-nothing")&&args.Length!=1)throw new ArgumentException("Pure assisted command takes no options");
    return;
   }
   if(CatalogCli.IsCommand(args)){CatalogCli.Validate(args);return;}
   if(PatcherCli.IsCommand(args)){PatcherCli.Validate(args);return;}
   if(args.Any(a=>string.Equals(a,"--apply-update",StringComparison.OrdinalIgnoreCase))){
    if(args[0]!="--apply-update")throw new ArgumentException("--apply-update must be standalone");
    bool hasT=false,hasP=false,hasS=false;
    for(int ui=1;ui<args.Length;ui++){
     if(args[ui]=="--update-target"&&ui+1<args.Length){hasT=true;ui++;}
     else if(args[ui]=="--update-pid"&&ui+1<args.Length&&int.TryParse(args[ui+1],out int upid)&&upid>0){hasP=true;ui++;}
     else if(args[ui]=="--update-parent-start"&&ui+1<args.Length&&long.TryParse(args[ui+1],out long ust)&&ust>0){ui++;}
     else if(args[ui]=="--update-expected-sha"&&ui+1<args.Length&&System.Text.RegularExpressions.Regex.IsMatch(args[ui+1],"^[a-fA-F0-9]{64}$")){hasS=true;ui++;}
     else if(args[ui]=="--update-minimized"){}
     else throw new ArgumentException("Unsupported argument for --apply-update: "+args[ui]);
    }
    if(!hasT||!hasP||!hasS)throw new ArgumentException("--apply-update requires --update-target, --update-pid, and --update-expected-sha");
    return;
   }
   if(args.Any(a=>a.StartsWith("--scenario-",StringComparison.OrdinalIgnoreCase))) {
    bool standalone=args.Length==1&&(args[0]=="--scenario-contract-test"||args[0]=="--scenario-probe-system")||args.Length==2&&args[0]=="--scenario-probe-provider"&&!args[1].StartsWith("--",StringComparison.Ordinal);
    if(!standalone)throw new ArgumentException("Scenario probes must be standalone with canonical spelling");
    return;
   }
   if(args.Any(a=>a.StartsWith("--policy-",StringComparison.OrdinalIgnoreCase))) {
    bool standalone=args.Length==1&&(args[0]=="--policy-contract-test"||args[0]=="--policy-legacy-preview"||args[0]=="--policy-direct-preview")||args.Length==2&&args[0]=="--policy-dry-run"&&!args[1].StartsWith("--",StringComparison.Ordinal);
    if(!standalone)throw new ArgumentException("Policy preview commands must be used standalone with canonical spelling");
   }
   if(args.Contains("--help")||args.Contains("-h")||args.Contains("/?"))return;
   var knownFlags=new HashSet<string>(StringComparer.OrdinalIgnoreCase){
    "--network","--route-context","--plain","--trust-proxy","--integration","--port53","--doctor","--guard-check","--policy-legacy-preview","--policy-direct-preview",
    "--diagnose","--export-report","--enable","--restore","--resolve-conflicts","--rollback-conflicts","--resolve-stale","--resolve-nrpt","--resolve-hosts","--resolve-doh","--resolve-firewall","--alt-hosts","--permanent-cleanup","--status","--killswitch-on","--killswitch-off","--killswitch-lock","--killswitch-refresh","--killswitch-unlock","--killswitch-shield","--killswitch-vpnshield","--killswitch-unshield","--killswitch","--no-killswitch",
    "--autostart-status","--autostart-enable","--autostart-disable",
    "--benchmark","--no-history","--profiles-list","--verify-scripts","--version","--preflight","--codes-list","--repair","--minimized","--claude-cli","--cli","--desktop","--claude-desktop","--gemini-desktop","--gemini","--browser","--no-core"
#if TESTS
    ,"--block-test","--install-test","--games-test","--games-live","--route-look","--emergency-script","--self-test","--conflict-resolution-test","--policy-contract-test","--bench","--states","--ui-surfaces","--ui-stress","--en"
#endif
   };
#if TESTS
   if(args.Length==2&&(args[0]=="--emergency-script"||args[0]=="--games-live"))return;
#endif
   if(args.Length==4&&args[0]=="--tls-probe")return;
   var knownValuedFlags=new HashSet<string>(StringComparer.OrdinalIgnoreCase){
    "--servers","--template","--profile","--service-dns","--probe-domain","--export-icon","--bootstrap","--policy-dry-run","--prepared-revision","--prepared-until-ms","--not-after-ms","--route-expected","--route-destinations",
    "--attempts","--budget","--only","--bootstrap-resolvers","--export-scripts","--config-export","--config-import","--recovery-instructions","--post-update-cleanup"
#if TESTS
    ,"--ui-smoke","--dpi","--benchmark-synthetic","--connect-synthetic","--bootstrap-synthetic","--alternative-synthetic","--health-synthetic"
#endif
   };
   for(int i=0;i<args.Length;i++){
    string arg=args[i];
    if(arg=="--system-dns"||arg=="--system-dns-batch"){
     if(i+2>=args.Length||args[i+1].StartsWith("--")||args[i+2].StartsWith("--"))throw new ArgumentException("--system-dns requires domain and record type");
     i+=2;continue;
    }
    if(arg=="--operation-id"){
     if(i+1<args.Length&&!args[i+1].StartsWith("--"))i++;
     continue;
    }
    if(knownValuedFlags.Contains(arg)){
     if(i+1>=args.Length||args[i+1].StartsWith("--"))throw new ArgumentException("Missing value for "+arg+" argument.");
     i++;continue;
    }
    if(!knownFlags.Contains(arg))throw new ArgumentException("Unknown argument: "+arg);
   }
   if(args.Contains("--network")){
    var allowedInNetwork=new HashSet<string>(StringComparer.OrdinalIgnoreCase){
     "--network","--plain","--servers","--template","--profile","--operation-id","--claude-cli","--cli","--desktop","--claude-desktop","--gemini-desktop","--gemini","--browser","--no-core"
    };
    for(int i=0;i<args.Length;i++){
     string a=args[i];
     if(a.StartsWith("--")&&!allowedInNetwork.Contains(a))throw new ArgumentException("Unrecognized argument for --network: "+a);
     if(a=="--servers"||a=="--template"||a=="--profile")i++;
     else if(a=="--operation-id"&&i+1<args.Length&&!args[i+1].StartsWith("--"))i++;
    }
   }
  }
  public static (string[] Servers,string Template,bool Plain) ParseNetworkArgs(string[] args) {
   ValidateCliArgs(args);
   bool hasServers=args.Contains("--servers");
   bool hasTemplate=args.Contains("--template");
   bool hasProfile=args.Contains("--profile");
   bool plain=args.Contains("--plain");
   string[] profServers=null;
   string profTemplate=null;
   if(hasProfile){
    int pIdx=Array.IndexOf(args,"--profile");
    if(pIdx+1>=args.Length||args[pIdx+1].StartsWith("--"))throw new ArgumentException("Missing value for --profile argument.");
    string pName=args[pIdx+1].Trim().Trim('"', '\'');
    if(string.IsNullOrWhiteSpace(pName))throw new ArgumentException("Empty profile name provided to --profile.");
    if(!KnownProfiles.TryGetValue(pName,out var pInfo))throw new ArgumentException((ProfileCatalog.BuiltIn.FindRetired(pName)!=null?"Profile retired from the catalog: ":"Unknown profile: ")+pName);
    profServers=pInfo.Servers;profTemplate=pInfo.Template;
   }
   string[] servers=null;
   if(hasServers){
    int sIdx=Array.IndexOf(args,"--servers");
    if(sIdx+1>=args.Length||args[sIdx+1].StartsWith("--"))throw new ArgumentException("Missing value for --servers argument.");
    string raw=args[sIdx+1].Trim().Trim('"', '\'');
    if(string.IsNullOrWhiteSpace(raw))throw new ArgumentException("Empty server list provided to --servers.");
    string[] parts=raw.Split(new[]{',',';',' '},StringSplitOptions.RemoveEmptyEntries);
    if(parts.Length==0)throw new ArgumentException("Empty server list provided to --servers.");
    var list=new List<string>();
    foreach(var p in parts){
     string clean=p.Trim().Trim('[',']','"', '\'');
     if(!IPAddress.TryParse(clean,out var ip)||(ip.AddressFamily!=AddressFamily.InterNetwork&&ip.AddressFamily!=AddressFamily.InterNetworkV6))
      throw new ArgumentException("Invalid IP address in --servers: "+p);
     list.Add(ip.ToString());
    }
    servers=list.ToArray();
   }else if(hasProfile){
    servers=profServers;
   }
   string template=null;
   if(hasTemplate){
    int tIdx=Array.IndexOf(args,"--template");
    if(tIdx+1>=args.Length||args[tIdx+1].StartsWith("--"))throw new ArgumentException("Missing value for --template argument.");
    string raw=args[tIdx+1].Trim().Trim('"', '\'');
    if(string.IsNullOrWhiteSpace(raw))throw new ArgumentException("Empty template URL provided to --template.");
    if(!Uri.TryCreate(raw,UriKind.Absolute,out var uri)||uri.Scheme!=Uri.UriSchemeHttps)
     throw new ArgumentException("Invalid DoH template URL in --template. Must be an absolute https:// URL: "+raw);
    template=uri.AbsoluteUri;
   }else if(hasProfile){
    template=profTemplate;
   }
   return(servers,template,plain);
  }
  internal static (int Code,object Response)? RunAutostartCli(string[] args) {
   if(args.Contains("--autostart-status"))return(0,AutostartHelper.GetStatus());
   if(args.Contains("--autostart-enable")){bool ok=AutostartHelper.SetEnabled(true);return(ok?0:1,new{Success=ok,Action="Enable",Status=AutostartHelper.GetStatus()});}
   if(args.Contains("--autostart-disable")){bool ok=AutostartHelper.SetEnabled(false);return(ok?0:1,new{Success=ok,Action="Disable",Status=AutostartHelper.GetStatus()});}
   return null;
  }
  // Command lines that only the test build answers. The release build names them instead of the generic
  // "unknown command", so a gate log says exactly what is missing from the shipped program (S5).
  internal static readonly string[] TestStandCommands={"--uikit-boundary-contract-test","--ui-session-contract-test","--ui-seam-contract-test","--autostart-registry-contract-test","--autostart-registry-fixture","--startup-protocol-contract-test","--startup-process-contract-test","--startup-runner-parent-fixture","--elevated-ui-contract-test","--autostart-ui-contract-test","--trust-dependency-contract-test","--durable-path-contract-test","--recovery-ui-contract-test","--mutation-ui-contract-test","--diagnostic-ui-contract-test","--read-ui-contract-test","--browser-contract-test","--foundation-test","--self-test","--ui-smoke","--ui-stress","--ui-surfaces",
   "--prepare-reader-fixture","--prepare-reader-parent-fixture","--semantic-trust-test","--catalog-evidence-test",
   "--benchmark-coverage-test","--prepare-reader-test","--prepare-reader-live-test","--network-lifetime-test",
   "--route-contract-test","--transport-comparison-test","--legacy-admission-test","--legacy-expired-admission-test",
   "--assisted-contract-test","--scenario-contract-test","--policy-contract-test","--benchmark-synthetic",
   "--bootstrap-synthetic","--alternative-synthetic","--health-synthetic","--connect-synthetic","--catalog-contract-test","--all-contract-tests"};
  static bool IsTestStandCommand(string arg)=>Array.IndexOf(TestStandCommands,arg)>=0;
  [STAThread]public static int Main(string[] args) {
   // "Reopen as admin": the window that started this copy closes; take its place once it is gone.
   if(args.Length==2&&args[0]==AdminReopen.Flag){AdminReopen.WaitFor(args[1]);args=Array.Empty<string>();}
   // hidden elevated zapret helper (install / switch / test): no console, no window, no single-instance lock
   if(args.Length>1&&args[0]=="--zapret"){FileLog.Enabled=true;FileLog.Write("ZAPRET","INFO","elevated helper: "+string.Join(" ",args.Skip(2)));int zc=Zapret.RunElevated(args);FileLog.Write("ZAPRET",zc==0?"OK":"ERROR","elevated helper exit "+zc);return zc;}
#if !TESTS
   if(args.Length>0&&!(args.Length==1&&args[0]=="--minimized")&&args[0]!="--apply-update"&&!args.Contains("--post-update-cleanup"))AttachCommandLineConsole();
#endif
   Console.OutputEncoding=Encoding.UTF8;
   // diagnostics: print the winws2 command line AI DNS builds for a bundled strategy (or "all"); changes nothing
   if(args.Length>0&&args[0]=="--zapret-print"){
    try{var list=args.Length>1&&args[1]!="all"?new System.Collections.Generic.List<string>{args[1]}:Zapret.StrategyNames();
     foreach(var n in list)Console.WriteLine(n+"\t"+Zapret.BuildArgs(n,args.Length>2?args[2]:"ws-disorder",args.Length>3?args[3]:"off",Zapret.InstallDir,args.Length>4&&int.TryParse(args[4],out int zv)?zv:0));return 0;}
    catch(Exception ex){Console.Error.WriteLine(ex.Message);return 1;}
   }
   if(args.Length>0&&args[0]=="--patch-scan"){   // diagnostic: what the patcher detects (paths, versions, state), English
    L.En=true;
    foreach(var st in PatchScanner.Scan(new PatchScanOptions()))Console.WriteLine($"{st.TargetId}	{st.State}	v{st.Version}	{st.TargetPath}	{st.Message}");
    return 0;
   }
   if(args.Length>0&&args[0]=="--pub-check"){   // diagnostic: fetch + live-check public servers, print counts only (no links)
    var r=PublicNodes.RefreshAsync(null,System.Threading.CancellationToken.None).GetAwaiter().GetResult();
    Console.WriteLine($"fetched={r.fetched} tested={r.tested} udpSkipped={r.skippedUdp} alive={r.alive.Count} tls={r.alive.Count(n=>n.check=="tls")} error={r.error}");
    foreach(var kv in r.perSource)Console.WriteLine($"  source {kv.Key}: {kv.Value}");
    foreach(var n in r.alive.Take(10))Console.WriteLine($"  {n.ms,5} ms  {n.proto}+{n.security}  {n.check}  {n.source}");
    return 0;
   }
   if(args.Length>0&&args[0]=="--network-worker")return NetworkWorker.Run(args);
   if(args.Length>0&&args[0]=="--apply-update")return UpdateChecker.RunApplyUpdateCli(args);
#if !TESTS
   if(args.Length>0&&IsTestStandCommand(args[0])){Console.Error.WriteLine("TEST_STAND_NOT_IN_RELEASE: this program carries no test stand; --self-test and --ui-* run from the test build");return 3;}
   // S6: the experimental broker (D-3) is not part of the delivery either. Its commands are named, not ignored.
   if(args.Length>0&&args[0].StartsWith("--broker-",StringComparison.Ordinal)){Console.Error.WriteLine("BROKER_NOT_IN_RELEASE: the experimental broker is not part of the shipped program");return 3;}
#endif
#if TESTS
   if((args.Length==1||args.Length==2)&&args[0]=="--all-contract-tests")return OfflineTests.RunAllContractTests(args.Length==2?args[1]:null);
   if((args.Length==1||args.Length==2)&&args[0]=="--uikit-boundary-contract-test")return OfflineTests.RunUiKitBoundaryContracts(args.Length==2?args[1]:null);
   if((args.Length==1||args.Length==2)&&args[0]=="--ui-session-contract-test")return OfflineTests.RunUiSessionBoundaryContracts(args.Length==2?args[1]:null);
   if((args.Length==1||args.Length==2)&&args[0]=="--ui-seam-contract-test")return OfflineTests.RunUiSeamBoundaryContracts(args.Length==2?args[1]:null);
   if(args.Length>0&&new[]{"--autostart-enable","--autostart-disable","--autostart-status"}.Any(args.Contains)&&!AutostartHelper.ValidCliFixtureKey()){Console.Error.WriteLine("TEST_RUN_KEY_REQUIRED");return 3;}
   if(args.Length==2&&args[0]=="--autostart-registry-fixture")return OfflineTests.RunAutostartRegistryFixture(args[1]);
   if((args.Length==1||args.Length==2)&&args[0]=="--autostart-registry-contract-test")return OfflineTests.RunAutostartRegistryContracts(args.Length==2?args[1]:null);
   if((args.Length==1||args.Length==2)&&args[0]=="--startup-protocol-contract-test")return OfflineTests.RunStartupProtocolContracts(args.Length==2?args[1]:null);
   if((args.Length==1||args.Length==2)&&args[0]=="--startup-process-contract-test")return OfflineTests.RunStartupProcessContracts(args.Length==2?args[1]:null);
   if(args.Length==2&&args[0]=="--startup-runner-parent-fixture")return OfflineTests.StartupRunnerParentFixture(args[1]);
   if((args.Length==1||args.Length==2)&&args[0]=="--elevated-ui-contract-test")return OfflineTests.RunElevatedUiBoundaryContracts(args.Length==2?args[1]:null);
   if((args.Length==1||args.Length==2)&&args[0]=="--autostart-ui-contract-test")return OfflineTests.RunAutostartUiBoundaryContracts(args.Length==2?args[1]:null);
   if((args.Length==1||args.Length==2)&&args[0]=="--trust-dependency-contract-test")return OfflineTests.RunTrustDependencyContracts(args.Length==2?args[1]:null);
   if((args.Length==1||args.Length==2)&&args[0]=="--durable-path-contract-test")return OfflineTests.RunDurablePathBoundaryContracts(args.Length==2?args[1]:null);
   if((args.Length==1||args.Length==2)&&args[0]=="--recovery-ui-contract-test")return OfflineTests.RunRecoveryUiBoundaryContracts(args.Length==2?args[1]:null);
   if((args.Length==1||args.Length==2)&&args[0]=="--mutation-ui-contract-test")return OfflineTests.RunMutationBoundaryContracts(args.Length==2?args[1]:null);
   if((args.Length==1||args.Length==2)&&args[0]=="--diagnostic-ui-contract-test")return OfflineTests.RunDiagnosticBoundaryContracts(args.Length==2?args[1]:null);
   if((args.Length==1||args.Length==2)&&args[0]=="--read-ui-contract-test")return OfflineTests.RunReadOnlyBoundaryContracts(args.Length==2?args[1]:null);
   if((args.Length==1||args.Length==2)&&args[0]=="--browser-contract-test")return OfflineTests.RunBrowserBoundaryContracts(args.Length==2?args[1]:null);
   if(args.Length==1&&args[0]=="--foundation-test")return OfflineTests.RunFoundationContracts();
   if(args.Length==3&&args[0]=="--prepare-reader-fixture")return OfflineTests.PrepareReaderFixture(args[1],args[2]);
   if(args.Length==2&&args[0]=="--prepare-reader-parent-fixture")return OfflineTests.RunPrepareReaderParentFixture(args[1]).GetAwaiter().GetResult();
   if(args.Length==1&&args[0]=="--semantic-trust-test")return OfflineTests.RunSemanticTrustTests();
   if(args.Length==1&&args[0]=="--catalog-evidence-test")return OfflineTests.RunCatalogEvidenceTests();
   if(args.Length==1&&args[0]=="--benchmark-coverage-test")return OfflineTests.RunBenchmarkCoverageTests();
   if(args.Length==1&&args[0]=="--prepare-reader-test")return OfflineTests.RunPrepareReaderContracts().GetAwaiter().GetResult();
   if(args.Length==2&&args[0]=="--prepare-reader-live-test"&&(args[1]=="session"||args[1]=="one-shot"))return OfflineTests.RunPrepareReaderLive(args[1]=="session").GetAwaiter().GetResult();
   if(args.Length==1&&args[0]=="--network-lifetime-test")return OfflineTests.RunNetworkLifetimeContracts().GetAwaiter().GetResult();
   if(args.Length==1&&args[0]=="--route-contract-test")return OfflineTests.RunRouteContextContracts();
   if(args.Length==2&&args[0]=="--transport-comparison-test")return OfflineTests.RunTransportComparison(args[1]).GetAwaiter().GetResult();
   if(args.Length==1&&args[0]=="--legacy-admission-test")return OfflineTests.RunLegacyAdmissionContracts();
   if(args.Length==1&&args[0]=="--legacy-expired-admission-test")return OfflineTests.RunLegacyExpiredAdmissionContracts();
#endif
   PerfLog.Mark("main");
#if TESTS
   if(Broker.TryRun(args,out int brokerExit))return brokerExit;
#endif
   if(args.Length>=1&&(args[0]=="--elevated-startup-enable"||args[0]=="--elevated-startup-disable"||args[0]=="--elevated-startup-xml"))return ElevatedStartup.RunCli(args);
   string catalogUiIdentity=null;
   int cleanupIdx=Array.IndexOf(args,"--post-update-cleanup");
   if(cleanupIdx>=0&&cleanupIdx+1<args.Length){
    UpdateChecker.SchedulePostUpdateCleanup(args[cleanupIdx+1]);
    var filtered=new List<string>(args.Length);
    for(int ci=0;ci<args.Length;ci++){if(ci==cleanupIdx){ci++;continue;}filtered.Add(args[ci]);}
    args=filtered.ToArray();
   }
   bool minimized=args.Contains("--minimized");if(minimized)args=args.Where(x=>x!="--minimized").ToArray();
   if(args.Any(x=>string.Equals(x,"--no-core",StringComparison.OrdinalIgnoreCase))){Core=false;Ide=false;Cli=false;args=args.Where(x=>!string.Equals(x,"--no-core",StringComparison.OrdinalIgnoreCase)).ToArray();}
   if(args.Any(x=>string.Equals(x,"--cli",StringComparison.OrdinalIgnoreCase)||string.Equals(x,"--claude-cli",StringComparison.OrdinalIgnoreCase))){Core=true;Cli=true;args=args.Where(x=>!string.Equals(x,"--cli",StringComparison.OrdinalIgnoreCase)&&!string.Equals(x,"--claude-cli",StringComparison.OrdinalIgnoreCase)).ToArray();}
   if(args.Any(x=>string.Equals(x,"--desktop",StringComparison.OrdinalIgnoreCase)||string.Equals(x,"--claude-desktop",StringComparison.OrdinalIgnoreCase)||string.Equals(x,"--gemini",StringComparison.OrdinalIgnoreCase)||string.Equals(x,"--gemini-desktop",StringComparison.OrdinalIgnoreCase))){Gemini=true;args=args.Where(x=>!string.Equals(x,"--desktop",StringComparison.OrdinalIgnoreCase)&&!string.Equals(x,"--claude-desktop",StringComparison.OrdinalIgnoreCase)&&!string.Equals(x,"--gemini",StringComparison.OrdinalIgnoreCase)&&!string.Equals(x,"--gemini-desktop",StringComparison.OrdinalIgnoreCase)).ToArray();}
   if(args.Any(x=>string.Equals(x,"--killswitch",StringComparison.OrdinalIgnoreCase))){KillSwitchEnabled=true;args=args.Where(x=>!string.Equals(x,"--killswitch",StringComparison.OrdinalIgnoreCase)).ToArray();}
   if(args.Any(x=>string.Equals(x,"--no-killswitch",StringComparison.OrdinalIgnoreCase))){KillSwitchEnabled=false;args=args.Where(x=>!string.Equals(x,"--no-killswitch",StringComparison.OrdinalIgnoreCase)).ToArray();}
   if(args.Any(x=>string.Equals(x,"--browser",StringComparison.OrdinalIgnoreCase))){Google=true;args=args.Where(x=>!string.Equals(x,"--browser",StringComparison.OrdinalIgnoreCase)).ToArray();}
   bool openingWindow=false;
   try {
    if(args.Length>0&&(args.Contains("--help")||args.Contains("-h")||args.Contains("/?"))){
     Console.WriteLine("AI DNS: командная строка (без аргументов открывается окно)\n\nМост (--enable и --restore просят права администратора):\n  --status | --diagnose | --enable [--repair] | --restore\n      --repair: заново применить мост, который перестал проходить проверку\n  --network [--servers <csv>] [--template <url>] [--profile <имя>] [--plain]   проверка провайдера, только чтение\n\nАвтозапуск:\n  --autostart-status | --autostart-enable | --autostart-disable\n\nПрофили (только чтение):\n  --profiles-list\n  --benchmark [--attempts N] [--budget СЕКУНДЫ] [--only <профили>] [--no-history]   замер каталога\n  --bootstrap <хост|https-ссылка>   найти адреса и проверить: TLS по имени, DoH для всех доменов\n  --bootstrap-resolvers <хост>   какие резолверы и провайдеры опросят для хоста (без сети)\n\nОбласть служб:\n  --cli | --claude-cli          домены Claude CLI (api.anthropic.com, platform.claude.com, console.anthropic.com, claude.ai; включено по умолчанию)\n  --desktop | --claude-desktop  домены Claude Desktop (claude.com, sso.claude.com, downloads.claude.ai, assets-proxy.anthropic.com)\n  --browser                     суффиксы Claude/Anthropic (.anthropic.com, .claude.ai, .claude.com, .claudeusercontent.com)\n  --no-core                     отключить базовые домены Claude CLI\n\nСлужебное:\n  --version | --verify-scripts | --export-scripts <папка> | --codes-list | --port53 | --doctor\n  --preflight   проверка WMI перед запросом UAC; код 1 значит, что WMI не отвечает\n  --recovery-instructions <state.json|->   шаги ручного восстановления по журналу (- = текущий журнал)\n  --config-export <файл> | --config-import <файл>");
     Console.WriteLine("\nS02, только предварительный план (без применения и сетевых запросов):\n  --policy-legacy-preview [--gemini | --browser | --google]   совместимость каталога; trust/capabilities пока не подтверждены\n  --policy-direct-preview [--gemini | --browser | --google]   Direct без изменений; готовность сценария не проверяется\n  --policy-dry-run <request.json>   ограниченный контракт JSON, только моделирование");
     Console.WriteLine("\nЛокальный тестовый подписанный каталог (без изменения native policy и TrustGrant):\n  --catalog-local-ui <папка> <roots.json>   окно с локальными проверенными сценариями\n  --catalog-local-status <папка> <roots.json>\n  --catalog-local-import <папка> <roots.json> <signed.json>\n  --catalog-local-rollback <папка> <roots.json>");
#if TESTS
     Console.WriteLine("\nТестовый стенд (только Test-сборка):\n  --self-test | --all-contract-tests [сборка] | --policy-contract-test | --catalog-contract-test\n  --assisted-contract-test | --scenario-contract-test | --foundation-test\n  --ui-smoke <output.png> [--bench] [--states] [--en] [--dpi N]   снимки окна (--states: офлайн-фикстуры, --bench: живой сетевой замер)\n  --ui-surfaces | --ui-stress   проверка диалогов, трея и буфера обмена\n  --patcher-test-root <папка>   изолированный корень для тестов patcher");
#endif
     return 0;
    }
    ValidateCliArgs(args);
    if(args.Length==3&&args[0]=="--catalog-local-ui"){RuntimeCatalog.Configure(args[1],args[2]);catalogUiIdentity=EvidenceContext.Hash(Path.GetFullPath(args[1])+"|"+Path.GetFullPath(args[2]));args=Array.Empty<string>();}
    if(CatalogCli.TryRun(args,out int catalogExit))return catalogExit;
    if(PatcherCli.TryHandle(args,out int patcherExit))return patcherExit;
    #if TESTS
if(args.Length==1&&args[0]=="--assisted-contract-test")return OfflineTests.WithUiErrors(OfflineTests.RunAssistedTests);
#endif
    if(args.Length>0&&args[0].StartsWith("--assisted-",StringComparison.Ordinal)) {
     using var backend=new LiveAssistedBackend();var coordinator=new AssistedCoordinator(backend);
     string profile=ProfileCatalog.BuiltIn.Default;int at=Array.IndexOf(args,"--profile");if(at>=0)profile=args[at+1];
     var p=ProfileCatalog.BuiltIn.Find(profile)??throw new ArgumentException("Assisted CLI requires an embedded catalog profile");
     var mode=args[0] switch{"--assisted-connect"=>AssistedMode.Auto,"--assisted-native"=>AssistedMode.Native,"--assisted-direct"=>AssistedMode.Direct,
      "--assisted-disable"=>AssistedMode.Disable,"--assisted-do-nothing"=>AssistedMode.DoNothing,_=>AssistedMode.Observe};
     var request=new AssistedRequest(mode,p.Id,p.Template,p.Servers.ToImmutableArray(),Targets.ToImmutableArray(),Gemini,Google,args.Contains("--repair"),EffectiveCore);
     if(args[0]=="--assisted-inspect"){Console.WriteLine(PolicyJson.Write(backend.Capture(request,default).GetAwaiter().GetResult()));return 2;}
     var result=coordinator.Run(request,(preview,ct)=>Task.FromResult(args.Contains("--trust-proxy")&&!ct.IsCancellationRequested)).GetAwaiter().GetResult();
     Console.WriteLine(PolicyJson.Write(result));return result.Outcome==AssistedOutcome.NativeVerified||result.Outcome==AssistedOutcome.DisabledVerified||result.Outcome==AssistedOutcome.NoChange?0:result.Outcome==AssistedOutcome.DirectVerified?2:1;
    }
    // Bounded diagnostics: no settings write, engine staging, elevation, or repair.
    #if TESTS
if(args.Length==1&&args[0]=="--scenario-contract-test")return OfflineTests.RunScenarioTests();
#endif
    if(args.Length>0&&(args[0]=="--scenario-probe-system"||args[0]=="--scenario-probe-provider")) {
     var transport=new LiveScenarioTransport(args.Length==2?args[1]:null);
     using var epoch=new ScenarioNetworkEpoch();var context=epoch.Capture(transport.ProviderRevision);
     var receipt=ScenarioProbes.Run(transport,context,()=>epoch.Capture(transport.ProviderRevision),args.Length==2).GetAwaiter().GetResult();
     Console.WriteLine(PolicyJson.Write(receipt));return 2; // Transport evidence alone cannot establish application readiness.
    }
    // Pure entry points: no settings load/save, probes, engine staging or elevation.
    if(args.Any(a=>a.StartsWith("--policy-",StringComparison.OrdinalIgnoreCase))) {
     #if TESTS
if(args.Length==1&&args[0]=="--policy-contract-test")return OfflineTests.RunPolicyContracts();
#endif
     CompileRequest previewRequest;
     if(args.Length==2&&args[0]=="--policy-dry-run") {
      if(new FileInfo(args[1]).Length>262144)throw new FormatException("Policy document exceeds 256 KiB");
      previewRequest=PolicyJson.Read<CompileRequest>(File.ReadAllText(args[1]));
     }else if(args.Length==1&&(args[0]=="--policy-legacy-preview"||args[0]=="--policy-direct-preview")) {
      var migration=LegacyScenarioAdapter.Migrate(ProfileCatalog.BuiltIn,new AppSettings{NoSave=true,Core=EffectiveCore,Gemini=Gemini,Ide=Ide,Cli=Cli,Google=Google});
      var scenario=migration.Pack.Scenarios.Single(x=>x.Id==migration.SelectedScenario);
      var scope=migration.Pack.Dependencies.Where(x=>scenario.Critical.Contains(x.Id)).Select(x=>x.Namespace).ToImmutableArray();
      bool directPreview=args[0]=="--policy-direct-preview";
      previewRequest=new CompileRequest(1,migration.Pack,System.Collections.Immutable.ImmutableArray.Create(new BindingRequest(scenario.Id,directPreview?RouteKind.Direct:RouteKind.NativeDoh,directPreview?"":ProfileCatalog.BuiltIn.Default,"preview",scope,System.Collections.Immutable.ImmutableArray<string>.Empty)),migration.Providers,System.Collections.Immutable.ImmutableArray<TrustGrant>.Empty,SharedDomainPolicy.Reject,new PolicyContext("unobserved-preview","unobserved-preview",System.Collections.Immutable.ImmutableArray<PolicyResource>.Empty));
     }else throw new ArgumentException("Policy preview commands must be used standalone");
     var preview=PolicyCompiler.Compile(previewRequest,DateTimeOffset.UtcNow);Console.WriteLine(PolicyJson.Write(preview));return preview.Blocked?2:0;
    }
    if(args.Length==1&&args[0]=="--version"){Console.WriteLine(AppInfo.Version);return 0;}
    if(args.Length==1&&args[0]=="--codes-list"){Console.WriteLine(JsonSerializer.Serialize(CodeTable.All.Select(i=>new{i.Code,i.Title,i.Text,i.Action,Kind=i.Kind.ToString()}).ToArray(),JsonOptions));return 0;}
    // Read-only: who listens on local port 53 (owner PID, process name). Exit 0 = port free, 1 = busy; the JSON lists the holders.
    if(args.Length==1&&args[0]=="--port53"){var holders=LocalPort53.Find();Console.WriteLine(JsonSerializer.Serialize(holders,JsonOptions));return holders.Length==0?0:1;}
    // Read-only, unelevated: Doctor's layers as JSON. Exit 0 = off or complete bounded network evidence; 1 = measured failure; 2 = incomplete/stale evidence.
    // Background Claude guard (elevated logon/5-minute task). No window, never closes a program, never prompts; a no-op while the window is open.
    if(args.Length==1&&args[0]=="--guard-check")return GuardCheck.Run();
    if(args.Length==1&&args[0]=="--doctor"){var rep=Doctor.RunAsync(new LiveDoctorProbe(),default).GetAwaiter().GetResult();Console.WriteLine(rep.ToJson());return rep.ExitCode;}
    // Preferences in one file (v1.4). Touches only settings.json: the bridge, autostart and the journal are not changed. A running window keeps its own copy until it saves.
    if(args.Length==2&&args[0]=="--config-export"){File.WriteAllText(args[1],ConfigFile.Export(AppSettings.Load()));Console.WriteLine("CONFIG_EXPORTED "+args[1]);return 0;}
    if(args.Length==2&&args[0]=="--config-import"){if(new FileInfo(args[1]).Length>512*1024)throw new FormatException("Config file exceeds 512 KiB");var res=ConfigFile.ImportAndSave(File.ReadAllText(args[1]),AppSettings.Load(),s=>s.SaveChecked());Console.WriteLine(JsonSerializer.Serialize(new{res.Ok,res.Code,res.Text},JsonOptions));return res.Ok?0:1;}
    // Read-only: the same pre-check that gates every UAC prompt. Exit 0 = CIM answered, 1 = blocked (nothing is changed either way).
    if(args.Length==1&&args[0]=="--preflight"){var guard=Recovery.CheckCimAsync(null,null,null,default).GetAwaiter().GetResult();Console.WriteLine(JsonSerializer.Serialize(guard,JsonOptions));return guard.Allowed?0:1;}
    // Read-only: the manual recovery text generated from an ownership journal (default: the live journal path; nothing is executed or written).
    if(args.Length==2&&args[0]=="--recovery-instructions"){string text=Recovery.BuildInstruction(Recovery.ReadJournal(args[1]=="-"?null:args[1]));Console.WriteLine(text??"NOTHING_TO_RECOVER");return text==null?1:0;}
    int idIndex=Array.IndexOf(args,"--operation-id");string operationId=idIndex>=0&&idIndex+1<args.Length?args[idIndex+1]:Guid.NewGuid().ToString("N");
    if(idIndex>=0&&!Guid.TryParseExact(operationId,"N",out _)){Console.Error.WriteLine("Invalid operation ID");return 1;}   // before anything is started: a mutation must not run and then lose its receipt
    bool hasServers=args.Contains("--servers");int serversIdx=Array.IndexOf(args,"--servers");
    bool hasTemplate=args.Contains("--template");int tmplIdx=Array.IndexOf(args,"--template");
    // Read-only: the route-relevant context for the given DoH addresses. The elevated engine asks this before it writes (P2-A).
    if(args.Length>=1&&args[0]=="--route-context"){
     int si=Array.IndexOf(args,"--servers");string[] pins=si>=0&&si+1<args.Length?args[si+1].Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries):Array.Empty<string>();
     string route=EvidenceContext.RouteContext(pins);Console.WriteLine(JsonSerializer.Serialize(new{RouteContext=route},JsonOptions));return route==null?1:0;
    }
    if(args.Contains("--network")){
     var netArgs=ParseNetworkArgs(args);
     Console.WriteLine(JsonSerializer.Serialize(Network(netArgs.Servers,netArgs.Template,netArgs.Plain).GetAwaiter().GetResult(),JsonOptions));
     return 0;
    }
    // Engine helper: every host and record type of one check in a single start of the exe, queried in parallel. Hosts are limited as for --system-dns.
    if(args.Length==3&&args[0]=="--system-dns-batch"){
     var hosts=args[1].Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
     var types=args[2].Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Select(t=>t=="AAAA"?28:t=="A"?1:throw new ArgumentException("type")).Distinct().ToArray();
     if(hosts.Length<1||hosts.Length>8||types.Length<1)throw new ArgumentException("--system-dns-batch <host,host...> <A|AAAA|A,AAAA>");
     var jobs=hosts.SelectMany(h=>types.Select(t=>Task.Run(()=>Wire.SystemQuery(h,t)))).ToArray();
     Console.WriteLine(JsonSerializer.Serialize(Task.WhenAll(jobs).GetAwaiter().GetResult(),JsonOptions));return 0;
    }
    if(args.Length==3&&args[0]=="--system-dns"){Console.WriteLine(JsonSerializer.Serialize(Wire.SystemQuery(args[1],args[2]=="AAAA"?28:1),JsonOptions));return 0;}
    if(args.Length==2&&args[0]=="--probe-domain"){Console.WriteLine(JsonSerializer.Serialize(new{Host=args[1],DoH=Servers.Select(ip=>Wire.Doh(args[1],1,ip,6)).ToArray(),System=(args[1]=="www.microsoft.com"||Hosts.Contains(args[1])?Wire.SystemQuery(args[1],1):(object)"SKIPPED: system query limited to known hosts")},JsonOptions));return 0;}
    if(args.Length==4&&args[0]=="--tls-probe"){if(!int.TryParse(args[2],out int tp)||!IPAddress.TryParse(args[1],out _))throw new ArgumentException("--tls-probe <ip> <port> <sni>");Console.WriteLine(JsonSerializer.Serialize(Probing.TlsAsync(args[1],tp,args[3],6000).GetAwaiter().GetResult(),JsonOptions));return 0;}
    if(args.Contains("--profiles-list")){var cat=ProfileCatalog.BuiltIn;Console.WriteLine(JsonSerializer.Serialize(new{cat.Schema,cat.Version,cat.Updated,Targets=Targets,cat.GeminiTargets,cat.GoogleTargets,Profiles=cat.Profiles.Select(p=>new{p.Id,p.Slot,p.Template,p.Servers,p.Origin,p.KnownIssue,p.Experimental,p.Reserve,p.Evidence}).ToArray(),cat.Pending},JsonOptions));return 0;}
    if(args.Contains("--verify-scripts")){var prep=ScriptStore.Prepare(false);ScriptStore.Verify(prep);Console.WriteLine(JsonSerializer.Serialize(new{Verified=true,prep.Directory,prep.Fingerprint,prep.Hashes,Exe=prep.ExePath},JsonOptions));return 0;}
    if(args.Length==2&&args[0]=="--export-scripts"){ScriptStore.Export(args[1]);Console.WriteLine("SCRIPTS_EXPORTED "+args[1]);return 0;}
#if TESTS
    if(args.Length==2&&args[0]=="--benchmark-synthetic"){
     var synthetic=SyntheticTransport.Load(File.ReadAllText(args[1]));
     Console.WriteLine(JsonSerializer.Serialize(Benchmark.RunAsync(synthetic.Profiles,synthetic.Options,synthetic,null,default,true).GetAwaiter().GetResult(),JsonOptions));return 0;
    }
    if(args.Length==2&&args[0]=="--bootstrap-synthetic"){Console.WriteLine(JsonSerializer.Serialize(SyntheticScenarios.BootstrapScenario(File.ReadAllText(args[1])),JsonOptions));return 0;}
#endif
    if(args.Length==2&&args[0]=="--bootstrap-resolvers"){Console.WriteLine(JsonSerializer.Serialize(LiveBootstrapNet.Resolvers(args[1]),JsonOptions));return 0;}
#if TESTS
    if(args.Length==2&&args[0]=="--alternative-synthetic"){Console.WriteLine(JsonSerializer.Serialize(SyntheticScenarios.Alternative(File.ReadAllText(args[1])),JsonOptions));return 0;}
    if(args.Length==2&&args[0]=="--health-synthetic"){Console.WriteLine(JsonSerializer.Serialize(SyntheticScenarios.Health(File.ReadAllText(args[1])),JsonOptions));return 0;}
    if(args.Length==2&&args[0]=="--connect-synthetic"){Console.WriteLine(JsonSerializer.Serialize(SyntheticScenarios.Connect(File.ReadAllText(args[1])),JsonOptions));return 0;}
#endif
    if(args.Contains("--benchmark")){
     var bo=new BenchOptions();
     int ai=Array.IndexOf(args,"--attempts");if(ai>=0){if(!int.TryParse(args[ai+1],out bo.Attempts)||bo.Attempts<1||bo.Attempts>20)throw new ArgumentException("--attempts must be 1..20");}
     int bi=Array.IndexOf(args,"--budget");if(bi>=0){if(!int.TryParse(args[bi+1],out int sec)||sec<5||sec>120)throw new ArgumentException("--budget must be 5..120 seconds");bo.TotalBudgetMs=sec*1000;}
     var specs=ProfileCatalog.BuiltIn.Profiles.AsEnumerable();
     int oi=Array.IndexOf(args,"--only");if(oi>=0){var wanted=args[oi+1].Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);specs=wanted.Select(w=>ProfileCatalog.BuiltIn.Find(w)??throw new ArgumentException("Unknown profile: "+w)).Distinct();}
     var specList=specs.ToList();
     if(bi<0)bo.TotalBudgetMs=Math.Max(25000,Math.Min(65000,specList.Count*3500));
     BenchRun benchRun;
     using(var live=new LiveTransport())benchRun=Benchmark.RunAsync(specList,bo,live).GetAwaiter().GetResult();
     if(!args.Contains("--no-history"))Benchmark.AppendHistory(benchRun);
     Console.WriteLine(JsonSerializer.Serialize(benchRun,JsonOptions));return 0;
    }
    if(args.Length==2&&args[0]=="--bootstrap"){Console.WriteLine(JsonSerializer.Serialize(Bootstrap.RunAsync(args[1]).GetAwaiter().GetResult(),JsonOptions));return 0;}
    var autostart=RunAutostartCli(args);if(autostart!=null){Console.WriteLine(JsonSerializer.Serialize(autostart.Value.Response,JsonOptions));return autostart.Value.Code;}
#if TESTS
    if(args.Length==2&&args[0]=="--emergency-script"){Console.WriteLine(ClaudeFirewall.EmergencyScript(new[]{args[1]}));return 0;}
    // Where is this PC, as the guard sees it? Asks Windows and Cloudflare, never Anthropic.
    if(args.Contains("--route-look")){var way=AnthropicRoute.WayOut();Console.WriteLine(AnthropicRoute.LookAsync(CancellationToken.None,true).GetAwaiter().GetResult() with{Ip="(hidden)"});Console.WriteLine("way out "+way.Id+" tunnel="+way.Tunnel+" others="+AnthropicRoute.OtherWaysOut().Length+" firewall="+ClaudeFirewall.Read());return 0;}
    if(args.Contains("--install-test"))return OfflineTests.RunInstallOnly();
    if(args.Contains("--games-test"))return OfflineTests.RunGamesOnly();
    if(args.Length==2&&args[0]=="--games-live")return OfflineTests.GamesLive(args[1]);
    if(args.Contains("--block-test"))return OfflineTests.RunBlockTests();
    if(args.Contains("--self-test")){Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);Application.EnableVisualStyles();return OfflineTests.WithUiErrors(OfflineTests.Run);}
    if(args.Contains("--conflict-resolution-test"))return OfflineTests.RunConflictResolutionOnly();
    if(args.Length==1&&args[0]=="--ui-stress"){Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);Application.EnableVisualStyles();return UiSurfaceCheck.Stress();}
    if(args.Length==1&&args[0]=="--ui-surfaces"){Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);Application.EnableVisualStyles();return UiSurfaceCheck.Run();}
#endif
    if(args.Length==2&&args[0]=="--export-icon"){File.WriteAllBytes(args[1],Branding.IcoBytes());Console.WriteLine("ICON_EXPORTED "+args[1]);return 0;}
#if TESTS
    if(args.Length>=2&&args[0]=="--ui-smoke") {
     // ui-smoke <png> [--bench]: renders every tab; with --bench also runs the real (read-only) benchmark through the UI and captures it mid-run and at the end.
     Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);Application.EnableVisualStyles();
     if(args.Contains("--en"))L.En=true;   // en: the same shots in English
     int dpiAt=Array.IndexOf(args,"--dpi");int smokeDpi=0;if(dpiAt>=0&&(dpiAt+1>=args.Length||!int.TryParse(args[dpiAt+1],out smokeDpi)||smokeDpi<96||smokeDpi>480))throw new ArgumentException("--dpi needs a whole number from 96 to 480");
     string baseName=Path.ChangeExtension(args[1],null);
     using(var form=new MainForm(true)){
      form.Show();Application.DoEvents();PerfLog.Mark("smoke.shown");if(smokeDpi>0)UiSurfaceCheck.ChangeDpi(form,smokeDpi);
      using(var bitmap=new Bitmap(form.Width,form.Height)){
       Action<string> shot=path=>{form.DrawToBitmap(bitmap,new Rectangle(Point.Empty,bitmap.Size));form.OverlayDetails(bitmap);bitmap.Save(path);};
       shot(args[1]);PerfLog.Mark("smoke.rendered");
       for(int tab=1;tab<form.TabCount;tab++){PerfLog.Mark("smoke.tab.input");form.SelectTab(tab);Application.DoEvents();shot(baseName+"_tab"+tab+".png");PerfLog.Mark("smoke.tab.rendered");}
       form.SelectTab(0);
       if(args.Contains("--states")){
        var fixedUtc=new DateTime(2026,10,12,12,30,0,DateTimeKind.Utc);
        var presentationStates=new List<Dictionary<string,object>>();
        UiSurfaceCheck.CheckVisualContracts(form);
        form.SmokeVisualBenchmark(true);shot(baseName+"_benchmark_running.png");
        form.SmokeVisualBenchmark(false);shot(baseName+"_benchmark_results.png");
        form.SmokeBenchmarkReserveScrolled();shot(baseName+"_benchmark_reserve_scrolled.png");
        form.SmokeBenchmarkPreviousRun();shot(baseName+"_benchmark_previous_run.png");
        using(var ddMain=form.SmokeProfileDropdown(false))ddMain?.Save(baseName+"_profile_dropdown_main.png");
        using(var ddRes=form.SmokeProfileDropdown(true))ddRes?.Save(baseName+"_profile_dropdown_reserve.png");
        form.SmokeVisualLogs();shot(baseName+"_logs.png");
        form.KeyForTest(Keys.Escape);
        // Every main-page state and the details panel, rendered without touching the system (the 5 default shots stay unchanged).
        foreach(string mode in new[]{"idle","checking","busy","disconnecting","active","active-checked","partial","upgrade-available","alt-hosts","active-unchecked","recovery","conflict","conflict-hosts","conflict-vpn","wmi","drift","switch","noprovider","fallback-active","allfailed","selection-timeout"}){form.SmokeState(mode);shot(baseName+"_state_"+mode+".png");presentationStates.Add(form.SmokePresentationSnapshot(mode));}
        // The levels of «Через мост» (each highlights from the left) and the browser panel with every kind of answer.
        form.SmokeState("active");form.SetScopeForTest(MainForm.BridgeScope.CoreGemini);shot(baseName+"_state_active_gemini.png");
        form.SetScopeForTest(MainForm.BridgeScope.All);shot(baseName+"_state_active_google.png");form.SetScopeForTest(MainForm.BridgeScope.Core);
        form.SmokeState("conflict");form.SmokeOpenBridgeDetails();shot(baseName+"_details_conflict_resolve.png");form.KeyForTest(Keys.Escape);
        form.SmokeState("idle");form.SmokeBrowserPanel(null,true);shot(baseName+"_browser_none.png");
        foreach(string bid in new[]{"chrome","edge","firefox","brave","other"}){form.SmokeBrowserPanel(bid,true);shot(baseName+"_browser_"+bid+".png");}
        form.SmokeBrowserPanel("chrome",false);shot(baseName+"_browser_settings_mode.png");form.BrowserCancelForTest();
        form.SelectTab(3);Application.DoEvents();shot(baseName+"_tab4_browser_chosen.png");form.SelectTab(0);
        form.SmokeState("idle");form.SmokeDetails("dns.zapret.moe",false);shot(baseName+"_details_provider.png");
        form.SmokeState("recovery");form.SmokeDetails(null,true);shot(baseName+"_details_recovery.png");
        form.SmokeState("idle");
        // The support report preview, rendered from sample personal data that must come out redacted.
        var sampleCtx=new RedactionContext{UserName="ivan",MachineName="DESKTOP-IVAN01",ProfileDir=@"C:\Users\ivan",Ssids=new[]{"HomeWiFi-5G"}};
        var sampleInput=new ReportInput{GeneratedUtc=fixedUtc,ExeVersion=AppInfo.Version,CatalogVersion=ProfileCatalog.BuiltIn.Version,CatalogUpdated=ProfileCatalog.BuiltIn.Updated,Os=Environment.OSVersion.VersionString,JournalPhase="Active",Profile=ProfileCatalog.BuiltIn.Default,HealthKind="Drift",HealthCode="HEALTH_PROVIDER_DOWN",HealthUtc="12.10 18:00",
         Operations=new[]{new OperationEntry{Utc="2026-10-12T15:30:00Z",Action="enable",Code="DNS_CONFIGURED_APPLICATION_NOT_TESTED",Ok=true,Profile=ProfileCatalog.BuiltIn.Default},new OperationEntry{Utc="2026-10-12T17:10:00Z",Action="health",Code="HEALTH_PROVIDER_DOWN",Ok=false,Profile=ProfileCatalog.BuiltIn.Default}},
         DiagnosisJson=null,DiagnosisCode=null};
        using(var preview=form.SmokePreview(SupportReport.Sanitize(SupportReport.Build(sampleInput)+"\nC:\\Users\\ivan\\Desktop\\x.txt  DESKTOP-IVAN01  HomeWiFi-5G (sample, redacted)\n",sampleCtx),smokeDpi))preview.Save(baseName+"_report_preview.png");
        // Doctor's window from invented layer inputs: a warning in conflicts and port 53, a warning for a browser's Secure DNS, the rest ok or skipped.
        var sampleDoctorInput=new DoctorInput{ContextRevision="synthetic-doctor",ConfigurationKnown=true,NetworkUp=true,JournalPhase="Active",BridgeOn=true,RulesOk=true,ForeignConflicts=new[]{"sample.example"},Port53=new[]{new LocalPort53.Holder{Protocol="UDP",Address="127.0.0.1",Port=53,Pid=4242,Process="sample-dns"}},Servers=new[]{"192.0.2.10","192.0.2.11"},Targets=new[]{"protected.example.test"},Provider=new ProviderProbe{Validated=new[]{"192.0.2.10","192.0.2.11"},Answers=new Dictionary<string,string[]>{{"protected.example.test",new[]{"192.0.2.20"}}}},BrowsersWithSecureDns=new[]{"Chrome"}};
        foreach(string id in new[]{Doctor.IdNetwork,Doctor.IdJournal,Doctor.IdRules,Doctor.IdConflicts,Doctor.IdPort53,Doctor.IdProvider,Doctor.IdAnswers,Doctor.IdTls,Doctor.IdVpn,Doctor.IdBrowser})Doctor.Record(sampleDoctorInput,id,"synthetic fixture","fixed local test data","synthetic",fixedUtc);
        var sampleDoctor=Doctor.Evaluate(sampleDoctorInput,fixedUtc);
        using(var doctorShot=form.SmokeDoctor(sampleDoctor,smokeDpi))doctorShot.Save(baseName+"_state_doctor.png");
        using(var doctorExpShot=form.SmokeDoctorExpanded(sampleDoctor,smokeDpi))doctorExpShot.Save(baseName+"_state_doctor_expanded.png");
        using(var consent=new ProviderConsentForm(L.T("Разрешённые провайдеры"),
         L.T("Разрешить этим провайдерам обработку запросов выбранных сервисов? Если выбранный профиль недоступен, мост проверит разрешённые альтернативы. TLS-сертификаты проверяются. Доверие можно отозвать в настройках.")+"\r\n\r\n"+
         string.Join("\r\n\r\n",ProfileCatalog.BuiltIn.Profiles.Where(p=>!p.Experimental).Take(4).Select(p=>p.Id+"\r\n"+p.Template+"\r\n"+string.Join(", ",p.Servers)))+"\r\n\r\n"+string.Join("\r\n",ProfileCatalog.BuiltIn.TargetsForGoogle()))){
         consent.PrepareForCapture();consent.Show();Application.DoEvents();if(smokeDpi>0)UiSurfaceCheck.ChangeDpi(consent,smokeDpi);consent.FitToWorkArea();Application.DoEvents();
         using(var consentShot=new Bitmap(consent.Width,consent.Height)){consent.DrawToBitmap(consentShot,new Rectangle(Point.Empty,consentShot.Size));consentShot.Save(baseName+"_provider_consent.png");}consent.Close();
        }
        // the tray icon in each colour, as the tray shows it (the cached icons stay owned by the window)
        var defProfile=ProfileCatalog.BuiltIn.Profiles.First(p=>p.Id==ProfileCatalog.BuiltIn.Default);
        var coreTargets=ProfileCatalog.BuiltIn.Targets;
        var conflictInput=new ConflictScanInput{
         EngineCode="NRPT_CONFLICT",Targets=coreTargets,
         Servers=defProfile.Servers,Template=defProfile.Template,
         AgDnsProcessRunning=true,AgDnsLoopbackConnections=new[]{"language_server.exe -> 127.0.0.1:53129"},
         NrptConflicts=new[]{new NrptConflictRecord{Name="{22222222-2222-2222-2222-222222222222}",Namespace=coreTargets[0],Kind="SameNamespace",Comment="AG_UNLOCKER_NRPT_V2",Source="AgUnlockerMarker"}},
         FirewallDefaultOutboundBlock=false,FirewallBlockRules=new[]{new FirewallBlockRecord{Name="Blk443",DisplayName="Block HTTPS",Program="Any",Protocol="6",RemotePort="443"}},
         Amnezia=new AmneziaState{Installed=true,ServiceRunning=true,AdapterUp=true,StrictKillSwitch=true,SplitTunnelEnabled=true,AdapterNames=new[]{"AmneziaVPN"}},
         Proxy=new ProxyState{WinInetEnabled=true,ProxyServer="127.0.0.1:59999",IsLoopback=true,LoopbackReachable=false}
        };
        using(var cf=new ConflictResolveForm(ConflictResolver.Scan(conflictInput))){
         cf.PrepareForCapture();cf.Show();Application.DoEvents();cf.FitToWorkArea();Application.DoEvents();
         using(var cs=new Bitmap(cf.Width,cf.Height)){cf.DrawToBitmap(cs,new Rectangle(Point.Empty,cs.Size));cs.Save(baseName+"_conflict_resolve_simple.png");}
         typeof(ConflictResolveForm).GetMethod("ToggleAdvanced",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)?.Invoke(cf,null);
         Application.DoEvents();
         using(var ca=new Bitmap(cf.Width,cf.Height)){cf.DrawToBitmap(ca,new Rectangle(Point.Empty,ca.Size));ca.Save(baseName+"_conflict_resolve_advanced.png");}
         cf.Close();
        }
        foreach(var trayState in new[]{TrayState.Gray,TrayState.Green,TrayState.Yellow,TrayState.Red})using(var trayShot=form.TrayIconFor(true,trayState).ToBitmap())trayShot.Save(baseName+"_tray_"+trayState.ToString().ToLowerInvariant()+".png");
        form.SmokeState("active");
        using(var trayMenuShot=form.SmokeTrayMenu()){trayMenuShot?.Save(baseName+"_tray_menu.png");}
        // Render the three target states without discovering software paths on the host.
        var patchStates=UiSurfaceCheck.PatchCaptureStates();
        form.SelectTab(2);
        form.SmokePatchTarget(0,false,patchStates);shot(baseName+"_tab2_antigravity.png");
        form.SmokePatchTarget(0,true,patchStates);shot(baseName+"_tab2_antigravity_expanded.png");
        form.SmokePatchTarget(1,false,patchStates);shot(baseName+"_tab2_ide.png");
        form.SmokePatchTarget(2,false,patchStates);shot(baseName+"_tab2_cli.png");
        form.SmokePatchTarget(2,true,patchStates);shot(baseName+"_tab2_cli_expanded.png");
        var readyPatchStates=UiSurfaceCheck.PatchCaptureReadyStates();
        form.SmokePatchTarget(0,true,readyPatchStates);shot(baseName+"_tab2_unpatched_ready.png");
        form.SelectTab(4);form.SetUpdateStateForTest(new UpdateCheckResult{State=UpdateState.UpdateAvailable,CurrentVersion=AppInfo.Version,LatestVersion="1.2.1"});
        Application.DoEvents();shot(baseName+"_info_update.png");
        form.SelectTab(3);form.ApplyElevatedInfo(new ElevatedStartupInfo(ElevatedStartupState.On,ElevatedStartup.InstalledExe,"OK"));Application.DoEvents();shot(baseName+"_tab4_settings.png");
        form.SelectTab(0);
        File.WriteAllText(baseName+"_presentation.json",JsonSerializer.Serialize(presentationStates,new JsonSerializerOptions{WriteIndented=true}),new UTF8Encoding(false));
       }
       if(args.Contains("--bench")){form.RunBenchmarkForSmoke(tag=>{shot(baseName+"_bench_"+tag+".png");return true;},2500);}
      }
      Console.WriteLine("UI_SMOKE_PASS: native form created and rendered; tabs "+form.TabCount+"; client "+form.ClientSize+"; dpi "+form.DeviceDpi);
      if(smokeDpi>0){var problems=form.ScaleProblems();foreach(var p in problems)Console.WriteLine("SCALE_PROBLEM "+p);Console.WriteLine(problems.Count==0?"SCALE_PASS "+form.DeviceDpi+" dpi":"SCALE_FAIL "+form.DeviceDpi+" dpi");form.Close();return problems.Count==0&&form.DeviceDpi==smokeDpi?0:1;}
      form.Close();
     }
     return 0;
    }
#endif
    if(args.Contains("--integration")) {
     long? integrationUntil=null;int integrationAt=Array.IndexOf(args,"--not-after-ms");
     if(integrationAt>=0)integrationUntil=long.Parse(args[integrationAt+1],System.Globalization.CultureInfo.InvariantCulture);
     if(!IsAdmin()){var elevated=Elevate("integration",requestedNotAfterMs:integrationUntil).GetAwaiter().GetResult();Console.WriteLine(elevated.Output);return elevated.Code;}
     PendingElevation.EnsureMarked(operationId,"integration",integrationUntil.HasValue?DateTimeOffset.FromUnixTimeMilliseconds(integrationUntil.Value):DateTimeOffset.UtcNow.Add(ElevationWait("integration")));
     ReceiptHold.Begin(operationId,"integration");
     if(integrationUntil.HasValue&&DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()>integrationUntil.Value){Console.WriteLine(SaveMutation("{\"Code\":\"ELEVATION_EXPIRED\"}",operationId,1));return 1;}
     var integrationScripts=ScriptStore.Prepare(true);ScriptStore.Verify(integrationScripts);
     var psi=SystemModulesOnly(new ProcessStartInfo(PowerShell){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8});
     foreach(string a in new[]{"-NoProfile","-NonInteractive","-ExecutionPolicy","Bypass","-File",integrationScripts.Script("Integration.ps1"),"-EngineService"})psi.ArgumentList.Add(a);
     if(integrationUntil.HasValue){psi.ArgumentList.Add("-NotAfterMs");psi.ArgumentList.Add(integrationUntil.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));}
     using(var p=Process.Start(psi)){
      if(p==null)return 1;
      var stdout=p.StandardOutput.ReadToEndAsync();
      using var channel=new EngineChannel.Attached(p);
      using(var cts=new CancellationTokenSource(TimeSpan.FromSeconds(180))){
       try{
        p.WaitForExitAsync(cts.Token).GetAwaiter().GetResult();
        string output=stdout.GetAwaiter().GetResult();string err=channel.Errors;
        output=SaveMutation(output,operationId,p.ExitCode);
        Console.WriteLine(output);Console.Error.WriteLine(err);return p.ExitCode;
       }catch(OperationCanceledException){
        bool terminal=Recovery.TerminateChild(p).GetAwaiter().GetResult();
        if(!terminal)ReceiptHold.Uncertain=true;
        if(terminal)Console.WriteLine(SaveMutation("{\"Code\":\"ENGINE_TIMEOUT\"}",operationId,1460));
        Console.Error.WriteLine(terminal?"Integration deadline elapsed; terminal exit confirmed":"Integration terminal exit unconfirmed; Started receipt retained");
        return 1460;
       }
      }
     }
    }
    string action=args.Contains("--diagnose")||args.Contains("--export-report")?"diagnose":args.Contains("--enable")?"enable":args.Contains("--restore")?"restore":args.Contains("--resolve-conflicts")?"resolve-conflicts":args.Contains("--rollback-conflicts")?"rollback-conflicts":KillSwitchActions.FirstOrDefault(a=>args.Contains("--"+a)) is string ksAction?ksAction:args.Contains("--status")?"status":null;
    if(action!=null) {
     var netArgs=ParseNetworkArgs(args);
     {int sd=Array.IndexOf(args,"--service-dns");if(sd>=0){string v=sd+1<args.Length?args[sd+1]:"";if(action!="enable"||!ServiceDns.ValidSpec(v))throw new ArgumentException("--service-dns requires enable and a valid value");ServiceDns.Spec=v;}}
     string profName=args.Contains("--profile")&&Array.IndexOf(args,"--profile")+1<args.Length?args[Array.IndexOf(args,"--profile")+1]:null;
     bool mutation=action=="enable"||action=="restore"||action=="resolve-conflicts"||action=="rollback-conflicts"||KillSwitchActions.Contains(action);
     var conflictOpts=action=="resolve-conflicts"||action=="rollback-conflicts"?new ConflictActionOptions{
      Stale=args.Contains("--resolve-stale"),Nrpt=args.Contains("--resolve-nrpt"),Hosts=args.Contains("--resolve-hosts"),
      Doh=args.Contains("--resolve-doh"),Firewall=args.Contains("--resolve-firewall"),AltHosts=args.Contains("--alt-hosts"),
      PermanentCleanup=args.Contains("--permanent-cleanup")
     }:null;
     string expectedNative=null;long? expectedUntil=null;int preparedAt=Array.IndexOf(args,"--prepared-revision");
     if(preparedAt>=0){expectedNative=args[preparedAt+1];expectedUntil=long.Parse(args[Array.IndexOf(args,"--prepared-until-ms")+1],System.Globalization.CultureInfo.InvariantCulture);if(!mutation)throw new ArgumentException("Prepared revision requires a canonical native mutation");}
     int routeAt=Array.IndexOf(args,"--route-expected");string routeExpected=routeAt>=0?args[routeAt+1]:null;
     if(routeExpected!=null&&(expectedNative==null||!System.Text.RegularExpressions.Regex.IsMatch(routeExpected,"^[A-F0-9]{64}$")))throw new ArgumentException("--route-expected requires a prepared revision and a canonical hash");
     int routeDestinationsAt=Array.IndexOf(args,"--route-destinations");
     string[] routeDestinations=routeDestinationsAt<0?null:args[routeDestinationsAt+1].Split(',');
     if(routeDestinations!=null){if(action!="enable")throw new ArgumentException("--route-destinations requires enable");PreparedRouteArgument(expectedNative,routeExpected,routeDestinations);}
     long? notAfter=null;int notAfterAt=Array.IndexOf(args,"--not-after-ms");
     if(notAfterAt>=0){if(!mutation||!long.TryParse(args[notAfterAt+1],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out long na))throw new ArgumentException("--not-after-ms requires a native mutation and a whole number");notAfter=na;}
     string admission=EnableAdmission(action,IsAdmin()&&idIndex>=0?operationId:null,IsAdmin()&&idIndex>=0?notAfter:null);
     if(admission!=null){
      string refusal=JsonSerializer.Serialize(new{State="Not changed",Code=admission},JsonOptions);
      // A parent is already waiting for this elevated request's terminal receipt.
      // Refusing another pending operation must not strand our own admission.
      if(IsAdmin()&&idIndex>=0) {
       try{PendingElevation.EnsureMarked(operationId,action,notAfter.HasValue?DateTimeOffset.FromUnixTimeMilliseconds(notAfter.Value):DateTimeOffset.UtcNow.Add(ElevationWait(action)));ReceiptHold.Begin(operationId,action);refusal=SaveMutation(refusal,operationId,1);}
       catch(Exception ex){Console.WriteLine(JsonSerializer.Serialize(new{State="Not changed",Code="DURABLE_ADMISSION_FAILED",Detail=ex.Message},JsonOptions));return MutationAdmissionRejectedExit;}
      }
      Console.WriteLine(refusal);return 1;
     }
     if(mutation&&notAfter!=null&&DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()>notAfter&&!IsAdmin()){Console.WriteLine("{\"Code\":\"ELEVATION_EXPIRED\"}");return 1;}
     if(mutation&&!IsAdmin()){
      // no UAC prompt and no mutation while CIM/WMI does not answer.
      var guard=Recovery.CheckCimAsync(netArgs.Servers,netArgs.Template,profName,default).GetAwaiter().GetResult();
      if(!guard.Allowed){Console.WriteLine(Recovery.BlockedJson(action,guard,Recovery.ReadJournal()));return 1;}
      var elevated=Elevate(action,args.Contains("--trust-proxy"),args.Contains("--plain"),netArgs.Servers,netArgs.Template,profName,default,args.Contains("--repair"),null,expectedNative,expectedUntil,expectedRouteContext:routeExpected,requestedNotAfterMs:notAfter,expectedRouteDestinations:routeDestinations,conflictOptions:conflictOpts).GetAwaiter().GetResult();
      if(action=="restore"&&elevated.Code==1460){Console.WriteLine(Recovery.UnconfirmedJson("ELEVATION_TIMEOUT",Recovery.ReadJournal()));return 1;}
      Console.WriteLine(elevated.Output);return elevated.Code;
     }
     // A child started by a window (it has the window's operation id): its receipt exists as Started from here on and stays open while it runs.
     if(mutation) {
      try{PendingElevation.EnsureMarked(operationId,action,notAfter.HasValue?DateTimeOffset.FromUnixTimeMilliseconds(notAfter.Value):DateTimeOffset.UtcNow.Add(ElevationWait(action)));ReceiptHold.Begin(operationId,action);}
      catch(Exception ex){Console.WriteLine(JsonSerializer.Serialize(new{State="Not changed",Code="DURABLE_ADMISSION_FAILED",Detail=ex.Message},JsonOptions));return idIndex>=0?MutationAdmissionRejectedExit:1;}
     }
     // The requesting window stopped waiting at --not-after-ms: a late UAC approval changes nothing, and still leaves the receipt the window looks for.
     if(notAfter!=null&&DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()>notAfter){string late=JsonSerializer.Serialize(new{State="Not changed",Code="ELEVATION_EXPIRED",Detail="approved after the requesting window stopped waiting; nothing was changed"},JsonOptions);Console.WriteLine(SaveMutation(late,operationId,1));return 1;}
     var result=Engine(action,args.Contains("--trust-proxy"),args.Contains("--plain"),netArgs.Servers,netArgs.Template,profName,default,null,args.Contains("--repair"),expectedNative,expectedUntilMs:expectedUntil,notAfterMs:notAfter,expectedRouteContext:routeExpected,expectedRouteDestinations:routeDestinations,conflictOptions:conflictOpts).GetAwaiter().GetResult();
     // An engine restore that ran out of time did not finish: say so with the manual steps instead of a bare timeout.
     if(action=="restore"&&result.Code==1460)result=(1,Recovery.UnconfirmedJson("ENGINE_TIMEOUT",Recovery.ReadJournal()));
     // The engine exit code must never impersonate the wrapper's pre-engine refusal.
     if(mutation&&result.Code==MutationAdmissionRejectedExit)result=(1,result.Output);
     string output=result.Output;if(mutation)output=SaveMutation(output,operationId,result.Code);else SaveReport(output);Console.WriteLine(output);return result.Code;
    }
    if(args.Length>0){throw new ArgumentException("Unknown CLI command or arguments: "+string.Join(" ",args));}
    openingWindow=true;
    FreeConsole();
    if(catalogUiIdentity==null&&AdminHandoff.Try(minimized))return 0;
    // Single-instance across all versions: if an older build from another folder is still running in tray, close it so versions never stack.
    string selfExe=Path.GetFullPath(Environment.ProcessPath??"");
    if(!string.IsNullOrWhiteSpace(selfExe)&&catalogUiIdentity==null){
     int selfPid=Environment.ProcessId;
     // published builds are named AiDns-v<version>.exe, so match every AiDns* process, not just "AiDns"
     foreach(var p in Process.GetProcesses().Where(x=>{try{return AppInfo.IsOwnExeName(x.ProcessName);}catch{return false;}})){
      using(p){
       try{
        if(p.Id==selfPid)continue;
        string otherPath=null;try{otherPath=p.MainModule?.FileName;}catch{}
        if(!string.IsNullOrWhiteSpace(otherPath)&&!string.Equals(Path.GetFullPath(otherPath),selfExe,StringComparison.OrdinalIgnoreCase)){
         // CloseMainWindow only hides a close-to-tray window, so an instance that is still alive after the grace period is killed.
         try{p.CloseMainWindow();}catch{}
         try{if(!p.WaitForExit(1500)){p.Kill();p.WaitForExit(3000);}}catch{try{p.Kill();}catch{}}
        }
       }catch{}
      }
     }
    }
    string uiInstance="shared"+(catalogUiIdentity==null?"":"-catalog-"+catalogUiIdentity);
    // Create the signal before publishing the first instance via its mutex. An early duplicate
    // can then signal it while the first window is still being constructed.
    EventWaitHandle showEvent;
    try{showEvent=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\"+AppIdentity.StorageName+"Show-"+uiInstance);}
    catch(UnauthorizedAccessException){if(!minimized)ShowRequest.Leave();return 0;}
    using(showEvent){
     Mutex uiMutex;
     bool createdNew;
     try{uiMutex=new Mutex(false,@"Local\"+AppIdentity.StorageName+"UI-"+uiInstance,out createdNew);}
     catch(UnauthorizedAccessException){if(!minimized)ShowRequest.Leave();return 0;}
     using(uiMutex){
      if(!createdNew){if(!minimized)showEvent.Set();return 0;}
      Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
      // Write the stack of UI handler failures to ui-errors.log.
      Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);Application.ThreadException+=(s,e)=>UiDiag.Thread(e.Exception);
      // Judge the previous window session, then mark this one as running.
      CrashGuard.Start();
      // Elevated protected copy ("Start with admin rights" set up by an older version): add the closed-app Claude guard task.
      if(IsAdmin())_=Task.Run(ElevatedStartup.EnsureGuardTaskIfOn);
      bool abortedBusy=false;
      if(WebUiForm.CanUseWebView2()){
       FileLog.Enabled=true;
       FileLog.Write("APP","INFO",$"===== AI DNS v{AppInfo.Version} session start · PID {Environment.ProcessId} · {Environment.OSVersion.VersionString} · admin={IsAdmin()} · exe={Environment.ProcessPath} =====");
       Application.ThreadException+=(s,e)=>FileLog.Exception("APP","UI thread",e.Exception);
       AppDomain.CurrentDomain.UnhandledException+=(s,e)=>{if(e.ExceptionObject is Exception ex)FileLog.Exception("APP","unhandled",ex);};
       TaskScheduler.UnobservedTaskException+=(s,e)=>FileLog.Exception("APP","unobserved task",e.Exception);
       using(var webForm=new WebUiForm(startHidden:minimized)){webForm.RegisterShowEvent(showEvent);Application.Run(webForm);}
       FileLog.Write("APP","INFO","===== session end (clean exit) =====");FileLog.Flush();
      }else{
       using(var form=new MainForm(startHidden:minimized)){form.RegisterShowEvent(showEvent);Application.Run(form);abortedBusy=form.AbortedBusyOnClose;}
      }
      if(!abortedBusy)CrashGuard.MarkClean();
     }
    }
    return 0;
   }catch(Exception e){
    if(openingWindow){
     UiDiag.Enabled=true;UiDiag.Thread(e);
     MessageBox.Show(L.En?"AI DNS could not open. See ui-errors.log in the application data folder.":"Не удалось открыть AI DNS. Подробности записываются в ui-errors.log в папке данных приложения.","AI DNS",MessageBoxButtons.OK,MessageBoxIcon.Error);
    }else Console.Error.WriteLine(e.GetType().Name+": "+e.Message);
    return 1;
   }
  }
 }
}
