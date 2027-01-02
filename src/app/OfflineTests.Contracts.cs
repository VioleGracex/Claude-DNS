using System;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  static readonly DateTimeOffset PolicyNow=new DateTimeOffset(2026,10,17,12,0,0,TimeSpan.Zero);
  static CompileRequest PolicyFixture(bool direct=false) {
   var migration=LegacyScenarioAdapter.Migrate(ProfileCatalog.BuiltIn,new AppSettings{NoSave=true});
   var p=migration.Providers[0];
   p=p with{ObservedCapabilities=ImmutableArray.Create(new CapabilityObservation("dns.doh",p.EndpointIdentity,"network-a",PolicyNow.AddMinutes(-1),PolicyNow.AddMinutes(5),ObservationOutcome.Passed,"synthetic-fixture",PolicyCompiler.ProviderRouteRevision(p)))};
   var scopes=migration.Pack.Dependencies.Where(x=>migration.Pack.Scenarios.Single(s=>s.Id==migration.SelectedScenario).Critical.Contains(x.Id)).Select(x=>x.Namespace).ToImmutableArray();
   var binding=new BindingRequest(migration.SelectedScenario,direct?RouteKind.Direct:RouteKind.NativeDoh,direct?"":p.Id,"lease-a",scopes,ImmutableArray<string>.Empty);
   var grant=new TrustGrant("grant-a",p.OperatorIdentity,p.EndpointIdentity,migration.Pack.Id,migration.Pack.Revision,ImmutableArray.Create(binding.ScenarioId),scopes,false,PolicyNow.AddHours(1),false);
   return new CompileRequest(1,migration.Pack,ImmutableArray.Create(binding),ImmutableArray.Create(p),ImmutableArray.Create(grant),SharedDomainPolicy.Reject,new PolicyContext("network-a","state-a",ImmutableArray<PolicyResource>.Empty));
  }
  public static int RunPolicyContracts(){try{RunWireLengthContracts();RunContractTests();Console.WriteLine("POLICY_CONTRACT_PASS "+passed);return 0;}catch(Exception e){Console.Error.WriteLine(e);return 1;}}
  public static int RunAllContractTests(string productAssembly=null){
   try{
    var checks=new Func<int>[]{
     ()=>RunUiSeamBoundaryContracts(productAssembly),
     ()=>RunUiSessionBoundaryContracts(productAssembly),
     ()=>RunUiKitBoundaryContracts(productAssembly),
     RunFoundationContracts,
     ()=>RunAutostartRegistryContracts(productAssembly),
     ()=>RunStartupProtocolContracts(productAssembly),
     ()=>RunStartupProcessContracts(productAssembly),
     ()=>RunElevatedUiBoundaryContracts(productAssembly),
     ()=>RunAutostartUiBoundaryContracts(productAssembly),
     ()=>RunTrustDependencyContracts(productAssembly),
     ()=>RunDurablePathBoundaryContracts(productAssembly),
     ()=>RunRecoveryUiBoundaryContracts(productAssembly),
     ()=>RunMutationBoundaryContracts(productAssembly),
     ()=>RunDiagnosticBoundaryContracts(productAssembly),
     ()=>RunReadOnlyBoundaryContracts(productAssembly),
     ()=>RunBrowserBoundaryContracts(productAssembly)
    };
    foreach(var fn in checks){int code=fn();if(code!=0)return code;}
    Console.WriteLine("ALL_CONTRACTS_PASS "+passed);return 0;
   }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
   finally{
    try{
     using var testRoot=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\AgDnsTest",false);
     if(testRoot!=null&&testRoot.SubKeyCount==0&&testRoot.ValueCount==0){testRoot.Dispose();Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(@"Software\AgDnsTest",false);}
    }catch{}
   }
  }
  [System.Runtime.InteropServices.DllImport("shell32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
  static extern IntPtr CommandLineToArgvW(string line,out int count);
  [System.Runtime.InteropServices.DllImport("kernel32.dll")]
  static extern IntPtr LocalFree(IntPtr memory);
  static string[] B003Tokens(string line) {
   var memory=CommandLineToArgvW("app.exe "+line,out int count);
   if(memory==IntPtr.Zero)throw new Exception("CommandLineToArgvW failed");
   try{return Enumerable.Range(1,count-1).Select(i=>System.Runtime.InteropServices.Marshal.PtrToStringUni(System.Runtime.InteropServices.Marshal.ReadIntPtr(memory,i*IntPtr.Size))).ToArray();}
   finally{LocalFree(memory);}
  }
  // Decode instructions, never search raw IL bytes (metadata operands can contain opcode bytes).
  static (System.Reflection.Emit.OpCode Op,object Operand)[] B003IL(System.Reflection.MethodBase method) {
   var bytes=method.GetMethodBody().GetILAsByteArray();var result=new System.Collections.Generic.List<(System.Reflection.Emit.OpCode,object)>();
   var codes=typeof(System.Reflection.Emit.OpCodes).GetFields().Where(f=>f.FieldType==typeof(System.Reflection.Emit.OpCode)).Select(f=>(System.Reflection.Emit.OpCode)f.GetValue(null)).ToDictionary(o=>unchecked((ushort)o.Value));
   for(int i=0;i<bytes.Length;){ushort key=bytes[i++];if(key==0xfe)key=(ushort)(0xfe00|bytes[i++]);var op=codes[key];object operand=null;int size;
    switch(op.OperandType){
     case System.Reflection.Emit.OperandType.InlineNone:size=0;break;
     case System.Reflection.Emit.OperandType.ShortInlineBrTarget:case System.Reflection.Emit.OperandType.ShortInlineI:case System.Reflection.Emit.OperandType.ShortInlineVar:size=1;break;
     case System.Reflection.Emit.OperandType.InlineVar:size=2;break;
     case System.Reflection.Emit.OperandType.InlineI8:case System.Reflection.Emit.OperandType.InlineR:size=8;break;
     case System.Reflection.Emit.OperandType.InlineSwitch:size=4+4*BitConverter.ToInt32(bytes,i);break;
     default:size=4;break;
    }
    if(op.OperandType==System.Reflection.Emit.OperandType.InlineMethod)operand=method.Module.ResolveMethod(BitConverter.ToInt32(bytes,i));
    if(op.OperandType==System.Reflection.Emit.OperandType.InlineField)operand=method.Module.ResolveField(BitConverter.ToInt32(bytes,i),method.DeclaringType?.GetGenericArguments(),method.IsGenericMethod?((System.Reflection.MethodInfo)method).GetGenericArguments():null);
    result.Add((op,operand));i+=size;
   }return result.ToArray();
  }
  static void RunB003ElevationContracts() {
   bool core=Program.Core,gemini=Program.Gemini,google=Program.Google;
   string id=new string('c',32),rev=new string('A',64),route=new string('B',64);var deadline=PolicyNow.AddMinutes(2);long until=PolicyNow.AddMinutes(3).ToUnixTimeMilliseconds();
   var defects=new System.Collections.Generic.List<string>();
   try {
    for(int mask=1;mask<8;mask++) {
     Program.Core=true;Program.Gemini=false;Program.Google=false;
     var scopeFlags=new System.Collections.Generic.List<string>();
     if((mask&1)==0)scopeFlags.Add("--no-core");if((mask&2)!=0)scopeFlags.Add("--gemini");if((mask&4)!=0)scopeFlags.Add("--browser");
     // Actual Main scope consumption, with the read-only help exit before any native command.
     Check(Program.Main(scopeFlags.Concat(new[]{"--help"}).ToArray())==0&&Program.Core==((mask&1)!=0)&&Program.Gemini==((mask&2)!=0)&&Program.Google==((mask&4)!=0),"B0-03 actual Main consumes scope flags mask="+mask);
     foreach(string action in new[]{"enable","restore"})foreach(bool prepared in new[]{false,true}) {
      string actual=Program.ElevatedArguments(action,true,true,new[]{"192.0.2.10","192.0.2.11"},"https://x.example.test/dns-query","Profile with spaces",true,prepared?rev:null,prepared?until:null,id,deadline,prepared?route:null);
      string expected="--"+action+" --trust-proxy --plain"+(action=="enable"?" --repair":"")+(Program.Gemini?" --gemini":"")+(Program.Google?" --browser":"")+(Program.Core?"":" --no-core")+
       " --servers 192.0.2.10,192.0.2.11 --template \"https://x.example.test/dns-query\" --profile \"Profile with spaces\""+
       (prepared?" --prepared-revision "+rev+" --prepared-until-ms "+until+" --route-expected "+route:"")+" --operation-id "+id+" --not-after-ms "+deadline.ToUnixTimeMilliseconds();
      Check(actual==expected,"B0-03 exact elevated command mask="+mask+" "+action+" prepared="+prepared);
      var tokens=B003Tokens(actual);var net=Program.ParseNetworkArgs(new[]{"--servers",tokens[Array.IndexOf(tokens,"--servers")+1],"--template",tokens[Array.IndexOf(tokens,"--template")+1],"--plain"});
      Check(net.Servers.SequenceEqual(new[]{"192.0.2.10","192.0.2.11"})&&net.Template=="https://x.example.test/dns-query"&&tokens[Array.IndexOf(tokens,"--profile")+1]=="Profile with spaces","B0-03 Windows tokenization and actual network parser preserve values");
      Check(Program.Targets.SequenceEqual(Program.TargetsOf(!tokens.Contains("--no-core"),tokens.Contains("--gemini"),tokens.Contains("--browser"))),"B0-03 scope round-trip mask="+mask);
      // Main removes these flags after applying their scope globals, before validation.
      Program.ValidateCliArgs(tokens.Where(x=>x!="--gemini"&&x!="--browser"&&x!="--no-core").ToArray());
      Check(true,"B0-03 post-scope child admission mask="+mask+" "+action+" prepared="+prepared);
     }
    }
    Program.Core=true;Program.Gemini=false;Program.Google=false;
    var valid=B003Tokens(Program.ElevatedArguments("enable",false,false,null,null,null,false,rev,until,id,deadline,route));
    foreach(string flag in new[]{"--prepared-revision","--prepared-until-ms","--not-after-ms","--route-expected"}) {
     int at=Array.IndexOf(valid,flag);var missing=valid.Take(at+1).ToArray();
     Reject(()=>Program.ValidateCliArgs(missing),"B0-03 missing value refused "+flag);
    }
    Reject(()=>Program.ValidateCliArgs(valid.Concat(new[]{"--status"}).ToArray()),"B0-03 prepared mutation cannot mix commands");
    Reject(()=>Program.ValidateCliArgs(valid.Select(x=>x==rev?new string('a',64):x).ToArray()),"B0-03 noncanonical revision refused");
    Reject(()=>Program.ValidateCliArgs(valid.Select(x=>x==until.ToString()?"not-an-integer":x).ToArray()),"B0-03 malformed window refused");
    Reject(()=>Program.ElevatedArguments("enable",false,false,new[]{"192.0.2.10\"evil"},null,null,false,null,null,id,deadline),"B0-03 quote in servers refused");
    Reject(()=>Program.ElevatedArguments("enable",false,false,null,"bad\"template",null,false,null,null,id,deadline),"B0-03 quote in template refused");
    Reject(()=>Program.ElevatedArguments("enable",false,false,null,null,"bad\"profile",false,null,null,id,deadline),"B0-03 quote in profile refused");
    // Structural evidence complements helper behavior; never executes Main/native writer/UAC.
    var main=typeof(Program).GetMethods(System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.NonPublic).Single(m=>m.Name=="Main");
    var il=B003IL(main);var elevateCalls=Enumerable.Range(0,il.Length).Where(i=>il[i].Operand is System.Reflection.MethodBase m&&m.DeclaringType==typeof(Program)&&m.Name=="Elevate").ToArray();
    Check(elevateCalls.Length==2,"B0-03 CLI has integration and native elevation callers to inspect");
    if(il[elevateCalls[1]-1].Op==System.Reflection.Emit.OpCodes.Ldnull)defects.Add("CLI Main -> Elevate supplies literal null for expectedRouteContext instead of parsed routeExpected");
    var elevate=typeof(Program).GetMethod("Elevate");var machine=elevate.GetCustomAttributes(typeof(System.Runtime.CompilerServices.AsyncStateMachineAttribute),false).Cast<System.Runtime.CompilerServices.AsyncStateMachineAttribute>().Single().StateMachineType;
    var calls=B003IL(machine.GetMethod("MoveNext",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Public));
    Check(calls.Any(x=>x.Operand is System.Reflection.MethodBase m&&m.DeclaringType==typeof(Program)&&m.Name=="ElevatedArguments")&&calls.Any(x=>x.Operand is System.Reflection.MethodBase m&&m.DeclaringType==typeof(System.Diagnostics.ProcessStartInfo)&&m.Name=="set_Arguments"),"B0-03 actual Elevate state machine wires helper into ProcessStartInfo.Arguments");
    foreach(string defect in defects)Console.WriteLine("B0-03 DEFECT "+defect);
    Check(defects.Count==0,"B0-03 elevation behavioral and wiring contracts");
   }finally{Program.Core=core;Program.Gemini=gemini;Program.Google=google;}
  }
  static void RunContractTests() {
   RunDurableReceiptContracts();
   RunB003ElevationContracts();
   {
    // S02-T05 (v1.2.0): every elevated child carries --not-after-ms, with or without a prepared revision, and the child's validator accepts it.
    var now=DateTimeOffset.UtcNow;string id=Guid.NewGuid().ToString("N");string rev=new string('A',64);
    string legacy=Program.ElevatedArguments("enable",true,false,new[]{"192.0.2.10"},"https://x.example.test/dns-query",null,false,null,null,id,now.AddSeconds(165));
    string prepared=Program.ElevatedArguments("restore",false,false,null,null,null,false,rev,now.AddMinutes(5).ToUnixTimeMilliseconds(),id,now.AddSeconds(45));
    foreach(var (args,label,at) in new[]{(legacy,"legacy CLI enable",now.AddSeconds(165)),(prepared,"prepared assisted restore",now.AddSeconds(45))}){
     var tokens=args.Split(' ',StringSplitOptions.RemoveEmptyEntries);int i=Array.IndexOf(tokens,"--not-after-ms");
     Check(i>0&&i+1<tokens.Length&&tokens[i+1]==at.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture),"elevation expiry: "+label+" carries --not-after-ms = the end of the window's wait");
     Program.ValidateCliArgs(tokens);Check(true,"elevation expiry: the child's validator accepts the "+label+" command line");
    }
    Reject(()=>Program.ValidateCliArgs(new[]{"--enable","--not-after-ms"}),"elevation expiry: --not-after-ms without a value is refused");
    // S02-T01 (P2-A): the prepared route context travels with the prepared revision and is accepted by the child's validator.
    string route=new string('B',64);
    string routed=Program.ElevatedArguments("enable",true,false,new[]{"192.0.2.10"},"https://x.example.test/dns-query",null,false,rev,now.AddMinutes(5).ToUnixTimeMilliseconds(),id,now.AddSeconds(165),route);
    var rt=routed.Split(' ',StringSplitOptions.RemoveEmptyEntries);int ri=Array.IndexOf(rt,"--route-expected");
    Check(ri>0&&rt[ri+1]==route,"route context: the prepared enable carries --route-expected");Program.ValidateCliArgs(rt);Check(true,"route context: the child's validator accepts --route-expected with a prepared revision");
    Check(!legacy.Contains("--route-expected",StringComparison.Ordinal),"route context: a legacy elevation without a prepared revision carries none");
    var rotatedArgs=Program.ElevatedArguments("enable",true,false,new[]{"8.8.8.8"},null,null,false,rev,now.AddMinutes(5).ToUnixTimeMilliseconds(),id,now.AddSeconds(165),route,new[]{"8.8.8.8","1.1.1.1"});
    Program.ValidateCliArgs(rotatedArgs.Split(' ',StringSplitOptions.RemoveEmptyEntries));
    Check(rotatedArgs.EndsWith("--route-destinations 1.1.1.1,8.8.8.8",StringComparison.Ordinal),"route context: exact canonical original destinations are carried through UAC");
    // Loopback has an actual local route even in a network-disabled disposable guest; no external-route prerequisite.
    string a1=EvidenceContext.RouteContext(new[]{"127.0.0.1","127.0.0.2"}),a2=EvidenceContext.RouteContext(new[]{"127.0.0.2","127.0.0.1"});
    Check(a1!=null&&a1==a2&&a1!=EvidenceContext.RouteContext(new[]{"127.0.0.1"})&&EvidenceContext.RouteContext(new[]{"not-an-ip"})==null,"route context: loopback order-independent, bound to the address set, unknown for a non-address");
   }
   foreach(string mutation in new[]{"--enable","--restore","--config-import","--autostart-enable"}) {
    Reject(()=>Program.ValidateCliArgs(new[]{"--policy-direct-preview",mutation}),"policy: standalone boundary rejects "+mutation);
    Reject(()=>Program.ValidateCliArgs(new[]{"--POLICY-DIRECT-PREVIEW",mutation}),"policy: mixed-case prefix cannot bypass standalone boundary "+mutation);
   }
   var c=ProfileCatalog.BuiltIn;var request=PolicyFixture();var plan=PolicyCompiler.Compile(request,PolicyNow);
   var distinctScopes=new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
   for(int mask=1;mask<32;mask++){
    bool core=(mask&1)!=0,ide=(mask&2)!=0,cli=(mask&4)!=0,gemini=(mask&8)!=0,browser=(mask&16)!=0;
    var expected=(core||ide||cli?c.Targets:Array.Empty<string>()).Concat(gemini?c.GeminiTargets:Array.Empty<string>())
     .Concat(browser?c.GoogleTargets:Array.Empty<string>()).ToArray();
    var composed=Program.TargetsOf(core,gemini,ide,cli,browser);
    var migration=LegacyScenarioAdapter.Migrate(c,new AppSettings{NoSave=true,Core=core,Ide=ide,Cli=cli,Gemini=gemini,Google=browser});
    var native=RuntimeCatalog.RequireNativePack(migration.Pack,migration.SelectedScenario,composed);
    distinctScopes.Add(string.Join(",",composed));
    Check(composed.SequenceEqual(expected)&&Program.IsKnownScope(composed)&&composed.Distinct(StringComparer.OrdinalIgnoreCase).Count()==composed.Length&&native!=null,
     "five-service composition and native admission mask="+mask);
   }
   Check(distinctScopes.Count==7,"five-service composition has exactly seven effective NRPT scopes");
   Check(plan.PreviewOnly&&!plan.Blocked&&plan.Bindings.Length==c.Targets.Length&&plan.Diff.All(x=>x.Action=="Add")&&plan.AllowedWrites.Length==c.Targets.Length,"policy: native dry-run matches core; finite permitted writes with preimages/recovery");
   Check(plan.RecoveryPlan.Length==plan.Diff.Length&&plan.Diff.All(x=>x.PreimageFingerprint=="ABSENT"&&x.RouteRevision==PolicyCompiler.ProviderRouteRevision(request.Providers[0])&&x.Bootstrap.SequenceEqual(request.Providers[0].Bootstrap.OrderBy(ip=>ip,StringComparer.Ordinal))),"policy: every proposed mutation has pinned route snapshot and conditional recovery");
   foreach(var pair in new[]{(false,false,c.Targets),(true,false,c.TargetsFor(true)),(false,true,Program.TargetsOf(true,false,true)),(true,true,c.TargetsForGoogle())}) {
    var s=new AppSettings{NoSave=true,Gemini=pair.Item1,Google=pair.Item2,Profile="P6",Language="en",Notify=false,StartHidden=false,CloseToTray=false,AutoFailover=true,Browser="local-only",WinX=123};
    var before=ConfigFile.Export(s);var migrated=LegacyScenarioAdapter.Migrate(c,s);
    var scenario=migrated.Pack.Scenarios.Single(x=>x.Id==migrated.SelectedScenario);
    Check(migrated.Pack.Dependencies.Where(d=>scenario.Critical.Contains(d.Id)).Select(d=>d.Namespace).OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(pair.Item3.OrderBy(x=>x,StringComparer.Ordinal)),"policy: legacy scope equivalence gemini="+pair.Item1+" google="+pair.Item2);
    var restored=LegacyScenarioAdapter.RestorePreferences(PolicyJson.Read<LegacyScenarioMigration>(PolicyJson.Write(migrated)),s);
    Check(ConfigFile.Export(restored)==before&&restored.Browser=="local-only"&&restored.WinX==123&&ConfigFile.Export(s)==before,"policy: migration/config round-trip preserves every exported preference and local state");
    Check(migrated.Providers.All(p=>p.ObservedCapabilities.Length==0)&&migrated.SelectedProvider==c.Find("P6").Id,"policy: alias resolves canonically without creating observations or grants");
   }
   var custom=new AppSettings{NoSave=true,CustomName="mine",CustomTemplate="https://resolver.example.test/dns-query",CustomServers="8.8.8.8",Profile="mine",Google=true};
   var customMigration=LegacyScenarioAdapter.Migrate(c,custom);
   Check(ConfigFile.Export(LegacyScenarioAdapter.RestorePreferences(customMigration,custom))==ConfigFile.Export(custom),"policy: custom provider preference retained without silently becoming trusted");
   Check(customMigration.Providers.Single(p=>p.Id==customMigration.SelectedProvider).EndpointIdentity==custom.CustomTemplate,"policy: custom selection migrates to finite unverified provider record");
   custom.CustomServers="";var urlOnly=LegacyScenarioAdapter.Migrate(c,custom);
   var urlProvider=urlOnly.Providers.Single(p=>p.Id==urlOnly.SelectedProvider);
   var urlRequest=request with{Providers=ImmutableArray.Create(urlProvider),Bindings=request.Bindings.SetItem(0,request.Bindings[0] with{ProviderId=urlProvider.Id})};
   var urlPlan=PolicyCompiler.Compile(urlRequest,PolicyNow);
   Check(urlPlan.Blocked&&urlPlan.AllowedWrites.Length==0&&urlPlan.Reasons.Contains("BOOTSTRAP_UNRESOLVED:"+urlProvider.Id),"policy: valid URL-only custom profile becomes bounded native bootstrap gap");
   Check(!PolicyCompiler.Compile(PolicyFixture(true) with{Providers=ImmutableArray.Create(urlProvider)},PolicyNow).Blocked,"policy: unresolved custom bootstrap cannot block Direct");
   Check(ConfigFile.Export(LegacyScenarioAdapter.RestorePreferences(urlOnly,custom))==ConfigFile.Export(custom),"policy: URL-only custom preferences round-trip unchanged");
   custom.CustomTemplate+="?mode=wire";var queryMigration=PolicyJson.Read<LegacyScenarioMigration>(PolicyJson.Write(LegacyScenarioAdapter.Migrate(c,custom)));
   var queryProvider=queryMigration.Providers.Single(p=>p.Id==queryMigration.SelectedProvider);
   Check(queryProvider.EndpointIdentity==custom.CustomTemplate&&ConfigFile.Export(LegacyScenarioAdapter.RestorePreferences(queryMigration,custom))==ConfigFile.Export(custom),"policy: fixed-query custom endpoint survives migration/JSON/preferences round-trip");
   Check(!PolicyCompiler.Compile(PolicyFixture(true) with{Providers=ImmutableArray.Create(queryProvider)},PolicyNow).Blocked,"policy: fixed-query custom endpoint does not block Direct");
   var queryMismatch=PolicyCompiler.Compile(request with{Providers=request.Providers.Select(p=>p with{EndpointIdentity=p.EndpointIdentity+"?mode=wire"}).ToImmutableArray()},PolicyNow);
   Check(queryMismatch.Blocked&&queryMismatch.TrustChanges.Length>0&&queryMismatch.Reasons.Any(x=>x.StartsWith("CAPABILITY_NOT_OBSERVED:")),"policy: distinct fixed query cannot inherit endpoint trust or observation");
   var secondQueryProvider=request.Providers[0] with{Id="query.provider",EndpointIdentity=request.Providers[0].EndpointIdentity+"?mode=other"};
   Reject(()=>PolicyCompiler.Compile(request with{Providers=request.Providers.Add(secondQueryProvider),SharedDomains=SharedDomainPolicy.CompatibleBinding,Bindings=request.Bindings.Add(request.Bindings[0] with{ScenarioId="legacy.gemini",ProviderId=secondQueryProvider.Id,AuthorizedScopes=c.TargetsFor(true).ToImmutableArray()})},PolicyNow),"policy: distinct query endpoints conflict on a shared hostname");
   Check(PolicyNames.Normalize("BÜCHER.Example.")=="xn--bcher-kva.example"&&PolicyNames.Normalize(".GOOGLE")==".google","policy: IDNA/case/root dot normalization and explicit legacy suffix");
   foreach(string bad in new[]{"*","*.example.test","a..test","-bad.test","a.test:443","a.test/path","127.0.0.1","localhost"," a.test",".127.0.0.1","a_test.example","a.test.."})Reject(()=>PolicyNames.Normalize(bad),"policy: invalid namespace "+bad);
   Check(PolicyNames.Overlaps("a.example.test",".example.test")&&PolicyNames.Overlaps(".sub.example.test",".example.test")&&!PolicyNames.Overlaps("badexample.test",".example.test")&&!PolicyNames.Overlaps("a.test","b.test"),"policy: exact/suffix overlap respects DNS label boundaries");
   var direct=PolicyFixture(true);var dp=new DirectRoute().Plan(direct,PolicyNow);var adapter=new DirectRoute();
   Check(!dp.Blocked&&dp.Diff.Length==0&&dp.AllowedWrites.Length==0&&!adapter.Inspect().Mutates&&!adapter.Prepare(dp).Changed&&!adapter.Apply(dp).Changed&&!adapter.Restore(dp).Changed&&adapter.Verify(dp).Outcome==ObservationOutcome.Unknown,"policy: Direct lifecycle performs zero mutations and gives no application proof");
   Reject(()=>adapter.Apply(plan),"policy: Direct cannot consume native mutation plan");
   PolicyCompiler.ValidatePreview(plan,request,PolicyNow);Check(true,"policy: unchanged complete preview validates");
   var round=PolicyCompiler.Compile(PolicyJson.Read<CompileRequest>(PolicyJson.Write(request)),PolicyNow);
   Check(PolicyJson.Write(plan)==PolicyJson.Write(round),"policy: request/immutable plan JSON round-trip deterministic");
   var reordered=request with{Pack=request.Pack with{Dependencies=request.Pack.Dependencies.Reverse().ToImmutableArray(),Scenarios=request.Pack.Scenarios.Reverse().ToImmutableArray()},Grants=request.Grants.Select(g=>g with{Scopes=g.Scopes.Reverse().ToImmutableArray()}).ToImmutableArray(),Bindings=request.Bindings.Select(b=>b with{AuthorizedScopes=b.AuthorizedScopes.Reverse().ToImmutableArray()}).ToImmutableArray()};
   Check(PolicyCompiler.Compile(reordered,PolicyNow).Generation==plan.Generation,"policy: ordering does not change generation");
   Reject(()=>PolicyCompiler.ValidatePreview(plan,request with{Context=request.Context with{NetworkRevision="network-b"}},PolicyNow),"policy: changed network invalidates preview");
   Reject(()=>PolicyCompiler.ValidatePreview(plan,request with{Context=request.Context with{StateRevision="state-b"}},PolicyNow),"policy: changed policy state invalidates preview");
   Reject(()=>PolicyCompiler.ValidatePreview(plan with{Diff=ImmutableArray<PolicyChange>.Empty},request,PolicyNow),"policy: edited preview rejected despite unchanged generation string");
   Reject(()=>PolicyCompiler.ValidatePreview(plan,request,PolicyNow.AddMinutes(10)),"policy: expired capability invalidates preview");
   Reject(()=>PolicyCompiler.Compile(request with{Schema=2},PolicyNow),"policy: future request schema rejected");
   Reject(()=>PackValidator.Validate(request.Pack with{Schema=2}),"policy: future pack schema rejected");
   Reject(()=>PackValidator.Validate(request.Pack with{MinimumCompiler=2}),"policy: future compiler compatibility rejected");
   Reject(()=>PolicyJson.Read<CompileRequest>(PolicyJson.Write(request).Replace("\"Schema\": 1","\"Execute\": \"powershell evil\", \"Schema\": 1")),"policy: executable/unmapped properties rejected");
   Reject(()=>PolicyJson.Read<CompileRequest>("{\"Schema\":1,\"Schema\":1}"),"policy: duplicate JSON properties rejected");
   Reject(()=>PolicyJson.Read<CompileRequest>("{}"),"policy: missing required constructor fields rejected");
   Reject(()=>PolicyJson.Read<CompileRequest>(new string(' ',262145)),"policy: oversized document rejected");
   var first=request.Pack.Dependencies[0];var second=request.Pack.Dependencies[1];
   ScenarioPack WithNodes(params DependencyContract[] nodes)=>request.Pack with{Dependencies=nodes.ToImmutableArray()};
   Reject(()=>PackValidator.Validate(WithNodes(first with{Requires=ImmutableArray.Create(second.Id)},second with{Requires=ImmutableArray.Create(first.Id)},request.Pack.Dependencies[2],request.Pack.Dependencies[3],request.Pack.Dependencies[4],request.Pack.Dependencies[5],request.Pack.Dependencies[6],request.Pack.Dependencies[7],request.Pack.Dependencies[8])),"policy: selected/unselected dependency cycles rejected");
   Reject(()=>PackValidator.Validate(request.Pack with{Dependencies=request.Pack.Dependencies.SetItem(0,first with{Requires=ImmutableArray.Create("unknown")})}),"policy: unknown dependency rejected");
   var deep=Enumerable.Range(0,17).Select(i=>new DependencyContract("n"+i,"n"+i+".example.test","dns","Any","fixture",i==16?ImmutableArray<string>.Empty:ImmutableArray.Create("n"+(i+1)))).ToImmutableArray();
   Reject(()=>PackValidator.Validate(request.Pack with{Dependencies=request.Pack.Dependencies.AddRange(deep)}),"policy: depth budget enforced");
   Reject(()=>PackValidator.Validate(request.Pack with{Dependencies=Enumerable.Range(0,129).Select(i=>first with{Id="x"+i}).ToImmutableArray()}),"policy: dependency count budget enforced");
   var s0=request.Pack.Scenarios[0];
   foreach(var probe in new[]{new ProbeContract("shell",first.Id,"RUN",1000,1024),new ProbeContract("https",first.Id,"POST",1000,1024),new ProbeContract("dns",first.Id,"QUERY",10001,1024),new ProbeContract("dns",first.Id,"QUERY",1000,65537)})Reject(()=>PackValidator.Validate(request.Pack with{Scenarios=request.Pack.Scenarios.SetItem(0,s0 with{Probes=ImmutableArray.Create(probe)})}),"policy: unsafe or unbounded probe rejected "+probe.Kind+"/"+probe.Method+"/"+probe.TimeoutMs+"/"+probe.MaxBytes);
   var binding=request.Bindings[0];
   Reject(()=>PolicyCompiler.Compile(request with{Bindings=ImmutableArray.Create(binding with{AuthorizedScopes=ImmutableArray.Create("other.example.test")})},PolicyNow),"policy: namespace widening rejected");
   Reject(()=>PolicyCompiler.Compile(request with{Bindings=ImmutableArray.Create(binding with{Exclusions=ImmutableArray.Create(".googleapis.com")})},PolicyNow),"policy: exact/suffix exclusion rejected");
   var noProof=PolicyCompiler.Compile(request with{Providers=request.Providers.Select(p=>p with{ObservedCapabilities=ImmutableArray<CapabilityObservation>.Empty}).ToImmutableArray()},PolicyNow);
   Check(noProof.Blocked&&noProof.AllowedWrites.Length==0&&noProof.Reasons.Any(x=>x.StartsWith("CAPABILITY_NOT_OBSERVED:")),"policy: claims cannot substitute for current observed capability");
   foreach(var grant in new[]{request.Grants[0] with{Revoked=true},request.Grants[0] with{ExpiresUtc=PolicyNow},request.Grants[0] with{OperatorIdentity="another-operator"},request.Grants[0] with{EndpointIdentity="https://other.example.test/dns-query"},request.Grants[0] with{PackRevision="old"},request.Grants[0] with{Scopes=ImmutableArray.Create("other.example.test")}}) {
    var blocked=PolicyCompiler.Compile(request with{Grants=ImmutableArray.Create(grant)},PolicyNow);
    Check(blocked.Blocked&&blocked.AllowedWrites.Length==0&&blocked.TrustChanges.Length>0,"policy: trust boundary/expiry/revocation mismatch blocks writes");
   }
   Check(PolicyCompiler.Compile(request with{Autonomous=true},PolicyNow).Blocked,"policy: manual grant never authorizes autonomous action");
   Check(PolicyCompiler.Compile(request with{Providers=request.Providers.Select(p=>p with{Revoked=true}).ToImmutableArray()},PolicyNow).Blocked,"policy: revoked provider blocks even with proof/grant");
   var shared=request with{Bindings=request.Bindings.Add(binding with{ScenarioId="legacy.gemini",AuthorizedScopes=c.TargetsFor(true).ToImmutableArray()})};
   Reject(()=>PolicyCompiler.Compile(shared,PolicyNow),"policy: shared domain requires explicit policy");
   var sp=PolicyCompiler.Compile(shared with{SharedDomains=SharedDomainPolicy.CompatibleBinding},PolicyNow);
   Check(sp.Bindings.Where(b=>c.Targets.Contains(b.Namespace)).All(b=>b.Owners.Length==2),"policy: compatible shared binding aggregates owners");
   Reject(()=>PolicyCompiler.Compile(shared with{SharedDomains=SharedDomainPolicy.CompatibleBinding,Bindings=shared.Bindings.SetItem(1,shared.Bindings[1] with{Route=RouteKind.Direct,ProviderId=""})},PolicyNow),"policy: conflicting direct/provider same hostname rejected");
   var resource=new PolicyResource(c.Targets[0],RouteKind.NativeDoh,request.Providers[0].EndpointIdentity,ImmutableArray.Create("other/lease-b"),true,"fp","fp",PolicyCompiler.ProviderRouteRevision(request.Providers[0]),request.Providers[0].Bootstrap);
   var retained=PolicyCompiler.Compile(request with{SharedDomains=SharedDomainPolicy.CompatibleBinding,Context=request.Context with{Resources=ImmutableArray.Create(resource)}},PolicyNow);
   Check(retained.Bindings.Single(b=>b.Namespace==resource.Namespace).Owners.Contains("other/lease-b"),"policy: another lease retains shared resource ownership");
   Reject(()=>PolicyCompiler.Compile(direct with{Context=direct.Context with{Resources=ImmutableArray.Create(resource)}},PolicyNow),"policy: direct selection cannot remove another lease resource");
   Reject(()=>PolicyCompiler.Compile(request with{Context=request.Context with{Resources=ImmutableArray.Create(resource with{Owned=false})}},PolicyNow),"policy: foreign effective namespace rejected");
   Reject(()=>PolicyCompiler.Compile(request with{Context=request.Context with{Resources=ImmutableArray.Create(resource with{Fingerprint="changed"})}},PolicyNow),"policy: changed ownership fingerprint rejected");
   var foreignSuffix=resource with{Namespace=".googleapis.com",Owned=false};
   Reject(()=>PolicyCompiler.Compile(request with{Context=request.Context with{Resources=ImmutableArray.Create(foreignSuffix)}},PolicyNow),"policy: foreign suffix overlapping exact selection rejected");
   Reject(()=>PolicyCompiler.Compile(request with{Context=request.Context with{Resources=ImmutableArray.Create(resource with{Namespace=".googleapis.com",EndpointIdentity="https://other.example.test/dns-query",RouteRevision=PolicyCompiler.RouteRevision(RouteKind.NativeDoh,"https://other.example.test/dns-query",resource.Bootstrap)})}},PolicyNow),"policy: existing owned suffix cannot hide conflicting provider for selected exact host");
   Reject(()=>PolicyCompiler.Compile(request with{Context=request.Context with{Resources=ImmutableArray.Create(resource with{Namespace=".googleapis.com"})}},PolicyNow),"policy: overlapping existing suffix lease requires explicit sharing policy");
   Check(!PolicyCompiler.Compile(request with{SharedDomains=SharedDomainPolicy.CompatibleBinding,Context=request.Context with{Resources=ImmutableArray.Create(resource with{Namespace=".googleapis.com"})}},PolicyNow).Blocked,"policy: explicitly compatible existing suffix lease retained");
   Reject(()=>PolicyCompiler.Compile(request with{Context=request.Context with{Resources=ImmutableArray.Create(resource)}},PolicyNow),"policy: existing shared lease requires explicit compatible-binding policy");
   var keep=PolicyCompiler.Compile(request with{Bindings=ImmutableArray<BindingRequest>.Empty,Context=request.Context with{Resources=ImmutableArray.Create(resource)}},PolicyNow);
   Check(keep.Diff.Length==0&&keep.Reasons.Any(x=>x.StartsWith("UNSELECTED_OWNERS_PRESERVED:")),"policy: omitted scenario never discards another lease");
   var own=resource with{Owners=ImmutableArray.Create(binding.ScenarioId+"/"+binding.LeaseId)};
   Check(PolicyCompiler.Compile(request with{Context=request.Context with{Resources=ImmutableArray.Create(own)}},PolicyNow).Diff.All(x=>x.Namespace!=own.Namespace),"policy: unchanged binding yields no resource delta");
   var changedPins=request.Providers[0] with{Bootstrap=ImmutableArray.Create("8.8.8.8")};
   var stalePins=PolicyCompiler.Compile(request with{Providers=ImmutableArray.Create(changedPins)},PolicyNow);
   Check(stalePins.Blocked&&stalePins.AllowedWrites.Length==0&&stalePins.TrustChanges.Length==0&&stalePins.Reasons.Any(x=>x.StartsWith("CAPABILITY_NOT_OBSERVED:")),"policy: changed pins require fresh technical proof independently of operator trust");
   var freshPins=changedPins with{ObservedCapabilities=changedPins.ObservedCapabilities.Select(o=>o with{RouteRevision=PolicyCompiler.ProviderRouteRevision(changedPins)}).ToImmutableArray()};
   var replacement=PolicyCompiler.Compile(request with{Providers=ImmutableArray.Create(freshPins),Context=request.Context with{Resources=ImmutableArray.Create(own)}},PolicyNow);
   Check(!replacement.Blocked&&replacement.Diff.Single(d=>d.Namespace==own.Namespace).Action=="Replace"&&replacement.Diff.Single(d=>d.Namespace==own.Namespace).Bootstrap.SequenceEqual(freshPins.Bootstrap)&&replacement.Preimage.Single().Bootstrap.SequenceEqual(own.Bootstrap.OrderBy(ip=>ip,StringComparer.Ordinal)),"policy: fresh new pins replace owned route with complete old/new pin snapshots");
   var pinProvider=freshPins with{Id="other.pins"};
   Reject(()=>PolicyCompiler.Compile(shared with{SharedDomains=SharedDomainPolicy.CompatibleBinding,Providers=request.Providers.Add(pinProvider),Bindings=shared.Bindings.SetItem(1,shared.Bindings[1] with{ProviderId=pinProvider.Id})},PolicyNow),"policy: same URI with distinct pinned routes cannot share a namespace");
   Reject(()=>PolicyCompiler.Compile(request with{Providers=ImmutableArray.Create(freshPins),SharedDomains=SharedDomainPolicy.CompatibleBinding,Context=request.Context with{Resources=ImmutableArray.Create(resource with{Namespace=".googleapis.com"})}},PolicyNow),"policy: retained suffix lease protects its pinned route even at same URI");
   Check(PolicyCompiler.Compile(request with{Providers=request.Providers.Select(p=>p with{Bootstrap=p.Bootstrap.Reverse().ToImmutableArray()}).ToImmutableArray()},PolicyNow).Generation==plan.Generation,"policy: reordered equivalent pins preserve proof and generation");
   var equivalentProvider=request.Providers[0] with{Id="equivalent.pins",Bootstrap=request.Providers[0].Bootstrap.Reverse().ToImmutableArray()};
   Check(PolicyCompiler.Compile(shared with{SharedDomains=SharedDomainPolicy.CompatibleBinding,Providers=request.Providers.Add(equivalentProvider),Bindings=shared.Bindings.SetItem(1,shared.Bindings[1] with{ProviderId=equivalentProvider.Id})},PolicyNow).Bindings.Where(b=>c.Targets.Contains(b.Namespace)).All(b=>b.Owners.Length==2),"policy: equivalent reordered pinned routes can share explicitly");
   Reject(()=>PolicyCompiler.Compile(request with{Context=request.Context with{Resources=ImmutableArray.Create(own with{Bootstrap=ImmutableArray.Create("8.8.8.8")})}},PolicyNow),"policy: resource revision cannot hide edited preimage pins");
   var wideNodes=Enumerable.Range(0,128).Select(i=>new DependencyContract("wide"+i,"n"+i+".example.test","dns","Any","synthetic fixture",ImmutableArray<string>.Empty)).ToImmutableArray();
   var wideScenarios=Enumerable.Range(0,64).Select(i=>new ScenarioContract("scenario"+i,"wide.service","fixture.client","Unverified Direct fixture",wideNodes.Select(d=>d.Id).ToImmutableArray(),ImmutableArray<string>.Empty,ImmutableArray<string>.Empty,ImmutableArray<ProbeContract>.Empty)).ToImmutableArray();
   var widePack=new ScenarioPack(1,"wide.pack","r1",1,"synthetic bounded stress fixture",ImmutableArray.Create(new ServiceContract("wide.service",ImmutableArray.Create("fixture.client"),wideScenarios.Select(s=>s.Id).ToImmutableArray())),wideScenarios,wideNodes);
   var wideRequest=direct with{Pack=widePack,Bindings=wideScenarios.Select(s=>new BindingRequest(s.Id,RouteKind.Direct,"","fixture.lease",wideNodes.Select(d=>d.Namespace).ToImmutableArray(),ImmutableArray<string>.Empty)).ToImmutableArray(),SharedDomains=SharedDomainPolicy.CompatibleBinding};
   var widePlan=PolicyCompiler.Compile(wideRequest,PolicyNow);
   Check(widePlan.Bindings.Length==128&&widePlan.Bindings.All(b=>b.Owners.Length==64)&&widePlan.Diff.Length==0,"policy: maximum bounded graph compiles shared references without expansion of overlap work");
  }
 }
}
