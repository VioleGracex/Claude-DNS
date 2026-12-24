#if TESTS
using System;
using System.Linq;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  static void RunLocationGuardTests() {
   var blocked=ClaudeLocationGuard.EffectiveBlocked(ClaudeLocationGuard.DefaultBlockedCountries);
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
   {var sp=E(T("45.1.1.1","US"),T("46.1.1.1","NL"));Check(sp.Safe&&sp.Code=="LOCATION_OK"&&sp.Reason.Contains("different allowed countries"),"location: hosts in two ALLOWED countries (US/NL) are not blocked, only noted");}
   Check(!E(T("45.1.1.1","NL"),T("46.1.1.1","RU")).Safe,"location: a host seen in an unsupported country still blocks");
   {var eb=ClaudeLocationGuard.EffectiveBlocked(new[]{"kz"});Check(eb.Contains("KZ")&&eb.Contains("RU")&&eb.Contains("CN")&&!eb.Contains("NI")&&!eb.Contains("SO")&&!eb.Contains("US")&&ClaudeLocationGuard.AnthropicUnsupported.Length==15,"location: Anthropic's unsupported list is always blocked, user extras added, supported NI/SO allowed");}
   {string zd=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"agdns-zx-"+Guid.NewGuid().ToString("N"));System.IO.Directory.CreateDirectory(System.IO.Path.Combine(zd,"lists"));
    string lf=System.IO.Path.Combine(zd,"lists","list-exclude-user.txt");System.IO.File.WriteAllText(lf,"mine.example\r\n");System.IO.File.WriteAllText(System.IO.Path.Combine(zd,"lists","ipset-exclude-user.txt"),"203.0.113.113/32\r\n");
    Zapret.EnsureClaudeExclusions(zd,false);string t1=System.IO.File.ReadAllText(lf);
    bool again=Zapret.EnsureClaudeExclusions(zd,false);
    Zapret.EnsureClaudeExclusions(zd,true);string t2=System.IO.File.ReadAllText(lf);
    Check(t1.Contains("claude.ai")&&t1.Contains("anthropic.com")&&t1.Contains("mine.example")&&!again&&!t2.Contains("claude.ai")&&t2.Contains("mine.example")&&System.IO.File.ReadAllText(System.IO.Path.Combine(zd,"lists","ipset-exclude-user.txt")).Contains("203.0.113.113"),"zapret: Claude block added (user lines kept, idempotent) and removed when zapret is allowed for Claude");
    {string bf=System.IO.Path.Combine(zd,"lists",Zapret.BypassFile);
     bool b1=Zapret.WriteBypass(zd,false,new[]{"2.26.229.27"}),b2=Zapret.WriteBypass(zd,false,new[]{"2.26.229.27"}),b3=Zapret.WriteBypass(zd,false,Array.Empty<string>()),b4=Zapret.WriteBypass(zd,false,new[]{"31.31.207.68"});
     string bt=System.IO.File.ReadAllText(bf);bool b5=Zapret.WriteBypass(zd,true,Array.Empty<string>());
     Check(b1&&!b2&&!b3&&b4&&bt.Contains("ip.DstAddr != 2.26.229.27")&&bt.Contains("ip.SrcAddr != 31.31.207.68")&&b5&&System.IO.File.ReadAllText(bf)=="true","zapret bypass: Claude's current address leaves the capture filter, old ones stay, fallback mode turns it off");
     Check(Zapret.StrategyNames().All(n=>Zapret.BuildArgs(n,"ws-fake","all",@"C:\z",1).Contains("--wf-raw-filter=@\"C:\\z\\lists\\"+Zapret.BypassFile+"\"")),"zapret bypass: every strategy is started with the Claude capture filter");}
    var zs=Zapret.ParseSites("https://www.Facebook.com/me, x.com; claude.ai\nbad_host, api.anthropic.com, x.com, 1.2.3.4");
    Check(zs.SequenceEqual(new[]{"facebook.com","x.com"})&&Zapret.ParseSites(string.Join(", ",Zapret.DefaultSites)).SequenceEqual(Zapret.DefaultSites)&&Zapret.ParseSites("@popular,mine3.example,itch.io").SequenceEqual(Zapret.DefaultSites.Append("mine3.example"))&&new AppSettings().ZapretPopularSites&&Zapret.CheckableSites(Zapret.DefaultSites).Contains("itch.io")&&!Zapret.CheckableSites(Zapret.DefaultSites).Contains("fbcdn.net"),"zapret sites: URLs cleaned, duplicates/invalid/IPs/Claude dropped, defaults valid");
    string gf=System.IO.Path.Combine(zd,"lists","list-general-user.txt");System.IO.File.WriteAllText(gf,"# Never leave this file empty\r\nmine2.example\r\n");
    bool s1=Zapret.SetSites(zs,zd),s2=Zapret.SetSites(zs,zd);bool inst=Zapret.InstalledSites(zd).SequenceEqual(zs);Zapret.SetSites(Array.Empty<string>(),zd);
    Check(s1&&!s2&&inst&&Zapret.InstalledSites(zd).Length==0&&System.IO.File.ReadAllText(gf).Contains("mine2.example"),"zapret sites: block written once, read back, removed; user's own lines kept");
    try{System.IO.Directory.Delete(zd,true);}catch{}}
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
   {using var mi=new ClaudeLocationMonitor();
    LocationVerdict V(bool safe,string code)=>new LocationVerdict{Safe=safe,Code=code,Reason=code,Utc=DateTime.UtcNow};
    bool c1=mi.Apply(V(false,"LOCATION_BLOCKED_COUNTRY"),false);bool shown=mi.RecentIncident!=null;
    mi.Apply(V(true,"LOCATION_UNCONFIRMED"),false);bool kept=mi.RecentIncident!=null&&mi.TakeResolved()==null;
    bool c3=mi.Apply(V(true,"LOCATION_OK"),false);bool cleared=mi.RecentIncident==null;var was=mi.TakeResolved();
    bool c4=mi.Apply(V(true,"LOCATION_OK"),false);
    Check(c1&&shown&&kept&&c3&&cleared&&was!=null&&!was.Protected&&mi.TakeResolved()==null&&!c4,"location monitor: the alert stays through an unconfirmed check and clears once an allowed location is confirmed");
    mi.Apply(V(false,"LOCATION_BLOCKED_COUNTRY"),false);Check(mi.RecentIncident!=null,"location monitor: a new problem raises the alert again");}
   Check(ClaudeFirewall.Count(new[]{("CLAUDEDNS-KillSwitch-A","v2.33|Action=Block|Active=TRUE|Dir=Out|"),("CLAUDEDNS-KillSwitch-B","v2.33|Action=Block|Active=FALSE|Dir=Out|"),("CLAUDEDNS-LeakShield-C","v2.33|Action=Block|Active=TRUE|Dir=Out|")})==(1,1),"firewall state: only active rules count, lock and leak-shield apart");
   Check(AdminHandoff.Takes(ElevatedStartupState.On,"2.3.3","2.3.3")&&AdminHandoff.Takes(ElevatedStartupState.Stale,"2.4.0","2.3.3")&&!AdminHandoff.Takes(ElevatedStartupState.Stale,"2.3.2","2.3.3")&&!AdminHandoff.Takes(ElevatedStartupState.Off,"2.4.0","2.3.3")&&!AdminHandoff.Takes(ElevatedStartupState.Unknown,"2.4.0","2.3.3"),"admin handoff: only a set-up copy of the same or a newer version takes over");
   Check(Program.ElevationVerb==(Program.IsAdmin()?"":"runas"),"admin rights: a copy that has them never asks Windows again");
   Check(Program.Deadline("killswitch-lock")==TimeSpan.FromSeconds(60)&&Program.ElevationWait("killswitch-off")>Program.Deadline("killswitch-off"),"firewall lock: a slow PC gets a minute");
   var ruSet=ClaudeLocationGuard.EffectiveBlocked(null);LocationVerdict Dv(string dc,bool vpn,bool safe)=>new LocationVerdict{DirectCountry=dc,VpnOrProxy=vpn,Safe=safe};
   Check(ClaudeLocationGuard.ShieldWanted(Dv("RU",false,true),ruSet)==true&&ClaudeLocationGuard.ShieldWanted(Dv("RU",true,false),ruSet)==true&&ClaudeLocationGuard.ShieldWanted(Dv("US",true,true),ruSet)==false&&ClaudeLocationGuard.ShieldWanted(Dv("RU",true,true),ruSet)==null&&ClaudeLocationGuard.ShieldWanted(Dv("",false,true),ruSet)==null&&ClaudeLocationGuard.ShieldWanted(null,ruSet)==null,"leak-shield: always on while the own address is in a blocked country, off for an allowed VPN, unchanged when unknown");
   Check(ClaudeLocationGuard.UnlockAction(true,Dv("US",false,true),ruSet)=="killswitch-shield"&&ClaudeLocationGuard.UnlockAction(false,Dv("RU",false,true),ruSet)=="killswitch-shield"&&ClaudeLocationGuard.UnlockAction(false,Dv("US",true,true),ruSet)=="killswitch-off","unlock: the direct route opens only for an allowed address");
   string em=ClaudeFirewall.EmergencyScript(new[]{@"C:\Users\O'Neil\claude.exe"});
   Check(em.Contains("CLAUDEDNS-KillSwitch-")&&em.Contains("O''Neil")&&em.Contains("160.79.104.0/23")&&em.Contains("2607:6bc0::/48"),"second way to block: covers Claude's programs and Anthropic's addresses, quotes paths");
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
