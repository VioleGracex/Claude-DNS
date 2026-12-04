using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Windows.Forms;
using AntigravityGeminiDns;

// No application entry point, Prepare, UI or OS clipboard calls in managed-only mode.
static class B0Checks {
 static readonly BindingFlags Internal=BindingFlags.Static|BindingFlags.NonPublic;
 static int passed;
 static object Call(Type type,string method,params object[] args){
  try{return type.GetMethod(method,Internal).Invoke(null,args);}catch(TargetInvocationException e){throw e.InnerException;}
 }
 static void Check(bool ok,string name){if(!ok)throw new Exception("FAIL "+name);passed++;Console.WriteLine("PASS "+name);}
 static bool Throws(Action a,string message){try{a();return false;}catch(Exception e){return e.Message.StartsWith(message,StringComparison.Ordinal);}}
 static string Root(bool requested,bool actual,string direct,string env)=>(string)Call(typeof(ScriptStore),"ResolveRoot",requested,actual,direct,env);
 static void Round(Func<IDataObject> capture,Action<string> write,Func<string> read,Action<DataObject> restore,Action fault=null)=>Call(typeof(UiSurfaceCheck),"ClipboardRoundTrip",capture,write,read,restore,fault);
 static DataObject Sample(){var d=new DataObject();d.SetData(DataFormats.UnicodeText,false,"before text");d.SetData(DataFormats.Html,false,"<b>before</b>");d.SetData("B0.Bytes",false,new byte[]{3,1,4});return d;}
 static bool Same(IDataObject a,IDataObject b){
  if(a==null||b==null)return a==null&&b==null;
  var keys=a.GetFormats(false).OrderBy(x=>x).ToArray();
  return keys.SequenceEqual(b.GetFormats(false).OrderBy(x=>x))&&keys.All(k=>{
   var x=a.GetData(k,false);var y=b.GetData(k,false);return x is byte[] bytes?y is byte[] other&&bytes.SequenceEqual(other):Equals(x,y);
  });
 }
 static void Managed(){
  string scratch=Path.Combine(Path.GetTempPath(),"b0-resolve-only");
  string normal=Root(false,false,null,null),protectedRoot=Root(true,true,null,null);
  Check(Root(false,false,null,scratch)==scratch,"non-elevated environment root selected");
  Check(Root(true,false,null,scratch)==protectedRoot,"elevated intent ignores environment root");
  Check(Root(false,true,null,scratch)==protectedRoot,"actual elevation overrides false request");
  Check(Root(true,true,null,scratch)==protectedRoot,"actual elevation ignores environment root");
  Check(Root(false,false,scratch,normal)==scratch,"explicit root takes precedence");
  Check(Root(true,false,scratch,null)==scratch,"existing non-elevated elevated-copy simulation retained");
  Check(Throws(()=>Root(true,true,scratch,null),"ELEVATED_TEST_ROOT_FORBIDDEN"),"actual elevated explicit override refused");
  Check(Throws(()=>Root(false,true,scratch,null),"ELEVATED_TEST_ROOT_FORBIDDEN"),"false request cannot bypass elevated override refusal");
  Check(Throws(()=>Root(false,false,null,"relative"),"TEST_ROOT_MUST_BE_ABSOLUTE"),"relative environment root refused");
  Check(Throws(()=>Root(false,false,"relative",null),"TEST_ROOT_MUST_BE_ABSOLUTE"),"relative explicit root refused");
  string prior=Environment.GetEnvironmentVariable(ScriptStore.TestRootVariable);
  try{
   Environment.SetEnvironmentVariable(ScriptStore.TestRootVariable,scratch);
   Call(typeof(ScriptStore),"RemoveElevatedTestEnvironment",false);
   Check(Environment.GetEnvironmentVariable(ScriptStore.TestRootVariable)==scratch,"non-elevated environment retained");
   Call(typeof(ScriptStore),"RemoveElevatedTestEnvironment",true);
   var child=new ProcessStartInfo("not-started"){UseShellExecute=false};
   Check(!child.Environment.ContainsKey(ScriptStore.TestRootVariable),"elevated writer environment omits test root (no child launched)");
  }finally{Environment.SetEnvironmentVariable(ScriptStore.TestRootVariable,prior);}
  var acl=ScriptStore.BuildProtectedAcl();
  var rules=acl.GetAccessRules(true,false,typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToArray();
  var userRights=rules.Single(x=>x.IdentityReference.Value=="S-1-5-32-545").FileSystemRights;
  Check(acl.AreAccessRulesProtected&&rules.Length==3&&(userRights&~FileSystemRights.Synchronize)==FileSystemRights.ReadAndExecute,"protected ACL retains Users read/execute and no inherited rules");
  Check(ScriptStore.EmbeddedHashes().Count==4&&ScriptStore.EmbeddedHashes().All(x=>x.Value.Length==64),"embedded resources/hash checks retained");
  foreach(string fault in new[]{"none","write","after-write","read","mismatch"}){
   IDataObject state=Sample();var original=state;int restored=0;
   bool threw=Throws(()=>Round(()=>state,s=>{state=new DataObject(DataFormats.UnicodeText,s);if(fault=="write")throw new Exception("injected");},()=>{if(fault=="read")throw new Exception("injected");return fault=="mismatch"?"bad":"agdns-ui-check";},d=>{state=d;restored++;},()=>{if(fault=="after-write")throw new Exception("injected");}),fault=="mismatch"?"clipboard round-trip mismatch":"injected");
   Check(threw==(fault!="none")&&restored==1&&Same(original,state),"clipboard in-memory multiformat restore: "+fault);
  }
  {
   IDataObject state=null;int restore=0;
   Check(Throws(()=>Round(()=>state,s=>state=new DataObject(s),()=>"",d=>{state=d;restore++;},()=>throw new Exception("injected")),"injected")&&state==null&&restore==1,"empty clipboard restored after fault");
  }
  foreach(bool throwOnRead in new[]{false,true}){
   int writes=0,restores=0;
   Check(Throws(()=>Round(()=>new Unreadable(throwOnRead),s=>writes++,()=>"",d=>restores++),"clipboard format cannot be copied")&&writes==0&&restores==0,"unreadable/null clipboard format skips before mutation: "+throwOnRead);
  }
  Check(Throws(()=>Round(()=>throw new Exception("capture fault"),s=>throw new Exception("unexpected write"),()=>"",d=>throw new Exception("unexpected restore")),"capture fault"),"capture error propagates before mutation");
  Check(Throws(()=>Round(()=>Sample(),s=>{},()=>"agdns-ui-check",d=>throw new Exception("restore fault")),"restore fault"),"restoration failure is a failing check");
  {
   var bytes=new byte[]{1,2};var data=new DataObject();data.SetData("bytes",false,bytes);DataObject restored=null;
   Round(()=>data,s=>{},()=>"agdns-ui-check",d=>restored=d,()=>bytes[0]=9);
   Check(((byte[])restored.GetData("bytes",false)).SequenceEqual(new byte[]{1,2}),"clipboard byte snapshot detached before overwrite");
  }
  {
   var stream=new MemoryStream(new byte[]{7,8,9});stream.Position=1;var data=new DataObject();data.SetData("stream",false,stream);DataObject restored=null;long position=-1;
   Round(()=>data,s=>{},()=>"agdns-ui-check",d=>restored=d,()=>{position=stream.Position;stream.Dispose();});
   var copy=(MemoryStream)restored.GetData("stream",false);
   Check(position==1&&copy.Position==0&&copy.ToArray().SequenceEqual(new byte[]{7,8,9}),"clipboard stream snapshot survives owner disposal and preserves source position");
  }
  Console.WriteLine("MANAGED_CHECKS_PASS count="+passed+" proof=IN_MEMORY_AND_READ_ONLY no_native_acceptance=true");
 }
 sealed class Unreadable: IDataObject {
  readonly bool raises;public Unreadable(bool value){raises=value;}
  public object GetData(string format,bool autoConvert){if(raises)throw new Exception("unreadable");return null;}
  public object GetData(string format)=>GetData(format,false);public object GetData(Type type)=>GetData(type.Name,false);
  public string[] GetFormats()=>GetFormats(false);public string[] GetFormats(bool autoConvert)=>new[]{"opaque"};
  public bool GetDataPresent(string f,bool a)=>true;public bool GetDataPresent(string f)=>true;public bool GetDataPresent(Type t)=>true;
  public void SetData(string f,bool a,object o)=>throw new NotSupportedException();public void SetData(string f,object o)=>throw new NotSupportedException();public void SetData(Type t,object o)=>throw new NotSupportedException();public void SetData(object o)=>throw new NotSupportedException();
 }
 static string Hash(byte[] bytes)=>ScriptStore.Sha256(bytes);
 static SortedDictionary<string,string> ClipboardManifest(){
  var result=new SortedDictionary<string,string>(StringComparer.Ordinal);var data=Clipboard.GetDataObject();
  if(data==null)return result;
  foreach(string format in data.GetFormats(false)){
   object value=data.GetData(format,false);byte[] bytes;
   if(value is string text)bytes=System.Text.Encoding.UTF8.GetBytes(text);
   else if(value is byte[] raw)bytes=raw;
   else if(value is string[] strings)bytes=JsonSerializer.SerializeToUtf8Bytes(strings);
   else if(value is System.Collections.Specialized.StringCollection paths)bytes=JsonSerializer.SerializeToUtf8Bytes(paths.Cast<string>().ToArray());
   else if(value is System.Drawing.Image image){using var ms=new MemoryStream();image.Save(ms,System.Drawing.Imaging.ImageFormat.Png);bytes=ms.ToArray();}
   else if(value is Stream stream&&stream.CanSeek){long pos=stream.Position;try{stream.Position=0;using var ms=new MemoryStream();stream.CopyTo(ms);bytes=ms.ToArray();}finally{stream.Position=pos;}}
   else throw new InvalidOperationException("Cannot safely fingerprint clipboard format: "+format);
   result[format]=value.GetType().FullName+":"+Hash(bytes);
  }
  return result;
 }
 static void Native(string disposableSid,string ownerSid,string output){
  var identity=WindowsIdentity.GetCurrent();
  if(identity.User.Value!=disposableSid||disposableSid==ownerSid||new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))throw new InvalidOperationException("DISPOSABLE_NON_ELEVATED_PROFILE_REQUIRED");
  if(!Directory.Exists(output))throw new DirectoryNotFoundException(output);
  var before=ClipboardManifest();
  File.WriteAllText(Path.Combine(output,"clipboard-before.json"),JsonSerializer.Serialize(before));
  string stage=Path.Combine(output,"staging");string previous=Environment.GetEnvironmentVariable(ScriptStore.TestRootVariable);
  try{
   Environment.SetEnvironmentVariable(ScriptStore.TestRootVariable,stage);
   var prepared=ScriptStore.Prepare(false);ScriptStore.Verify(prepared);
   Check(prepared.Directory.StartsWith(stage+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"native staging confined to test root");
   File.AppendAllText(prepared.Script("Engine.ps1"),"\n# B0-02 deliberate tamper");
   Check(Throws(()=>ScriptStore.Verify(prepared),"SCRIPT_TAMPERED"),"native script tamper refused");
   prepared=ScriptStore.Prepare(false);ScriptStore.Verify(prepared);
   File.Delete(prepared.Script("Integration.ps1"));
   Check(Throws(()=>ScriptStore.Verify(prepared),"SCRIPT_TAMPERED"),"native missing script refused");
   prepared=ScriptStore.Prepare(false);ScriptStore.Verify(prepared);
   Check(true,"native restaging heals tampered/missing scripts with embedded bytes");
   var simulated=ScriptStore.Prepare(true,Path.Combine(stage,"simulated-copy"),typeof(ScriptStore).Assembly.Location);
   ScriptStore.Verify(simulated);File.AppendAllText(simulated.ExePath,"tamper");
   Check(Throws(()=>ScriptStore.Verify(simulated),"SCRIPT_TAMPERED"),"non-elevated simulated exe tamper refused");
   simulated=ScriptStore.Prepare(true,Path.Combine(stage,"simulated-copy"),typeof(ScriptStore).Assembly.Location);ScriptStore.Verify(simulated);
   int writes=0;
   int ok=(int)Call(typeof(UiSurfaceCheck),"Run",(Action)(()=>writes++));
   var positive=ClipboardManifest();File.WriteAllText(Path.Combine(output,"clipboard-after-positive.json"),JsonSerializer.Serialize(positive));
   Check(ok==0&&writes==1&&before.SequenceEqual(positive),"native positive UI surfaces restore every clipboard format");
   writes=0;
   int negative=(int)Call(typeof(UiSurfaceCheck),"Run",(Action)(()=>{writes++;throw new Exception("B0_02_INJECTED_AFTER_CLIPBOARD_WRITE");}));
   var after=ClipboardManifest();File.WriteAllText(Path.Combine(output,"clipboard-after-negative.json"),JsonSerializer.Serialize(after));
   Check(negative==1&&writes==1&&before.SequenceEqual(after),"native injected mid-surface exception fails check and restores clipboard");
   Console.WriteLine("NATIVE_NARROW_PASS (no full gate or writer launched)");
  }finally{
   Environment.SetEnvironmentVariable(ScriptStore.TestRootVariable,previous);
   File.WriteAllText(Path.Combine(output,"clipboard-after-finally.json"),JsonSerializer.Serialize(ClipboardManifest()));
  }
 }
 static void RequireGuest(string disposableSid,string ownerSid,bool elevated){
  var identity=WindowsIdentity.GetCurrent();
  if(identity.User.Value!=disposableSid||disposableSid==ownerSid||new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)!=elevated)throw new InvalidOperationException("DISPOSABLE_GUEST_TOKEN_REQUIRED");
 }
 static void SeedClipboard(string sid,string owner,string output){
  RequireGuest(sid,owner,false);
  var sample=new DataObject();sample.SetData(DataFormats.UnicodeText,false,"B0-02 native clipboard \u0434\u043e \u043f\u0440\u043e\u0432\u0435\u0440\u043a\u0438");
  sample.SetData(DataFormats.Html,false,"<b>B0-02 native HTML</b>");sample.SetData(DataFormats.Rtf,false,@"{\rtf1\ansi B0-02 native RTF}");
  Clipboard.SetDataObject(sample,true,10,100);
  File.WriteAllText(Path.Combine(output,"clipboard-seed.json"),JsonSerializer.Serialize(ClipboardManifest()));
  Console.WriteLine("NATIVE_MULTIFORMAT_CLIPBOARD_SEEDED");
 }
 static void ElevatedRootCheck(string sid,string owner,string output){
  RequireGuest(sid,owner,true);
  string root=Path.Combine(output,"elevated-override-must-not-exist");
  Check(!Directory.Exists(root),"fresh refused elevated test root");
  string previous=Environment.GetEnvironmentVariable(ScriptStore.TestRootVariable);
  try{
   Environment.SetEnvironmentVariable(ScriptStore.TestRootVariable,root);
   Check(Throws(()=>ScriptStore.Prepare(false,root),"ELEVATED_TEST_ROOT_FORBIDDEN"),"actual elevated process refuses explicit root despite false requested elevation");
   Check(!Directory.Exists(root),"actual elevated refusal caused zero staging writes");
   Check(Environment.GetEnvironmentVariable(ScriptStore.TestRootVariable)==null,"actual elevated Prepare removed inherited test override");
   var child=new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),@"WindowsPowerShell\v1.0\powershell.exe")){UseShellExecute=false,CreateNoWindow=true};
   child.Environment["PSModulePath"]=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),@"WindowsPowerShell\v1.0\Modules");
   foreach(var arg in new[]{"-NoProfile","-NonInteractive","-Command","if($null -eq $env:AGDNS_TEST_STAGING_ROOT){exit 0}else{exit 9}"})child.ArgumentList.Add(arg);
   using(var p=Process.Start(child)){
    if(!p.WaitForExit(5000)){p.Kill(true);p.WaitForExit(5000);throw new TimeoutException("ENVIRONMENT_CHILD_TIMEOUT");}
    Check(p.ExitCode==0,"real elevated PowerShell child inherits no test root (no engine action)");
   }
   File.WriteAllText(Path.Combine(output,"elevated-root-check.json"),JsonSerializer.Serialize(new{identity=WindowsIdentity.GetCurrent().User.Value,elevated=true,rootExists=Directory.Exists(root),writerActionLaunched=false,pass=true}));
  }finally{Environment.SetEnvironmentVariable(ScriptStore.TestRootVariable,previous);}
 }
 [STAThread] static int Main(string[] args){try{
  if(args.Length==0||args.SequenceEqual(new[]{"--managed-only"})){Managed();return 0;}
  if(args.Length==4&&args[0]=="--native"){Native(args[1],args[2],args[3]);return 0;}
  if(args.Length==4&&args[0]=="--seed-clipboard"){SeedClipboard(args[1],args[2],args[3]);return 0;}
  if(args.Length==4&&args[0]=="--elevated-root-check"){ElevatedRootCheck(args[1],args[2],args[3]);return 0;}
  throw new ArgumentException("Unknown arguments; native checks require the separately guarded acceptance runner");
 }catch(Exception e){Console.WriteLine(e);return 1;}}
}
