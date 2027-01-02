using System;
using System.Collections.Generic;
using System.Linq;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  static void RunWireLengthContracts() {
   string h=Program.Target;
   Check(Wire.Parse(Answer(h,1,new byte[4]),h,1,1234).Code=="DNS_OK","wire compiled A four octets accepted");
   Check(Wire.Parse(Answer(h,28,new byte[16]),h,28,1234).Code=="DNS_OK","wire compiled AAAA sixteen octets accepted");
   foreach(int type in new[]{1,28})foreach(int length in type==1?new[]{0,1,3,5,16}:new[]{0,1,4,15,17,32})foreach(int section in new[]{6,8,10}) {
    var b=Answer(h,type,new byte[length]);b[7]=0;b[section+1]=1;
    Reject(()=>Wire.Parse(b,h,type,1234),"wire compiled address length "+type+"/"+length+" section "+section);
   }
   Check(true,"B2-01 compiled address RR lengths");
  }
  static void RunWireBoundsContracts() {
   RunWireLengthContracts();
   string h=Program.Target;
   byte[] valid=Answer(h,1,new byte[]{8,8,8,8});
   for(int n=0;n<valid.Length;n++){var shortPacket=valid.Take(n).ToArray();Reject(()=>Wire.Parse(shortPacket,h,1,1234),"wire every truncated prefix "+n);}
   Reject(()=>Wire.Parse(valid.Concat(new byte[]{0}).ToArray(),h,1,1234),"wire trailing bytes");
   Reject(()=>Wire.Parse(new byte[65536],h,1,1234),"wire message limit");
   var many=(byte[])valid.Clone();many[6]=1;many[7]=1;Reject(()=>Wire.Parse(many,h,1,1234),"wire RR count budget");
   foreach(int flag in new[]{2,8,16,32,64}){var b=(byte[])valid.Clone();b[2]|=(byte)flag;Reject(()=>Wire.Parse(b,h,1,1234),"wire TC/opcode "+flag);}
   var reserved=(byte[])valid.Clone();reserved[3]|=64;Reject(()=>Wire.Parse(reserved,h,1,1234),"wire reserved header bit");
   foreach(int section in new[]{8,10}) {
    var b=(byte[])valid.Clone();b[section+1]=1;Reject(()=>Wire.Parse(b,h,1,1234),"wire missing counted section "+section);
    var full=b.ToList();AppendARr(full,"unrelated.example","1.1.1.1");
    Check(Wire.Parse(full.ToArray(),h,1,1234).Code=="DNS_OK","wire complete section "+section);
    Reject(()=>Wire.Parse(full.Take(full.Count-1).ToArray(),h,1,1234),"wire malformed section "+section);
   }
   // RFC1035 mailbox RNAME may have a dot within one label; RFC2181 labels are octets.
   var soa=valid.ToList();soa[9]=1;AppendName(soa,"example");soa.AddRange(new byte[]{0,6,0,1,0,0,0,60});
   var data=new List<byte>();AppendName(data,"ns.example");data.Add(9);data.AddRange(System.Text.Encoding.ASCII.GetBytes("admin.dns"));AppendName(data,"example");data.AddRange(new byte[20]);
   soa.Add((byte)(data.Count>>8));soa.Add((byte)data.Count);soa.AddRange(data);
   Check(Wire.Parse(soa.ToArray(),h,1,1234).Code=="DNS_OK","wire valid authority SOA dotted mailbox preserves positive answer");
   var nd=Wire.Query(h,1,1234).ToList();nd[2]=129;nd[3]=128;nd[9]=1;nd.AddRange(soa.Skip(valid.Length));
   Check(Wire.Parse(nd.ToArray(),h,1,1234).Code=="DNS_NODATA","wire valid authority SOA dotted mailbox preserves NODATA");
   var escaped=new byte[]{1,0,1,46,1,92,1,255,0};var namePacket=new byte[12].Concat(escaped).ToArray();int pos=12;
   Check(Wire.ReadName(namePacket,ref pos,namePacket.Length)=="\\000.\\046.\\092.\\255","wire binary labels escaped without label-boundary confusion");
   var cname=MakePacket(h,1234,b=>{AppendCnameRr(b,h,"one.example");AppendCnameRr(b,h,"two.example");AppendARr(b,"one.example","8.8.8.8");},3);
   Reject(()=>Wire.Parse(cname,h,1,1234),"wire ambiguous CNAME rejected");
   var coexist=MakePacket(h,1234,b=>{AppendCnameRr(b,h,"one.example");AppendARr(b,h,"8.8.8.8");AppendARr(b,"one.example","1.1.1.1");},3);
   Check(Wire.Parse(coexist,h,1,1234).Code=="DNS_NODATA","wire CNAME/data conflict never success");
   var q=Wire.Query(h,1,1234);int ttl=q.Length+6;
   foreach(uint value in new uint[]{0,1,0x7fffffff,0x80000000,0xffffffff}) {
    var b=(byte[])valid.Clone();for(int i=0;i<4;i++)b[ttl+i]=(byte)(value>>(24-8*i));
    Check(Wire.Parse(b,h,1,1234).TtlSeconds==((value&0x80000000)!=0?0:value),"wire effective TTL "+value);
   }
   var chain=MakePacket(h,1234,b=>{AppendCnameRr(b,h,"one.example");AppendARr(b,"one.example","8.8.8.8");},2);
   int chainTtl=Wire.Query(h,1,1234).Length+EncodeName(h).Length+4;
   chain[chainTtl+3]=10;
   Check(Wire.Parse(chain,h,1,1234).TtlSeconds==10,"wire CNAME dependency minimum TTL");
   chain[chainTtl]=128;
   Check(Wire.Parse(chain,h,1,1234).TtlSeconds==0,"wire CNAME high-bit TTL is zero");
   var nx=(byte[])valid.Clone();nx[3]=(byte)((nx[3]&0xf0)|3);Check(Wire.Parse(nx,h,1,1234).Addresses.Length==0,"wire negative response does not publish addresses");
   var forward=(byte[])valid.Clone();forward[12]=0xc0;forward[13]=(byte)q.Length;Reject(()=>Wire.Parse(forward,h,1,1234),"wire forward compression rejected");
   var huge=valid.ToList();huge[7]=2;string longName=string.Join(".",Enumerable.Repeat(new string('a',63),4));AppendARr(huge,longName,"1.1.1.1");Reject(()=>Wire.Parse(huge.ToArray(),h,1,1234),"wire expanded name over255");
   var opaque=valid.ToList();opaque[11]=1;opaque.AddRange(new byte[]{0,0,41,4,208,0,0,0,0,0,0});
   Check(Wire.Parse(opaque.ToArray(),h,1,1234).Code=="DNS_OK","wire bounded EDNS metadata accepted");
   var ext=opaque.ToArray();ext[valid.Length+5]=1;Reject(()=>Wire.Parse(ext,h,1,1234),"wire unsupported extended rcode never success");
   var optShort=opaque.ToArray();optShort[optShort.Length-1]=1;Reject(()=>Wire.Parse(optShort,h,1,1234),"wire OPT truncated options");
   int rr=q.Length;var badAddress=(byte[])valid.Clone();badAddress[rr+11]=3;Reject(()=>Wire.Parse(badAddress,h,1,1234),"wire wrong address RDLENGTH");
   string modernHost=ScenarioProbes.Hosts[0];
   var modern=ModernPacket(modernHost,65,new byte[]{0,1,0});
   Reject(()=>ScenarioDns.Parse(modern.Concat(new byte[]{0}).ToArray(),modernHost,65),"modern trailing bytes");
   foreach(int section in new[]{8,10}){var b=(byte[])modern.Clone();b[section+1]=1;Reject(()=>ScenarioDns.Parse(b,modernHost,65),"modern missing counted section "+section);}
   var modernMany=(byte[])modern.Clone();modernMany[6]=1;modernMany[7]=1;Reject(()=>ScenarioDns.Parse(modernMany,modernHost,65),"modern RR count budget");
   var observation=ScenarioDns.Parse(modern,modernHost,65).Records.Single();Check(observation.Usability=="UNKNOWN"&&observation.TtlSeconds==60,"modern metadata never service success and TTL observed");
   var unsupported=ScenarioDns.ParseRecord(modernHost,Svc((0,new byte[]{0,5}),(5,new byte[]{0,0})));Check(!unsupported.Compatible&&unsupported.Usability=="UNKNOWN","modern mandatory unsupported stays Unknown");
  }
 }
}
