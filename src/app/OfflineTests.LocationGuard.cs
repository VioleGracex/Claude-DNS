#if TESTS
using System;
using System.Linq;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  static void RunLocationGuardTests() {
   var blocked=ClaudeLocationGuard.NormalizeCountries(ClaudeLocationGuard.DefaultBlockedCountries);
   var t0=DateTime.UtcNow;
   TraceResult T(string ip,string loc)=>new TraceResult{Ok=true,Ip=ip,Country=loc};
   TraceResult Fail()=>new TraceResult{Ok=false,Error="x: timeout"};
   var direct=T("95.24.1.1","RU");
   LocationVerdict E(params TraceResult[] a)=>ClaudeLocationGuard.Evaluate(a,direct,false,"",blocked,t0);
   Check(E(T("45.1.1.1","DE"),Fail()).Safe,"location: allowed country through bridge is safe");
   Check(E(Fail(),Fail()).Safe&&E(Fail(),Fail()).Code=="LOCATION_UNCONFIRMED","location: no Anthropic answer does not block");
   Check(ClaudeLocationGuard.Evaluate(new[]{Fail()},direct,false,"",blocked,t0,403).Code=="LOCATION_REJECTED_BY_ANTHROPIC","location: API 403 blocks even when traces fail");
   Check(E(T("95.24.1.1","RU")).Code=="LOCATION_BLOCKED_COUNTRY","location: blocked country is blocked");
   Check(E(T("10.0.0.5","DE")).Code=="LOCATION_LOCAL_IP","location: private address is blocked");
   Check(E(T("100.64.1.1","DE")).Code=="LOCATION_LOCAL_IP","location: CGNAT address is blocked");
   Check(E(T("1.2.3.4","T1")).Code=="LOCATION_TOR","location: Tor exit is blocked");
   Check(E(T("1.2.3.4","XX")).Safe,"location: unknown country does not block");
   Check(E(T("45.1.1.1","DE"),T("46.1.1.1","NL")).Code=="LOCATION_MISMATCH","location: split path between Anthropic hosts is blocked");
   Check(ClaudeLocationGuard.Evaluate(new[]{T("45.1.1.1","DE")},direct,false,"",blocked,t0,403).Code=="LOCATION_REJECTED_BY_ANTHROPIC","location: API 403 from Anthropic is blocked");
   Check(ClaudeLocationGuard.Evaluate(new[]{T("45.1.1.1","DE")},direct,false,"",blocked,t0,401).Safe,"location: API 401 (no key) is the normal answer");
   var unknownDirect=new TraceResult{Ok=true,Ip="45.1.1.1",Country="XX"};
   Check(ClaudeLocationGuard.Evaluate(new[]{T("45.1.1.1","DE")},unknownDirect,false,"",blocked,t0).Code=="LOCATION_REAL_IP_EXPOSED","location: real IP reaching Anthropic is blocked");
   Check(ClaudeLocationGuard.NormalizeCountries(new[]{"ru, by;cn\nxx1 ,  de"}).SetEquals(new[]{"RU","BY","CN","DE"}),"location: country list parsing");
   var mon=new ClaudeLocationMonitor();
   Check(mon.Safe(true)&&mon.Safe(false),"location monitor: not checked yet never blocks");
   Check(mon.Reason(false,false,true,true).Contains("bridge"),"location monitor: bridge down reason first");
   mon.Dispose();
   // Background guard (AI DNS closed): decision from facts, status parsing.
   var bad=ClaudeLocationGuard.Evaluate(new[]{T("95.24.1.1","RU")},direct,false,"",blocked,t0);
   Check(GuardCheck.Decide(false,false,bad)==null,"guard-check: guard off changes nothing");
   Check(GuardCheck.Decide(true,false,null)!=null,"guard-check: bridge down and unverified locks");
   var good=E(T("45.1.1.1","DE"));
   Check(good.Code=="LOCATION_OK"&&GuardCheck.Decide(true,false,good)==null,"guard-check: bridge down but verified good connection is not blocked");
   Check(GuardCheck.Decide(true,false,E(Fail(),Fail()))!=null,"guard-check: bridge down and unconfirmed locks");
   Check(GuardCheck.Decide(true,false,bad)!=null,"guard-check: bridge down and bad location locks");
   var mon2=new ClaudeLocationMonitor();
   Check(!mon2.SafeFor(false,false,true)&&mon2.SafeFor(true,false,true)&&!mon2.SafeFor(false,false,false),"location monitor: without bridge only a verified connection is safe");
   Check(!mon2.LockDue(false),"location monitor: no lock before the first check decides");
   Check(!mon2.Stable&&!mon2.UnlockDue()&&mon2.RecentIncident==null,"location monitor: no unlock before a stable good path");
   mon2.Dispose();
   Check(GuardCheck.Decide(true,true,null)==null,"guard-check: no verdict is not evidence");
   Check(GuardCheck.Decide(true,true,bad)!=null,"guard-check: bad location locks");
   Check(GuardCheck.Decide(true,true,E(T("45.1.1.1","DE")))==null,"guard-check: good location stays open");
   var ps=GuardCheck.ParseStatus("{\"State\":\"DNS active\",\"KillSwitchActive\":true}");
   Check(ps!=null&&ps.Value.Active&&ps.Value.Locked,"guard-check: status parse active+locked");
   Check(GuardCheck.ParseStatus("{\"State\":\"Not configured\"}")?.Active==false,"guard-check: status parse inactive");
   Check(GuardCheck.ParseStatus("not json")==null,"guard-check: unreadable status is unknown");
   // Guard task text: the protected copy runs --guard-check elevated at logon and every 5 minutes.
   string sidT=System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
   string gx=ElevatedStartup.BuildGuardTaskXml(sidT,@"C:\Program Files\AI DNS\AiDns.exe",new DateTime(2026,1,1,12,0,0));
   Check(gx.Contains("<Arguments>--guard-check</Arguments>")&&gx.Contains("<Interval>PT5M</Interval>")&&gx.Contains("<RunLevel>HighestAvailable</RunLevel>")&&gx.Contains("2026-01-01T12:00:00"),"guard task: runs --guard-check elevated every 5 minutes");
   Check(ElevatedStartup.ParseTaskXml(gx)==null,"guard task: never mistaken for the logon task");
   // Telegram proxy secret: DPAPI at rest, plain legacy files migrate.
   string sec="0123456789abcdef0123456789abcdef";
   var st0=new AppSettings{TgProxySecret=sec};
   string js=System.Text.Json.JsonSerializer.Serialize(st0,Program.JsonOptions);
   Check(!js.Contains(sec)&&js.Contains("dpapi:"),"secret: not stored in plain text");
   Check(SettingsRecovery.Parse(js).Settings?.TgProxySecret==sec,"secret: round-trips for this user");
   Check(SettingsRecovery.Parse("{\"TgProxySecret\":\""+sec+"\"}").Settings?.TgProxySecret==sec,"secret: legacy plain value migrates");
   Check(SecretBox.Unprotect("dpapi:AAAA")==""&&SecretBox.Unprotect("")=="","secret: undecryptable value reads empty");
  }
 }
}
#endif
