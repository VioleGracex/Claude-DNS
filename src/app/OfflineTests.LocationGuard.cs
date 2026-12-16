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
  }
 }
}
#endif
