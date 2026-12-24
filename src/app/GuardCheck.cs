using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 // Background Claude guard while AI DNS is closed: run every 5 minutes by the "AI DNS Claude Guard" task that
 // "Start with admin rights" creates (it runs the protected copy elevated, so no UAC prompt). It never opens a
 // window, never closes a program and never prompts. When the window is open it does nothing: the window guards.
 internal static class GuardCheck {
  internal const string UiMutex=@"Local\ClaudeDnsBridgeUI-shared";
  // Written when this check blocked Claude for a location reason while the bridge was up, so the window can
  // remove that lock once the location is good again (the window only removes locks it owns).
  static string MarkerPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),AppIdentity.StorageName,"guard-location-lock.flag");
  internal static bool TakeLocationLockMarker(){try{if(!File.Exists(MarkerPath))return false;File.Delete(MarkerPath);return true;}catch{return false;}}
  static bool UiRunning(){try{if(Mutex.TryOpenExisting(UiMutex,out var m)){m.Dispose();return true;}}catch(UnauthorizedAccessException){return true;}catch{}return false;}

  internal static (bool Active,bool Locked)? ParseStatus(string json){
   try{
    using var doc=JsonDocument.Parse(json);var r=doc.RootElement;
    bool locked=r.TryGetProperty("KillSwitchActive",out var k)&&k.ValueKind==JsonValueKind.True;
    bool active=r.TryGetProperty("Active",out var a)&&a.ValueKind==JsonValueKind.True;
    if(!active&&r.TryGetProperty("State",out var s)&&s.ValueKind==JsonValueKind.String){string st=s.GetString()??"";active=st=="DNS active"||st=="Partial active";}
    return(active,locked);
   }catch{return null;}
  }
  // What to do, from facts only. Returns null when Claude is safe.
  // Same rule as the window: evidence of a bad location blocks; without the bridge only a positive check allows Claude.
  internal static string Decide(bool guardOn,bool bridgeActive,LocationVerdict verdict){
   if(!guardOn)return null;
   if(verdict!=null&&!verdict.Safe)return verdict.Reason;
   if(bridgeActive)return null;
   if(verdict!=null&&verdict.Code=="LOCATION_OK")return null;
   return "bridge not active and the connection is not verified";
  }

  // The same tested decision as the window.
  internal static GuardStep Plan(bool bridgeActive,LocationVerdict v,System.Collections.Generic.ISet<string> blocked,bool locked,ShieldMode? shield){
   var want=GuardPlan.Want(v?.Route,blocked);
   return GuardPlan.Next(new GuardFacts(true,bridgeActive,Decide(true,bridgeActive,v)==null,v?.Safe==false,locked,shield??(bridgeActive?ShieldMode.Full:want??ShieldMode.Off),want,v?.Exposed==true));
  }

  public static int Run(){
   if(!Program.IsAdmin()){Console.WriteLine("GUARD_NEEDS_ELEVATED_TASK");return 2;}
   FileLog.Enabled=true;   // what the closed-app guard did belongs in the same log
   {string z=Zapret.RefreshClaudeExclusions();if(z.Length>0)Console.WriteLine("GUARD_ZAPRET "+z);}
   if(UiRunning()){Console.WriteLine("GUARD_SKIPPED_WINDOW_OPEN");return 0;}
   var settings=AppSettings.Load();
   if(!settings.GuardClaude){Console.WriteLine("GUARD_OFF");return 0;}
   using var cts=new CancellationTokenSource(TimeSpan.FromMinutes(3));
   var status=Program.Engine("status",cancellationToken:cts.Token).GetAwaiter().GetResult();
   var st=ParseStatus(status.Output);
   if(st==null){FileLog.Write("GUARD","WARN","Background guard: status unreadable; nothing changed");Console.WriteLine("GUARD_STATUS_UNKNOWN");return 1;}
   LocationVerdict Look(){
    if(!settings.GuardLocation)return null;
    try{var env=EnvironmentInspector.Inspect(true,false,null);return ClaudeLocationGuard.CheckAsync(settings.BlockedCountries,env.VpnOrProxyActive,env.VpnSource,cts.Token).GetAwaiter().GetResult();}
    catch{return null;}   // a check that cannot run is not evidence (same rule as the window)
   }
   (int Code,string Output) Do(string a)=>Program.RunAdmittedAdminMutationAsync(a,false,false,null,null,null,cts.Token).GetAwaiter().GetResult();
   LocationVerdict verdict=Look();var blocked=ClaudeLocationGuard.EffectiveBlocked(settings.BlockedCountries);
   bool active=st.Value.Active,locked=ClaudeFirewall.Read()?.Lock>0||st.Value.Locked;
   string reason=Decide(true,active,verdict);var step=Plan(active,verdict,blocked,locked,ClaudeFirewall.Read()?.Mode);
   // First how open the direct road may be, then look again (a rule that was too strict also stopped the check), then the lock.
   if(step is GuardStep.ShieldFull or GuardStep.ShieldVpn or GuardStep.ShieldOff){
    var sh=Do(GuardPlan.Action(step));if(sh.Code!=0)FileLog.Write("GUARD","ERROR",GuardPlan.Action(step)+" failed (exit "+sh.Code+"): "+sh.Output);
    verdict=Look();reason=Decide(true,active,verdict);var fw=ClaudeFirewall.Read();step=Plan(active,verdict,blocked,locked,fw?.Mode);
    if(step is GuardStep.ShieldFull or GuardStep.ShieldVpn or GuardStep.ShieldOff){reason??="the rule for direct traffic could not be set";if(!locked)step=GuardStep.Lock;}
   }
   if(step==GuardStep.Lock)reason??="a Claude address points straight at Anthropic";
   if(reason==null){
    if(step==GuardStep.Unlock&&Do("killswitch-unlock").Code==0){try{File.Delete(MarkerPath);}catch{}FileLog.Write("GUARD","OK","Background guard: connection verified, Claude's firewall lock removed");}
    Console.WriteLine("GUARD_SAFE");return 0;
   }
   // Already locked: only cover Claude executables installed since (new claude-code version), no other change.
   string action=locked?"killswitch-refresh":"killswitch-lock";
   var res=Do(action);
   if(action=="killswitch-lock"&&(res.Code!=0||!(ClaudeFirewall.Read()?.Lock>0))&&ClaudeFirewall.EmergencyLock()){FileLog.Write("GUARD","WARN","killswitch-lock failed (exit "+res.Code+"), blocked with plain firewall commands instead: "+res.Output);res=(0,"");}
   if(res.Code==0&&action=="killswitch-lock"){
    if(active){try{File.WriteAllText(MarkerPath,DateTime.UtcNow.ToString("o"));}catch{}}
    FileLog.Write("GUARD","OK","Background guard (AI DNS closed): Claude's connections blocked in Windows Firewall ("+reason+")");
   }else if(res.Code!=0)FileLog.Write("GUARD","ERROR",action+" failed (exit "+res.Code+"): "+res.Output);
   Console.WriteLine(res.Code==0?"GUARD_LOCKED":"GUARD_LOCK_FAILED");
   return res.Code==0?0:1;
  }
 }
}
