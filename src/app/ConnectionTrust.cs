using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using Microsoft.Win32;

namespace AntigravityGeminiDns {
 // Legacy values are migration inputs, never semantic permission. A persistent
 // boundary is separate from the fresh, exact compiler grant for each preview.
 public static class ConnectionTrust {
  const string Path=@"Software\"+AppIdentity.StorageName+@"\ConnectionTrustV2";
  const string Prefix="SemanticV3_",Reviewed="SemanticV3MigrationReviewed",CatalogConsentName="CatalogProvidersV1";
  internal static string StorePath=Path;
  static string Hash(object value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value))));
  static ImmutableArray<string> Sorted(IEnumerable<string> values)=>values.Distinct(StringComparer.Ordinal).OrderBy(x=>x,StringComparer.Ordinal).ToImmutableArray();
  static LegacyScenarioMigration Expected(AssistedRequest r) {
   string endpoint=PolicyCompiler.Endpoint(r.Template);var builtin=ProfileCatalog.BuiltIn.Find(r.Profile??"");
   if(builtin!=null&&PolicyCompiler.Endpoint(builtin.Template)==endpoint)endpoint=builtin.Template;
   return LiveAssistedBackend.PrepareProviderIdentity(r with{Template=endpoint,Servers=Pins(r.Servers)},Pins(r.Servers)).Migration;
  }
  static ImmutableArray<string> Pins(IEnumerable<string> values) {
   var pins=Sorted(values.Select(s=>IPAddress.TryParse(s,out var ip)&&ScenarioDestination.Public(ip)?ip.ToString():throw new FormatException("Invalid consent address")));
   if(pins.Length>4)throw new FormatException("Too many consent addresses");return pins;
  }
  static string Identity(string op,string endpoint,string scope,string material)=>Hash(new{Operator=op,Endpoint=endpoint,Scope=scope,Material=material});
  static string Key(string identity,IEnumerable<string> pins,bool discovery)=>Prefix+Hash(new{Identity=identity,Pins=pins.ToArray(),DiscoveryOnly=discovery});
  internal sealed record Boundary(string Operator,string Endpoint,ImmutableArray<string> Pins,ImmutableArray<string> Scopes,ImmutableArray<string> Capabilities,string Material,bool DiscoveryOnly) {
   internal string OperatorHash=>Hash(Operator);
   internal string EndpointHash=>Hash(Endpoint);
   internal string ScopeHash=>Hash(Scopes);
   internal string MaterialHash=>Hash(new{Capabilities,Material});
   internal string IdentityHash=>Identity(OperatorHash,EndpointHash,ScopeHash,MaterialHash);
   internal string Key=>ConnectionTrust.Key(IdentityHash,Pins,DiscoveryOnly);
  }
  // Do not add plaintext URL/query, scope names or operator descriptions to the
  // store. Public allowed pins are needed for exact reviewed-subset checks.
  sealed record Approval(int Version,string Identity,string OperatorHash,string EndpointHash,string ScopeHash,string MaterialHash,string[] AllowedPins,bool DiscoveryOnly,long ReviewedUtc);
  static string Semantics(ScenarioPack pack,string scenarioId) {
   pack=PackValidator.Validate(pack);var scenario=pack.Scenarios.Single(s=>s.Id==scenarioId);
   var nodes=pack.Dependencies.ToDictionary(x=>x.Id,StringComparer.Ordinal);var visited=new HashSet<string>(StringComparer.Ordinal);
   void Walk(string id){if(visited.Add(id))foreach(string child in nodes[id].Requires)Walk(child);}
   foreach(string id in scenario.Critical.Concat(scenario.Optional))Walk(id);
   string Node(string id){var n=nodes[id];return PolicyNames.Normalize(n.Namespace)+"|"+n.Protocol+"|"+n.AddressFamily;}
   return Hash(new{pack.Schema,pack.MinimumCompiler,scenario.ServiceId,scenario.ClientSurface,
    Critical=Sorted(scenario.Critical.Select(Node)),Optional=Sorted(scenario.Optional.Select(Node)),Required=Sorted(scenario.RequiredCapabilities),
    Nodes=visited.Select(id=>new{Node=Node(id),Requires=Sorted(nodes[id].Requires.Select(Node))}).OrderBy(x=>Hash(x),StringComparer.Ordinal).ToArray(),
    Probes=scenario.Probes.Select(p=>new{p.Kind,Dependency=Node(p.DependencyId),p.Method,p.TimeoutMs,p.MaxBytes}).OrderBy(p=>Hash(p),StringComparer.Ordinal).ToArray()});
  }
  static Boundary Describe(AssistedRequest request,ProviderRecord provider,ScenarioPack pack,string scenario,IEnumerable<string> scopes,bool discovery) {
   if(provider.Revoked)throw new FormatException("Provider revoked");
   string endpoint=PolicyCompiler.Endpoint(provider.EndpointIdentity);PolicyNames.Text(provider.OperatorIdentity);
   string op=provider.OperatorIdentity;
   if(ProfileCatalog.BuiltIn.Find(request.Profile??"")==null) {
    var generated=Expected(request with{Servers=provider.Bootstrap});
    bool local=provider.Id==generated.SelectedProvider&&op=="unverified:"+generated.SelectedProvider;
    // The live adapter hashes the actual validated subset in its original order.
    // Recognize that exact local identity too; never normalize an arbitrary operator.
    if(!local)try {var actual=LiveAssistedBackend.PrepareProviderIdentity(request,provider.Bootstrap).Provider;local=provider.Id==actual.Id&&op==actual.OperatorIdentity;}catch(FormatException){}
    if(local)op="unverified-custom:"+Hash(endpoint);
   }
   var pins=Pins(provider.Bootstrap);if(discovery!=(pins.Length==0))throw new FormatException("Invalid consent purpose");
   var names=Sorted(scopes.Select(PolicyNames.Normalize));if(names.Length==0||names.Length>128)throw new FormatException("Invalid consent scope");
   var caps=Sorted(provider.ClaimedCapabilities);foreach(string cap in caps)PolicyNames.Text(cap);
   return new(op,endpoint,pins,names,caps,Semantics(pack,scenario),discovery);
  }
  internal static Boundary Describe(AssistedRequest r) {
   var expected=Expected(r);var provider=expected.Providers.Single(p=>p.Id==expected.SelectedProvider) with{Bootstrap=Pins(r.Servers)};var pack=RuntimeCatalog.Select(expected.Pack,DateTimeOffset.UtcNow).Pack;
   return Describe(r,provider,pack,expected.SelectedScenario,r.Targets,provider.Bootstrap.Length==0);
  }
  internal static Boundary Describe(AssistedPrepared p) {
   if(p.Compile.Bindings.Length!=1)throw new FormatException("Unsupported consent binding");
   var b=p.Compile.Bindings.Single();var provider=p.Compile.Providers.Single();
   if(b.Route!=RouteKind.NativeDoh||b.ProviderId!=provider.Id)throw new FormatException("Invalid native consent binding");
   return Describe(p.Request,provider,p.Compile.Pack,b.ScenarioId,b.AuthorizedScopes,false);
  }
  public static string RequestKey(AssistedRequest r)=>Describe(r).Key;
  public static string PreparedKey(AssistedPrepared p)=>Describe(p).Key;
  internal static string ContextStamp(AssistedRequest r) {
   var expected=Expected(r);var view=RuntimeCatalog.Select(expected.Pack,DateTimeOffset.UtcNow);
   return Hash(new{Request=r,Provider=expected.Providers.Single(p=>p.Id==expected.SelectedProvider),view.Fingerprint,Core=Program.EffectiveCore,Program.Gemini,Program.Google});
  }
  // Compatibility inspection/writes: none of these old integer flags is consumed
  // by Covers/CoversPrepared. Kept until explicit revoke, including migration data.
  public static bool CatalogConsent=>Has(CatalogConsentName);
  public static void RememberCatalog()=>Remember(CatalogConsentName);
  public static bool Has(string key){try{using var s=Registry.CurrentUser.OpenSubKey(StorePath);return s?.GetValue(key) is int v&&v==1||ReadApproval(key,s?.GetValue(key) as string)!=null;}catch{return false;}}
  public static void Remember(string key){using var s=Registry.CurrentUser.CreateSubKey(StorePath);s.SetValue(key,1,RegistryValueKind.DWord);}
  static void WithStoreLock(Action action) {
   // Shared HKCU store, independent of executable copy/catalog/window identity.
   using var mutex=new Mutex(false,"Local\\ClaudeDnsConsent-"+Hash(StorePath.ToUpperInvariant()));bool held=false;
   try {
    try{held=mutex.WaitOne(250);}catch(AbandonedMutexException){held=true;}
    if(!held)throw new InvalidOperationException(L.En?"Saved permissions are busy. Retry the review.":"Сохранённые разрешения заняты. Повторите подтверждение.");
    action();
   } finally {if(held)mutex.ReleaseMutex();}
  }
  public static void Revoke()=>WithStoreLock(()=>Registry.CurrentUser.DeleteSubKeyTree(StorePath,false));
  static bool Hex(string value)=>value!=null&&value.Length==64&&value.All(c=>c>='0'&&c<='9'||c>='A'&&c<='F');
  static Approval ReadApproval(string key,string raw) {
   try {
    if(!key.StartsWith(Prefix,StringComparison.OrdinalIgnoreCase)||raw==null||raw.Length>16384)return null;
    using var doc=JsonDocument.Parse(raw);var fields=doc.RootElement.EnumerateObject().Select(p=>p.Name).ToArray();
    string[] known={"Version","Identity","OperatorHash","EndpointHash","ScopeHash","MaterialHash","AllowedPins","DiscoveryOnly","ReviewedUtc"};
    if(fields.Length!=known.Length||fields.Distinct(StringComparer.Ordinal).Count()!=known.Length||fields.Except(known,StringComparer.Ordinal).Any())return null;
    var a=JsonSerializer.Deserialize<Approval>(raw);
    if(a==null||a.Version!=3||a.ReviewedUtc<=0||!new[]{a.Identity,a.OperatorHash,a.EndpointHash,a.ScopeHash,a.MaterialHash}.All(Hex)||a.AllowedPins==null||a.AllowedPins.Length>4)return null;
    var pins=Pins(a.AllowedPins);if(!pins.SequenceEqual(a.AllowedPins)||a.DiscoveryOnly!=(pins.Length==0))return null;
    if(a.Identity!=Identity(a.OperatorHash,a.EndpointHash,a.ScopeHash,a.MaterialHash)||!string.Equals(key,Key(a.Identity,pins,a.DiscoveryOnly),StringComparison.OrdinalIgnoreCase))return null;
    return a;
   }catch(Exception e)when(e is JsonException||e is FormatException||e is ArgumentException||e is InvalidOperationException){return null;}
  }
  static Approval[] Records() {
   try {
    using var s=Registry.CurrentUser.OpenSubKey(StorePath);if(s==null)return Array.Empty<Approval>();var names=s.GetValueNames().Where(n=>n.StartsWith(Prefix,StringComparison.OrdinalIgnoreCase)).ToArray();if(names.Length>256)return Array.Empty<Approval>();
    return names.Select(n=>ReadApproval(n,s.GetValue(n) as string)).Where(a=>a!=null).ToArray();
   }catch{return Array.Empty<Approval>();}
  }
  static bool Covered(Boundary b)=>Records().Any(a=>a.Identity==b.IdentityHash&&(!a.DiscoveryOnly||b.DiscoveryOnly)&&b.Pins.All(ip=>a.AllowedPins.Contains(ip,StringComparer.Ordinal)));
  public static bool Covers(AssistedRequest r){try{return Covered(Describe(r));}catch{return false;}}
  public static bool CoversPrepared(AssistedPrepared p){try{return Covered(Describe(p));}catch{return false;}}
  public static bool CoveredPins(AssistedPrepared p){try{var a=Describe(p);var b=Describe(p.Request);return a.IdentityHash==b.IdentityHash&&a.Pins.All(ip=>b.Pins.Contains(ip,StringComparer.Ordinal));}catch{return false;}}
  internal static bool MigrationReviewPending {
   get {try{using var s=Registry.CurrentUser.OpenSubKey(StorePath);return s!=null&&!(s.GetValue(Reviewed) is int v&&v==1)&&s.GetValueNames().Any(n=>!n.StartsWith(Prefix,StringComparison.OrdinalIgnoreCase)&&n!=Reviewed&&s.GetValue(n) is int);}catch{return false;}}
  }
  internal static void RememberBoundaries(IEnumerable<Boundary> boundaries) {
   var all=boundaries.ToArray();if(all.Length==0||all.Length>16)throw new ArgumentException("Invalid consent set");
   var pending=all.Select(b=>{
    var a=new Approval(3,b.IdentityHash,b.OperatorHash,b.EndpointHash,b.ScopeHash,b.MaterialHash,b.Pins.ToArray(),b.DiscoveryOnly,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    string raw=JsonSerializer.Serialize(a);if(ReadApproval(b.Key,raw)==null)throw new FormatException("Invalid semantic consent");return (b.Key,Raw:raw);
   }).ToArray();
   WithStoreLock(()=>{
   using var s=Registry.CurrentUser.CreateSubKey(StorePath);
   if(s.GetValueNames().Where(n=>n.StartsWith(Prefix,StringComparison.OrdinalIgnoreCase)).Concat(pending.Select(p=>p.Key)).Distinct(StringComparer.OrdinalIgnoreCase).Count()>256)
    throw new InvalidOperationException(L.En?"Saved permission limit reached. Revoke saved permissions in settings, then review again.":"Достигнут предел сохранённых разрешений. Отзовите разрешения в настройках и подтвердите заново.");
   foreach(var p in pending)s.SetValue(p.Key,p.Raw,RegistryValueKind.String);
   s.SetValue(Reviewed,1,RegistryValueKind.DWord);
   });
  }
  public static void RememberRequest(AssistedRequest r)=>RememberBoundaries(new[]{Describe(r)});
  public static void RememberPrepared(AssistedPrepared p)=>RememberBoundaries(new[]{Describe(p)});
  internal static string Detail(Boundary b,bool english) {
   string op=b.Operator.StartsWith("unverified",StringComparison.Ordinal)?(english?"Operator identity is not independently verified":"Оператор не подтверждён независимой проверкой"):((english?"Operator identity: ":"Идентификатор оператора: ")+b.Operator);
   string pins=b.DiscoveryOnly?(english?"Addresses not known yet; a separate review is required before applying discovered addresses.":"Адреса ещё неизвестны; перед применением найденных адресов потребуется отдельное подтверждение."):((english?"Allowed addresses (exact set): ":"Разрешённые адреса (точный набор): ")+string.Join(", ",b.Pins));
   return (english?"Bootstrap discovery may query the system resolver, Cloudflare, Google, Quad9, AdGuard (default/unfiltered), DNS.SB and existing catalog resolvers for the provider hostname. These third parties can observe that lookup; it does not verify operator identity, account eligibility or model access.":"При поиске адресов bootstrap может запрашивать имя провайдера у системного DNS, Cloudflare, Google, Quad9, AdGuard (default/unfiltered), DNS.SB и резолверов текущего каталога. Эти стороны могут видеть запрос; он не подтверждает оператора, доступ аккаунта или модели.")+"\n\n"+op+"\n"+b.Endpoint+"\n"+pins+"\n"+(english?"Services: ":"Сервисы: ")+string.Join(", ",b.Scopes)+"\n"+(english?"Capabilities: ":"Возможности: ")+string.Join(", ",b.Capabilities);
  }
 }
}
