using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 // Location guard for Claude: before Claude may run, the program asks Anthropic's own edge which IP and country it would see,
 // through the same path Claude uses (Windows resolver + system proxy). Anything it cannot prove safe is blocked (fail-closed).
 internal sealed class TraceResult {
  public string Url="";public bool Ok;public string Ip="";public string Country="";public string Error="";public string Dns="";public int Ms;
  public bool Refused;   // nothing was sent: the way there would have shown a bad (or unknown) address
  // One log token: host -> the addresses Windows gave for it, what Anthropic answered, how long it took.
  public string Line=>new Uri(Url).Host+" -> "+(Dns==""?"DNS failed":Dns)+" = "+(Ok?Country+" "+Ip:"FAILED "+Error)+" ("+Ms+" ms)";
 }
 internal sealed class LocationVerdict {
  public bool Safe;
  public string Code="";      // LOCATION_OK, LOCATION_UNCONFIRMED (allowed), LOCATION_BLOCKED_COUNTRY, LOCATION_LOCAL_IP, LOCATION_TOR, LOCATION_REAL_IP_EXPOSED, LOCATION_ROUTE_UNKNOWN, LOCATION_REJECTED_BY_ANTHROPIC
  public string Reason="";
  public string AnthropicIp="",AnthropicCountry="";
  public string DirectIp="",DirectCountry="";
  public bool VpnOrProxy;public string VpnSource="";
  public DateTime Utc;
  public ExitRoute Route;   // how direct traffic to Anthropic would leave this PC; null = not known
  public bool Exposed;        // a Claude name points straight at Anthropic, and this PC may not be seen there
  public string Detail="";   // per-host evidence for the log
  public string Summary=>(Safe?(Code=="LOCATION_UNCONFIRMED"?"OK (unconfirmed)":"OK"):"BLOCKED")+" · Anthropic sees "+(string.IsNullOrEmpty(AnthropicCountry)?"?":AnthropicCountry)+(string.IsNullOrEmpty(AnthropicIp)?"":" ("+AnthropicIp+")")
   +(string.IsNullOrEmpty(DirectCountry)?"":" · local "+DirectCountry+(string.IsNullOrEmpty(DirectIp)?"":" ("+DirectIp+")"))
   +(VpnOrProxy?" · VPN/proxy: "+VpnSource:"");
 }

 internal static class ClaudeLocationGuard {
  // Anthropic's own list (https://www.anthropic.com/supported-countries, effective 2026-11-12): 185 supported countries,
  // and territories of a supported country count as supported. Every ISO 3166-1 code left over is unsupported — these are
  // always blocked. (Ukraine is supported except Crimea, Donetsk, Kherson, Luhansk, Zaporizhzhia: Cloudflare reports all of
  // it as UA, so those regions cannot be told apart here.)
  public const string SupportedListSource="anthropic.com/supported-countries · effective 2026-11-12";
  public static readonly string[] AnthropicUnsupported={"AF","AQ","BY","CN","CU","EH","HK","IR","KP","MM","MO","RU","SY","VE","YE"};
  // The user's own extra blocked countries (Settings). Empty by default: Anthropic's list already decides.
  public static readonly string[] DefaultBlockedCountries=Array.Empty<string>();
  // The list shipped before 2.2.6 (it wrongly blocked supported CF, ER, LY, NI, SO, SD, SS): a saved copy of it is cleared.
  internal static readonly string[] LegacyDefaultBlocked={"RU","BY","CN","HK","MO","IR","KP","SY","CU","VE","AF","MM","ER","LY","SO","SD","SS","YE","CF","NI"};
  public static HashSet<string> EffectiveBlocked(IEnumerable<string> userExtra){var s=NormalizeCountries(userExtra);s.UnionWith(AnthropicUnsupported);return s;}
  // Cloudflare /cdn-cgi/trace on Anthropic's own hosts: "loc" is exactly the country Anthropic's edge attributes the request to.
  internal static readonly string[] AnthropicTraceUrls={
   "https://claude.ai/cdn-cgi/trace",
   "https://api.anthropic.com/cdn-cgi/trace",
   "https://console.anthropic.com/cdn-cgi/trace"
  };
  // Direct (no proxy) egress: what the internet sees from this PC without the bridge.
  internal static readonly string[] DirectTraceUrls={"https://1.1.1.1/cdn-cgi/trace","https://1.0.0.1/cdn-cgi/trace","https://www.cloudflare.com/cdn-cgi/trace"};

  public static HashSet<string> NormalizeCountries(IEnumerable<string> list){
   var set=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   foreach(var raw in list??Array.Empty<string>()){
    foreach(var part in (raw??"").Split(new[]{',',';',' ','\n','\r','\t'},StringSplitOptions.RemoveEmptyEntries)){
     string c=part.Trim().ToUpperInvariant();
     if(c.Length==2&&c.All(ch=>ch>='A'&&ch<='Z'))set.Add(c);
    }
   }
   return set;
  }

  internal static Dictionary<string,string> ParseTrace(string body){
   var d=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
   foreach(var line in (body??"").Split('\n')){
    int i=line.IndexOf('=');
    if(i>0)d[line.Substring(0,i).Trim()]=line.Substring(i+1).Trim();
   }
   return d;
  }

  // Private, loopback, link-local, CGNAT, ULA: an address Anthropic could never legitimately see means the path is broken or spoofed.
  internal static bool IsLocalAddress(string ip){
   if(!IPAddress.TryParse(ip??"",out var a))return false;
   if(IPAddress.IsLoopback(a))return true;
   if(a.IsIPv4MappedToIPv6)a=a.MapToIPv4();
   if(a.AddressFamily==AddressFamily.InterNetwork){
    var b=a.GetAddressBytes();
    return b[0]==10||b[0]==127||b[0]==0||(b[0]==172&&b[1]>=16&&b[1]<=31)||(b[0]==192&&b[1]==168)||(b[0]==169&&b[1]==254)||(b[0]==100&&b[1]>=64&&b[1]<=127);
   }
   if(a.AddressFamily==AddressFamily.InterNetworkV6){
    var b=a.GetAddressBytes();
    return a.IsIPv6LinkLocal||a.IsIPv6SiteLocal||(b[0]&0xFE)==0xFC||a.Equals(IPAddress.IPv6None)||a.Equals(IPAddress.IPv6Any);
   }
   return false;
  }

  // Pure decision. Only positive evidence of a bad path blocks; a check that could not run (timeout, edge without a trace,
  // unknown country) is reported as unconfirmed and does not block — the bridge's own verification already covers routing.
  internal static LocationVerdict Evaluate(IReadOnlyList<TraceResult> anthropic,TraceResult direct,bool vpnOrProxy,string vpnSource,ISet<string> blocked,DateTime utc,int apiGateStatus=0){
   var v=new LocationVerdict{Utc=utc,VpnOrProxy=vpnOrProxy,VpnSource=vpnSource??"",DirectIp=direct?.Ip??"",DirectCountry=direct?.Country??""};
   var ok=(anthropic??Array.Empty<TraceResult>()).Where(r=>r!=null&&r.Ok).ToList();
   LocationVerdict Block(string code,string reason){v.Safe=false;v.Code=code;v.Reason=reason;return v;}
   LocationVerdict Unconfirmed(string reason){v.Safe=true;v.Code="LOCATION_UNCONFIRMED";v.Reason=reason;return v;}
   var refused=(anthropic??Array.Empty<TraceResult>()).Where(r=>r!=null&&r.Refused).ToList();
   v.Exposed=refused.Count>0;
   if(ok.Count==0&&refused.Count>0){
    var known=refused.FirstOrDefault(r=>AnthropicRoute.Known(r.Country)||r.Country=="T1");
    return known!=null?Block("LOCATION_REAL_IP_EXPOSED","Claude would reach Anthropic from "+known.Country+(known.Ip==""?"":" ("+known.Ip+")")+" — nothing was sent.")
     :Block("LOCATION_ROUTE_UNKNOWN","Claude would reach Anthropic directly, and this PC's own country could not be checked — nothing was sent.");
   }
   if(ok.Count==0){
    if(apiGateStatus==403)return Block("LOCATION_REJECTED_BY_ANTHROPIC","Anthropic's API rejects this connection (HTTP 403: unsupported region or flagged VPN/proxy/hosting IP).");
    return Unconfirmed("Could not ask Anthropic's edge which location it sees ("+string.Join("; ",(anthropic??Array.Empty<TraceResult>()).Select(r=>r?.Error).Where(e=>!string.IsNullOrEmpty(e)).Take(2))+"); not blocking.");
   }
   v.AnthropicIp=ok[0].Ip;v.AnthropicCountry=ok[0].Country;
   foreach(var r in ok){
    string c=(r.Country??"").ToUpperInvariant();
    if(IsLocalAddress(r.Ip))return Block("LOCATION_LOCAL_IP","Anthropic edge reports a local/private address ("+r.Ip+") — the path is broken or spoofed.");
    if(c.Length!=2||c=="XX")continue;   // unknown country: no evidence either way
    if(c=="T1")return Block("LOCATION_TOR","Anthropic edge sees a Tor exit ("+r.Ip+").");
    if(blocked.Contains(c))return Block("LOCATION_BLOCKED_COUNTRY","Anthropic sees "+c+" ("+r.Ip+"), which is on the blocked list.");
   }
   // Hosts that see different countries are only reported when all of them are allowed (your rules decide, not the split):
   // a blocked country on any host was already caught above, and the real-IP check below still catches a leaking host.
   var countries=ok.Select(r=>(r.Country??"").ToUpperInvariant()).Where(c=>c.Length==2&&c!="XX").Distinct().ToList();
   string split=countries.Count>1?" Note: Anthropic hosts see different allowed countries ("+string.Join(", ",countries)+").":"";
   if(direct!=null&&direct.Ok){
    string dc=(direct.Country??"").ToUpperInvariant();
    bool directBad=dc.Length!=2||dc=="XX"||blocked.Contains(dc);
    if(directBad&&ok.Any(r=>string.Equals(r.Ip,direct.Ip,StringComparison.OrdinalIgnoreCase)))
     return Block("LOCATION_REAL_IP_EXPOSED","Anthropic sees your real IP "+direct.Ip+" ("+dc+") — the bridge/VPN is not carrying Claude traffic.");
   }
   // Anthropic's own gate: without a key the API answers 401; a 403 means the edge rejects this IP
   // ("unsupported region, or a VPN, proxy or hosting network") — exactly what a session would hit.
   if(apiGateStatus==403)return Block("LOCATION_REJECTED_BY_ANTHROPIC","Anthropic's API rejects this connection (HTTP 403: unsupported region or flagged VPN/proxy/hosting IP).");
   if(countries.Count==0)return Unconfirmed("Anthropic's edge answered but could not attribute a country; not blocking.");
   v.Safe=true;v.Code="LOCATION_OK";v.Reason="Anthropic sees "+v.AnthropicCountry+" ("+v.AnthropicIp+")."+split;
   return v;
  }

  // This PC's own address, asked without a proxy and never at Anthropic.
  internal static Task<TraceResult> OwnAddressAsync(string url,CancellationToken ct)=>TraceAsync(url,null,ct);

  // proxy null: straight from this PC. Every connection passes AnthropicRoute, so a real Anthropic address is reached only from an allowed country.
  static async Task<TraceResult> TraceAsync(string url,IWebProxy proxy,CancellationToken ct){
   var r=new TraceResult{Url=url};var clock=System.Diagnostics.Stopwatch.StartNew();
   try{
    using var handler=new SocketsHttpHandler{UseProxy=proxy!=null,Proxy=proxy,UseCookies=false,AllowAutoRedirect=false,AutomaticDecompression=DecompressionMethods.All,
     ConnectCallback=AnthropicRoute.Connect(all=>r.Dns=string.Join("+",all.Select(a=>a.ToString()).Take(4)))};
    using var http=new HttpClient(handler){Timeout=TimeSpan.FromSeconds(7)};
    http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0");
    using var resp=await http.GetAsync(url,ct).ConfigureAwait(false);
    if((int)resp.StatusCode!=200){r.Error=new Uri(url).Host+": HTTP "+(int)resp.StatusCode;return r;}
    var d=ParseTrace(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
    if(!d.TryGetValue("ip",out var ip)||!d.TryGetValue("loc",out var loc)){r.Error=new Uri(url).Host+": no trace";return r;}
    r.Ip=ip;r.Country=(loc??"").ToUpperInvariant();r.Ok=true;
   }catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
   catch(Exception e){
    for(var x=e;x!=null;x=x.InnerException)if(x is DirectRouteRefusedException)r.Refused=true;
    r.Error=new Uri(url).Host+": "+(e.InnerException?.Message??e.Message);
   }
   finally{r.Ms=(int)clock.ElapsedMilliseconds;}
   return r;
  }

  // Unauthenticated request: carries no account, cookie or key. Returns the HTTP status, or 0 when unreachable.
  static async Task<int> ApiGateAsync(IWebProxy proxy,CancellationToken ct){
   try{
    using var handler=new SocketsHttpHandler{UseProxy=proxy!=null,Proxy=proxy,UseCookies=false,AllowAutoRedirect=false,ConnectCallback=AnthropicRoute.Connect()};
    using var http=new HttpClient(handler){Timeout=TimeSpan.FromSeconds(7)};
    using var req=new HttpRequestMessage(HttpMethod.Get,"https://api.anthropic.com/v1/models");
    req.Headers.TryAddWithoutValidation("anthropic-version","2023-06-01");
    using var resp=await http.SendAsync(req,ct).ConfigureAwait(false);
    return (int)resp.StatusCode;
   }catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
   catch{return 0;}
  }
  // Order matters: first where this PC (and the system proxy) really is, asked at Cloudflare. Anthropic is asked only over a way
  // that is not known to be bad; otherwise nothing is sent and the answer is "blocked".
  public static async Task<LocationVerdict> CheckAsync(IEnumerable<string> blockedList,bool vpnOrProxy,string vpnSource,CancellationToken ct){
   AnthropicRoute.ExtraBlocked=blockedList??Array.Empty<string>();
   var blocked=EffectiveBlocked(blockedList);   // Anthropic-unsupported locations + the user's extras
   var proxy=HttpClient.DefaultProxy;
   if(!AnthropicTraceUrls.Any(u=>AnthropicRoute.Proxied(new Uri(u),proxy)))proxy=null;
   return await CheckCore(blocked,vpnOrProxy,vpnSource,()=>AnthropicRoute.LookAsync(ct,true),proxy==null?null:()=>TraceAsync(AnthropicRoute.ProxyTraceUrl,proxy,ct),u=>TraceAsync(u,proxy,ct),()=>ApiGateAsync(proxy,ct)).ConfigureAwait(false);
  }
  // The order of questions, with the network handed in, so every case can be tested without any.
  internal static async Task<LocationVerdict> CheckCore(ISet<string> blocked,bool vpnOrProxy,string vpnSource,Func<Task<ExitRoute>> look,Func<Task<TraceResult>> askProxy,Func<string,Task<TraceResult>> ask,Func<Task<int>> askGate){
   var route=await look().ConfigureAwait(false);
   var direct=new TraceResult{Url=DirectTraceUrls[0],Ok=route.Country!="",Country=route.Country,Ip=route.Ip};
   var viaProxy=askProxy==null?null:await askProxy().ConfigureAwait(false);
   // One question first: when it already shows a bad place, the other hosts and the API are not asked at all.
   var results=new List<TraceResult>();int gate=0;
   if(ProxyMayAsk(viaProxy,blocked)){
    results.Add(await ask(AnthropicTraceUrls[0]).ConfigureAwait(false));
    if(!Bad(results[0],blocked)){
     var rest=AnthropicTraceUrls.Skip(1).Select(ask).ToArray();
     var gateTask=askGate();
     results.AddRange(await Task.WhenAll(rest).ConfigureAwait(false));gate=await gateTask.ConfigureAwait(false);
    }
   }else results.Add(new TraceResult{Url=AnthropicTraceUrls[0],Refused=viaProxy.Ok,Country=viaProxy.Country,Ip=viaProxy.Ip,Error="not sent: the system proxy "+(viaProxy.Ok?"leaves from "+viaProxy.Country:"could not be checked")});
   foreach(var r in results.Where(r=>r.Refused&&r.Country==""))
    {r.Country=route.Split?"":route.Country;r.Ip=route.Split?"":route.Ip;}
   var v=Evaluate(results,direct,vpnOrProxy,vpnSource,blocked,DateTime.UtcNow,gate);
   v.Route=route;
   v.Detail=string.Join(" | ",results.Select(r=>r.Line))+" | API gate HTTP "+gate+" | direct "+(direct.Ok?direct.Country+" "+direct.Ip:"unknown")+(route.Tunnel?" tunnel":"")+(route.Split?" split":"")+(viaProxy==null?"":" | proxy "+(viaProxy.Ok?viaProxy.Country+" "+viaProxy.Ip:"unknown"));
   return v;
  }
  // No proxy in the way, or one whose exit is known and allowed.
  internal static bool ProxyMayAsk(TraceResult viaProxy,ISet<string> blocked)=>viaProxy==null||(viaProxy.Ok&&AnthropicRoute.Known(viaProxy.Country)&&!blocked.Contains(viaProxy.Country));
  internal static async Task<bool> ProxyAllowedAsync(IWebProxy proxy,CancellationToken ct)=>ProxyMayAsk(await TraceAsync(AnthropicRoute.ProxyTraceUrl,proxy,ct).ConfigureAwait(false),AnthropicRoute.Blocked);
  static bool Bad(TraceResult r,ISet<string> blocked)=>r.Ok&&(r.Country=="T1"||blocked.Contains(r.Country)||IsLocalAddress(r.Ip));
 }
 // Shared state machine for both UIs: when to probe, how long a verdict is trusted, and whether our firewall lock is in place.
 // A moment Claude's path was unsafe. Protected becomes true once the firewall lock is in place. The UI shows it until a check
 // confirms an allowed location again; an unconfirmed check does not clear it. What happened stays in the log.
 internal sealed class GuardIncident { public DateTime Local; public string Reason=""; public bool Protected; }
 internal sealed class ClaudeLocationMonitor:IDisposable {
  public LocationVerdict Verdict{get;private set;}
  public bool LockOwned;   // true only when WE locked Claude for a location reason while the bridge was up
  public DateTime LastLockTryUtc=DateTime.MinValue;
  public bool LastLockFailed;
  public DateTime LastUnlockTryUtc=DateTime.MinValue;
  public bool LastUnlockFailed;
  readonly DateTime createdUtc=DateTime.UtcNow;
  // Firewall rules name exact executables. A Claude binary installed after the lock (new claude-code version, Desktop update)
  // is not covered, so the set that was locked is remembered and compared with what is installed now.
  HashSet<string> lockedPaths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  DateTime lastCoverageUtc=DateTime.MinValue;bool lastUncovered;
  public GuardIncident Incident{get;private set;}
  GuardIncident resolved;
  // The incident the last good check ended, handed out once (for the log).
  public GuardIncident TakeResolved(){var i=resolved;resolved=null;return i;}
  public GuardIncident RecentIncident{get{var i=Incident;return i!=null&&DateTime.Now-i.Local<TimeSpan.FromHours(2)?i:null;}}
  DateTime lastUnsafeUtc=DateTime.MinValue;int okStreak;
  // With admin rights nothing prompts, so retries and unlocking need no long pauses.
  public bool NoPrompts;
  // Unlocking waits for a stable path: two good checks in a row and five minutes (one with admin rights) since the last bad one. Routing that flips
  // between countries every few minutes stays locked instead of prompting lock/unlock again and again.
  public bool Stable=>okStreak>=2&&DateTime.UtcNow-lastUnsafeUtc>=TimeSpan.FromMinutes(NoPrompts?1:5);
  public void MarkLocked(){if(Incident!=null)Incident.Protected=true;try{lockedPaths=new HashSet<string>(ClaudeGuard.DiscoverClaudeExecutables(),StringComparer.OrdinalIgnoreCase);}catch{}lastCoverageUtc=DateTime.UtcNow;lastUncovered=false;}
  public bool HasUncoveredClaude(){
   if(DateTime.UtcNow-lastCoverageUtc<TimeSpan.FromMinutes(2))return lastUncovered;
   lastCoverageUtc=DateTime.UtcNow;
   try{lastUncovered=ClaudeGuard.DiscoverClaudeExecutables().Any(p=>!lockedPaths.Contains(p));}catch{lastUncovered=false;}
   return lastUncovered;
  }
  // One UAC prompt per episode; a declined/failed prompt backs off longer so the user is not nagged.
  public bool LockDue(bool firewallLocked){
   if(firewallLocked&&!HasUncoveredClaude())return false;
   // A check in flight (or the first one right after start) decides: do not lock first and unlock a second later.
   if(checking||(Verdict==null&&DateTime.UtcNow-createdUtc<TimeSpan.FromSeconds(20)))return false;
   return DateTime.UtcNow-LastLockTryUtc>=(NoPrompts?TimeSpan.FromSeconds(30):LastLockFailed?TimeSpan.FromMinutes(15):TimeSpan.FromMinutes(3));
  }
  // Removing the lock needs the same admin step: same backoff, so a flapping network does not nag.
  public bool UnlockDue()=>!checking&&Stable&&DateTime.UtcNow-LastUnlockTryUtc>=(LastUnlockFailed&&!NoPrompts?TimeSpan.FromMinutes(15):TimeSpan.FromSeconds(30));
  public bool Checking=>checking;
  bool checking;bool? lastActive;DateTime nextUtc=DateTime.MinValue;string lastCode;
  public ClaudeLocationMonitor(){
   try{System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged+=OnNet;System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged+=OnNetAvail;}catch{}
  }
  void OnNet(object s,EventArgs e)=>Invalidate();
  void OnNetAvail(object s,System.Net.NetworkInformation.NetworkAvailabilityEventArgs e)=>Invalidate();
  public void Dispose(){try{System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged-=OnNet;System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged-=OnNetAvail;}catch{}}
  // A new network path may carry a new location: recheck at once. The last verdict stands until the recheck replaces it,
  // so "not checked yet" never blocks Claude by itself.
  public void Invalidate(){nextUtc=DateTime.MinValue;}
  public void Reset(){Verdict=null;nextUtc=DateTime.MinValue;lastCode=null;}
  public bool Safe(bool enabled){var v=Verdict;return !enabled||v==null||v.Safe;}
  // A fresh check that positively saw an allowed country through Anthropic's own edge.
  public bool Verified{get{var v=Verdict;return v!=null&&v.Safe&&v.Code=="LOCATION_OK"&&DateTime.UtcNow-v.Utc<TimeSpan.FromMinutes(3);}}
  // May Claude connect? Through the bridge: yes unless there is evidence against the path. Without the bridge: only when a
  // fresh check confirms Anthropic sees an allowed location (a working VPN/route is not blocked just because the bridge is off).
  public bool SafeFor(bool bridgeActive,bool recoveryNeeded,bool enabled){
   if(bridgeActive&&!recoveryNeeded)return Safe(enabled);
   return enabled&&Verified;
  }
  public string Reason(bool bridgeActive,bool recoveryNeeded,bool enabled,bool en){
   var v=Verdict;
   if(enabled&&v!=null&&!v.Safe)return v.Reason;
   if(bridgeActive&&!recoveryNeeded)return "";
   if(recoveryNeeded&&bridgeActive)return en?"bridge needs recovery":"мост требует восстановления";
   if(!enabled)return en?"DNS bridge is not active (turn on Location Guard to allow a verified connection without it)":"DNS-мост не активен (включите защиту местоположения, чтобы разрешить проверенное соединение без него)";
   return en?"DNS bridge is not active and the connection is not verified yet":"DNS-мост не активен, а соединение ещё не проверено";
  }
  // Returns (verdict, changed) when a probe ran, or null when nothing was due. Runs with or without the bridge: a bridge
  // change is a new path, so the old verdict is dropped and the path is checked at once.
  public async Task<(LocationVerdict Verdict,bool Changed)?> TickAsync(bool bridgeActive,IEnumerable<string> blocked,bool force,CancellationToken ct){
   if(checking)return null;
   if(lastActive!=bridgeActive){lastActive=bridgeActive;Verdict=null;lastCode=null;okStreak=0;force=true;}
   if(!force&&DateTime.UtcNow<nextUtc)return null;
   checking=true;
   try{
    LocationVerdict v;
    try{
     var env=await Task.Run(()=>EnvironmentInspector.Inspect(true,false,null)).WaitAsync(TimeSpan.FromSeconds(10),ct).ConfigureAwait(true);
     v=await Task.Run(()=>ClaudeLocationGuard.CheckAsync(blocked,env.VpnOrProxyActive,env.VpnSource,ct)).WaitAsync(TimeSpan.FromSeconds(30),ct).ConfigureAwait(true);
    }catch(TimeoutException){v=new LocationVerdict{Safe=true,Code="LOCATION_UNCONFIRMED",Utc=DateTime.UtcNow,Reason="The location check did not finish in time; not blocking."};}
    return (v,Apply(v,bridgeActive));
   }finally{checking=false;}
  }
  // Takes over a finished check; true when its outcome differs from the one before.
  internal bool Apply(LocationVerdict v,bool bridgeActive){
    var prev=Verdict;
    if(!v.Safe){
     okStreak=0;lastUnsafeUtc=DateTime.UtcNow;
     // A new unsafe episode: try the lock now, even if an earlier prompt was declined (no 15-minute wait while exposed).
     if(prev==null||prev.Safe){LastLockTryUtc=DateTime.MinValue;LastLockFailed=false;Incident=new GuardIncident{Local=DateTime.Now,Reason=v.Reason};}
    }else{okStreak++;if(v.Code=="LOCATION_OK"&&Incident!=null){resolved=Incident;Incident=null;}}
    Verdict=v;nextUtc=DateTime.UtcNow+(!v.Safe||okStreak<3?TimeSpan.FromSeconds(20):bridgeActive?TimeSpan.FromSeconds(60):TimeSpan.FromSeconds(30));
    bool changed=lastCode!=v.Code;lastCode=v.Code;
    return changed;
  }
 }
}
