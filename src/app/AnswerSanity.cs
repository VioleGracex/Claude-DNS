using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;

namespace AntigravityGeminiDns {
 public enum AddressKind { Invalid,GlobalUnicast,ThisNetwork,Unspecified,Loopback,Private,Shared,LinkLocal,Multicast,Reserved,Documentation,Benchmark,Protocol,As112,AmT,Orchid,DroneIdentifier,DeprecatedRelay,Teredo,SixToFour,Ipv4Mapped,Ipv4Compatible,Nat64,Nat64Local,Discard,Dummy,SegmentRouting,SiteLocal,ServiceContinuity,PcpAnycast,TurnAnycast,DnsSdAnycast,Nat64Discovery,Relay6a44,LimitedBroadcast }
 // Classification is data, not permission: IANA special-purpose registries (2025-10-09), RFC 4291/7343/9637.
 public static class AddressPolicy {
  sealed record Range(byte[] Network,int Bits,AddressKind Kind);
  static Range R(string network,int bits,AddressKind kind)=>new(IPAddress.Parse(network).GetAddressBytes(),bits,kind);
  // Longest prefix wins, including exact exceptions within protocol-assignment space.
  static readonly Range[] Special=new[]{
   R("0.0.0.0",32,AddressKind.Unspecified),R("0.0.0.0",8,AddressKind.ThisNetwork),
   R("10.0.0.0",8,AddressKind.Private),R("100.64.0.0",10,AddressKind.Shared),R("127.0.0.0",8,AddressKind.Loopback),
   R("169.254.0.0",16,AddressKind.LinkLocal),R("172.16.0.0",12,AddressKind.Private),
   R("192.0.0.0",24,AddressKind.Protocol),R("192.0.0.0",29,AddressKind.ServiceContinuity),R("192.0.0.9",32,AddressKind.PcpAnycast),R("192.0.0.10",32,AddressKind.TurnAnycast),R("192.0.0.170",31,AddressKind.Nat64Discovery),R("192.0.0.8",32,AddressKind.Dummy),R("192.0.2.0",24,AddressKind.Documentation),
   R("192.31.196.0",24,AddressKind.As112),R("192.52.193.0",24,AddressKind.AmT),R("192.88.99.0",24,AddressKind.DeprecatedRelay),R("192.88.99.2",32,AddressKind.Relay6a44),
   R("192.168.0.0",16,AddressKind.Private),R("192.175.48.0",24,AddressKind.As112),R("198.18.0.0",15,AddressKind.Benchmark),
   R("198.51.100.0",24,AddressKind.Documentation),R("203.0.113.0",24,AddressKind.Documentation),
   R("224.0.0.0",4,AddressKind.Multicast),R("240.0.0.0",4,AddressKind.Reserved),R("255.255.255.255",32,AddressKind.LimitedBroadcast),
   R("::",128,AddressKind.Unspecified),R("::1",128,AddressKind.Loopback),R("::",96,AddressKind.Ipv4Compatible),R("::ffff:0:0",96,AddressKind.Ipv4Mapped),
   R("64:ff9b::",96,AddressKind.Nat64),R("64:ff9b:1::",48,AddressKind.Nat64Local),
   R("100::",64,AddressKind.Discard),R("100:0:0:1::",64,AddressKind.Dummy),
   R("2001::",23,AddressKind.Protocol),R("2001:1::1",128,AddressKind.PcpAnycast),R("2001:1::2",128,AddressKind.TurnAnycast),R("2001:1::3",128,AddressKind.DnsSdAnycast),R("2001::",32,AddressKind.Teredo),R("2001:2::",48,AddressKind.Benchmark),
   R("2001:3::",32,AddressKind.AmT),R("2001:4:112::",48,AddressKind.As112),R("2001:10::",28,AddressKind.Orchid),R("2001:20::",28,AddressKind.Orchid),
   R("2001:30::",28,AddressKind.DroneIdentifier),R("2001:db8::",32,AddressKind.Documentation),R("2002::",16,AddressKind.SixToFour),
   R("2620:4f:8000::",48,AddressKind.As112),R("3fff::",20,AddressKind.Documentation),R("5f00::",16,AddressKind.SegmentRouting),
   R("fc00::",7,AddressKind.Private),R("fe80::",10,AddressKind.LinkLocal),R("fec0::",10,AddressKind.SiteLocal),R("ff00::",8,AddressKind.Multicast)
  }.OrderByDescending(r=>r.Bits).ToArray();
  public static AddressKind Classify(IPAddress ip) {
   if(ip==null||(ip.AddressFamily!=AddressFamily.InterNetwork&&ip.AddressFamily!=AddressFamily.InterNetworkV6))return AddressKind.Invalid;
   var bytes=ip.GetAddressBytes();
   foreach(var range in Special)if(Within(bytes,range.Network,range.Bits))return range.Kind;
   return bytes.Length==4||(bytes[0]&0xe0)==0x20?AddressKind.GlobalUnicast:AddressKind.Reserved;
  }
  public static AddressKind Classify(string text)=>IPAddress.TryParse(text??"",out var ip)?Classify(ip):AddressKind.Invalid;
  // Direct provider pins cannot use identifiers, transition/translation forms or protocol infrastructure.
  // AS112 has globally reachable unicast service addresses; no provider endpoint is inferred from classification.
  public static bool ProviderAddress(IPAddress ip)=>Unscoped(ip)&&Classify(ip) is AddressKind.GlobalUnicast or AddressKind.As112;
  static bool Unscoped(IPAddress ip)=>ip!=null&&(ip.AddressFamily!=AddressFamily.InterNetworkV6||ip.ScopeId==0);
  // Protected-host TLS destinations currently require the same direct unicast classes as pins.
  public static bool ProtectedDestination(IPAddress ip)=>Unscoped(ip)&&Classify(ip) is AddressKind.GlobalUnicast or AddressKind.As112;
  public static bool ProtectedDestination(string text)=>IPAddress.TryParse(text??"",out var ip)&&ProtectedDestination(ip);
  // Mapped IPv4 and the well-known /96 have a fixed embedded layout. Local-use NAT64 does not.
  public static AddressKind? EmbeddedIpv4Kind(IPAddress ip) {
   if(Classify(ip) is not (AddressKind.Ipv4Mapped or AddressKind.Nat64))return null;
   var bytes=ip.GetAddressBytes();return Classify(new IPAddress(bytes.AsSpan(12,4)));
  }
  public static bool ProviderAddress(string text)=>IPAddress.TryParse(text??"",out var ip)&&ProviderAddress(ip);
  // Diagnostic sockets retain the stricter pre-existing exclusion of the whole 2001::/23 protocol block.
  public static bool DiagnosticDestination(IPAddress ip)=>ProviderAddress(ip)&&
   !(ip.AddressFamily==AddressFamily.InterNetworkV6&&Within(ip.GetAddressBytes(),ProtocolV6,23));
  static readonly byte[] ProtocolV6=IPAddress.Parse("2001::").GetAddressBytes();
  // This reason code identifies local/unsafe/fake-IP destinations (incl. RFC 2544 198.18.0.0/15 used by TUN fake-IP clients).
  public static bool BogusProtectedAnswer(IPAddress ip)=>Classify(ip) is AddressKind.ThisNetwork or AddressKind.Unspecified or AddressKind.Loopback or AddressKind.Private or AddressKind.Shared or AddressKind.LinkLocal or AddressKind.Multicast or AddressKind.Reserved or AddressKind.SiteLocal or AddressKind.LimitedBroadcast or AddressKind.Benchmark;
  static bool Within(byte[] addr,byte[] net,int bits) {
   if(addr.Length!=net.Length)return false;
   for(int i=0;i<bits/8;i++)if(addr[i]!=net[i])return false;
   int rest=bits%8;if(rest==0)return true;int mask=(0xff<<(8-rest))&0xff;
   return (addr[bits/8]&mask)==(net[bits/8]&mask);
  }
 }
 public static class AnswerSanity {
  public const string Code="BOGUS_ANSWER";
  public static bool IsBogus(IPAddress ip)=>AddressPolicy.BogusProtectedAnswer(ip);
  public static bool IsBogus(string text)=>IPAddress.TryParse(text??"",out var ip)&&IsBogus(ip);
 }
}
