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
 // The engine used to start this exe for every read-only network question of an operation
 // (`& $script:Exe --network`, `--system-dns-batch`, `--system-dns`, `--route-context`): one more process,
 // one more JSON round trip and, for the batch, one worker process per queried host. The program that
 // starts the engine now answers those questions itself, in its own process, over the two pipes the engine
 // already owns:
 //
 //   engine -> program, one JSON line on stderr:  {"Svc":1,"Id":n,"Op":"...",...}
 //   program -> engine, one JSON line on stdin:   {"Id":n,"Ok":true,"Svc":1,"Result":...}
 //
 // The answers come from exactly the same code (Program.Network/CheckCandidate, Wire.SystemQuery,
 // EvidenceContext.RouteContext) and from the one network worker session of the operation, so a connect or
 // a diagnose returns the same verdict on the same inputs. stdout of the engine stays the result channel;
 // stderr carries requests and, between them, the engine's own error text, which is kept for the caller.
 internal static class EngineChannel {
  internal const int Version=1;
  // Both directions are bounded like the worker protocol: a request or an answer never exceeds 1 MiB.
  internal const int MaximumLine=1024*1024;
  internal static readonly JsonSerializerOptions Compact=new JsonSerializerOptions{IncludeFields=true};
  const string RequestPrefix="{\"Svc\":";

  internal sealed class Attached:IDisposable {
   readonly Process process; readonly Task pump; readonly StringBuilder errors=new StringBuilder(); readonly object writeGate=new object();
   IDisposable session; bool closed; int disposed;
   internal Attached(Process process) { this.process=process;pump=Task.Run(PumpAsync); }
   // Everything the engine wrote to stderr that was not a service request: the terminating error text.
   internal string Errors {
    get {if(!pump.IsCompleted){try{pump.Wait(2000);}catch{}}lock(errors)return errors.ToString();}
   }
   internal Task Completion=>pump;
   // One read-only network worker for the whole engine run: every preflight query, TLS check and resolver
   // question of the operation goes through the same session, so an operation keeps the process count S1 set.
   void EnsureSession(JsonElement root) {
    lock(writeGate) {
     if(closed||Volatile.Read(ref disposed)!=0)throw new IOException("ENGINE_SERVICE_CLOSED");
     if(session!=null&&!NetworkLifetime.IsCurrentSessionDead)return;
     if(session!=null){try{session.Dispose();}catch{}session=null;}
     var scope=RequestedScope(root);
     session=Program.InScope(scope.Core,scope.Gemini,scope.Google,()=>NetworkLifetime.OpenSession());
    }
   }
   // Only the marker at the very first byte makes a line a request: PowerShell's own error text never
   // starts like that, and a truncated request can never be mistaken for the engine's error output.
   internal static bool IsRequest(string line)=>line!=null&&line.StartsWith(RequestPrefix,StringComparison.Ordinal);

   async Task PumpAsync() {
    try {
     string line;
     while((line=await process.StandardError.ReadLineAsync().ConfigureAwait(false))!=null) {
      if(!IsRequest(line)){lock(errors)errors.AppendLine(line);continue;}
      Answer(line);
     }
    }catch{}
   }
   void Answer(string line) {
    int id=0;object result=null;string error=null;bool ok=false;
    try {
     if(line.Length>MaximumLine)throw new InvalidDataException("ENGINE_SERVICE_INPUT_LIMIT");
     using var doc=JsonDocument.Parse(line);
     var root=doc.RootElement;
     if(root.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("ENGINE_SERVICE_FRAME");
     if(root.TryGetProperty("Id",out var idElement)&&idElement.ValueKind==JsonValueKind.Number)id=idElement.GetInt32();
     string operation=root.TryGetProperty("Op",out var opElement)&&opElement.ValueKind==JsonValueKind.String?opElement.GetString():null;
     if(operation=="system"||operation=="system-batch"||operation=="network")EnsureSession(root);
     result=Dispatch(operation,root);ok=true;
    }catch(Exception ex){error=Describe(ex);}
    Write(new{Id=id,Ok=ok,Svc=Version,Result=result,Error=ok?null:error});
   }
   void Write(object envelope) {
    string json;
    try{json=JsonSerializer.Serialize(envelope,Compact);}
    catch(Exception ex){json=JsonSerializer.Serialize(new{Id=0,Ok=false,Svc=Version,Error=Describe(ex)},Compact);}
    // A truncated answer would read as an unreadable one: refuse with a named error instead.
    if(json.Length>MaximumLine)json=JsonSerializer.Serialize(new{Id=0,Ok=false,Svc=Version,Error="ENGINE_SERVICE_OUTPUT_LIMIT"},Compact);
    lock(writeGate) {
     if(closed)return;
     try{process.StandardInput.WriteLine(json);process.StandardInput.Flush();}
     catch{closed=true;}
    }
   }
   public void Dispose() {
    if(Interlocked.Exchange(ref disposed,1)!=0)return;
    lock(writeGate){closed=true;try{process.StandardInput.Close();}catch{}}
    if(!pump.IsCompleted){try{pump.Wait(500);}catch{}}
    var owned=Interlocked.Exchange(ref session,null);try{owned?.Dispose();}catch{}
   }
  }

  static string Describe(Exception ex)=>ex.GetType().Name+": "+ex.Message;
  static InvalidDataException Frame(string name)=>new InvalidDataException("ENGINE_SERVICE_FIELD: "+name);

  static string Text(JsonElement root,string name) {
   if(!root.TryGetProperty(name,out var value)||value.ValueKind!=JsonValueKind.String)throw Frame(name);
   return value.GetString();
  }
  static string[] Texts(JsonElement root,string name) {
   if(!root.TryGetProperty(name,out var value)||value.ValueKind!=JsonValueKind.Array)throw Frame(name);
   var list=new List<string>();
   foreach(var item in value.EnumerateArray()) {
    if(item.ValueKind!=JsonValueKind.String)throw Frame(name);
    list.Add(item.GetString());
   }
   return list.ToArray();
  }
  static int Integer(JsonElement root,string name) {
   if(!root.TryGetProperty(name,out var value)||value.ValueKind!=JsonValueKind.Number)throw Frame(name);
   return value.GetInt32();
  }
  static int[] Integers(JsonElement root,string name) {
   if(!root.TryGetProperty(name,out var value)||value.ValueKind!=JsonValueKind.Array)throw Frame(name);
   var list=new List<int>();
   foreach(var item in value.EnumerateArray()) {
    if(item.ValueKind!=JsonValueKind.Number)throw Frame(name);
    list.Add(item.GetInt32());
   }
   return list.ToArray();
  }
  // The flags the engine derives from its own catalog scope (Get-GeminiArgs): they name exactly the target
  // group composition, so the program can run the preflight for the scope the engine is working on instead
  // of guessing it. At least one service is always selected, as in the window.
  internal static (bool Core,bool Gemini,bool Google) Scope(string[] flags) {
   bool gemini=flags.Contains("--gemini",StringComparer.Ordinal),google=flags.Contains("--browser",StringComparer.Ordinal),core=!flags.Contains("--no-core",StringComparer.Ordinal);
   if(!core&&!gemini&&!google)throw new ArgumentException("ENGINE_SERVICE_SCOPE");
   return (core,gemini,google);
  }

  // One read-only operation. Every answer is produced by the same code the CLI entry points use, with the
  // same input limits, so the engine cannot ask for anything the command line could not ask for.
  internal static object Dispatch(string operation,JsonElement root) {
   switch(operation) {
    case "system": {
     var host=Text(root,"Host");int type=Integer(root,"Type");
     var (core,gemini,google)=RequestedScope(root);
     return Program.InScope(core,gemini,google,()=>Wire.SystemQuery(host,type));
    }
    case "system-batch": {
     string[] hosts=Texts(root,"Hosts");int[] types=Integers(root,"Types");
     if(hosts.Length<1||hosts.Length>8)throw new ArgumentException("--system-dns-batch <host,host...> <A|AAAA|A,AAAA>");
     if(types.Length<1||types.Any(t=>t!=1&&t!=28))throw new ArgumentException("type");
     var (core,gemini,google)=RequestedScope(root);
     return Program.InScope(core,gemini,google,()=>{
      var jobs=hosts.Distinct(StringComparer.OrdinalIgnoreCase).SelectMany(h=>types.Distinct().Select(t=>Task.Run(()=>Wire.SystemQuery(h,t)))).ToArray();
      return Task.WhenAll(jobs).GetAwaiter().GetResult();
     });
    }
    case "network": {
     var (core,gemini,google)=RequestedScope(root);
     var servers=Texts(root,"Servers");
     string template=Text(root,"Template");
     bool includePlain=root.TryGetProperty("IncludePlain",out var plain)&&plain.ValueKind==JsonValueKind.True;
     return Program.InScope(core,gemini,google,()=>Program.Network(servers.Length>0?servers:null,string.IsNullOrWhiteSpace(template)?null:template,includePlain).GetAwaiter().GetResult());
    }
    case "route":return new{RouteContext=EvidenceContext.RouteContext(Texts(root,"Servers"))};
    default:throw new ArgumentException("Unknown read-only operation");
   }
  }

  // The scope the engine works on. The flags name one catalog group composition, which is exactly the capability
  // the engine had when it called the command line with --gemini/--browser/--no-core; the hosts themselves are
  // never named by the request, so a foreign name has no path into a probe.
  static (bool Core,bool Gemini,bool Google) RequestedScope(JsonElement root)=>Scope(Texts(root,"Flags"));
 }
}
