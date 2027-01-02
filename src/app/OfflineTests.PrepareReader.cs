using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  internal static int PrepareReaderFixture(string nonce,string mode) {
   long sequence=0;string line;
   while((line=Console.ReadLine())!=null) {
    sequence++;
    if(line!=nonce+":"+sequence)throw new Exception("FIXTURE_REQUEST_ID");
    if(mode=="hang")Thread.Sleep(System.Threading.Timeout.Infinite);
    if(mode=="exit")return 7;
    if(mode=="oversize"){Console.Write(new string('x',PrepareReader.ResponseBytes+1));Console.Out.Flush();Thread.Sleep(System.Threading.Timeout.Infinite);}
    if(mode=="stderr"){Console.Error.Write(new string('x',PrepareReader.ErrorBytes+1));Console.Error.Flush();Thread.Sleep(System.Threading.Timeout.Infinite);}
    if(mode=="malformed"){Console.WriteLine("not-json");Console.Out.Flush();continue;}
    bool blocked=false;
    if(mode=="spawn") {
     try{using var child=Process.Start(new ProcessStartInfo(Environment.ProcessPath){UseShellExecute=false,CreateNoWindow=true,ArgumentList={"--version"}});child.WaitForExit();}
     catch{blocked=true;}
    }
    var reply=new{Session=mode=="nonce"?new string('f',32):nonce,Sequence=mode=="sequence"?sequence+1:sequence,Snapshot=new{Observation=sequence,Pid=Environment.ProcessId,DescendantBlocked=blocked}};
    Console.WriteLine(JsonSerializer.Serialize(reply));Console.Out.Flush();
    if(mode=="extra"){Console.WriteLine("extra");Console.Out.Flush();}
   }
   return 0;
  }
  static ProcessStartInfo PrepareFixtureInfo(string nonce,string mode) {
   var info=new ProcessStartInfo(Environment.ProcessPath){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
   foreach(string arg in new[]{"--prepare-reader-fixture",nonce,mode})info.ArgumentList.Add(arg);return info;
  }
  internal static async Task<int> RunPrepareReaderParentFixture(string nonce) {
   // Intentionally no using/finally: the test proves OS job ownership when the
   // parent dies without any managed reader disposal or kill/reap callback.
   var reader=new PrepareReader(PrepareFixtureInfo(nonce,"normal"),nonce);
   using var reply=JsonDocument.Parse(await reader.Capture(default));
   Console.WriteLine("PREPARE_PARENT_CHILD "+reply.RootElement.GetProperty("Pid").GetInt32());Console.Out.Flush();
   if(await Console.In.ReadLineAsync()!=nonce+":exit")Environment.Exit(8);
   Environment.Exit(0);return 0;
  }
  static async Task<string> ReadPrepareFixtureLine(Stream stream,int limit,CancellationToken ct) {
   using var bytes=new MemoryStream();byte[] one=new byte[1];
   while(await stream.ReadAsync(one,ct)!=0) {
    if(one[0]==10)return Encoding.UTF8.GetString(bytes.ToArray()).TrimEnd('\r');
    if(bytes.Length>=limit)throw new IOException("PREPARE_PARENT_FIXTURE_LINE_LIMIT");bytes.WriteByte(one[0]);
   }
   throw new EndOfStreamException("PREPARE_PARENT_FIXTURE_EOF");
  }
  static async Task DrainPrepareFixtureErrors(Stream stream,CancellationToken ct) {
   byte[] bytes=new byte[1024];int total=0,n;
   while((n=await stream.ReadAsync(bytes,ct))!=0){total+=n;if(total>65536)throw new IOException("PREPARE_PARENT_FIXTURE_STDERR_LIMIT");}
  }
  static async Task PrepareParentDeathContract(Action<bool,string> assert) {
   string nonce=Guid.NewGuid().ToString("N");
   var info=new ProcessStartInfo(Environment.ProcessPath){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
   foreach(string arg in new[]{"--prepare-reader-parent-fixture",nonce})info.ArgumentList.Add(arg);
   using var parent=new Process{StartInfo=info};Process child=null;Task errors=null;bool spawned=false;
   using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
   try {
    if(!parent.Start())throw new IOException("PREPARE_PARENT_FIXTURE_START");spawned=true;
    errors=DrainPrepareFixtureErrors(parent.StandardError.BaseStream,timeout.Token);
    var line=ReadPrepareFixtureLine(parent.StandardOutput.BaseStream,128,timeout.Token);
    Task first=await Task.WhenAny(line,errors,parent.WaitForExitAsync(timeout.Token));
    if(first!=line)throw new IOException("PREPARE_PARENT_FIXTURE_EARLY_EXIT");
    string output=await line;
    const string prefix="PREPARE_PARENT_CHILD ";
    if(!output.StartsWith(prefix,StringComparison.Ordinal)||!int.TryParse(output.Substring(prefix.Length),out int pid))throw new IOException("PREPARE_PARENT_FIXTURE_PID");
    child=Process.GetProcessById(pid);_ = child.Handle;
    assert(!child.HasExited,"parent-death fixture opens exact live reader handle before parent exit");
    await parent.StandardInput.WriteLineAsync(nonce+":exit");await parent.StandardInput.FlushAsync();
    await parent.WaitForExitAsync(timeout.Token);await child.WaitForExitAsync(timeout.Token);
    assert(parent.ExitCode==0&&child.HasExited,"OS kill-on-close job terminates reader when parent exits without disposal");
   }finally {
    if(spawned){try{parent.StandardInput.Close();}catch{}try{if(!parent.HasExited)parent.Kill();}catch{}await parent.WaitForExitAsync();}
    if(child!=null){try{if(!child.HasExited)child.Kill();}catch{}await child.WaitForExitAsync();child.Dispose();}
    timeout.Cancel();if(errors!=null)try{await errors;}catch{}
   }
  }
  static async Task PrepareRealSessionFreshness(Action<bool,string> assert) {
   string staging=Environment.GetEnvironmentVariable(ScriptStore.TestRootVariable);
   if(string.IsNullOrEmpty(staging)||!Path.IsPathFullyQualified(staging)||Program.IsAdmin())throw new InvalidOperationException("PREPARE_FRESHNESS_DISPOSABLE_ROOT_REQUIRED");
   string root=Path.Combine(staging,"prepare-freshness-"+Guid.NewGuid().ToString("N")),modules=Path.Combine(root,"modules"),module=Path.Combine(modules,"DnsClient");
   Directory.CreateDirectory(module);string marker=Path.Combine(root,"revision.txt");
   File.WriteAllText(marker,"first",new UTF8Encoding(false));
   File.WriteAllText(Path.Combine(module,"DnsClient.psm1"),@"
function Get-DnsClientNrptRule {
 [CmdletBinding()]param()
 $revision=[IO.File]::ReadAllText($env:AGDNS_PREPARE_FIXTURE_MARKER)
 [pscustomobject]@{Name=('fixture_'+$PID+'_'+$revision);Namespace=@($env:AGDNS_PREPARE_FIXTURE_NAMESPACE);NameServers=@('192.0.2.1');Comment='Foreign fixture';DisplayName='Foreign fixture'}
}
function Get-DnsClientNrptPolicy {[CmdletBinding()]param([switch]$Effective);return @()}
function Get-DnsClientDohServerAddress {[CmdletBinding()]param();return @()}
Export-ModuleMember -Function Get-DnsClientNrptRule,Get-DnsClientNrptPolicy,Get-DnsClientDohServerAddress
",new UTF8Encoding(false));
   string nonce=Guid.NewGuid().ToString("N");var launch=await Program.PrepareReaderLaunch(null,null,null,Program.Targets,nonce);
   launch.Info.Environment["AGDNS_TEST_PSMODULEPATH"]=modules;
   launch.Info.Environment["AGDNS_PREPARE_FIXTURE_MARKER"]=marker;
   launch.Info.Environment["AGDNS_PREPARE_FIXTURE_NAMESPACE"]=Program.Targets[0];
   int starts=PrepareReader.Started,drains=PrepareReader.Drained;
   await using(var reader=new PrepareReader(launch.Info,nonce,launch.Verify)) {
    using var first=JsonDocument.Parse(await reader.Capture(default));
    string firstRule=first.RootElement.GetProperty("Rules")[0].GetProperty("Name").GetString();
    assert(firstRule.EndsWith("_first",StringComparison.Ordinal)&&first.RootElement.GetProperty("ForeignConflict").GetBoolean(),"real Engine session reads fake module foreign rule without native mutation");
    File.WriteAllText(marker,"second",new UTF8Encoding(false));
    using var second=JsonDocument.Parse(await reader.Capture(default));
    string secondRule=second.RootElement.GetProperty("Rules")[0].GetProperty("Name").GetString();
    assert(secondRule.EndsWith("_second",StringComparison.Ordinal)&&firstRule.Split('_')[1]==secondRule.Split('_')[1],"real Engine same process observes changed module-backed rule on next request");
    assert(first.RootElement.GetProperty("Revision").GetString()!=second.RootElement.GetProperty("Revision").GetString(),"real Engine session recomputes revision instead of caching first snapshot");
    assert(PrepareReader.Started==starts+1&&PrepareReader.Active==1,"real Engine freshness requests share exactly one operation-owned reader");
   }
   assert(PrepareReader.Active==0&&PrepareReader.Drained==drains+1,"real Engine freshness session is terminally drained before return");
  }
  sealed class ScopedAssistedFixture:IAssistedBackend,IAssistedObservationScope {
   internal readonly AssistedFixture Inner=new();
   internal int Begun,Closed;internal TaskCompletionSource<bool> Closing,Release;
   sealed class Scope:IAsyncDisposable {
    readonly ScopedAssistedFixture owner;
    internal Scope(ScopedAssistedFixture owner){this.owner=owner;}
    public async ValueTask DisposeAsync(){owner.Closing?.TrySetResult(true);if(owner.Release!=null)await owner.Release.Task;owner.Closed++;}
   }
   public IAsyncDisposable BeginObservationScope(AssistedRequest r,long g){Begun++;return new Scope(this);}
   public Task<AssistedSnapshot> Capture(AssistedRequest r,CancellationToken c)=>Inner.Capture(r,c);
   public Task<AssistedProof> Direct(AssistedRequest r,AssistedSnapshot s,CancellationToken c)=>Inner.Direct(r,s,c);
   public Task<AssistedPrepared> Prepare(AssistedRequest r,AssistedSnapshot s,CancellationToken c)=>Inner.Prepare(r,s,c);
   public Task<AssistedChild> Apply(AssistedPrepared r,CancellationToken c)=>Inner.Apply(r,c);
   public Task<AssistedChild> Disable(AssistedRequest r,AssistedSnapshot s,CancellationToken c)=>Inner.Disable(r,s,c);
   public Task<AssistedProof> Verify(AssistedRequest r,AssistedSnapshot s,CancellationToken c)=>Inner.Verify(r,s,c);
   public Task<AssistedProof> Recover(AssistedPrepared r,CancellationToken c)=>Inner.Recover(r,c);
  }
  internal static async Task<int> RunPrepareReaderContracts() {
   int checks=0;void Assert(bool ok,string name){if(!ok)throw new Exception("PREPARE_READER_FAIL "+name);checks++;Console.WriteLine("PASS "+name);}
   int started=PrepareReader.Started,drained=PrepareReader.Drained;
   string nonce=Guid.NewGuid().ToString("N");int verifies=0;
   await using(var reader=new PrepareReader(PrepareFixtureInfo(nonce,"normal"),nonce,()=>verifies++)) {
    Assert(PrepareReader.Active==0,"reader is lazy before first observation");
    int pid=0;
    for(int n=1;n<=3;n++) {
     using var result=JsonDocument.Parse(await reader.Capture(default));
     Assert(result.RootElement.GetProperty("Observation").GetInt32()==n,"fresh observation sequence "+n);
     int observed=result.RootElement.GetProperty("Pid").GetInt32();if(pid==0)pid=observed;
     Assert(pid==observed,"same owned process only within scope "+n);
    }
    Assert(verifies==3&&PrepareReader.Started==started+1,"three fresh requests one child and three integrity callbacks");
   }
   Assert(PrepareReader.Active==0&&PrepareReader.Drained==drained+1,"normal scope terminal at return");
   foreach(string mode in new[]{"nonce","sequence","oversize","stderr","malformed","exit","hang","extra"}) {
    int d=PrepareReader.Drained;nonce=Guid.NewGuid().ToString("N");bool failed=false;
    await using(var reader=new PrepareReader(PrepareFixtureInfo(nonce,mode),nonce)) {
     using var cancel=new CancellationTokenSource(mode=="hang"?500:5000);
     try {await reader.Capture(cancel.Token);if(mode=="extra")await reader.Capture(cancel.Token);}
     catch{failed=true;}
     Assert(failed,"refuse "+mode);
     Assert(PrepareReader.Active==0&&PrepareReader.Drained==d+1,"fault/cancel drains immediately before outer return "+mode);
     bool closed=false;try{await reader.Capture(default);}catch{closed=true;}
     Assert(closed,"poisoned reader cannot restart/reuse "+mode);
    }
   }
   nonce=Guid.NewGuid().ToString("N");
   await using(var reader=new PrepareReader(PrepareFixtureInfo(nonce,"hang"),nonce)) {
    bool unavailable=false;try{await reader.Capture(default);}catch(FormatException e){unavailable=e.Message==Recovery.WmiNotResponding;}
    Assert(unavailable&&PrepareReader.Active==0,"local guard expiry is unavailable WMI evidence after terminal drain, not caller cancellation");
   }
   nonce=Guid.NewGuid().ToString("N");
   await using(var reader=new PrepareReader(PrepareFixtureInfo(nonce,"spawn"),nonce)) {
    using var result=JsonDocument.Parse(await reader.Capture(default));
    Assert(result.RootElement.GetProperty("DescendantBlocked").GetBoolean(),"job denies a descendant including a second writer process");
   }
   nonce=Guid.NewGuid().ToString("N");
   await using(var reader=new PrepareReader(PrepareFixtureInfo(nonce,"normal"),nonce,()=>throw new IOException("fixture tamper"))) {
    bool refused=false;try{await reader.Capture(default);}catch(IOException){refused=true;}
    Assert(refused&&PrepareReader.Active==0,"integrity callback failure drains before dispatch");
   }
   var scopeFixture=new ScopedAssistedFixture{Closing=new(TaskCreationOptions.RunContinuationsAsynchronously),Release=new(TaskCreationOptions.RunContinuationsAsynchronously)};
   var coordinator=new AssistedCoordinator(scopeFixture,()=>PolicyNow);
   var first=coordinator.Run(AssistedRequestFixture(),(_,_)=>Task.FromResult(false));
   await scopeFixture.Closing.Task.WaitAsync(TimeSpan.FromSeconds(5));
   Assert(!first.IsCompleted&&scopeFixture.Closed==0,"trust refusal retains operation until scope terminal drain");
   var next=coordinator.Run(AssistedRequestFixture(AssistedMode.Observe),AcceptAssisted);
   await Task.Delay(30);
   Assert(scopeFixture.Begun==1&&!next.IsCompleted,"next intent cannot begin while previous reader scope drains");
   scopeFixture.Release.TrySetResult(true);await first;await next;
   Assert(scopeFixture.Begun==2&&scopeFixture.Closed==2,"distinct intents own and terminally close distinct scopes");
   await PrepareRealSessionFreshness(Assert);
   await PrepareParentDeathContract(Assert);
   Assert(PrepareReader.Active==0&&PrepareReader.Started-started==PrepareReader.Drained-drained,"all started readers drained no post-return grace");
   Console.WriteLine("PREPARE_READER_PASS "+checks+"; Started="+(PrepareReader.Started-started)+" Drained="+(PrepareReader.Drained-drained)+" Active="+PrepareReader.Active);return 0;
  }
  internal static async Task<int> RunPrepareReaderLive(bool session) {
   if(Program.IsAdmin())throw new Exception("B4_BASIC_USER_REQUIRED");
   var watch=Stopwatch.StartNew();var captures=new List<double>();var revisions=new List<string>();
   double first=0;int starts=PrepareReader.Started,drains=PrepareReader.Drained;
   PrepareReader reader=null;
   try {
    if(session) {
     string nonce=Guid.NewGuid().ToString("N");var launch=await Program.PrepareReaderLaunch(null,null,null,Program.Targets,nonce);
     reader=new PrepareReader(launch.Info,nonce,launch.Verify);
    }
    for(int i=0;i<3;i++) {
     var phase=Stopwatch.StartNew();string output;
     if(session)output=await reader.Capture(default);
     else {var result=await Program.Engine("prepare",targetScope:Program.Targets);if(result.Code!=0)throw new Exception("B4_ONESHOT_FAILED "+result.Output);output=result.Output;}
     captures.Add(phase.Elapsed.TotalMilliseconds);using var json=JsonDocument.Parse(output);
     revisions.Add(json.RootElement.GetProperty("Revision").GetString());
     if(i==0)first=watch.Elapsed.TotalMilliseconds;
    }
   }finally{if(reader!=null)await reader.DisposeAsync();}
   if(revisions.Distinct().Count()!=1||PrepareReader.Active!=0)throw new Exception("B4_READ_CONTEXT_OR_DRAIN");
   Console.WriteLine("B4_READER_SAMPLE "+JsonSerializer.Serialize(new{Mode=session?"session":"one-shot",FirstObservationMilliseconds=first,CompletionMilliseconds=watch.Elapsed.TotalMilliseconds,Captures=captures,ReaderStarts=PrepareReader.Started-starts,ReaderDrained=PrepareReader.Drained-drains,ReaderActive=PrepareReader.Active,OneShotStarts=session?0:3,Revision=revisions[0],NativeMutation=false,PhysicalFeedback="NOT MEASURED"}));return 0;
  }
 }
}
