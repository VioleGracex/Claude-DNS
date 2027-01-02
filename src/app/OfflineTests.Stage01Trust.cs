using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.Win32;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  internal static int RunSemanticTrustTests(){try{RunStage01TrustTests();Console.WriteLine("SEMANTIC_TRUST_PASS "+passed);return 0;}catch(Exception e){Console.Error.WriteLine(e);return 1;}}
  static void RunStage01TrustTests(){
   string original=ConnectionTrust.StorePath;
   string originalRun=AutostartHelper.KeyName;
   string isolated=@"Software\AgDnsTest\Stage01Trust-"+Guid.NewGuid().ToString("N");
   ConnectionTrust.StorePath=isolated;
   AutostartHelper.KeyName=isolated+@"\Run";
   try {
    var request=AssistedRequestFixture();
    string key=ConnectionTrust.RequestKey(request);
    using(var store=Registry.CurrentUser.CreateSubKey(isolated))store.SetValue("AcceptedOnce",1,RegistryValueKind.DWord);
    ConnectionTrust.Remember(key);ConnectionTrust.RememberCatalog();
    Check(ConnectionTrust.MigrationReviewPending&&!ConnectionTrust.Covers(request),"trust: every legacy integer is migration input, never semantic authority");
    using(var form=new MainForm(true)) {
     int prompts=0;string shown="";form.ConsentPrompt=(title,detail)=>{prompts++;shown=title+detail;return false;};
     Check(!form.AuthorizeConnectionSet(new[]{request})&&!ConnectionTrust.Covers(request)&&prompts==1,"trust: declining migration writes no semantic approval");
     form.ConsentPrompt=(title,detail)=>{prompts++;shown=title+detail;return true;};
     Check(form.AuthorizeConnectionSet(new[]{request})&&ConnectionTrust.Covers(request)&&prompts==2,"trust: explicit grouped migration reviews the displayed boundary");
     Check(shown.Contains(request.Template)&&request.Servers.All(shown.Contains)&&request.Targets.All(shown.Contains),"trust: review discloses endpoint, exact pins and actual service scopes");
     Check(!ConnectionTrust.MigrationReviewPending&&form.AuthorizeConnectionSet(new[]{request})&&prompts==2,"trust: unchanged semantic consent does not prompt again");
    }
    var custom=request with{Profile=AppSettings.CustomProfileId,Template="https://custom.example.test/dns-query"};
    ConnectionTrust.RememberRequest(custom);
    Check(ConnectionTrust.Covers(custom),"trust: explicit custom review authorizes its boundary");
    Check(ConnectionTrust.RequestKey(custom)==ConnectionTrust.RequestKey(custom with{Template="HTTPS://CUSTOM.EXAMPLE.TEST.:443/dns-query"}),"trust: canonical HTTPS host, DNS root dot and default port are equivalent");
    Check(ConnectionTrust.RequestKey(custom with{Template="https://bücher.example/dns-query"})==ConnectionTrust.RequestKey(custom with{Template="https://xn--bcher-kva.example/dns-query"}),"trust: Unicode and IDNA host are equivalent");
    foreach(string endpoint in new[]{custom.Template+"?changed",custom.Template+"?a=1&b=2",custom.Template+"?b=2&a=1","https://custom.example.test:8443/dns-query","https://custom.example.test/DNS-query","https://other.example.test/dns-query"})
     Check(!ConnectionTrust.Covers(custom with{Template=endpoint}),"trust: changed endpoint requires review "+endpoint);
    Check(ConnectionTrust.RequestKey(custom with{Profile="renamed-custom"})==ConnectionTrust.RequestKey(custom),"trust: custom display identity rename is cosmetic");
    Check(!ConnectionTrust.Covers(request with{Servers=ImmutableArray.Create("8.8.8.8")}),"trust: new bootstrap address requires review");
    Check(!ConnectionTrust.Covers(request with{Targets=ImmutableArray.Create("different.example")}),"trust: changed service scope requires review");
    Check(ConnectionTrust.Covers(request with{Servers=request.Servers.Reverse().Concat(request.Servers).ToImmutableArray(),Targets=request.Targets.Reverse().ToImmutableArray()}),"trust: address duplicates/order and scope order are cosmetic");
    var ipv6=custom with{Servers=ImmutableArray.Create("2606:4700:4700::1111")};ConnectionTrust.RememberRequest(ipv6);
    Check(ConnectionTrust.Covers(ipv6 with{Servers=ImmutableArray.Create("2606:4700:4700:0:0:0:0:1111")}),"trust: equivalent IPv6 spelling retains reviewed authority");
    var f=new AssistedFixture();var prepared=f.Prepare(request,f.State,CancellationToken.None).GetAwaiter().GetResult();
    string preparedKey=ConnectionTrust.PreparedKey(prepared);ConnectionTrust.RememberPrepared(prepared);
    var provider=prepared.Compile.Providers.Single();
    AssistedPrepared WithProvider(ProviderRecord p)=>prepared with{Compile=prepared.Compile with{Providers=ImmutableArray.Create(p)}};
    Check(ConnectionTrust.CoversPrepared(prepared),"trust: exact prepared boundary retains consent");
    Check(!ConnectionTrust.CoversPrepared(WithProvider(provider with{OperatorIdentity="changed-operator"})),"trust: changed actual operator requires review");
    Check(!ConnectionTrust.CoversPrepared(WithProvider(provider with{EndpointIdentity=provider.EndpointIdentity+"?changed"})),"trust: prepared endpoint cannot inherit another endpoint's grant");
    Check(!ConnectionTrust.CoversPrepared(WithProvider(provider with{ClaimedCapabilities=provider.ClaimedCapabilities.Add("new.capability")})),"trust: new capability requires review");
    Check(!ConnectionTrust.CoversPrepared(WithProvider(provider with{Revoked=true})),"trust: revoked provider has no authority");
    Check(ConnectionTrust.CoversPrepared(WithProvider(provider with{Bootstrap=ImmutableArray.Create(provider.Bootstrap.First())})),"trust: validated subset of one reviewed address set is allowed");
    Check(!ConnectionTrust.CoversPrepared(WithProvider(provider with{Bootstrap=ImmutableArray.Create("8.8.8.8")})),"trust: newly discovered prepared pin has no inherited grant");
    var pack=prepared.Compile.Pack;
    var cosmetic=pack with{Revision="cosmetic",Provenance="different metadata",Dependencies=pack.Dependencies.Reverse().Select(d=>d with{Provenance="updated citation"}).ToImmutableArray(),Scenarios=pack.Scenarios.Select(s=>s with{Outcome="new descriptive label"}).ToImmutableArray()};
    Check(ConnectionTrust.CoversPrepared(prepared with{Compile=prepared.Compile with{Pack=cosmetic}}),"trust: cosmetic pack revision/provenance/outcome/order do not churn consent");
    var scenario=pack.Scenarios.Single(s=>s.Id==prepared.Compile.Bindings.Single().ScenarioId);
    var material=pack with{Scenarios=pack.Scenarios.Select(s=>s.Id==scenario.Id?s with{RequiredCapabilities=s.RequiredCapabilities.Add("new.capability")}:s).ToImmutableArray()};
    Check(!ConnectionTrust.CoversPrepared(prepared with{Compile=prepared.Compile with{Pack=material}}),"trust: material scenario capability change requires review");
    var customSubsetRequest=custom with{Servers=ImmutableArray.Create("1.1.1.1","8.8.8.8")};ConnectionTrust.RememberRequest(customSubsetRequest);
    var actualCustom=LiveAssistedBackend.PrepareProviderIdentity(customSubsetRequest,ImmutableArray.Create("1.1.1.1"));
    var customBinding=new BindingRequest(actualCustom.Migration.SelectedScenario,RouteKind.NativeDoh,actualCustom.Provider.Id,"lease-a",customSubsetRequest.Targets,ImmutableArray<string>.Empty);
    var customPrepared=prepared with{Request=customSubsetRequest,Compile=prepared.Compile with{Pack=actualCustom.Migration.Pack,Providers=ImmutableArray.Create(actualCustom.Provider),Bindings=ImmutableArray.Create(customBinding)}};
    Check(ConnectionTrust.CoversPrepared(customPrepared),"trust: actual custom adapter subset identity retains exact reviewed authority without another prompt");
    Check(!ConnectionTrust.CoversPrepared(customPrepared with{Compile=customPrepared.Compile with{Providers=ImmutableArray.Create(actualCustom.Provider with{OperatorIdentity="independently-changed"})}}),"trust: custom subset normalization cannot hide a changed operator");
    var discovery=custom with{Servers=ImmutableArray<string>.Empty};ConnectionTrust.Revoke();ConnectionTrust.RememberRequest(discovery);
    Check(ConnectionTrust.Covers(discovery)&&!ConnectionTrust.Covers(custom),"trust: explicit name-only discovery never authorizes native discovered pins");
    ConnectionTrust.Revoke();
    var cat=ProfileCatalog.BuiltIn;var builtin=request with{Profile=cat.Default,Template=cat.DefaultProfile.Template,Servers=cat.DefaultProfile.Servers.ToImmutableArray(),Targets=Program.Targets.ToImmutableArray()};
    var other=builtin with{Profile="dns.bezmezhau.com",Template=cat.Find("dns.bezmezhau.com").Template,Servers=cat.Find("dns.bezmezhau.com").Servers.ToImmutableArray()};
    ConnectionTrust.RememberCatalog();
    Check(!ConnectionTrust.Covers(builtin)&&!ConnectionTrust.Covers(other),"trust: old catalog blanket covers no current provider");
    using(var form=new MainForm(true)) {
     int prompts=0;form.ConsentPrompt=(title,detail)=>{prompts++;return true;};
     Check(form.AuthorizeConnectionSet(new[]{builtin})&&ConnectionTrust.Covers(builtin)&&!ConnectionTrust.Covers(other)&&prompts==1,"trust: grouped review grants only displayed candidates, never entire catalog");
     Check(form.AuthorizeConnectionSet(new[]{builtin,other})&&ConnectionTrust.Covers(other)&&prompts==2,"trust: explicit review can authorize the shown fallback set");
    }
    ConnectionTrust.Revoke();
    using(var form=new MainForm(true)) {
     var mutable=new[]{custom};form.ConsentPrompt=(title,detail)=>{mutable[0]=custom with{Template=custom.Template+"?drift"};return true;};
     Check(!form.AuthorizeConnectionSet(mutable)&&!ConnectionTrust.Covers(custom)&&!ConnectionTrust.Covers(mutable[0]),"trust: modal request drift cannot persist unseen authority");
     using var cancel=new CancellationTokenSource();form.ConsentPrompt=(title,detail)=>{cancel.Cancel();return true;};
     Check(!form.AssistedTrust(prepared,cancel.Token)&&!ConnectionTrust.CoversPrepared(prepared),"trust: cancel during final modal persists no grant");
     form.ConsentPrompt=(title,detail)=>false;
     Check(!form.AssistedTrust(prepared)&&!ConnectionTrust.CoversPrepared(prepared),"trust: final consent refusal persists no grant");
    }
    using(var store=Registry.CurrentUser.CreateSubKey(isolated))store.SetValue(key,"{}",RegistryValueKind.String);
    Check(!ConnectionTrust.Covers(request),"trust: malformed record fails closed");
    ConnectionTrust.RememberRequest(custom);
    using(var store=Registry.CurrentUser.OpenSubKey(isolated)) {
     var record=(string)store.GetValue(ConnectionTrust.RequestKey(custom));
     Check(!record.Contains(custom.Template)&&!custom.Targets.Any(record.Contains),"trust: persistent approval omits plaintext endpoint/query and service names");
    }
    foreach(string transform in new[]{"unknown","duplicate","pins"}) {
     ConnectionTrust.Revoke();ConnectionTrust.RememberRequest(custom);
     using(var store=Registry.CurrentUser.CreateSubKey(isolated)) {
      string name=ConnectionTrust.RequestKey(custom),raw=(string)store.GetValue(name);
      raw=transform=="unknown"?raw.Replace("{","{\"FutureAuthority\":true,"):transform=="duplicate"?raw.Replace("{","{\"Version\":3,"):raw.Replace(custom.Servers[0],"8.8.4.4");
      store.SetValue(name,raw,RegistryValueKind.String);
     }
     Check(!ConnectionTrust.Covers(custom),"trust: unrecognized, duplicate or key-unbound authority fails closed "+transform);
    }
    ConnectionTrust.Revoke();
    using(var store=Registry.CurrentUser.CreateSubKey(isolated))for(int legacy=0;legacy<256;legacy++)store.SetValue("legacy-"+legacy,1,RegistryValueKind.DWord);
    ConnectionTrust.RememberRequest(custom);
    Check(ConnectionTrust.Covers(custom),"trust: 256 preserved legacy values cannot poison explicit migrated semantic consent");
    ConnectionTrust.Revoke();ConnectionTrust.RememberRequest(custom);
    using(var store=Registry.CurrentUser.CreateSubKey(isolated))for(int slot=0;slot<255;slot++)store.SetValue("SemanticV3_"+slot.ToString("X64"),0,RegistryValueKind.DWord);
    bool full=false;try{ConnectionTrust.RememberRequest(other);}catch(InvalidOperationException){full=true;}
    Check(full&&ConnectionTrust.Covers(custom)&&!ConnectionTrust.Covers(other),"trust: semantic capacity refusal precedes writes and preserves current effective permission");
    ConnectionTrust.Revoke();ConnectionTrust.RememberRequest(custom);
    using(var store=Registry.CurrentUser.CreateSubKey(isolated))for(int slot=0;slot<254;slot++)store.SetValue("SemanticV3_"+slot.ToString("X64"),0,RegistryValueKind.DWord);
    var competitor=custom with{Template=custom.Template+"?other"};int admitted=0,refused=0;
    using(var start=new Barrier(2)) {
     Task Writer(AssistedRequest r)=>Task.Run(()=>{start.SignalAndWait();try{ConnectionTrust.RememberRequest(r);Interlocked.Increment(ref admitted);}catch(InvalidOperationException){Interlocked.Increment(ref refused);}});
     Task.WhenAll(Writer(other),Writer(competitor)).GetAwaiter().GetResult();
    }
    Check(admitted==1&&refused==1&&ConnectionTrust.Covers(custom)&&(ConnectionTrust.Covers(other)^ConnectionTrust.Covers(competitor)),"trust: concurrent writers at capacity preserve readable grants and admit only one new boundary");
    using(var form=new MainForm(true)) {
     for(int sample=0;sample<30;sample++) {
      ConnectionTrust.Revoke();var watch=System.Diagnostics.Stopwatch.StartNew();double response=-1;
      form.ConsentPrompt=(title,detail)=>{response=watch.Elapsed.TotalMilliseconds;return true;};
      bool accepted=form.AuthorizeConnectionSet(new[]{builtin,other});double completion=watch.Elapsed.TotalMilliseconds;
      Check(accepted&&response>=0&&completion>=response,"trust timing: explicit grouped review completes sample "+sample);
      Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{Kind="SyntheticConsentTiming",Sample=sample,ResponseMs=response,CompletionMs=completion,PhysicalDialog=false}));
     }
    }
    ConnectionTrust.Revoke();
    Check(!ConnectionTrust.Has(key)&&!ConnectionTrust.Has(preparedKey)&&!ConnectionTrust.CatalogConsent&&!ConnectionTrust.Covers(custom),"trust: revoke clears semantic and legacy grants");
    using(var form=new MainForm(true)){
     int restores=0;
     form.PresentForTest(HealthyStatus);
     form.MutateHook=(action,repair)=>{if(action=="restore")restores++;form.PresentForTest("{\"State\":\"Not configured\",\"JournalPhase\":\"Restored\"}");return Task.CompletedTask;};
     ConnectionTrust.Remember(key);form.RevokeAssistedTrust().GetAwaiter().GetResult();
     Check(restores==1&&!ConnectionTrust.Has(key),"trust: revoke of an applied route requests journalled restore exactly once");
     form.RevokeAssistedTrust().GetAwaiter().GetResult();
     Check(restores==1,"trust: repeated revoke of an off bridge performs no system operation");
    }
    using(var form=new MainForm(true)){
     int restores=0;
     form.PresentForTest(HealthyStatus);
     form.MutateHook=(action,repair)=>{if(action=="restore")restores++;return Task.CompletedTask;};
     ConnectionTrust.Remember(key);form.RevokeAssistedTrust().GetAwaiter().GetResult();
     Check(restores==1&&!ConnectionTrust.Has(key),"trust: refused restore still revokes future provider admission");
     form.RevokeAssistedTrust().GetAwaiter().GetResult();
     Check(restores==2,"trust: unconfirmed route removal retains recovery action for retry");
    }
    Check(!AutostartHelper.SetEnabled(true,"relative.exe")&&!AutostartHelper.SetEnabled(true,@"C:\missing-stage01.exe"),"startup: invalid or missing executable cannot be registered");
   } finally {
    Registry.CurrentUser.DeleteSubKeyTree(isolated,false);ConnectionTrust.StorePath=original;AutostartHelper.KeyName=originalRun;
    using var root=Registry.CurrentUser.OpenSubKey(@"Software\AgDnsTest");
    if(root!=null&&root.SubKeyCount==0&&root.ValueCount==0){root.Dispose();Registry.CurrentUser.DeleteSubKey(@"Software\AgDnsTest",false);}
   }
  }
 }
}
