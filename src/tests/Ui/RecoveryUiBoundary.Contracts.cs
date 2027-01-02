using System;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  public static int RunRecoveryUiBoundaryContracts(string productAssembly=null) {
   try {
    using(var form=new MainForm(true)) {
     Check(form.JournalReader!=null&&form.CanRepairSilently!=null,"recovery UI: stand retains both previous configured defaults");
     int reads=0;form.JournalReader=()=>{reads++;return "fixture-journal";};
     Check(form.JournalReadEntryForTest()=="fixture-journal"&&reads==1,"recovery UI: configured journal source is read exactly once");
     form.JournalReader=()=>null;
     Check(form.JournalReadEntryForTest()==null,"recovery UI: an explicit null journal answer is retained");
     form.JournalReader=()=>throw new IOException("fixture-read-failure");bool threw=false;
     try{form.JournalReadEntryForTest();}catch(IOException e){threw=e.Message=="fixture-read-failure";}
     Check(threw,"recovery UI: journal failure propagates to the existing operation cleanup");
     form.JournalReader=null;threw=false;
     try{form.JournalReadEntryForTest();}catch(NullReferenceException){threw=true;}
     Check(threw,"recovery UI: invalid null journal delegate cannot silently fall through to live reads");
     form.JournalReader=()=>null;
     int privileges=0;form.CanRepairSilently=()=>{privileges++;return false;};
     Check(!form.RepairPrivilegeEntryForTest()&&privileges==1,"recovery UI: explicit denied privilege remains denied");
     form.CanRepairSilently=()=>true;
     Check(form.RepairPrivilegeEntryForTest(),"recovery UI: explicit allowed stand privilege remains allowed");
     form.CanRepairSilently=null;threw=false;
     try{form.RepairPrivilegeEntryForTest();}catch(NullReferenceException){threw=true;}
     Check(threw,"recovery UI: invalid null privilege delegate does not use the host token as fallback");
     form.CanRepairSilently=()=>false;form.Show();Application.DoEvents();form.SmokeState("active");
     int mutations=0;form.MutateHook=(action,repair)=>{if(action=="enable"&&repair)mutations++;return Task.CompletedTask;};
     var denied=form.AutoRepairAsync(new HealthReport{Code="fixture"});Pump(denied);
     Check(!denied.Result&&mutations==0,"recovery UI: denied privilege prevents even the synthetic repair entry");
     form.CanRepairSilently=()=>true;var allowed=form.AutoRepairAsync(new HealthReport{Code="fixture"});Pump(allowed);
     Check(allowed.Result&&mutations==1,"recovery UI: allowed privilege admits the ordinary repair path");
     var limited=form.AutoRepairAsync(new HealthReport{Code="fixture"});Pump(limited);
     Check(!limited.Result&&mutations==1,"recovery UI: privilege override cannot bypass the five-minute repair limit");
    }
    if(productAssembly!=null) {
     CheckRecoveryUiProductBoundary(productAssembly);
     CheckMutationProductBoundary(productAssembly);CheckDiagnosticProductBoundary(productAssembly);
     CheckReadOnlyProductBoundary(productAssembly);CheckBrowserProductBoundary(productAssembly);
    }
    Console.WriteLine("RECOVERY_UI_BOUNDARY_PASS "+passed);return 0;
   }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
  }
  static void CheckRecoveryUiProductBoundary(string path) {
   using var stream=File.OpenRead(path);using var pe=new PEReader(stream);var metadata=pe.GetMetadataReader();
   var form=metadata.TypeDefinitions.Select(h=>metadata.GetTypeDefinition(h)).Single(t=>metadata.GetString(t.Name)=="MainForm");
   var members=form.GetFields().Select(h=>metadata.GetString(metadata.GetFieldDefinition(h).Name))
    .Concat(form.GetMethods().Select(h=>metadata.GetString(metadata.GetMethodDefinition(h).Name))).ToArray();
   Check(!members.Intersect(new[]{"JournalReader","CanRepairSilently","ReadRecoveryJournalForTests","OverrideRepairPrivilegeForTests","JournalReadEntryForTest","RepairPrivilegeEntryForTest"}).Any(),
    "recovery product boundary: no journal/privilege delegates, interception points or new accessors");
   Check(members.Contains("ReadRecoveryJournal")&&members.Contains("CanRepairWithoutPrompt"),
    "recovery product boundary: live journal and privilege decisions retain their direct production entry points");
  }
 }
}
