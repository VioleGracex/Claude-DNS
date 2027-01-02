using System;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 internal sealed class FakeDiagnosticUiServices:IDiagnosticUiServices {
  internal Func<string> Catalog;
  internal Func<CancellationToken,Task<DoctorReport>> Doctor;
  internal Func<CancellationToken,Task<(int Code,string Output)>> Diagnosis;
  internal Func<CancellationToken,Task<RedactionContext>> Redaction;
  internal Action<string> Preview;
  public bool CanRunDoctor=>Doctor!=null;
  public string CatalogRevision()=>Catalog!=null?Catalog():RuntimeCatalog.Refresh().Fingerprint;
  public Task<DoctorReport> RunDoctorAsync(CancellationToken token)
   =>(Doctor??throw new InvalidOperationException("Configure a fake Doctor source"))(token);
  public Task<(int Code,string Output)> DiagnoseAsync(string[] servers,string template,string profileName,CancellationToken token)
   =>(Diagnosis??throw new InvalidOperationException("Configure a fake diagnosis source"))(token);
  public Task<RedactionContext> RedactionAsync(CancellationToken token)
   =>(Redaction??throw new InvalidOperationException("Configure a fake redaction source"))(token);
  public void PreviewReport(string text)=>Preview?.Invoke(text);
 }
}
