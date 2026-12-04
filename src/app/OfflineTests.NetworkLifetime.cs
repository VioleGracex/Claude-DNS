using System;
using System.Diagnostics;
using System.Linq;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  sealed class DeadlineThenHealthyTransport : IBenchTransport, IDisposable {
   readonly LiveTransport live=new LiveTransport();
   public int HealthyQueries;
   public Task<TlsInfo> HandshakeAsync(ProfileSpec p,string server,int timeoutMs,CancellationToken ct)=>Task.FromResult(new TlsInfo{Ok=true});
   public Task<TlsInfo> AnswerTlsAsync(ProfileSpec p,string ip,string host,int timeoutMs,CancellationToken ct)=>Task.FromResult(new TlsInfo{Ok=true});
   public Task<Reply> QueryAsync(ProfileSpec p,string server,string host,int type,int timeoutMs,CancellationToken ct) {
    if(server=="192.0.2.1")return live.QueryAsync(p,server,host,type,timeoutMs,ct);
    Interlocked.Increment(ref HealthyQueries);
    return Task.FromResult(new Reply{Code="DNS_OK",Addresses=new[]{"8.8.8.8"},Cnames=Array.Empty<string>(),Host=host,Type=type,Server=server,Milliseconds=1});
   }
   public void Dispose()=>live.Dispose();
  }
  sealed class CandidateDrainTransport : IBenchTransport {
   public string ObservedTemplate;public int Queries;public bool FailControl;
   public Task<TlsInfo> HandshakeAsync(ProfileSpec p,string server,int timeoutMs,CancellationToken ct)=>Task.FromResult(new TlsInfo{Ok=true});
   public Task<TlsInfo> AnswerTlsAsync(ProfileSpec p,string ip,string host,int timeoutMs,CancellationToken ct)=>Task.FromResult(new TlsInfo{Ok=true});
   public Task<Reply> QueryAsync(ProfileSpec p,string server,string host,int type,int timeoutMs,CancellationToken ct){ObservedTemplate=p.Template;Queries++;return Task.FromResult(new Reply{
    Code=FailControl&&host=="www.microsoft.com"?"DNS_TIMEOUT":"DNS_OK",Transport="DoH",Addresses=new[]{type==1?"8.8.8.8":"2001:4860:4860::8888"},Cnames=Array.Empty<string>(),Host=host,Type=type,Server=server,Milliseconds=1});}
  }
  static async Task RunLegacyRevocationWaitFixture(X509Certificate2 cert,Action<bool,string> assert,Action<Task<RevocationVerdict>> observe=null) {
   var old=CertRevocation.Checker;using var entered=new ManualResetEventSlim();using var release=new ManualResetEventSlim();int owned=0;Task<RevocationVerdict> work=null;
   try {
    CertRevocation.Forget();CertRevocation.Checker=c=>{Interlocked.Increment(ref owned);entered.Set();release.Wait();Interlocked.Decrement(ref owned);return RevocationVerdict.Unknown;};
    work=Task.Run(()=>CertRevocation.Check(cert));observe?.Invoke(work);assert(entered.Wait(5000),"legacy chain worker admitted");
    using var stop=new CancellationTokenSource();stop.Cancel();
    try{await work.WaitAsync(stop.Token);}catch(OperationCanceledException){}
    assert(!work.IsCompleted&&Volatile.Read(ref owned)==1,"legacy wait cancelled while owned certificate checker still runs");
    release.Set();await work;assert(owned==0,"reproduction worker explicitly drained");
   }finally{release.Set();try{if(work!=null)await work;}finally{CertRevocation.Checker=old;CertRevocation.Forget();}}
  }
  internal static async Task<int> RunNetworkLifetimeContracts() {
   int checks=0;
   void Assert(bool ok,string name){if(!ok)throw new Exception("B202_FAIL "+name);checks++;Console.WriteLine("PASS "+name);}
   // Reproduce the former wait/work gap using the actual certificate-check entry point and its existing seam.
   using var key=RSA.Create(2048);var request=new CertificateRequest("CN=lifetime.invalid",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
   using var cert=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddDays(1));
   await RunLegacyRevocationWaitFixture(cert,Assert);
   var F=X509ChainStatusFlags.Revoked;var U=X509ChainStatusFlags.RevocationStatusUnknown;
   Assert(CertRevocation.Decide(new[]{F|U})==RevocationVerdict.Revoked,"revoked overrides unknown");
   Assert(!CertRevocation.Callback(null,cert,null,SslPolicyErrors.RemoteCertificateNameMismatch),"name mismatch refused");
   Assert(!CertRevocation.Callback(null,cert,null,SslPolicyErrors.RemoteCertificateChainErrors),"untrusted chain refused");
   Assert(!CertRevocation.Callback(null,null,null,SslPolicyErrors.RemoteCertificateNotAvailable),"missing certificate refused");
   Assert(CertRevocation.Live(cert)==RevocationVerdict.Unknown,"untrusted self-signed live chain never reports Good");
   // Effective policy precedence: Scenario's explicit NoCheck must supersede a conflicting outer mode.
   var tls=LiveScenarioTransport.TlsPolicy("lifetime.invalid");tls.CertificateRevocationCheckMode=X509RevocationMode.Online;
   Assert(tls.CertificateChainPolicy.RevocationMode==X509RevocationMode.NoCheck&&tls.CertificateChainPolicy.DisableCertificateDownloads,"scenario effective NoCheck policy retained");
   Assert(tls.TargetHost=="lifetime.invalid","SNI identity retained");
   using(var pre=new CancellationTokenSource()) {pre.Cancel();int before=NetworkLifetime.Started;
    try{await NetworkLifetime.Run<string>("drain-fixture",new{Delay=30000},5000,pre.Token);throw new Exception("admitted pre-cancel");}catch(OperationCanceledException){}
    Assert(before==NetworkLifetime.Started,"pre-cancel starts zero children");
   }
   using(var transport=new LiveTransport()) {
    var profile=new ProfileSpec{Template="https://fixture.invalid/dns-query"};
    using var cancelled=new CancellationTokenSource();cancelled.Cancel();
    try{await transport.QueryAsync(profile,"192.0.2.1","lifetime.invalid",1,1000,cancelled.Token);throw new Exception("caller cancellation lost");}catch(OperationCanceledException){checks++;}
   }
   var warm=Stopwatch.StartNew();Assert(await NetworkLifetime.Run<string>("drain-fixture",new{Delay=0},10000)=="TERMINAL","one-shot request returns only after terminal exit");
   Console.WriteLine("B202_HELPER_START_EXIT_MS "+warm.Elapsed.TotalMilliseconds.ToString("F3",System.Globalization.CultureInfo.InvariantCulture));
   // Exercise the production Prepare await boundary with the real resolver and helper owner.
   // Holding terminal observation makes an early WaitAsync return deterministic, without a grace wait after return.
   foreach(bool localDeadline in new[]{false,true}) {
    using var caller=new CancellationTokenSource();using var budget=CancellationTokenSource.CreateLinkedTokenSource(caller.Token);
    var observed=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    var allowReturn=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);int resolverOwned=0,published=0;
    async Task<string[]> ResolveOwned() {
     Interlocked.Increment(ref resolverOwned);
     try {
      try{await NetworkLifetime.Run<string>("drain-fixture",new{Delay=30000},10000,budget.Token);}
      catch(OperationCanceledException)when(budget.IsCancellationRequested){} // Deliberately late valid result must still be refused.
      observed.TrySetResult(true);await allowReturn.Task;return new[]{"8.8.8.8"};
     }finally{Interlocked.Decrement(ref resolverOwned);}
    }
    var plan=AddressResolver.ResolveAsync("https://fixture.invalid/dns-query",localDeadline?Array.Empty<string>():new[]{"8.8.8.8"},(_,__)=>ResolveOwned(),_=>ResolveOwned());
    async Task<AddressPlan> PrepareBoundary(){var result=await LiveAssistedBackend.AwaitPreparedAddresses(plan,budget.Token);Interlocked.Increment(ref published);return result;}
    var prepare=PrepareBoundary();
    try {
     var admitted=Stopwatch.StartNew();while(NetworkLifetime.Active==0&&admitted.ElapsedMilliseconds<5000)await Task.Delay(10);
     Assert(NetworkLifetime.Active==1,"Prepare resolver owns actual helper before "+(localDeadline?"deadline":"caller cancel"));
     if(localDeadline)budget.CancelAfter(1);else caller.Cancel();
     await observed.Task.WaitAsync(TimeSpan.FromSeconds(10));
     Assert(!prepare.IsCompleted&&resolverOwned==1&&published==0,"Prepare retains delayed resolver ownership before "+(localDeadline?"deadline":"caller cancel")+" return");
     allowReturn.TrySetResult(true);
     bool cancelled=false;try{await prepare;}catch(OperationCanceledException){cancelled=true;}
     Assert(cancelled&&resolverOwned==0&&published==0&&NetworkLifetime.Active==0&&NetworkLifetime.Started==NetworkLifetime.Drained,"Prepare external return is drained and rejects late valid resolver result "+(localDeadline?"deadline":"caller cancel"));
     Assert(localDeadline?!caller.IsCancellationRequested:caller.IsCancellationRequested,"Prepare deadline and user cancellation remain distinct fixture inputs");
    }finally{budget.Cancel();allowReturn.TrySetResult(true);try{await prepare;}catch{}}
   }
   foreach(bool siblingFault in new[]{true,false}) {
    using var caller=new CancellationTokenSource();
    var allStarted=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    var allCancelled=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    var allowDrain=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    int expected=Program.Hosts.Length+1,startedTls=0,cancelledTls=0,ownedTls=0,published=0;
    async Task<string> Probe(string[] ips,string host,CancellationToken token) {
     int index=Interlocked.Increment(ref startedTls);Interlocked.Increment(ref ownedTls);
     if(index==expected)allStarted.TrySetResult(true);
     try {
      await allStarted.Task;
      if(siblingFault&&index==1)throw new InvalidOperationException("B202_INJECTED_HOST_TLS_FAULT");
      try {
       if(ips[0].Contains(':'))await NetworkLifetime.Run<string>("drain-fixture",new{Delay=30000},10000,token);
       else await Task.Delay(System.Threading.Timeout.Infinite,token);
      }catch(OperationCanceledException)when(token.IsCancellationRequested){
       if(Interlocked.Increment(ref cancelledTls)==expected-(siblingFault?1:0))allCancelled.TrySetResult(true);
       await allowDrain.Task;throw;
      }
      return "TLS_OK_HTTP_200";
     }finally{Interlocked.Decrement(ref ownedTls);}
    }
    async Task<Candidate> CandidateBoundary(){var result=await Program.CheckCandidate("8.8.8.8","https://fixture.invalid/dns-query",ct:caller.Token,transport:new CandidateDrainTransport(),tlsProbe:Probe);Interlocked.Increment(ref published);return result;}
    var candidate=CandidateBoundary();
    try {
     await allStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
     if(!siblingFault)caller.Cancel();
     await allCancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
     Assert(!candidate.IsCompleted&&ownedTls>0&&published==0,"candidate retains delayed host/IPv6 siblings on "+(siblingFault?"first host fault":"caller cancellation"));
     allowDrain.TrySetResult(true);bool expectedError=false;
     try{await candidate;}catch(InvalidOperationException e)when(siblingFault&&e.Message=="B202_INJECTED_HOST_TLS_FAULT"){expectedError=true;}catch(OperationCanceledException)when(!siblingFault){expectedError=true;}
     Assert(expectedError&&ownedTls==0&&startedTls==expected&&published==0&&NetworkLifetime.Active==0&&NetworkLifetime.Started==NetworkLifetime.Drained,"candidate external return drains all hosts and IPv6 without late publication "+(siblingFault?"fault":"cancel"));
     var next=await Program.CheckCandidate("8.8.8.8","https://fixture.invalid/dns-query",transport:new CandidateDrainTransport(),tlsProbe:(_,__,___)=>Task.FromResult("TLS_OK_HTTP_200"));
     Assert(next.DohValidated&&next.DohTlsV6.StartsWith("TLS_OK")&&NetworkLifetime.Active==0,"next candidate intent succeeds after prior "+(siblingFault?"fault":"cancel")+" drain");
    }finally{caller.Cancel();allowDrain.TrySetResult(true);try{await candidate;}catch{}}
   }
   using(var cancel=new CancellationTokenSource()) {
    var tasks=Enumerable.Range(0,12).Select(async i=>{try{return await NetworkLifetime.Run<string>("drain-fixture",new{Delay=30000},10000,cancel.Token);}catch(OperationCanceledException){return "CANCELLED";}}).ToArray();
    var until=Stopwatch.StartNew();while(NetworkLifetime.Active<4&&until.ElapsedMilliseconds<5000)await Task.Delay(10);
    Assert(NetworkLifetime.Active==4,"four admitted workers with eight queued");
    using(var transport=new LiveTransport()) {
     var queued=await transport.QueryAsync(new ProfileSpec{Template="https://fixture.invalid/dns-query"},"192.0.2.1","queued.invalid",1,100,CancellationToken.None);
     Assert(queued.Code=="NETWORK_ADMISSION_TIMEOUT"&&queued.Host=="queued.invalid"&&queued.Type==1&&queued.Server=="192.0.2.1"&&queued.Addresses.Length==0&&queued.Cnames.Length==0,"admission deadline identifies an unstarted query with metadata");
    }
    using(var transport=new DeadlineThenHealthyTransport()) {
     var profile=new ProfileSpec{Id="deadline-fixture",Template="https://fixture.invalid/dns-query",Servers=new[]{"192.0.2.1","192.0.2.2"}};
     var run=await Benchmark.RunAsync(new[]{profile},new BenchOptions{Attempts=2,RequestTimeoutMs=100,RetryTimeoutMs=100,TotalBudgetMs=5000,AttemptGapMs=0},transport,synthetic:true);
     Assert(run.Results[0].Attempts==1&&run.Results[0].Successes==1&&transport.HealthyQueries>0&&run.Results[0].Truncated,"unstarted first pin remains partial and does not skip healthy second pin");
    }
    cancel.Cancel();var sw=Stopwatch.StartNew();var results=await Task.WhenAll(tasks);
    Assert(results.All(x=>x=="CANCELLED"),"cancel never accepts late success");
    Assert(NetworkLifetime.Active==0&&NetworkLifetime.Started==NetworkLifetime.Drained,"cancel drains all owned children and admission");
    Assert(NetworkLifetime.Peak<=4,"bounded concurrency");
    Console.WriteLine("B202_FIXTURE_CANCEL_ALL_DRAIN_MS "+sw.Elapsed.TotalMilliseconds.ToString("F3",System.Globalization.CultureInfo.InvariantCulture));
   }
   for(int i=0;i<16;i++) {
    using var cancel=new CancellationTokenSource(25+i*3);
    try{await NetworkLifetime.Run<string>("drain-fixture",new{Delay=i%2==0?0:30000},5000,cancel.Token);Assert(!cancel.IsCancellationRequested,"race result accepted before cancellation");}catch(OperationCanceledException){checks++;}
    Assert(NetworkLifetime.Active==0&&NetworkLifetime.Started==NetworkLifetime.Drained,"race iteration terminal "+i);
   }
   try{await NetworkLifetime.Run<string>("invalid-operation",new{},5000);throw new Exception("invalid op admitted");}catch(Exception ex) when(ex is ArgumentException or System.IO.IOException){checks++;}
   Assert(NetworkLifetime.Active==0,"protocol error drains child");
   await Task.Delay(250);Assert(NetworkLifetime.Active==0&&NetworkLifetime.Started==NetworkLifetime.Drained,"helper idle0 after completed run");
   await RunB2CorrectiveContracts(Assert);
   Console.WriteLine("B202_STATS "+System.Text.Json.JsonSerializer.Serialize(new{NetworkLifetime.Started,NetworkLifetime.Drained,NetworkLifetime.Peak,NetworkLifetime.Active,NetworkLifetime.MaxCancelDrainMilliseconds}));
   Console.WriteLine("B202_LIFETIME_AVAILABLE_PASS "+checks+"; native DNS/TLS terminal M NOT VERIFIED");return 0;
  }
 }
}
