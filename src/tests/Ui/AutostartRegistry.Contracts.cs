using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Microsoft.Win32;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  internal static object AutostartRegistryFixture(string nonce) {
   if(!Guid.TryParseExact(nonce,"N",out _)||nonce.Length!=32||nonce!=nonce.ToLowerInvariant())throw new ArgumentException("Registry fixture nonce");
   string key=@"Software\AgDnsTest\RegistryRouting-"+nonce,old=AutostartHelper.KeyName;bool created=false,cleaned=false;
   object enabled=null,on=null,disabled=null,off=null;
   JsonElement Step(string command){var reply=Program.RunAutostartCli(new[]{command});if(reply==null||reply.Value.Code!=0)throw new IOException("Isolated autostart command failed");return JsonSerializer.SerializeToElement(reply.Value.Response);}
   try {
    using(var existing=Registry.CurrentUser.OpenSubKey(key,false))if(existing!=null)throw new IOException("Fresh registry fixture required");
    using(var entry=Registry.CurrentUser.CreateSubKey(key)){if(entry==null)throw new IOException("Cannot create GUID registry fixture");created=true;}
    AutostartHelper.KeyName=AutostartHelper.ResolveFixtureKey(key);
    enabled=Step("--autostart-enable");on=Step("--autostart-status");disabled=Step("--autostart-disable");off=Step("--autostart-status");
   }finally{
    AutostartHelper.KeyName=old;if(created)Registry.CurrentUser.DeleteSubKeyTree(key,false);
    using var remaining=Registry.CurrentUser.OpenSubKey(key,false);cleaned=created&&remaining==null;
    if(cleaned){using var testRoot=Registry.CurrentUser.OpenSubKey(@"Software\AgDnsTest",false);if(testRoot!=null&&testRoot.SubKeyCount==0&&testRoot.ValueCount==0){testRoot.Dispose();Registry.CurrentUser.DeleteSubKey(@"Software\AgDnsTest",false);}}
   }
   return new{Contract="AUTOSTART_REGISTRY_FIXTURE_V1",Nonce=nonce,RegistryKey=@"HKCU\"+key,Enable=enabled,AfterEnable=on,Disable=disabled,AfterDisable=off,CleanupVerified=cleaned};
  }
  public static int RunAutostartRegistryFixture(string nonce) {
   try{Console.WriteLine(JsonSerializer.Serialize(AutostartRegistryFixture(nonce)));return 0;}
   catch(Exception ex){Console.Error.WriteLine("AUTOSTART_REGISTRY_FIXTURE_REFUSED: "+ex.GetType().Name);return 1;}
  }
  public static int RunAutostartRegistryContracts(string productAssembly=null) {
   try {
    string old=AutostartHelper.KeyName;
    foreach(string invalid in new[]{null,"",@"Software\Microsoft\Windows\CurrentVersion\Run",@"Software\AgDnsTest\Run",@"Software\AgDnsTest\RegistryRouting-..",@"Software\AgDnsTest\RegistryRouting-00112233445566778899aabbccddeeff\child"})
     Check(AutostartHelper.ResolveFixtureKey(invalid)==null,"registry routing: invalid CLI fixture key has no live fallback "+invalid);
    AutostartHelper.KeyName=null;
    try{Check(!AutostartHelper.SetEnabled(false),"registry routing: explicit null fixture cannot mutate production Run");}finally{AutostartHelper.KeyName=old;}
    string nonce=Guid.NewGuid().ToString("N"),key=@"Software\AgDnsTest\RegistryRouting-"+nonce,sibling=@"Software\AgDnsTest\RegistryRouting-"+Guid.NewGuid().ToString("N");bool created=false,collisionCreated=false;
    try {
     using(var prior=Registry.CurrentUser.OpenSubKey(sibling,false))if(prior!=null)throw new IOException("Fresh sibling required");
     using(var sentinel=Registry.CurrentUser.CreateSubKey(sibling)){sentinel.SetValue("sentinel","keep");created=true;}
     var answer=JsonSerializer.SerializeToElement(AutostartRegistryFixture(nonce));
     Check(answer.GetProperty("Enable").GetProperty("Success").GetBoolean()&&answer.GetProperty("AfterEnable").GetProperty("Enabled").GetBoolean(),"registry routing: actual shared CLI enable/status uses GUID stand key");
     Check(answer.GetProperty("Disable").GetProperty("Success").GetBoolean()&&!answer.GetProperty("AfterDisable").GetProperty("Enabled").GetBoolean()&&answer.GetProperty("CleanupVerified").GetBoolean(),"registry routing: actual CLI disable/status and exact child cleanup complete");
     Check(answer.GetProperty("RegistryKey").GetString()==@"HKCU\"+key&&AutostartHelper.KeyName==old,"registry routing: exact key receipt and previous stand routing restored");
     using var sentinelAfter=Registry.CurrentUser.OpenSubKey(sibling,false);Check((string)sentinelAfter.GetValue("sentinel")=="keep","registry routing: sibling sentinel survives fixture cleanup");
     using(var collision=Registry.CurrentUser.CreateSubKey(key)){collision.SetValue("sentinel","preexisting");collisionCreated=true;}
     bool refused=false;try{AutostartRegistryFixture(nonce);}catch(IOException){refused=true;}
     using(var existing=Registry.CurrentUser.OpenSubKey(key,false))Check(refused&&(string)existing.GetValue("sentinel")=="preexisting","registry routing: preexisting key refuses without deleting it");
    }finally{if(collisionCreated)Registry.CurrentUser.DeleteSubKeyTree(key,false);if(created)Registry.CurrentUser.DeleteSubKeyTree(sibling,false);using var testRoot=Registry.CurrentUser.OpenSubKey(@"Software\AgDnsTest",false);if(testRoot!=null&&testRoot.SubKeyCount==0&&testRoot.ValueCount==0){testRoot.Dispose();Registry.CurrentUser.DeleteSubKey(@"Software\AgDnsTest",false);}}
    if(productAssembly!=null)CheckAutostartRegistryProduct(productAssembly);
    Console.WriteLine("AUTOSTART_REGISTRY_BOUNDARY_PASS "+passed);return 0;
   }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
  }
  static void CheckAutostartRegistryProduct(string file) {
   var context=new AssemblyLoadContext("registry-routing-"+Guid.NewGuid().ToString("N"),true);
   try {
    var assembly=context.LoadFromAssemblyPath(Path.GetFullPath(file));var helper=assembly.GetType("AntigravityGeminiDns.AutostartHelper",true);
    const BindingFlags flags=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    Check(helper.GetField("KeyName",flags)==null&&helper.GetMethod("OverrideRegistryKeyForTests",flags)==null&&helper.GetMethod("ResolveFixtureKey",flags)==null,"registry product boundary: mutable key/env resolver/partial hook absent");
    Check((string)helper.GetProperty("RegistryKeyName",flags).GetValue(null)==@"Software\Microsoft\Windows\CurrentVersion\Run","registry product boundary: actual compiled product key is fixed");
    byte[] bytes=File.ReadAllBytes(file);Check(bytes.AsSpan().IndexOf(System.Text.Encoding.Unicode.GetBytes("AGDNS_TEST_RUN_KEY"))<0,"registry product boundary: environment redirect token absent from actual product DLL");
    Check(assembly.GetType("AntigravityGeminiDns.OfflineTests",false)==null,"registry product boundary: registry fixtures absent");
   }finally{context.Unload();}
  }
 }
}
