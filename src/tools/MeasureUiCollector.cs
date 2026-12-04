using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
public static class B4Collector {
 [StructLayout(LayoutKind.Sequential)] public struct IO {public ulong ReadOps,WriteOps,OtherOps,ReadBytes,WriteBytes,OtherBytes;}
 [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetProcessIoCounters(IntPtr h,out IO io);
 [DllImport("user32.dll")] static extern int GetGuiResources(IntPtr h,int flag);
 public sealed class Poll {public double Ms,CpuMs;public long PrivateBytes,WorkingSet;public int Handles,Gdi;public IO Io;public bool IoValid;}
 public sealed class Result {public string Exe,Output,Error;public int Pid,Exit;public bool TimedOut,OutputComplete;public double WallMs;public double? FirstWindowMs,FirstRenderFileMs;public IO FinalIo;public bool FinalIoValid;public List<Poll> Polls=new List<Poll>();}
 public static Result Run(string exe,string png,string perf) {
  var info=new ProcessStartInfo(exe,"--ui-smoke \""+png+"\" --dpi 96"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
  info.EnvironmentVariables.Remove("AGDNS_PERF");if(perf!=null)info.EnvironmentVariables["AGDNS_PERF"]=perf;
  var result=new Result{Exe=exe};var clock=Stopwatch.StartNew();
  using(var p=Process.Start(info)){
   result.Pid=p.Id;var handle=p.Handle;
   var output=p.StandardOutput.ReadToEndAsync();var error=p.StandardError.ReadToEndAsync();
   while(!p.HasExited){
    if(clock.Elapsed.TotalSeconds>60){result.TimedOut=true;p.Kill();p.WaitForExit(1000);break;}
    p.Refresh();
    try {
     var sample=new Poll{Ms=clock.Elapsed.TotalMilliseconds,CpuMs=p.TotalProcessorTime.TotalMilliseconds,PrivateBytes=p.PrivateMemorySize64,WorkingSet=p.WorkingSet64,Handles=p.HandleCount,Gdi=GetGuiResources(handle,0)};
     sample.IoValid=GetProcessIoCounters(handle,out sample.Io);result.Polls.Add(sample);
     if(result.FirstWindowMs==null&&p.MainWindowHandle!=IntPtr.Zero)result.FirstWindowMs=clock.Elapsed.TotalMilliseconds;
    }catch(InvalidOperationException){if(!p.HasExited)throw;}
    if(result.FirstRenderFileMs==null&&File.Exists(png))result.FirstRenderFileMs=clock.Elapsed.TotalMilliseconds;
    Thread.Sleep(10);
   }
   p.WaitForExit(1000);result.WallMs=clock.Elapsed.TotalMilliseconds;result.Exit=result.TimedOut?124:p.HasExited?p.ExitCode:127;
   result.FinalIoValid=GetProcessIoCounters(handle,out result.FinalIo);
   System.Threading.Tasks.Task.WaitAll(new System.Threading.Tasks.Task[]{output,error},1000);
   result.OutputComplete=output.IsCompleted&&error.IsCompleted;
   result.Output=output.IsCompleted?output.GetAwaiter().GetResult():"";result.Error=error.IsCompleted?error.GetAwaiter().GetResult():"Output pipes incomplete";
  }
  return result;
 }
}
