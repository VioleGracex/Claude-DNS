using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  static async Task RunB2CorrectiveContracts(Action<bool,string> Assert) {
   var configured=new CandidateDrainTransport();
   await Program.CheckCandidate("8.8.8.8","https://configured.fixture.invalid/custom-query",transport:configured,tlsProbe:(_,__,___)=>Task.FromResult("TLS_OK_HTTP_200"));
   Assert(configured.ObservedTemplate=="https://configured.fixture.invalid/custom-query"&&configured.Queries==(Program.Hosts.Length+1)*2,"B2 actual candidate binds configured template to every host A/AAAA query");
   var controlFailure=await Program.CheckCandidate("8.8.8.8","https://configured.fixture.invalid/custom-query",transport:new CandidateDrainTransport{FailControl=true},tlsProbe:(_,__,___)=>Task.FromResult("TLS_OK_HTTP_200"));
   Assert(controlFailure.DohValidated&&controlFailure.Probes.Any(p=>p.Host=="www.microsoft.com"&&p.Code=="DNS_TIMEOUT"),"a control DNS error remains observable without vetoing validated service targets");
   using(var live=new LiveTransport()) {
    var wall=await Benchmark.RunAsync(Array.Empty<ProfileSpec>(),new BenchOptions(),live,synthetic:true);
    var reported=await Benchmark.RunAsync(Array.Empty<ProfileSpec>(),new BenchOptions(),new CandidateDrainTransport(),synthetic:true);
    Assert(wall.MetricKind=="caller-wall-v1"&&reported.MetricKind=="transport-reported-v1"&&new BenchRun().MetricKind==null,"B2 benchmark stamps current metric semantics while historical missing field remains distinct");
   }
   int dispatchStarts=NetworkLifetime.Started,dispatchDrains=NetworkLifetime.Drained;
   bool preDispatch=false;
   bool dispatchEntered=false;
   try{await NetworkLifetime.Run<string>("drain-fixture",new{Delay=30000},5000,CancellationToken.None,()=>{dispatchEntered=true;return Task.Delay(5100);});}
   catch(NetworkAdmissionTimeoutException){preDispatch=true;}
   Assert(dispatchEntered&&preDispatch&&NetworkLifetime.Started==dispatchStarts+1&&NetworkLifetime.Drained==dispatchDrains+1&&NetworkLifetime.Active==0,"B2 spawned pre-dispatch deadline is admission timeout and exact child drained at return");
   var options=new HealthOptions{Targets=new[]{"a.example.test","b.example.test"}};
   foreach(bool mixed in new[]{false,true}) {
    var probe=HealthyProbe(options);probe.Prov.Incomplete=true;
    if(!mixed)probe.Prov.Validated=Array.Empty<string>();
    var monitor=new HealthMonitor(probe,options);
    for(int repeat=0;repeat<2;repeat++) {
     var report=await monitor.CheckAsync(HealthTrigger.Manual,CancellationToken.None);
     Assert(report.Kind==HealthKind.Unknown&&report.Detail=="NETWORK_ADMISSION_TIMEOUT"&&!report.CanFix&&probe.SystemCalls==0,"B2 health incomplete "+(mixed?"mixed-valid":"none-valid")+" remains Unknown without resolver mismatch/drift "+repeat);
    }
   }
   var light=HealthyProbe(options);light.JournalText="{\"Phase\":\"Active\",\"Servers\":[\"8.8.8.8\"],\"Template\":\"https://fixture.invalid/dns-query\"}";light.Prov.Incomplete=true;light.Prov.Validated=Array.Empty<string>();
   var lightReport=await new HealthMonitor(light,options).CheckAsync(HealthTrigger.Light,CancellationToken.None);
   Assert(lightReport.Kind==HealthKind.Unknown&&lightReport.Detail=="NETWORK_ADMISSION_TIMEOUT"&&!lightReport.CanFix,"B2 light health unstarted checks remain Unknown");

   const string template="https://fixture.invalid/dns-query";
   foreach(bool valid in new[]{true,false}) {
    var bootstrap=new FakeBootstrapNet{SysIps=valid?new[]{"8.8.8.8"}:Array.Empty<string>(),Cross=new[]{new CrossResult{Code="NETWORK_ADMISSION_TIMEOUT",Addresses=Array.Empty<string>()}}};
    if(valid){bootstrap.TlsOk.Add("8.8.8.8");bootstrap.DohOk.Add("8.8.8.8");}
    bool timeout=false;string[] pins=Array.Empty<string>();
    try{pins=await Bootstrap.PinnedAsync(template,default,bootstrap);}catch(BootstrapTimeoutException){timeout=true;}
    Assert(valid?pins.SequenceEqual(new[]{"8.8.8.8"})&&!timeout:timeout,"B2 bootstrap admission partial "+(valid?"retains validated pins":"is timeout rather than definitive no address"));
   }

   // The same cache key is retried while admission is saturated: a new result proves
   // neither cancellation nor admission refusal poisoned the Lazy for subsequent callers.
   using(var transport=new LiveTransport())using(var blockers=new CancellationTokenSource()) {
    var p=new ProfileSpec{Id="cache-retry",Template=template};
    using var cancelled=new CancellationTokenSource();cancelled.Cancel();
    var initial=await transport.AnswerTlsAsync(p,"8.8.8.8","cache.fixture.invalid",100,cancelled.Token);
    Assert(initial.Error=="CANCELLED","B2 answer cache records initial cancelled attempt");
    var holds=Enumerable.Range(0,4).Select(async _=>{try{await NetworkLifetime.Run<string>("drain-fixture",new{Delay=30000},15000,blockers.Token);}catch(OperationCanceledException){}}).ToArray();
    try {
     var timer=Stopwatch.StartNew();while(NetworkLifetime.Active<4&&timer.ElapsedMilliseconds<5000)await Task.Delay(10);
     Assert(NetworkLifetime.Active==4,"B2 cache retry fixture saturates actual helper admission");
     int before=NetworkLifetime.Started;
     var queued=await transport.QueryAsync(p,"8.8.8.8","cache.fixture.invalid",1,80,CancellationToken.None);
     Assert(queued.Code=="NETWORK_ADMISSION_TIMEOUT"&&queued.OneShot&&queued.CallerWallMilliseconds==queued.Milliseconds&&queued.NetworkMilliseconds==-1&&NetworkLifetime.Started==before,"B2 unstarted query reports caller wall and unknown network interval");
     var retry=await transport.AnswerTlsAsync(p,"8.8.8.8","cache.fixture.invalid",80,CancellationToken.None);
     Assert(retry.Error=="NETWORK_ADMISSION_TIMEOUT"&&NetworkLifetime.Started==before,"B2 answer cache removes cancelled Lazy and retries admission without dispatch");
     var third=await transport.AnswerTlsAsync(p,"8.8.8.8","cache.fixture.invalid",80,cancelled.Token);
     Assert(third.Error=="CANCELLED"&&NetworkLifetime.Started==before,"B2 answer cache removes admission-refused Lazy for next caller");
    }finally{blockers.Cancel();await Task.WhenAll(holds);}
   }
   Assert(NetworkLifetime.Active==0&&NetworkLifetime.Started==NetworkLifetime.Drained,"B2 cache retry fixture externally drained");

   Exception uiFailure=null;
   var ui=new Thread(()=>{
    bool english=L.En;
    try {
     foreach(bool en in new[]{false,true}) {
      L.En=en;using var form=new MainForm(true);form.Show();Application.DoEvents();form.ApplyLanguage(en);
      var spec=form.PrecisionProfileForTest;
      BenchRun Run(int age,long ms,string kind)=>new BenchRun{MetricKind=kind,StartedUtc=DateTime.UtcNow.AddMinutes(-age).ToString("o"),Results=new[]{new ProfileResult{Id=spec.Id,Template=spec.Template,Final=true,Attempts=5,Successes=5,SampleCount=5,WorstMs=ms,MedianMs=ms,P95Ms=ms,DomainsOk=true,Verdict="Good"}}};
      var legacy=Run(5,1,null);var reported=Run(4,2,"transport-reported-v1");var prior=Run(3,100,"caller-wall-v1");var current=Run(1,80,"caller-wall-v1");
      form.PrecisionMetricsForTest(current);var trend=form.PrecisionTrendForTest(new[]{legacy,reported,prior,current});
      Assert(trend.SequenceEqual(new long[]{100,80})&&form.Stage01TelemetryForTest.HasTrend&&form.Stage01TelemetryForTest.PrevMedianMs==100&&form.Stage01TelemetryForTest.TrendPct==-20,"B2 metric history compares only matching caller-wall semantics "+en);
      form.PrecisionTrendForTest(new[]{legacy,reported,current});
      Assert(!form.Stage01TelemetryForTest.HasTrend,"B2 metric history cannot invent speedup across historical/network and wall samples "+en);
      form.PrecisionMetricsForTest(legacy);trend=form.PrecisionTrendForTest(new[]{legacy,reported,prior,current});
      Assert(trend.SequenceEqual(new long[]{1}),"B2 legacy metric history remains isolated and readable "+en);
      var incomplete=Run(1,-1,"caller-wall-v1");incomplete.Results[0].Successes=0;incomplete.Results[0].Truncated=true;incomplete.Results[0].DomainsOk=false;incomplete.Results[0].Verdict="Partial";incomplete.Results[0].Domains=new[]{new DomainResult{Host=Program.Target,Error="NETWORK_ADMISSION_TIMEOUT"}};
      Assert(form.PrecisionMetricsForTest(incomplete).Contains(en?"check queue busy":"очередь проверок занята"),"B2 incomplete admission reason appears on actual profile card "+en);
      Assert(L.T("Замер неполный: часть проверок не завершена. Попробуйте ещё раз.")==(en?"Measurement incomplete: some checks did not finish. Try again.":"Замер неполный: часть проверок не завершена. Попробуйте ещё раз."),"B2 incomplete summary translation "+en);
     }
    }catch(Exception e){uiFailure=e;}finally{L.En=english;}
   });
   ui.SetApartmentState(ApartmentState.STA);ui.Start();await Task.Run(()=>ui.Join());if(uiFailure!=null)throw new Exception("B2 corrective UI fixture",uiFailure);
  }
 }
}
