using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 // One request, one read-only operation, then process exit — or, in session mode, many requests inside one process.
 // Entered before any UI/profile/writer routing.
 internal static class NetworkWorker {
  internal static int Run(string[] args) {
   bool session=args.Length==2&&args[1]=="--session";
   if(args.Length!=1&&!session)return 2;
   if(session)return RunSession();
   try {
    // No work before stdin EOF: parent assigns the kill-on-close job before sending the request.
    using var data=new MemoryStream();var buffer=new byte[4096];int n;
    using(var input=Console.OpenStandardInput())while((n=input.Read(buffer,0,buffer.Length))>0){if(data.Length+n>1048576)return 2;data.Write(buffer,0,n);}
    if(data.Length==0)return 2;
    using var doc=JsonDocument.Parse(data.ToArray());var root=doc.RootElement;
    Program.Core=root.GetProperty("Core").GetBoolean();Program.Gemini=root.GetProperty("Gemini").GetBoolean();Program.Google=root.GetProperty("Google").GetBoolean();
    NetworkLifetime.IsWorker=true;
    object result=Dispatch(root.GetProperty("Operation").GetString(),root.GetProperty("Payload"),null).GetAwaiter().GetResult();
    string json=JsonSerializer.Serialize(result,Program.JsonOptions);if(Encoding.UTF8.GetByteCount(json)>1048576)return 2;
    Console.Write(json);return 0;
   }catch(Exception ex){
    try{Console.Error.Write(JsonSerializer.Serialize(new{Type=ex.GetType().Name,Message=ex.Message}));}catch{}
    return 2;
   }
  }

  internal static string ReadLineBounded(StreamReader reader,int maxChars=1048576) {
   var sb=new StringBuilder();int c;
   while((c=reader.Read())!=-1) {
    if(c=='\r') {
     if(reader.Peek()=='\n')reader.Read();
     return CheckedLine(sb);
    }
    if(c=='\n')return CheckedLine(sb);
    sb.Append((char)c);
    if(sb.Length>maxChars)throw new InvalidDataException("NETWORK_WORKER_INPUT_LIMIT");
   }
   return sb.Length>0?CheckedLine(sb):null;
  }

  static string CheckedLine(StringBuilder sb) {
   string line=sb.ToString();if(Encoding.UTF8.GetByteCount(line)>NetworkLifetime.ProtocolBytes)throw new InvalidDataException("NETWORK_WORKER_INPUT_LIMIT");return line;
  }

  // Session mode: line-delimited JSON in and out, one process for a whole operation. The DoH client pool
  // of a single LiveTransport is reused across requests, which is what makes this cheaper than a process
  // per query; every request still carries its own endpoint/pin/TLS context.
  static int RunSession() {
   try{RunSessionAsync().GetAwaiter().GetResult();return 0;}
   catch(Exception ex){try{Console.Error.Write(JsonSerializer.Serialize(new{Type=ex.GetType().Name,Message=ex.Message}));}catch{}return 2;}
  }
  static async Task RunSessionAsync() {
   NetworkLifetime.IsWorker=true;
   using var input=new StreamReader(Console.OpenStandardInput(),new UTF8Encoding(false));
   using var output=new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false));
   using var live=new LiveTransport();using var gate=new SemaphoreSlim(16);
   var requests=new Dictionary<int,CancellationTokenSource>();var tasks=new List<Task>();var outputGate=new object();
   async Task Execute(int id,JsonElement root,CancellationTokenSource cancel) {
    string reply;
    try {
     try { await gate.WaitAsync(cancel.Token).ConfigureAwait(false); }
     catch(OperationCanceledException) { throw new NetworkAdmissionTimeoutException(); }
     try {
      cancel.Token.ThrowIfCancellationRequested();
      object result=await Program.InScopeAsync(root.GetProperty("Core").GetBoolean(),root.GetProperty("Gemini").GetBoolean(),root.GetProperty("Google").GetBoolean(),
       ()=>Dispatch(root.GetProperty("Operation").GetString(),root.GetProperty("Payload"),live,cancel.Token)).ConfigureAwait(false);
      cancel.Token.ThrowIfCancellationRequested();
      reply=JsonSerializer.Serialize(new{Id=id,Ok=true,Result=result},EngineChannel.Compact);
      if(Encoding.UTF8.GetByteCount(reply)>NetworkLifetime.ProtocolBytes)throw new InvalidDataException("NETWORK_WORKER_OUTPUT_LIMIT");
     }finally{gate.Release();}
    }catch(Exception ex){reply=JsonSerializer.Serialize(new{Id=id,Ok=false,Error=new{Type=ex.GetType().Name,Message=ex.Message}},EngineChannel.Compact);}
    try{lock(outputGate){output.WriteLine(reply);output.Flush();}}
    finally{lock(requests){requests.Remove(id);cancel.Dispose();}}
   }
   try {
    string line;
    while((line=ReadLineBounded(input))!=null) {
     if(line.Length==0)continue;
     using var doc=JsonDocument.Parse(line);var root=doc.RootElement;int id=root.GetProperty("Id").GetInt32();
     if(root.TryGetProperty("Cancel",out var isCancel)&&isCancel.GetBoolean()) {
      lock(requests){if(requests.TryGetValue(id,out var cancel))cancel.Cancel();}continue;
     }
     long remaining=root.GetProperty("DeadlineUnixMs").GetInt64()-DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
     var cts=new CancellationTokenSource();if(remaining<=0)cts.Cancel();else cts.CancelAfter(TimeSpan.FromMilliseconds(Math.Min(remaining,int.MaxValue)));
     lock(requests){if(requests.Count>=256||requests.ContainsKey(id)){cts.Dispose();throw new InvalidDataException("NETWORK_SESSION_REQUEST_LIMIT");}requests.Add(id,cts);}
     var request=root.Clone();tasks.RemoveAll(t=>t.IsCompletedSuccessfully);
     tasks.Add(Task.Run(()=>Execute(id,request,cts)));
    }
   }finally {
    lock(requests){foreach(var cancel in requests.Values)cancel.Cancel();}
    await Task.WhenAll(tasks).ConfigureAwait(false);
   }
  }

  static async Task<object> Dispatch(string operation,JsonElement p,LiveTransport session,CancellationToken ct=default) {
   string S(string name)=>p.GetProperty(name).GetString();int I(string name)=>p.GetProperty(name).GetInt32();
   switch(operation) {
    case "system":return Wire.SystemQuery(S("Host"),I("Type"));
    case "resolve":return await new LiveBootstrapNet().SystemResolve(S("Host"),ct);
    case "tls":return await Probing.TlsAsync(S("Ip"),I("Port"),S("Sni"),I("TimeoutMs"),ct);
    case "head":return await Program.Tls(S("Ip"),S("Host"),ct);
    case "doh":return Wire.Doh(S("Host"),I("Type"),S("Server"),I("Timeout"),S("Template"));
    case "candidate":return await Program.CheckCandidate(S("Ip"),S("Template"),p.GetProperty("IncludePlain").GetBoolean(),ct,session);
    case "query": {
     var owned=session==null?new LiveTransport():null;
     try{return await ((IBenchTransport)session??owned).QueryAsync(p.GetProperty("Profile").Deserialize<ProfileSpec>(Program.JsonOptions),S("Server"),S("Host"),I("Type"),I("TimeoutMs"),ct);}
     finally{owned?.Dispose();}
    }
    case "scenario-resolve":return await new LiveScenarioTransport(S("Profile")).Resolve(S("Host"),I("Type"),ct);
    case "scenario-modern":return await new LiveScenarioTransport(S("Profile")).Modern(S("Host"),I("Type"),ct);
    case "scenario-head":return await new LiveScenarioTransport(S("Profile")).Head(S("Host"),IPAddress.Parse(S("Address")),ct);
    // Deterministic read-only process fixture: no socket, profile, filesystem, or child access.
    case "drain-fixture":int delay=I("Delay");if(delay<0||delay>30000)throw new ArgumentException();Thread.Sleep(delay);return "TERMINAL";
#if TESTS
    case "session-fixture":await Task.Delay(I("Delay"),ct);return S("Value");
    case "scope-fixture":await Task.Delay(I("Delay"),ct);return Program.Core+"/"+Program.Gemini+"/"+Program.Google;
#endif
    default:throw new ArgumentException("Unknown read-only operation");
   }
  }
 }
}
