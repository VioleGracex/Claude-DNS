using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 // Everything in this file is read-only with respect to the system: it sends DoH queries and TLS handshakes to the providers
 // and writes only its own history file. It never touches NRPT, DoH registrations, adapters or state.json.

 public sealed class BenchOptions {
  public int Attempts=6;            // bounded rounds: stable first pass over every pin, then survivor retries
  public int RequestTimeoutMs=2500; // per DoH request / handshake (working providers answer in 20-300 ms; a dead one costs this per server)
  public int RetryTimeoutMs=1200;  // once a profile's first round failed completely (no answer, no handshake), its next rounds wait this long instead: a silent provider costs 2.5 + 1.2 + 1.2 s, not 3 x 2.5 s
  public int TotalBudgetMs=10000;   // request budget; terminal owned drain is included in DurationMs and can extend return time
  public int MaxParallel=4;         // profiles measured at the same time (matches NetworkLifetime.MaximumWorkers); each profile has at most one query and one handshake in flight
  public int AttemptGapMs=100;      // pause between rounds of one profile
  public TimeProvider Clock=TimeProvider.System; // injectable deadline timer; network calls receive its linked token
 }

 public sealed class DomainResult {
  public string Host;public int Ok;public int Total;public bool Resolved;public bool TlsOk;public int Answers;public int Reachable;public string Error;
 }

 public sealed class ProfileResult {
  public string Id,Slot,Template;public string[] Servers;
  public int Attempts,Successes;public double Availability;
  public long MedianMs=-1,P95Ms=-1,TlsMs=-1;   // -1 = no sample
  public long[] Samples=new long[0];   // the DoH answer times behind the median, ascending (at most SampleLimit evenly spread values); the card draws their spread
  public int SampleCount;public long WorstMs=-1,IqrMs=-1;
  public int CoverageSchema;public PinCoverage[] Pins=Array.Empty<PinCoverage>();
  public double Stability;public double Reach;
  public DomainResult[] Domains=new DomainResult[0];
  public bool DomainsOk,Alive,Selectable,Recommendable,Experimental,Custom,Best,Final,Truncated;
  public bool BogusAnswer;   // an answer pointed into a bogus network (reason BOGUS_ANSWER); such a profile is never selectable
  public string Verdict="Pending";public int Score,Rank;public string Detail="";
 }

 public sealed class PinCoverage {
  public string Server;public int Scheduled,QueryCalls,Queries,CompletedRounds,AdmissionRefusals;public bool Rejected,Incomplete;
   // QueryCalls counts transport invocations, including admission refusals/cancelled calls; Queries counts terminal non-admission replies, never fabricated skips.
   // A transport invocation is not proof that network dispatch was admitted.
 }

 public sealed class BenchRun {
  public string Id;public string StartedUtc;public long DurationMs;public int Attempts;public string CatalogVersion;
  public string NetworkRevision;
  public long FirstResultMs=-1,LastResultMs=-1;
  public string MetricKind; // null preserves historical mixed network/wall samples; never compare across kinds.
  public string[] Targets=new string[0];
  public bool Cancelled,Truncated,Synthetic;public string Winner;public ProfileResult[] Results=new ProfileResult[0];
 }

 public sealed class BenchProgress {
  public string ProfileId;public int Done,Total;public ProfileResult Partial;public bool ProfileFinished;
 }

 public interface IBenchTransport {
  Task<TlsInfo> HandshakeAsync(ProfileSpec p,string server,int timeoutMs,CancellationToken ct);
  Task<Reply> QueryAsync(ProfileSpec p,string server,string host,int type,int timeoutMs,CancellationToken ct);
  Task<TlsInfo> AnswerTlsAsync(ProfileSpec p,string ip,string host,int timeoutMs,CancellationToken ct);
 }

 public static partial class Benchmark {
  public static string HistoryPath=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),AppIdentity.StorageName,"benchmark-history.json");
  public const int HistoryLimit=30;
  public const double ReachThreshold=0.75;
  public const int SampleLimit=48;
  public const int MaxMeasuredServers=4+SavedAddresses.MaxServers; // existing catalog pins plus saved bootstrap hints; native/catalog limits remain four
  public static readonly TimeSpan Fresh=TimeSpan.FromMinutes(2);
  static readonly object historyLock=new object();
  sealed class ProgressRelay:IProgress<BenchProgress> {
   readonly Action<BenchProgress> callback;
   public ProgressRelay(Action<BenchProgress> callback){this.callback=callback;}
   public void Report(BenchProgress value)=>callback(value);
  }

  // A benchmark is evidence for the measured scope and catalog, not an indefinitely live health check.
  public static bool IsFresh(BenchRun run,DateTime utcNow,string[] targets=null) {
   if(run==null||run.Cancelled||run.CatalogVersion!=ProfileCatalog.BuiltIn.Version||
    !DateTime.TryParse(run.StartedUtc,System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.RoundtripKind,out var at))return false;
   var age=utcNow.ToUniversalTime()-at.ToUniversalTime();
   return age>=TimeSpan.Zero&&age<Fresh&&(run.Targets??Array.Empty<string>()).SequenceEqual(targets??Program.Hosts,StringComparer.OrdinalIgnoreCase);
  }
  public static BenchRun FindComparablePrevious(BenchRun current,IEnumerable<BenchRun> history,DateTime shownUtc,string profileId=null,string template=null) {
   if(current==null||history==null)return null;
   BenchRun bestRun=null;DateTime bestAt=DateTime.MinValue;
   var curTargets=(current.Targets??Array.Empty<string>()).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray();
   var targetTime=shownUtc.ToUniversalTime();
   foreach(var run in history) {
    if(run==null||run.Synthetic||!string.Equals(run.MetricKind,current.MetricKind,StringComparison.Ordinal))continue;
    if(!DateTime.TryParse(run.StartedUtc,System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.RoundtripKind,out var at))continue;
    at=at.ToUniversalTime();
    if(at>=targetTime||at<=bestAt)continue;
    if(!string.IsNullOrEmpty(current.NetworkRevision)&&!string.IsNullOrEmpty(run.NetworkRevision)&&!string.Equals(run.NetworkRevision,current.NetworkRevision,StringComparison.Ordinal))continue;
    if(curTargets.Length>0&&run.Targets!=null&&run.Targets.Length>0&&!run.Targets.OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).SequenceEqual(curTargets,StringComparer.OrdinalIgnoreCase))continue;
    if(!string.IsNullOrEmpty(profileId)) {
     var match=run.Results?.FirstOrDefault(r=>r!=null&&r.Id==profileId&&(string.IsNullOrEmpty(template)||r.Template==template)&&r.Final);
     if(match==null||match.Attempts<=0||match.Successes<=0||DisplayMedian(match)<0)continue;
    }
    bestRun=run;bestAt=at;
   }
   return bestRun;
  }
  public static bool CompleteCoverage(ProfileResult r) {
   if(r==null||r.CoverageSchema!=1||r.Servers==null||r.Servers.Length<1||r.Servers.Length>MaxMeasuredServers||r.Pins==null||r.Pins.Length!=r.Servers.Length||r.Servers.Distinct(StringComparer.Ordinal).Count()!=r.Servers.Length)return false;
   return r.Pins.Select(p=>p?.Server).SequenceEqual(r.Servers,StringComparer.Ordinal)&&r.Pins.All(p=>p!=null&&p.Scheduled>0&&p.CompletedRounds>0&&p.QueryCalls>=p.Queries&&p.Queries>=p.CompletedRounds&&p.CompletedRounds<=p.Scheduled&&p.AdmissionRefusals==0&&!p.Incomplete)&&r.Pins.Sum(p=>(long)p.CompletedRounds)==r.Attempts;
  }
  public static bool CanSelect(ProfileResult r)=>r!=null&&r.Final&&!r.Truncated&&!r.BogusAnswer&&r.Selectable&&r.Attempts>0&&r.Successes>0&&r.Successes<=r.Attempts&&r.MedianMs>=0&&r.DomainsOk&&CompleteCoverage(r);
  public static int EffectiveSampleCount(ProfileResult r)=>r==null?0:r.SampleCount>0?r.SampleCount:(r.Samples?.Length??0);
  public static long DisplayMedian(ProfileResult r)=>r!=null&&EffectiveSampleCount(r)>=1?r.MedianMs:-1;
  public static long DisplayTail(ProfileResult r)=>r!=null&&EffectiveSampleCount(r)>=1&&r.P95Ms>=0?r.P95Ms:-1;
  public static string TailCaption(int count,bool english)=>"P95";
  public static string LatencyDescription(ProfileResult r,bool english) {
   int n=EffectiveSampleCount(r);
   if(n<1)return english?"Latency sample count unknown":"Число измерений задержки неизвестно";
   string ms=english?" ms":" мс";var parts=new List<string>{(english?"latency n=":"задержка n=")+n};
   if(r.MedianMs>=0)parts.Add((english?"median ":"медиана ")+r.MedianMs+ms);
   if(r.P95Ms>=0)parts.Add("p95 "+r.P95Ms+ms);
   if(n>=8&&r.IqrMs>=0)parts.Add("IQR "+r.IqrMs+ms);
   return string.Join("; ",parts);
  }

  public static long Percentile(List<long> sorted,double p) {
   if(sorted.Count==0)return -1;
   int idx=(int)Math.Ceiling(p*sorted.Count)-1;return sorted[Math.Max(0,Math.Min(sorted.Count-1,idx))];
  }

  static async Task<T> WaitTransport<T>(Task<T> work,IBenchTransport transport,CancellationToken token) {
   if(transport is LiveTransport){var result=await work;token.ThrowIfCancellationRequested();return result;}
   return await work.WaitAsync(token);
  }

  sealed class Acc {
   public ProfileSpec Spec;public int Attempts,Successes,QueryAttempts,QuerySuccesses;public bool AnyQuery,Truncated,Cancelled;
   public readonly List<long> Warm=new List<long>(),Cold=new List<long>(),Tls=new List<long>();
   public readonly Dictionary<string,List<string>> Sets=new Dictionary<string,List<string>>();
   public readonly Dictionary<string,int> DomOk=new Dictionary<string,int>(),DomTotal=new Dictionary<string,int>();
   public readonly Dictionary<string,string> DomError=new Dictionary<string,string>();
   public DomainResult[] Domains=new DomainResult[0];public bool DomainsChecked;public int TargetCount;   // hosts of the scope this measurement started with
   public string LastError="";public bool Bogus;
   public PinCoverage[] Pins=Array.Empty<PinCoverage>();
  }

  static ProfileResult Snapshot(Acc a,bool final) {
   var r=new ProfileResult{Id=a.Spec.Id,Slot=a.Spec.Slot,Template=a.Spec.Template,Servers=a.Pins.Select(p=>p.Server).ToArray(),Attempts=a.Attempts,Successes=a.Successes,Final=final,Truncated=a.Truncated,Experimental=a.Spec.Experimental,Custom=a.Spec.Custom,CoverageSchema=1,
    Pins=a.Pins.Select(p=>new PinCoverage{Server=p.Server,Scheduled=p.Scheduled,QueryCalls=p.QueryCalls,Queries=p.Queries,CompletedRounds=p.CompletedRounds,AdmissionRefusals=p.AdmissionRefusals,Rejected=p.Rejected,Incomplete=p.Incomplete}).ToArray()};
   // Use per-query DoH pass rate so a profile answering 3/4 domains in 53 ms never renders contradictory "DoH 0% | 53 ms"
   // while strict all-domains gating (DomainsOk / CanSelect) still keeps partial profiles unselectable.
   r.Availability=a.QueryAttempts>0?Math.Round((double)a.QuerySuccesses/a.QueryAttempts,3):(a.Attempts==0?0:Math.Round((double)a.Successes/a.Attempts,3));
   var lat=(a.Warm.Count>0?a.Warm:a.Cold).OrderBy(x=>x).ToList();
   r.MedianMs=Percentile(lat,0.5);r.P95Ms=Percentile(lat,0.95);
   r.SampleCount=lat.Count;r.WorstMs=lat.Count==0?-1:lat[lat.Count-1];r.IqrMs=lat.Count<8?-1:Percentile(lat,.75)-Percentile(lat,.25);
   r.Samples=lat.Count<=SampleLimit?lat.ToArray():Enumerable.Range(0,SampleLimit).Select(i=>lat[(int)((long)i*(lat.Count-1)/(SampleLimit-1))]).ToArray();
   var tls=a.Tls.OrderBy(x=>x).ToList();r.TlsMs=Percentile(tls,0.5);
   var fractions=new List<double>();
   foreach(var kv in a.Sets) {
    if(kv.Value.Count==0)continue;
    fractions.Add((double)kv.Value.GroupBy(x=>x).Max(g=>g.Count())/kv.Value.Count);
   }
   r.Stability=fractions.Count==0?0:Math.Round(fractions.Average(),3);
   r.Domains=a.Domains;
   int reachable=a.Domains.Sum(d=>d.Reachable),answers=a.Domains.Sum(d=>d.Answers);
   r.Reach=answers==0?0:Math.Round((double)reachable/answers,3);
   r.DomainsOk=a.DomainsChecked&&a.Domains.Length==a.TargetCount&&a.Domains.All(d=>d.Resolved&&d.TlsOk)&&!a.Bogus;
   r.BogusAnswer=a.Bogus;
   r.Alive=a.AnyQuery;
   if(!final){r.Verdict="Pending";return r;}
   if(a.Attempts==0){r.Verdict="NotMeasured";r.Detail=a.Cancelled?"cancelled":!string.IsNullOrEmpty(a.LastError)?a.LastError:"time budget exhausted";return r;}
   double blended=r.TlsMs>=0
    ?(0.45*(r.MedianMs<0?5000:r.MedianMs)+0.25*(r.P95Ms<0?5000:r.P95Ms)+0.30*r.TlsMs)
    :(0.6*(r.MedianMs<0?5000:r.MedianMs)+0.4*(r.P95Ms<0?5000:r.P95Ms));
   double latScore=Math.Max(0,Math.Min(1,1-(blended-100)/1400));
   double score=55*r.Availability+20*r.Stability+25*latScore;
   int domainsPassed=r.Domains.Count(d=>d.Resolved&&d.TlsOk);
   if(a.Truncated||!CompleteCoverage(r))r.Verdict="Partial";
   else if(!r.Alive)r.Verdict="Dead";
   else if(r.Domains.Length>0&&domainsPassed==0)r.Verdict="Incompatible";
   else if(!r.DomainsOk)r.Verdict="Partial";
   else if(r.Availability<0.8||r.Stability<0.7||r.Reach<ReachThreshold)r.Verdict="Flaky";
   else if(r.MedianMs>700)r.Verdict="Slow";
   else r.Verdict="Good";
   if(!r.DomainsOk)score*=0.4;
   if(!r.Alive)score=0;
   r.Score=(int)Math.Round(score);
   // a pool with dead answer addresses is not fit for use. The reach threshold is the one behind the "Flaky" verdict (75 %).
   r.Selectable=!a.Truncated&&CompleteCoverage(r)&&r.Alive&&r.DomainsOk&&r.Availability>=0.6&&r.Stability>=0.6&&r.Reach>=ReachThreshold;
   // Custom and experimental profiles are never auto-recommended ahead of verified non-experimental catalog profiles unless Good; custom stays manual-only.
   r.Recommendable=r.Selectable&&!r.Custom&&(!r.Experimental||r.Verdict=="Good");
   var notes=new List<string>();
   if(!CompleteCoverage(r))notes.Add("pin coverage "+r.Pins.Count(p=>p.CompletedRounds>0&&!p.Incomplete)+"/"+r.Pins.Length);
   foreach(var d in r.Domains)if(!d.Resolved||!d.TlsOk)notes.Add(d.Host.Split('.')[0]+": "+(d.Error??(d.Resolved?"TLS":"no answer")));
   if(r.Reach>0&&r.Reach<1)notes.Add("reach "+(int)Math.Round(r.Reach*100)+"%");
   if(!string.IsNullOrEmpty(a.LastError)&&!a.LastError.StartsWith("SKIPPED")&&r.Availability<1&&!notes.Any(n=>n.Contains(a.LastError)))notes.Add("last error: "+a.LastError);
   r.Detail=string.Join("; ",notes);
   return r;
  }

  
  static double DomainFraction(ProfileResult r)=>r.Domains==null||r.Domains.Length==0?(r.DomainsOk?1.0:0.0):(double)r.Domains.Count(d=>d.Resolved&&d.TlsOk)/r.Domains.Length;
  static long EffectiveLatencyMs(ProfileResult r)=>r.MedianMs<0?long.MaxValue:(r.TlsMs>=0?(long)Math.Round(0.55*r.MedianMs+0.45*r.TlsMs):r.MedianMs);
  static void Rank(ProfileResult[] results) {
   // Priority: (1) trust & TLS (!Custom, !Experimental, TlsMs>=0), (2) domain coverage, (3) endpoint reachability,
   // (4) availability & stability, (5) effective DoH+TLS latency, median & P95 latency. Unsuitable profiles are never marked Best.
   var ordered=results
    .OrderByDescending(r=>CanSelect(r)&&r.Recommendable)
    .ThenByDescending(CanSelect)
    .ThenByDescending(r=>!r.Custom&&!r.Experimental)
    .ThenByDescending(r=>r.TlsMs>=0)
    .ThenByDescending(r=>r.DomainsOk)
    .ThenByDescending(DomainFraction)
    .ThenByDescending(r=>r.Reach)
    .ThenByDescending(r=>r.Alive)
    .ThenByDescending(r=>r.Verdict=="Good")
    .ThenByDescending(r=>Math.Round(r.Availability,2))
    .ThenByDescending(r=>Math.Round(r.Stability,2))
    .ThenBy(EffectiveLatencyMs)
    .ThenBy(r=>r.MedianMs<0?long.MaxValue:r.MedianMs)
    .ThenBy(r=>r.P95Ms<0?long.MaxValue:r.P95Ms)
    .ThenByDescending(r=>r.Score)
    .ThenBy(r=>r.Id,StringComparer.OrdinalIgnoreCase).ToList();
   for(int i=0;i<ordered.Count;i++){ordered[i].Rank=i+1;ordered[i].Best=false;}
   if(ordered.Count>0&&CanSelect(ordered[0])&&ordered[0].Recommendable)ordered[0].Best=true;
  }

  public static async Task<BenchRun> RunAsync(IEnumerable<ProfileSpec> profiles,BenchOptions o,IBenchTransport transport,IProgress<BenchProgress> progress=null,CancellationToken ct=default,bool synthetic=false) {
   if(o==null||transport==null)throw new ArgumentNullException(o==null?nameof(o):nameof(transport));
   if(o.TotalBudgetMs<=0||o.Attempts<=0||o.RequestTimeoutMs<=0)throw new ArgumentOutOfRangeException(nameof(o));
   using var session=transport is LiveTransport&&!NetworkLifetime.IsWorker?NetworkLifetime.OpenSession():null;
   var specs=profiles.ToList();var sw=Stopwatch.StartNew();
   var run=new BenchRun{Id=Guid.NewGuid().ToString("N"),StartedUtc=DateTime.UtcNow.ToString("o"),Attempts=o.Attempts,CatalogVersion=ProfileCatalog.BuiltIn.Version,NetworkRevision=synthetic?null:EvidenceContext.NetworkRevision(),Targets=Program.Hosts.ToArray(),Synthetic=synthetic,MetricKind=transport is LiveTransport?"caller-wall-v1":"transport-reported-v1"};
   var observed=new ProgressRelay(p=>{Interlocked.CompareExchange(ref run.FirstResultMs,sw.ElapsedMilliseconds,-1);progress?.Report(p);});
   var accs=specs.Select(s=>new Acc{Spec=s,Pins=(s.Servers??Array.Empty<string>()).Select(ip=>new PinCoverage{Server=ip}).ToArray()}).ToArray();
   using(var deadline=new CancellationTokenSource(TimeSpan.FromMilliseconds(o.TotalBudgetMs),o.Clock))
   using(var budget=CancellationTokenSource.CreateLinkedTokenSource(ct,deadline.Token)) {
    int finished=0;int workers=Math.Max(1,transport is LiveTransport?Math.Min(NetworkLifetime.MaximumWorkers,o.MaxParallel):o.MaxParallel);using var gate=new SemaphoreSlim(workers);
    // Enter the gate in catalog order. Per-item Task.Run lets later stalled probes steal every slot before the first candidate starts.
    var tasks=accs.Select(async a=>{
     try{await gate.WaitAsync(budget.Token);}catch(OperationCanceledException){a.Truncated=true;a.Cancelled=ct.IsCancellationRequested;return;}
     try{await Measure(a,o,transport,budget.Token,ct,observed);}
     finally{gate.Release();}
     int done=Interlocked.Increment(ref finished);
     observed.Report(new BenchProgress{ProfileId=a.Spec.Id,Done=done,Total=specs.Count,Partial=Snapshot(a,true),ProfileFinished=true});
    }).ToArray();
    await Task.WhenAll(tasks);
    run.Cancelled=ct.IsCancellationRequested;
    run.Truncated=!run.Cancelled&&budget.IsCancellationRequested;
   }
   run.Results=accs.Select(a=>Snapshot(a,true)).ToArray();
   run.LastResultMs=sw.ElapsedMilliseconds;
   Rank(run.Results);
   run.Winner=run.Results.FirstOrDefault(r=>r.Best)?.Id;
   run.DurationMs=sw.ElapsedMilliseconds;
   return run;
  }

  static async Task Measure(Acc a,BenchOptions o,IBenchTransport t,CancellationToken budget,CancellationToken user,IProgress<BenchProgress> progress) {
   var p=a.Spec;var targets=Program.Hosts;a.TargetCount=targets.Length;var warmedServers=new HashSet<string>();var pins=a.Pins;int initial=0,retry=0;
   if(!Uri.TryCreate(p.Template,UriKind.Absolute,out var endpoint)||endpoint.Scheme!=Uri.UriSchemeHttps){a.LastError="INVALID_CONFIG";return;}
   if(pins.Length==0&&t is LiveTransport&&!IPAddress.TryParse(endpoint.IdnHost,out _)) {
    try{
     SavedAddr saved=null;try{saved=SavedAddresses.Find(AppSettings.Load().SavedAddrs,p.Template);}catch{}
     var plan=await AddressResolver.ResolveLiveAsync(p.Template,Array.Empty<string>(),budget,saved);
     if(plan.Servers.Length>0){pins=plan.Servers.Select(ip=>new PinCoverage{Server=ip}).ToArray();a.Pins=pins;}
     else{a.LastError=string.IsNullOrEmpty(plan.Error)?"BOOTSTRAP_NO_ADDRESS":plan.Error;return;}
    }catch(OperationCanceledException){a.Truncated=true;a.Cancelled=user.IsCancellationRequested;return;}
   }
   if(pins.Length==0||pins.Length>MaxMeasuredServers||pins.Select(pin=>pin.Server).Distinct(StringComparer.Ordinal).Count()!=pins.Length||pins.Any(pin=>!IPAddress.TryParse(pin.Server,out var ip)||ip.ToString()!=pin.Server)){a.LastError="INVALID_CONFIG";return;}
   foreach(string d in targets){a.Sets[d]=new List<string>();a.DomOk[d]=0;a.DomTotal[d]=0;}
   var hostFailStreak=targets.ToDictionary(d=>d,_=>0,StringComparer.OrdinalIgnoreCase);
   try {
    for(int i=0;i<o.Attempts;i++) {
     budget.ThrowIfCancellationRequested();
     PinCoverage pin;
     if(initial<pins.Length)pin=pins[initial++];
     else {
      pin=null;for(int checkedPins=0;checkedPins<pins.Length;checkedPins++){var candidate=pins[retry++%pins.Length];if(!candidate.Rejected){pin=candidate;break;}}
      if(pin==null)break;
     }
     string server=pin.Server;pin.Scheduled++;
     // The TLS-time probe runs beside the first query (separate connection); it is skipped nowhere, but a profile whose endpoint
     // refuses both is not asked a second question in the same round, so a dead provider costs one timeout per round, not three.
     using var handshake=CancellationTokenSource.CreateLinkedTokenSource(budget);
     int roundTimeout=a.Attempts>0&&!a.AnyQuery&&a.Tls.Count==0?Math.Min(o.RequestTimeoutMs,Math.Max(1,o.RetryTimeoutMs)):o.RequestTimeoutMs;   // nothing has answered yet: do not wait the full time again
     var hsTask=t.HandshakeAsync(p,server,roundTimeout,handshake.Token);
     _=hsTask.ContinueWith(x=>{var observed=x.Exception;},TaskContinuationOptions.OnlyOnFaulted);
     bool okAttempt=true,endpointDown=false,incomplete=false,roundAnyQuery=false,roundBogus=false;string attemptError=null;
     var roundCold=new List<long>();var roundWarm=new List<long>();
     var roundSets=new List<(string Host,string Set)>();
     var roundDomOk=new List<string>();var roundDomTotal=new List<string>();
     var roundDomErrors=new List<(string Host,string Why)>();
     int roundQAttempts=0,roundQOk=0;
     long roundTlsMs=-1;
     try {
     for(int h=0;h<targets.Length;h++) {
      string host=targets[h];
      int hostTimeout=hostFailStreak[host]>=2?Math.Min(roundTimeout,Math.Max(1,o.RetryTimeoutMs)):roundTimeout;
      Reply r;
      if(h>0&&endpointDown)r=new Reply{Code="SKIPPED_ENDPOINT_DOWN",Addresses=new string[0]};
      else {pin.QueryCalls++;r=await WaitTransport(t.QueryAsync(p,server,host,1,hostTimeout,budget),t,budget);}
      if(r.Code=="NETWORK_ADMISSION_TIMEOUT"){a.Truncated=true;a.LastError=r.Code;a.DomError[host]=r.Code;pin.AdmissionRefusals++;pin.Incomplete=true;incomplete=true;break;}
      if(!(h>0&&endpointDown))pin.Queries++;
      bool cold=r.OneShot||(h==0&&warmedServers.Add(server)); // one-shot workers never inherit another query's connection
      bool ok=r.Code=="DNS_OK"&&r.Addresses!=null&&r.Addresses.Length>0&&r.Addresses.All(AddressPolicy.ProtectedDestination);
      roundDomTotal.Add(host);roundQAttempts++;
      if(ok){roundAnyQuery=true;roundDomOk.Add(host);roundQOk++;hostFailStreak[host]=0;(cold?roundCold:roundWarm).Add(r.Milliseconds);roundSets.Add((host,string.Join(",",r.Addresses.OrderBy(x=>x,StringComparer.Ordinal))));}
      else{
       // an answer inside a bogus or non-public network is its own reason: the profile does not work, and the reason says why (BOGUS_ANSWER)
       bool nonPublic=r.Code=="DNS_OK"&&r.Addresses!=null&&(r.Addresses.Any(AnswerSanity.IsBogus)||r.Addresses.Any(addr=>!AddressPolicy.ProtectedDestination(addr)));
       string why=nonPublic?AnswerSanity.Code:r.Code??"ERR";
       if(why==AnswerSanity.Code)roundBogus=true;
       okAttempt=false;hostFailStreak[host]++;if(!why.StartsWith("SKIPPED",StringComparison.Ordinal)){attemptError=why;}roundDomErrors.Add((host,why));
      }
      if(h==0&&!ok){var early=await WaitTransport(hsTask,t,budget);endpointDown=!early.Ok;}
     }
     var hs=await WaitTransport(hsTask,t,budget);
     if(hs.Error=="NETWORK_ADMISSION_TIMEOUT"){a.Truncated=true;a.LastError=hs.Error;pin.AdmissionRefusals++;pin.Incomplete=true;incomplete=true;}
     if(hs.Ok)roundTlsMs=hs.ConnectMs+hs.HandshakeMs;else{attemptError??=hs.Error??"TLS";if(string.IsNullOrEmpty(a.LastError))a.LastError=hs.Error??"TLS";}
     } finally {
      // A failed query must also stop its parallel handshake. Disposing the token source alone does not cancel it.
      handshake.Cancel();
      try { await WaitTransport(hsTask,t,budget); } catch { /* Preserve the query failure; faults are observed above. */ }
     }
     if(!incomplete){
      a.Attempts++;pin.CompletedRounds++;if(okAttempt)a.Successes++;
      a.QueryAttempts+=roundQAttempts;a.QuerySuccesses+=roundQOk;
      if(roundAnyQuery)a.AnyQuery=true;
      if(roundBogus)a.Bogus=true;
      if(attemptError!=null&&!attemptError.StartsWith("SKIPPED",StringComparison.Ordinal))a.LastError=attemptError;
      a.Cold.AddRange(roundCold);a.Warm.AddRange(roundWarm);
      if(roundTlsMs>=0)a.Tls.Add(roundTlsMs);
      foreach(var h in roundDomTotal)a.DomTotal[h]++;
      foreach(var h in roundDomOk)a.DomOk[h]++;
      foreach(var kv in roundSets)a.Sets[kv.Host].Add(kv.Set);
      foreach(var kv in roundDomErrors)a.DomError[kv.Host]=kv.Why;
     }
     progress?.Report(new BenchProgress{ProfileId=p.Id,Done=a.Attempts,Total=o.Attempts,Partial=Snapshot(a,false)});
     // Circuit breaker: every server tried once and nothing ever answered -> the provider is dead; stop spending requests on it.
     if(attemptError=="DOH_TLS_FAILURE"||attemptError=="DOH_PROTOCOL_FAILURE"||attemptError=="DNS_INVALID_RESPONSE"||(attemptError??"").StartsWith("DOH_INVALID_HTTP_RESPONSE_",StringComparison.Ordinal))pin.Rejected=true;
     if(!a.AnyQuery&&a.Tls.Count==0&&pins.All(item=>item.CompletedRounds>0&&!item.Incomplete))break;
     if(i<o.Attempts-1&&o.AttemptGapMs>0)await Task.Delay(o.AttemptGapMs,budget);
    }
   }
   catch(OperationCanceledException){a.Truncated=true;a.Cancelled=user.IsCancellationRequested;}
   catch(Exception){a.LastError="PROBE_FAILED";a.Truncated=true;}
   foreach(var pin in pins)if(pin.Scheduled>pin.CompletedRounds)pin.Incomplete=true;
   // Google-domain check: probe all resolved target hosts in parallel so one dead proxy IP does not stall every subsequent host.
   bool anyDomainTruncated=false;
   string domainTruncError=null;
   var domainTasks=targets.Select(async host=>{
    var dr=new DomainResult{Host=host,Ok=a.DomOk[host],Total=a.DomTotal[host],Resolved=a.DomOk[host]>0};
    if(dr.Resolved&&!budget.IsCancellationRequested) {
     var modal=a.Sets[host].GroupBy(x=>x).OrderByDescending(g=>g.Count()).First().Key.Split(',');
     var ips=modal.Take(4).ToArray();dr.Answers=ips.Length;
     try {
      // The live transport passes this deadline to the socket and TLS I/O; the wait also bounds a faulty injected transport.
      var checks=await WaitTransport(Task.WhenAll(ips.Select(ip=>t.AnswerTlsAsync(p,ip,host,o.RequestTimeoutMs,budget))),t,budget);
      bool incompleteTls=checks.Any(c=>c.Error=="NETWORK_ADMISSION_TIMEOUT");
      if(incompleteTls){anyDomainTruncated=true;domainTruncError??="NETWORK_ADMISSION_TIMEOUT";}
      dr.Reachable=checks.Count(c=>c.Ok);dr.TlsOk=dr.Reachable>0;
      if(!dr.TlsOk)dr.Error=incompleteTls?"NETWORK_ADMISSION_TIMEOUT":checks.Select(c=>c.Error).FirstOrDefault(e=>!string.IsNullOrEmpty(e))??"TLS";
     }catch(OperationCanceledException){dr.Error="NOT_CHECKED";anyDomainTruncated=true;}
     catch(Exception){dr.Error="PROBE_FAILED";anyDomainTruncated=true;}
    }
    else if(dr.Resolved){dr.Error="NOT_CHECKED";anyDomainTruncated=true;}
    else dr.Error=a.DomError.TryGetValue(host,out var e)?e:"NO_ANSWER";
    return dr;
   }).ToArray();
   a.Domains=await Task.WhenAll(domainTasks);
   if(anyDomainTruncated){a.Truncated=true;if(domainTruncError!=null)a.LastError=domainTruncError;}
   a.DomainsChecked=true;
  }

  // history
  public static List<BenchRun> LoadHistory() {
   lock(historyLock) {
    try {
     if(!File.Exists(HistoryPath))return new List<BenchRun>();
     using(var doc=JsonDocument.Parse(File.ReadAllText(HistoryPath))) {
      if(!doc.RootElement.TryGetProperty("Runs",out var runs))return new List<BenchRun>();
      var history=JsonSerializer.Deserialize<List<BenchRun>>(runs.GetRawText(),Program.JsonOptions)??new List<BenchRun>();
      // Persisted JSON is untrusted: one null entry must not prevent the window from opening.
      var valid=history.Where(run=>run!=null&&run.Results!=null&&run.Results.All(r=>r!=null&&r.Domains!=null&&r.Domains.All(d=>d!=null))).TakeLast(HistoryLimit).ToList();
      foreach(var run in valid) {
       foreach(var result in run.Results) {
        if(result.SampleCount<=0&&result.Samples!=null&&result.Samples.Length>0) {
         var sorted=result.Samples.OrderBy(x=>x).ToList();
         result.SampleCount=sorted.Count;
         if(result.WorstMs<0)result.WorstMs=sorted[sorted.Count-1];
         if(result.MedianMs<0)result.MedianMs=Percentile(sorted,0.5);
         if(result.P95Ms<0)result.P95Ms=Percentile(sorted,0.95);
        }
        if(!CompleteCoverage(result)) {
         result.Selectable=false;result.Recommendable=false;result.Best=false;
         result.Verdict=result.Attempts>0?"Partial":"NotMeasured";
        } else if(result.Verdict=="Partial"&&result.Alive&&result.Domains.Length>0&&result.Domains.Count(d=>d.Resolved&&d.TlsOk)==0) {
         result.Verdict="Incompatible";result.Selectable=false;result.Recommendable=false;result.Best=false;
        }
       }
       if(!run.Results.Any(result=>result.Best&&CanSelect(result)))run.Winner=null;
      }
      return valid;
     }
    }catch{return new List<BenchRun>();}
   }
  }
  public static bool AppendHistory(BenchRun run) {
   lock(historyLock) {
    try {
     var runs=LoadHistory();runs.Add(run);if(runs.Count>HistoryLimit)runs=runs.Skip(runs.Count-HistoryLimit).ToList();
     Directory.CreateDirectory(Path.GetDirectoryName(HistoryPath));
     string tmp=HistoryPath+"."+Guid.NewGuid().ToString("N")+".tmp";
     try{
      File.WriteAllText(tmp,JsonSerializer.Serialize(new{Schema=1,Runs=runs},Program.JsonOptions),new UTF8Encoding(false));
      File.Move(tmp,HistoryPath,true);return true;
     }finally{try{if(File.Exists(tmp))File.Delete(tmp);}catch{}}
    }catch{return false;}
   }
  }
 }

 // Real network: DoH over HTTP/2 to the pinned IP (port taken from the template), TLS validated by name.
 public sealed class LiveTransport:IBenchTransport,IDisposable {
  readonly ConcurrentDictionary<string,HttpClient> clients=new ConcurrentDictionary<string,HttpClient>();
  readonly ConcurrentDictionary<string,Lazy<Task<TlsInfo>>> answerCache=new ConcurrentDictionary<string,Lazy<Task<TlsInfo>>>();
  HttpClient Client(ProfileSpec p,string server)=>clients.GetOrAdd(p.Id+"|"+p.Template+"|"+server,_=>{
   var ip=IPAddress.Parse(server);
   var handler=new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false,PooledConnectionIdleTimeout=TimeSpan.FromSeconds(30)};
   handler.SslOptions.RemoteCertificateValidationCallback=CertRevocation.Callback;
   handler.ConnectCallback=async(ctx,ct)=>{var s=new Socket(ip.AddressFamily,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};try{await s.ConnectAsync(ip,ctx.DnsEndPoint.Port,ct);return new NetworkStream(s,true);}catch{s.Dispose();throw;}};
   return new HttpClient(handler){Timeout=Timeout.InfiniteTimeSpan};
  });
  public Task<TlsInfo> HandshakeAsync(ProfileSpec p,string server,int timeoutMs,CancellationToken ct)=>Probing.TlsAsync(server,p.Port,p.Host,timeoutMs,ct);
  public async Task<Reply> QueryAsync(ProfileSpec p,string server,string host,int type,int timeoutMs,CancellationToken ct) {
   ArgumentNullException.ThrowIfNull(p);var saddr=IPAddress.Parse(server);Wire.Query(host,type,1);if(timeoutMs<=0)throw new ArgumentOutOfRangeException(nameof(timeoutMs));
   if(!NetworkLifetime.IsWorker&&!IPAddress.IsLoopback(saddr)) {
    var sw=Stopwatch.StartNew();
    Reply result;
    int rpcTimeout=NetworkLifetime.HasSession?timeoutMs+750:timeoutMs;
    try{result=await NetworkLifetime.Run<Reply>("query",new{Profile=p,Server=server,Host=host,Type=type,TimeoutMs=timeoutMs},rpcTimeout,ct);}
    catch(NetworkAdmissionTimeoutException) when(!ct.IsCancellationRequested){result=new Reply{Code="NETWORK_ADMISSION_TIMEOUT",Addresses=Array.Empty<string>(),Cnames=Array.Empty<string>(),Host=host,Type=type,Server=server,Transport="DoH HTTP/2 (benchmark, pinned IP)"};}
    catch(TimeoutException) when(!ct.IsCancellationRequested){result=new Reply{Code="DOH_TIMEOUT",Addresses=Array.Empty<string>(),Cnames=Array.Empty<string>(),Host=host,Type=type,Server=server,Transport="DoH HTTP/2 (benchmark, pinned IP)"};}
    catch(OperationCanceledException) when(!ct.IsCancellationRequested){result=new Reply{Code="DOH_TIMEOUT",Addresses=Array.Empty<string>(),Cnames=Array.Empty<string>(),Host=host,Type=type,Server=server,Transport="DoH HTTP/2 (benchmark, pinned IP)"};}
    result.OneShot=!NetworkLifetime.HasSession;result.CallerWallMilliseconds=sw.ElapsedMilliseconds;result.Milliseconds=result.CallerWallMilliseconds;return result;
   }
   var wall=Stopwatch.StartNew();
   var direct=await Wire.DohAsync(Client(p,server),p.Template,host,type,timeoutMs,ct);direct.Server=server;
   direct.NetworkMilliseconds=direct.Milliseconds;direct.CallerWallMilliseconds=wall.ElapsedMilliseconds;direct.Milliseconds=direct.CallerWallMilliseconds;return direct;
  }
  public async Task<TlsInfo> AnswerTlsAsync(ProfileSpec p,string ip,string host,int timeoutMs,CancellationToken ct) {
   string key=ip+"|"+host;
   var work=answerCache.GetOrAdd(key,_=>new Lazy<Task<TlsInfo>>(()=>Probing.TlsAsync(ip,443,host,timeoutMs,ct)));
   void Forget()=>((ICollection<KeyValuePair<string,Lazy<Task<TlsInfo>>>>)answerCache).Remove(new KeyValuePair<string,Lazy<Task<TlsInfo>>>(key,work));
   try{var result=await work.Value;if(!result.Ok)Forget();return result;}
   catch(OperationCanceledException){Forget();throw;}
  }
  public void Dispose(){foreach(var c in clients.Values)c.Dispose();clients.Clear();}
 }

 // Scripted transport for offline tests: replies are real DNS wire packets (built by tests\helpers\SyntheticWire.ps1) parsed by the real Wire.Parse.
#if TESTS
 public sealed class SyntheticTransport:IBenchTransport {
  sealed class Step{public bool Ok=true;public int Ms;public bool Timeout;public string Packet;public int Delay;}
  sealed class Script{public Step[] Tls=new Step[0];public Dictionary<string,Step[]> Queries=new Dictionary<string,Step[]>();public Dictionary<string,bool> AnswerTls=new Dictionary<string,bool>();public int Tick;public readonly Dictionary<string,int> Q=new Dictionary<string,int>();}
  readonly Dictionary<string,Script> scripts=new Dictionary<string,Script>();
  public readonly List<ProfileSpec> Profiles=new List<ProfileSpec>();
  public BenchOptions Options=new BenchOptions();
  public int Requests;
  public static SyntheticTransport Load(string json) {
   var t=new SyntheticTransport();
   using(var doc=JsonDocument.Parse(json)) {
    var root=doc.RootElement;
    if(root.TryGetProperty("attempts",out var at))t.Options.Attempts=at.GetInt32();
    if(root.TryGetProperty("totalBudgetMs",out var tb))t.Options.TotalBudgetMs=tb.GetInt32();
    if(root.TryGetProperty("requestTimeoutMs",out var rt))t.Options.RequestTimeoutMs=rt.GetInt32();
    t.Options.AttemptGapMs=0;
    foreach(var pe in root.GetProperty("profiles").EnumerateArray()) {
     var spec=new ProfileSpec{Experimental=pe.TryGetProperty("experimental",out var exp)&&exp.GetBoolean(),Id=pe.GetProperty("id").GetString(),Slot=pe.TryGetProperty("slot",out var sl)?sl.GetString():null,Template=pe.GetProperty("template").GetString(),Servers=pe.GetProperty("servers").EnumerateArray().Select(x=>x.GetString()).ToArray()};
     var sc=new Script();
     if(pe.TryGetProperty("tls",out var tls))sc.Tls=tls.EnumerateArray().Select(ReadStep).ToArray();
     if(pe.TryGetProperty("queries",out var qs))foreach(var q in qs.EnumerateObject())sc.Queries[q.Name]=q.Value.EnumerateArray().Select(ReadStep).ToArray();
     if(pe.TryGetProperty("answerTls",out var an))foreach(var x in an.EnumerateObject())sc.AnswerTls[x.Name]=x.Value.GetBoolean();
     t.scripts[spec.Id]=sc;t.Profiles.Add(spec);
    }
   }
   return t;
  }
  static Step ReadStep(JsonElement e)=>new Step{
   Ok=!e.TryGetProperty("ok",out var ok)||ok.GetBoolean(),Ms=e.TryGetProperty("ms",out var ms)?ms.GetInt32():10,
   Timeout=e.TryGetProperty("timeout",out var to)&&to.GetBoolean(),Packet=e.TryGetProperty("packet",out var pk)?pk.GetString():null,Delay=e.TryGetProperty("delay",out var dl)?dl.GetInt32():0};
  public async Task<TlsInfo> HandshakeAsync(ProfileSpec p,string server,int timeoutMs,CancellationToken ct) {
   Interlocked.Increment(ref Requests);var sc=scripts[p.Id];
   int i;lock(sc){i=sc.Tick++;}
   var step=sc.Tls.Length==0?new Step():sc.Tls[i%sc.Tls.Length];
   if(step.Delay>0)await Task.Delay(step.Delay,ct);
   return step.Ok?new TlsInfo{Ok=true,ConnectMs=step.Ms/4,HandshakeMs=step.Ms-step.Ms/4}:new TlsInfo{Ok=false,Error="SYNTHETIC_TLS_FAILURE"};
  }
  public async Task<Reply> QueryAsync(ProfileSpec p,string server,string host,int type,int timeoutMs,CancellationToken ct) {
   Interlocked.Increment(ref Requests);var sc=scripts[p.Id];
   if(!sc.Queries.TryGetValue(host,out var steps)||steps.Length==0)return new Reply{Code="DNS_TIMEOUT_OR_UNREACHABLE",Addresses=new string[0],Cnames=new string[0],Milliseconds=timeoutMs};
   int i;lock(sc){sc.Q.TryGetValue(host,out i);sc.Q[host]=i+1;}
   var step=steps[i%steps.Length];
   if(step.Delay>0)await Task.Delay(step.Delay,ct);
   ct.ThrowIfCancellationRequested();
   Reply r;
   if(step.Timeout||step.Packet==null)r=new Reply{Code="DNS_TIMEOUT_OR_UNREACHABLE"};
   else {
    var bytes=Convert.FromBase64String(step.Packet);int id=(bytes[0]<<8)|bytes[1];
    try{r=Wire.Parse(bytes,host,type,id);}catch(FormatException){r=new Reply{Code="DNS_INVALID_RESPONSE"};}
   }
   r.Addresses=r.Addresses??new string[0];r.Cnames=r.Cnames??new string[0];r.Host=host;r.Type=type;r.Server=server;r.Transport="SYNTHETIC";
   r.Milliseconds=step.Timeout?timeoutMs:step.Ms;return r;
  }
  public Task<TlsInfo> AnswerTlsAsync(ProfileSpec p,string ip,string host,int timeoutMs,CancellationToken ct) {
   var sc=scripts[p.Id];
   if(sc.AnswerTls.TryGetValue(host+"|"+ip,out var v)||sc.AnswerTls.TryGetValue(host,out v)||sc.AnswerTls.TryGetValue(ip,out v))return Task.FromResult(v?new TlsInfo{Ok=true}:new TlsInfo{Ok=false,Error="SYNTHETIC_ANSWER_TLS_FAILURE"});
   return Task.FromResult(new TlsInfo{Ok=true});
  }
 }
#endif
}
