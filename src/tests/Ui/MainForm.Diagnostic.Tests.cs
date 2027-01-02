using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 public sealed partial class MainForm {
  internal FakeDiagnosticUiServices DiagnosticTestServices=>diagnosticUi as FakeDiagnosticUiServices??throw new InvalidOperationException("Diagnostic test services require a smoke form");
  [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
  internal Func<string> CatalogRevisionSource{get=>DiagnosticTestServices.Catalog;set=>DiagnosticTestServices.Catalog=value;}
  [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
  internal Func<CancellationToken,Task<DoctorReport>> DoctorSource{get=>DiagnosticTestServices.Doctor;set=>DiagnosticTestServices.Doctor=value;}
  [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
  internal Func<CancellationToken,Task<(int Code,string Output)>> ReportDiagnosisSource{get=>DiagnosticTestServices.Diagnosis;set=>DiagnosticTestServices.Diagnosis=value;}
  [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
  internal Func<CancellationToken,Task<RedactionContext>> ReportRedactionSource{get=>DiagnosticTestServices.Redaction;set=>DiagnosticTestServices.Redaction=value;}
  [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
  internal Action<string> ReportPreviewSource{get=>DiagnosticTestServices.Preview;set=>DiagnosticTestServices.Preview=value;}
  internal TimeSpan ReportDeadline=TimeSpan.FromSeconds(60);
  partial void ConfigureDiagnosticTestDeadline(ref TimeSpan deadline){deadline=ReportDeadline;}
  internal Task DoctorForTest()=>DoctorAsync();
  internal bool DoctorRunningForTest=>doctorRunning;
  internal Task SupportReportForTest()=>SupportReportAsync();
  internal bool ReportRunningForTest=>reportRunning;
 }
}
