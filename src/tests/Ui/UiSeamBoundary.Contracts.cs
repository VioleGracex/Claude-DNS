using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Windows.Forms;
using Microsoft.Win32;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  public static int RunUiSeamBoundaryContracts(string productAssembly=null){
   string key=@"Software\AgDnsTest\UiSeams-"+Guid.NewGuid().ToString("N"),oldKey=AutostartHelper.KeyName;
   bool oldLanguage=L.En,created=false;
   try{
    if(Application.HighDpiMode!=HighDpiMode.PerMonitorV2)Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
    Application.EnableVisualStyles();
    using(var prior=Registry.CurrentUser.OpenSubKey(key,false))if(prior!=null)throw new IOException("Fresh GUID fixture required");
    using(var fixture=Registry.CurrentUser.CreateSubKey(key)){if(fixture==null)throw new IOException("GUID fixture unavailable");created=true;}
    AutostartHelper.KeyName=key;
    foreach(var group in UiSeamMemberGroups){
     var type=typeof(MainForm).Assembly.GetType("AntigravityGeminiDns."+group.Type,true);
     var names=type.GetMembers(BindingFlags.Static|BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic).Select(m=>m.Name).ToArray();
     Check(group.Names.All(names.Contains),"UI seam stand: retains extracted members of "+group.Type);
    }
    using(var form=new MainForm(true)){
     int calls=0;form.WorkAreaForTest=()=>{calls++;return new Rectangle(0,0,1024,768);};
     Check(!form.IsHandleCreated,"work area: constructor leaves the native handle uncreated");
     form.FixWindowSizeForTest();Check(calls==0&&!form.FixingWindowForTest,"work area: no-handle guard does not invoke override");
     form.Show();Application.DoEvents();
     calls=0;form.FixWindowSizeForTest();Check(calls==1&&form.FixedWindowForTest&&form.OffDesktopForTest,"work area: one captured override per fit and smoke window remains off desktop");
     form.WorkAreaForTest=null;
     Check(form.WindowWorkAreaForTest()==Screen.FromControl(form).WorkingArea,"work area: absent override returns the actual monitor working area");
     form.WorkAreaForTest=()=>throw new InvalidOperationException("work-area-fixture");
     bool threw=false;try{form.FixWindowSizeForTest();}catch(InvalidOperationException ex){threw=ex.Message=="work-area-fixture";}
     Check(threw&&!form.FixingWindowForTest,"work area: callback failure propagates and releases reentry guard");
     calls=0;form.WorkAreaForTest=()=>{calls++;form.FixWindowSizeForTest();return new Rectangle(-1280,-720,1280,720);};
     form.FixWindowSizeForTest();Check(calls==1&&!form.FixingWindowForTest&&form.FixedWindowForTest,"work area: nested fit is refused and negative-origin work area stays valid");
     form.WindowState=FormWindowState.Minimized;calls=0;form.FixWindowSizeForTest();
     Check(calls==0&&!form.FixingWindowForTest,"work area: minimized guard does not read the override");
     form.WindowState=FormWindowState.Normal;
     foreach(var area in new[]{new Rectangle(0,0,640,480),new Rectangle(0,0,3840,2160)}){
      form.FitWorkAreaForTest(area);Application.DoEvents();
      Check(form.FixedWindowForTest&&form.Width<=area.Width&&form.Height<=area.Height&&form.AdaptiveViewportForTest,"work area: fitting retains accepted bounds and viewport "+area.Size);
     }
    }
    RunCompactDesignTests();
    if(productAssembly!=null)CheckUiSeamProductBoundary(productAssembly);
    Console.WriteLine("UI_SEAM_BOUNDARY_PASS "+passed);return 0;
   }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
   finally{AutostartHelper.KeyName=oldKey;L.En=oldLanguage;if(created)Registry.CurrentUser.DeleteSubKeyTree(key,false);}
  }
  static void CheckUiSeamProductBoundary(string file){
   using(var stream=File.OpenRead(file))using(var pe=new PEReader(stream)){
    var metadata=pe.GetMetadataReader();var types=metadata.TypeDefinitions.Select(h=>metadata.GetTypeDefinition(h)).ToArray();
    foreach(var group in UiSeamMemberGroups){
     var type=types.Single(t=>metadata.GetString(t.Name)==group.Type);
     var names=type.GetMethods().Select(h=>metadata.GetString(metadata.GetMethodDefinition(h).Name))
      .Concat(type.GetFields().Select(h=>metadata.GetString(metadata.GetFieldDefinition(h).Name)))
      .Concat(type.GetProperties().Select(h=>metadata.GetString(metadata.GetPropertyDefinition(h).Name))).ToArray();
     Check(!names.Intersect(group.Names,StringComparer.Ordinal).Any(),"UI seam product: extracted members absent from "+group.Type);
    }
    var allNames=types.SelectMany(t=>t.GetMethods().Select(h=>metadata.GetString(metadata.GetMethodDefinition(h).Name))
     .Concat(t.GetFields().Select(h=>metadata.GetString(metadata.GetFieldDefinition(h).Name)))).ToArray();
    Check(!allNames.Any(n=>n.Contains("ForTest",StringComparison.Ordinal)),"UI seam product: no compiled ForTest fields, methods or optional partial hooks");
    Check(!types.Any(t=>metadata.GetString(t.Name)=="OfflineTests"),"UI seam product: stand remains excluded");
   }
   var context=new AssemblyLoadContext("ui-seam-"+Guid.NewGuid().ToString("N"),true);
   try{
    var assembly=context.LoadFromAssemblyPath(Path.GetFullPath(file));var form=assembly.GetType("AntigravityGeminiDns.MainForm",true);
    const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
    var calls=B003IL(form.GetMethod("WindowWorkArea",flags)).Where(i=>i.Operand is MethodBase).Select(i=>(MethodBase)i.Operand).ToArray();
    Check(calls.Any(m=>m.DeclaringType==typeof(Screen)&&m.Name=="FromControl")&&calls.Any(m=>m.DeclaringType==typeof(Screen)&&m.Name=="get_WorkingArea")&&!calls.Any(m=>m.Name=="Invoke"),"work area product: actual compiled path uses Screen.FromControl.WorkingArea without a delegate");
    Check(B003IL(form.GetMethod("FixWindowSize",flags)).Any(i=>i.Operand is MethodBase m&&m.Name=="WindowWorkArea"),"work area product: live fit uses the compiled monitor path");
   }finally{context.Unload();}
  }
 }
}
