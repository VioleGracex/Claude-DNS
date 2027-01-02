using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  // Explicit fixture entry point. The server/trust fixture is confined to the disposable guest.
  internal static async Task<int> RunTransportComparison(string url) {
   var endpoint=new Uri(url);
   if(endpoint.Scheme!="https"||endpoint.Host!="localhost"||endpoint.Port!=18443||endpoint.AbsolutePath!="/dns-query")throw new ArgumentException("CONTROLLED_LOOPBACK_ENDPOINT_REQUIRED");
   using var session=new LiveTransport();
   var rows=new System.Collections.Generic.List<object>();
   for(int pair=0;pair<10;pair++) {
    foreach(bool helper in pair%2==0?new[]{true,false}:new[]{false,true}) {
     string mode=helper?"oneshot":"session";
     var profile=new ProfileSpec{Id="controlled-"+mode,Template=url+"?mode="+mode,Servers=new[]{"127.0.0.1"}};
     int started=NetworkLifetime.Started,drained=NetworkLifetime.Drained;
     using var current=Process.GetCurrentProcess();current.Refresh();long privateBefore=current.PrivateMemorySize64;TimeSpan cpuBefore=current.TotalProcessorTime;
     var wall=Stopwatch.StartNew();
     var reply=helper?await NetworkLifetime.Run<Reply>("query",new{Profile=profile,Server="127.0.0.1",Host=Program.Target,Type=1,TimeoutMs=5000},5000):await session.QueryAsync(profile,"127.0.0.1",Program.Target,1,5000,CancellationToken.None);
     wall.Stop();current.Refresh();
     if(reply.Code!="DNS_OK"||reply.Addresses==null||!reply.Addresses.SequenceEqual(new[]{"8.8.8.8"}))throw new Exception("CONTROLLED_QUERY_FAILED "+mode+" "+reply.Code);
     int childStarts=NetworkLifetime.Started-started,childDrains=NetworkLifetime.Drained-drained;
     if(childStarts!=(helper?1:0)||childDrains!=childStarts||NetworkLifetime.Active!=0)throw new Exception("CONTROLLED_OWNER_NOT_TERMINAL");
     var row=new{Pair=pair,Order=pair%2==0?"AB":"BA",Mode=mode,Code=reply.Code,CallerWallMs=wall.Elapsed.TotalMilliseconds,NetworkMs=reply.NetworkMilliseconds,ChildStarts=childStarts,ChildDrains=childDrains,ParentPrivateBytes=current.PrivateMemorySize64,ParentPrivateDeltaBytes=current.PrivateMemorySize64-privateBefore,ParentCpuDeltaMs=(current.TotalProcessorTime-cpuBefore).TotalMilliseconds,ChildPeakPrivateBytes=(long?)null};
     rows.Add(row);Console.WriteLine("B202_TRANSPORT_SAMPLE "+JsonSerializer.Serialize(row));
    }
   }
   using var handler=new HttpClientHandler{UseProxy=false};using var client=new HttpClient(handler);
   string stats=await client.GetStringAsync(new Uri(endpoint,"/stats"));
   using var parsed=JsonDocument.Parse(stats);var root=parsed.RootElement;
   var one=root.GetProperty("oneshot");var pooled=root.GetProperty("session");
   if(one.GetProperty("requests").GetInt32()!=10||one.GetProperty("connections").GetInt32()!=10||pooled.GetProperty("requests").GetInt32()!=10||pooled.GetProperty("connections").GetInt32()!=1)throw new Exception("CONTROLLED_CONNECTION_COUNTS "+stats);
   Console.WriteLine("B202_TRANSPORT_ENDPOINT "+stats);
   Console.WriteLine("B202_TRANSPORT_COMPARISON_PASS 20 requests; 10 AB/BA pairs; helper10 connections vs session1; native adapter NOT IMPLEMENTED/NOT VERIFIED; child peak resources NOT MEASURED; exploratory fixture, no population p95/native speedup claim");
   return 0;
  }
 }
}
