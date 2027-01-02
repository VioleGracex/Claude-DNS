using System;
using System.Drawing;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  static void RunS11Tests(){
   RunB502DoctorGenerationTests();RunB502TrayBusyTests();RunB502ReportBusyTests();
   bool previous=L.En;bool google=Program.Google,gemini=Program.Gemini;
   try{
    foreach(bool en in new[]{false,true}){
     L.En=en;
     using(var f=new MainForm(true)){
      f.Show();Application.DoEvents();
      foreach(string state in new[]{"idle","active","active-unchecked","recovery","conflict","drift","wmi"}){
       f.SmokeState(state);
       Check(!f.ServiceReadyForTest&&f.StatusInkForTest!=Theme.Green,en+" "+state+" has no app readiness from policy alone");
      }
      var replacement=new AssistedResult(AssistedOutcome.NativeVerified,"DNS_CONFIGURED_APPLICATION_NOT_TESTED",true,"NATIVE",null,Attempts:ImmutableArray.Create(new AssistedAttempt("selected.example","BOOTSTRAP_TIMEOUT","fixture"),new AssistedAttempt("applied.example","DNS_CONFIGURED_APPLICATION_NOT_TESTED","fixture")));
      f.SmokeState("active");
      f.ConnectionOutcome(()=>MainForm.ConnectionReplacementNote(replacement,"selected.example",L.En));
      Check(f.SubText.Contains("selected.example")&&f.SubText.Contains("applied.example")&&f.SubText.Contains(en?"unavailable":"недоступен"),"successful fallback explains the selected and applied profiles inline "+en);
      f.ApplyLanguage(!en);Check(f.SubText.Contains(!en?"unavailable":"недоступен"),"fallback explanation follows language changes "+en);f.ApplyLanguage(en);
      f.SetBusyForTest(true);f.SetBusyForTest(false);Check(!f.SubText.Contains("selected.example"),"a new operation clears previous fallback explanation "+en);
      foreach(string code in new[]{"ALL_PROVIDERS_UNAVAILABLE","CONNECTION_SELECTION_TIMEOUT"}){
       f.SmokeState("idle");f.ShowConnectionUnavailable(new AssistedResult(AssistedOutcome.Refused,code,false,"NONE",null));
       Check(f.StatusText==(en?"Bridge disconnected":"Мост отключён")&&f.BridgeText==(en?"Try again":"Повторить попытку")&&!f.OpenBenchmarkLinkForTest&&f.SubText.Contains(code=="CONNECTION_SELECTION_TIMEOUT"?(en?"too long":"слишком много"):(en?"allowed profiles":"Разрешённые профили")),code+" keeps disconnected bridge with compact reason and Retry; diagnostics stays in Benchmark "+en);
      }
      f.SmokeState("idle");
      bool keyboard=f.ServiceKeyboardForTest();
      Check(keyboard,"keyboard primary/services/profile forward and reverse focus order and accessible labels "+en+(keyboard?"":" — "+f.ServiceKeyboardDiagnosticsForTest));
      foreach(int dpi in new[]{120,144,192,96}){UiSurfaceCheck.ChangeDpi(f,dpi);Check(f.ServiceScrollReachableForTest(),"navigation and Doctor accessible by scroll at "+dpi+" dpi "+en);Check(f.DetailsFooterReachableForTest(),"details copy/report/failover footer fits native client at "+dpi+" dpi "+en);}
      var completion=new TaskCompletionSource<DoctorReport>();f.DoctorSource=ct=>completion.Task;
      var task=f.DoctorForTest();Check(f.DoctorRunningForTest&&f.KeyForTest(Keys.Escape),"Esc cancels a running Doctor");
      completion.SetResult(new DoctorReport{Utc=DateTime.UtcNow,Readiness=new ReadinessResult{State=ReadinessState.Ready}});
      Check(PumpUntil(()=>task.IsCompleted)&&!f.ServiceReadyForTest,"cancelled late Doctor cannot turn readiness green");
      f.DoctorSource=ct=>Task.FromResult(new DoctorReport{Utc=DateTime.UtcNow.AddHours(-1),Readiness=new ReadinessResult{State=ReadinessState.Ready}});
      Check(PumpUntil(()=>f.DoctorForTest().IsCompleted)&&!f.ServiceReadyForTest,"expired Doctor cannot turn readiness green");
      completion=new TaskCompletionSource<DoctorReport>();f.DoctorSource=ct=>completion.Task;task=f.DoctorForTest();
      f.SetScopeForTest(MainForm.ScopeNow==MainForm.BridgeScope.Core?MainForm.BridgeScope.CoreGemini:MainForm.BridgeScope.Core);
      completion.SetResult(new DoctorReport{Utc=DateTime.UtcNow,Readiness=new ReadinessResult{State=ReadinessState.Ready,Completeness=EvidenceCompleteness.Complete,Required=1,Confirmed=1}});
      Check(PumpUntil(()=>task.IsCompleted)&&!f.ServiceReadyForTest,"context change rejects late Doctor readiness");
      string pack="pack-a";f.CatalogRevisionSource=()=>pack;f.SetBusyForTest(false);
      completion=new TaskCompletionSource<DoctorReport>();f.DoctorSource=ct=>completion.Task;task=f.DoctorForTest();pack="pack-b";
      completion.SetResult(new DoctorReport{Utc=DateTime.UtcNow,Readiness=new ReadinessResult{State=ReadinessState.Ready,Completeness=EvidenceCompleteness.Complete,Required=1,Confirmed=1}});
      Check(PumpUntil(()=>task.IsCompleted)&&!f.ServiceReadyForTest,"selected catalog generation change rejects late Doctor readiness");
      completion=new TaskCompletionSource<DoctorReport>();f.DoctorSource=ct=>completion.Task;task=f.DoctorForTest();
      f.Hide();f.ShowWindow();Application.DoEvents();Check(f.Visible&&f.DoctorRunningForTest,"hide/reopen preserves running Doctor");
      f.Close();completion.SetResult(new DoctorReport{Utc=DateTime.UtcNow,Readiness=new ReadinessResult{State=ReadinessState.Ready}});
      Check(PumpUntil(()=>task.IsCompleted)&&f.IsDisposed,"close tolerates late Doctor completion");
     }
    }
   }finally{L.En=previous;Program.Google=google;Program.Gemini=gemini;}
  }
  static void RunB502DoctorGenerationTests(){
   bool previous=L.En;
   try{foreach(bool en in new[]{false,true}){
    L.En=en;
    using var f=new MainForm(true);f.JournalReader=()=>null;f.Show();Application.DoEvents();
    DoctorReport Ready()=>new DoctorReport{Utc=DateTime.UtcNow,Readiness=new ReadinessResult{State=ReadinessState.Ready,Completeness=EvidenceCompleteness.Complete,Required=1,Confirmed=1}};
    foreach(bool completeWhileBusy in new[]{false,true}){
     var completion=new TaskCompletionSource<DoctorReport>();f.DoctorSource=ct=>completion.Task;
     var late=f.DoctorForTest();f.SetBusyForTest(true);
     f.ShowDiagnosticForTest(null);
     if(!completeWhileBusy)f.SetBusyForTest(false);
     completion.SetResult(Ready());
     bool completed=PumpUntil(()=>late.IsCompleted);
     if(completeWhileBusy){
      Check(completed&&!f.DiagnosticRecheckEnabledForTest,"Doctor overlay recheck stays disabled when a late result arrives during a bridge operation "+en);
      f.SetBusyForTest(false);
      Check(f.DiagnosticRecheckEnabledForTest,"Doctor overlay recheck is available after the bridge operation settles "+en);
     }
     Check(completed&&!f.ServiceReadyForTest,"operation generation rejects late Doctor with unchanged context, while busy="+completeWhileBusy+" English="+en);
    }
    f.DoctorSource=ct=>Task.FromResult(Ready());var task=f.DoctorForTest();
    Check(PumpUntil(()=>task.IsCompleted)&&f.ServiceReadyForTest,"fresh Doctor in current operation generation can confirm readiness "+en);
    f.DoctorSource=ct=>Task.FromResult(new DoctorReport{Utc=DateTime.UtcNow,Readiness=new ReadinessResult{State=ReadinessState.LikelyReady,Completeness=EvidenceCompleteness.Complete,Required=1,Confirmed=1}});
    var likelyTask=f.DoctorForTest();
    Check(PumpUntil(()=>likelyTask.IsCompleted)&&f.ServiceReadyForTest,"LikelyReady with Complete evidence also sets ServiceReady "+en);
    f.Close();
   }}finally{L.En=previous;}
  }
  static void RunB502TrayBusyTests(){
   bool previous=L.En;
   try{foreach(bool en in new[]{false,true}){
    L.En=en;using var f=new MainForm(true);f.Show();f.InitTrayForTest();
    const BindingFlags fields=BindingFlags.Instance|BindingFlags.NonPublic;
    var toggle=(ToolStripMenuItem)typeof(MainForm).GetField("trayToggle",fields).GetValue(f);
    var repair=(ToolStripMenuItem)typeof(MainForm).GetField("trayFix",fields).GetValue(f);
    foreach(string state in new[]{"idle","active","recovery"}){
     f.SmokeState(state);f.SetBusyForTest(true);Application.DoEvents();
     string working=en?"Working…":"Выполняю…";
     Check(f.TrayTexts[1].Contains(working)&&f.TrayTexts[5].Contains(working)&&!f.BridgeEnabled&&!toggle.Enabled&&f.LogoSpinning,"busy text and disabled actions agree in window/tray from "+state+" "+en);
     f.SetBusyForTest(false);
     Check(!f.TrayTexts[1].Contains(working)&&!f.TrayTexts[5].Contains(working),"tray busy text clears after completion from "+state+" "+en);
    }
    f.SmokeState("drift");
    Check(repair.Available&&repair.Enabled,"tray repair is actionable in drift "+en);
    f.SetBusyForTest(true);Check(repair.Available&&!repair.Enabled,"tray repair is disabled while busy "+en);
    f.SetBusyForTest(false);Check(repair.Enabled,"tray repair is actionable again after completion "+en);
    f.Close();
   }}finally{L.En=previous;}
  }
  static void RunB502ReportBusyTests(){
   bool previous=L.En;
   try{foreach(bool en in new[]{false,true}){
    L.En=en;
    using var f=new MainForm(true);f.JournalReader=()=>null;f.Show();f.InitTrayForTest();
    f.ReportDiagnosisSource=ct=>Task.FromResult((0,"{\"Code\":\"OK\"}"));
    f.ReportRedactionSource=ct=>Task.FromResult(new RedactionContext());
    int previews=0;f.ReportPreviewSource=text=>previews++;
    foreach(string scenario in new[]{"preview","cancel","search"}){
     bool cancel=scenario!="preview";
     f.SmokeState(scenario=="search"?"drift":cancel?"recovery":"idle");
     string previousTitle=f.StatusText,previousTray=f.TrayTexts[1];
     if(scenario=="search")f.SmokeState("search-provider");
     var completion=new TaskCompletionSource<DoctorReport>();f.DoctorSource=ct=>completion.Task;
     var report=f.SupportReportForTest();
     string working=en?"Working…":"Выполняю…";
     Check(f.StatusText==working&&f.TrayTexts[1].Contains(working),"support preparation shows busy on window and tray "+en);
     if(cancel)Check(f.KeyForTest(Keys.Escape),"Esc cancels support preparation "+en);
     else completion.SetResult(new DoctorReport{Verdict="fixture",Utc=DateTime.UtcNow});
     Check(PumpUntil(()=>report.IsCompleted)&&!f.Busy&&f.StatusText==previousTitle&&f.TrayTexts[1]==previousTray&&previews==1,
      "support report restores settled window and tray status, scenario="+scenario+" English="+en);
    }
    f.Close();
   }}finally{L.En=previous;}
  }
 }
}
