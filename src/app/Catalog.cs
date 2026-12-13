using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AntigravityGeminiDns {
 // Documentary qualification is never a route, consent, capability or live-readiness grant.
 [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
 public sealed class ProviderSourceEvidence {
  public string Url{get;set;}public string RetrievedOn{get;set;}public string SourceDate{get;set;}public string SourceDateKind{get;set;}="UNKNOWN";
  public string Method{get;set;}public string Claim{get;set;}public string Endpoint{get;set;}
  // Only currently bundled addresses explicitly published for DoH, not ordinary DNS.
  public string[] Pins{get;set;}=Array.Empty<string>();
 }
 [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
 public sealed class ProviderTransportEvidence {
  public string ObservedOn{get;set;}public string NetworkId{get;set;}public string Method{get;set;}public string Outcome{get;set;}
  public string Endpoint{get;set;}public string[] Pins{get;set;}=Array.Empty<string>();public string[] Targets{get;set;}=Array.Empty<string>();
  public string RawEvidenceReference{get;set;}public string RawEvidenceHash{get;set;}
 }
 [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
 public sealed class ProviderCatalogEvidence {
  public int Schema{get;set;}public string Level{get;set;}public string OperatorClaim{get;set;}public string ReviewedOn{get;set;}
  public string EndpointPublication{get;set;}public string PinPublication{get;set;}public string Conflict{get;set;}
  public ProviderSourceEvidence[] Sources{get;set;}=Array.Empty<ProviderSourceEvidence>();
  public ProviderTransportEvidence[] Observations{get;set;}=Array.Empty<ProviderTransportEvidence>();
  public string[] HistoricalReferences{get;set;}=Array.Empty<string>();public string[] Limits{get;set;}=Array.Empty<string>();
  static void Text(string s,int max=2048){if(string.IsNullOrWhiteSpace(s)||s.Length>max||s.Any(char.IsControl))throw new FormatException("Invalid catalog evidence text");}
  static DateOnly Date(string s){if(!DateOnly.TryParseExact(s,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var d))throw new FormatException("Invalid catalog evidence date");return d;}
  static bool Hex(string s)=>s!=null&&s.Length==64&&s.All(c=>c>='0'&&c<='9'||c>='A'&&c<='F');
  static void Items<T>(T[] a,int max){if(a==null||a.Length>max||a.Any(x=>x is null))throw new FormatException("Invalid catalog evidence collection");}
  static string Https(string s){Text(s);if(!Uri.TryCreate(s,UriKind.Absolute,out var u)||u.Scheme!="https"||u.UserInfo.Length!=0||u.Fragment.Length!=0)throw new FormatException("Invalid catalog evidence source URL");return u.AbsoluteUri;}
  internal void Validate(ProfileSpec profile,string[] targets) {
   if(Schema!=1||!new[]{"UNKNOWN","LIMITED_EVIDENCE","VERIFIED"}.Contains(Level,StringComparer.Ordinal))throw new FormatException("Unsupported catalog qualification");
   Text(OperatorClaim,160);var reviewed=Date(ReviewedOn);
   if(!new[]{"EXACT","PATH_ONLY","UNKNOWN"}.Contains(EndpointPublication)||!new[]{"FULL","PARTIAL","UNPUBLISHED","OPERATOR_REPORTED_RETIRED_PIN"}.Contains(PinPublication))throw new FormatException("Unsupported publication evidence");
   Items(Sources,8);Items(Observations,16);Items(HistoricalReferences,12);Items(Limits,12);
   foreach(string s in HistoricalReferences.Concat(Limits))Text(s);
   string endpoint=PolicyCompiler.Endpoint(profile.Template);var published=new HashSet<string>(StringComparer.Ordinal);bool exact=false;
   foreach(var source in Sources) {
    Https(source.Url);Text(source.Claim);if(source.Method!="DOC_ONLY"||Date(source.RetrievedOn)>reviewed)throw new FormatException("Invalid documentary evidence method/date");
    if(source.SourceDate==null?source.SourceDateKind!="UNKNOWN":!new[]{"PUBLICATION","UPDATED","PAGE_LABEL"}.Contains(source.SourceDateKind)||Date(source.SourceDate)>Date(source.RetrievedOn))throw new FormatException("Invalid source date/type");
    Items(source.Pins,4);if(source.Pins.Distinct(StringComparer.Ordinal).Count()!=source.Pins.Length||source.Pins.Any(p=>!profile.Servers.Contains(p,StringComparer.Ordinal)))throw new FormatException("Published pin is outside current profile");
    if(source.Endpoint!=null){if(PolicyCompiler.Endpoint(source.Endpoint)!=endpoint)throw new FormatException("Source endpoint mismatch");exact=true;}
    if(source.Pins.Length>0&&source.Endpoint==null)throw new FormatException("DoH pin claim needs exact endpoint");
    published.UnionWith(source.Pins);
   }
   if((EndpointPublication=="EXACT")!=exact)throw new FormatException("Endpoint publication label mismatch");
   if(PinPublication=="FULL"&&published.Count!=profile.Servers.Length||PinPublication=="PARTIAL"&&(published.Count==0||published.Count>=profile.Servers.Length)||PinPublication=="UNPUBLISHED"&&published.Count!=0)throw new FormatException("Pin publication label mismatch");
   if(PinPublication=="OPERATOR_REPORTED_RETIRED_PIN"){Text(Conflict);if(Sources.Length==0)throw new FormatException("Published conflict needs a source");}
   else if(Conflict!=null)Text(Conflict);
   foreach(var observation in Observations) {
    if(Date(observation.ObservedOn)>reviewed||observation.Method!="--bootstrap"||!new[]{"PASSED","UNREACHABLE","UNKNOWN"}.Contains(observation.Outcome))throw new FormatException("Invalid transport evidence method/outcome/date");
    if(observation.NetworkId!=null&&!Hex(observation.NetworkId))throw new FormatException("Network identity must be a canonical opaque hash");
    if(PolicyCompiler.Endpoint(observation.Endpoint)!=endpoint||!Hex(observation.RawEvidenceHash))throw new FormatException("Unbound transport evidence");Text(observation.RawEvidenceReference);
    Items(observation.Pins,4);Items(observation.Targets,128);
    if(observation.Pins.Length==0||observation.Pins.Distinct(StringComparer.Ordinal).Count()!=observation.Pins.Length||observation.Pins.Any(p=>!profile.Servers.Contains(p,StringComparer.Ordinal)))throw new FormatException("Transport pin evidence mismatch");
    foreach(string target in observation.Targets)PolicyNames.Normalize(target);
    if(observation.Targets.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=observation.Targets.Length)throw new FormatException("Duplicate measured target");
   }
   if(Level!="UNKNOWN"&&Sources.Length==0&&Observations.Length==0)throw new FormatException("Qualification has no evidence");
   if(Level=="VERIFIED") {
    // These are structural bounds on reviewed raw receipts, not self-authentication
    // of network independence, operator ownership or application/model success.
    var full=Observations.Where(o=>o.Outcome=="PASSED"&&Hex(o.NetworkId)&&o.Pins.Length==profile.Servers.Length&&targets.All(t=>o.Targets.Any(x=>PolicyNames.Normalize(x)==PolicyNames.Normalize(t)))).ToArray();
    if(full.Select(o=>o.ObservedOn).Distinct().Count()<2||full.Select(o=>o.NetworkId).Distinct().Count()<2||full.Select(o=>o.RawEvidenceHash).Distinct().Count()<2)throw new FormatException("VERIFIED needs two dates, two independent identified networks and distinct bound full-preflight receipts");
   }
  }
  internal static void ValidateJson(JsonElement element,bool inside=false) {
   if(element.ValueKind==JsonValueKind.Object) {
    var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach(var p in element.EnumerateObject()) {bool evidence=p.Name.Equals("evidence",StringComparison.OrdinalIgnoreCase);if((inside||evidence)&&!names.Add(p.Name))throw new FormatException("Duplicate qualification property");ValidateJson(p.Value,inside||evidence);}
   } else if(element.ValueKind==JsonValueKind.Array)foreach(var e in element.EnumerateArray())ValidateJson(e,inside);
  }
  public static string Summary(ProfileSpec profile,bool english) {
   var e=profile?.Evidence;if(e==null)return english?"Catalog evidence: unknown; current operation requires a fresh check.":"Сведения каталога: недостаточно сведений; работа сейчас требует свежей проверки.";
   string level=e.Level=="VERIFIED"?(english?"reviewed technical measurements in the stated conditions":"проверенные технические измерения в указанных условиях"):e.Level=="LIMITED_EVIDENCE"?(english?"limited evidence":"ограниченные сведения"):(english?"unknown":"недостаточно сведений");
   string result=(english?"Catalog evidence: ":"Сведения каталога: ")+level+" ("+e.ReviewedOn+"). "+(english?"Operator publication, not independent identity verification. Current DoH/TLS and service/account/model access are not established by the catalog.":"Публикация оператора, не независимое подтверждение личности. Каталог не подтверждает текущие DoH/TLS и доступ к сервису, аккаунту или модели.");
   if(e.PinPublication=="OPERATOR_REPORTED_RETIRED_PIN")result+=" "+(english?"The operator reports decommissioning of the bundled address; current reachability has not been measured.":"Оператор сообщил об отключении закреплённого адреса; текущая доступность не измерена.");
   return result+" "+string.Join("; ",e.Sources.Select(s=>s.Url));
  }
 }
 public sealed class ProfileSpec {
  public string Id{get;set;}public string Slot{get;set;}public string[] Aliases{get;set;}=new string[0];
  public string Template{get;set;}public string[] Servers{get;set;}=new string[0];
  public string Origin{get;set;}public string Note{get;set;}public string KnownIssue{get;set;}
  public bool Custom{get;set;}
  public ProviderCatalogEvidence Evidence{get;set;}
  // Listed in the catalog but not recommended: "Select best" skips it until a benchmark gives it the "Good" verdict.
  public bool Experimental{get;set;}
  // Reserve pool profiles are hidden behind a compact expand control in the UI by default.
  public bool Reserve{get;set;}
  public string Label=>Id;   // the provider is named by its DNS name only; the slot (P1..) stays in the catalog data
  public string Host=>new Uri(Template).IdnHost;
  public int Port=>new Uri(Template).Port;
 }
 public sealed class PendingProfile {
  public string Id{get;set;}public string Template{get;set;}public string[] Resolved{get;set;}=new string[0];public string Reason{get;set;}
 }
 // A built-in that was removed. Its names are never reused, so an old setting, journal or --profile cannot silently mean another provider.
 public sealed class RetiredProfile {
  public string Id{get;set;}public string Slot{get;set;}public string[] Aliases{get;set;}=new string[0];public string Date{get;set;}public string Reason{get;set;}
 }
 // Versioned provider data (embedded profiles.json). Providers are data, not code: add or change entries there.
 public sealed class ProfileCatalog {
  public int Schema{get;set;}public string Version{get;set;}public string Updated{get;set;}public string Policy{get;set;}
  // The only place the two Google domains and the default profile are defined; Engine.ps1 receives them as parameters (or reads the staged copy of this file).
  public string Default{get;set;}public string[] Targets{get;set;}=new string[0];
  // Optional second set of exact host names for the Gemini web app (measured 2026-10-13 at every catalog provider). Used only when the user picks the «+ Gemini Desktop» level; never a wildcard.
  public string[] GeminiTargets{get;set;}=new string[0];
  public string[] TargetsFor(bool gemini)=>gemini?Targets.Concat(GeminiTargets??new string[0]).ToArray():Targets;
  // "+ Браузер": suffix namespaces (".google.com" = every name under google.com) on top of the core and Gemini hosts. They become NRPT rules only;
  // the provider is still checked (DoH + TLS) on the exact hosts, so the safety rule is the same as for the narrower scopes.
  public string[] GoogleTargets{get;set;}=new string[0];
  public string[] DiscordTargets{get;set;}=new string[0];
  public string[] TargetsForGoogle()=>TargetsFor(true).Concat(GoogleTargets??new string[0]).ToArray();
  public static bool IsSuffix(string t)=>t!=null&&t.StartsWith(".");
  public ProfileSpec DefaultProfile=>Find(Default);
  public ProfileSpec[] Profiles{get;set;}=new ProfileSpec[0];
  public PendingProfile[] Pending{get;set;}=new PendingProfile[0];
  public RetiredProfile[] Retired{get;set;}=new RetiredProfile[0];
  static readonly JsonSerializerOptions Options=new JsonSerializerOptions{PropertyNameCaseInsensitive=true,ReadCommentHandling=JsonCommentHandling.Skip,AllowTrailingCommas=true};
  static ProfileCatalog builtIn;
  public static ProfileCatalog BuiltIn{get{if(builtIn==null){using(var s=typeof(ProfileCatalog).Assembly.GetManifestResourceStream("profiles.json"))using(var r=new StreamReader(s??throw new FileNotFoundException("Embedded resource missing: profiles.json")))builtIn=Parse(r.ReadToEnd());}return builtIn;}}
  public static ProfileCatalog Parse(string json) {
   using(var document=JsonDocument.Parse(json,new JsonDocumentOptions{CommentHandling=JsonCommentHandling.Skip,AllowTrailingCommas=true}))ProviderCatalogEvidence.ValidateJson(document.RootElement);
   var c=JsonSerializer.Deserialize<ProfileCatalog>(json,Options)??throw new FormatException("Empty profile catalog");
   c.Validate();return c;
  }
  public void Validate() {
   if(Schema!=1)throw new FormatException("Unsupported profile catalog schema: "+Schema);
   if(string.IsNullOrWhiteSpace(Version))throw new FormatException("Catalog version missing");
   if(Profiles==null||Profiles.Length==0)throw new FormatException("Catalog has no profiles");
   var every=(Targets??new string[0]).Concat(GeminiTargets??new string[0]).ToArray();
   if(Targets==null||Targets.Length<1||every.Length>8||every.Any(t=>string.IsNullOrWhiteSpace(t)||Uri.CheckHostName(t)!=UriHostNameType.Dns||t.Contains("*")||every.Count(x=>string.Equals(x,t,StringComparison.OrdinalIgnoreCase))>1))throw new FormatException("Catalog targets (with the Gemini set) must list 1..8 distinct DNS host names");
   var g=GoogleTargets??new string[0];
   if(g.Length>12||g.Any(t=>!IsSuffix(t)||t.Length<3||t.Contains("*")||Uri.CheckHostName(t.Substring(1))!=UriHostNameType.Dns||g.Count(x=>string.Equals(x,t,StringComparison.OrdinalIgnoreCase))>1))throw new FormatException("Catalog googleTargets must be 0..12 distinct suffixes like .google.com");
   var d=DiscordTargets??new string[0];
   if(d.Length>8||d.Any(t=>!IsSuffix(t)||t.Length<3||t.Contains("*")||Uri.CheckHostName(t.Substring(1))!=UriHostNameType.Dns||d.Count(x=>string.Equals(x,t,StringComparison.OrdinalIgnoreCase))>1))throw new FormatException("Catalog discordTargets must be 0..8 distinct suffixes like .discord.com");
   var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   foreach(var p in Profiles) {
    if(string.IsNullOrWhiteSpace(p.Id)||p.Id.Length>40)throw new FormatException("Profile id invalid");
    if(!Uri.TryCreate(p.Template??"",UriKind.Absolute,out var u)||u.Scheme!=Uri.UriSchemeHttps||IPAddress.TryParse(u.IdnHost,out _))throw new FormatException("Profile "+p.Id+": DoH template must be an https:// URL with a host name");
    if(p.Servers==null||p.Servers.Length<1||p.Servers.Length>4)throw new FormatException("Profile "+p.Id+": 1..4 pinned server IPs required");
    foreach(string s in p.Servers)if(!IPAddress.TryParse(s,out var ip)||ip.ToString()!=s||!Program.PublicIp(s))throw new FormatException("Profile "+p.Id+": pinned IP is not a canonical public address: "+s);
    if(p.Servers.Distinct().Count()!=p.Servers.Length)throw new FormatException("Profile "+p.Id+": duplicate server");
    p.Evidence?.Validate(p,Targets);
    foreach(string n in new[]{p.Id}.Concat(p.Aliases??new string[0]).Concat(string.IsNullOrEmpty(p.Slot)?new string[0]:new[]{p.Slot}))if(!names.Add(n))throw new FormatException("Duplicate profile name or alias: "+n);
   }
   if(string.IsNullOrWhiteSpace(Default)||Find(Default)==null)throw new FormatException("Catalog default profile is missing or unknown");
   foreach(var p in Pending??new PendingProfile[0])if(string.IsNullOrWhiteSpace(p.Id)||string.IsNullOrWhiteSpace(p.Reason))throw new FormatException("Pending entry needs id and reason");
   foreach(var r in Retired??new RetiredProfile[0]) {
    if(string.IsNullOrWhiteSpace(r.Id)||string.IsNullOrWhiteSpace(r.Reason))throw new FormatException("Retired entry needs id and reason");
    foreach(string n in new[]{r.Id}.Concat(r.Aliases??new string[0]).Concat(string.IsNullOrEmpty(r.Slot)?new string[0]:new[]{r.Slot}))if(!names.Add(n))throw new FormatException("Retired name is still in use: "+n);
   }
  }
  public RetiredProfile FindRetired(string name)=>(Retired??new RetiredProfile[0]).FirstOrDefault(r=>string.Equals(r.Id,name,StringComparison.OrdinalIgnoreCase)||string.Equals(r.Slot,name,StringComparison.OrdinalIgnoreCase)||(r.Aliases??new string[0]).Any(a=>string.Equals(a,name,StringComparison.OrdinalIgnoreCase)));
  public ProfileSpec Find(string name)=>Profiles.FirstOrDefault(p=>string.Equals(p.Id,name,StringComparison.OrdinalIgnoreCase)||string.Equals(p.Slot,name,StringComparison.OrdinalIgnoreCase)||(p.Aliases??new string[0]).Any(a=>string.Equals(a,name,StringComparison.OrdinalIgnoreCase)));
 }
}
