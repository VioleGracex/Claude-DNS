using System;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 internal interface IDiagnosticUiServices {
  bool CanRunDoctor {get;}
  string CatalogRevision();
  Task<DoctorReport> RunDoctorAsync(CancellationToken token);
  Task<(int Code,string Output)> DiagnoseAsync(string[] servers,string template,string profileName,CancellationToken token);
  Task<RedactionContext> RedactionAsync(CancellationToken token);
  void PreviewReport(string text);
 }
 // MainForm retains context fences and preview/save policy; this adapter supplies live reads.
 internal sealed class LiveDiagnosticUiServices:IDiagnosticUiServices {
  readonly Action<string> preview;
  internal LiveDiagnosticUiServices(Action<string> preview){this.preview=preview??throw new ArgumentNullException(nameof(preview));}
  public bool CanRunDoctor=>true;
  public string CatalogRevision()=>RuntimeCatalog.Refresh().Fingerprint;
  public Task<DoctorReport> RunDoctorAsync(CancellationToken token)=>Doctor.RunAsync(new LiveDoctorProbe(),token);
  public Task<(int Code,string Output)> DiagnoseAsync(string[] servers,string template,string profileName,CancellationToken token)
   =>Program.Engine("diagnose",false,false,servers,template,profileName,token);
  public Task<RedactionContext> RedactionAsync(CancellationToken token)=>Task.Run(()=>RedactionContext.Live(),token);
  public void PreviewReport(string text)=>preview(text);
 }
}
