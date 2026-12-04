using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  static readonly string[] UiKitComponentTypes={"AppSettings","UiDiag","Theme","Latency","Motion","Anim","Branding","DarkColors","Surface","RoundPanel","LogoBox","PillButton","ToggleRow","IconKind","Icons","RowKit","PathLabel","LinkRow","ServiceArtwork","Segmented","ServicePicker","ContextLabel","MetricLabel","TelemetryData","ProfileTelemetry","PillSelect","BenchRow","BenchTable","NavBar"};
  public static int RunUiKitBoundaryContracts(string productAssembly=null){
   bool oldDiagnostics=UiDiag.Enabled,oldMotion=Motion.Enabled;
   try{
    if(Application.HighDpiMode!=HighDpiMode.PerMonitorV2)Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
    UiDiag.Enabled=false;Motion.Enabled=false;
    using(var segmented=new Segmented())using(var picker=new ServicePicker())using(var bitmap=new Bitmap(16,16)){
     var graphics=Graphics.FromImage(bitmap);graphics.Dispose();
     int before=segmented.PaintFailures;segmented.InjectPaintFailureForTest(graphics);
     Check(segmented.PaintFailures==before+1,"UI kit stand: segmented paint failure is caught and observed exactly once");
     before=picker.PaintFailures;picker.InjectPaintFailureForTest(graphics);
     Check(picker.PaintFailures==before+1,"UI kit stand: service picker paint failure is caught and observed exactly once");
    }
    Check(ProfileTelemetry.MinBoardUnits<=95,"UI kit stand: three-band telemetry layout fits compact card");
    Check(UiKitComponentTypes.All(name=>typeof(MainForm).Assembly.GetType("AntigravityGeminiDns."+name)!=null),"UI kit stand: all 29 component types retain identity");
    if(productAssembly!=null)CheckUiKitProductBoundary(productAssembly);
    Console.WriteLine("UIKIT_BOUNDARY_PASS "+passed);return 0;
   }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
   finally{UiDiag.Enabled=oldDiagnostics;Motion.Enabled=oldMotion;}
  }
  static void CheckUiKitProductBoundary(string file){
   var context=new AssemblyLoadContext("ui-kit-"+Guid.NewGuid().ToString("N"),true);
   try{
    var assembly=context.LoadFromAssemblyPath(Path.GetFullPath(file));
    const BindingFlags flags=BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.DeclaredOnly;
    Check(UiKitComponentTypes.All(name=>assembly.GetType("AntigravityGeminiDns."+name)!=null),"UI kit product: all 29 original component identities remain");
    foreach(string name in new[]{"Segmented","ServicePicker"}){
     var type=assembly.GetType("AntigravityGeminiDns."+name,true);
     Check(type.GetField("PaintFailures",flags)==null&&type.GetMethod("RecordPaintFailureForTests",flags)==null&&type.GetMethod("InjectPaintFailureForTest",flags)==null,"UI kit product: no paint counter or observation hook in "+name);
     var paint=type.GetMethod("OnPaint",flags);
     Check(paint.GetMethodBody().ExceptionHandlingClauses.Any(c=>c.Flags==ExceptionHandlingClauseOptions.Clause&&c.CatchType==typeof(Exception)),"UI kit product: paint exception guard retained in "+name);
     Check(B003IL(paint).Any(i=>i.Operand is MethodBase m&&m.DeclaringType.FullName=="AntigravityGeminiDns.UiDiag"&&m.Name=="Paint"),"UI kit product: paint failure still reports through live UiDiag in "+name);
    }
    var telemetry=assembly.GetType("AntigravityGeminiDns.ProfileTelemetry",true);
    var layouts=telemetry.GetMethods(flags).Where(m=>m.Name=="SpreadLabelRects"||m.Name=="PaintSpread").ToArray();
    Check(layouts.Length==2,"UI kit product: PaintSpread and SpreadLabelRects retained in ProfileTelemetry");
   }finally{context.Unload();}
  }
 }
}
