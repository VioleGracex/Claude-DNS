using System;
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
 // One operation owns one fixed read-only script, process, kill-on-close job and
 // both output pumps. Every capture still asks the script for fresh observations.
 internal sealed class PrepareReader : IAsyncDisposable {
  internal const int ResponseBytes=262144,ErrorBytes=65536;
  static int active,started,drained,requests;
  internal static int Active=>Volatile.Read(ref active);
  internal static int Started=>Volatile.Read(ref started);
  internal static int Drained=>Volatile.Read(ref drained);
  internal static int Requests=>Volatile.Read(ref requests);
  readonly ProcessStartInfo info;
  readonly string nonce;
  readonly Action beforeDispatchVerify;
  readonly SemaphoreSlim serial=new(1,1);
  readonly CancellationTokenSource stopping=new();
  readonly TaskCompletionSource<bool> failure=new(TaskCreationOptions.RunContinuationsAsynchronously);
  Process process;
  SafeFileHandle job;
  Task stdout,stderr,exit,input;
  TaskCompletionSource<byte[]> response;
  long sequence;
  bool spawned,poisoned,disposed;

  internal PrepareReader(ProcessStartInfo info,string nonce,Action beforeDispatchVerify=null) {
   this.info=info??throw new ArgumentNullException(nameof(info));
   if(string.IsNullOrEmpty(nonce)||nonce.Length>128)throw new ArgumentException("PREPARE_SESSION_ID",nameof(nonce));
   foreach(char c in nonce)if(!(c>='a'&&c<='z'||c>='A'&&c<='Z'||c>='0'&&c<='9'||c=='_'||c=='-'))throw new ArgumentException("PREPARE_SESSION_ID",nameof(nonce));
   this.nonce=nonce;this.beforeDispatchVerify=beforeDispatchVerify;
   if(info.UseShellExecute||!info.RedirectStandardInput||!info.RedirectStandardOutput||!info.RedirectStandardError)throw new ArgumentException("PREPARE_SESSION_REDIRECTION",nameof(info));
  }

  internal async Task<string> Capture(CancellationToken ct) {
   if(Volatile.Read(ref disposed))throw new InvalidOperationException("PREPARE_SESSION_CLOSED");
   using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct,stopping.Token);
   deadline.CancelAfter(Program.GuardDeadline);var token=deadline.Token;
   bool entered=false;
   try {
    await serial.WaitAsync(token).ConfigureAwait(false);entered=true;
    if(disposed||poisoned)throw new InvalidOperationException("PREPARE_SESSION_CLOSED");
    token.ThrowIfCancellationRequested();
    Start();
    if(failure.Task.IsCompleted)await failure.Task.ConfigureAwait(false);
    if(exit.IsCompleted)throw new IOException("PREPARE_SESSION_EXIT");
    beforeDispatchVerify?.Invoke();
    token.ThrowIfCancellationRequested();
    long id=checked(++sequence);
    var pending=new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
    if(Interlocked.CompareExchange(ref response,pending,null)!=null)throw new InvalidOperationException("PREPARE_SESSION_OVERLAP");
    byte[] command=Encoding.ASCII.GetBytes(nonce+":"+id+"\n");
    Interlocked.Increment(ref requests);
    input=Send(command);
    await AwaitOwned(input,token).ConfigureAwait(false);
    byte[] bytes=await AwaitResponse(pending.Task,token).ConfigureAwait(false);
    using var document=JsonDocument.Parse(bytes);
    var root=document.RootElement;
    if(root.ValueKind!=JsonValueKind.Object||root.GetProperty("Session").GetString()!=nonce||root.GetProperty("Sequence").GetInt64()!=id||!root.TryGetProperty("Snapshot",out var snapshot)||snapshot.ValueKind!=JsonValueKind.Object)
     throw new InvalidDataException("PREPARE_SESSION_RESPONSE");
    token.ThrowIfCancellationRequested();
    if(failure.Task.IsCompleted)await failure.Task.ConfigureAwait(false);
    return snapshot.GetRawText();
   } catch(Exception error) {
    if(entered){poisoned=true;await Drain(false).ConfigureAwait(false);}
    // A local read deadline is unavailable/WMI evidence, not a user cancel.
    // Preserve the previous one-shot Capture admission/error semantics.
    if(error is OperationCanceledException&&!ct.IsCancellationRequested&&!stopping.IsCancellationRequested)
     throw new FormatException(Recovery.WmiNotResponding,error);
    throw;
   } finally {if(entered)serial.Release();}
  }

  void Start() {
   if(spawned)return;
   job=NetworkLifetime.CreateJob();
   process=new Process{StartInfo=info};
   if(!process.Start())throw new IOException("PREPARE_SESSION_START");
   spawned=true;Interlocked.Increment(ref started);Interlocked.Increment(ref active);PerfLog.ChildStarted(process);
   stdout=ReadResponses(process.StandardOutput.BaseStream);
   stderr=ReadErrors(process.StandardError.BaseStream);
   exit=process.WaitForExitAsync();
   // No stdin is sent before assignment: an orphan in this interval receives EOF.
   if(!NetworkLifetime.AssignProcessToJobObject(job,process.Handle))throw new Win32Exception(Marshal.GetLastWin32Error(),"PREPARE_SESSION_JOB_ASSIGN");
  }
  async Task Send(byte[] command) {
   await process.StandardInput.BaseStream.WriteAsync(command).ConfigureAwait(false);
   await process.StandardInput.BaseStream.FlushAsync().ConfigureAwait(false);
  }
  async Task AwaitOwned(Task task,CancellationToken token) {
   Task first=await Task.WhenAny(task,failure.Task,exit).WaitAsync(token).ConfigureAwait(false);
   if(first==exit)throw new IOException("PREPARE_SESSION_EXIT");
   await first.ConfigureAwait(false);
   await task.ConfigureAwait(false);
  }
  async Task<byte[]> AwaitResponse(Task<byte[]> task,CancellationToken token) {
   await AwaitOwned(task,token).ConfigureAwait(false);
   return await task.ConfigureAwait(false);
  }
  void Fail(Exception error) {
   failure.TrySetException(error);
   // A fault between captures must not leave an idle broken reader alive.
   try{if(spawned&&!process.HasExited)NetworkLifetime.TerminateJobObject(job,1);}catch{}
   try{if(spawned&&!process.HasExited)process.Kill();}catch{}
  }
  async Task ReadResponses(Stream stream) {
   try {
    byte[] buffer=new byte[4096];using var line=new MemoryStream();int n;
    while((n=await stream.ReadAsync(buffer).ConfigureAwait(false))!=0) {
     for(int i=0;i<n;i++) {
      if(buffer[i]==10) {
       var pending=Interlocked.Exchange(ref response,null);
       if(pending==null)throw new InvalidDataException("PREPARE_SESSION_UNSOLICITED_OUTPUT");
       pending.TrySetResult(line.ToArray());line.SetLength(0);
      } else {
       if(line.Length>=ResponseBytes)throw new InvalidDataException("PREPARE_SESSION_OUTPUT_LIMIT");
       line.WriteByte(buffer[i]);
      }
     }
    }
    throw new EndOfStreamException("PREPARE_SESSION_OUTPUT_EOF");
   }catch(Exception error){Fail(error);throw;}
  }
  async Task ReadErrors(Stream stream) {
   try {
    byte[] buffer=new byte[4096];int total=0,n;
    while((n=await stream.ReadAsync(buffer).ConfigureAwait(false))!=0) {
     total=checked(total+n);if(total>ErrorBytes)throw new InvalidDataException("PREPARE_SESSION_STDERR_LIMIT");
    }
   }catch(Exception error){Fail(error);throw;}
  }
  static async Task Observe(Task task){if(task!=null)try{await task.ConfigureAwait(false);}catch{}}
  async Task Drain(bool graceful) {
   if(spawned) {
    try{process.StandardInput.Close();}catch{}
    if(graceful)try{await exit.WaitAsync(TimeSpan.FromMilliseconds(250)).ConfigureAwait(false);}catch{}
    try{if(!process.HasExited)NetworkLifetime.TerminateJobObject(job,1);}catch{}
    try{if(!process.HasExited)process.Kill();}catch{}
    await NetworkLifetime.Reap(process,job).ConfigureAwait(false);
    await Observe(input).ConfigureAwait(false);await Observe(stdout).ConfigureAwait(false);await Observe(stderr).ConfigureAwait(false);await Observe(exit).ConfigureAwait(false);
    spawned=false;Interlocked.Decrement(ref active);Interlocked.Increment(ref drained);
   }
   if(failure.Task.IsCompleted)await Observe(failure.Task).ConfigureAwait(false);
   Interlocked.Exchange(ref response,null);
   process?.Dispose();process=null;job?.Dispose();job=null;
  }
  public async ValueTask DisposeAsync() {
   if(Volatile.Read(ref disposed))return;
   try{stopping.Cancel();}catch(ObjectDisposedException){}
   await serial.WaitAsync().ConfigureAwait(false);
   bool disposeSync=false;
   try {if(disposed)return;disposed=true;poisoned=true;disposeSync=true;await Drain(true).ConfigureAwait(false);}
   finally{serial.Release();if(disposeSync){try{stopping.Dispose();}catch{}try{serial.Dispose();}catch{}}}
  }
 }
}
