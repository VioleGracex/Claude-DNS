using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace AntigravityGeminiDns {
 internal sealed class NetworkAdmissionTimeoutException : OperationCanceledException {
  internal NetworkAdmissionTimeoutException() : base("NETWORK_ADMISSION_TIMEOUT") {}
 }
 // A transient read-only process is the terminal owner of synchronous Windows DNS/chain work.
 // Cancellation requests termination, then drains the exact process and pipes before releasing admission.
 // Neither Kill nor a cancellation token proves the provisional one-second terminal budget.
 internal static class NetworkLifetime {
  internal static bool IsWorker {get;set;}
  internal const int MaximumWorkers=4;
  internal const int ProtocolBytes=1024*1024;
  static readonly SemaphoreSlim admission=new(MaximumWorkers,MaximumWorkers);
  static int active,peak,started,drained;
  static long lastCancelDrainTicks,maxCancelDrainTicks;
  internal static int Active=>Volatile.Read(ref active);
  internal static int Peak=>Volatile.Read(ref peak);
  internal static int Started=>Volatile.Read(ref started);
  internal static int Drained=>Volatile.Read(ref drained);
  internal static double LastCancelDrainMilliseconds=>TimeSpan.FromTicks(Interlocked.Read(ref lastCancelDrainTicks)).TotalMilliseconds;
  internal static double MaxCancelDrainMilliseconds=>TimeSpan.FromTicks(Interlocked.Read(ref maxCancelDrainTicks)).TotalMilliseconds;

  static void PeakValue(int value) {int old;do{old=Volatile.Read(ref peak);if(old>=value)return;}while(Interlocked.CompareExchange(ref peak,value,old)!=old);}
  static void CancelDrainValue(TimeSpan value) {
   long ticks=value.Ticks;Interlocked.Exchange(ref lastCancelDrainTicks,ticks);
   long old;do{old=Interlocked.Read(ref maxCancelDrainTicks);if(old>=ticks)return;}while(Interlocked.CompareExchange(ref maxCancelDrainTicks,ticks,old)!=old);
  }

  internal static async Task<T> Run<T>(string operation,object payload,int timeoutMs,CancellationToken ct=default,Func<Task> beforeDispatch=null) {
   if(IsWorker)throw new InvalidOperationException("NETWORK_WORKER_RECURSION");
   if(timeoutMs<=0)throw new ArgumentOutOfRangeException(nameof(timeoutMs));
   // One long-lived read-only worker for the whole operation replaces a process per query. Every request still
   // carries its own endpoint/pin/TLS context; the session is closed by the operation that opened it.
   var shared=currentSession.Value;
   if(shared!=null&&beforeDispatch==null)return await shared.Run<T>(operation,payload,timeoutMs,ct).ConfigureAwait(false);
   using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
   deadline.CancelAfter(timeoutMs);var token=deadline.Token;
   byte[] request=JsonSerializer.SerializeToUtf8Bytes(new{Operation=operation,Payload=payload,Core=Program.EffectiveCore,Program.Gemini,Program.Google},Program.JsonOptions);
   if(request.Length>ProtocolBytes)throw new InvalidDataException("NETWORK_WORKER_INPUT_LIMIT");
   try{await admission.WaitAsync(token).ConfigureAwait(false);}
   catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw new NetworkAdmissionTimeoutException();}
   bool requestStarted=false;
   try {
    token.ThrowIfCancellationRequested();
    using var job=CreateJob();
    using var process=new Process{StartInfo=new ProcessStartInfo(Environment.ProcessPath){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,
     RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true}};
    process.StartInfo.ArgumentList.Add("--network-worker");
    Task<byte[]> stdout=null,stderr=null;Task input=null,finished=null;bool spawned=false;long cancelAt=0;
    using var cancelStamp=token.Register(()=>Interlocked.CompareExchange(ref cancelAt,Stopwatch.GetTimestamp(),0));
    var ioFailure=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    try {
     token.ThrowIfCancellationRequested();
     if(!process.Start())throw new IOException("NETWORK_WORKER_START_FAILED");
     spawned=true;Interlocked.Increment(ref started);PeakValue(Interlocked.Increment(ref active));PerfLog.ChildStarted(process);
     stdout=ReadBounded(process.StandardOutput.BaseStream,ioFailure);
     stderr=ReadBounded(process.StandardError.BaseStream,ioFailure);
     // Before this succeeds no request is sent: a child orphaned in the spawn/assign interval sees stdin EOF and exits without work.
     if(!AssignProcessToJobObject(job,process.Handle))throw new Win32Exception(Marshal.GetLastWin32Error(),"NETWORK_WORKER_JOB_ASSIGN_FAILED");
     if(beforeDispatch!=null)await beforeDispatch().ConfigureAwait(false); // deterministic pre-dispatch race fixture
     token.ThrowIfCancellationRequested();
     requestStarted=true;
     input=Send(process,request);
     finished=Task.WhenAll(process.WaitForExitAsync(),input,stdout,stderr);
     Task first=await Task.WhenAny(finished,ioFailure.Task).WaitAsync(token).ConfigureAwait(false);
     await first.ConfigureAwait(false);
     await finished.ConfigureAwait(false);
     token.ThrowIfCancellationRequested();
     if(process.ExitCode!=0) {
      var errBytes=await stderr.ConfigureAwait(false);
      if(errBytes!=null&&errBytes.Length>0) {
       try {
        using var edoc=JsonDocument.Parse(errBytes);
        string etype=edoc.RootElement.GetProperty("Type").GetString();
        string emsg=edoc.RootElement.GetProperty("Message").GetString();
        switch(etype) {
         case nameof(ArgumentException):throw new ArgumentException(emsg);
         case nameof(ArgumentNullException):throw new ArgumentNullException(null,emsg);
         case nameof(ArgumentOutOfRangeException):throw new ArgumentOutOfRangeException(null,emsg);
         case nameof(FormatException):throw new FormatException(emsg);
         case nameof(InvalidOperationException):throw new InvalidOperationException(emsg);
         case nameof(NotSupportedException):throw new NotSupportedException(emsg);
        }
       }catch(Exception ex) when(ex is not IOException&&ex is not Win32Exception){throw;}
      }
      throw new IOException("NETWORK_WORKER_EXIT_"+process.ExitCode);
     }
     var result=JsonSerializer.Deserialize<T>(await stdout.ConfigureAwait(false),Program.JsonOptions);
     token.ThrowIfCancellationRequested();
     return result;
    }
    finally {
     if(spawned) {
      // Do not abandon a process or free its slot when termination is slow/unconfirmed. The wait may exceed M.
      try{if(!process.HasExited)TerminateJobObject(job,1);}catch{}
      try{if(!process.HasExited)process.Kill();}catch{}
      try{process.StandardInput.Close();}catch{}
      await Reap(process,job).ConfigureAwait(false);
      await Observe(input).ConfigureAwait(false);await Observe(stdout).ConfigureAwait(false);await Observe(stderr).ConfigureAwait(false);
      await Observe(finished).ConfigureAwait(false);if(ioFailure.Task.IsCompleted)await Observe(ioFailure.Task).ConfigureAwait(false);
      Interlocked.Decrement(ref active);Interlocked.Increment(ref drained);
      if(cancelAt!=0)CancelDrainValue(Stopwatch.GetElapsedTime(cancelAt));
     }
    }
   }
   catch(OperationCanceledException) when(!ct.IsCancellationRequested&&!requestStarted){throw new NetworkAdmissionTimeoutException();}
   finally{admission.Release();}
  }

  static async Task Send(Process process,byte[] request) {
   await process.StandardInput.BaseStream.WriteAsync(request).ConfigureAwait(false);
   await process.StandardInput.BaseStream.FlushAsync().ConfigureAwait(false);
   process.StandardInput.Close();
  }
  static async Task<byte[]> ReadBounded(Stream stream,TaskCompletionSource<bool> failure) {
   try {
    using var data=new MemoryStream();byte[] buffer=new byte[4096];int n;
    while((n=await stream.ReadAsync(buffer).ConfigureAwait(false))!=0) {
     if(data.Length+n>ProtocolBytes)throw new InvalidDataException("NETWORK_WORKER_OUTPUT_LIMIT");
     data.Write(buffer,0,n);
    }
    return data.ToArray();
   }catch(Exception e){failure.TrySetException(e);throw;}
  }
  static async Task Observe(Task task){if(task!=null)try{await task.ConfigureAwait(false);}catch{}}
  internal static async Task Reap(Process process,SafeFileHandle job) {
   while(true) {
    try{await process.WaitForExitAsync().ConfigureAwait(false);if(process.HasExited)return;}catch{}
    // A failed observation is uncertainty, not terminal evidence. Retain the process, job and admission slot.
    try{TerminateJobObject(job,1);}catch{}
    try{process.Kill();}catch{}
    await Task.Delay(100).ConfigureAwait(false);
   }
  }

  // ---- one session per operation -------------------------------------------------
  // A status read and an enable both run a preflight over several hosts and record types: one process per query
  // meant tens of short-lived PowerShell/exe children per click. The session keeps a single read-only worker
  // (`--network-worker --session`) for the duration of one operation, reusing its DoH client pool; the operation
  // that opened it closes it, and a dead session fails its callers instead of silently degrading.
  // Ownership follows the async operation, never a process-global mutable session. Unrelated background
  // measurements and engine calls may overlap; disposing either must not close the other's worker.
  static readonly AsyncLocal<NetworkSession> currentSession=new();
  internal static bool HasSession=>currentSession.Value!=null;
  internal static bool IsCurrentSessionDead=>currentSession.Value?.IsDead??false;
  internal static IDisposable OpenSession() {
   if(IsWorker||currentSession.Value!=null)return NoSession.Instance;
   var session=new NetworkSession(); // fail closed: never silently fall back to a process per request
   currentSession.Value=session;
   return new SessionScope(session);
  }
  sealed class NoSession:IDisposable { internal static readonly NoSession Instance=new NoSession(); public void Dispose(){} }
  sealed class SessionScope:IDisposable {
   NetworkSession owned;
   internal SessionScope(NetworkSession session){owned=session;}
   public void Dispose() {
    var session=Interlocked.Exchange(ref owned,null);if(session==null)return;
    if(ReferenceEquals(currentSession.Value,session))currentSession.Value=null;
    session.Dispose();
   }
  }
  sealed class NetworkSession:IDisposable {
   readonly Process process; readonly SafeFileHandle job; readonly SemaphoreSlim writeGate=new(1,1);
   readonly StreamWriter writer; readonly StreamReader reader; readonly Task pump,stderr;
   readonly TaskCompletionSource<bool> failure=new(TaskCreationOptions.RunContinuationsAsynchronously);
   readonly ConcurrentDictionary<int,TaskCompletionSource<string>> pending=new();
   int seq,disposed; volatile bool dead;
   internal NetworkSession() {
    if(!admission.Wait(2000))throw new NetworkAdmissionTimeoutException();
    bool spawned=false;
    try {
     job=CreateJob(); // acquire job before spawning; failures cannot orphan an unowned worker
     process=new Process{StartInfo=new ProcessStartInfo(Environment.ProcessPath){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,
      RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true}};
     process.StartInfo.ArgumentList.Add("--network-worker");process.StartInfo.ArgumentList.Add("--session");
     if(!process.Start())throw new IOException("NETWORK_SESSION_START_FAILED");
     spawned=true;Interlocked.Increment(ref started);PeakValue(Interlocked.Increment(ref active));PerfLog.ChildStarted(process);
     if(!AssignProcessToJobObject(job,process.Handle))throw new Win32Exception(Marshal.GetLastWin32Error(),"NETWORK_SESSION_JOB_ASSIGN_FAILED");
     writer=new StreamWriter(process.StandardInput.BaseStream,new UTF8Encoding(false)){AutoFlush=false};
     reader=new StreamReader(process.StandardOutput.BaseStream,new UTF8Encoding(false));
     stderr=ReadBounded(process.StandardError.BaseStream,failure);
     pump=Task.Run(PumpAsync);
    }catch {
     if(spawned){try{process.StandardInput.Close();}catch{}try{TerminateJobObject(job,1);}catch{}try{process.Kill();}catch{}
      Reap(process,job).GetAwaiter().GetResult();Interlocked.Decrement(ref active);Interlocked.Increment(ref drained);}
     writeGate.Dispose();process?.Dispose();job?.Dispose();admission.Release();throw;
    }
   }
   void PumpAsync() {
    try {
     string line;
     while((line=NetworkWorker.ReadLineBounded(reader))!=null) {
      using var doc=JsonDocument.Parse(line);int id=doc.RootElement.GetProperty("Id").GetInt32();
      if(pending.TryRemove(id,out var waiter))waiter.TrySetResult(line);
     }
    }catch{}
    finally{Fail(new IOException("NETWORK_SESSION_EXIT"));}
   }
   internal bool IsDead=>dead;
   void Fail(Exception error) {
    dead=true;
    foreach(var key in pending.Keys)if(pending.TryRemove(key,out var waiter))waiter.TrySetException(error);
   }
   async Task Write(string line,CancellationToken token) {
    await writeGate.WaitAsync(token).ConfigureAwait(false);
    try {
     if(dead)throw new IOException("NETWORK_SESSION_DEAD");
     // Write the entire line atomically so cancelling one RPC cannot truncate a JSON frame on the shared pipe.
     await writer.WriteLineAsync(line).ConfigureAwait(false);
     await writer.FlushAsync().ConfigureAwait(false);
    }finally{writeGate.Release();}
   }
   internal async Task<T> Run<T>(string operation,object payload,int timeoutMs,CancellationToken ct) {
    if(dead)throw new IOException("NETWORK_SESSION_DEAD");
    int id=Interlocked.Increment(ref seq);
    var waiter=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    byte[] request=JsonSerializer.SerializeToUtf8Bytes(new{Id=id,Operation=operation,Payload=payload,Core=Program.EffectiveCore,Program.Gemini,Program.Google,
     DeadlineUnixMs=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()+timeoutMs},EngineChannel.Compact);
    if(request.Length>ProtocolBytes)throw new InvalidDataException("NETWORK_WORKER_INPUT_LIMIT");
    pending[id]=waiter;
    using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(timeoutMs);
    bool answered=false;
    try {
     await Write(Encoding.UTF8.GetString(request),deadline.Token).ConfigureAwait(false);
     string line=await waiter.Task.WaitAsync(deadline.Token).ConfigureAwait(false);answered=true;
     ct.ThrowIfCancellationRequested();
     using var doc=JsonDocument.Parse(line);var root=doc.RootElement;
     if(!root.GetProperty("Ok").GetBoolean()) {
      var error=root.GetProperty("Error");string type=error.GetProperty("Type").GetString(),message=error.GetProperty("Message").GetString();
      switch(type) {
       case nameof(ArgumentException):throw new ArgumentException(message);
       case nameof(InvalidDataException):throw new InvalidDataException(message);
       case nameof(NetworkAdmissionTimeoutException):throw new NetworkAdmissionTimeoutException();
       case nameof(TimeoutException):throw new OperationCanceledException(string.IsNullOrEmpty(message)?"NETWORK_SESSION_OPERATION_TIMEOUT":message);
       case nameof(OperationCanceledException):case nameof(TaskCanceledException):throw new OperationCanceledException(string.IsNullOrEmpty(message)?"NETWORK_SESSION_OPERATION_TIMEOUT":message);
       case nameof(InvalidOperationException):throw new InvalidOperationException(message);
       default:throw new IOException("NETWORK_SESSION_OP_FAILED_"+type+": "+message);
      }
     }
     return JsonSerializer.Deserialize<T>(root.GetProperty("Result").GetRawText(),Program.JsonOptions);
    }catch(OperationCanceledException ex) when(!ct.IsCancellationRequested&&ex is not NetworkAdmissionTimeoutException){throw new OperationCanceledException("NETWORK_SESSION_OPERATION_TIMEOUT");}
    finally {
     pending.TryRemove(id,out _);
     if(!answered&&!dead) {
      // Remove queued work and cancel asynchronous I/O in the worker, not just its parent's waiter.
      using var cancelDeadline=new CancellationTokenSource(250);
      try{await Write(JsonSerializer.Serialize(new{Id=id,Cancel=true}),cancelDeadline.Token).ConfigureAwait(false);}catch{}
     }
    }
   }
   public void Dispose() {
    if(Interlocked.Exchange(ref disposed,1)!=0)return;
    Fail(new IOException("NETWORK_SESSION_CLOSED"));
    try{if(!process.HasExited)TerminateJobObject(job,1);}catch{}
    try{if(!process.HasExited)process.Kill();}catch{}
    Reap(process,job).GetAwaiter().GetResult(); // no terminal accounting until child exit is observed
    bool locked=false;
    try{locked=writeGate.Wait(500);}catch{}
    try{writer.Dispose();}catch{}
    finally{if(locked)try{writeGate.Release();}catch{}}
    Observe(pump).GetAwaiter().GetResult();Observe(stderr).GetAwaiter().GetResult();
    if(failure.Task.IsCompleted)Observe(failure.Task).GetAwaiter().GetResult();
    try{writeGate.Dispose();}catch{}
    reader.Dispose();job.Dispose();process.Dispose();
    Interlocked.Decrement(ref active);Interlocked.Increment(ref drained);admission.Release();
   }
  }

  [StructLayout(LayoutKind.Sequential)]struct BasicLimits {
   public long PerProcessUserTimeLimit,PerJobUserTimeLimit;public uint LimitFlags;
   public UIntPtr MinimumWorkingSetSize,MaximumWorkingSetSize;public uint ActiveProcessLimit;
   public UIntPtr Affinity;public uint PriorityClass,SchedulingClass;
  }
  [StructLayout(LayoutKind.Sequential)]struct IoCounters {public ulong ReadOperationCount,WriteOperationCount,OtherOperationCount,ReadTransferCount,WriteTransferCount,OtherTransferCount;}
  [StructLayout(LayoutKind.Sequential)]struct ExtendedLimits {
   public BasicLimits BasicLimitInformation;public IoCounters IoInfo;
   public UIntPtr ProcessMemoryLimit,JobMemoryLimit,PeakProcessMemoryUsed,PeakJobMemoryUsed;
  }
  [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern SafeFileHandle CreateJobObject(IntPtr attributes,string name);
  [DllImport("kernel32.dll",SetLastError=true)]static extern bool SetInformationJobObject(SafeFileHandle job,int infoClass,ref ExtendedLimits limits,uint length);
  [DllImport("kernel32.dll",SetLastError=true)]internal static extern bool AssignProcessToJobObject(SafeFileHandle job,IntPtr process);
  [DllImport("kernel32.dll",SetLastError=true)]internal static extern bool TerminateJobObject(SafeFileHandle job,uint code);
  internal static SafeFileHandle CreateJob() {
   var job=CreateJobObject(IntPtr.Zero,null);
   if(job.IsInvalid){job.Dispose();throw new Win32Exception(Marshal.GetLastWin32Error(),"NETWORK_WORKER_JOB_CREATE_FAILED");}
   var limits=new ExtendedLimits{BasicLimitInformation=new BasicLimits{LimitFlags=0x2000|0x8,ActiveProcessLimit=1}}; // KILL_ON_JOB_CLOSE | ACTIVE_PROCESS
   if(!SetInformationJobObject(job,9,ref limits,(uint)Marshal.SizeOf<ExtendedLimits>())){int error=Marshal.GetLastWin32Error();job.Dispose();throw new Win32Exception(error,"NETWORK_WORKER_JOB_LIMIT_FAILED");}
   return job;
  }
 }
}
