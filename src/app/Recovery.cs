﻿using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 internal static class DurableOperationIO {
  internal static void WriteChecked(Stream stream,string text,Action flush) {
   byte[] bytes=Encoding.UTF8.GetBytes(text);stream.Write(bytes);flush();stream.Position=0;
   using var reader=new StreamReader(stream,Encoding.UTF8,leaveOpen:true);
   if(reader.ReadToEnd()!=text)throw new IOException("Durable operation readback failed");
  }
 }
 public sealed class GuardResult {
  public bool Allowed;public string Code;public string Detail;public double Seconds;
 }

 // never start a mutation while the Windows CIM/WMI layer does not answer, and never leave an unfinished restore without telling
 // the user what is still there. Nothing in this file writes to the registry or calls a CIM cmdlet: the manual instruction is text only.
 public static class Recovery {
  // Retain exact process handles beyond an elevation timeout. PID reuse cannot prove quiescence.
  static readonly object childrenGate=new();
  static readonly List<System.Diagnostics.Process> children=new();
  internal static void TrackChild(System.Diagnostics.Process child){lock(childrenGate)children.Add(child);}
  internal static async Task<bool> TerminateChild(System.Diagnostics.Process child) {
   try{child.Kill(entireProcessTree:true);}catch{}
   try{using var drain=new CancellationTokenSource(TimeSpan.FromSeconds(5));await child.WaitForExitAsync(drain.Token);return child.HasExited;}catch{return false;}
  }
  internal static bool ReleaseCompletedChildren() {
   lock(childrenGate) {
    for(int i=children.Count-1;i>=0;i--) {
     try{if(!children[i].HasExited)continue;children[i].Dispose();children.RemoveAt(i);}catch{return false;}
    }
    return children.Count==0;
   }
  }
  internal static bool RetryJournalSafe(AssistedSnapshot snapshot) {
   try {
    using var doc=JsonDocument.Parse(snapshot.Output);var root=doc.RootElement;
    if(!root.TryGetProperty("Journal",out var journal))return false;
    if(snapshot.Phase=="Absent")return journal.ValueKind==JsonValueKind.Null&&!snapshot.Active;
    if(journal.ValueKind!=JsonValueKind.Object||Str(journal,"Phase")!=snapshot.Phase||!OwnerId.IsMatch(Str(journal,"Owner")??""))return false;
    if(!journal.TryGetProperty("Schema",out var schema)||!schema.TryGetInt32(out int version)||version<1||version>2)return false;
    if(version==2&&(!journal.TryGetProperty("LeaseVersion",out var leaseVersion)||!leaseVersion.TryGetInt32(out int lv)||lv!=1||!journal.TryGetProperty("LeaseManaged",out var managed)||managed.ValueKind!=JsonValueKind.False||
     !journal.TryGetProperty("Leases",out var leases)||leases.ValueKind!=JsonValueKind.Array||leases.GetArrayLength()!=0))return false;
    if(snapshot.Phase!="Active"&&snapshot.Phase!="Failed"&&snapshot.Phase!="Applying"&&snapshot.Phase!="Restoring"&&snapshot.Phase!="Restored")return false;
    if(!journal.TryGetProperty("Rules",out var rules)||rules.ValueKind!=JsonValueKind.Array||!journal.TryGetProperty("Doh",out var doh)||doh.ValueKind!=JsonValueKind.Array)return false;
    foreach(var row in doh.EnumerateArray())if(Str(row,"Ownership")=="Pending")return false;
    return snapshot.Phase!="Restored"||!snapshot.Active;
   }catch{return false;}
  }

  public const string WmiNotResponding="WMI_NOT_RESPONDING";
  public const string RestoreUnconfirmed="RESTORE_UNCONFIRMED";
  const string PolicyKey=@"HKLM\SYSTEM\CurrentControlSet\Services\Dnscache\Parameters\DnsPolicyConfig\";
  const string DohKey=@"HKLM\SYSTEM\CurrentControlSet\Services\Dnscache\Parameters\DohWellKnownServers\";
  static readonly Regex GuidName=new Regex(@"^\{?[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\}?$",RegexOptions.Compiled);
  static readonly Regex OwnerId=new Regex("^[a-f0-9]{32}$",RegexOptions.Compiled);

  public static string StatePath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),AppIdentity.StorageName,"state.json");

  // Attempts of the pre-check. A cold CIM provider (first query after boot or after an antivirus scan) can need more than ten seconds once and then answer in one:
  // one retry separates "slow once" from "hung", while a genuinely hung WMI costs two short deadlines instead of one.
  public const int GuardAttempts=2;

  static string CodeOf(string output) {
   try{using(var doc=JsonDocument.Parse(output)){if(doc.RootElement.TryGetProperty("Code",out var c)&&c.ValueKind==JsonValueKind.String)return c.GetString();}}catch{}
   return null;
  }

  // The unelevated pre-check: a read-only engine `status` with a short deadline. The Engine runs it through the same embedded, hash-verified script.
  // CIM answers (any JSON status, even "not configured") allow it. Timeout (after GuardAttempts tries) gives WMI_NOT_RESPONDING; any other engine failure is reported as is and not retried.
  // `run` is the seam for tests: it runs one status attempt with the given deadline. A caller's cancellation propagates as OperationCanceledException (it is not a hung WMI).
  public static async Task<GuardResult> CheckCimAsync(string[] servers,string template,string profileName,CancellationToken ct,TimeSpan? deadline=null,Func<TimeSpan,Task<(int Code,string Output)>> run=null) {
   var sw=System.Diagnostics.Stopwatch.StartNew();
   var limit=deadline??Program.GuardDeadline;
   run=run??(d=>Program.Engine("status",false,false,servers,template,profileName,ct,d));
   (int Code,string Output) result=default;string code=null;int attempts=0;
   while(attempts<GuardAttempts) {
    ct.ThrowIfCancellationRequested();attempts++;
    result=await run(limit);code=CodeOf(result.Output);
    if(!(result.Code==1460||code=="ENGINE_TIMEOUT"))break;
   }
   var g=new GuardResult{Seconds=Math.Round(sw.Elapsed.TotalSeconds,1)};
   if(result.Code==0){g.Allowed=true;g.Code=code??"";return g;}
   g.Code=result.Code==1460||code=="ENGINE_TIMEOUT"?WmiNotResponding:(string.IsNullOrWhiteSpace(code)?"ENGINE_ERROR":code);
   g.Detail=g.Code==WmiNotResponding?"The CIM/WMI status check did not answer within "+(int)limit.TotalSeconds+" s ("+attempts+" attempts); no change was started.":(code??"engine failed");
   return g;
  }

  // The journal phase read straight from state.json (readable by every user), for the moments when the engine's own status cannot answer (WMI hangs):
  // the window must still know that a restore is pending and keep "Восстановить" available. Null = no readable journal.
  public static string PhaseOfJournal(string journalJson) {
   if(string.IsNullOrWhiteSpace(journalJson))return null;
   try{using(var doc=JsonDocument.Parse(journalJson)){string ph=Str(doc.RootElement,"Phase");return ph=="Applying"||ph=="Active"||ph=="Restoring"||ph=="Restored"||ph=="Failed"?ph:null;}}catch{return null;}
  }

  // Text for the user, generated only from the ownership journal: the exact registry keys the program created, whether they are safe to remove, and the reboot note.
  // Returns null when the journal is absent, unreadable or already Restored.
  public static string BuildInstruction(string journalJson) {
   if(string.IsNullOrWhiteSpace(journalJson))return null;
   JsonElement root;
   try{root=JsonDocument.Parse(journalJson).RootElement.Clone();}catch{return null;}
   if(root.ValueKind!=JsonValueKind.Object)return null;
   string phase=Str(root,"Phase"),owner=Str(root,"Owner");
   if(phase==null||phase=="Restored"||owner==null||!OwnerId.IsMatch(owner))return null;
   var sb=new StringBuilder();
   sb.AppendLine(L.T("Автоматическое восстановление не подтверждено. Что осталось по журналу (фаза: ")+phase+"):");
   sb.AppendLine();
   var ruleLines=new List<string>();
   if(root.TryGetProperty("Rules",out var rules)&&rules.ValueKind==JsonValueKind.Array)
    foreach(var r in rules.EnumerateArray()) {
     string name=Str(r,"Name"),ns=Str(r,"Namespace");
     if(!string.IsNullOrEmpty(name)&&GuidName.IsMatch(name))ruleLines.Add("  "+PolicyKey+"{"+name.Trim('{','}').ToLowerInvariant()+L.T("}   (правило для ")+(ns??"?")+")");
     else if(string.IsNullOrEmpty(name))ruleLines.Add(L.T("  правило для ")+(ns??"?")+L.T(": имя в журнале не записано. Найдите в том же разделе ")+PolicyKey+L.T(" ключ, у которого значение Comment = ClaudeDns:")+owner+".");
    }
   sb.AppendLine(L.T("1. Правила NRPT. Маркеры служат только для поиска: Comment = ClaudeDns:")+owner+L.T(" и DisplayName = ClaudeDns ")+owner+L.T(" . Они не подтверждают право удаления. Сохраните записи до проверки полного fingerprint:"));
   if(ruleLines.Count==0)sb.AppendLine(L.T("  (в журнале нет записанных правил)"));else foreach(string l in ruleLines)sb.AppendLine(l);
   sb.AppendLine(L.T("Полная проверка NRPT: точные Name, Namespace и NameServers из журнала, Comment и DisplayName владельца, а также fingerprint всех security, encoding и auxiliary policy fields по Assert-OwnedRule / Rule-Fingerprint. Совпадения маркеров недостаточно. Если fingerprint отсутствует или проверка невозможна, не удаляйте; используйте «Восстановить» или передайте журнал специалисту."));
   sb.AppendLine();
   var owned=new List<string>();var uncertain=new List<string>();var retained=new List<string>();
   if(root.TryGetProperty("Doh",out var doh)&&doh.ValueKind==JsonValueKind.Array)
    foreach(var d in doh.EnumerateArray()) {
     string ip=Str(d,"Server"),own=Str(d,"Ownership");bool created=d.TryGetProperty("Created",out var cr)&&cr.ValueKind==JsonValueKind.True;
     if(ip==null||!IPAddress.TryParse(ip,out var parsed)||parsed.ToString()!=ip||!created)continue;
     if(own=="Owned")owned.Add("  "+DohKey+ip);else if(own=="Pending")uncertain.Add("  "+DohKey+ip);else if(own=="Relinquished")retained.Add("  "+DohKey+ip);
    }
   sb.AppendLine(L.T("2. DoH-записи из журнала (Ownership=Owned). Это список для проверки, а не разрешение удаления:"));
   if(owned.Count==0)sb.AppendLine(L.T("  (нет)"));else foreach(string l in owned)sb.AppendLine(l);
   sb.AppendLine(L.T("Для DoH нужны Created=true и Ownership=Owned, ровно одна текущая регистрация, точный DohTemplate из журнала, AutoUpgrade=true и AllowFallbackToUdp=false. После удаления только подтверждённых своих NRPT проверьте все ссылки на IP: обычные и effective NRPT, DNS-серверы всех адаптеров. При любой ссылке, изменении flags/template, Pending, Relinquished или неизвестном результате сохраните регистрацию; не удаляйте её и не очищайте журнал вручную."));
   if(retained.Count>0){sb.AppendLine(L.T("  Сохранённые общие записи (Ownership=Relinquished): не удаляйте, они используются или могли измениться:"));foreach(string l in retained)sb.AppendLine(l);}
   if(uncertain.Count>0){sb.AppendLine(L.T("  Неоднозначные (Ownership=Pending: неизвестно, создала ли их программа). Без проверки не удаляйте:"));foreach(string l in uncertain)sb.AppendLine(l);}
   sb.AppendLine();
   sb.AppendLine(L.T("3. При неизвестном или изменённом состоянии сохраните записи и журнал. Перезагрузка сама по себе не подтверждает восстановление."));
   sb.AppendLine(L.T("4. После перезагрузки нажмите «Восстановить»: программа сверит журнал и закроет его, когда её записей не останется."));
   sb.AppendLine(L.T("Записи, которых нет в списке (адаптеры, hosts, VPN, чужие правила и DoH), программа не создавала."));
   return sb.ToString();
  }
  // Non-actionable summary remains available after Restored; never reopens recovery or authorizes deletion.
  public static string RetentionSummary(string journalJson) {
   try {
    using var doc=JsonDocument.Parse(journalJson);var root=doc.RootElement;
    if(root.ValueKind!=JsonValueKind.Object||!OwnerId.IsMatch(Str(root,"Owner")??"")||!root.TryGetProperty("Doh",out var doh)||doh.ValueKind!=JsonValueKind.Array)return null;
    int pending=0,retained=0;
    foreach(var d in doh.EnumerateArray())if(d.ValueKind==JsonValueKind.Object){if(Str(d,"Ownership")=="Pending")pending++;if(Str(d,"Ownership")=="Relinquished")retained++;}
    return pending+retained==0?null:L.F("Журнал DoH: Pending={0}; Relinquished={1}. Записи сохранены: неопределённое владение или общие ссылки. Не удаляйте вручную. Это снимок журнала, не проверка текущих ссылок.",pending,retained);
   }catch{return null;}
  }

  static string Str(JsonElement e,string name)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;

  public static string ReadJournal(string path=null) {
   try{path=path??StatePath;if(!File.Exists(path))return null;using(var fs=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))using(var sr=new StreamReader(fs,Encoding.UTF8))return sr.ReadToEnd();}catch{return null;}
  }

  // Unknown completion preserves recovery. A retry must first prove child completion and current authority.
  internal static string ConnectUnconfirmedJson(string reason,string journalJson)=>JsonSerializer.Serialize(new{
   State="Failed (restorable)",Code="RECOVERY_REQUIRED",Reason=reason,Instruction=BuildInstruction(journalJson),
   Note="The connect outcome is unknown. Restore requires proof of completion and current ownership."
  },Program.JsonOptions);
  public static string UnconfirmedJson(string reason,string journalJson) {
   string instruction=BuildInstruction(journalJson);
   return JsonSerializer.Serialize(new{State="Failed (restorable)",Code=RestoreUnconfirmed,Reason=reason,Instruction=instruction,Note="Restore was not confirmed within the time limit. The journal is retained. Retry Restore after the previous child has exited; current ownership and context must be verified first."},Program.JsonOptions);
  }
  public static string BlockedJson(string action,GuardResult g,string journalJson) {
   if(action=="restore"){
    string instruction=BuildInstruction(journalJson);
    if(instruction!=null)return JsonSerializer.Serialize(new{State="Failed (restorable)",Code=RestoreUnconfirmed,Reason=g.Code,Instruction=instruction,Note="Restore was not started because the CIM/WMI layer does not answer; nothing was changed."},Program.JsonOptions);
   }
   return JsonSerializer.Serialize(new{State="Failed (restorable)",Code=g.Code,Detail=g.Detail,Note="No change was started."},Program.JsonOptions);
  }
 }

 // An elevation whose end this window did not see must outlive the window (v1.2.0 S02-T04). The window marks it per user before the UAC prompt
 // (it cannot write the protected machine folder); the elevated child writes its receipt as Started first and keeps that file open while it
 // runs. Liveness is an exclusive open of the receipt: it fails while the child holds it; no process list or command line is read.
 public static partial class PendingElevation {
  public enum State { None, Busy, Unresolved }
  static readonly string LiveRoot=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),AppIdentity.StorageName);
  static partial void OverridePendingRootForTests(ref string root);
  static string PendingRoot{get{string root=LiveRoot;OverridePendingRootForTests(ref root);return root;}}
  static partial void OverridePendingReceiptForTests(string id,ref bool handled,ref string path);
  static string PendingReceipt(string id){bool handled=false;string path=null;OverridePendingReceiptForTests(id,ref handled,ref path);return handled?path:Program.MutationReceiptPath(id);}
  // A startup grace classifies waiting only; elapsed time never proves that a child did not start.
  internal static readonly TimeSpan StartGrace=TimeSpan.FromSeconds(30);
  static readonly Regex MarkerName=new(@"^pending-([a-f0-9]{32})\.json$",RegexOptions.CultureInvariant);
  static string MarkerPath(string id)=>Path.Combine(PendingRoot,"pending-"+id+".json");
  static DateTimeOffset CurrentBootUtc()=>DateTimeOffset.UtcNow-TimeSpan.FromMilliseconds(Environment.TickCount64);
  static bool IsFromPreviousBoot(JsonElement root,DateTimeOffset at) {
   if(!root.TryGetProperty("BootUtc",out var bootEl)||bootEl.ValueKind!=JsonValueKind.String)return false;
   if(!bootEl.TryGetDateTimeOffset(out var markerBoot))return false;
   var currentBoot=CurrentBootUtc();
   return (currentBoot-markerBoot).TotalSeconds>120&&at>=currentBoot;
  }
  public static void Mark(string id,string action,DateTimeOffset notAfter) {
   if(!Regex.IsMatch(id??"","^[a-f0-9]{32}$")||!ValidAction(action))throw new ArgumentException("Invalid pending operation");
   Directory.CreateDirectory(PendingRoot);
   string text=JsonSerializer.Serialize(new{OperationId=id,Action=action,StartedUtc=DateTimeOffset.UtcNow,BootUtc=CurrentBootUtc(),NotAfterUtc=notAfter});
   // CreateNew retains a failed/truncated admission as uncertainty; no child may start unless flush and readback succeed.
   using var fs=new FileStream(MarkerPath(id),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.Read,4096,FileOptions.WriteThrough);
   DurableOperationIO.WriteChecked(fs,text,()=>fs.Flush(true));
  }
  static bool ValidAction(string action)=>action=="enable"||action=="restore"||action=="integration"||action=="resolve-conflicts"||action=="rollback-conflicts"||action=="killswitch-on"||action=="killswitch-off"||action=="killswitch-lock"||action=="killswitch-refresh"||action=="killswitch-shield"||action=="killswitch-unshield";
  internal static void EnsureMarked(string id,string action,DateTimeOffset notAfter) {
   string path=MarkerPath(id);
   if(!File.Exists(path)){Mark(id,action,notAfter);return;}
   using var doc=JsonDocument.Parse(File.ReadAllText(path));var root=doc.RootElement;
   if(root.GetProperty("OperationId").GetString()!=id||root.GetProperty("Action").GetString()!=action||!ValidAction(action))throw new IOException("Pending operation identity mismatch");
   root.GetProperty("NotAfterUtc").GetDateTimeOffset();
  }
  public static void Clear(string id){try{File.Delete(MarkerPath(id));}catch{}}
  // Busy: a child may still run (or a UAC prompt may still be answered). Unresolved: a child ended without its final receipt.
  // Only an identity-matched terminal receipt resolves a marker found on disk. The original parent can also
  // retire its own admission after the exact child reports a reserved pre-engine refusal exit.
  public static State Inspect(DateTimeOffset? now=null)=>InspectPrior(null,null,null,now);
  // Only the elevated receiver of this exact parent admission may omit
  // its own marker. An existing receipt (including Started) is never omitted.
  internal static State InspectPrior(string inheritedId,string inheritedAction,long? inheritedNotAfterMs,DateTimeOffset? now=null) {
   var at=now??DateTimeOffset.UtcNow;bool busy=false,unresolved=false;
   string[] markers;try{markers=Directory.GetFiles(PendingRoot,"pending-*.json");}catch(DirectoryNotFoundException){return State.None;}catch{return State.Unresolved;}
   foreach(string marker in markers) {
    var name=MarkerName.Match(Path.GetFileName(marker));if(!name.Success)continue;
    string id=name.Groups[1].Value;DateTimeOffset notAfter;
    string action;bool priorBoot=false;
    try{using var doc=JsonDocument.Parse(File.ReadAllText(marker));var root=doc.RootElement;
     if(root.GetProperty("OperationId").GetString()!=id)throw new JsonException("Marker identity mismatch");
     action=root.GetProperty("Action").GetString();if(!ValidAction(action))throw new JsonException("Marker action mismatch");
     notAfter=root.GetProperty("NotAfterUtc").GetDateTimeOffset();
     priorBoot=IsFromPreviousBoot(root,at);}catch{unresolved=true;continue;}
    string receipt=PendingReceipt(id);
    if(!File.Exists(receipt)){
     // Expired own children must still reach durable ELEVATION_EXPIRED finalization.
     if(id==inheritedId&&action==inheritedAction&&inheritedNotAfterMs==notAfter.ToUnixTimeMilliseconds())continue;
     if(priorBoot){Clear(id);continue;}
     if(at<=notAfter+StartGrace)busy=true;else unresolved=true;continue;
    }
    try {
     string text;using(var fs=new FileStream(receipt,FileMode.Open,FileAccess.Read,FileShare.None))using(var sr=new StreamReader(fs,Encoding.UTF8))text=sr.ReadToEnd();
     using var doc=JsonDocument.Parse(text);
     if(Terminal(doc.RootElement,id,action)||priorBoot)Clear(id);else unresolved=true;
    }
    catch(IOException ex) when((ex.HResult&0xffff)==32||(ex.HResult&0xffff)==33){busy=true;}
    catch{unresolved=true;}
   }
   return busy?State.Busy:unresolved?State.Unresolved:State.None;
  }
  internal static bool Terminal(JsonElement root,string id,string action)=>root.ValueKind==JsonValueKind.Object&&
   root.TryGetProperty("OperationId",out var nonce)&&nonce.ValueKind==JsonValueKind.String&&nonce.GetString()==id&&
   root.TryGetProperty("Action",out var act)&&act.ValueKind==JsonValueKind.String&&act.GetString()==action&&
   root.TryGetProperty("Quiescent",out var quiet)&&quiet.ValueKind==JsonValueKind.True&&
   root.TryGetProperty("ExitCode",out var exit)&&exit.ValueKind==JsonValueKind.Number&&exit.TryGetInt32(out _);
  // An unlocked Started/corrupt/missing receipt is not terminal proof: its wrapper could have crashed with PowerShell alive.
  internal static bool Reconciliable()=>Inspect()==State.None;
  // Proof/readback alone cannot retire a crashed wrapper whose engine's terminal exit is unknown.
  public static void ClearResolved() {
   try{if(!Directory.Exists(PendingRoot))return;foreach(string marker in Directory.GetFiles(PendingRoot,"pending-*.json")){var name=MarkerName.Match(Path.GetFileName(marker));if(!name.Success)continue;
    string receipt=PendingReceipt(name.Groups[1].Value);
    try{using var fs=new FileStream(receipt,FileMode.Open,FileAccess.Read,FileShare.None);using var doc=JsonDocument.Parse(fs);
     using var markerDoc=JsonDocument.Parse(File.ReadAllText(marker));
     if(Terminal(doc.RootElement,name.Groups[1].Value,markerDoc.RootElement.GetProperty("Action").GetString()))Clear(name.Groups[1].Value);
    }catch{}}}catch{}
  }
 }

 // The elevated child's side: its receipt exists as Started from its first step and stays open (others may read, nobody may write or delete)
 // until the final receipt is written through the same handle.
 public static partial class ReceiptHold {
  static FileStream held;static string heldId;
  internal static bool Admitted=>held!=null;
  static partial void OverrideHeldReceiptForTests(string id,ref bool handled,ref string path);
  static string HeldReceipt(string id){bool handled=false;string path=null;OverrideHeldReceiptForTests(id,ref handled,ref path);return handled?path:Program.MutationReceiptPath(id);}
  internal static bool Uncertain;
  internal static string Action;
  internal static void Begin(string id,string action) {
   if(held!=null)throw new InvalidOperationException("Operation receipt already held");
   string path=HeldReceipt(id);
   ScriptStore.EnsureProtectedDirectory(Path.GetDirectoryName(path));
   try {
    held=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.Read,4096,FileOptions.WriteThrough);heldId=id;Action=action;Uncertain=false;
    string text=JsonSerializer.Serialize(new{OperationId=id,Status="Started",Action=action,StartedUtc=DateTimeOffset.UtcNow});
    DurableOperationIO.WriteChecked(held,text,()=>held.Flush(true));
   }catch{held?.Dispose();held=null;heldId=null;throw;}
  }
  internal static bool TryFinish(string id,string text) {
   if(held==null||heldId!=id)return false;
   if(Uncertain)throw new IOException("ENGINE_TERMINATION_UNCONFIRMED: Started receipt retained");
   try{byte[] b=new UTF8Encoding(false).GetBytes(text);held.SetLength(0);held.Seek(0,SeekOrigin.Begin);held.Write(b,0,b.Length);held.Flush(true);return true;}
   finally{held.Dispose();held=null;heldId=null;}
  }
  internal static void ReleaseUncertain(string id) {
   if(held==null||heldId!=id)return;
   try{held.Dispose();}catch{}
   finally{held=null;heldId=null;Uncertain=false;}
  }
 }
}
