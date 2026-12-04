using System;
using System.Linq;
using System.Text.Json;
using System.Diagnostics;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  static void RunB501DiagnosticsContracts(string journal) {
   bool old=L.En;
   try {
    foreach(bool en in new[]{false,true}) {
     L.En=en;
     string text=Recovery.BuildInstruction(journal);
     foreach(string field in new[]{"fingerprint","NameServers","Namespace","security","encoding","auxiliary","AutoUpgrade=true","AllowFallbackToUdp=false","Pending","Relinquished"})
      Check(text.Contains(field),"B501 recovery requires full contract "+field+" en="+en);
     Check(en?text.Contains("effective NRPT")&&text.Contains("all adapters")&&text.Contains("do not delete"):
      text.Contains("effective NRPT")&&text.Contains("всех адаптеров")&&text.Contains("не удаляйте"),"B501 all-reference unknown retention en="+en);
     Check(!text.Contains(en?"Remove the key only if its template":"Удаляйте ключ, только если шаблон")&&!text.Contains(en?"Remove the whole key only if Comment":"Удаляйте ключ целиком, только если у него Comment"),"B501 no marker/template-only removal authority en="+en);
     Check(Recovery.BuildInstruction(journal.Replace("\"Ownership\":\"Owned\"","\"Ownership\":\"Relinquished\"")).Contains(en?"Retained shared entries":"Сохранённые общие записи"),"B501 relinquished visibility en="+en);
     string restored=journal.Replace("Restoring","Restored").Replace("\"Ownership\":\"Owned\"","\"Ownership\":\"Relinquished\"");
     var retainedInput=HealthyDoctorInput();Doctor.ApplyJournal(retainedInput,restored,true);
     Check(Recovery.BuildInstruction(restored)==null&&Recovery.RetentionSummary(restored).Contains("Relinquished=2"),"B501 restored retained summary never reopens recovery en="+en);
     Check(Doctor.Evaluate(retainedInput,DateTime.UtcNow).Layers.Single(l=>l.Id=="journal").Detail.Contains("Relinquished=2"),"B501 restored retained visible in doctor en="+en);
     string retainedReport=SupportReport.Build(new ReportInput{GeneratedUtc=DateTime.UtcNow,JournalJson=restored,CustomProfile=true});
     using(var privateJournal=JsonDocument.Parse(restored))Check(retainedReport.Contains("Relinquished=2")&&!retainedReport.Contains(privateJournal.RootElement.GetProperty("Servers")[0].GetString()),"B501 restored retained report counts preserve custom privacy en="+en);
     if(en)Check(!text.Any(c=>c>='А'&&c<='я'),"B501 recovery guidance English complete");
     foreach(string variant in new[]{"DnsSecValidationRequired","NameEncoding","changed Namespace","changed NameServers","AutoUpgrade=false","AllowFallbackToUdp=true","adapter reference","effective NRPT reference","missing fingerprint"}) {
      // The offline journal cannot prove current state. Even plausible owner markers never grant deletion.
      string changed=journal.Replace("\"Fingerprint\":\"x\"","\"Fingerprint\":\""+variant+"\"");
      string guidance=Recovery.BuildInstruction(changed);
      Check(guidance.Contains("Rule-Fingerprint")&&guidance.Contains("AllowFallbackToUdp=false")&&guidance.Contains(en?"retain":"сохраните"),"B501 drift remains conditional "+variant+" en="+en);
     }
     var report=SupportReport.Prepare(new ReportInput{GeneratedUtc=DateTime.UtcNow,DiagnosisJson="{\"Network\":{\"Candidates\":[{\"Server\":\"1.1.1.1\"}]}}"},new RedactionContext());
     Check(report.Contains("UNKNOWN")&&report.Contains("Cloudflare")&&report.Contains("Quad9")&&LiveBootstrapNet.Resolvers("bootstrap-fixture.invalid").All(r=>report.Contains(r.Name.Split(' ')[0])||ProfileCatalog.BuiltIn.Profiles.Any(p=>p.Id==r.Name)),"B501 report missing probe unknown plus bootstrap disclosure en="+en);
     foreach(string admission in new[]{"\"Probes\":[{\"Code\":\"NETWORK_ADMISSION_TIMEOUT\"}]","\"TargetTls\":{\"host\":\"NETWORK_ADMISSION_TIMEOUT\"}"}) {
      string shape="{\"Network\":{\"Candidates\":[{\"DohValidated\":false,"+admission+"}]}}";
      string summary=SupportReport.Build(new ReportInput{GeneratedUtc=DateTime.UtcNow,DiagnosisJson=shape});
      Check(summary.Contains("DoH UNKNOWN"),"B501 actual false plus admission producer shape stays unknown en="+en);
     }
     using(var preview=new ReportPreviewForm(report))Check(preview.Box.ReadOnly&&preview.Box.Text.Replace("\r\n","\n")==report.Replace("\r\n","\n"),"B501 exact redacted preview en="+en);
    }
    L.En=false;
    var input=HealthyDoctorInput();input.Provider.Incomplete=true;input.Provider.Validated=Array.Empty<string>();
    var result=Doctor.Evaluate(input,DateTime.UtcNow);
    Check(result.FirstFailedId==null&&new[]{"provider","answers","tls"}.All(id=>LevelOf(result,id)==DoctorLevel.Skipped),"B501 incomplete admission unknown, not measured failure");
    Check(LevelOf(result,"rules")==DoctorLevel.Ok&&result.Readiness.State!=ReadinessState.LikelyReady,"B501 incomplete transport retains separate policy proof");
    input=HealthyDoctorInput();input.Provider.Incomplete=true;
    Check(Doctor.Evaluate(input,DateTime.UtcNow).Readiness.State!=ReadinessState.LikelyReady,"B501 partial success cannot complete admission evidence");
    var sw=Stopwatch.StartNew();double first=0;
    for(int n=0;n<30;n++){Recovery.BuildInstruction(journal);if(n==0)first=sw.Elapsed.TotalMilliseconds;}
    Console.WriteLine("B501_GUIDANCE_SYNTHETIC first_response_ms="+first.ToString("F3",System.Globalization.CultureInfo.InvariantCulture)+" full_30_ms="+sw.Elapsed.TotalMilliseconds.ToString("F3",System.Globalization.CultureInfo.InvariantCulture));
   }finally{L.En=old;}
  }
 }
}
