using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;

namespace AntigravityGeminiDns {
 public enum ObservationOutcome { Passed, Failed, Unknown, Skipped }
 public enum ReadinessState { Off, Ready, LikelyReady, Partial, Degraded, Unknown, Failed }
 public enum EvidenceCompleteness { Missing, Partial, Complete }

 // One observation describes one method and client path. Transport proof never fills an application check.
 public sealed class Observation {
  public string Id;public string Layer;public string[] Scope=Array.Empty<string>();
  public string ClientPath;public string Source;public string Method;
  public DateTime ObservedUtc;public DateTime ExpiresUtc;public string ContextRevision;
  public ObservationOutcome Outcome;public string Reason;public bool Critical;
  public bool HasProvenance=>!string.IsNullOrWhiteSpace(Source)&&!string.IsNullOrWhiteSpace(Method)&&!string.IsNullOrWhiteSpace(ClientPath);
  public bool Fresh(DateTime now,string context)=>ObservedUtc!=default&&ExpiresUtc>ObservedUtc&&ObservedUtc<=now&&now<ExpiresUtc&&
   !string.IsNullOrWhiteSpace(context)&&string.Equals(ContextRevision,context,StringComparison.Ordinal);
 }
 public sealed class ReadinessResult {
  public ReadinessState State;public EvidenceCompleteness Completeness;
  public int Required;public int Confirmed;public string[] Missing=Array.Empty<string>();public string Reason;
 }
 public static class EvidenceReducer {
  public static ReadinessResult Reduce(IEnumerable<Observation> source,string context,DateTime now,bool enabled,bool configurationKnown,bool partialBridge=false) {
   var all=(source??Array.Empty<Observation>()).ToArray();
   var required=all.Where(x=>x.Critical).ToArray();
   var failed=required.FirstOrDefault(x=>x.HasProvenance&&x.Fresh(now,context)&&x.Outcome==ObservationOutcome.Failed);
   var confirmed=required.Count(x=>x.HasProvenance&&x.Fresh(now,context)&&x.Outcome==ObservationOutcome.Passed);
   var missing=required.Where(x=>!x.HasProvenance||!x.Fresh(now,context)||x.Outcome==ObservationOutcome.Unknown||x.Outcome==ObservationOutcome.Skipped).Select(x=>x.Id).Distinct().ToArray();
   var complete=required.Length>0&&confirmed==required.Length;
   var stale=required.Any(x=>x.HasProvenance&&x.ObservedUtc!=default&&!x.Fresh(now,context));
   bool offProven=configurationKnown&&all.Any(x=>x.Layer=="journal"&&x.HasProvenance&&x.Fresh(now,context)&&x.Outcome==ObservationOutcome.Passed);
   return new ReadinessResult{Required=required.Length,Confirmed=confirmed,Missing=missing,
    Completeness=complete?EvidenceCompleteness.Complete:confirmed>0?EvidenceCompleteness.Partial:EvidenceCompleteness.Missing,
    State=failed!=null?ReadinessState.Failed:!enabled?(offProven?ReadinessState.Off:ReadinessState.Unknown):stale?ReadinessState.Degraded:complete?(partialBridge?ReadinessState.Partial:ReadinessState.LikelyReady):confirmed>0?ReadinessState.Partial:ReadinessState.Unknown,
    Reason=failed?.Reason??(!enabled?(offProven?"BRIDGE_OFF":"CONFIGURATION_UNKNOWN"):stale?"STALE_OR_CHANGED_CONTEXT":complete?(partialBridge?"PARTIAL_BRIDGE_ACTIVE":"NETWORK_ONLY_APPLICATION_NOT_TESTED"):"CRITICAL_EVIDENCE_INCOMPLETE")};
  }
 }
 internal sealed class RouteContext {
  public string Hash { get; }
  public string NetworkRevision { get; }
  public string[] Routes { get; }
  public int PrimaryInterface { get; }
  public bool IsValid => Hash != null;
  internal sealed record SelectedRoute(int InterfaceIndex,EvidenceContext.NicView Interface);
  internal static string[] CanonicalAddresses(IEnumerable<string> addresses) {
   var result=new SortedSet<string>(StringComparer.Ordinal);
   foreach(string text in addresses??Array.Empty<string>()) {
    if(!System.Net.IPAddress.TryParse(text,out var ip))return null;
    result.Add(ip.ToString());if(result.Count>128)return null;
   }
   return result.Count==0?null:result.ToArray();
  }
  public RouteContext(string hash, string networkRevision, string[] routes, int primaryInterface) {
   Hash = hash; NetworkRevision = networkRevision; Routes = routes ?? Array.Empty<string>(); PrimaryInterface = primaryInterface;
  }
  public static RouteContext Capture(IEnumerable<string> pins) {
   try {
    int primary = EvidenceContext.GetPrimaryInterface();
    var nics = EvidenceContext.CaptureNicViews(out var interfacesV4, out var interfacesV6);
    return Project(nics,primary,pins,ip=>{
     int index=EvidenceContext.BestInterfaceFor(ip);
     var interfaces=ip.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork?interfacesV4:interfacesV6;
     interfaces.TryGetValue(index,out var nic);return new SelectedRoute(index,nic);
    });
   } catch {return null;}
  }
  internal static RouteContext Project(IEnumerable<EvidenceContext.NicView> snapshot,int primary,IEnumerable<string> pins,Func<System.Net.IPAddress,SelectedRoute> selectedRoute) {
   try {
    var nics=snapshot.ToArray();
    string network = EvidenceContext.RevisionOf(nics, primary);
    if(network == null) return null;
    var routes = new List<string>();
    var destinations=CanonicalAddresses(pins);if(destinations==null)return null;
    foreach(string pin in destinations) {
     if(!System.Net.IPAddress.TryParse(pin, out var ip)) return null;
     var selected=selectedRoute(ip);int ifIndex=selected?.InterfaceIndex??-1;
     if(ifIndex < 0||selected.Interface==null||!selected.Interface.Up||!nics.Contains(selected.Interface)) return null;
     string[] gwList = selected.Interface.Gateways??Array.Empty<string>();
     routes.Add(pin + "@" + ifIndex + ":" + string.Join(",", gwList.OrderBy(x=>x, StringComparer.Ordinal))+":nic:"+EvidenceContext.InterfaceIdentityOf(selected.Interface));
    }
    string hash = EvidenceContext.Hash("network:" + network + "|routes:" + string.Join("|", routes));
    return new RouteContext(hash, network, routes.ToArray(), primary);
   } catch {
    return null;
   }
  }
 }
 public static class EvidenceContext {
  public static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text??"")));
  // No traffic: hash only local interface state. A caller also tracks events to catch a network that changes and changes back.
  // Only what decides the route counts. A second physical adapter with its own default gateway (Wi-Fi beside a primary Ethernet) blinking,
  // Teredo, loopback, down adapters and rotating IPv6 link-local/temporary addresses used to make every operation "change network" and fail.
  internal static List<NicView> CaptureNicViews(out Dictionary<int,NicView> interfacesV4,out Dictionary<int,NicView> interfacesV6) {
   var nics=new List<NicView>();
   interfacesV4=new Dictionary<int,NicView>();
   interfacesV6=new Dictionary<int,NicView>();
   foreach(var n in NetworkInterface.GetAllNetworkInterfaces()){
    var p=n.GetIPProperties();int v4=-1,v6=-1;
    try{v4=p.GetIPv4Properties()?.Index??-1;}catch(NetworkInformationException){}
    try{v6=p.GetIPv6Properties()?.Index??-1;}catch(NetworkInformationException){}
    int index=v4>=0?v4:v6;
    var gw=p.GatewayAddresses.Select(g=>g.Address.ToString()).ToArray();
    bool hasDefaultGateway=p.GatewayAddresses.Any(g=>
     (g.Address.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork&&!g.Address.Equals(System.Net.IPAddress.Any))||
     (g.Address.AddressFamily==System.Net.Sockets.AddressFamily.InterNetworkV6&&!g.Address.Equals(System.Net.IPAddress.IPv6None)));
    string[] dhcp=null;try{dhcp=p.DhcpServerAddresses.Select(d=>d.ToString()).ToArray();}catch{}
    var dns=p.DnsAddresses.Where(d=>!IsLegacySiteLocalDns(d)).Select(d=>d.ToString()).ToArray();
    var view=new NicView(n.Id,n.NetworkInterfaceType,n.OperationalStatus==OperationalStatus.Up,index,
     p.UnicastAddresses.Where(a=>!a.Address.IsIPv6LinkLocal&&!(a.Address.AddressFamily==System.Net.Sockets.AddressFamily.InterNetworkV6&&a.SuffixOrigin==SuffixOrigin.Random)).Select(a=>a.Address.ToString()).ToArray(),
     dns,gw,hasDefaultGateway,dhcp,n.Name+" "+n.Description);
    nics.Add(view);
    if(v4>=0)interfacesV4[v4]=view;
    if(v6>=0)interfacesV6[v6]=view;
   }
   return nics;
  }
  internal static bool IsLegacySiteLocalDns(System.Net.IPAddress address) {
   if(address==null||address.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetworkV6)return false;
   var b=address.GetAddressBytes();
   return b.Length==16&&b[0]==0xfe&&(b[1]&0xc0)==0xc0;
  }
  public static string NetworkRevision() {
   try{
    int primary=GetPrimaryInterface();
    return RevisionOf(CaptureNicViews(out _,out _),primary);
   }catch{return null;}
  }
  public sealed record NicView(string Id,NetworkInterfaceType Type,bool Up,int Index,string[] Addresses,string[] Dns,string[] Gateways,bool DefaultGateway,string[] DhcpServers=null,string Description=null);
  static bool IsNoiseVirtualAdapter(string desc) {
   if(string.IsNullOrWhiteSpace(desc))return false;
   return desc.Contains("vEthernet (WSL",StringComparison.OrdinalIgnoreCase)||
          desc.Contains("Default Switch",StringComparison.OrdinalIgnoreCase)||
          desc.Contains("Docker",StringComparison.OrdinalIgnoreCase)||
          desc.Contains("VirtualBox Host-Only",StringComparison.OrdinalIgnoreCase)||
          desc.Contains("VMware Network Adapter",StringComparison.OrdinalIgnoreCase)||
          desc.Contains("Bluetooth",StringComparison.OrdinalIgnoreCase)||
          desc.Contains("6TO4",StringComparison.OrdinalIgnoreCase)||
          desc.Contains("IP-HTTPS",StringComparison.OrdinalIgnoreCase)||
          desc.Contains("isatap",StringComparison.OrdinalIgnoreCase)||
          desc.Contains("Kernel Debug",StringComparison.OrdinalIgnoreCase)||
          desc.Contains("Npcap",StringComparison.OrdinalIgnoreCase)||
          desc.Contains("Wi-Fi Direct",StringComparison.OrdinalIgnoreCase)||
          desc.Contains("WAN Miniport",StringComparison.OrdinalIgnoreCase)||
          desc.Contains("Radmin",StringComparison.OrdinalIgnoreCase);
  }
  internal static bool Counts(NicView n,int primary) {
   if(!n.Up||n.Type==NetworkInterfaceType.Loopback)return false;
   bool teredo=n.Type==NetworkInterfaceType.Tunnel&&n.Index!=primary&&n.Addresses!=null&&n.Addresses.Length>0&&n.Addresses.All(a=>a.StartsWith("2001:0:",StringComparison.OrdinalIgnoreCase)||a.StartsWith("fe80:",StringComparison.OrdinalIgnoreCase));
   if(teredo)return false;
   if(n.Index!=primary&&!n.DefaultGateway&&IsNoiseVirtualAdapter(n.Description))return false;
   bool physical=n.Type==NetworkInterfaceType.Ethernet||n.Type==NetworkInterfaceType.GigabitEthernet||n.Type==NetworkInterfaceType.FastEthernetT||n.Type==NetworkInterfaceType.FastEthernetFx||n.Type==NetworkInterfaceType.Wireless80211;
   return !physical||n.Index==primary;   // VPN/TUN adapters always count: they carry the provider's traffic
  }
  // P2-A (v1.2.0): the route-relevant context that the window and the elevated engine share (the engine asks the exe, --route-context).
  // The filtered network revision above, plus for every DoH address the bridge will register the interface Windows picks for it and that
  // interface's gateways: a VPN that routes only the provider is seen, a second adapter that carries nothing of the bridge is not. null = unknown.
  public static string RouteContext(IEnumerable<string> pins)=>AntigravityGeminiDns.RouteContext.Capture(pins)?.Hash;
  internal static int GetPrimaryInterface() {
   try{if(GetBestInterface(BitConverter.ToUInt32(new byte[]{1,1,1,1},0),out uint best)==0)return (int)best;}catch{}
   try{
    if(System.Net.IPAddress.TryParse("2606:4700:4700::1111",out var v6Probe)){
     var sockaddr=new byte[28];BitConverter.GetBytes((ushort)23).CopyTo(sockaddr,0);v6Probe.GetAddressBytes().CopyTo(sockaddr,8);
     if(GetBestInterfaceEx(sockaddr,out uint best6)==0)return (int)best6;
    }
   }catch{}
   return -1;
  }
  internal static int BestInterfaceFor(System.Net.IPAddress ip) {
   try {
    if(ip.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork)return GetBestInterface(BitConverter.ToUInt32(ip.GetAddressBytes(),0),out uint v4)==0?(int)v4:-1;
    // SOCKADDR_IN6: family AF_INET6 (23), port 0, flow info 0, 16 address bytes, scope 0.
    var sockaddr=new byte[28];BitConverter.GetBytes((ushort)23).CopyTo(sockaddr,0);ip.GetAddressBytes().CopyTo(sockaddr,8);
    return GetBestInterfaceEx(sockaddr,out uint v6)==0?(int)v6:-1;
   }catch{return -1;}
  }
  [System.Runtime.InteropServices.DllImport("iphlpapi.dll")]static extern int GetBestInterfaceEx(byte[] destination,out uint index);
  internal static string RevisionOf(IEnumerable<NicView> nics,int primary) {
   static string Set(IEnumerable<string> xs)=>string.Join(",",(xs??Array.Empty<string>()).OrderBy(x=>x,StringComparer.Ordinal));
   return Hash("primary:"+primary+"|"+string.Join("|",nics.Where(n=>Counts(n,primary)).OrderBy(n=>n.Id,StringComparer.Ordinal).Select(n=>n.Id+":"+Set(n.Addresses)+":"+Set(n.Dns)+":"+Set(n.Gateways)+":"+Set(n.DhcpServers))));
  }
  internal static string InterfaceIdentityOf(NicView nic) {
   static string Set(IEnumerable<string> xs)=>string.Join(",",(xs??Array.Empty<string>()).OrderBy(x=>x,StringComparer.Ordinal));
   return Hash(nic.Id+"|"+nic.Type+"|"+nic.Index+"|"+Set(nic.Addresses)+"|"+Set(nic.Dns)+"|"+Set(nic.Gateways)+"|"+Set(nic.DhcpServers));
  }
  public static string SystemProxy=>ReadSystemProxy();
  internal static string ParseSystemProxy(int? proxyEnable,string proxyServer)=>proxyEnable==1&&!string.IsNullOrWhiteSpace(proxyServer)?proxyServer.Trim():null;
  static string ReadSystemProxy() {
   try{
    using var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings",false);
    if(key==null)return null;
    int? en=key.GetValue("ProxyEnable") is int v?v:(int?)null;
    return ParseSystemProxy(en,key.GetValue("ProxyServer") as string);
   }catch{return null;}
  }
  [System.Runtime.InteropServices.DllImport("iphlpapi.dll")]static extern int GetBestInterface(uint destination,out uint index);
 }
}
