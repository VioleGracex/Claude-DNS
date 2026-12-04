using System;
using System.IO;
using System.Text.Json;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  // v1.2.0 S2: the engine no longer starts this exe for its read-only network work. It asks the program that
  // started it over two pipes (EngineChannel). These checks stay offline: they exercise the request framing,
  // the scope guard and the route answer. The live transport itself is the command line's own code.
  static void RunEngineChannelTests() {
   Check(EngineChannel.Attached.IsRequest("{\"Svc\":1,\"Id\":1,\"Op\":\"system\"}"),"engine channel: a service request is recognised by its marker at the first byte");
   Check(!EngineChannel.Attached.IsRequest("Exception calling \"Invoke-Engine\": NETWORK_PROBE_FAILED")
    &&!EngineChannel.Attached.IsRequest("")
    &&!EngineChannel.Attached.IsRequest(null)
    &&!EngineChannel.Attached.IsRequest(" {\"Svc\":1,\"Id\":1}"),"engine channel: engine error text is never read as a request");

   var plain=EngineChannel.Scope(Array.Empty<string>());
   var gemini=EngineChannel.Scope(new[]{"--gemini"});
   var browser=EngineChannel.Scope(new[]{"--browser","--no-core"});
   Check(plain.Core&&!plain.Gemini&&!plain.Google&&gemini.Core&&gemini.Gemini&&!gemini.Google&&!browser.Core&&!browser.Gemini&&browser.Google,"engine channel: the engine's scope flags name exactly one catalog group composition");
   Reject(()=>EngineChannel.Scope(new[]{"--no-core"}),"engine channel: a scope that names no service is refused");

   // A request must name the scope composition it belongs to; without it the program would have to guess which
   // host group to probe. The hosts themselves are never taken from the request.
   bool scopeRefused=false;
   try {
    using var doc=JsonDocument.Parse("{\"Svc\":1,\"Id\":1,\"Op\":\"network\",\"Servers\":[\"192.0.2.1\"],\"Template\":\"https://example.invalid/dns-query\"}");
    EngineChannel.Dispatch("network",doc.RootElement);
   }catch(InvalidDataException){scopeRefused=true;}
   Check(scopeRefused,"engine channel: a preflight without its scope flags is refused instead of guessed");

   using(var doc=JsonDocument.Parse("{\"Svc\":1,\"Id\":3,\"Op\":\"system-batch\",\"Hosts\":[\"a\",\"b\",\"c\",\"d\",\"e\",\"f\",\"g\",\"h\",\"i\"],\"Types\":[1],\"Flags\":[]}"))
    Reject(()=>EngineChannel.Dispatch("system-batch",doc.RootElement),"engine channel: the resolver batch keeps the host limit of the command line");
   using(var doc=JsonDocument.Parse("{\"Svc\":1,\"Id\":4,\"Op\":\"system-batch\",\"Hosts\":[\"a\"],\"Types\":[15],\"Flags\":[]}"))
    Reject(()=>EngineChannel.Dispatch("system-batch",doc.RootElement),"engine channel: the resolver batch keeps the record-type limit of the command line");
   using(var doc=JsonDocument.Parse("{\"Svc\":1,\"Id\":5,\"Op\":\"system\",\"Host\":\"host.invalid\",\"Type\":1,\"Flags\":[]}"))
    Reject(()=>EngineChannel.Dispatch("system",doc.RootElement),"engine channel: a resolver question for a host outside the bridge set is refused (same limit as the command line)");

   bool fieldRefused=false;
   try{using var doc=JsonDocument.Parse("{\"Svc\":1,\"Id\":6,\"Op\":\"system\",\"Type\":1}");EngineChannel.Dispatch("system",doc.RootElement);}
   catch(InvalidDataException){fieldRefused=true;}
   Check(fieldRefused,"engine channel: a request without its host field is refused instead of guessed");

   string RouteOf(string json) {
    using var doc=JsonDocument.Parse(json);
    var reply=EngineChannel.Dispatch("route",doc.RootElement);
    var property=reply.GetType().GetProperty("RouteContext");
    return property==null?null:property.GetValue(reply) as string;
   }
   Check(RouteOf("{\"Svc\":1,\"Id\":7,\"Op\":\"route\",\"Servers\":[\"127.0.0.1\",\"127.0.0.2\"]}")==EvidenceContext.RouteContext(new[]{"127.0.0.1","127.0.0.2"}),"engine channel: the route answer is the same projection the window prepared against");
   Check(RouteOf("{\"Svc\":1,\"Id\":8,\"Op\":\"route\",\"Servers\":[\"not-an-address\"]}")==null,"engine channel: an unreadable route answer stays unknown, never a pass");

   bool core=Program.Core,gem=Program.Gemini,google=Program.Google;
   string seen=Program.InScope(false,true,false,()=>Program.Core+"/"+Program.Gemini+"/"+Program.Google);
   Check(seen=="False/True/False"&&Program.Core==core&&Program.Gemini==gem&&Program.Google==google,"engine channel: a scoped answer runs in the engine's scope and the process selection is restored afterwards");
  }
 }
}
