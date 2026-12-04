using System;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 public sealed partial class MainForm {
  internal bool trustRevokedWhileActive;
  LiveAssistedBackend assistedBackend;AssistedCoordinator assisted;
  void EnsureAssisted() {
   if(assistedBackend==null){assistedBackend=new LiveAssistedBackend{SavedAddressSource=template=>SavedAddresses.Find(settings.SavedAddrs,template)};assisted=new AssistedCoordinator(assistedBackend);}
  }
  bool AdoptPending() {
   if(!windowSession.Interactive&&assisted==null)return false;
   EnsureAssisted();
   assisted.AdoptPersistedUncertainty();
   if(!assisted.RecoveryPending)return false;
   known=true;needsRestore=true;recoveryNeeded=true;checksPassed=false;isActive=false;StatusInfo("RECOVERY_REQUIRED");return true;
  }
  
  internal static string ConnectionReplacementNote(AssistedResult outcome,string selected,bool english) {
   if(outcome.Outcome!=AssistedOutcome.NativeVerified||outcome.Attempts.IsDefaultOrEmpty||outcome.Attempts.Length<2)return null;
   string applied=outcome.Attempts.Last().Profile;
   return applied==selected?null:english?selected+" is unavailable. Connected with "+applied+".":selected+" недоступен. Подключено через "+applied+".";
  }
  internal void ShowConnectionUnavailable(AssistedResult result) {
   bool timedOut=result.Code=="CONNECTION_SELECTION_TIMEOUT";lastCode=result.Code;lastInstruction=null;
   if(needsRestore&&isActive&&!recoveryNeeded) {
    // Nothing was changed (both codes are no-write refusals): the bridge that worked keeps working.
    Title(()=>L.T("Мост подключён"));
    Detail(()=>L.En?"Could not switch the profile; the current bridge stays connected.":"Не удалось переключить профиль; текущий мост остался подключён.");
    UpdateDetailsText();UpdateButtons();return;
   }
   Title(()=>needsRestore?(L.En?"Bridge needs repair":"Мост требует исправления"):L.T("Мост отключён"));
   Detail(()=>timedOut?(L.En?"The provider check took too long. Retry or open diagnostics.":"Проверка провайдера заняла слишком много времени. Повторите или откройте диагностику."):
    (L.En?"None of the allowed profiles responded. Retry or open diagnostics.":"Разрешённые профили не ответили. Повторите или откройте диагностику."));
   UpdateDetailsText();UpdateButtons();
  }
  internal void PresentUnchangedOutcome(AssistedResult outcome,long evidenceAtStart,string networkAtStart) {
   bool noWrite=outcome.Outcome==AssistedOutcome.CancelledNoChange||outcome.Outcome==AssistedOutcome.NoChange||
    outcome.Outcome==AssistedOutcome.StalePreview||
    (outcome.Outcome==AssistedOutcome.Refused&&!outcome.Changed)||
    outcome.Code=="EXPLICIT_TRUST_DECLINED"||outcome.Code=="ALL_PROVIDERS_UNAVAILABLE"||outcome.Code=="CONNECTION_SELECTION_TIMEOUT";
   bool recoveredActive=outcome.Outcome==AssistedOutcome.RecoveredVerified&&isActive&&needsRestore&&!recoveryNeeded;
   bool preserve=(noWrite&&!outcome.Changed||recoveredActive)&&isActive&&needsRestore&&!recoveryNeeded&&evidenceAtStart==Volatile.Read(ref evidenceSerial)&&
    !string.IsNullOrWhiteSpace(networkAtStart)&&networkAtStart==NetworkRevisionForEvidence();
   if(!preserve){
    ShowJournalHint();checksPassed=false;
    if(needsRestore&&!recoveryNeeded)ScheduleStatusResync();
    return;
   }
   // These coordinator outcomes made no lasting writes; retain live state unless persisted child uncertainty wins.
   AdoptPending();Title(()=>BridgeTitle);Detail(null);UpdateDetailsText();UpdateButtons();
  }
  internal static string AssistedDisplayCode(AssistedResult result) {
   if(result.Outcome==AssistedOutcome.RecoveredVerified)return "ASSISTED_BASELINE_RESTORED";
   if(result.Outcome==AssistedOutcome.StalePreview)return "ASSISTED_CONTEXT_CHANGED";
   if(result.Outcome==AssistedOutcome.Suspended)return "ASSISTED_NETWORK_SUSPENDED";
   if(result.Code=="UNFINISHED_NATIVE_JOURNAL")return "RECOVERY_REQUIRED";
   string underlying=null,conflictCode=null;
   if(!string.IsNullOrWhiteSpace(result.Output)) {
    try{using var doc=JsonDocument.Parse(result.Output);var root=doc.RootElement;if(root.ValueKind==JsonValueKind.Object){
     if(root.TryGetProperty("ConflictCode",out var cc)&&cc.ValueKind==JsonValueKind.String)conflictCode=cc.GetString();
     if(root.TryGetProperty("Code",out var code)&&code.ValueKind==JsonValueKind.String)underlying=code.GetString();
     else if(root.TryGetProperty("Status",out var st)&&st.ValueKind==JsonValueKind.Object&&st.TryGetProperty("Code",out var sc)&&sc.ValueKind==JsonValueKind.String)underlying=sc.GetString();
    }}catch(JsonException){underlying=result.Output;}
   }
   if(result.Code=="FOREIGN_POLICY_CONFLICT") {
    string cToken=CodeTable.TokenOf(conflictCode);
    if(CodeTable.Known(cToken))return cToken;
    string uToken=CodeTable.TokenOf(underlying);
    if(CodeTable.Known(uToken))return uToken;
    return "NRPT_CONFLICT";
   }
   string token=CodeTable.TokenOf(underlying);
   if(token=="APPLY_FAILED_ROLLED_BACK"&&!string.IsNullOrWhiteSpace(underlying)) {
    int colon=underlying.IndexOf(':');
    if(colon>0&&colon+1<underlying.Length) {
     string inner=CodeTable.TokenOf(underlying.Substring(colon+1));
     if(inner=="VPN_DNS_BLOCKED"||inner=="NRPT_NOT_EFFECTIVE"||inner=="HOSTS_CONFLICT"||inner=="NRPT_GPO_CONFLICT"||inner=="NRPT_CONFLICT")return inner;
    }
   }
   if(token=="ASSISTED_NETWORK_CHANGED")return "ASSISTED_NETWORK_SUSPENDED";
   if(token=="ASSISTED_PREVIEW_STALE"||token=="ASSISTED_PREVIEW_EXPIRED"||token=="ASSISTED_PROVIDER_CHANGED")return "ASSISTED_CONTEXT_CHANGED";
   if(CodeTable.Known(underlying))return CodeTable.TokenOf(underlying);
   return CodeTable.Known(result.Code)?CodeTable.TokenOf(result.Code):"ASSISTED_PREPARE_REFUSED";
  }
  internal static string AssistedConflictTargets(string output) {
   if(string.IsNullOrWhiteSpace(output))return null;
   try {using var doc=JsonDocument.Parse(output);return AssistedConflictTargets(doc.RootElement);}
   catch(JsonException){return null;}
  }
  static string AssistedConflictTargets(JsonElement snapshot)=>
   snapshot.ValueKind==JsonValueKind.Object&&snapshot.TryGetProperty("ConflictTargets",out var targets)&&targets.ValueKind==JsonValueKind.Array
    ?string.Join(", ",targets.EnumerateArray().Where(t=>t.ValueKind==JsonValueKind.String).Select(t=>t.GetString())):null;
  internal static string AssistedConflictServices(string output) {
   if(string.IsNullOrWhiteSpace(output))return null;
   try {using var doc=JsonDocument.Parse(output);return AssistedConflictServices(doc.RootElement);}
   catch(JsonException){return null;}
  }
  internal static string AssistedConflictServices(JsonElement root) {
   if(root.ValueKind!=JsonValueKind.Object)return null;
   var status=root.TryGetProperty("Status",out var st)&&st.ValueKind==JsonValueKind.Object?st:root;
   var names=new System.Collections.Generic.List<string>();
   void AddName(string n){if(!string.IsNullOrWhiteSpace(n)&&!names.Contains(n,StringComparer.OrdinalIgnoreCase))names.Add(n);}
   if(status.TryGetProperty("Conflicts",out var conflicts)&&conflicts.ValueKind==JsonValueKind.Array) {
    foreach(var c in conflicts.EnumerateArray()) {
     if(c.ValueKind!=JsonValueKind.Object)continue;
     string src=c.TryGetProperty("Source",out var sp)&&sp.ValueKind==JsonValueKind.String?sp.GetString():"";
     string name=c.TryGetProperty("Name",out var np)&&np.ValueKind==JsonValueKind.String?np.GetString():"";
     string disp=c.TryGetProperty("DisplayName",out var dp)&&dp.ValueKind==JsonValueKind.String?dp.GetString():"";
     string comm=c.TryGetProperty("Comment",out var cp)&&cp.ValueKind==JsonValueKind.String?cp.GetString():"";
     string servers="";
     if(c.TryGetProperty("NameServers",out var ns)&&ns.ValueKind==JsonValueKind.Array)
      servers=string.Join(", ",ns.EnumerateArray().Where(x=>x.ValueKind==JsonValueKind.String).Select(x=>x.GetString()).Where(x=>!string.IsNullOrWhiteSpace(x)));
     string label=src=="AgUnlockerMarker"||comm.Contains("AG_UNLOCKER",StringComparison.OrdinalIgnoreCase)?"AG Unlocker"
      :src=="NovaDnsMarker"||comm.Contains("NOVA_DNS",StringComparison.OrdinalIgnoreCase)?"Nova DNS"
      :src=="GroupPolicy"?"Windows Group Policy (GPO)"
      :name.StartsWith("AntigravityDns:",StringComparison.OrdinalIgnoreCase)||name.StartsWith("AGDNS:",StringComparison.OrdinalIgnoreCase)?"Antigravity-Gemini-DNS (AGDNS)"
      :!string.IsNullOrWhiteSpace(disp)?disp
      :!string.IsNullOrWhiteSpace(comm)?comm
      :!string.IsNullOrWhiteSpace(name)?name
      :"DNS rule";
     if(!string.IsNullOrWhiteSpace(servers))label+=" ("+servers+")";
     AddName(label);
    }
   }
   if(status.TryGetProperty("HostsConflicts",out var hosts)&&hosts.ValueKind==JsonValueKind.Array&&hosts.GetArrayLength()>0) {
    string firstHost="";
    foreach(var h in hosts.EnumerateArray()) {
     if(h.ValueKind==JsonValueKind.Object&&h.TryGetProperty("Host",out var hp)&&hp.ValueKind==JsonValueKind.String){firstHost=hp.GetString();break;}
    }
    AddName(string.IsNullOrWhiteSpace(firstHost)||firstHost=="hosts"?"Windows hosts file":"Windows hosts file ("+firstHost+")");
   }
   return names.Count>0?string.Join(", ",names):null;
  }
  partial void OverrideConsentForTests(string title,string detail,ref bool? decision);
  bool ConfirmConsent(string title,string detail){bool? decision=null;OverrideConsentForTests(title,detail,ref decision);return decision??ProviderConsentForm.Confirm(this,title,detail);}
  internal bool AssistedTrust(AssistedPrepared prepared,CancellationToken token=default) {
   if(token.IsCancellationRequested)return false;
   if(ConnectionTrust.CoversPrepared(prepared))return true;
   var boundary=ConnectionTrust.Describe(prepared);string stamp=ConnectionTrust.ContextStamp(prepared.Request);
   string op=boundary.Operator.StartsWith("unverified",StringComparison.Ordinal)?(L.En?"Operator not independently verified":"Оператор не подтверждён независимой проверкой"):boundary.Operator;
   string pins=boundary.Pins.Length==0?(L.En?"none":"нет"):string.Join(", ",boundary.Pins);
   string detail=(L.En?"Provider and verification\n":"Провайдер и проверка\n")+
    L.T("Для этого провайдера найден новый или изменившийся адрес подключения. TLS-сертификаты проверяются Windows.")+"\n"+
    "• "+DisplayProfile(prepared.Request.Profile)+" — "+op+"\n\n"+
    (L.En?"Addresses and scope\n":"Адреса и охват\n")+
    "• "+boundary.Endpoint+"\n"+
    "  IP: "+pins+"\n"+
    "  "+(L.En?"Services: ":"Домены: ")+string.Join(", ",boundary.Scopes)+"\n\n"+
    (L.En?"Persistence and revocation\n":"Срок и отзыв\n")+
    L.T("Выбор сохранится — повторно спрашивать не будем. Сбросить можно в «Настройках».");
   if(prepared.Before.Active)detail+="\n\n"+L.T("Текущий маршрут этого моста будет заменён. Чужие правила сохраняются.");
   if(!ConfirmConsent(L.T("Подтверждение доверия"),detail)||token.IsCancellationRequested)return false;
   if(stamp!=ConnectionTrust.ContextStamp(prepared.Request)||boundary.Key!=ConnectionTrust.Describe(prepared).Key)return false;
   ConnectionTrust.RememberBoundaries(new[]{boundary});trustRevokedWhileActive=false;return true;
  }
  internal async Task RevokeAssistedTrust(){
   if(busy)return;
   ConnectionTrust.Revoke();offer=null;
   string j=ReadRecoveryJournal();
   bool unreadableJournal=!string.IsNullOrWhiteSpace(j)&&Recovery.PhaseOfJournal(j)==null;
   bool maybeActive=isActive||needsRestore||recoveryNeeded||unreadableJournal;
   trustRevokedWhileActive=maybeActive;
   Log(L.T("Доверие к провайдерам отозвано."));
   // Revoking consent also stops an applied route through the ordinary, journalled
   // restore path. A refused UAC/restore must remain visibly unconfirmed.
   if(needsRestore||unreadableJournal){
    await Mutate("restore");
    string afterJ=ReadRecoveryJournal();
    bool stillUnreadable=!string.IsNullOrWhiteSpace(afterJ)&&Recovery.PhaseOfJournal(afterJ)==null;
    if(needsRestore||stillUnreadable){
     trustRevokedWhileActive=true;
     Log(L.En?"Trust is revoked, but Windows has not confirmed route removal. Disconnect the bridge to finish.":"Доверие отозвано, но Windows не подтвердила удаление маршрута. Завершите отключение моста.");
    }else{
     trustRevokedWhileActive=false;
    }
   }
   UpdateButtons();
  }
  internal bool AuthorizeConnectionSet(AssistedRequest[] requests,AssistedPrepared prepared=null) {
   // Bind consent to the metadata observed before opening a modal. A catalog change
   // while the choice is open must not acquire a new grant after the user clicks Allow.
   if(requests==null||requests.Length==0||requests.Length>16)return false;
   var token=currentCts?.Token??CancellationToken.None;if(token.IsCancellationRequested)return false;
   var stamps=requests.Select(ConnectionTrust.ContextStamp).ToArray();
   var boundaries=requests.Select(ConnectionTrust.Describe).ToArray();
   if(requests.All(ConnectionTrust.Covers))return true;
   bool migration=ConnectionTrust.MigrationReviewPending;
   var toShow=migration
    ?requests.Select((r,i)=>(Req:r,Boundary:boundaries[i])).ToArray()
    :requests.Select((r,i)=>(Req:r,Boundary:boundaries[i])).Where(x=>!ConnectionTrust.Covers(x.Req)).ToArray();
   string FormatItem((AssistedRequest Req,ConnectionTrust.Boundary Boundary) x){
    var b=x.Boundary;
    string op=b.Operator.StartsWith("unverified",StringComparison.Ordinal)?(L.En?"Operator not independently verified":"Оператор не подтверждён независимой проверкой"):b.Operator;
    string pins=b.DiscoveryOnly?(L.En?"Addresses will be resolved at connect time":"Адреса будут определены при подключении"):string.Join(", ",b.Pins);
    return "• "+DisplayProfile(x.Req.Profile)+" — "+b.Endpoint+"\n  IP: "+pins+"\n  "+op;
   }
   string names=string.Join("\n\n",toShow.Select(FormatItem));
   string detail=(L.En?"Provider and verification\n":"Провайдер и проверка\n")+
    (WindowsCapabilities.NativeDohSupported
     ?L.T("Выбранные сервисы будут использовать зашифрованный DNS (DoH) указанных провайдеров. TLS-сертификаты проверяются Windows. После подтверждения потребуется запрос прав администратора (UAC).")
     :(L.En
      ?"Windows 10 does not have built-in OS DoH. AGDNS will automatically use NRPT (DNS port 53 with TLS 443 verification) or fall back to DoH+TLS-verified scoped hosts entries if port 53 is unavailable. Administrator approval (UAC) is required."
      :"В Windows 10 нет системного DoH. AGDNS автоматически использует NRPT (DNS порт 53 с проверкой TLS 443), а при недоступности порта 53 перейдёт в запасной режим hosts (резолв через DoH + проверка TLS 443). Потребуется подтверждение UAC."))+
    (migration?"\n\n"+(L.En?"Review saved permissions once to confirm exact provider, IP and service boundaries.":"Подтвердите сохранённое разрешение один раз для точных границ провайдера, адресов и сервисов."):"")+
    "\n\n"+(L.En?"Addresses and scope\n":"Адреса и охват\n")+
    names+
    "\n\n"+(L.En?"Services: ":"Домены: ")+string.Join(", ",requests[0].Targets)+
    "\n\n"+(L.En?"Persistence and revocation\n":"Срок и отзыв\n")+
    L.T("Выбор сохранится — повторно спрашивать не будем. Сбросить можно в «Настройках».");
   if(toShow.Any(x=>x.Boundary.DiscoveryOnly)){
    detail+="\n\n"+(L.En?"Bootstrap lookup may query system DNS and public DoH resolvers for the provider hostname.":"При поиске адресов bootstrap может запрашивать имя провайдера у системного DNS и публичных DoH-резолверов.");
   }
   if(!ConfirmConsent(migration?(L.En?"Review saved permissions":"Проверка сохранённого разрешения"):L.T("Разрешённые провайдеры"),detail)||token.IsCancellationRequested)return false;
   if(!stamps.SequenceEqual(requests.Select(ConnectionTrust.ContextStamp))||!boundaries.Select(b=>b.Key).SequenceEqual(requests.Select(ConnectionTrust.RequestKey)))return false;
   ConnectionTrust.RememberBoundaries(toShow.Select(x=>x.Boundary));trustRevokedWhileActive=false;return true;
  }
  internal AssistedRequest[] ConnectionCandidates(AssistedRequest selected) {
   // Legacy Pool entries have only provider ID and timestamp: no scope, network or catalog fingerprint.
   // They cannot establish comparable evidence. Keep catalog order until measurements carry that context.
   var alternatives=profiles.Where(x=>!x.Custom&&!x.Experimental&&x.Name!=selected.Profile&&x.Servers.Length>0);
   return new[]{selected}.Concat(alternatives.Select(x=>selected with{Profile=x.Name,Template=x.Template,Servers=x.Servers.ToImmutableArray(),Mode=AssistedMode.Native})).Take(4).ToArray();
  }
  // Self-repair: a confirmed drift the repair covers (own rules gone, provider down, resolver mismatch) is repaired without a click whenever
  // Windows will not ask (the program runs with administrator rights, e.g. «Запуск от администратора»); otherwise the yellow «Починить» waits
  // for one click. The repair is the ordinary journalled, compensated enable that may move to another allowed provider. At most once in
  // 5 minutes and three times an hour; never during another operation, after a manual disconnect, with an offer open or while recovery is pending.
  readonly System.Collections.Generic.List<DateTime> autoRepairs=new();
  partial void OverrideRepairPrivilegeForTests(ref bool? allowed);
  bool CanRepairWithoutPrompt(){bool? allowed=null;OverrideRepairPrivilegeForTests(ref allowed);return allowed??Program.IsAdmin();}
  internal async Task<bool> AutoRepairAsync(HealthReport r){
   var now=DateTime.UtcNow;autoRepairs.RemoveAll(t=>now-t>TimeSpan.FromHours(1));
   if(!MutationAvailable||busy||failoverOfferRunning||FailoverGuard.Triggered(settings.AutoFailover,r)||!known||!needsRestore||recoveryNeeded||offer!=null||trustRevokedWhileActive||assisted!=null&&(assisted.ManualOff||assisted.RecoveryPending))return false;
   if(scopePendingApply||windowSession.Interactive&&!CanRepairSelectedScope(ReadRecoveryJournal()))return false;
   if(!CanRepairWithoutPrompt()||autoRepairs.Count>=3||autoRepairs.Count>0&&now-autoRepairs[^1]<TimeSpan.FromMinutes(5))return false;
   if(windowSession.Interactive){
    var p=Current;
    var req=new AssistedRequest(AssistedMode.Native,p.SelectionId,p.Template,p.Servers.ToImmutableArray(),Program.Targets.ToImmutableArray(),Program.Gemini,Program.Google,true,Program.EffectiveCore,Program.Discord);
    if(!ConnectionTrust.Covers(req))return false; // Never pop a modal consent dialog from background auto-repair.
   }
   autoRepairs.Add(now);Log("Автопочинка моста ("+r.Code+"): без запроса Windows.");
   try{await MutateCore("enable",true,false);}catch(Exception e){Log("Автопочинка не удалась: "+e.Message);}
   return true;
  }
  internal static bool CanRepairSelectedScope(string journal) {
   try {
    using var doc=JsonDocument.Parse(journal??"");
    var root=doc.RootElement;
    if(root.GetProperty("Phase").GetString()!="Active")return false;
    var targets=root.GetProperty("Targets").EnumerateArray().Select(t=>t.GetString()).ToArray();
    return Program.IsKnownScope(targets)&&targets.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(Program.Targets);
   }catch(Exception e) when(e is JsonException||e is System.Collections.Generic.KeyNotFoundException||e is InvalidOperationException){return false;}
  }
  partial void MutationOverrideAvailableForTests(ref bool available);
  partial void OverrideMutationForTests(string action,bool repair,ref bool handled,ref Task work);
  internal static AssistedMode BridgeActionMode(string action)=>action=="restore"?AssistedMode.Disable:AssistedMode.Native;
  bool MutationAvailable{get{bool available=false;MutationOverrideAvailableForTests(ref available);return windowSession.Interactive||available;}}
  async Task Mutate(string action,bool repair=false)=>await MutateCore(action,repair,true);
  async Task MutateCore(string action,bool repair,bool allowFallback) {
   bool handled=false;Task work=null;OverrideMutationForTests(action,repair,ref handled,ref work);
   if(handled){await work;return;}
   if(!windowSession.Interactive)throw new InvalidOperationException("Synthetic UI requires a mutation hook.");
   if(busy)return;
   if(action!="enable"&&action!="restore")throw new ArgumentException("Unsupported assisted action");
   var p=Current;bool geminiAtStart=Program.Gemini;PerfLog.Mark("mutate "+action+" begin");
   if(action=="enable"&&p.Retired){Log("Профиль «"+p.Name+"» больше не входит в каталог: выберите другой профиль.");return;}
   var transition=System.Diagnostics.Stopwatch.StartNew();
   string transitionPhase="snapshot",transitionOutcome="interrupted";
   long phaseStarted=0;
   EnsureAssisted();
   assistedBackend.Progress=phase=>{
    if(IsDisposed)return;
    long elapsed=transition.ElapsedMilliseconds;
    Log("Transition "+transitionPhase+" completed ms="+(elapsed-phaseStarted));
    transitionPhase=phase;phaseStarted=elapsed;
    Title(()=>phase=="apply"?L.T("Подключение…"):phase=="disable"?L.T("Отключение…"):L.T("Проверка DNS…"));
   };
   currentCts?.Cancel();currentCts?.Dispose();currentCts=new CancellationTokenSource();var token=currentCts.Token;
   lastCode="";lastInstruction=null;
   if(action=="enable"&&!needsRestore)InvalidateNetworkEvidence();
   // AG-P1-02: Capture evidenceAtStart AFTER InvalidateNetworkEvidence so Settle does not discard the fresh connect verification.
   long evidenceAtStart=Volatile.Read(ref evidenceSerial);string networkAtStart=NetworkRevisionForEvidence();
   SetBusy(true);offer=null;serviceReport=null;
   Title(()=>action=="restore"?L.T("Отключение…"):L.T("Подключение…"));
   Log(action=="restore"?"Отключение моста…":repair?"Починка моста: "+p.Name:"Подготовка маршрута: "+p.Name);
   if(action=="restore"&&settings.GuardClaude)EnforceClaudeGuard(forceClose:true);
   if(action=="enable")Log(L.En?"Validating the selected endpoint for this network; the full benchmark is not repeated.":"Проверяю выбранный endpoint для текущей сети; общий замер не повторяется.");
   try {
    // The bridge button requests provider policy; a successful direct transport probe cannot satisfy it.
    var mode=BridgeActionMode(action);
    var request=new AssistedRequest(mode,p.SelectionId,p.Template,p.Servers.ToImmutableArray(),Program.Targets.ToImmutableArray(),Program.Gemini,Program.Google,repair,Program.EffectiveCore,Program.Discord);
    AssistedResult outcome;
    if(action=="enable") {
     var requests=allowFallback?ConnectionCandidates(request):new[]{request};
     bool? permission=null;
     bool Permit(AssistedPrepared prepared=null)=>permission??(permission=AuthorizeConnectionSet(requests,prepared)).Value;
     string appliedProfile=p.SelectionId;
     // Consent is asked before the run starts: time spent reading the dialog used to eat the 70 s candidate deadline and end a
     // consented switch in CONNECTION_SELECTION_TIMEOUT.
     if(!Permit())outcome=new AssistedResult(AssistedOutcome.Refused,"EXPLICIT_TRUST_DECLINED",false,"NONE",null);
     else outcome=await assisted.RunCandidates(requests,(preview,ct)=>Task.FromResult(!ct.IsCancellationRequested&&Permit(preview)&&AssistedTrust(preview,ct)),
      candidate=>Permit()&&ConnectionTrust.Covers(candidate),(candidate,index)=>{
       appliedProfile=candidate.Profile;
       if(index>0){Log("Fallback: "+candidate.Profile);Title(()=>L.T("Профиль недоступен. Проверяю другой…"));}
      },token);
     if(outcome.Outcome==AssistedOutcome.NativeVerified&&appliedProfile!=p.SelectionId) {
      int selected=profiles.FindIndex(x=>x.SelectionId==appliedProfile);if(selected>=0){p=profiles[selected];profileSelect.SetSelectedSilently(selected);settings.Profile=p.SelectionId;SaveSettings();UpdateDetailsText();Log("Применён разрешённый альтернативный профиль: "+p.Name);}
     }
     // Windows 10 automatic compatibility cascade: if OS lacks native DoH and Plain DNS port 53 was blocked/unavailable,
     // automatically try DoH+TLS-validated scoped hosts fallback (exact hosts only, no manual compat toggle required).
     string win10FailCode=CodeTable.TokenOf(AssistedCoordinator.FailureCode(outcome)??outcome.Code);
     if(!WindowsCapabilities.NativeDohSupported&&!needsRestore&&!token.IsCancellationRequested&&
        outcome.Outcome==AssistedOutcome.Refused&&
        (win10FailCode=="ALL_PROVIDERS_UNAVAILABLE"||win10FailCode=="DOH_NO_VALIDATED_ENDPOINT"||win10FailCode=="DNS_TIMEOUT_OR_UNREACHABLE_OR_TLS_FAILURE"||win10FailCode=="BOOTSTRAP_NO_ADDRESS"||win10FailCode=="BOOTSTRAP_TIMEOUT")&&
        Program.Targets.Any(t=>!t.StartsWith(".",StringComparison.Ordinal))&&
        permission==true){
      Log("Windows 10: NRPT Plain DNS недоступен (порт 53 заблокирован или не поддерживается провайдером); пробую автоматический запасной режим hosts (DoH + TLS)...");
      Title(()=>L.En?"Windows 10 fallback (hosts + DoH)...":"Режим Windows 10 (hosts + DoH)…");
      var altPlan=new ConflictResolutionPlan{EnableAltHosts=true};
      var altOutcome=await ConflictResolver.ExecuteAsync(altPlan,null,p.Servers,p.Template,token,p.Custom?null:p.Name);
      Log("Windows 10 AltHosts fallback: "+(altOutcome.Code??"UNKNOWN"));
      if(altOutcome.Ok&&altOutcome.AltHostsActive){
       transitionOutcome="ALT_HOSTS_ACTIVE";
       history.Append("win10-alt-hosts","ALT_HOSTS_ACTIVE",true,p.Custom?"custom":p.Name);
       if(!IsDisposed){
        SetBusy(false);
        string directAlt=StatusFromOperation("resolve-conflicts",0,altOutcome.EngineJson);
        Present(directAlt??altOutcome.EngineJson);
       }
       return;
      }
     }
    }else outcome=await assisted.Run(request,null,token);
    transitionOutcome=outcome.Code;
    if(IsDisposed)return;
    if(!outcome.Attempts.IsDefaultOrEmpty)foreach(var attempt in outcome.Attempts){Log("Connect candidate "+attempt.Profile+": "+attempt.Code);if(!string.IsNullOrWhiteSpace(attempt.Detail))LogBlock(attempt.Detail);}
    bool verified=outcome.Outcome==AssistedOutcome.NativeVerified||outcome.Outcome==AssistedOutcome.DisabledVerified;
    if(verified&&assistedBackend.LastSnapshot!=null) {
     using var snapshot=JsonDocument.Parse(assistedBackend.LastSnapshot.Output);
     using var operation=JsonDocument.Parse(string.IsNullOrWhiteSpace(outcome.Output)?"{}":outcome.Output);
     var status=snapshot.RootElement.GetProperty("Status");checksPassed=outcome.Outcome==AssistedOutcome.NativeVerified;
     Settle(JsonSerializer.Serialize(new{State=status.GetProperty("State").GetString(),Status=status,Operation=operation.RootElement},Program.JsonOptions),evidenceAtStart,networkAtStart);
     if(outcome.Outcome==AssistedOutcome.NativeVerified&&isActive&&needsRestore){
      var appliedScope=ReconcileJournalScope(request.Targets,ScopeNow);
      if(appliedScope!=BridgeScope.None)activeBridgeScope=appliedScope;
      scopePendingApply=false;
      UpdateDetailsText();UpdateButtons();
     }
     if(outcome.Outcome==AssistedOutcome.DisabledVerified||outcome.Outcome==AssistedOutcome.NativeVerified)trustRevokedWhileActive=false;
     if(outcome.Outcome==AssistedOutcome.DisabledVerified){try{await Task.Run(()=>ConflictResolver.RollbackUserBackup(onlyRestoreOnDisconnect:true));}catch{}}
     ConnectionOutcome(()=>ConnectionReplacementNote(outcome,request.Profile,L.En)?.Replace(AppSettings.CustomProfileId,settings.CustomName));
     if(outcome.Outcome==AssistedOutcome.NativeVerified&&assistedBackend.AddressPlan!=null) {
      var plan=assistedBackend.AddressPlan;
      if(plan.Source=="found")SavedAddresses.Put(settings.SavedAddrs,p.Template,plan.Servers,plan.FoundUtc);
      settings.LastAddrSource=plan.Source;settings.LastAddrTime=plan.FoundUtc==default?DateTime.UtcNow.ToString("o"):plan.FoundUtc.ToString("o");
      settings.LastAddrServers=string.Join(",",plan.Servers);settings.LastAddrTemplate=p.Template;SaveSettings();
     }
     lastCode="";lastInstruction=null;Log(outcome.Code);
    }else if(outcome.Outcome==AssistedOutcome.RecoveryRequired) {
     ShowJournalHint();recoveryNeeded=true;needsRestore=true;checksPassed=false;InvalidateNetworkEvidence();
     string journal=Recovery.ReadJournal();
     string unconfirmed=action=="enable"?Recovery.ConnectUnconfirmedJson(outcome.Code,journal):Recovery.UnconfirmedJson(outcome.Code,journal);
     ShowOperationFailure(unconfirmed,geminiAtStart);
     LogBlock(unconfirmed);
    }else {
     PresentUnchangedOutcome(outcome,evidenceAtStart,networkAtStart);
     Log(outcome.Code);
     if(!string.IsNullOrWhiteSpace(outcome.Output)&&(outcome.Attempts.IsDefaultOrEmpty||outcome.Attempts[^1].Detail!=outcome.Output))LogBlock(outcome.Output);
     if(outcome.Outcome==AssistedOutcome.CancelledNoChange||outcome.Code=="EXPLICIT_TRUST_DECLINED"){
      if(!recoveryNeeded){Title(()=>BridgeTitle);Detail(()=>L.T("Операция отменена"));UpdateDetailsText();}
     }
     else if(outcome.Outcome!=AssistedOutcome.NoChange) {
      if(outcome.Code=="ALL_PROVIDERS_UNAVAILABLE"||outcome.Code=="CONNECTION_SELECTION_TIMEOUT")ShowConnectionUnavailable(outcome);
      else {
       string failure=AssistedDisplayCode(outcome);
       bool conflict=outcome.Code=="FOREIGN_POLICY_CONFLICT";
       ShowFailure(failure,null,geminiAtStart,conflict?AssistedConflictTargets(outcome.Output):null,conflict?Doctor.HasAgUnlockerMarker(outcome.Output):false,conflict?AssistedConflictServices(outcome.Output):null);
      }
     }
    }
    if(outcome.Outcome==AssistedOutcome.DisabledVerified)Title(()=>L.T("Мост отключён"));
    history.Append(repair?"repair":action,outcome.Code,verified,p.Custom?"custom":p.Name);
   }catch(Exception e)when(!(e is OperationCanceledException)&&!IsDisposed&&IsHandleCreated){
    // Windows may already have been changed: once busy is cleared, read the real state back instead of keeping the state from before the operation.
    Log("Операция прервана ошибкой: "+e.GetType().Name);BeginInvoke(new Action(()=>{_=RefreshStatus();}));throw;
   }finally {
    PerfLog.Mark("mutate "+action+" end ("+transitionOutcome+", "+transition.ElapsedMilliseconds+" ms)");if(!IsDisposed)Log("Transition "+transitionPhase+" completed ms="+(transition.ElapsedMilliseconds-phaseStarted)+"; totalMs="+transition.ElapsedMilliseconds+" outcome="+transitionOutcome);
    if(!IsDisposed){SetBusy(false);if(action=="enable"&&healthSched!=null&&!assisted.ManualOff&&!assisted.RecoveryPending)healthSched.Trigger(HealthTrigger.Manual);}
   }
  }
 }
}
