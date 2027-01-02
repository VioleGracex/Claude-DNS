using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  public static int RunTrustDependencyContracts(string productAssembly=null) {
   try {
    RunImageDependencyContracts();RunRevocationDependencyContracts();
    if(productAssembly!=null) {
     CheckTrustDependencyProductBoundary(productAssembly);
     string id=new string('a',32),machine=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),AppIdentity.StorageName,"operation-"+id+".json");
     string user=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),AppIdentity.StorageName);
     CheckDurablePathProductBoundary(productAssembly,id,machine,user);CheckRecoveryUiProductBoundary(productAssembly);
     CheckMutationProductBoundary(productAssembly);CheckDiagnosticProductBoundary(productAssembly);
     CheckReadOnlyProductBoundary(productAssembly);CheckBrowserProductBoundary(productAssembly);
    }
    Console.WriteLine("TRUST_DEPENDENCY_BOUNDARY_PASS "+passed);return 0;
   }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
  }
  static void RunImageDependencyContracts() {
   Check(!Program.IsAdmin(),"image dependency: fixture requires non-elevated process and explicit temporary roots");
   string fixture=Path.Combine(Path.GetTempPath(),"agdns-trust-image-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(fixture);
   Console.WriteLine("TRUST_IMAGE_FIXTURE_RETAINED "+fixture);
   string good=Path.Combine(fixture,"good.exe"),other=Path.Combine(fixture,"other.exe");byte[] bytes={1,2,3,4,5};File.WriteAllBytes(good,bytes);File.WriteAllBytes(other,new byte[]{9,9,9});
   var saved=ScriptStore.ImagePathProvider;
   try {
    int calls=0;ScriptStore.ImagePathProvider=()=>{calls++;return good;};
    Check(ScriptStore.ImagePathEntryForTest()==good&&calls==1,"image dependency: override invoked once with exact result");
    ScriptStore.CheckRunningImage(bytes,ScriptStore.ImagePathEntryForTest());
    Check(calls==2,"image dependency: equal mapped bytes accepted");
    foreach(string answer in new[]{null,"",Path.Combine(fixture,"missing.exe")}) {
     ScriptStore.ImagePathProvider=()=>answer;
     Check(ScriptStore.ImagePathEntryForTest()==answer,"image dependency: explicit null/empty/missing answer retained");
     ScriptStore.CheckRunningImage(bytes,ScriptStore.ImagePathEntryForTest());
    }
    ScriptStore.ImagePathProvider=()=>other;string stage=Path.Combine(fixture,"mismatch");bool refused=false;
    try{ScriptStore.Prepare(true,stage,null);}catch(IOException e){refused=e.Message.StartsWith("SCRIPT_TAMPERED",StringComparison.Ordinal);}
    Check(refused&&Directory.Exists(stage)&&!Directory.EnumerateFiles(stage,"*",SearchOption.AllDirectories).Any(),"image dependency: actual staging rejects mismatched identity before writing staged files");
    ScriptStore.ImagePathProvider=()=>throw new IOException("fixture-image-failure");stage=Path.Combine(fixture,"throw");refused=false;
    try{ScriptStore.Prepare(true,stage,null);}catch(IOException e){refused=e.Message=="fixture-image-failure";}
    Check(refused&&!Directory.EnumerateFiles(stage,"*",SearchOption.AllDirectories).Any(),"image dependency: provider failure propagates without native fallback or staged files");
    ScriptStore.ImagePathProvider=null;stage=Path.Combine(fixture,"null-delegate");refused=false;
    try{ScriptStore.Prepare(true,stage,null);}catch(NullReferenceException){refused=true;}
    Check(refused&&!Directory.EnumerateFiles(stage,"*",SearchOption.AllDirectories).Any(),"image dependency: null provider cannot fall back to real image");
    ScriptStore.ImagePathProvider=()=>throw new IOException("provider-must-not-run");
    var explicitImage=ScriptStore.Prepare(true,Path.Combine(fixture,"explicit"),other);
    Check(File.ReadAllBytes(explicitImage.ExePath).SequenceEqual(new byte[]{9,9,9}),"image dependency: explicit executable source bypasses provider as before");
    var ordinary=ScriptStore.Prepare(false,Path.Combine(fixture,"ordinary"),null);
    Check(!ordinary.Elevated,"image dependency: ordinary staging does not consult elevated identity provider");
    ScriptStore.ImagePathProvider=saved;
    var prepared=ScriptStore.Prepare(true,Path.Combine(fixture,"live-image"),null);ScriptStore.Verify(prepared);
    Check(prepared.Elevated&&File.Exists(prepared.ExePath),"image dependency: real kernel identity admits isolated explicit-root staging");
    File.AppendAllText(prepared.Script("Engine.ps1"),"\n# fixture tamper\n");refused=false;
    try{ScriptStore.Verify(prepared);}catch(IOException e){refused=e.Message.StartsWith("SCRIPT_TAMPERED",StringComparison.Ordinal);}
    Check(refused,"image dependency: later independent verifier still detects staged-file change");
   }finally{ScriptStore.ImagePathProvider=saved;}
  }
  static void CheckTrustDependencyProductBoundary(string file) {
   var context=new AssemblyLoadContext("trust-dependencies-"+Guid.NewGuid().ToString("N"),true);
   try {
    var assembly=context.LoadFromAssemblyPath(Path.GetFullPath(file));const BindingFlags flags=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    Type TypeOf(string name)=>assembly.GetType("AntigravityGeminiDns."+name,true);
    MethodInfo Method(string type,string method)=>TypeOf(type).GetMethod(method,flags);
    foreach(var item in new[]{
     (Type:"ScriptStore",Forbidden:new[]{"ImagePathProvider","OverrideImagePathForTests","ImagePathEntryForTest"}),
     (Type:"CertRevocation",Forbidden:new[]{"Checker","Now","OverrideRevocationForTests","OverrideRevocationTimeForTests","Forget","RevocationTimeEntryForTest"})}) {
     var type=TypeOf(item.Type);var members=type.GetFields(flags).Select(x=>x.Name).Concat(type.GetMethods(flags).Select(x=>x.Name));
     Check(!members.Intersect(item.Forbidden).Any(),"trust product boundary: no mutable callback, reset or test entry in "+item.Type);
    }
    bool Calls(string type,string method,string owner,string target)=>B003IL(Method(type,method)).Any(i=>i.Operand is MethodBase m&&m.DeclaringType.FullName==owner&&m.Name==target);
    Check(Calls("ScriptStore","ImagePath","AntigravityGeminiDns.ScriptStore","RunningImagePath"),"trust product boundary: compiled image default calls kernel image resolver");
    Check(Calls("CertRevocation","Revocation","AntigravityGeminiDns.CertRevocation","Live"),"trust product boundary: compiled revocation default calls live checker directly");
    Check(Calls("CertRevocation","RevocationNow","System.DateTime","get_UtcNow"),"trust product boundary: compiled clock default reads UTC directly");
    Check((string)Method("ScriptStore","ImagePath").Invoke(null,null)==ScriptStore.RunningImagePath(),"trust product boundary: actual DLL image resolver matches current kernel identity");
    var before=DateTime.UtcNow;var actual=(DateTime)Method("CertRevocation","RevocationNow").Invoke(null,null);var after=DateTime.UtcNow;
    Check(actual.Kind==DateTimeKind.Utc&&actual>=before&&actual<=after,"trust product boundary: actual DLL clock returns current UTC");
   }finally{context.Unload();}
  }
 }
}
