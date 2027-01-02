using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace AntigravityGeminiDns {
 // How a packet to Anthropic's real address would leave this PC. Country/Ip: what the internet sees (asked at Cloudflare's 1.1.1.1,
 // never at Anthropic). Tunnel: it leaves through a virtual adapter (VPN). Split: through another adapter than the 1.1.1.1 question.
 internal sealed record ExitRoute(string Country,string Ip,bool Tunnel,bool Split);
 internal sealed class DirectRouteRefusedException:Exception{public DirectRouteRefusedException(IPAddress ip):base("not sent: "+ip+" is Anthropic's own address and would see this PC's address"){}}

 // The one gate for every connection AI DNS itself makes: nothing is sent to Anthropic's real addresses unless this PC's exit is
 // known to be in an allowed country. Unknown means no.
 internal static class AnthropicRoute {
  internal static readonly IPAddress RealAddress=IPAddress.Parse("160.79.104.10");
  // The user's own list: set by every location check, read from the settings before the first one.
  public static IEnumerable<string> ExtraBlocked;
  static IEnumerable<string> Extra(){if(ExtraBlocked==null)try{ExtraBlocked=AppSettings.Load().BlockedCountries;}catch{}return ExtraBlocked;}
  internal static Func<CancellationToken,Task<ExitRoute>> LookForTests=null;

  // Pure. May AI DNS connect to a real Anthropic address over this route?
  internal static bool MayConnect(ExitRoute r,ISet<string> blocked){
   if(r==null)return false;
   if(r.Split)return r.Tunnel;   // only Anthropic goes through the VPN: the VPN's exit answers. The other way round: this PC's own line does.
   return Known(r.Country)&&!blocked.Contains(r.Country);
  }
  internal static bool IsAnthropicName(string host)=>Zapret.ClaudeHosts.Any(h=>host==h||host.EndsWith("."+h,StringComparison.OrdinalIgnoreCase));
  internal static ISet<string> Blocked=>ClaudeLocationGuard.EffectiveBlocked(Extra());
  internal static bool Known(string c)=>c!=null&&c.Length==2&&c!="XX"&&c!="T1";

  static (DateTime Utc,int Via,int ViaProbe,ExitRoute Route) cache;
  public static async Task<ExitRoute> LookAsync(CancellationToken ct,bool fresh=false){
   if(LookForTests!=null)return await LookForTests(ct).ConfigureAwait(false);
   int via=EvidenceContext.BestInterfaceFor(RealAddress),probe=EvidenceContext.BestInterfaceFor(IPAddress.Parse("1.1.1.1"));
   var c=cache;
   if(!fresh&&c.Route!=null&&c.Via==via&&c.ViaProbe==probe&&DateTime.UtcNow-c.Utc<TimeSpan.FromSeconds(20))return c.Route;
   TraceResult t=null;
   foreach(var u in ClaudeLocationGuard.DirectTraceUrls){t=await ClaudeLocationGuard.OwnAddressAsync(u,ct).ConfigureAwait(false);if(t.Ok)break;}
   // The way out changed while asking (a VPN just dropped): the answer belongs to the old way.
   if(EvidenceContext.BestInterfaceFor(RealAddress)!=via)t=null;
   var r=new ExitRoute(t?.Ok==true?t.Country:"",t?.Ok==true?t.Ip:"",via>0&&!IsPhysical(via),via!=probe);
   cache=(DateTime.UtcNow,via,probe,r);
   return r;
  }
  // IPv6 beside a VPN that carries only IPv4 leaves through this PC's own line.
  static bool SameWay(IPAddress ip)=>LookForTests!=null||ip.AddressFamily!=AddressFamily.InterNetworkV6||EvidenceContext.BestInterfaceFor(ip)==EvidenceContext.BestInterfaceFor(RealAddress);
  public static async Task<bool> MayConnectAsync(IPAddress ip,CancellationToken ct)=>
   !AppProbe.IsDirectAnthropicIp(ip)||SameWay(ip)&&MayConnect(await LookAsync(ct).ConfigureAwait(false),Blocked);

  // For HTTP clients: look the name up once, refuse a real Anthropic address if needed, connect to exactly the addresses that were checked.
  // Through a system proxy the end point is the proxy, which is not Anthropic.
  public static Func<SocketsHttpConnectionContext,CancellationToken,ValueTask<System.IO.Stream>> Connect(Action<IPAddress[]> resolved=null)=>async(ctx,ct)=>{
   var all=IPAddress.TryParse(ctx.DnsEndPoint.Host,out var lit)?new[]{lit}:await Dns.GetHostAddressesAsync(ctx.DnsEndPoint.Host,ct).ConfigureAwait(false);
   resolved?.Invoke(all);
   var may=new List<IPAddress>();foreach(var a in all)if(await MayConnectAsync(a,ct).ConfigureAwait(false))may.Add(a);
   if(may.Count==0&&all.Length>0)throw new DirectRouteRefusedException(all[0]);
   var s=new Socket(SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
   try{await s.ConnectAsync(may.ToArray(),ctx.DnsEndPoint.Port,ct).ConfigureAwait(false);return new NetworkStream(s,true);}catch{s.Dispose();throw;}
  };

  // Hardware adapters carry NCF_PHYSICAL in the network class key; VPN adapters (Wintun, TAP, WireGuard) do not. Unreadable = physical.
  internal static bool IsPhysical(int index){
   try{
    var ni=NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n=>Index(n)==index);
    if(ni==null)return true;
    if(ni.NetworkInterfaceType==NetworkInterfaceType.Ppp||ni.NetworkInterfaceType==NetworkInterfaceType.Tunnel)return false;
    using var cls=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}");
    foreach(var n in cls.GetSubKeyNames().Where(n=>n.Length==4)){
     try{using var k=cls.OpenSubKey(n);if(string.Equals(k?.GetValue("NetCfgInstanceId") as string,ni.Id,StringComparison.OrdinalIgnoreCase))return k.GetValue("Characteristics") is not int f||(f&4)!=0;}catch{}
    }
   }catch{}
   return true;
  }
  internal static int Index(NetworkInterface n){try{return n.GetIPProperties().GetIPv4Properties()?.Index??-1;}catch{try{return n.GetIPProperties().GetIPv6Properties()?.Index??-1;}catch{return -1;}}}
  // The adapter Anthropic's traffic would use now.
  internal static (string Id,bool Tunnel) WayOut(){
   try{int via=EvidenceContext.BestInterfaceFor(RealAddress);return via<=0?("",false):(NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n=>Index(n)==via)?.Id??"",!IsPhysical(via));}catch{return ("",false);}
  }
  // Through a system proxy the proxy's exit decides. Asked at Cloudflare by name (rule-based proxies treat bare addresses differently).
  internal const string ProxyTraceUrl="https://www.cloudflare.com/cdn-cgi/trace";
  internal static bool Proxied(Uri u,IWebProxy p){try{var x=p?.GetProxy(u);return x!=null&&x!=u&&!p.IsBypassed(u);}catch{return false;}}
  // Adapters with a way to the internet other than the one Anthropic's traffic uses now: the VPN mode of the rule must name them all.
  // Teredo and idle dial-up list an all-zero gateway: no way out.
  internal static bool HasGateway(IEnumerable<IPAddress> gw)=>gw.Any(a=>a!=null&&!a.Equals(IPAddress.Any)&&!a.Equals(IPAddress.IPv6Any));
  internal static string[] OtherWaysOut(){
   try{int via=EvidenceContext.BestInterfaceFor(RealAddress);return NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up&&n.NetworkInterfaceType!=NetworkInterfaceType.Loopback&&HasGateway(n.GetIPProperties().GatewayAddresses.Select(g=>g.Address))&&Index(n)!=via).Select(n=>n.Id).ToArray();}
   catch{return Array.Empty<string>();}
  }
 }

 // Off: direct traffic open. Vpn: open only through the VPN adapter, closed on every other one (a dropped VPN reaches nothing). Full: closed.
 internal enum ShieldMode{Off,Vpn,Full}
 internal enum GuardStep{None,Lock,Unlock,ShieldFull,ShieldVpn,ShieldOff}
 // Exposed: at least one Claude name points straight at Anthropic while this PC's address may not be shown there.
 internal sealed record GuardFacts(bool GuardOn,bool Bridge,bool Safe,bool BadEvidence,bool Locked,ShieldMode Shield,ShieldMode? Want,bool Exposed=false);

 // The whole decision, without side effects, so every combination can be tested. The window and the background task both use it.
 internal static class GuardPlan {
  public static GuardStep Next(GuardFacts f){
   if(!f.GuardOn)return GuardStep.None;
   if(f.Exposed&&f.Shield!=ShieldMode.Full)f=f with{Safe=false,BadEvidence=true};   // only the rule keeps that name from getting through
   ShieldMode? want=f.Bridge?ShieldMode.Full:f.Want;
   bool shieldWrong=want!=null&&want!=f.Shield;
   // A rule that is too strict also stops the check that could prove the path good: open it first, unless something bad was seen.
   bool openFirst=shieldWrong&&want<f.Shield&&!f.BadEvidence;
   if(!f.Safe&&!f.Locked&&!openFirst)return GuardStep.Lock;
   if(shieldWrong)return want==ShieldMode.Full?GuardStep.ShieldFull:want==ShieldMode.Vpn?GuardStep.ShieldVpn:GuardStep.ShieldOff;
   return f.Safe&&f.Locked?GuardStep.Unlock:GuardStep.None;   // only with the right shield in place
  }
  public static string Action(GuardStep s)=>s switch{GuardStep.Lock=>"killswitch-lock",GuardStep.Unlock=>"killswitch-unlock",GuardStep.ShieldFull=>"killswitch-shield",GuardStep.ShieldVpn=>"killswitch-vpnshield",GuardStep.ShieldOff=>"killswitch-unshield",_=>null};
  // How open the direct road to Anthropic may be. Null: not looked yet, change nothing.
  public static ShieldMode? Want(ExitRoute r,ISet<string> blocked){
   if(r==null)return null;
   if(r.Split)return r.Tunnel?ShieldMode.Vpn:ShieldMode.Full;
   if(!AnthropicRoute.Known(r.Country)||blocked.Contains(r.Country))return ShieldMode.Full;   // unknown counts as bad
   return r.Tunnel?ShieldMode.Vpn:ShieldMode.Off;
  }
 }
}
