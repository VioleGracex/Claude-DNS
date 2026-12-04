using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;

namespace AntigravityGeminiDns {
 // Local opt-in only. Schema 2 starts at first logger access, not OS process creation.
 // Scope completion means managed call returned, never native worker/callback drain.
 internal static class PerfLog {
  static readonly string path=Environment.GetEnvironmentVariable("AGDNS_PERF");
  static readonly bool enabled=LocalPath();
  static readonly long started=Stopwatch.GetTimestamp();
  static readonly object gate=new object();
  static long serial;
  const long MaxFileBytes=4L*1024*1024;
  static bool LocalPath(){
   try{
    // AG-P0-04: Never honor user-controlled AGDNS_PERF across an elevated/UAC boundary.
    if(Program.IsAdmin())return false;
    if(string.IsNullOrEmpty(path)||path.Length<=3||!char.IsLetter(path[0])||path[1]!=':'||path[2]!='\\'||!Path.IsPathFullyQualified(path))return false;
    if(new DriveInfo(Path.GetPathRoot(path)).DriveType!=DriveType.Fixed)return false;
    if(HasReparsePoint(path))return false;
    return true;
   }catch{return false;}
  }
  static bool HasReparsePoint(string p){
   try{
    string cur=Path.GetFullPath(p);
    while(!string.IsNullOrEmpty(cur)){
     if(File.Exists(cur)||Directory.Exists(cur)){if((File.GetAttributes(cur)&FileAttributes.ReparsePoint)!=0)return true;}
     string parent=Path.GetDirectoryName(cur);
     if(string.IsNullOrEmpty(parent)||string.Equals(parent,cur,StringComparison.OrdinalIgnoreCase))break;
     cur=parent;
    }
    return false;
   }catch{return true;}
  }
  internal static bool On=>enabled;
  internal static void Mark(string name){
   if(!On)return;
   // Existing callers may include catalog/result strings. Only fixed phase labels leave this class.
   string label=name.StartsWith("tab ")?(name.Contains("idle after")?"tab.idle":"tab.applied"):
    name.StartsWith("bench profile done:")?"bench.profile.done":
    name.StartsWith("bench end (")?"bench.end":name.StartsWith("pings begin (")?"pings.begin":
    name=="main"||name=="form ctor begin"||name=="form ctor end"||name=="bench begin"||
    name=="pings end"||name=="status begin"||name=="status end"||name=="smoke.shown"||
    name=="smoke.rendered"||name=="smoke.tab.input"||name=="smoke.tab.rendered"?name:"phase";
   Emit(label,0,0);
  }
  static void Emit(string name,long id,long value){
   try{lock(gate){
    if(HasReparsePoint(path))return;
    if(File.Exists(path)&&new FileInfo(path).Length>=MaxFileBytes)return;
    long ticks=Stopwatch.GetTimestamp()-started;
    File.AppendAllText(path,"2\t"+ticks.ToString(CultureInfo.InvariantCulture)+"\t"+Stopwatch.Frequency.ToString(CultureInfo.InvariantCulture)+"\t"+name+"\t"+id+"\t"+value+Environment.NewLine);
   }}catch{} // Diagnostics must not alter operation outcome.
  }
  internal static IDisposable Request(){return On?new CallScope():null;}
  sealed class CallScope:IDisposable {
   readonly long id=Interlocked.Increment(ref serial);int ended;
   internal CallScope(){Emit("request.call.begin",id,1);}
   public void Dispose(){if(Interlocked.Exchange(ref ended,1)==0)Emit("request.call.end",id,-1);}
  }
  internal static void ChildStarted(Process process){
   if(!On||process==null)return;
   try{
    long id=Interlocked.Increment(ref serial);int ended=0;Emit("child.started",id,1);
    EventHandler done=null;done=(_,__)=>{if(Interlocked.Exchange(ref ended,1)==0)Emit("child.exited",id,-1);};
    process.Exited+=done;process.EnableRaisingEvents=true;if(process.HasExited)done(process,EventArgs.Empty);
   }catch{} // Missing exit observations remain live/unknown, never fabricated as drained.
  }
 }
}
