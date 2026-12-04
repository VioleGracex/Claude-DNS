using System;
using System.Net;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  static void RunAddressContracts() {
   foreach(var (text,kind) in new[]{
    ("invalid",AddressKind.Invalid),("0.0.0.0",AddressKind.Unspecified),("0.1.2.3",AddressKind.ThisNetwork),
    ("10.0.0.1",AddressKind.Private),("100.64.0.1",AddressKind.Shared),("127.0.0.1",AddressKind.Loopback),("169.254.1.1",AddressKind.LinkLocal),
    ("192.0.0.9",AddressKind.PcpAnycast),("192.0.0.10",AddressKind.TurnAnycast),("192.0.0.1",AddressKind.ServiceContinuity),("192.0.0.170",AddressKind.Nat64Discovery),("192.0.0.171",AddressKind.Nat64Discovery),("192.0.0.8",AddressKind.Dummy),("192.0.2.1",AddressKind.Documentation),
    ("192.31.196.1",AddressKind.As112),("192.52.193.1",AddressKind.AmT),("192.88.99.1",AddressKind.DeprecatedRelay),("192.88.99.2",AddressKind.Relay6a44),("192.175.48.1",AddressKind.As112),
    ("198.18.0.1",AddressKind.Benchmark),("198.51.100.1",AddressKind.Documentation),("203.0.113.1",AddressKind.Documentation),
    ("224.0.0.1",AddressKind.Multicast),("255.255.255.255",AddressKind.LimitedBroadcast),
    ("::",AddressKind.Unspecified),("::1",AddressKind.Loopback),("::10.0.0.1",AddressKind.Ipv4Compatible),
    ("::ffff:8.8.8.8",AddressKind.Ipv4Mapped),("::ffff:127.0.0.1",AddressKind.Ipv4Mapped),
    ("64:ff9b::808:808",AddressKind.Nat64),("64:ff9b:1::1",AddressKind.Nat64Local),("64:ff9b:2::1",AddressKind.Reserved),
    ("100::1",AddressKind.Discard),("100:0:0:1::1",AddressKind.Dummy),("2001::1",AddressKind.Teredo),
    ("2001:1::1",AddressKind.PcpAnycast),("2001:1::2",AddressKind.TurnAnycast),("2001:1::3",AddressKind.DnsSdAnycast),("2001:2::1",AddressKind.Benchmark),("2001:3::1",AddressKind.AmT),("2001:4:112::1",AddressKind.As112),
    ("2001:10::1",AddressKind.Orchid),("2001:20::1",AddressKind.Orchid),("2001:30::1",AddressKind.DroneIdentifier),
    ("2001:db8::1",AddressKind.Documentation),("2002::1",AddressKind.SixToFour),("2620:4f:8000::1",AddressKind.As112),
    ("3fff::1",AddressKind.Documentation),("5f00::1",AddressKind.SegmentRouting),("fc00::1",AddressKind.Private),
    ("fe80::1",AddressKind.LinkLocal),("fec0::1",AddressKind.SiteLocal),("ff02::1",AddressKind.Multicast)
   })Check(AddressPolicy.Classify(text)==kind,"address classification "+text+" = "+kind);
   foreach(string text in new[]{"198.51.99.255","198.51.101.0","198.50.100.1","198.52.100.1","100.63.255.255","100.128.0.0","172.15.255.255","172.32.0.0","2001:200::1","2001:4860::8888","3ffe::1","3fff:1000::1"})
    Check(Program.PublicIp(text)&&ScenarioDestination.Public(IPAddress.Parse(text)),"address public boundaries "+text);
   foreach(string text in new[]{"198.51.100.0","198.51.100.255","192.52.193.1","2001:3::1","2001:10::1","2001:20::1","2001:30::1","3fff:fff:ffff:ffff:ffff:ffff:ffff:ffff","5f00::1","64:ff9b::808:808","64:ff9b::a00:1","64:ff9b:1::1","::ffff:8.8.8.8","::ffff:127.0.0.1"})
    Check(!Program.PublicIp(text)&&!ScenarioDestination.Public(IPAddress.Parse(text)),"address unsupported pin/destination "+text);
   Check(Program.PublicIp("2001:4:112::1")&&!ScenarioDestination.Public(IPAddress.Parse("2001:4:112::1")),"address role policy retains stricter diagnostic protocol exclusion");
   Check(!AnswerSanity.IsBogus("198.51.100.1")&&!AnswerSanity.IsBogus("2001:20::1")&&AnswerSanity.IsBogus("10.1.2.3"),"address unsupported special-use and local poison keep distinct reasons");
   Check(AddressPolicy.EmbeddedIpv4Kind(IPAddress.Parse("::ffff:127.0.0.1"))==AddressKind.Loopback&&AddressPolicy.EmbeddedIpv4Kind(IPAddress.Parse("::ffff:8.8.8.8"))==AddressKind.GlobalUnicast&&AddressPolicy.EmbeddedIpv4Kind(IPAddress.Parse("64:ff9b::a00:1"))==AddressKind.Private&&AddressPolicy.EmbeddedIpv4Kind(IPAddress.Parse("64:ff9b::808:808"))==AddressKind.GlobalUnicast&&AddressPolicy.EmbeddedIpv4Kind(IPAddress.Parse("64:ff9b:1::1"))==null,"address fixed embedded layouts classified without granting translated destinations");
   foreach(string text in new[]{"2606:4700::1111%1","fe80::1%1"})Check(!AddressPolicy.ProviderAddress(text)&&!AddressPolicy.ProtectedDestination(text)&&!ScenarioDestination.Public(IPAddress.Parse(text)),"address scoped IPv6 never authorizes sockets "+text);
   Check(!AddressPolicy.ProviderAddress((IPAddress)null)&&!AddressPolicy.DiagnosticDestination(null)&&!AnswerSanity.IsBogus((IPAddress)null),"address missing input never authorizes a destination or proves poisoning");
  }
 }
}
