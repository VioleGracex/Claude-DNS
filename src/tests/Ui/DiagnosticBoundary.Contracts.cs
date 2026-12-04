using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  public static int RunDiagnosticBoundaryContracts(string productAssembly=null) {
   try {
    int started=NetworkLifetime.Started;
    using(var empty=new MainForm(true)) {
     empty.JournalReader=()=>null;
     Pump(empty.DoctorForTest());Pump(empty.SupportReportForTest());
     Check(!empty.DoctorRunningForTest&&!empty.ReportRunningForTest&&!empty.Busy&&NetworkLifetime.Started==started,
      "diagnostic boundary: unset fake providers release guards without live fallback");
     empty.CatalogRevisionSource=()=>null;
     Check(empty.DiagnosticTestServices.CatalogRevision()==null,"diagnostic boundary: an explicit null catalog answer is preserved");
    }
    using(var form=new MainForm(true)) {
     form.JournalReader=()=>null;form.Show();Application.DoEvents();
     int calls=0;
     form.DoctorSource=ct=>{calls++;return Task.FromResult(new DoctorReport{Utc=DateTime.UtcNow});};
     form.CatalogRevisionSource=()=>form.DoctorRunningForTest?throw new InvalidOperationException("fixture catalog snapshot failure"):"fixture-catalog";
     try{Pump(form.DoctorForTest());}catch(InvalidOperationException){}
     Check(!form.DoctorRunningForTest&&calls==0,"diagnostic boundary: a snapshot exception clears Doctor admission before provider work");
     form.CatalogRevisionSource=()=>"fixture-catalog";
     Pump(form.DoctorForTest());
     Check(calls==1&&!form.DoctorRunningForTest,"diagnostic boundary: Doctor can retry after a snapshot failure");
    }
    RunB502DoctorGenerationTests();RunB502ReportBusyTests();RunCloseoutUiTests();
    int previews=0;var live=new LiveDiagnosticUiServices(text=>{if(text=="fixture preview")previews++;});
    live.PreviewReport("fixture preview");
    Check(previews==1,"diagnostic boundary: live preview invokes the bound form presentation exactly once");
    if(productAssembly!=null)CheckDiagnosticProductBoundary(productAssembly);
    Console.WriteLine("DIAGNOSTIC_UI_BOUNDARY_PASS "+passed);return 0;
   }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
  }
  static void CheckDiagnosticProductBoundary(string path) {
   using var stream=File.OpenRead(path);using var pe=new PEReader(stream);var metadata=pe.GetMetadataReader();
   var types=metadata.TypeDefinitions.Select(h=>metadata.GetTypeDefinition(h)).ToArray();
   var names=types.Select(t=>metadata.GetString(t.Name)).ToArray();
   Check(!names.Contains("FakeDiagnosticUiServices")&&names.Contains("IDiagnosticUiServices")&&names.Contains("LiveDiagnosticUiServices"),
    "diagnostic boundary: product owns only the contract and live adapter");
   var form=types.Single(t=>metadata.GetString(t.Name)=="MainForm");
   var members=form.GetMethods().Select(h=>metadata.GetString(metadata.GetMethodDefinition(h).Name))
    .Concat(form.GetProperties().Select(h=>metadata.GetString(metadata.GetPropertyDefinition(h).Name)))
    .Concat(form.GetFields().Select(h=>metadata.GetString(metadata.GetFieldDefinition(h).Name))).ToArray();
   Check(!members.Intersect(new[]{"CatalogRevisionSource","DoctorSource","ReportDiagnosisSource","ReportRedactionSource","ReportPreviewSource","ReportDeadline",
    "DiagnosticTestServices","ConfigureDiagnosticTestServices","ConfigureDiagnosticTestDeadline","DoctorForTest","DoctorRunningForTest","SupportReportForTest","ReportRunningForTest"}).Any(),
    "diagnostic boundary: product contains no mutable diagnostic seams, test deadline or moved accessors");
   var field=form.GetFields().Select(h=>metadata.GetFieldDefinition(h)).Single(f=>metadata.GetString(f.Name)=="diagnosticUi");
   Check((field.Attributes&FieldAttributes.InitOnly)!=0,"diagnostic boundary: product service reference is readonly");
  }
 }
}
