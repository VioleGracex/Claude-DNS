using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  static string StartupLiteral(string value)=>"'"+value.Replace("'","''")+"'";
  static string StartupFixtureRoot(string nonce)=>Path.Combine(Path.GetTempPath(),"agdns-startup-process-"+nonce);
  internal static int StartupRunnerParentFixture(string nonce) {
   if(!Guid.TryParseExact(nonce,"N",out _))throw new ArgumentException("Fixture nonce");
   string root=StartupFixtureRoot(nonce);Directory.CreateDirectory(root);string pid=Path.Combine(root,"pid.txt");
   if(File.Exists(pid))throw new IOException("Fresh fixture required");
   var work=StartupProcess.Run("[IO.File]::WriteAllText("+StartupLiteral(pid)+",[string]$PID);Start-Sleep -Seconds 60",60000);
   var clock=Stopwatch.StartNew();
   while(!File.Exists(pid)&&!work.IsCompleted&&clock.ElapsedMilliseconds<20000)Thread.Sleep(10);
   if(!File.Exists(pid))throw new Exception("Parent fixture child did not enter");
   Console.WriteLine("STARTUP_PARENT_CHILD "+File.ReadAllText(pid));Console.Out.Flush();
   if(Console.ReadLine()!=nonce+":exit")Environment.Exit(8);
   // Intentionally no managed disposal: the OS must kill the admitted child on parent death.
   Environment.Exit(0);return 0;
  }
  public static int RunStartupProcessContracts(string productAssembly=null) {
   try {
    string nonce=Guid.NewGuid().ToString("N"),root=StartupFixtureRoot(nonce);Directory.CreateDirectory(root);
    Console.WriteLine("STARTUP_PROCESS_FIXTURE_RETAINED "+root);
    var normal=StartupProcess.Run("[Console]::Out.Write('тест');[Console]::Error.Write('err');exit 7",20000).GetAwaiter().GetResult();
    Check(normal.Code==7&&normal.Out=="тест"&&normal.Error=="err"&&!normal.TimedOut,"startup runner: exact nonzero exit and concurrent UTF8 output/error");
    string absent=Path.Combine(root,"never.txt");using(var stop=new CancellationTokenSource()) {
     stop.Cancel();bool cancelled=false;
     try{StartupProcess.Run("[IO.File]::WriteAllText("+StartupLiteral(absent)+",'bad')",20000,stop.Token).GetAwaiter().GetResult();}
     catch(OperationCanceledException e){cancelled=e.CancellationToken==stop.Token;}
     Check(cancelled&&!File.Exists(absent),"startup runner: pre-cancel refuses before script admission");
    }
    string gated=StartupProcess.GatedScript("[IO.File]::WriteAllText("+StartupLiteral(absent)+",'bad')",nonce);
    var info=Program.SystemModulesOnly(new ProcessStartInfo(Program.PowerShell,"-NoProfile -NonInteractive -EncodedCommand "+Convert.ToBase64String(Encoding.Unicode.GetBytes(gated))){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true});
    using(var child=Process.Start(info)) {
     var output=child.StandardOutput.ReadToEndAsync();var errors=child.StandardError.ReadToEndAsync();child.StandardInput.Close();
     if(!child.WaitForExit(15000)){child.Kill();child.WaitForExit();throw new TimeoutException("Undispatched fixture did not stop");}
     Task.WhenAll(output,errors).GetAwaiter().GetResult();
     Check(child.ExitCode==125&&!File.Exists(absent),"startup runner: stdin EOF before nonce never executes body");
    }
    foreach(bool error in new[]{false,true}) {
     string outputPid=Path.Combine(root,"overflow-"+error+"-pid.txt"),go=Path.Combine(root,"overflow-"+error+"-go.txt");
     using var stop=new CancellationTokenSource();
     var work=StartupProcess.Run("[IO.File]::WriteAllText("+StartupLiteral(outputPid)+",[string]$PID);while(-not [IO.File]::Exists("+StartupLiteral(go)+")){Start-Sleep -Milliseconds 10};[Console]::"+(error?"Error":"Out")+".Write(('x'*"+(StartupProcess.OutputBytes+1)+"));Start-Sleep -Seconds 60",20000,stop.Token);
     try {
      WaitStartupPid(outputPid,work);using var child=Process.GetProcessById(int.Parse(File.ReadAllText(outputPid)));_=child.Handle;
      File.WriteAllText(go,"go");bool refused=false;
      try{work.GetAwaiter().GetResult();}catch(InvalidDataException){refused=true;}
      Check(refused&&child.HasExited,"startup runner: bounded stream overflow drains exact child then fails closed "+error);
     }finally{stop.Cancel();try{work.GetAwaiter().GetResult();}catch{}}
    }
    string timeoutPid=Path.Combine(root,"timeout-pid.txt");
    var timed=StartupProcess.Run("[IO.File]::WriteAllText("+StartupLiteral(timeoutPid)+",[string]$PID);Start-Sleep -Seconds 60",5000);
    try {
     WaitStartupPid(timeoutPid,timed);using var child=Process.GetProcessById(int.Parse(File.ReadAllText(timeoutPid)));_=child.Handle;
     var timeout=timed.GetAwaiter().GetResult();
     Check(timeout.Code==-1&&timeout.TimedOut&&timeout.Out==""&&child.HasExited,"startup runner: deadline returns timeout only after exact admitted child exited");
    }finally{try{timed.GetAwaiter().GetResult();}catch{}}
    string pidFile=Path.Combine(root,"cancel-pid.txt");
    using(var stop=new CancellationTokenSource()) {
     var work=StartupProcess.Run("[IO.File]::WriteAllText("+StartupLiteral(pidFile)+",[string]$PID);Start-Sleep -Seconds 60",20000,stop.Token);
     try {
      WaitStartupPid(pidFile,work);using var child=Process.GetProcessById(int.Parse(File.ReadAllText(pidFile)));_ =child.Handle;
      stop.Cancel();bool cancelled=false;try{work.GetAwaiter().GetResult();}catch(OperationCanceledException e){cancelled=e.CancellationToken==stop.Token;}
      Check(cancelled&&child.HasExited,"startup runner: cancellation returns only after exact admitted child exited");
     }finally{stop.Cancel();try{work.GetAwaiter().GetResult();}catch(OperationCanceledException){}}
    }
    string lockedPid=Path.Combine(root,"lock-pid.txt"),lockPath=Path.Combine(root,"startup.lock");
    var locked=Task.Run(()=>ElevatedStartup.WithExclusiveFile(lockPath,()=>StartupProcess.Run("[IO.File]::WriteAllText("+StartupLiteral(lockedPid)+",[string]$PID);Start-Sleep -Seconds 60",5000).GetAwaiter().GetResult().Code));
    try {
     WaitStartupPid(lockedPid,locked);
     using var child=Process.GetProcessById(int.Parse(File.ReadAllText(lockedPid)));
     _=child.Handle;int entries=0;int competing=ElevatedStartup.WithExclusiveFile(lockPath,()=>{entries++;return 0;});
     Check(competing==ElevatedStartup.TaskFailed&&entries==0,"startup runner: mutation lock stays held while admitted child runs");
     int result=locked.GetAwaiter().GetResult();
     Check(result==-1&&child.HasExited&&ElevatedStartup.WithExclusiveFile(lockPath,()=>0)==0,"startup runner: next mutation admitted only after timed-out child is terminal");
    }finally{try{locked.GetAwaiter().GetResult();}catch{}}
    using(var control=Process.Start(new ProcessStartInfo(Environment.ProcessPath,"--version"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true})) {
     var output=control.StandardOutput.ReadToEndAsync();var errors=control.StandardError.ReadToEndAsync();control.WaitForExit();Task.WhenAll(output,errors).GetAwaiter().GetResult();
     Check(control.ExitCode==0,"startup runner: descendant fixture executable works outside single-process job");
    }
    string spawn="$i=New-Object Diagnostics.ProcessStartInfo;$i.FileName="+StartupLiteral(Environment.ProcessPath)+";$i.Arguments='--version';$i.UseShellExecute=$false;$i.CreateNoWindow=$true;try{$p=[Diagnostics.Process]::Start($i);$p.WaitForExit();[Console]::Write('ALLOWED');exit 9}catch{[Console]::Write('BLOCKED');exit 0}";
    var blocked=StartupProcess.Run(spawn,20000).GetAwaiter().GetResult();
    Check(blocked.Code==0&&blocked.Out=="BLOCKED","startup runner: existing job limit blocks descendants rather than guessing tree termination");
    RunStartupParentDeathContract();
    RunStartupTaskScriptContracts(root);
    if(productAssembly!=null)CheckStartupRunnerProductBoundary(productAssembly);
    Console.WriteLine("STARTUP_PROCESS_BOUNDARY_PASS "+passed);return 0;
   }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
  }
  static void WaitStartupPid(string file,Task task) {
   var clock=Stopwatch.StartNew();while(!File.Exists(file)&&!task.IsCompleted&&clock.ElapsedMilliseconds<10000)Thread.Sleep(10);
   if(!File.Exists(file))throw new Exception("Owned startup fixture never entered");
  }
  static void RunStartupParentDeathContract() {
   string nonce=Guid.NewGuid().ToString("N");Directory.CreateDirectory(StartupFixtureRoot(nonce));
   var info=new ProcessStartInfo(Environment.ProcessPath){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
   info.ArgumentList.Add("--startup-runner-parent-fixture");info.ArgumentList.Add(nonce);
   using var parent=Process.Start(info);var errors=parent.StandardError.ReadToEndAsync();
   try {
    string line=parent.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(25)).GetAwaiter().GetResult();
    if(line==null||!line.StartsWith("STARTUP_PARENT_CHILD ",StringComparison.Ordinal))throw new Exception("Parent fixture handshake");
    using var child=Process.GetProcessById(int.Parse(line.Substring("STARTUP_PARENT_CHILD ".Length)));_=child.Handle;
    parent.StandardInput.WriteLine(nonce+":exit");parent.StandardInput.Flush();parent.StandardInput.Close();
    if(!parent.WaitForExit(10000))throw new TimeoutException("Parent fixture did not exit");
    Check(parent.ExitCode==0&&child.WaitForExit(10000)&&child.HasExited,"startup runner: parent death without managed disposal kills exact child through job");
   }finally {
    if(!parent.HasExited){parent.Kill(true);parent.WaitForExit();}
    errors.GetAwaiter().GetResult();
   }
  }
  static void RunStartupTaskScriptContracts(string root) {
   const string sid="S-1-5-21-1-2-3-4";string xml=Path.Combine(root,"o'k.xml");File.WriteAllText(xml,"fixture-xml",Encoding.Unicode);
   string fake=@"$script:f=[pscustomobject]@{};
$script:f|Add-Member ScriptMethod RegisterTask {param($name,$xml,$flags,$user,$password,$logon,$sddl) if($name -ne 'Antigravity-Gemini DNS Elevated Logon' -or $xml -ne 'fixture-xml' -or $user -ne 'S-1-5-21-1-2-3-4' -or $null -ne $password -or $null -ne $sddl){throw 'argument mismatch'};[Console]::Write('CREATE:'+$flags+':'+$logon)};
$script:f|Add-Member ScriptMethod DeleteTask {param($name,$flags) if($name -ne 'Antigravity-Gemini DNS Elevated Logon' -or $flags -ne 0){throw 'delete mismatch'};[Console]::Write('DELETE')};
$script:s=[pscustomobject]@{};$script:s|Add-Member ScriptMethod Connect {};
$script:s|Add-Member ScriptMethod GetFolder {param($path)if($path -ne '\'){throw 'folder mismatch'};return $script:f};";
   foreach(var test in new[]{(Create:true,Replace:false,Expected:"CREATE:2:3"),(Create:true,Replace:true,Expected:"CREATE:6:3"),(Create:false,Replace:false,Expected:"DELETE")}) {
    string script=ElevatedStartup.TaskCommand(test.Create,sid,xml,test.Replace),factory="$s=New-Object -ComObject 'Schedule.Service';";
    if(script.Split(new[]{factory},StringSplitOptions.None).Length!=2)throw new Exception("Exact sole COM factory required");
    script=script.Replace(factory,"$s=$script:s;");
    // Never send a real scheduler COM factory into this host fixture.
    if(script.Contains("ComObject",StringComparison.OrdinalIgnoreCase)||script.Contains("Schedule.Service",StringComparison.OrdinalIgnoreCase)||script.Contains("New-Object",StringComparison.OrdinalIgnoreCase))throw new Exception("Native COM factory survived fixture substitution");
    var result=StartupProcess.Run(fake+script,20000).GetAwaiter().GetResult();
    Check(result.Code==0&&result.Out==test.Expected,"startup runner: actual command body keeps documented task flags/SID/XML/interactive/null-password "+test.Expected);
   }
  }
  static void CheckStartupRunnerProductBoundary(string file) {
   var context=new AssemblyLoadContext("startup-process-"+Guid.NewGuid().ToString("N"),true);
   try {
    var assembly=context.LoadFromAssemblyPath(Path.GetFullPath(file));const BindingFlags flags=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    var startup=assembly.GetType("AntigravityGeminiDns.ElevatedStartup",true);var run=startup.GetMethod("Run",flags);
    Check(B003IL(run).Any(i=>i.Operand is MethodBase m&&m.DeclaringType.FullName=="AntigravityGeminiDns.StartupProcess"&&m.Name=="Run"),"startup product boundary: nested commands use owned startup runner");
    Check(!B003IL(run).Any(i=>i.Operand is MethodBase m&&m.DeclaringType==typeof(Process)&&m.Name=="Kill"),"startup product boundary: legacy tree-kill-and-return removed");
    var runner=assembly.GetType("AntigravityGeminiDns.StartupProcess",true);
    Check((int)runner.GetField("OutputBytes",flags).GetRawConstantValue()==1024*1024,"startup product boundary: compiled output bound is one MiB per stream");
    var state=runner.GetMethod("Run",flags).GetCustomAttribute<System.Runtime.CompilerServices.AsyncStateMachineAttribute>().StateMachineType;
    var move=state.GetMethod("MoveNext",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic);
    var calls=B003IL(move).Where(i=>i.Operand is MethodBase).Select(i=>(MethodBase)i.Operand).ToArray();
    foreach(string method in new[]{"CreateJob","AssignProcessToJobObject","Reap"})
     Check(calls.Any(m=>m.DeclaringType.FullName=="AntigravityGeminiDns.NetworkLifetime"&&m.Name==method),"startup product boundary: compiled ownership uses "+method);
    foreach(string method in new[]{"GatedScript","Dispatch","Read","Observe"})
     Check(calls.Any(m=>m.DeclaringType==runner&&m.Name==method),"startup product boundary: compiled lifetime uses "+method);
    var taskCommand=startup.GetMethod("TaskCommand",flags);
    foreach(var test in new[]{(Create:true,Replace:false),(Create:true,Replace:true),(Create:false,Replace:false)})
     Check((string)taskCommand.Invoke(null,new object[]{test.Create,"S-1-5-21-1-2-3-4","o'k.xml",test.Replace})==ElevatedStartup.TaskCommand(test.Create,"S-1-5-21-1-2-3-4","o'k.xml",test.Replace),"startup product boundary: actual product task script matches safe fixture body "+test);
    Check(assembly.GetType("AntigravityGeminiDns.OfflineTests",false)==null,"startup product boundary: safe fixtures stay out of product");
   }finally{context.Unload();}
  }
 }
}
