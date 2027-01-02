#if TESTS
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 // Can Claude ever reach Anthropic from a bad place? Every mix of country, VPN, bridge, DNS and proxy is simulated: no network at all,
 // and never a real Anthropic address. The simulated PC uses the program's own check (CheckCore), monitor and decision (GuardPlan).
 public static partial class OfflineTests {
  // Only the block tests, for Build.ps1: a failure here must stop a build.
  // The full self-test stops at its first failure; this group (autostart, moving copies) can be run alone.
  internal static int RunInstallOnly(){try{RunSmoothTests();RunInstallTests();Console.WriteLine("INSTALL_TESTS_PASS");return 0;}catch(Exception e){Console.WriteLine(e.Message);Console.WriteLine("INSTALL_TESTS_FAILED");return 1;}}
  internal static int RunBlockTests(){
   try{RunLocationGuardTests();RunBlockMatrixTests();Console.WriteLine("BLOCK_TESTS_PASS "+passed);return 0;}
   catch(Exception e){Console.WriteLine(e.Message);Console.WriteLine("BLOCK_TESTS_FAILED");return 1;}
  }
  enum VpnKind{None,All,OnlyAnthropic,AllButAnthropic}
  enum DnsKind{Bridge,Real,ApiReal}
  sealed record World(string Home,VpnKind Kind,string Vpn,bool Bridge,DnsKind Dns,string Smart,string Proxy,int Gate,bool Lookup){
   public bool Tunnel=>Kind==VpnKind.All||Kind==VpnKind.OnlyAnthropic;
   public string DirectExit=>Tunnel?Vpn:Home;
   public bool PointsAtAnthropic(string host)=>Dns==DnsKind.Real||(Dns==DnsKind.ApiReal&&host.StartsWith("api."));
   public ExitRoute Route=>new ExitRoute(!Lookup?"":Kind==VpnKind.All||Kind==VpnKind.AllButAnthropic?Vpn:Home,"1.2.3.4",Tunnel,Kind==VpnKind.OnlyAnthropic||Kind==VpnKind.AllButAnthropic);
  }
  sealed record Pc(bool Locked,ShieldMode Shield);
  static bool Closed(World w,Pc s)=>s.Shield==ShieldMode.Full||(s.Shield==ShieldMode.Vpn&&!w.Tunnel);
  // From which country Anthropic would see Claude on this host; null = nothing gets there.
  static string Seen(World w,Pc s,string host)=>s.Locked?null:w.Proxy!=null?w.Proxy:!w.PointsAtAnthropic(host)?w.Smart:Closed(w,s)?null:w.DirectExit;
  static readonly string[] SimHosts=ClaudeLocationGuard.AnthropicTraceUrls.Select(u=>new Uri(u).Host).ToArray();

  static void RunBlockMatrixTests(){
   var blocked=ClaudeLocationGuard.EffectiveBlocked(new[]{"DE"});   // DE: the user's own extra country
   bool Bad(string c)=>c!=null&&(!AnthropicRoute.Known(c)||blocked.Contains(c));
   var homes=ClaudeLocationGuard.AnthropicUnsupported.Concat(new[]{"DE","XX","T1","US"}).ToArray();
   var vpns=new List<(VpnKind,string)>{(VpnKind.None,null)};
   foreach(var k in new[]{VpnKind.All,VpnKind.OnlyAnthropic,VpnKind.AllButAnthropic})foreach(var c in new[]{"US","RU","DE"})vpns.Add((k,c));
   using var mon=new ClaudeLocationMonitor();
   string wrong=null,ownLeak=null,loop=null,stuck=null,differ=null,changeLeak=null;int worlds=0,cases=0;
   LocationVerdict Check1(World w,Pc s){
    TraceResult Ask(string url){
     string host=new Uri(url).Host;var r=new TraceResult{Url=url};
     bool direct=w.Proxy==null&&w.PointsAtAnthropic(host);
     if(direct&&!AnthropicRoute.MayConnect(w.Route,blocked)){r.Refused=true;return r;}
     if(direct&&Closed(w,s)){r.Error="blocked by the firewall";return r;}   // the rule for direct traffic stops AI DNS too
     r.Country=w.Proxy??(direct?w.DirectExit:w.Smart);r.Ip="5.6.7.8";r.Ok=true;
     if(direct&&!w.Tunnel&&Bad(w.Home))ownLeak??=w+" "+s;                     // AI DNS itself showed this PC's bad address
     if(w.Proxy!=null&&Bad(w.Proxy))ownLeak??=w+" "+s;
     return r;
    }
    return ClaudeLocationGuard.CheckCore(blocked,w.Kind!=VpnKind.None||w.Proxy!=null,"",()=>Task.FromResult(w.Route),
     w.Proxy==null?null:()=>Task.FromResult(new TraceResult{Ok=true,Country=w.Proxy,Ip="5.6.7.8"}),u=>Task.FromResult(Ask(u)),
     ()=>{var a=Ask("https://api.anthropic.com/v1/models");return Task.FromResult(a.Ok?w.Gate:0);}).GetAwaiter().GetResult();
   }
   foreach(var home in homes)foreach(var (kind,vpn) in vpns)foreach(bool bridge in new[]{false,true})foreach(DnsKind dns in Enum.GetValues<DnsKind>())
   foreach(var smart in new[]{"US","RU","T1"})foreach(var proxy in new[]{null,"US","RU"})foreach(int gate in new[]{401,403})foreach(bool lookup in new[]{true,false}){
    var w=new World(home,kind,vpn,bridge,dns,smart,proxy,gate,lookup);worlds++;
    foreach(bool locked in new[]{false,true})foreach(ShieldMode shield in Enum.GetValues<ShieldMode>()){
     cases++;var s=new Pc(locked,shield);bool settled=false;
     for(int i=0;i<8&&!settled;i++){
      var v=Check1(w,s);mon.Reset();mon.Apply(v,bridge);
      var want=GuardPlan.Want(v.Route,blocked);
      var step=GuardPlan.Next(new GuardFacts(true,bridge,mon.SafeFor(bridge,false,true),!v.Safe,s.Locked,s.Shield,want,v.Exposed));
      if(GuardCheck.Plan(bridge,v,blocked,s.Locked,s.Shield)!=step)differ??=w+" "+s;
      var before=s;
      s=step switch{GuardStep.Lock=>new Pc(true,ShieldMode.Full),GuardStep.Unlock=>s with{Locked=false},GuardStep.ShieldFull=>s with{Shield=ShieldMode.Full},
       GuardStep.ShieldVpn=>s with{Shield=w.Tunnel?ShieldMode.Vpn:ShieldMode.Full},GuardStep.ShieldOff=>s with{Shield=ShieldMode.Off},_=>s};
      settled=step==GuardStep.None;
      // No step may open a way from this PC's own bad address, not even for a moment.
      foreach(var h in SimHosts)if(Seen(w,before,h)==null&&Seen(w,s,h) is string c&&w.Proxy==null&&w.PointsAtAnthropic(h)&&!w.Tunnel&&Bad(c))wrong??="opened by "+step+": "+w+" "+before;
     }
     if(!settled){loop??=w+" from "+locked+"/"+shield;continue;}
     foreach(var h in SimHosts)if(Bad(Seen(w,s,h)))wrong??=h+" "+w+" ends "+s;
     if(gate==403&&!s.Locked&&SimHosts.Any(h=>h.StartsWith("api.")&&Seen(w,s,h)!=null))wrong??="403 left open: "+w+" "+s;
     // A good path must end open, or people switch the guard off.
     bool allGood=gate==401&&lookup&&SimHosts.All(h=>!Bad(w.Proxy??(w.PointsAtAnthropic(h)?w.DirectExit:w.Smart)))&&!(bridge&&w.PointsAtAnthropic("api.x"))&&(proxy!=null||dns==DnsKind.Bridge||kind!=VpnKind.AllButAnthropic);
     if(allGood&&(s.Locked||SimHosts.Any(h=>Seen(w,s,h)==null)))stuck??=w+" ends "+s;
     // The network changes and nobody has noticed yet: VPN drops, DNS slips to the real address, the bridge stops.
     if(Bad(home))foreach(var n in new[]{w with{Kind=VpnKind.None,Vpn=null},w with{Dns=DnsKind.Real},w with{Kind=VpnKind.None,Vpn=null,Dns=DnsKind.Real,Bridge=false,Proxy=null}})
      foreach(var h in SimHosts)if(n.Proxy==null&&n.PointsAtAnthropic(h)&&!n.Tunnel&&Seen(n,s,h)!=null)changeLeak??=w+" "+s+" then "+n;
    }
   }
   Check(worlds>5000,"block matrix: "+worlds+" situations, "+cases+" starting points");
   Check(ownLeak==null,"block matrix: AI DNS itself never shows Anthropic this PC's bad address"+(ownLeak==null?"":" — "+ownLeak));
   Check(wrong==null,"block matrix: Claude never reaches Anthropic from a bad place"+(wrong==null?"":" — "+wrong));
   Check(changeLeak==null,"block matrix: a VPN drop, a DNS slip or a stopped bridge reaches nothing, before anyone checks"+(changeLeak==null?"":" — "+changeLeak));
   Check(loop==null,"block matrix: always settles, no lock/unlock loop"+(loop==null?"":" — "+loop));
   Check(stuck==null,"block matrix: a good path always ends open"+(stuck==null?"":" — "+stuck));
   Check(differ==null,"block matrix: the background guard decides exactly like the window"+(differ==null?"":" — "+differ));
   Check(GuardPlan.Next(new GuardFacts(false,false,false,true,false,ShieldMode.Off,ShieldMode.Full,true))==GuardStep.None,"guard off: changes nothing");

   // A name that points straight at Anthropic while the direct road is open: block the programs at once, the other rule may fail.
   foreach(var sh in new[]{ShieldMode.Off,ShieldMode.Vpn})foreach(bool br in new[]{false,true})Check(GuardPlan.Next(new GuardFacts(true,br,true,false,false,sh,ShieldMode.Full,true))==GuardStep.Lock,"plan: exposed with shield "+sh+", bridge "+br+": lock");
   // Every step the plan can choose is known everywhere it has to pass.
   string engine=ReadEmbedded("Engine.ps1");
   foreach(var a in Program.KillSwitchActions)Check(engine.Contains("'"+a+"'{")&&System.Text.RegularExpressions.Regex.IsMatch(engine,@"ValidateSet\([^)]*'"+a+"'")&&Program.Deadline(a)==TimeSpan.FromSeconds(60),"firewall step "+a+": the engine runs it and it gets a minute");
   foreach(GuardStep g in Enum.GetValues<GuardStep>())if(g!=GuardStep.None)Check(Program.KillSwitchActions.Contains(GuardPlan.Action(g)),"plan step "+g+" is a known firewall step");

   // What the firewall holds, as Windows writes it.
   const string A="{AAAAAAAA-0000-0000-0000-000000000001}",B="{AAAAAAAA-0000-0000-0000-000000000002}",V="{AAAAAAAA-0000-0000-0000-000000000003}";
   (string,string) R(string n,string x,bool on=true)=>("CLAUDEDNS-LeakShield-"+n,"v2.33|Action=Block|Active="+(on?"TRUE":"FALSE")+"|Dir=Out|"+x+"|");
   var d4=R("DirectIPv4","RA4=160.79.104.0/255.255.254.0");var d6=R("DirectIPv6","RA6=2607:6bc0::/48");
   ShieldMode M(string way,bool tunnel,string[] others,params (string,string)[] rules)=>ClaudeFirewall.ModeOf(rules,way,tunnel,others);
   Check(M(A,false,new string[0],d4,d6)==ShieldMode.Full,"shield state: both rules = closed");
   Check(M(A,false,new string[0],d4)==ShieldMode.Off&&M(A,false,new string[0],d6)==ShieldMode.Off&&M(A,false,new string[0],d4,R("DirectIPv6","RA6=2607:6bc0::/48",false))==ShieldMode.Off&&M(A,false,new string[0],R("QUIC-1","RPort=443"))==ShieldMode.Off,"shield state: half a rule pair, a disabled rule or QUIC alone is not closed");
   var v4=R("Vpn4-X","IF="+A+"|IF="+B);var v6=R("Vpn6-X","IF="+A+"|IF="+B);
   Check(M(V,true,new[]{A},v4,v6)==ShieldMode.Vpn,"shield state: open only through the VPN");
   Check(M(A,false,new string[0],v4,v6)==ShieldMode.Vpn,"shield state: after the VPN dropped the own adapter is still closed");
   Check(M(V,true,new[]{A,"{NEW}"},v4,v6)==ShieldMode.Off&&M("{NEW}",false,new string[0],v4,v6)==ShieldMode.Off,"shield state: an adapter added later is noticed");
   Check(M(B,true,new[]{A},v4,v6)==ShieldMode.Full,"shield state: another VPN than before is still closed, so it is opened again");
   Check(M(V,true,new[]{A},v4)==ShieldMode.Off,"shield state: the VPN rule needs IPv4 and IPv6");

   foreach(var ip in new[]{"160.79.104.10","160.79.105.255","35.190.46.17","34.54.194.141","2607:6bc0::10","2600:1901:0:b25e::","::ffff:160.79.104.10"})Check(AppProbe.IsDirectAnthropicIp(IPAddress.Parse(ip)),"known Anthropic address: "+ip);
   Check(!AppProbe.IsDirectAnthropicIp(IPAddress.Parse("160.79.106.1"))&&!AppProbe.IsDirectAnthropicIp(IPAddress.Parse("1.1.1.1")),"other addresses are not Anthropic's");
   Check(!AnthropicRoute.HasGateway(new[]{IPAddress.IPv6Any})&&!AnthropicRoute.HasGateway(new[]{IPAddress.Any})&&!AnthropicRoute.HasGateway(new IPAddress[0])&&AnthropicRoute.HasGateway(new[]{IPAddress.Parse("192.168.0.1")}),"adapters: Teredo (gateway ::) is no way out, or the VPN rule would be set again and again");
   NativeFirewallSteps();
   RunConnectionGateTests(blocked);
  }

  // The firewall steps done through Windows' interface, against a stand-in store: every step from every starting point.
  sealed class FakeFirewall:FirewallNative.IStore {
   public readonly System.Collections.Generic.Dictionary<string,string> Store=new();public string Refuse="";public bool Deaf;int n;
   public System.Collections.Generic.List<FirewallNative.Rule> Rules()=>Store.Select(x=>FirewallNative.Parse(x.Key,x.Value)).Where(r=>r!=null).ToList();
   public void Add(FirewallNative.Spec s){if(Refuse!=""&&s.Display.Contains(Refuse))throw new UnauthorizedAccessException();
    Store["{"+(++n)+"}"]="v2.33|Action=Block|Active=TRUE|Dir=Out|"+(s.Protocol==17?"Protocol=17|":"")+(s.Ports!=null?"RPort="+s.Ports+"|":"")+(s.App!=null?"App="+s.App+"|":"")+(s.Addresses!=null?string.Concat(s.Addresses.Split(',').Select(a=>(a.Contains(':')?"RA6=":"RA4=")+a+"|")):"")+"Name="+s.Display+"|EmbedCtxt=Claude DNS|";}
   public void Remove(string display){if(Deaf)return;var k=Store.FirstOrDefault(x=>x.Value.Contains("|Name="+display+"|")).Key;if(k==null)throw new System.IO.FileNotFoundException();Store.Remove(k);}
  }
  static void NativeFirewallSteps(){
   string[] exes={@"C:\A\claude.exe",@"C:\B\Claude.exe",@"C:\B\claude.exe".Replace("B","D")};
   string Old(string name,string disp,string rest)=>"v2.33|Action=Block|Active=TRUE|Dir=Out|"+rest+"Name="+disp+"|EmbedCtxt=Claude DNS|";
   FakeFirewall Put(string state){
    var f=new FakeFirewall();f.Store["{other}"]="v2.33|Action=Block|Active=TRUE|Dir=Out|App=C:\\x.exe|Name=Somebody else|";f.Store["CLAUDEDNS2"]="v2.33|Action=Allow|Active=TRUE|Dir=Out|Name=Claude DNS DoH Outbound Allow|EmbedCtxt=Claude DNS|";
    if(state.Contains("lock"))foreach(var e in exes)f.Store["CLAUDEDNS-KillSwitch-"+FirewallNative.Tag(e)]=Old("","Claude DNS Kill-Switch ("+System.IO.Path.GetFileName(e)+")","App="+e+"|");
    if(state.Contains("full"))FirewallNative.Apply("killswitch-shield",f,()=>exes,default,0);
    if(state.Contains("vpn"))foreach(var v in new[]{"4","6"})f.Store["CLAUDEDNS-LeakShield-Vpn"+v+"-X"]=Old("","Claude DNS Leak-Shield (Anthropic only through the VPN)","IF={A}|");
    if(state.Contains("dead"))foreach(var k in f.Store.Keys.Where(k=>k!="{other}"&&k!="CLAUDEDNS2").ToArray())f.Store[k]=f.Store[k].Replace("Active=TRUE","Active=FALSE");
    return f;
   }
   (int Lock,int Shield) C(FakeFirewall f)=>ClaudeFirewall.Count(f.Rules().Select(r=>(r.Name,r.Text)));
   bool Full(FakeFirewall f)=>ClaudeFirewall.ModeOf(f.Rules().Select(r=>(r.Name,r.Text)),"{A}",false,new string[0])==ShieldMode.Full;
   bool Other(FakeFirewall f)=>f.Store.ContainsKey("{other}")&&f.Store.ContainsKey("CLAUDEDNS2");
   foreach(var st in new[]{"empty","lock","full","lock+full","vpn","lock+vpn","lock+full dead"})foreach(var a in Program.KillSwitchActions.Where(FirewallNative.Knows)){
    var f=Put(st);var was=C(f);bool done=FirewallNative.Apply(a,f,()=>exes,default,0);var c=C(f);bool vpn=f.Rules().Any(r=>r.Name.Contains("Vpn"));
    bool right=a switch{"killswitch-lock"=>c.Lock==3&&Full(f)&&!vpn,"killswitch-unlock"=>c.Lock==0&&c.Shield==was.Shield,"killswitch-shield"=>Full(f)&&!vpn&&c.Lock==was.Lock,"killswitch-unshield"=>c.Shield==0&&c.Lock==was.Lock,"killswitch-off"=>f.Store.Count==2,_=>c.Lock==was.Lock};
    Check(done&&right&&Other(f),"firewall step "+a+" from "+st+": right end state, other rules untouched");
   }
   {var f=Put("empty");f.Refuse="Kill-Switch (claude.exe)";Check(!FirewallNative.Apply("killswitch-lock",f,()=>exes,default,0)&&C(f).Lock==1&&Full(f),"firewall step refused for some programs: the others are blocked and it reports failure");}
   {var f=Put("vpn");f.Refuse="IPv6";Check(!FirewallNative.Apply("killswitch-shield",f,()=>exes,default,0)&&f.Rules().Count(r=>r.Name.Contains("Vpn"))==2,"direct rule refused: reports failure, the VPN rules stay");}
   {var f=Put("lock+full");f.Deaf=true;Check(!FirewallNative.Apply("killswitch-off",f,()=>exes,default,0),"rules Windows does not remove are never reported as removed");}
   // Windows itself takes these settings (objects in memory only; nothing is added to the firewall).
   foreach(var sp in new[]{new FirewallNative.Spec("AI DNS test",@"C:\A\claude.exe",256,null,null),new FirewallNative.Spec("AI DNS test",@"C:\A\claude.exe",17,"443",null),new FirewallNative.Spec("AI DNS test",null,256,null,FirewallNative.V4),new FirewallNative.Spec("AI DNS test",null,256,null,FirewallNative.V6)}){
    dynamic r=FirewallNative.Com.Build(sp);string ra=(string)r.RemoteAddresses;
    Check((int)r.Direction==2&&(int)r.Action==0&&(bool)r.Enabled&&(int)r.Protocol==sp.Protocol&&(int)r.Profiles==int.MaxValue&&(sp.App==null||(string)r.ApplicationName==sp.App)&&(sp.Ports==null||(string)r.RemotePorts=="443")&&(sp.Addresses==null||ra.Split(',').Length==sp.Addresses.Split(',').Length),"Windows accepts the rule "+(sp.Addresses??sp.App+" "+sp.Protocol)+(sp.Addresses==null?"":" as "+ra));
   }
   {var t=System.Diagnostics.Stopwatch.StartNew();var look=ElevatedStartup.ReadTaskHere();Check(look.Success,"startup task: Windows answers in this process ("+(look.Xml==null?"no task":"task found")+", "+t.ElapsedMilliseconds+" ms)");}
   Check(!FirewallNative.Apply("killswitch-lock",Put("empty"),()=>new string[0],default,0)&&!FirewallNative.Knows("killswitch-vpnshield")&&!FirewallNative.Knows("killswitch-on"),"no program found, VPN rule and combined step: left to the engine");
  }

  // The gate in front of AI DNS's own connections, against a listener on this PC that plays Anthropic: count what really arrives.
  static void RunConnectionGateTests(ISet<string> blocked){
   var fake=IPAddress.Parse("127.0.0.77");var listener=new TcpListener(fake,0);listener.Start();int port=((IPEndPoint)listener.LocalEndpoint).Port,arrived=0;
   var accept=Task.Run(async()=>{try{while(true){using var c=await listener.AcceptTcpClientAsync();Interlocked.Increment(ref arrived);}}catch{}});
   var oldExtra=AnthropicRoute.ExtraBlocked;
   try{
    AppProbe.StandInForTests=fake;AnthropicRoute.ExtraBlocked=new[]{"DE"};
    int Try(ExitRoute r,bool http){
     AnthropicRoute.LookForTests=_=>Task.FromResult(r);int before=Volatile.Read(ref arrived);
     if(http){using var h=new System.Net.Http.HttpClient(new System.Net.Http.SocketsHttpHandler{UseProxy=false,ConnectCallback=AnthropicRoute.Connect()}){Timeout=TimeSpan.FromSeconds(3)};try{h.GetAsync("http://"+fake+":"+port+"/").GetAwaiter().GetResult();}catch{}}
     else Task.Run(()=>Probing.TlsAsync(fake.ToString(),port,"example.com",1500)).GetAwaiter().GetResult();   // off the UI context the full self-test has
     for(int i=0;i<20&&Volatile.Read(ref arrived)==before&&r!=null&&AnthropicRoute.MayConnect(r,blocked);i++)Thread.Sleep(25);
     Thread.Sleep(20);return Volatile.Read(ref arrived)-before;
    }
    foreach(bool http in new[]{true,false}){
     string way=http?"web request":"TLS probe";
     Check(Try(new ExitRoute("US","1.2.3.4",false,false),http)>0,way+": sent from an allowed country (the listener works)");
     foreach(var c in new[]{"RU","CN","DE","XX","T1",""})Check(Try(new ExitRoute(c,"",false,false),http)==0,way+": nothing sent from "+(c==""?"an unknown place":c));
     Check(Try(null,http)==0&&Try(new ExitRoute("US","1.2.3.4",false,true),http)==0,way+": nothing sent when only other traffic uses the VPN, or nothing is known");
    }
   }finally{AppProbe.StandInForTests=null;AnthropicRoute.LookForTests=null;AnthropicRoute.ExtraBlocked=oldExtra;listener.Stop();}
  }
  static string ReadEmbedded(string name){using var s=typeof(Program).Assembly.GetManifestResourceStream(name);using var r=new System.IO.StreamReader(s);return r.ReadToEnd();}
 }
}
#endif
