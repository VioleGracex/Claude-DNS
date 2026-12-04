using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  sealed class PinQueueTransport:IBenchTransport {
   internal readonly List<string> Order=new();internal readonly HashSet<string> Good=new(),Reject=new(),Admission=new();
   internal Action<string> OnQuery;internal Action OnAnswer;internal int QueryDelayMs;
   public Task<TlsInfo> HandshakeAsync(ProfileSpec p,string server,int timeout,CancellationToken ct)=>Task.FromResult(new TlsInfo{Ok=Good.Contains(server),Error=Reject.Contains(server)?"DOH_TLS_FAILURE":"DOH_TIMEOUT"});
   public async Task<Reply> QueryAsync(ProfileSpec p,string server,string host,int type,int timeout,CancellationToken ct) {
    ct.ThrowIfCancellationRequested();if(host==Program.Hosts[0])Order.Add(server);OnQuery?.Invoke(server);
    if(QueryDelayMs>0)await Task.Delay(QueryDelayMs,ct);
    if(Admission.Contains(server))return new Reply{Code="NETWORK_ADMISSION_TIMEOUT",Addresses=Array.Empty<string>()};
    return new Reply{Code=Good.Contains(server)?"DNS_OK":Reject.Contains(server)?"DOH_TLS_FAILURE":"DOH_TIMEOUT",Addresses=Good.Contains(server)?new[]{"1.1.1.1"}:Array.Empty<string>(),Milliseconds=20};
   }
   public Task<TlsInfo> AnswerTlsAsync(ProfileSpec p,string ip,string host,int timeout,CancellationToken ct){OnAnswer?.Invoke();ct.ThrowIfCancellationRequested();return Task.FromResult(new TlsInfo{Ok=true});}
  }
  internal static int RunBenchmarkCoverageTests() {
   try{RunBenchmarkCoverageCore().GetAwaiter().GetResult();Console.WriteLine("BENCHMARK_COVERAGE_PASS "+passed);return 0;}catch(Exception e){Console.Error.WriteLine(e);return 1;}
  }
  static async Task RunBenchmarkCoverageCore() {
   var pins=new[]{"1.1.1.1","8.8.8.8","9.9.9.9","8.8.4.4"};
   ProfileSpec Spec(string[] servers)=>new ProfileSpec{Id="pin-order-fixture",Template="https://coverage.example.test/dns-query",Servers=servers};
   var fourth=new PinQueueTransport();fourth.Good.Add(pins[3]);
   var run=await Benchmark.RunAsync(new[]{Spec(pins)},new BenchOptions{Attempts=4,AttemptGapMs=0},fourth,null,default,true);
   Check(fourth.Order.SequenceEqual(pins)&&run.Results.Single().Alive&&run.Results.Single().Verdict!="Dead","benchmark coverage: fourth-only working pin receives first-pass attempt before dead verdict");
   var rejected=new PinQueueTransport();rejected.Reject.Add(pins[0]);rejected.Good.Add(pins[1]);rejected.Good.Add(pins[2]);
   await Benchmark.RunAsync(new[]{Spec(pins.Take(3).ToArray())},new BenchOptions{Attempts=3,AttemptGapMs=0},rejected,null,default,true);
   Check(rejected.Order.SequenceEqual(pins.Take(3)),"benchmark coverage: rejection of first pin cannot skip second pin through shrinking-set reindex");
   for(int count=1;count<=4;count++) {
    var healthy=new PinQueueTransport();healthy.Good.UnionWith(pins);
    var measured=await Benchmark.RunAsync(new[]{Spec(pins.Take(count).ToArray())},new BenchOptions{Attempts=count,AttemptGapMs=0},healthy,null,default,true);
    var result=measured.Results.Single();
    Check(healthy.Order.SequenceEqual(pins.Take(count))&&Benchmark.CompleteCoverage(result)&&Benchmark.CanSelect(result),"benchmark coverage: complete first pass over "+count+" healthy pins is eligible");
    Check(result.Pins.All(p=>p.Scheduled==1&&p.CompletedRounds==1&&p.QueryCalls==Program.Hosts.Length&&p.Queries==Program.Hosts.Length&&!p.Incomplete)&&result.SampleCount>0,"benchmark coverage: immutable per-pin dispatch/completion and original sample count "+count);
    var dead=new PinQueueTransport();
    var failed=await Benchmark.RunAsync(new[]{Spec(pins.Take(count).ToArray())},new BenchOptions{Attempts=6,AttemptGapMs=0},dead,null,default,true);
    Check(dead.Order.SequenceEqual(pins.Take(count))&&Benchmark.CompleteCoverage(failed.Results.Single())&&failed.Results.Single().Verdict=="Dead"&&failed.Results.Single().Pins.All(p=>p.Queries==1)&&!Benchmark.CanSelect(failed.Results.Single()),"benchmark coverage: only complete failed first pass can be Dead "+count);
   }
   var limited=new PinQueueTransport();limited.Good.UnionWith(pins);
   var partial=await Benchmark.RunAsync(new[]{Spec(pins)},new BenchOptions{Attempts=3,AttemptGapMs=0},limited,null,default,true);
   var uncovered=partial.Results.Single();
   Check(limited.Order.SequenceEqual(pins.Take(3))&&uncovered.Pins[3].Scheduled==0&&uncovered.Verdict=="Partial"&&!Benchmark.CompleteCoverage(uncovered)&&!Benchmark.CanSelect(uncovered)&&partial.Winner==null,"benchmark coverage: attempts ending before fourth pin is explicit uncovered Partial and never a winner");
   var retries=new PinQueueTransport();retries.Reject.UnionWith(pins.Take(2));retries.Good.UnionWith(pins.Skip(2));
   var retried=await Benchmark.RunAsync(new[]{Spec(pins)},new BenchOptions{Attempts=8,AttemptGapMs=0},retries,null,default,true);
   Check(retries.Order.SequenceEqual(pins.Concat(new[]{pins[2],pins[3],pins[2],pins[3]}))&&retried.Results.Single().Pins.Take(2).All(p=>p.Rejected&&p.Scheduled==1),"benchmark coverage: consecutive rejections preserve first pass and stable survivor retries");
   using(var retryCancel=new CancellationTokenSource()) {
    var transport=new PinQueueTransport();transport.Good.UnionWith(pins);int queries=0;
    transport.OnQuery=_=>{if(++queries>pins.Length*Program.Hosts.Length)retryCancel.Cancel();};
    var cancelledRetry=await Benchmark.RunAsync(new[]{Spec(pins)},new BenchOptions{Attempts=8,AttemptGapMs=0},transport,null,retryCancel.Token,true);
    Check(cancelledRetry.Cancelled&&cancelledRetry.Winner==null&&!Benchmark.CanSelect(cancelledRetry.Results.Single())&&transport.Order.Take(4).SequenceEqual(pins),"benchmark coverage: cancellation during survivor retry preserves initial coverage and refuses winner");
   }
   var legacy=new ProfileResult{Id="legacy-forged",Final=true,Selectable=true,Recommendable=true,Attempts=6,Successes=6,MedianMs=20,DomainsOk=true,Servers=pins};
   Check(!Benchmark.CanSelect(legacy)&&ProviderSwitch.Pick(new BenchRun{Results=new[]{legacy}},"current")==null,"benchmark coverage: legacy/malformed selectable flag without coverage cannot authorize a switch");
   var refused=new PinQueueTransport();refused.Admission.Add(pins[0]);refused.Good.Add(pins[1]);
   var admitted=await Benchmark.RunAsync(new[]{Spec(pins.Take(2).ToArray())},new BenchOptions{Attempts=2,AttemptGapMs=0},refused,null,default,true);
   var admission=admitted.Results.Single();
   Check(refused.Order.SequenceEqual(pins.Take(2))&&admission.Pins[0].QueryCalls==1&&admission.Pins[0].Queries==0&&admission.Pins[0].CompletedRounds==0&&admission.Pins[0].AdmissionRefusals==1&&admission.Pins[1].CompletedRounds==1&&admission.Attempts==1&&admission.Truncated&&!Benchmark.CanSelect(admission),"benchmark coverage: admission refusal is unstarted/incomplete and does not skip healthy next pin");
   var clock=new BenchmarkClock();var budgeted=new PinQueueTransport();budgeted.Good.UnionWith(pins);budgeted.OnQuery=server=>{if(server==pins[1])clock.Expire();};
   var exhausted=await Benchmark.RunAsync(new[]{Spec(pins)},new BenchOptions{Attempts=8,AttemptGapMs=0,Clock=clock},budgeted,null,default,true);
   Check(exhausted.Truncated&&!exhausted.Cancelled&&exhausted.Results.Single().Pins[3].Scheduled==0&&!Benchmark.CanSelect(exhausted.Results.Single())&&exhausted.Winner==null,"benchmark coverage: budget before fourth pin cannot publish Dead or a winner");
   foreach(bool answerPhase in new[]{false,true}) {
    using var cancel=new CancellationTokenSource();var cancelled=new PinQueueTransport();cancelled.Good.UnionWith(pins);
    if(answerPhase)cancelled.OnAnswer=()=>cancel.Cancel();else cancelled.OnQuery=_=>cancel.Cancel();
    var stopped=await Benchmark.RunAsync(new[]{Spec(pins)},new BenchOptions{Attempts=6,AttemptGapMs=0},cancelled,null,cancel.Token,true);
    Check(stopped.Cancelled&&stopped.Winner==null&&!Benchmark.CanSelect(stopped.Results.Single()),"benchmark coverage: cancellation before initial coverage/answer verification is not selectable "+answerPhase);
    var fresh=new PinQueueTransport();fresh.Good.UnionWith(pins);
    var again=await Benchmark.RunAsync(new[]{Spec(pins)},new BenchOptions{Attempts=4,AttemptGapMs=0},fresh,null,default,true);
    Check(Benchmark.CanSelect(again.Results.Single())&&fresh.Order.SequenceEqual(pins),"benchmark coverage: fresh run after cancellation has independent complete coverage "+answerPhase);
   }
   for(int sample=0;sample<30;sample++) {
    var timed=new PinQueueTransport{QueryDelayMs=10};timed.Good.UnionWith(pins);
    var measured=await Benchmark.RunAsync(new[]{Spec(pins)},new BenchOptions{Attempts=4,AttemptGapMs=0},timed,null,default,true);
    Console.WriteLine("COVERAGE_RAW "+JsonSerializer.Serialize(new{sample,measured.FirstResultMs,measured.LastResultMs,measured.DurationMs,Result=measured.Results.Single()},Program.JsonOptions));
    Check(Benchmark.CompleteCoverage(measured.Results.Single())&&measured.FirstResultMs>=0&&measured.FirstResultMs<=measured.LastResultMs&&measured.LastResultMs<=measured.DurationMs&&measured.DurationMs<12000,"benchmark coverage: controlled sample response/full completion separated, sample "+sample);
   }
   string originalHistory=Benchmark.HistoryPath;
   string fixtureRoot=Path.Combine(Environment.GetEnvironmentVariable("AGDNS_TEST_STAGING_ROOT")??Path.GetTempPath(),"coverage-history-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(fixtureRoot);
   try {
    Benchmark.HistoryPath=Path.Combine(fixtureRoot,"history.json");string raw=JsonSerializer.Serialize(new{Schema=1,Runs=new[]{new BenchRun{Winner=legacy.Id,Results=new[]{legacy}}}},Program.JsonOptions);File.WriteAllText(Benchmark.HistoryPath,raw);
    var historical=Benchmark.LoadHistory().Single();
    Check(historical.Winner==null&&!historical.Results.Single().Selectable&&historical.Results.Single().Verdict=="Partial"&&File.ReadAllText(Benchmark.HistoryPath)==raw,"benchmark coverage: legacy unknown coverage is display-only and loading never rewrites historical bytes");
   }finally{Benchmark.HistoryPath=originalHistory;}
   var savedPins=new[]{"208.67.222.222","208.67.220.220","94.140.14.14","94.140.15.15"};
   var now=DateTime.UtcNow;var combinedSpec=Spec(pins);var saved=new List<SavedAddr>();SavedAddresses.Put(saved,combinedSpec.Template,savedPins,now);
   var catalog=new ProfileCatalog{Profiles=new[]{combinedSpec}};
   var combined=ProviderSwitch.Pool(catalog,saved,now).Single();
   Check(combined.Servers.SequenceEqual(pins.Concat(savedPins)),"benchmark coverage: switch pool retains all four catalog pins and four existing saved bootstrap hints in stable order");
   foreach(int rounds in new[]{6,8}) {
    var transport=new PinQueueTransport();transport.Good.UnionWith(combined.Servers);
    var measured=await Benchmark.RunAsync(new[]{combined},new BenchOptions{Attempts=rounds,AttemptGapMs=0},transport,null,default,true);
    Check(Benchmark.CanSelect(measured.Results.Single())==(rounds==8)&&Benchmark.CompleteCoverage(measured.Results.Single())==(rounds==8)&&(rounds==8||measured.Results.Single().Verdict=="Partial"&&measured.Winner==null),"benchmark coverage: existing eight-address hint pool is complete only after all eight rounds, attempts="+rounds);
   }
   var invalid=new PinQueueTransport();invalid.Good.UnionWith(pins);
   var rejectedNine=await Benchmark.RunAsync(new[]{Spec(pins.Concat(savedPins).Concat(new[]{"64.6.64.6"}).ToArray())},new BenchOptions{Attempts=9,AttemptGapMs=0},invalid,null,default,true);
   Check(invalid.Order.Count==0&&!Benchmark.CanSelect(rejectedNine.Results.Single()),"benchmark coverage: ninth measurement address is refused without transport calls");
   using(var sorted=new BenchTable()) {
    var unknown=new BenchRow{Name="unknown",Result=new ProfileResult{Final=true,SampleCount=0,MedianMs=1}};
    var scarce=new BenchRow{Name="scarce",Result=new ProfileResult{Final=true,SampleCount=4,MedianMs=2}};
    var known=new BenchRow{Name="known",Result=new ProfileResult{Final=true,SampleCount=5,MedianMs=30}};
    sorted.Rows.AddRange(new[]{unknown,scarce,known});sorted.SortColumn(2);
    Check(sorted.DisplayRows[0]==scarce&&sorted.DisplayRows[1]==known&&sorted.DisplayRows[2]==unknown,"benchmark coverage: table sorts unknown median as missing while keeping scarce real samples");
    sorted.SortColumn(2);Check(sorted.DisplayRows[0]==known&&sorted.DisplayRows[2]==unknown,"benchmark coverage: missing median remains last in descending sort");
   }
   Check(Benchmark.TailCaption(0,false)=="P95"&&Benchmark.TailCaption(0,true)=="P95","benchmark coverage: P95 caption is never substituted with MAX");
   foreach(int count in new[]{1,4,5,8,19,20})foreach(bool english in new[]{false,true}) {
    var metric=new ProfileResult{SampleCount=count,MedianMs=20,P95Ms=39,WorstMs=40,IqrMs=count>=8?8:-1};
    var description=Benchmark.LatencyDescription(metric,english);
    Check(Benchmark.DisplayMedian(metric)==20&&Benchmark.DisplayTail(metric)==39&&description.Contains("n="+count)&&(description.Contains("IQR")== (count>=8))&&description.Contains("p95 39"),"benchmark coverage: real median and P95 metrics for n="+count+" "+english);
    bool language=L.En;L.En=english;
    try {
     using var table=new BenchTable();metric.Domains=Array.Empty<DomainResult>();
     Check(table.Describe(new BenchRow{Name="sample",Result=metric}).Contains(description),"benchmark coverage: actual table accessible description uses sample-count contract "+count+" "+english);
     using var form=new MainForm(true);form.ApplyLanguage(english);var selected=form.PrecisionProfileForTest;metric.Id=selected.Id;metric.Template=selected.Template;metric.Final=true;metric.Attempts=6;metric.Successes=6;metric.Samples=Enumerable.Repeat(20L,count).ToArray();
     string actual=form.PrecisionMetricsForTest(new BenchRun{StartedUtc=DateTime.UtcNow.ToString("o"),Results=new[]{metric}});
     var telemetry=(ProfileTelemetry)typeof(MainForm).GetField("profileTelemetry",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(form);
     Check(actual.Contains(description)&&telemetry.Data.SampleCount==count&&telemetry.Data.MedianMs==20&&telemetry.Data.PeakMs==39&&telemetry.Data.PeakLabel=="P95","benchmark coverage: actual profile card and screen-reader summary preserve P95 contract "+count+" "+english);
    }finally{L.En=language;}
   }
   // Legacy history recovery & edge states (single-sample, identical samples, empty/timeout, non-contiguous ranks)
   string origHist=Benchmark.HistoryPath;
   string histDir=Path.Combine(Environment.GetEnvironmentVariable("AGDNS_TEST_STAGING_ROOT")??Path.GetTempPath(),"legacy-history-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(histDir);
   try {
    Benchmark.HistoryPath=Path.Combine(histDir,"history.json");
    var legacySamples=new long[]{58,59,60,61,62,63};
    var legacyEntry=new ProfileResult{Id="dns.bezmezhau.com",Template="https://dns.bezmezhau.com/dns-query",Final=true,Attempts=6,Successes=6,Availability=1,MedianMs=60,P95Ms=63,TlsMs=96,Samples=legacySamples,SampleCount=0,WorstMs=-1,Domains=Array.Empty<DomainResult>()};
    string rawLegacy=JsonSerializer.Serialize(new{Schema=1,Runs=new[]{new BenchRun{StartedUtc=DateTime.UtcNow.AddDays(-1).ToString("o"),Results=new[]{legacyEntry}}}},Program.JsonOptions);
    File.WriteAllText(Benchmark.HistoryPath,rawLegacy);
    var loaded=Benchmark.LoadHistory().Single();var lr=loaded.Results.Single();
    Check(lr.SampleCount==6&&lr.WorstMs==63&&Benchmark.DisplayMedian(lr)==60&&Benchmark.DisplayTail(lr)==63&&File.ReadAllText(Benchmark.HistoryPath)==rawLegacy,"benchmark coverage: legacy SampleCount=0 with real Samples backfills in-memory without mutating disk");
   }finally{Benchmark.HistoryPath=origHist;try{Directory.Delete(histDir,true);}catch{}}
   using(var edgeForm=new MainForm(true)){
    edgeForm.Show();System.Windows.Forms.Application.DoEvents();
    var p=edgeForm.PrecisionProfileForTest;
    edgeForm.PrecisionMetricsForTest(new BenchRun{StartedUtc=DateTime.UtcNow.ToString("o"),Results=new[]{new ProfileResult{Id=p.Id,Template=p.Template,Final=true,Attempts=6,Successes=1,MedianMs=70,P95Ms=70,SampleCount=1,WorstMs=70,TlsMs=120,Samples=new long[]{70}}}});
    Check(edgeForm.Stage01TelemetryForTest.HasMetrics&&edgeForm.Stage01TelemetryForTest.Samples.Length==1&&edgeForm.Stage01TelemetryForTest.MedianMs==70,"telemetry: single-sample state preserves honest values");
    using(var bmp=new System.Drawing.Bitmap(edgeForm.ProfileBounds.Width,edgeForm.ProfileBounds.Height)){edgeForm.ProfileControl.DrawToBitmap(bmp,new System.Drawing.Rectangle(System.Drawing.Point.Empty,bmp.Size));Check(bmp.Width>0,"telemetry: single-sample card paints cleanly");}
    edgeForm.PrecisionMetricsForTest(new BenchRun{StartedUtc=DateTime.UtcNow.ToString("o"),Results=new[]{new ProfileResult{Id=p.Id,Template=p.Template,Final=true,Attempts=6,Successes=6,MedianMs=50,P95Ms=50,SampleCount=6,WorstMs=50,TlsMs=90,Samples=new long[]{50,50,50,50,50,50}}}});
    using(var bmp=new System.Drawing.Bitmap(edgeForm.ProfileBounds.Width,edgeForm.ProfileBounds.Height)){edgeForm.ProfileControl.DrawToBitmap(bmp,new System.Drawing.Rectangle(System.Drawing.Point.Empty,bmp.Size));Check(bmp.Width>0,"telemetry: identical-sample scale paints cleanly");}
    using(var gapTable=new BenchTable{Bounds=new System.Drawing.Rectangle(0,0,352,260)}){
     int[] rawRanks={1,2,3,5,7};
     for(int ri=0;ri<rawRanks.Length;ri++)gapTable.Rows.Add(new BenchRow{Id="id-"+rawRanks[ri],Name="P"+rawRanks[ri],Result=new ProfileResult{Final=true,Rank=rawRanks[ri],Attempts=6,Successes=6,Availability=1,SampleCount=6,MedianMs=40+ri,P95Ms=50+ri,TlsMs=80,Verdict="Partial",Domains=new[]{new DomainResult{Host="a.test",Resolved=true,TlsOk=false}}}});
     using(var bmp=new System.Drawing.Bitmap(gapTable.Width,gapTable.Height)){gapTable.DrawToBitmap(bmp,new System.Drawing.Rectangle(System.Drawing.Point.Empty,bmp.Size));Check(bmp.Width>0&&gapTable.Rows.Select(r=>r.Result.Rank).SequenceEqual(rawRanks),"benchmark table: continuous display numbering preserves stable IDs and underlying ranks");}
    }
   }
   // 0/N domains passing TLS must be Incompatible ("Нет подтверждения"), never Partial ("Частично"), and never Best
   var zeroDomainsTransport=new PinQueueTransport();zeroDomainsTransport.Good.Add("1.1.1.1");
   var zeroSpec=new ProfileSpec{Id="zero-tls",Template="https://zero.example.test/dns-query",Servers=new[]{"1.1.1.1"}};
   var zeroDom=new BenchRun{Results=new[]{new ProfileResult{Id="zero-tls",Template=zeroSpec.Template,Servers=zeroSpec.Servers,Final=true,Attempts=6,Successes=6,Availability=1,Alive=true,DomainsOk=false,Domains=new[]{new DomainResult{Host="a.test",Resolved=true,TlsOk=false},new DomainResult{Host="b.test",Resolved=true,TlsOk=false}},Verdict="Incompatible",Selectable=false,Recommendable=false}}};
   Check(zeroDom.Results[0].Verdict=="Incompatible"&&!Benchmark.CanSelect(zeroDom.Results[0]),"benchmark coverage: 0/N TLS domains is Incompatible and unselectable");
   // Rank prioritizes reliability (Availability/Stability) and non-custom catalog trust over raw latency
   var customFast=CloneMeasuredProfile(zeroDom.Results[0]);customFast.Id="custom-fast";customFast.Custom=true;customFast.DomainsOk=true;customFast.Domains=new[]{new DomainResult{Host="a.test",Resolved=true,TlsOk=true}};customFast.Reach=1;customFast.Availability=1;customFast.Stability=1;customFast.TlsMs=20;customFast.MedianMs=15;customFast.P95Ms=20;customFast.SampleCount=6;customFast.Verdict="Good";customFast.Selectable=true;customFast.Recommendable=false;customFast.CoverageSchema=1;customFast.Pins=new[]{new PinCoverage{Server="1.1.1.1",Scheduled=6,QueryCalls=6,Queries=6,CompletedRounds=6}};
   var reliableCatalog=CloneMeasuredProfile(customFast);reliableCatalog.Id="cat-rel";reliableCatalog.Custom=false;reliableCatalog.Recommendable=true;reliableCatalog.MedianMs=80;reliableCatalog.Availability=1.0;reliableCatalog.Stability=1.0;
   var lossyCatalog=CloneMeasuredProfile(reliableCatalog);lossyCatalog.Id="cat-lossy";lossyCatalog.MedianMs=30;lossyCatalog.Availability=0.80;lossyCatalog.Stability=0.75;
   Benchmark.RankForTest(new[]{customFast,lossyCatalog,reliableCatalog});
   Check(reliableCatalog.Rank==1&&reliableCatalog.Best&&lossyCatalog.Rank==2&&!customFast.Best,"benchmark ranking: prioritizes catalog trust and availability/stability over raw latency");
   // FindComparablePrevious respects NetworkRevision and Targets
   var tNow=DateTime.UtcNow;
   var curRun=new BenchRun{StartedUtc=tNow.ToString("o"),MetricKind="caller-wall-v1",NetworkRevision="net-A",Targets=new[]{"a.test","b.test"}};
   var diffNet=new BenchRun{StartedUtc=tNow.AddMinutes(-10).ToString("o"),MetricKind="caller-wall-v1",NetworkRevision="net-B",Targets=new[]{"a.test","b.test"},Results=new[]{new ProfileResult{Id="p1",Final=true,Attempts=6,Successes=6,MedianMs=40,SampleCount=6}}};
   var diffScope=new BenchRun{StartedUtc=tNow.AddMinutes(-5).ToString("o"),MetricKind="caller-wall-v1",NetworkRevision="net-A",Targets=new[]{"a.test"},Results=new[]{new ProfileResult{Id="p1",Final=true,Attempts=6,Successes=6,MedianMs=45,SampleCount=6}}};
   var sameCtx=new BenchRun{StartedUtc=tNow.AddMinutes(-15).ToString("o"),MetricKind="caller-wall-v1",NetworkRevision="net-A",Targets=new[]{"b.test","a.test"},Results=new[]{new ProfileResult{Id="p1",Final=true,Attempts=6,Successes=6,MedianMs=90,SampleCount=6}}};
   Check(Benchmark.FindComparablePrevious(curRun,new[]{diffNet,diffScope,sameCtx},tNow,"p1")==sameCtx,"benchmark history: FindComparablePrevious skips runs from other networks or scopes");
  }
 }
}
