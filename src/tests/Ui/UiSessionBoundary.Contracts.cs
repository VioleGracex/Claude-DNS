using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  public static int RunUiSessionBoundaryContracts(string productAssembly=null){
   string key=@"Software\AgDnsTest\UiSession-"+Guid.NewGuid().ToString("N"),oldKey=AutostartHelper.KeyName;bool created=false;
   try{
    if(Application.HighDpiMode!=HighDpiMode.PerMonitorV2)Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
    Application.EnableVisualStyles();
    using(var prior=Registry.CurrentUser.OpenSubKey(key,false))if(prior!=null)throw new IOException("Fresh GUID fixture required");
    using(var fixture=Registry.CurrentUser.CreateSubKey(key)){if(fixture==null)throw new IOException("GUID fixture unavailable");created=true;}
    AutostartHelper.KeyName=key;int started=NetworkLifetime.Started;
    Check(MainForm.SessionRejectsNullForTest(),"UI session: missing construction policy refuses without a live fallback");
    for(int missing=1;missing<=4;missing++)Check(MainForm.SessionRejectsMissingForTest(missing),"UI session: incomplete stand dependency refuses before building UI "+missing);
    foreach(bool hidden in new[]{false,true})using(var form=new MainForm(true,hidden)){
     Check(form.SessionIsSyntheticForTest&&form.SessionNoSaveForTest,"UI session: legacy smoke constructor selects isolated NoSave session "+hidden);
     Check(form.SessionServicesForTest&&form.SessionReadAdmissionForTest,"UI session: stand receives only fake adapters and no elevated backend "+hidden);
     Check(form.SessionBackgroundAbsentForTest,"UI session: stand creates no tray, startup timers or health subscription "+hidden);
     form.Show();Application.DoEvents();
     Check(form.OffDesktopForTest&&!form.ShowInTaskbar&&form.SessionNetworkForTest()=="synthetic-network","UI session: showing stand retains off-desktop/taskbar/network isolation "+hidden);
     Check(form.SessionBackgroundAbsentForTest&&NetworkLifetime.Started==started,"UI session: constructor and OnShown start no live engine work "+hidden);
    }
    if(productAssembly!=null)CheckUiSessionProductBoundary(productAssembly);
    Console.WriteLine("UI_SESSION_BOUNDARY_PASS "+passed);return 0;
   }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
   finally{AutostartHelper.KeyName=oldKey;if(created)Registry.CurrentUser.DeleteSubKeyTree(key,false);}
  }
  static void CheckUiSessionProductBoundary(string file){
   var context=new AssemblyLoadContext("ui-session-"+Guid.NewGuid().ToString("N"),true);
   try{
    var assembly=context.LoadFromAssemblyPath(Path.GetFullPath(file));var form=assembly.GetType("AntigravityGeminiDns.MainForm",true);
    const BindingFlags instance=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    var constructors=form.GetConstructors(BindingFlags.Public|BindingFlags.Instance);
    Check(constructors.Length==1&&constructors[0].GetParameters().Length==1&&constructors[0].GetParameters()[0].Name=="startHidden"&&constructors[0].GetParameters()[0].ParameterType==typeof(bool)&&Equals(constructors[0].GetParameters()[0].DefaultValue,false),"UI session product: only ordinary optional startup construction is public");
    Check(form.GetField("smoke",instance)==null&&form.GetField("SmokeLocation",BindingFlags.Static|BindingFlags.NonPublic)==null,"UI session product: smoke flag and off-desktop coordinate field are absent");
    var session=form.GetNestedType("IUiSession",BindingFlags.NonPublic);var live=form.GetNestedType("LiveUiSession",BindingFlags.NonPublic);
    Check(session!=null&&session.IsNestedPrivate&&live!=null&&live.IsNestedPrivate,"UI session product: contract and live adapter are private construction policy");
    var field=form.GetField("windowSession",instance);
    Check(field.IsPrivate&&field.IsInitOnly&&field.FieldType==session,"UI session product: selected session reference is private and readonly");
    var core=form.GetConstructors(instance).Single(c=>c.GetParameters().Any(p=>p.ParameterType==session));
    Check(core.IsPrivate,"UI session product: session injection constructor is private");
    Check(!assembly.GetTypes().Any(t=>t.Name.Contains("SyntheticUiSession",StringComparison.Ordinal)||t.Name.StartsWith("Fake",StringComparison.Ordinal)),"UI session product: synthetic session and fake adapters stay outside product");
    var liveObject=Activator.CreateInstance(live,true);
    Check((bool)live.GetProperty("Interactive").GetValue(liveObject)&&!(bool)live.GetProperty("AcceptSyntheticMeasurements").GetValue(liveObject)&&!(bool)live.GetProperty("InitiallyKnown").GetValue(liveObject)&&!(bool)live.GetProperty("ShowWithoutActivation").GetValue(liveObject),"UI session product: live policy preserves interactivity, real measurements and normal initial evidence");
    var point=new Point(-25,67);
    Check((Point)live.GetMethod("FitLocation").Invoke(liveObject,new object[]{point})==point,"UI session product: live policy preserves fitted window location");
    var ctorCalls=B003IL(constructors[0]).Where(i=>i.Operand is MethodBase).Select(i=>(MethodBase)i.Operand).ToArray();
    Check(ctorCalls.Any(m=>m.DeclaringType==live&&m.IsConstructor)&&ctorCalls.Any(m=>m==core),"UI session product: public construction selects live policy and private core");
    var calls=B003IL(core).Where(i=>i.Operand is MethodBase).Select(i=>(MethodBase)i.Operand).ToArray();
    int build=Array.FindIndex(calls,m=>m.Name=="BuildChrome");
    Check(build>=0&&new[]{"CreateBrowserServices","CreateReadOnlyServices","CreateDiagnosticServices"}.All(name=>{int index=Array.FindIndex(calls,m=>m.Name==name);return index>=0&&index<build;}),"UI session product: selected services are initialized before constructing screens");
    Check(!calls.Any(m=>m.IsConstructor&&m.DeclaringType.Name.StartsWith("Live",StringComparison.Ordinal)),"UI session product: core does not construct live adapters as fallback");
    int backend=Array.FindIndex(calls,m=>m.Name=="CreateElevatedBackend"),refresh=Array.FindIndex(calls,m=>m.Name=="RefreshElevatedStartup");
    Check(backend>=0&&refresh>backend,"UI session product: selected elevated backend precedes first refresh");
    foreach(var pair in new[]{(Method:"CreateBrowserServices",Type:"LiveBrowserUiServices"),(Method:"CreateReadOnlyServices",Type:"LiveReadOnlyUiServices"),(Method:"CreateDiagnosticServices",Type:"LiveDiagnosticUiServices"),(Method:"CreateElevatedBackend",Type:"LiveElevatedStartupBackend")})
     Check(B003IL(live.GetMethod(pair.Method)).Any(i=>i.Operand is ConstructorInfo c&&c.DeclaringType.Name==pair.Type),"UI session product: live factory retains "+pair.Type);
    var bytes=File.ReadAllBytes(file);
    Check(new[]{"synthetic-network","agdns-smoke-history-"}.All(text=>bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(text))<0),"UI session product: synthetic network/history literals are absent");
   }finally{context.Unload();}
  }
 }
}
