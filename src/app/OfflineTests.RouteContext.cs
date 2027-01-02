using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Net.NetworkInformation;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  internal static int RunRouteContextContracts() {
   int checks=0;
   void Assert(bool ok,string name){if(!ok)throw new Exception("B203_FAIL "+name);checks++;Console.WriteLine("PASS "+name);}
   EvidenceContext.NicView Nic(string id,int index,string address)=>new(id,NetworkInterfaceType.Ethernet,true,index,new[]{address},new[]{"192.168.0.1"},new[]{"192.168.0.1"},true,new[]{"192.168.0.1"});
   var primary=Nic("primary",5,"192.168.0.10");var provider=Nic("provider",11,"192.168.0.40");var target=Nic("target",17,"192.168.0.50");
   string[] pins={"8.8.8.8"};string[] targets={"8.8.8.8","1.1.1.1"};
   RouteContext Snapshot(EvidenceContext.NicView p,EvidenceContext.NicView t,IEnumerable<string> destinations,bool splitTarget=false,int secondaryIndex=11)=>
    RouteContext.Project(new[]{primary,p,t},5,destinations,ip=>new RouteContext.SelectedRoute(ip.ToString()=="1.1.1.1"&&splitTarget?17:secondaryIndex,ip.ToString()=="1.1.1.1"&&splitTarget?t:p));
   var before=Snapshot(provider,target,pins);
   Assert(before?.Hash!=null,"known provider route produces snapshot");
   foreach(var changed in new[]{provider with{Addresses=new[]{"192.168.0.99"}},provider with{Dns=new[]{"1.1.1.1"}},provider with{DhcpServers=new[]{"192.168.0.254"}},provider with{Id="replacement-provider"},provider with{Gateways=new[]{"192.168.0.254"}}})
    Assert(Snapshot(changed,target,pins)?.Hash!=before.Hash,"selected secondary identity change invalidates preview "+checks);
   bool unrelated=true;for(int n=0;n<20;n++)if(Snapshot(provider,target with{Up=n%2==0,Addresses=new[]{"192.168.0."+(60+n)}},pins)?.Hash!=before.Hash)unrelated=false;
   Assert(unrelated,"twenty genuinely unrelated secondary churn snapshots preserve route digest");
   var split=Snapshot(provider,target,targets,true);
   Assert(split?.Hash!=null&&split.Hash!=before.Hash,"target destinations are bound separately from provider pins");
   Assert(Snapshot(provider,target with{Addresses=new[]{"192.168.0.99"}},targets,true)?.Hash!=split.Hash,"target-only secondary same-gateway identity change invalidates preview");
   Assert(RouteContext.Project(new[]{primary,provider,target},5,targets,ip=>new RouteContext.SelectedRoute(ip.ToString()=="1.1.1.1"?5:11,ip.ToString()=="1.1.1.1"?primary:provider))?.Hash!=split.Hash,"target route move invalidates while provider/primary remain unchanged");
   var dual=Snapshot(provider,target,new[]{"8.8.8.8","2001:4860:4860::8888"},secondaryIndex:77);
   Assert(dual?.Routes.Length==2&&dual.Routes.All(r=>r.Contains("@77:")),"family-specific interface index may alias a captured NIC with another IPv4 index");
   Assert(Snapshot(provider,target,new[]{"2001:4860:4860::8888"},secondaryIndex:77)?.Hash!=null,"IPv6-only destination projection can be known without claiming application readiness");
   Assert(Snapshot(provider,target,targets.Reverse(),true)?.Hash==split.Hash&&Snapshot(provider,target,targets.Concat(targets),true)?.Hash==split.Hash,"destination order and duplicates do not change binding");
   Assert(Snapshot(provider,target,new[]{"2001:4860:4860:0:0:0:0:8888"})?.Hash==Snapshot(provider,target,new[]{"2001:4860:4860::8888"})?.Hash,"equivalent IPv6 text normalizes before hashing");
   Assert(RouteContext.Project(new[]{primary},5,pins,_=>null)==null&&RouteContext.Project(new[]{primary},5,pins,_=>new RouteContext.SelectedRoute(-1,primary))==null,"valid destination with failed route API remains Unknown");
   Assert(RouteContext.Project(new[]{primary},5,pins,_=>new RouteContext.SelectedRoute(5,null))==null&&RouteContext.Project(new[]{primary},5,pins,_=>new RouteContext.SelectedRoute(5,provider))==null,"missing or foreign snapshot interface is Unknown");
   Assert(Snapshot(provider with{Up=false},target,pins)==null,"down selected interface cannot produce a usable route hash");
   Assert(Snapshot(provider,target,Array.Empty<string>())==null&&Snapshot(provider,target,new[]{"not-an-ip"})==null,"empty or invalid destination set is Unknown");
   Assert(RouteContext.CanonicalAddresses(Enumerable.Range(1,129).Select(i=>"8.8.0."+i))==null,"oversized route set refuses rather than truncates");
   Candidate CandidateRow(string server,string address)=>new Candidate{Server=server,DohValidated=true,TargetAnswers=new Dictionary<string,string[]>{{"fixture.test",new[]{address}}}};
   var selected=CandidateRow("8.8.8.8","1.1.1.1");var other=CandidateRow("9.9.9.9","4.4.4.4");
   var bound=LiveAssistedBackend.PreparedRouteDestinations(pins,new[]{selected,other});
   Assert(bound.SequenceEqual(new[]{"1.1.1.1","8.8.8.8"}),"only selected validated provider target observations enter immutable preparation");
   selected.DohTlsV6="Not tested";selected.TargetAAAA=new[]{"2001:4860:4860::8888"};
   Assert(!LiveAssistedBackend.PreparedRouteDestinations(pins,new[]{selected}).Contains(selected.TargetAAAA[0]),"unvalidated optional IPv6 is not promoted to a verified route binding");
   selected.DohTlsV6="TLS_OK_HTTP_200";
   Assert(LiveAssistedBackend.PreparedRouteDestinations(pins,new[]{selected}).Contains(selected.TargetAAAA[0]),"explicitly validated first IPv6 destination is bound");
   bool refused=false;try{LiveAssistedBackend.PreparedRouteDestinations(pins,new[]{CandidateRow("8.8.8.8","10.0.0.1")});}catch(FormatException){refused=true;}
   Assert(refused,"nonpublic target metadata cannot authorize route preview");
   refused=false;try{LiveAssistedBackend.PreparedRouteDestinations(pins,Array.Empty<Candidate>());}catch(FormatException){refused=true;}
   Assert(refused,"missing selected target observation refuses preparation");
   Console.WriteLine("B203_ROUTE_AVAILABLE_PASS "+checks+"; native split/churn/next-hop qualification NOT VERIFIED");return 0;
  }
 }
}
