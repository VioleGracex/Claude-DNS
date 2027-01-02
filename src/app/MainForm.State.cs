using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 public sealed partial class MainForm {
  partial void ReadRecoveryJournalForTests(ref bool handled,ref string journal);
  string ReadRecoveryJournal(){bool handled=false;string journal=null;ReadRecoveryJournalForTests(ref handled,ref journal);return handled?journal:Recovery.ReadJournal();}
  internal static bool DiagnosisPassed(string output){
   try{using(var doc=JsonDocument.Parse(output))return doc.RootElement.TryGetProperty("NrptEffective",out var n)&&n.ValueKind==JsonValueKind.String&&n.GetString().StartsWith("Policy + Windows resolver answers match");}catch{return false;}
  }
  internal (long Revision,string Context) CaptureDiagnosticContext()=>(Volatile.Read(ref evidenceSerial),HealthContext());
  internal void ApplyDiagnosticEvidence(string output,(long Revision,string Context) captured){
   if(captured.Context==null||captured.Revision!=Volatile.Read(ref evidenceSerial)||captured.Context!=HealthContext()){InvalidateNetworkEvidence();return;}
   checksPassed=DiagnosisPassed(output);networkEvidenceUtc=DateTime.UtcNow;evidenceUncertain=!checksPassed;
  }
  async Task Run(string action){
   currentCts?.Cancel();currentCts?.Dispose();currentCts=CancellationTokenSource.CreateLinkedTokenSource(lifeCts.Token);var token=currentCts.Token;SetBusy(true);
   try{
    var p=Current;var captured=CaptureDiagnosticContext();var result=await Program.Engine(action,false,false,p.Servers,p.Template,p.Custom?null:p.Name,token);
    if(IsDisposed)return;
    if(action=="diagnose"){Log("Диагностика:");LogBlock(result.Output);ApplyDiagnosticEvidence(result.Output,captured);lastDiagnosis=result;history.Append("diagnose",CodeOfOutput(result.Output),result.Code==0,p.Custom?"custom":p.Name);}
    // enable/restore already end with the status after their own work (enable: the status itself, restore: a Status
    // field). Showing the operation's own answer is S3-B: no second engine start, and never a screen that contradicts it.
    var direct=StatusFromOperation(action,result.Code,result.Output);
    Present(direct??result.Output);
   }catch(OperationCanceledException){if(!IsDisposed)Title(()=>L.T("Операция отменена"));}
   finally{if(!IsDisposed)SetBusy(false);}
  }
  internal static string StatusFromOperation(string action,int code,string output){
   if(code!=0||string.IsNullOrWhiteSpace(output))return null;
   try{
    using(var doc=JsonDocument.Parse(output)){
     var r=doc.RootElement;
     if(action=="restore")r=r.TryGetProperty("Status",out var st)?st:default;
     if(r.ValueKind!=JsonValueKind.Object||!r.TryGetProperty("State",out var s)||s.ValueKind!=JsonValueKind.String||!r.TryGetProperty("JournalPhase",out _))return null;
     return r.GetRawText();
    }
   }catch{return null;}
  }
  bool Checking=>checking&&needsRestore&&!recoveryNeeded&&!busy;
  void ShowJournalHint(){
   string journal=ReadRecoveryJournal();string ph=Recovery.PhaseOfJournal(journal);
   known=true;checking=true;Detail(null);isActive=false;checksPassed=false;addrSource="";
   if(ph==null||ph=="Restored"){needsRestore=false;recoveryNeeded=false;Title(()=>L.T("Мост отключён"));}
   else if(ph=="Active"){needsRestore=true;recoveryNeeded=false;Title(()=>L.T("Проверка DNS…"));}
   else{needsRestore=true;recoveryNeeded=true;var ri=StatusInfo("RECOVERY_REQUIRED");lastCode=ri.Code;lastInstruction=Recovery.BuildInstruction(journal);}
   AdoptPending();
   UpdateDetailsText();UpdateButtons();
  }
  void ShowCrashNotice(){
   var c=CrashGuard.Current;if(c==null||c.Kind==CrashGuard.Kind.None)return;
   if(c.Kind==CrashGuard.Kind.InterruptedChange){
    Log("Прошлый сеанс завершился во время изменения DNS (фаза журнала: "+c.JournalPhase+"). Нужно «Восстановить».");
    Detail(()=>L.T("Прошлый запуск прервался во время изменения DNS. Нажмите «Восстановить»."));
   }else Log("Прошлый сеанс завершился некорректно. По журналу мост активен; состояние будет проверено.");
  }
  async Task RefreshStatus(bool conflictCheck=false){
   if(busy||refreshing||exiting||IsDisposed||!readUi.CanReadStatus)return;
   refreshing=true;int serial=opSerial;UpdateButtons();PerfLog.Mark("status begin");
   try{
    var p=Current;
    var r=await readUi.ReadStatusAsync(p.Servers,p.Template,p.Custom?null:p.Name,lifeCts.Token);
    if(!busy&&serial==opSerial&&!IsDisposed){
     checking=false;Present(r.Output);
     if(conflictCheck){
      string code=CodeOfOutput(r.Output);
      history.Append("conflict-check",string.IsNullOrEmpty(code)?"ENGINE_ERROR":CodeTable.TokenOf(code),r.Code==0&&known&&!HasBlockingPolicyConflict,p.Custom?"custom":p.Name);
     }
    }
   }catch(OperationCanceledException){}
   catch(Exception e){Log("Проверка состояния не удалась: "+e.Message);}
   finally{refreshing=false;PerfLog.Mark("status end");if(!IsDisposed){if(!busy)checking=false;UpdateDetailsText();UpdateButtons();}}
  }
  internal void ScheduleStatusResync(){
   if(windowSession.Interactive&&IsHandleCreated&&!IsDisposed){
    BeginInvoke(new Action(()=>{if(!IsDisposed&&!busy)_=RefreshStatus();}));
   }
  }
  static string CodeOfOutput(string json){
   try{using(var doc=JsonDocument.Parse(json)){var r=doc.RootElement;if(r.TryGetProperty("Code",out var c)&&c.ValueKind==JsonValueKind.String)return c.GetString();if(r.TryGetProperty("Status",out var st)&&st.TryGetProperty("Code",out var c2)&&c2.ValueKind==JsonValueKind.String)return c2.GetString();}}catch{}
   return "";
  }
 }
}
