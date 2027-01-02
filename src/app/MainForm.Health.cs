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
  void InitHealth(){
   var options=healthOptions=new HealthOptions{Targets=Program.Hosts};
   healthSched=new HealthScheduler(()=>DateTime.UtcNow,options);healthMon=new HealthMonitor(new HealthMonitor.Live(),options);healthCts=new CancellationTokenSource();
   healthTimer=new System.Windows.Forms.Timer{Interval=5000};healthTimer.Tick+=async(_,__)=>await HealthTick();healthTimer.Start();
   if(windowSession.Interactive){
    guardTimer=new System.Windows.Forms.Timer{Interval=1500};
    guardTimer.Tick+=(_,__)=>{EnforceClaudeGuard();_=CheckClaudeLocationAsync(false);};
    guardTimer.Start();
   }
   seenNetwork=NetworkRevisionForEvidence();
   try{System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged+=OnNetworkChanged;System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged+=OnNetworkAvailabilityChanged;Microsoft.Win32.SystemEvents.PowerModeChanged+=OnPowerChanged;}catch{}
   if(windowSession.Interactive){try{routeWatcher=new RouteWatcher(()=>NetworkMaybeChanged());}catch{}}
   healthSched.Trigger(HealthTrigger.Startup);
  }
  void StopHealth(){
   try{routeWatcher?.Dispose();}catch{}
   routeWatcher=null;
   try{System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged-=OnNetworkChanged;System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged-=OnNetworkAvailabilityChanged;Microsoft.Win32.SystemEvents.PowerModeChanged-=OnPowerChanged;}catch{}
   try{healthTimer?.Stop();healthTimer?.Dispose();healthCts?.Cancel();healthCts?.Dispose();}catch(ObjectDisposedException){}
   try{guardTimer?.Stop();guardTimer?.Dispose();}catch(ObjectDisposedException){}
   try{locationMon.Dispose();}catch{}
   healthTimer=null;healthCts=null;guardTimer=null;
  }
  internal void InvalidateNetworkEvidence(){
   Interlocked.Increment(ref evidenceSerial);opSerial++;
   checksPassed=false;networkEvidenceUtc=default;speed=null;evidenceUncertain=needsRestore;MarkBenchStale();
   lock(pings){pings.Clear();pingPending.Clear();}
   UpdateDetailsText();UpdateButtons();
  }
  void NetworkEvidenceChanged(HealthTrigger trigger){
   Interlocked.Increment(ref evidenceSerial);
   locationMon.Invalidate();   // fail-closed: a new path may carry a new location
   try{if(IsHandleCreated&&!IsDisposed)BeginInvoke(new Action(()=>{if(IsDisposed)return;InvalidateNetworkEvidence();healthSched?.Trigger(trigger);}));}catch(InvalidOperationException){}
  }
  void OnNetworkChanged(object s,EventArgs e)=>NetworkMaybeChanged();
  void OnNetworkAvailabilityChanged(object s,System.Net.NetworkInformation.NetworkAvailabilityEventArgs e)=>NetworkMaybeChanged();
  internal bool NetworkMaybeChanged(){string now=NetworkRevisionForEvidence();string was=Interlocked.Exchange(ref seenNetwork,now);if(now!=null&&now==was)return false;NetworkEvidenceChanged(HealthTrigger.NetworkChange);return true;}
  void OnPowerChanged(object s,Microsoft.Win32.PowerModeChangedEventArgs e){if(e.Mode==Microsoft.Win32.PowerModes.Resume)NetworkEvidenceChanged(HealthTrigger.Resume);}
  string NetworkRevisionForEvidence()=>windowSession.NetworkRevision();
  string BenchmarkContext(){var network=NetworkRevisionForEvidence();return network==null?null:network+"|"+string.Join("|",Program.Targets);}
  string HealthContext(){var network=NetworkRevisionForEvidence();return network==null?null:EvidenceContext.Hash(network+"|"+Current.Template+"|"+string.Join("|",Program.Targets)+"|"+ReadRecoveryJournal()+"|"+CatalogEvidenceRevision());}
  bool failoverOfferRunning;
  async Task HealthTick(){
   if(healthSched==null||healthRunning||busy||benchRunning||exiting)return;
   NetworkMaybeChanged();
   // AG-P1-18: Do not force a 5-minute CIM/Manual storm on Doctor.Freshness; HealthScheduler's Light/Periodic cadence governs background checks.
   if(!healthSched.TryStart(out var trigger))return;
   int serial=opSerial;long revision=Volatile.Read(ref evidenceSerial);string context=HealthContext();
   healthRunning=true;HealthReport report=null;var token=healthCts.Token;
   try{report=await Task.Run(()=>healthMon.CheckAsync(trigger,token));}
   catch(OperationCanceledException){healthSched.Finished(HealthKind.Unknown,false,contextDrifted:true);healthRunning=false;return;}
   catch(Exception e){if(!IsDisposed)InvalidateNetworkEvidence();Log("Проверка моста не удалась: "+e.Message);healthSched.Finished(HealthKind.Unknown);healthRunning=false;return;}
   healthRunning=false;
   bool superseded=!busy&&(serial!=opSerial||revision!=Volatile.Read(ref evidenceSerial));
   bool ctxDrifted=!busy&&!superseded&&(context==null||context!=HealthContext());
   bool ctxInvalid=superseded||ctxDrifted;
   healthSched.Finished(ctxInvalid?HealthKind.Unknown:report.Kind,!ctxInvalid&&report.Kind==HealthKind.Suspect,contextDrifted:ctxInvalid);
   if(IsDisposed)return;
   // An operation started during the check: this report describes the state before it, so it is not shown. The check runs again once the operation has settled.
   if(busy){healthSched.Trigger(HealthTrigger.Manual);return;}
   // A newer operation or evidence refresh superseded this in-flight check; drop the stale report without wiping fresh evidence.
   if(superseded)return;
   if(ctxDrifted){InvalidateNetworkEvidence();return;}
   ApplyHealth(report);
  }
  async Task FailoverOfferAsync(){
   if(IsDisposed||busy||failoverOfferRunning)return;
   if(assisted!=null&&(assisted.ManualOff||assisted.RecoveryPending))return;
   failoverOfferRunning=true;
   try{
    var now=DateTime.UtcNow;failover.Failed(Current.Name,now);
    var refused=failover.Refusal(null,now);
    if(refused!=null){history.Append("failover-refused",refused,false,Current.Name);return;}
    await OfferAlternativeAsync(Current,"PROVIDER_DOWN",lifeCts.Token);
    if(IsDisposed||busy)return;
    var o=offer;if(o==null)return;
    var refusedOffer=failover.Refusal(o.ProfileId,DateTime.UtcNow);
    if(refusedOffer!=null){offer=null;history.Append("failover-refused",refusedOffer,false,o.ProfileId);UpdateButtons();return;}
    failover.Offered(DateTime.UtcNow);
    history.Append("failover-offer","PROVIDER_DOWN",true,o.ProfileId);
    Notify(L.F("Провайдер {0} не отвечает. Переключить на {1}?",Current.Name,o.ProfileId));
   }finally{failoverOfferRunning=false;}
  }
  internal void ApplyHealth(HealthReport r){
   if(assisted!=null&&(assisted.RecoveryPending||assisted.ManualOff&&r.Kind!=HealthKind.Off)){offer=null;InvalidateNetworkEvidence();return;}
   if(r.Kind==HealthKind.Healthy&&(r.Utc==default||r.Utc>DateTime.UtcNow||DateTime.UtcNow-r.Utc>=Doctor.Freshness)){InvalidateNetworkEvidence();return;}
   if(FailoverGuard.Triggered(settings.AutoFailover,r)&&!busy&&known&&!recoveryNeeded)_=FailoverOfferAsync();
   // An offer to switch provider belongs to a provider failure. A healthy report (the provider answers again) or a drift that is not about the provider (the rules)
   // makes it stale: it must neither linger nor hide "Починить". A provider-down drift keeps it (the repair has already failed once).
   if(offer!=null&&(r.Kind==HealthKind.Healthy||(r.Kind==HealthKind.Drift&&r.Code!=HealthMonitor.ProviderDown))){offer=null;UpdateButtons();}
   // The light provider check knows only about the provider. A healthy light report clears an earlier provider-down drift and nothing else;
   // a failing one never replaces a different drift the full check has shown (the repair covers both).
   if(r.Light&&r.Kind==HealthKind.Healthy){
    lastCheck=r;providerEvidenceRevision=Volatile.Read(ref evidenceSerial);providerEvidenceIdentity=ProviderHealthIdentity();
    if(health!=null&&health.Code==HealthMonitor.ProviderDown){health=null;lastNotifiedCode=null;if(!string.IsNullOrEmpty(last))Present(last);else{UpdateDetailsText();UpdateButtons();}}
    else UpdateSummary();
    return;
   }
   if(r.Light&&r.Kind==HealthKind.Drift&&health!=null&&health.Code!=r.Code)return;
   lastCheck=r;providerEvidenceRevision=Volatile.Read(ref evidenceSerial);providerEvidenceIdentity=ProviderHealthIdentity();
   if(r.Kind==HealthKind.Unknown){InvalidateNetworkEvidence();Log("Проверка моста не удалась ("+r.Detail+"). Мост не менялся.");return;}
   if(r.Kind==HealthKind.Suspect){InvalidateNetworkEvidence();Log("Проверка моста: "+r.Code+", подтверждаю повторной проверкой.");return;}
   if(r.Kind==HealthKind.Off||r.Kind==HealthKind.Healthy){
    evidenceUncertain=false;networkEvidenceUtc=r.Utc;UpdateButtons();
    if(health!=null){health=null;lastNotifiedCode=null;if(r.Kind==HealthKind.Healthy&&!string.IsNullOrEmpty(last))Present(last);else{UpdateDetailsText();UpdateButtons();}}
    return;
   }
   // Drift
   health=r;var info=CodeTable.Lookup(r.Code);
   if(r.Code=="RECOVERY_REQUIRED"){recoveryNeeded=true;needsRestore=true;isActive=false;checksPassed=false;StatusInfo("RECOVERY_REQUIRED");subLabel.Text=CompactStatusDetail;lastCode=info.Code;}
   else if(!recoveryNeeded){
    bool partialUpgrade=string.Equals(r.Detail,"PARTIAL_UPGRADE_AVAILABLE",StringComparison.Ordinal);
    if(partialUpgrade){partialBridge=true;}
    else if(r.Code!=HealthMonitor.ProviderDown){isActive=false;}
    checksPassed=false;StatusInfo(r.Code);subLabel.Text=CompactStatusDetail;lastCode=info.Code;
   }
   UpdateButtons();
   if(r.Code=="RECOVERY_REQUIRED"||!isActive)EnforceClaudeGuard();
   if(r.CanFix)_=AutoRepairAsync(r);
   if(lastNotifiedCode!=r.Code){
    lastNotifiedCode=r.Code;
    Log("Проверка моста: "+info.Title+". "+info.Text+" "+info.Action+" ["+r.Code+(string.IsNullOrEmpty(r.Detail)?"":": "+r.Detail)+"]");
    history.Append("health",r.Code,false,Current.Custom?"custom":Current.Name);
    Notify(info.Title+". "+info.Action);
   }
  }
  async Task OfferAlternativeAsync(ProfileItem failed,string reason,CancellationToken ct){
   if(assisted!=null&&(assisted.ManualOff||assisted.RecoveryPending))return;
   int capturedSerial=opSerial;
   offer=null;Title(FindingProviderTitle);
   Log("Профиль «"+failed.Name+"» не дал рабочих адресов ("+reason+"). Проверяю остальные профили каталога: только чтение, мост не меняется.");
   SwitchOutcome res;
   var preferred=ProviderPool.Usable(settings.Pool,DateTime.UtcNow,failed.Name);
   try{using(var live=new LiveTransport())res=await Task.Run(()=>ProviderSwitch.FindAsync(ProviderSwitch.Pool(ProfileCatalog.BuiltIn,settings.SavedAddrs,DateTime.UtcNow),failed.Name,live,new BenchOptions(),ct,preferred));}
   catch(OperationCanceledException){return;}
   catch(Exception e){Log("Другого провайдера найти не удалось: "+e.Message);return;}
   if(res.Kind==SwitchKind.Cancelled||IsDisposed||capturedSerial!=opSerial||assisted!=null&&(assisted.ManualOff||assisted.RecoveryPending))return;
   if(res.Kind==SwitchKind.Offer&&profiles.Any(x=>x.Name==res.Offer.ProfileId)){
    res.Offer.Reason=reason;offer=res.Offer;
    var info=CodeTable.Lookup("PROVIDER_SWITCH_OFFERED");lastCode=info.Code;
    SwitchOfferStatus(failed.Name,res.Offer.ProfileId);subLabel.Text=CompactStatusDetail;
    Log(info.Title+": «"+res.Offer.ProfileId+"» (проверено профилей: "+res.Checked+"). "+info.Action);
    history.Append("switch-offer",info.Code,true,res.Offer.ProfileId);
   }else{
    ShowFailure("NO_WORKING_PROVIDER");
    history.Append("switch-offer","NO_WORKING_PROVIDER",false,failed.Custom?"custom":failed.Name);
   }
   UpdateButtons();
  }
  async Task SwitchToOfferedAsync(){
   if(assisted!=null&&(assisted.ManualOff||assisted.RecoveryPending)){offer=null;UpdateButtons();return;}
   var o=offer;if(o==null||busy||!known)return;
   int i=profiles.FindIndex(x=>x.Name==o.ProfileId);if(i<0){offer=null;UpdateButtons();return;}
   int prevIdx=profileSelect.SelectedIndex;string prevId=settings.Profile;
   await ProviderSwitch.ApplyAsync(o,id=>true,async id=>{
    profileSelect.SetSelectedSilently(i);settings.Profile=profiles[i].SelectionId;offer=null;UpdateDetailsText();
    Log("Переключение на «"+id+"»: начинаю обычное подключение.");
    await Mutate("enable");
    if(IsDisposed)return;
    if(isActive&&string.Equals(activeTemplate,profiles[i].Template,StringComparison.OrdinalIgnoreCase)){
     SaveSettings();failover.Switched(DateTime.UtcNow);
    }else if(prevIdx>=0&&prevIdx<profiles.Count){
     profileSelect.SetSelectedSilently(prevIdx);settings.Profile=prevId;UpdateDetailsText();MarkSelectedRow();
    }
   });
  }
  System.Windows.Forms.Timer guardTimer;
  DateTime lastGuardNotifyUtc=DateTime.MinValue;
  // Claude may connect: through a healthy bridge (unless the location is bad), or without it when a fresh check confirms Anthropic sees an allowed location.
  bool IsBridgeSafeForClaude=>locationMon.SafeFor(isActive,recoveryNeeded,settings.GuardLocation);
  // ── Location guard: Anthropic's own edge must see an allowed country before Claude may run ──
  readonly ClaudeLocationMonitor locationMon=new ClaudeLocationMonitor{LockOwned=GuardCheck.TakeLocationLockMarker()};
  LocationVerdict locationVerdict=>locationMon.Verdict;
  internal string ClaudeBlockReason()=>locationMon.Reason(isActive,recoveryNeeded,settings.GuardLocation,L.En);
  internal async Task CheckClaudeLocationAsync(bool force){
   if(!windowSession.Interactive||!settings.GuardClaude||!settings.GuardLocation||exiting||IsDisposed)return;
   try{
    var r=await locationMon.TickAsync(isActive,settings.BlockedCountries,force,lifeCts.Token);
    if(r==null||IsDisposed||exiting)return;
    var v=r.Value.Verdict;
    if(r.Value.Changed){
     Log((L.En?(v.Safe?"Location guard: ":"Location guard: BLOCKED — "):(v.Safe?"Защита местоположения: ":"Защита местоположения: БЛОК — "))+v.Summary+(v.Safe?"":" · "+v.Reason));
     if(!v.Safe)Notify(L.En?"Claude blocked: "+v.Reason:"Claude заблокирован: "+v.Reason);
    }
    if(!IsBridgeSafeForClaude){
     await LockClaudeFirewallAsync(forLocation:true);
    }else if(killSwitchActive&&!busy&&locationMon.UnlockDue()){
     // The path is good (bridge, or a verified connection without it): remove the lock. With the bridge the leak-shield stays;
     // without it the leak-shield would block Claude's direct route, so both go.
     locationMon.LastUnlockTryUtc=DateTime.UtcNow;
     try{
      var res=await Program.Elevate(isActive?"killswitch-on":"killswitch-off",cancellationToken:lifeCts.Token);
      locationMon.LastUnlockFailed=res.Code!=0;
      if(!IsDisposed&&res.Code==0){locationMon.LockOwned=false;killSwitchActive=false;Log(L.En?"Claude guard: connection verified — Claude's firewall lock removed.":"Защита Claude: соединение проверено — блок брандмауэра для Claude снят.");RefreshExitLagHome();}
     }catch{locationMon.LastUnlockFailed=true;}
    }
    RefreshLocationRow();
   }catch(OperationCanceledException){}
   catch(Exception e){Log("Проверка местоположения не удалась: "+e.Message);}
  }
  // The firewall lock is what keeps Claude off the internet while this program is closed, so it is installed whenever
  // Claude is unsafe — not only when the user flips the toggle or a restore succeeds.
  bool locking;
  string guardPending;   // "add" / "remove" while a guard change (and its admin prompt) runs; "lock" comes from locking
  async Task LockClaudeFirewallAsync(bool forLocation){
   if(locking||busy||!known||exiting||IsDisposed||!settings.GuardClaude)return;
   if(!locationMon.LockDue(killSwitchActive))return;
   locking=true;locationMon.LastLockTryUtc=DateTime.UtcNow;RefreshExitLagHome();
   try{
    var res=await Program.LockClaudeAsync(lifeCts.Token);
    locationMon.LastLockFailed=res.Code!=0;
    if(!IsDisposed&&res.Code==0){
     killSwitchActive=true;locationMon.MarkLocked();
     if(forLocation&&isActive)locationMon.LockOwned=true;
     string why=ClaudeBlockReason();
     Log(L.En?"Claude guard: Claude's connections blocked in Windows Firewall ("+why+"). The app stays open.":"Защита Claude: соединения Claude заблокированы в брандмауэре ("+why+"). Приложение не закрывается.");RefreshExitLagHome();
     var now=DateTime.UtcNow;
     if(now-lastGuardNotifyUtc>TimeSpan.FromSeconds(10)){lastGuardNotifyUtc=now;Notify((L.En?"Claude's connection blocked — ":"Соединение Claude заблокировано — ")+why);}
    }else if(!IsDisposed)Log(L.En?"Claude guard: firewall lock not installed (code "+res.Code+"). Claude is NOT protected — approve the admin prompt, or turn on \"Start with admin rights\" so locking needs no prompt.":"Защита Claude: блок брандмауэра не установлен (код "+res.Code+"). Claude НЕ защищён — подтвердите запрос администратора или включите «Запуск с правами администратора», чтобы блок ставился без запроса.");
   }catch{locationMon.LastLockFailed=true;}
   finally{locking=false;if(!IsDisposed)RefreshExitLagHome();}
  }
  // Claude is never closed: while it is unsafe its connections are blocked in Windows Firewall (open ones are reset by the engine).
  internal void EnforceClaudeGuard(bool forceClose=false){
   if(!windowSession.Interactive||!settings.GuardClaude||exiting||IsDisposed)return;
   if(IsBridgeSafeForClaude)return;
   _=LockClaudeFirewallAsync(forLocation:isActive);
  }
 }
}
