using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 // Exactly one cooperating PowerShell process owns each task command. No script body is dispatched until
 // assignment to the single-process kill-on-close job succeeds. A failed wait never retires ownership.
 internal static class StartupProcess {
  internal const int OutputBytes=1024*1024;
  internal readonly record struct Result(int Code,string Out,string Error,bool TimedOut);
  internal static string GatedScript(string script,string nonce) {
   if(!Guid.TryParseExact(nonce,"N",out _))throw new ArgumentException("Invalid startup command nonce");
   return "$ErrorActionPreference='Stop';$ProgressPreference='SilentlyContinue';[Console]::OutputEncoding=New-Object Text.UTF8Encoding $false;"+
    "if([Console]::In.ReadLine() -cne '"+nonce+"'){exit 125};"+script;
  }
  internal static async Task<Result> Run(string script,int timeoutMs,CancellationToken token=default) {
   if(script==null)throw new ArgumentNullException(nameof(script));
   if(timeoutMs<=0)throw new ArgumentOutOfRangeException(nameof(timeoutMs));
   token.ThrowIfCancellationRequested();
   using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(timeoutMs);
   var stop=deadline.Token;string nonce=Guid.NewGuid().ToString("N");
   string encoded=Convert.ToBase64String(Encoding.Unicode.GetBytes(GatedScript(script,nonce)));
   var info=Program.SystemModulesOnly(new ProcessStartInfo(Program.PowerShell,"-NoProfile -NonInteractive -EncodedCommand "+encoded){
    UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,
    RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
    StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8});
   using var job=NetworkLifetime.CreateJob();using var process=new Process{StartInfo=info};
   Task<byte[]> stdout=null,stderr=null;Task input=null,exit=null,finished=null;bool spawned=false;
   var ioFailure=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
   try {
    stop.ThrowIfCancellationRequested();
    if(!process.Start())throw new IOException("STARTUP_COMMAND_START_FAILED");
    spawned=true;PerfLog.ChildStarted(process);
    exit=process.WaitForExitAsync();
    stdout=Read(process.StandardOutput.BaseStream,ioFailure);stderr=Read(process.StandardError.BaseStream,ioFailure);
    if(!NetworkLifetime.AssignProcessToJobObject(job,process.Handle))throw new Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error(),"STARTUP_COMMAND_JOB_ASSIGN_FAILED");
    stop.ThrowIfCancellationRequested();
    input=Dispatch(process,nonce);finished=Task.WhenAll(exit,input,stdout,stderr);
    var stopped=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    using var registration=stop.Register(()=>stopped.TrySetResult(true));
    var first=await Task.WhenAny(finished,ioFailure.Task,stopped.Task).ConfigureAwait(false);
    if(first==finished) {
     await finished.ConfigureAwait(false);
     return new Result(process.ExitCode,Encoding.UTF8.GetString(stdout.Result),Encoding.UTF8.GetString(stderr.Result),false);
    }
    if(first==ioFailure.Task)throw new InvalidDataException("STARTUP_COMMAND_OUTPUT_FAILED");
    throw new OperationCanceledException(stop);
   }catch(OperationCanceledException) when(token.IsCancellationRequested){
    throw new OperationCanceledException(token);
   }catch(OperationCanceledException){
    return new Result(-1,"","",true);
   }finally{
    if(spawned) {
     // Even failure before job assignment is safe: the child still waits for stdin admission.
     try{process.StandardInput.Close();}catch{}
     try{if(!process.HasExited)NetworkLifetime.TerminateJobObject(job,1);}catch{}
     try{if(!process.HasExited)process.Kill();}catch{}
     await NetworkLifetime.Reap(process,job).ConfigureAwait(false);
     // The job admits only this root. Root exit plus complete pipes/input is aggregate ownership proof.
     await Observe(input).ConfigureAwait(false);await Observe(stdout).ConfigureAwait(false);
     await Observe(stderr).ConfigureAwait(false);await Observe(exit).ConfigureAwait(false);
     await Observe(finished).ConfigureAwait(false);
    }
   }
  }
  static async Task Dispatch(Process process,string nonce) {
   try{await process.StandardInput.WriteLineAsync(nonce).ConfigureAwait(false);await process.StandardInput.FlushAsync().ConfigureAwait(false);}
   finally{process.StandardInput.Close();}
  }
  static async Task<byte[]> Read(Stream stream,TaskCompletionSource<bool> failure) {
   try {
    using var data=new MemoryStream();byte[] buffer=new byte[4096];int n;
    while((n=await stream.ReadAsync(buffer).ConfigureAwait(false))>0) {
     if(data.Length+n>OutputBytes)throw new InvalidDataException("STARTUP_COMMAND_OUTPUT_LIMIT");
     data.Write(buffer,0,n);
    }
    return data.ToArray();
   }catch{failure.TrySetResult(true);throw;}
  }
  static async Task Observe(Task task){if(task!=null)try{await task.ConfigureAwait(false);}catch{}}
 }
}
