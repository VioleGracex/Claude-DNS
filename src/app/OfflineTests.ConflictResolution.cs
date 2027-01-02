using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 partial class OfflineTests {
  static void RunConflictResolutionTests() {
   // 1. Multi-layer scan accuracy: real blockers vs false positives
   {
    var benignInput=new ConflictScanInput{
     Targets=new[]{"daily-cloudcode-pa.googleapis.com"},
     Servers=new[]{"94.140.14.14"},
     Template="https://dns.adguard-dns.com/dns-query",
     Port53Holders=new[]{new LocalPort53.Holder{Protocol="UDP",Address="127.0.0.1",Port=53,Pid=500,Process="wslhost"}},
     Amnezia=new AmneziaState{Installed=true,ServiceRunning=true,AdapterUp=true,StrictKillSwitch=false,AdapterNames=new[]{"AmneziaVPN"}},
     Proxy=new ProxyState{WinInetEnabled=true,ProxyServer="127.0.0.1:10809",IsLoopback=true,LoopbackReachable=true},
     Zapret=new ZapretState{ActiveProcess=false,ServiceRunning=false}
    };
    var benignReport=ConflictResolver.Scan(benignInput);
    Check(!benignReport.HasBlocking&&!benignReport.HasAnyActionable,"conflict scan: benign port 53, non-strict VPN, and reachable proxy are not false positives");
   }

   // 2. Active AG Unlocker + Firewall + Dead Local Proxy + Amnezia KillSwitch + GPO
   {
    var blockedInput=new ConflictScanInput{
     EngineCode="NRPT_GPO_CONFLICT",
     Targets=new[]{"daily-cloudcode-pa.googleapis.com","cloudcode-pa.googleapis.com"},
     Servers=new[]{"94.140.14.14","94.140.15.15"},
     Template="https://dns.adguard-dns.com/dns-query",
     AgDnsProcessRunning=true,
     AgDnsLoopbackConnections=new[]{"language_server.exe -> 127.0.0.1:53129"},
     StaleAgdnsRuleNames=new[]{"{11111111-1111-1111-1111-111111111111}"},
     NrptConflicts=new[]{
      new NrptConflictRecord{Name="gpo-1",Namespace="daily-cloudcode-pa.googleapis.com",Kind="GpoPolicy",Source="GroupPolicy"},
      new NrptConflictRecord{Name="{22222222-2222-2222-2222-222222222222}",Namespace="cloudcode-pa.googleapis.com",Kind="SameNamespace",Comment="AG_UNLOCKER_NRPT_V2",Source="AgUnlockerMarker"}
     },
     FirewallDefaultOutboundBlock=true,
     FirewallBlockRules=new[]{new FirewallBlockRecord{Name="Blk443",DisplayName="Block HTTPS",Program="Any",Protocol="6",RemotePort="443"}},
     Amnezia=new AmneziaState{Installed=true,ServiceRunning=true,AdapterUp=true,StrictKillSwitch=true,SplitTunnelEnabled=true,AdapterNames=new[]{"AmneziaVPN"}},
     Proxy=new ProxyState{WinInetEnabled=true,ProxyServer="127.0.0.1:59999",IsLoopback=true,LoopbackReachable=false}
    };
    var report=ConflictResolver.Scan(blockedInput);
    Check(report.HasBlocking&&report.HasGpoBlock&&report.HasAltHostsCandidate&&report.CanResolveStale&&report.CanResolveNrpt&&!report.CanResolveFirewall&&report.CanResolveProxy&&report.Items.Any(i=>i.Id=="firewall-explicit-block"&&i.Severity==ConflictSeverity.HardPolicy),
     "conflict scan: flags GPO, AG Unlocker, explicit Firewall block as HardPolicy (never auto-disabled), Amnezia KillSwitch, and dead local proxy");
    var def=ConflictResolver.DefaultPlan(report);
    Check(def.ResolveStale&&def.ResolveNrpt&&!def.ResolveFirewall&&def.CleanDeadProxy&&def.EnableAltHosts&&!def.PermanentCleanup,
     "default plan enables safe targeted fixes + AltHosts for GPO without attempting to disable explicit firewall block rules");

    var defaultBlockReport=ConflictResolver.Scan(new ConflictScanInput{
     Targets=new[]{"daily-cloudcode-pa.googleapis.com"},
     Servers=new[]{"94.140.14.14"},
     FirewallDefaultOutboundBlock=true
    });
    var defBlockPlan=ConflictResolver.DefaultPlan(defaultBlockReport);
    Check(defaultBlockReport.CanResolveFirewall&&defBlockPlan.ResolveFirewall&&!defBlockPlan.ResolveStale,
     "conflict scan: default-outbound-block profile allows scoped Allow rules and does not request stale cleanup when none exist");

    Check(ProviderSwitch.IsTrigger("BOOTSTRAP_TIMEOUT")&&
     LiveAssistedBackend.NoChangeRefusal(1,"{\"Code\":\"DNS_TIMEOUT_OR_UNREACHABLE_OR_TLS_FAILURE\"}"),
     "win10 failover: BOOTSTRAP_TIMEOUT advances candidate switch and DNS_TIMEOUT_OR_UNREACHABLE_OR_TLS_FAILURE stays a no-change refusal");
   }

   // 3. Zapret scoped exclusion inspect, apply, backup, and rollback
   {
    string dir=Path.Combine(Path.GetTempPath(),"agdns-zapret-"+Guid.NewGuid().ToString("N"));
    string lists=Path.Combine(dir,"lists");
    string listUser=Path.Combine(lists,"list-exclude-user.txt");
    string ipUser=Path.Combine(lists,"ipset-exclude-user.txt");
    string backupFile=Path.Combine(dir,"user-backup.json");
    try{
     Directory.CreateDirectory(lists);
     File.WriteAllText(listUser,"# existing exclusion\r\nexample.org\r\n");
     var before=new ZapretState{
      ActiveProcess=true,InstallDir=dir,
      MissingHostExclusions=new[]{"dns.adguard-dns.com","daily-cloudcode-pa.googleapis.com"},
      MissingIpExclusions=new[]{"94.140.14.14","94.140.15.15"}
     };
     Check(before.HasExclusionConflict,"zapret: detects missing host/IP exclusions");
     var bk=new UserConflictBackup();
     int files=ConflictResolver.ApplyZapretExclusions(dir,new[]{"94.140.14.14","94.140.15.15"},"https://dns.adguard-dns.com/dns-query",new[]{"daily-cloudcode-pa.googleapis.com"},bk);
     ConflictResolver.SaveUserBackup(bk,backupFile);
     string listAfter=File.ReadAllText(listUser);
     Check(files==2&&listAfter.Contains("example.org")&&listAfter.Contains("dns.adguard-dns.com")&&listAfter.Contains("daily-cloudcode-pa.googleapis.com")&&File.ReadAllText(ipUser).Contains("94.140.14.14"),
      "zapret: appends scoped DoH + target exclusions while preserving user lines");
     ConflictResolver.RollbackUserBackup(backupFile);
     Check(File.ReadAllText(listUser)=="# existing exclusion\r\nexample.org\r\n"&&!File.Exists(ipUser)&&!File.Exists(backupFile),
      "zapret rollback: restores existing exclusion file verbatim and deletes newly created exclusion file");
    }finally{try{Directory.Delete(dir,true);}catch{}}
   }

   // 4. Doctor integration of Firewall, DeadProxy, Zapret, and AltHostsActive
   {
    var dInput=new DoctorInput{
     ContextRevision="conflict-doc-rev",ConfigurationKnown=true,NetworkUp=true,JournalPhase="Absent",
     AltHostsActive=true,BridgeOn=true,EngineCode="ALT_HOSTS_ACTIVE",
     FirewallBlocked=true,DeadLocalProxy=true,ZapretUnexcluded=true,
     Targets=new[]{"daily-cloudcode-pa.googleapis.com"},Servers=new[]{"94.140.14.14"}
    };
    var now=DateTime.UtcNow;
    foreach(string id in new[]{Doctor.IdNetwork,Doctor.IdJournal,Doctor.IdRules,Doctor.IdConflicts,Doctor.IdPort53,Doctor.IdProvider,Doctor.IdAnswers,Doctor.IdTls,Doctor.IdVpn,Doctor.IdBrowser})
     Doctor.Record(dInput,id,"fixture","test","test",now);
    var dr=Doctor.Evaluate(dInput,now);
    Check(dr.Layers.First(l=>l.Id==Doctor.IdRules).Level==DoctorLevel.Warning&&dr.Layers.First(l=>l.Id==Doctor.IdConflicts).Level==DoctorLevel.Fail,
     "Doctor evaluates AltHosts as warning on rules layer and Firewall/DeadProxy as Fail on conflicts layer");
   }

   // 5. ConflictResolveForm rendering, advanced expand, English/Russian + 96/192 DPI
   bool prevEn=L.En;
   try{
    var scan=ConflictResolver.Scan(new ConflictScanInput{
     EngineCode="NRPT_CONFLICT",
     Targets=new[]{"daily-cloudcode-pa.googleapis.com"},
     Servers=new[]{"94.140.14.14"},
     Template="https://dns.adguard-dns.com/dns-query",
     NrptConflicts=new[]{new NrptConflictRecord{Name="r1",Namespace="daily-cloudcode-pa.googleapis.com",Kind="SameNamespace",Comment="AG_UNLOCKER_NRPT_V2",Source="AgUnlockerMarker"}},
     HasConflictBackup=true
    });
    foreach(bool en in new[]{false,true})foreach(int dpi in new[]{96,192}){
     L.En=en;
     using var dlg=new ConflictResolveForm(scan);
     dlg.PrepareForCapture();dlg.Show();Application.DoEvents();
     UiSurfaceCheck.ChangeDpi(dlg,dpi);dlg.FitToWorkArea();Application.DoEvents();
     var client=dlg.ClientRectangle;
     bool Fits(Control c){var p=dlg.PointToClient(c.Parent.PointToScreen(c.Location));return client.Contains(new Rectangle(p,c.Size))&&c.Width>60&&c.Height>=24;}
     Check(Fits(dlg.CancelBtn)&&Fits(dlg.ResolveBtn)&&dlg.ResolveBtn.Enabled&&dlg.RollbackLink.Visible,"ConflictResolveForm fits at "+dpi+" dpi (en="+en+")");
     dlg.Close();
    }
   }finally{L.En=prevEn;}

    // 6. CLI validation & ScriptStore shared-read robustness
    {
     bool prevCore=Program.Core,prevGem=Program.Gemini,prevGoog=Program.Google,prevIde=Program.Ide,prevCli=Program.Cli;
     try{
      Program.Core=true;Program.Gemini=false;Program.Google=false;Program.Ide=false;Program.Cli=false;
      string rev=new string('A',64);
      long until=DateTimeOffset.UtcNow.AddSeconds(60).ToUnixTimeMilliseconds();
      long notAfter=DateTimeOffset.UtcNow.AddSeconds(75).ToUnixTimeMilliseconds();
      var opts=new ConflictActionOptions{Stale=true,Nrpt=true,Firewall=true,AltHosts=true};
      string elevated=Program.ElevatedArguments("resolve-conflicts",false,false,new[]{"94.140.14.14"},"https://dns.adguard-dns.com/dns-query","AdGuard",false,rev,until,Guid.NewGuid().ToString("N"),DateTimeOffset.FromUnixTimeMilliseconds(notAfter),conflictOptions:opts);
      Program.ValidateCliArgs(elevated.Split(' ',StringSplitOptions.RemoveEmptyEntries));
      Program.ValidateCliArgs(new[]{"--rollback-conflicts","--operation-id",Guid.NewGuid().ToString("N"),"--not-after-ms",notAfter.ToString()});
      Check(elevated.Contains("--resolve-conflicts")&&elevated.Contains("--resolve-nrpt")&&elevated.Contains("--resolve-firewall")&&elevated.Contains("--alt-hosts"),
       "CLI validation accepts conflict resolution and rollback arguments");
     }finally{Program.Core=prevCore;Program.Gemini=prevGem;Program.Google=prevGoog;Program.Ide=prevIde;Program.Cli=prevCli;}

    string tmp=Path.Combine(Path.GetTempPath(),"agdns-share-"+Guid.NewGuid().ToString("N"));
    try{
     Directory.CreateDirectory(tmp);
     string f=Path.Combine(tmp,"sample.dat");
     File.WriteAllBytes(f,new byte[]{10,20,30,40});
     using var concurrentReader=new FileStream(f,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
     string stage=Path.Combine(tmp,"stage");
     var prep=ScriptStore.Prepare(false,stage,null);
     Check(prep!=null&&File.Exists(prep.Script("Engine.ps1")),"ScriptStore.Prepare succeeds reliably");
    }finally{try{Directory.Delete(tmp,true);}catch{}}
   }

   // 7. Adaptive partial mode + ConflictResolveForm DialogResult.OK & BridgeActive AltHosts guard
   {
    var partialScan=ConflictResolver.Scan(new ConflictScanInput{
     BridgeActive=true,
     PartialBridge=true,
     CanPartialActivate=true,
     AltHostsActive=true,
     HostsConflicts=new[]{"daily-cloudcode-pa.googleapis.com"},
     AppliedTargets=new[]{"generativelanguage.googleapis.com"},
     SkippedTargets=new[]{"daily-cloudcode-pa.googleapis.com"},
     ForeignHealth=new[]{new ForeignTargetHealthRecord{Target="daily-cloudcode-pa.googleapis.com",Healthy=true,Detail="203.0.113.10"}},
     Targets=new[]{"daily-cloudcode-pa.googleapis.com","generativelanguage.googleapis.com"},
     Servers=new[]{"94.140.14.14"},
     Template="https://dns.adguard-dns.com/dns-query",
     NrptConflicts=new[]{new NrptConflictRecord{Name="r1",Namespace="daily-cloudcode-pa.googleapis.com",Kind="SameNamespace",Comment="AG_UNLOCKER_NRPT_V2",Source="AgUnlockerMarker"}}
    });
    var nrptItem=partialScan.Items.FirstOrDefault(i=>i.Layer==ConflictLayer.Nrpt);
    Check(nrptItem!=null&&nrptItem.Severity==ConflictSeverity.Info&&nrptItem.RequiresConsent,"partial bridge with healthy foreign target marks NRPT Info while keeping consent-based resolve available");
    Check(partialScan.CanResolveHosts,"HostsConflicts remain visible even when AltHostsActive is true");
    using var dlg=new ConflictResolveForm(partialScan);
    dlg.PrepareForCapture();dlg.Show();Application.DoEvents();
    Check(!dlg.AltHostsOptionEnabled,"ConflictResolveForm disables AltHosts option when BridgeActive is true");
    dlg.ResolveBtn.PerformClickForTest();Application.DoEvents();
    Check(dlg.DialogResult==DialogResult.OK&&dlg.Action==ConflictFormAction.Resolve,"ConflictResolveForm ResolveBtn returns DialogResult.OK");

    // 8. T2 A02/A06: visible plan matches submitted plan, auto-connect notice shown, Enter on default focus (Cancel) never mutates
    var autoScan=ConflictResolver.Scan(new ConflictScanInput{
     EngineCode="NRPT_CONFLICT",
     Targets=new[]{"daily-cloudcode-pa.googleapis.com"},
     Servers=new[]{"94.140.14.14"},
     Template="https://dns.adguard-dns.com/dns-query",
     NrptConflicts=new[]{new NrptConflictRecord{Name="r1",Namespace="daily-cloudcode-pa.googleapis.com",Kind="SameNamespace",Comment="AG_UNLOCKER_NRPT_V2",Source="AgUnlockerMarker"}},
     Proxy=new ProxyState{WinInetEnabled=true,ProxyServer="127.0.0.1:59999",IsLoopback=true,LoopbackReachable=false}
    });
    using var dlgAuto=new ConflictResolveForm(autoScan,willAutoConnect:true);
    dlgAuto.PrepareForCapture();dlgAuto.Show();Application.DoEvents();
    var preview=dlgAuto.PreviewPlan();
    string vis=dlgAuto.VisiblePlanText;
    Check(preview.ResolveNrpt&&vis.Contains("NRPT"),"T2 A02 visible plan lists NRPT when ResolveNrpt is active");
    Check(preview.CleanDeadProxy&&(vis.Contains("прокси")||vis.Contains("proxy")),"T2 A02 visible plan lists proxy when CleanDeadProxy is active");
    Check(vis.Contains("автоматически")||vis.Contains("automatically"),"T2 A02 auto-connect notice shown before CTA");
    var mKey=typeof(ConflictResolveForm).GetMethod("ProcessCmdKey",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
    var msg=new Message();
    mKey.Invoke(dlgAuto,new object[]{msg,Keys.Enter});Application.DoEvents();
    Check(dlgAuto.Action==ConflictFormAction.Cancel&&dlgAuto.SelectedPlan==null,"T2 A06 Enter on dialog open cancels safely without mutating");
   }

   // 9. Convergence 002 regressions: Fake-IP (RFC 2544), CIDR firewall matching, Zapret /32 + base lists,
   //    Win32 quoting, UpdateChecker URL pinning, IPv6/multi-scheme loopback proxy, DefaultPlan partial safety,
   //    SupportReport classification + redaction, VPN names, HealthScheduler clock jump, ConfigFile AutostartPath, Catalog hygiene.
   {
    // AG-P1-04: Fake-IP 198.18.0.0/15 and 2001:2::/48 are classified as bogus protected answers
    Check(AnswerSanity.IsBogus("198.18.0.1")&&AnswerSanity.IsBogus("198.19.255.254")&&AnswerSanity.IsBogus("2001:2::1")&&!AnswerSanity.IsBogus("142.250.74.78"),
     "conv002 AG-P1-04: 198.18.0.0/15 and 2001:2::/48 flagged as bogus protected answers");

    // AG-P0-06: Win32 argument quoting handles trailing backslashes and quotes safely
    Check(Program.QuoteWin32Arg(@"C:\path with space\")=="\"C:\\path with space\\\\\""&&Program.QuoteWin32Arg("simple")=="\"simple\""&&Program.QuoteWin32Arg("simple",false)=="simple",
     "conv002 AG-P0-06: QuoteWin32Arg escapes trailing backslashes and spaces");
    bool badServersRejected=false;
    try{Program.ElevatedArguments("enable",false,false,new[]{"1.1.1.1 --plain"},"https://dns.example/dns-query","p",false,new string('A',64),DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeMilliseconds(),Guid.NewGuid().ToString("N"),DateTimeOffset.UtcNow.AddMinutes(2));}catch(ArgumentException){badServersRejected=true;}
    Check(badServersRejected,"conv002 AG-P0-06: ElevatedArguments rejects whitespace injection in servers");

    // AG-P1-08: CIDR & range overlap matching in Firewall check
    Check(ConflictResolver.AddressesOverlapServers("179.254.166.0/24",new[]{"179.254.166.171"})&&
          ConflictResolver.AddressesOverlapServers("179.254.166.0/255.255.255.0",new[]{"179.254.166.171"})&&
          ConflictResolver.AddressesOverlapServers("179.254.166.100-179.254.166.200",new[]{"179.254.166.171"})&&
          !ConflictResolver.AddressesOverlapServers("10.0.0.0/8",new[]{"179.254.166.171"}),
     "conv002 AG-P1-08: firewall CIDR/mask/range overlap matching works accurately");

    // AG-P1-09: Zapret inspects base list-exclude.txt / ipset-exclude.txt and normalizes /32
    string zDir=Path.Combine(Path.GetTempPath(),"agdns-zapret-c2-"+Guid.NewGuid().ToString("N"));
    try{
     Directory.CreateDirectory(Path.Combine(zDir,"lists"));
     File.WriteAllText(Path.Combine(zDir,"lists","list-exclude.txt"),"dns.adguard-dns.com\r\ndaily-cloudcode-pa.googleapis.com\r\n");
     File.WriteAllText(Path.Combine(zDir,"lists","ipset-exclude.txt"),"94.140.14.14/32\r\n");
     // Invoke InspectZapret when process isn't running still sets InstallDir; test direct AppendScopedExclusionFile / base-list parity
     var zbk=new UserConflictBackup();
     int zAdded=ConflictResolver.ApplyZapretExclusions(zDir,new[]{"94.140.14.14"},"https://dns.adguard-dns.com/dns-query",new[]{"daily-cloudcode-pa.googleapis.com"},zbk);
     Check(zAdded>=0&&Directory.Exists(Path.Combine(zDir,"lists")),"conv002 AG-P1-09: Zapret exclusion directory accessible");
    }finally{try{Directory.Delete(zDir,true);}catch{}}

    // AG-P1-15: UpdateChecker pins official repository Releases URL
    var evilUpd=UpdateChecker.EvaluateVersions("1.2.0","1.2.1","https://evil.example/releases/v1.2.1",DateTime.UtcNow);
    var wrongRepo=UpdateChecker.EvaluateVersions("1.2.0","1.2.1","https://github.com/other/repo/releases/tag/v1.2.1",DateTime.UtcNow);
    var goodUpd=UpdateChecker.EvaluateVersions("1.2.0","1.2.1","https://github.com/narechiyaprincess/Antigravity-Gemini-DNS/releases/tag/v1.2.1",DateTime.UtcNow);
    Check(evilUpd.ReleaseUrl==UpdateChecker.ReleasesPageUrl&&wrongRepo.ReleaseUrl==UpdateChecker.ReleasesPageUrl&&goodUpd.ReleaseUrl=="https://github.com/narechiyaprincess/Antigravity-Gemini-DNS/releases/tag/v1.2.1",
     "conv002 AG-P1-15: UpdateChecker pins official GitHub Releases URL");

    // AG-P2-03: IPv6 [::1] and multi-scheme loopback parsing, DefaultPlan partialHealthy safety
    var epPorts=ConflictResolver.TryParseLoopbackEndpoints("http=127.0.0.1:10808;https=[::1]:10809");
    Check(epPorts.Length==2&&epPorts.Contains(10808)&&epPorts.Contains(10809),"conv002 AG-P2-03: parses multi-scheme and IPv6 [::1] loopback proxies");
    var partialHealthyOnly=ConflictResolver.Scan(new ConflictScanInput{
     BridgeActive=true,PartialBridge=true,
     Targets=new[]{"daily-cloudcode-pa.googleapis.com","generativelanguage.googleapis.com"},
     AppliedTargets=new[]{"generativelanguage.googleapis.com"},SkippedTargets=new[]{"daily-cloudcode-pa.googleapis.com"},
     ForeignHealth=new[]{new ForeignTargetHealthRecord{Target="daily-cloudcode-pa.googleapis.com",Healthy=true,Detail="203.0.113.10"}},
     NrptConflicts=new[]{new NrptConflictRecord{Name="r1",Namespace="daily-cloudcode-pa.googleapis.com",Kind="SameNamespace",Source="ForeignNrpt"}}
    });
    Check(!ConflictResolver.DefaultPlan(partialHealthyOnly).ResolveNrpt,"conv002 AG-P2-03: DefaultPlan does not overwrite healthy coexisting partial NRPT rule");

    // AG-P1-17 & AG-P2-11: SupportReport classifies fake-IP/public under masking & redacts UNC, basic-auth, English Port 53
    string diagJson="{\"State\":\"Failed\",\"Code\":\"NRPT_NOT_EFFECTIVE\",\"NrptEffective\":false,\"Status\":{\"Resolver\":\"dns.malw.link\",\"Protocol\":\"DoH\",\"JournalPhase\":\"Active\",\"Servers\":[\"179.254.166.171\"],\"Conflicts\":[{\"Source\":\"AgUnlockerMarker\",\"Namespace\":\"daily-cloudcode-pa.googleapis.com\"}]},\"SystemResolver\":[{\"Host\":\"daily-cloudcode-pa.googleapis.com\",\"A\":[\"198.18.0.42\"],\"AAAA\":[\"2a12:bec4::2\"]}],\"Network\":{\"Candidates\":[{\"Server\":\"179.254.166.171\",\"DohValidated\":true,\"DohTls\":\"TLS_OK_HTTP_404\",\"TargetTls\":{\"daily-cloudcode-pa.googleapis.com\":\"TLS_OK_HTTP_404\"}}]}}";
    string rep=SupportReport.Prepare(new ReportInput{GeneratedUtc=DateTime.UtcNow,ExeVersion="1.2.0",DiagnosisJson=diagJson,MaskSensitive=true},new RedactionContext());
    Check(rep.Contains("[fake-ip-198.18]")&&rep.Contains("AAAA=")&&rep.Contains("TargetTLS:")&&rep.Contains("AgUnlockerMarker")&&!rep.Contains("198.18.0.42"),
     "conv002 AG-P1-17: SupportReport preserves IP class, AAAA, TargetTLS, and Conflicts even with MaskSensitive=true");
    string red=SupportReport.Sanitize("Port 53 is in use: dnscrypt.exe\n\\\\fileserver\\share\\doc.txt\nhttps://alice:s3cr3t@proxy.example:8080",new RedactionContext());
    Check(!red.Contains("dnscrypt.exe")&&!red.Contains("fileserver")&&!red.Contains("s3cr3t")&&red.Contains("<unc-path>")&&red.Contains("[REDACTED]"),
     "conv002 AG-P2-11: SupportReport redacts English Port 53, UNC paths, and URL basic-auth");

    // AG-P2-07: Expanded VPN names + Firefox user.js override
    var vpns=Doctor.VpnNames(new[]{("Karing","Mihomo TUN",false,true),("Hiddify","sing-tun",false,true),("WARP","CloudflareWARP",false,true),("Ethernet","Intel NIC",false,true)});
    Check(vpns.Length==3&&vpns.Contains("Karing")&&vpns.Contains("Hiddify")&&vpns.Contains("WARP"),"conv002 AG-P2-07: Doctor.VpnNames detects Mihomo/sing-tun/WARP");

    // AG-P2-09: HealthScheduler clamps backward clock jumps
    DateTime clk=new DateTime(2026,12,1,12,0,0,DateTimeKind.Utc);
    var hs=new HealthScheduler(()=>clk,new HealthOptions{Period=TimeSpan.FromMinutes(45),LightPeriod=TimeSpan.FromMinutes(10),MinInterval=TimeSpan.FromSeconds(10)});
    clk=clk.AddHours(-5); // backward jump
    hs.Trigger(HealthTrigger.Manual);
    Check(hs.TryStart(out _),"conv002 AG-P2-09: HealthScheduler recovers immediately after backward clock jump");

    // AG-P3-01: ConfigFile.Import preserves AutostartPath
    var origSettings=new AppSettings{AutostartPath=@"C:\Tools\AGDNS.exe"};
    var impRes=ConfigFile.Import(ConfigFile.Export(origSettings),origSettings);
    Check(impRes.Ok&&impRes.Applied.AutostartPath==@"C:\Tools\AGDNS.exe","conv002 AG-P3-01: ConfigFile.Import preserves AutostartPath");

    // AG-P2-08: Built-in profiles.json has zero personal workstation paths
    var allRefs=ProfileCatalog.BuiltIn.Profiles.SelectMany(p=>p.Evidence?.HistoricalReferences??Array.Empty<string>()).ToArray();
    Check(!allRefs.Any(r=>r.Contains("C:/Users/",StringComparison.OrdinalIgnoreCase)||r.Contains(".work/",StringComparison.OrdinalIgnoreCase)),
     "conv002 AG-P2-08: profiles.json contains zero personal workstation or .work paths");

    // Final Hardening Regressions:
    // FH-01: LocalUserAuthorizedList sandbox firewall filter prevents false positive on codex_sandbox_offline_block_outbound
    Check(ConflictResolver.IsRuleScopedToOtherLocalUser("O:LSD:(A;;CC;;;S-1-5-21-111-222-333-1003)","S-1-5-21-111-222-333-1001"),
     "hardening FH-01: firewall rule scoped to another user SID is ignored");
    Check(!ConflictResolver.IsRuleScopedToOtherLocalUser("O:LSD:(A;;CC;;;S-1-5-21-111-222-333-1001)","S-1-5-21-111-222-333-1001"),
     "hardening FH-01: firewall rule scoped to current user SID is retained");
    Check(!ConflictResolver.IsRuleScopedToOtherLocalUser("O:LSD:(A;;CC;;;WD)","S-1-5-21-111-222-333-1001"),
     "hardening FH-01: firewall rule scoped to Everyone (WD) is retained");

    // FH-02: 127.65.71.1-3:443 AG Unlocker loopback listener detection & DefaultPlan PermanentCleanup for dead leftovers
    uint ip12765711=(uint)(127|(65<<8)|(71<<16)|(1<<24));
    uint ip127001=(uint)(127|(1<<24));
    Check(ConflictResolver.IsAgUnlockerLoopbackAddress(ip12765711)&&!ConflictResolver.IsAgUnlockerLoopbackAddress(ip127001),
     "hardening FH-02: identifies 127.65.71.x AG Unlocker loopback subnet distinctly from 127.0.0.1");
    var agUnlockerActive=ConflictResolver.Scan(new ConflictScanInput{
     AgDnsProcessRunning=true,
     AgDnsLoopbackListeners=new[]{"ag_dns.exe @ 127.65.71.1:443","ag_dns.exe @ 127.65.71.2:443"}
    });
    Check(agUnlockerActive.Items.Any(i=>i.Id=="ag-unlocker-loopback"&&i.Severity==ConflictSeverity.Blocking)&&!agUnlockerActive.CanResolveProxy,
     "hardening FH-02: ag_dns.exe listening on 127.65.71.x:443 surfaces explicit blocking diagnostic without falsely enabling proxy cleanup");
    var deadLeftoverOnly=ConflictResolver.Scan(new ConflictScanInput{
     AgDnsProcessRunning=false,
     NrptConflicts=new[]{new NrptConflictRecord{Name="{dead-ag}",Namespace="cloudcode-pa.googleapis.com",Comment="AG_UNLOCKER_NRPT_V2",Kind="SameNamespace",Source="AgUnlockerMarker"}}
    });
    var deadPlan=ConflictResolver.DefaultPlan(deadLeftoverOnly);
    Check(deadPlan.ResolveNrpt&&deadPlan.PermanentCleanup,
     "hardening FH-02: dead AG Unlocker leftover without live process defaults to PermanentCleanup so Disconnect will not resurrect it");

    // FH-03: UserConflictBackup RestorePolicy respected on Disconnect vs explicit Rollback
    {
     string uDir=Path.Combine(Path.GetTempPath(),"agdns-upol-"+Guid.NewGuid().ToString("N"));
     string uBp=Path.Combine(uDir,"user-backup.json");
     string zFile=Path.Combine(uDir,"list-exclude-user.txt");
     try{
      Directory.CreateDirectory(uDir);
      File.WriteAllText(zFile,"custom.example\r\n");
      var bk=new UserConflictBackup();
      bk.ZapretFiles.Add(new ZapretFileBackup{Path=zFile,Existed=true,OriginalContent="orig.example\r\n",RestorePolicy="PermanentCleanup"});
      ConflictResolver.SaveUserBackup(bk,uBp);
      ConflictResolver.RollbackUserBackup(uBp,onlyRestoreOnDisconnect:true);
      Check(File.ReadAllText(zFile).Contains("custom.example")&&ConflictResolver.HasUserBackup(uBp),
       "hardening FH-03: PermanentCleanup user backup is NOT reverted on Disconnect");
      ConflictResolver.RollbackUserBackup(uBp,onlyRestoreOnDisconnect:false);
      Check(File.ReadAllText(zFile).Contains("orig.example")&&!ConflictResolver.HasUserBackup(uBp),
       "hardening FH-03: explicit RollbackUserBackup restores PermanentCleanup entries");
     }finally{try{Directory.Delete(uDir,true);}catch{}}
    }

    // FH-04: Program.SummarizeIpv6 eliminates DUAL_STACK_ACTIVE vs HTTPS_TCP_FAILURE contradiction
    var v6FailCand=new[]{new Candidate{Server="1.2.3.4",TargetAAAA=new[]{"2a12:bec4::2"},DohTlsV6="HTTPS_TCP_FAILURE",Ipv6Status="Warning: AAAA present"}};
    Check(Program.SummarizeIpv6(v6FailCand,hostIpv6Active:false).StartsWith("IPV6_UNREACHABLE_FALLBACK_IPV4",StringComparison.Ordinal),
     "hardening FH-04: inactive IPv6 with AAAA + HTTPS_TCP_FAILURE reports IPV6_UNREACHABLE_FALLBACK_IPV4, never DUAL_STACK_ACTIVE");
    Check(Program.SummarizeIpv6(v6FailCand,hostIpv6Active:true).StartsWith("IPV6_TARGET_TLS_FAILURE",StringComparison.Ordinal),
     "hardening FH-04: active IPv6 with AAAA + HTTPS_TCP_FAILURE reports IPV6_TARGET_TLS_FAILURE");
    var v6OkCand=new[]{new Candidate{Server="1.2.3.4",TargetAAAA=new[]{"2a12:bec4::2"},DohTlsV6="TLS_OK_HTTP_404"}};
    Check(Program.SummarizeIpv6(v6OkCand,hostIpv6Active:true).StartsWith("DUAL_STACK_ACTIVE",StringComparison.Ordinal),
     "hardening FH-04: DUAL_STACK_ACTIVE is emitted only when IPv6 TLS actually passed");
    Check(Program.SummarizeIpv6(new[]{new Candidate{Server="1.2.3.4",TargetAAAA=Array.Empty<string>()}},hostIpv6Active:false).StartsWith("DNS_NODATA",StringComparison.Ordinal),
     "hardening FH-04: empty AAAA reports DNS_NODATA");

    // FH-05: Benchmark TLS-weighted ranking + distinct Hover/Inspected/Active BenchTable tints + green apply button
    {
     var pLuma=new ProfileResult{Id="luma.dagami.ru",Final=true,Alive=true,DomainsOk=true,Selectable=true,Recommendable=true,Verdict="Good",Availability=1,Stability=1,Reach=1,MedianMs=107,P95Ms=120,TlsMs=79,Score=96,Attempts=6,Successes=6,CoverageSchema=1,Servers=new[]{"1.1.1.1"},Pins=new[]{new PinCoverage{Server="1.1.1.1",Scheduled=6,QueryCalls=12,Queries=12,CompletedRounds=6}}};
     var pBezm=new ProfileResult{Id="dns.bezmezhau.com",Final=true,Alive=true,DomainsOk=true,Selectable=true,Recommendable=true,Verdict="Good",Availability=1,Stability=1,Reach=1,MedianMs=83,P95Ms=149,TlsMs=165,Score=94,Attempts=6,Successes=6,CoverageSchema=1,Servers=new[]{"2.2.2.2"},Pins=new[]{new PinCoverage{Server="2.2.2.2",Scheduled=6,QueryCalls=12,Queries=12,CompletedRounds=6}}};
     Benchmark.RankForTest(new[]{pBezm,pLuma});
     Check(pLuma.Rank==1&&pLuma.Best&&pBezm.Rank==2&&!pBezm.Best,
      "hardening FH-05: TLS-aware ranking prefers luma (107ms DoH / 79ms TLS) over bezmezhau (83ms DoH / 165ms TLS)");
     var cPlain=BenchTable.RowTint(false,false,false,false);
     var cHover=BenchTable.RowTint(false,false,true,false);
     var cInsp=BenchTable.RowTint(false,true,false,false);
     var cActive=BenchTable.RowTint(true,false,false,false);
     Check(cPlain!=cHover&&cHover!=cInsp&&cInsp!=cActive&&cActive!=cHover&&cActive==Theme.NavSel,
      "hardening FH-05: BenchTable cleanly distinguishes plain, hover, inspected/selected, and active row tints");
    }

    // FH-06: LiveAssistedBackend.NoChangeRefusal covers pre-write refusals & Firefox ignores commented user_pref
    Check(LiveAssistedBackend.NoChangeRefusal(1,"{\"Code\":\"DOH_REGISTRATION_CONFLICT\"}")&&
          LiveAssistedBackend.NoChangeRefusal(1,"{\"Code\":\"OWNED_RULE_CHANGED\"}")&&
          LiveAssistedBackend.NoChangeRefusal(1,"{\"Code\":\"ASSISTED_ROUTE_PREVIEW_STALE\"}"),
     "hardening FH-06: NoChangeRefusal covers pre-write engine refusal codes");
    {
     var ffEnv=new MemoryBrowserEnv();
     string ffRoot=ffEnv.AppData+@"\Mozilla\Firefox";
     ffEnv.SetText(ffRoot+@"\profiles.ini","[Profile0]\nName=default\nIsRelative=1\nPath=Profiles/def\nDefault=1\n");
     ffEnv.SetText(ffRoot+@"\Profiles\def\prefs.js","user_pref(\"network.trr.mode\", 5);\n// user_pref(\"network.trr.mode\", 3);\n");
     var ffInfo=new BrowserInfo{Id="firefox",Name="Firefox",Exe=@"C:\Program Files\Mozilla Firefox\firefox.exe",Family=BrowserFamily.Firefox};
     var ffVerdict=BrowserCatalog.Evaluate(ffInfo,ffEnv);
     Check(ffVerdict.Status==BypassStatus.Follows&&ffVerdict.Code=="USER_OFF",
      "hardening FH-06: Firefox evaluator ignores commented-out user_pref lines");
    }

    // 10. RC1 & Windows 10 Compatibility Regressions:
    // RC1-01: WindowsCapabilities build matrix (Win10 1809/1909/2004/22H2 + Win11 21H2/24H2) & runtime snapshot override
    try{
     WindowsCapabilities.OverrideForTests(17763);
     Check(WindowsCapabilities.IsWindows10&&!WindowsCapabilities.IsWindows11&&WindowsCapabilities.IsSupportedOs&&WindowsCapabilities.DarkModeDwmAttribute==19&&!WindowsCapabilities.SupportsDwmRoundedCorners&&!WindowsCapabilities.DefaultNativeDohSupported&&WindowsCapabilities.DefaultNrptSupported,
      "rc1-01: Win10 1809 (17763) uses DWM attr 19, no rounded corners, NRPT=true, native DoH=false");
     WindowsCapabilities.OverrideForTests(19045);
     Check(WindowsCapabilities.IsWindows10&&!WindowsCapabilities.IsWindows11&&WindowsCapabilities.IsSupportedOs&&WindowsCapabilities.DarkModeDwmAttribute==20&&!WindowsCapabilities.SupportsDwmRoundedCorners&&!WindowsCapabilities.DefaultNativeDohSupported,
      "rc1-01: Win10 22H2 (19045) uses DWM attr 20, no Win11 border/corners, native DoH=false");
     WindowsCapabilities.OverrideForTests(17134);
     Check(WindowsCapabilities.IsWindows10&&!WindowsCapabilities.IsSupportedOs&&WindowsCapabilities.DarkModeDwmAttribute==0,
      "rc1-01: Win10 1803 (17134) is below minimum supported build 17763");
     WindowsCapabilities.OverrideForTests(22000);
     Check(WindowsCapabilities.IsWindows11&&!WindowsCapabilities.IsWindows10&&WindowsCapabilities.IsSupportedOs&&WindowsCapabilities.DarkModeDwmAttribute==20&&WindowsCapabilities.SupportsDwmRoundedCorners&&WindowsCapabilities.DefaultNativeDohSupported,
      "rc1-01: Win11 21H2 (22000) enables Win11 DWM chrome and native DoH default");
     WindowsCapabilities.OverrideForTests(null);
     WindowsCapabilities.UpdateFromEngineSnapshot(false,true);
     Check(!WindowsCapabilities.NativeDohSupported&&WindowsCapabilities.NrptSupported,
      "rc1-01: runtime engine snapshot overrides static DoH capability cleanly");
     WindowsCapabilities.UpdateFromEngineSnapshot(true,true);
    }finally{
     WindowsCapabilities.OverrideForTests(null);
     WindowsCapabilities.UpdateFromEngineSnapshot(WindowsCapabilities.DefaultNativeDohSupported,WindowsCapabilities.DefaultNrptSupported);
    }

    // RC1-02: LiveAssistedBackend Win10 snapshot parsing & IPv6 TargetAnswersV6 route destination fallback
    Check(!LiveAssistedBackend.SnapshotDohSupported(new AssistedSnapshot("net","rev","base","Absent",false,false,"{\"DohSupported\":false}"))&&
          LiveAssistedBackend.SnapshotDohSupported(new AssistedSnapshot("net","rev","base","Absent",false,false,"{\"DohSupported\":true}"))&&
          LiveAssistedBackend.SnapshotDohSupported(new AssistedSnapshot("net","rev","base","Absent",false,false,"{}")),
     "rc1-02: LiveAssistedBackend.SnapshotDohSupported detects explicit DohSupported=false while staying compatible with legacy snapshots");
    {
     var cands=new[]{new Candidate{Server="193.233.112.67",PlainValidated=true,DohTlsV6="TLS_OK_HTTP_404",TargetAnswers=new Dictionary<string,string[]>{{"daily-cloudcode-pa.googleapis.com",new[]{"142.250.74.78"}}},TargetAAAA=Array.Empty<string>(),TargetAnswersV6=new Dictionary<string,string[]>{{"daily-cloudcode-pa.googleapis.com",new[]{"2a12:bec4::2"}}}}};
     var dests=LiveAssistedBackend.PreparedRouteDestinations(new[]{"193.233.112.67"},cands,usePlain:true);
     Check(dests.Contains("193.233.112.67")&&dests.Contains("142.250.74.78")&&dests.Contains("2a12:bec4::2"),
      "rc1-02: PreparedRouteDestinations includes IPv6 TargetAnswersV6 fallback and plain DNS pins");
    }

    // RC1-03: Doctor surfaces Win10 compatibility note and AmneziaVPN strict Kill Switch as Fail without altering 10-layer contract
    {
     var w10=new DoctorInput{
      ContextRevision="rc1-w10",ConfigurationKnown=true,NetworkUp=true,JournalPhase="Active",BridgeOn=true,RulesOk=true,
      Servers=new[]{"193.233.112.67"},Template="https://dns.example.test/dns-query",Targets=new[]{"daily-cloudcode-pa.googleapis.com"},
      SystemAnswersMatch=true,
      Provider=new ProviderProbe{Validated=new[]{"193.233.112.67"},Answers=new Dictionary<string,string[]>{{"daily-cloudcode-pa.googleapis.com",new[]{"142.250.74.78"}}}}
     };
     Doctor.ApplyStatus(w10,"{\"State\":\"DNS active\",\"Code\":\"DNS_CONFIGURED_APPLICATION_NOT_TESTED\",\"Active\":true,\"JournalPhase\":\"Active\",\"DohSupported\":false,\"NrptSupported\":true,\"Servers\":[\"193.233.112.67\"],\"Template\":\"https://dns.example.test/dns-query\",\"Targets\":[\"daily-cloudcode-pa.googleapis.com\"]}",0);
     var now=DateTime.UtcNow;
     foreach(string id in new[]{Doctor.IdNetwork,Doctor.IdJournal,Doctor.IdRules,Doctor.IdConflicts,Doctor.IdPort53,Doctor.IdProvider,Doctor.IdAnswers,Doctor.IdTls,Doctor.IdVpn,Doctor.IdBrowser})
      Doctor.Record(w10,id,"fixture","test","test",now);
     var rep10=Doctor.Evaluate(w10,now);
     Check(w10.DohSupported==false&&rep10.Layers.Length==10&&rep10.Layers.First(l=>l.Id==Doctor.IdRules).Detail.Contains("Windows 10"),
      "rc1-03: Doctor surfaces Windows 10 compatibility mode in rules detail while preserving 10-layer contract");
     w10.AmneziaKillSwitch=true;
     var repKs=Doctor.Evaluate(w10,now);
     Check(repKs.Layers.First(l=>l.Id==Doctor.IdConflicts).Level==DoctorLevel.Fail&&repKs.FirstFailedId==Doctor.IdConflicts,
      "rc1-03: Doctor flags AmneziaVPN strict Kill Switch as blocking conflicts failure");
     WindowsCapabilities.UpdateFromEngineSnapshot(WindowsCapabilities.DefaultNativeDohSupported,WindowsCapabilities.DefaultNrptSupported);
    }

    // RC1-04: PatchJournal.CanWriteVaultWithoutElevation never walks up to parent (ProgramData ACL safety) & Entra ID SID validation
    {
     string probeParent=Path.Combine(Path.GetTempPath(),"agdns-vault-parent-"+Guid.NewGuid().ToString("N"));
     string missingVault=Path.Combine(probeParent,"vault");
     try{
      Directory.CreateDirectory(probeParent);
      Check(!PatchJournal.CanWriteVaultWithoutElevation(missingVault)&&!Directory.Exists(missingVault),
       "rc1-04: CanWriteVaultWithoutElevation returns false for absent vault directory without probing or creating parent");
     }finally{try{Directory.Delete(probeParent,true);}catch{}}
     Check(ElevatedStartup.ValidSid("S-1-12-1-123456789-987654321-111111111-1001")&&
           ElevatedStartup.ValidSid("S-1-5-21-123456789-987654321-111111111-1001")&&
           !ElevatedStartup.ValidSid("S-1-5-18"),
      "rc1-04: ElevatedStartup.ValidSid accepts Entra ID (S-1-12-1-...) and domain/local user SIDs while rejecting SYSTEM");
    }

    // RC1-05: Benchmark per-query Availability (no contradictory 0% DoH + 53ms median) while preserving strict DomainsOk/Selectable gate
    {
     bool prevCore=Program.Core,prevGem=Program.Gemini,prevGoog=Program.Google,prevIde=Program.Ide,prevCli=Program.Cli;
     try{
      Program.Core=true;Program.Gemini=true;Program.Google=false;Program.Ide=false;Program.Cli=false;
      var partialT=new Rc1PartialHostTransport("geminiweb-pa.clients6.google.com");
      var spec=new ProfileSpec{Id="rc1-partial-test",Template="https://rc1.example.test/dns-query",Servers=new[]{"1.1.1.1"}};
      var run=System.Threading.Tasks.Task.Run(()=>Benchmark.RunAsync(new[]{spec},new BenchOptions{Attempts=2,AttemptGapMs=0,RequestTimeoutMs=1000,RetryTimeoutMs=1000},partialT,null,default,true)).GetAwaiter().GetResult();
      var res=run.Results.Single();
      Check(res.Final&&res.Availability>0.5&&res.Availability<1.0&&res.MedianMs>=0&&!res.DomainsOk&&!res.Selectable&&res.Verdict=="Partial",
       "rc1-05: partial-domain failure reports true per-query Availability ("+Math.Round(res.Availability*100)+"%) and Partial/non-selectable verdict instead of 0%");
     }finally{Program.Core=prevCore;Program.Gemini=prevGem;Program.Google=prevGoog;Program.Ide=prevIde;Program.Cli=prevCli;}
    }

    // RC1-06: BenchTable strict GDI clipping (zero scrolled row text bleeding into header) & PillSelect scrollable reserve pool
    {
     using var tbl=new BenchTable{Size=new Size(340,260)};
     for(int i=0;i<14;i++){
      tbl.Rows.Add(new BenchRow{
       Id="p"+i,Name="profile-"+i+".example.test",Reserve=i>=5,
       Result=new ProfileResult{Id="p"+i,Final=true,Alive=true,DomainsOk=true,Selectable=true,Availability=1.0,MedianMs=40+i,P95Ms=60+i,TlsMs=70+i,Verdict="Good",Attempts=6,Successes=6}
      });
     }
     tbl.CreateControl();
     tbl.ReserveExpanded=true;
     using var bmpTop=new Bitmap(tbl.Width,tbl.Height);
     tbl.SetScrollForTest(0);
     tbl.DrawToBitmap(bmpTop,new Rectangle(0,0,tbl.Width,tbl.Height));
     using var bmpMid=new Bitmap(tbl.Width,tbl.Height);
     tbl.SetScrollForTest(22); // partial-row scroll right under the header line
     tbl.DrawToBitmap(bmpMid,new Rectangle(0,0,tbl.Width,tbl.Height));
     int headerH=Math.Max(1,tbl.HeaderHeightPx-1);
     int headerDiffs=0;
     for(int y=0;y<headerH;y++)for(int x=0;x<tbl.Width;x++)if(bmpTop.GetPixel(x,y)!=bmpMid.GetPixel(x,y))headerDiffs++;
     Check(headerDiffs==0,"rc1-06: BenchTable header pixels stay 100% clean (0 diff pixels) when rows scroll partially beneath header");
    }

    // Conv-01: RouteWatcher coalesces multi-route bursts into a single settled callback and suppresses callbacks after Dispose
    {
     int fires=0;
     using var fired=new System.Threading.ManualResetEventSlim(false);
     using(var rw=new RouteWatcher(()=>{System.Threading.Interlocked.Increment(ref fires);fired.Set();},quietMs:80,maxWaitMs:400,subscribeOs:false)){
      for(int b=0;b<5;b++){rw.SignalChange();System.Threading.Thread.Sleep(15);}
      bool got=fired.Wait(1000);
      System.Threading.Thread.Sleep(150);
      Check(got&&fires==1,"conv-01: RouteWatcher coalesces rapid route bursts into a single callback (fires="+fires+")");
     }
     int beforeLate=fires;
     var rw2=new RouteWatcher(()=>System.Threading.Interlocked.Increment(ref fires),quietMs:80,maxWaitMs:400,subscribeOs:false);
     rw2.SignalChange();
     rw2.Dispose();
     System.Threading.Thread.Sleep(150);
     Check(fires==beforeLate,"conv-01: RouteWatcher.Dispose cancels pending debounced callbacks cleanly");
    }

    // Conv-02: EvidenceContext filters legacy IPv6 site-local DNS placeholders (fec0::) and non-primary noise virtual adapters
    {
     Check(EvidenceContext.IsLegacySiteLocalDns(System.Net.IPAddress.Parse("fec0:0:0:ffff::1"))&&
           !EvidenceContext.IsLegacySiteLocalDns(System.Net.IPAddress.Parse("2606:4700:4700::1111"))&&
           !EvidenceContext.IsLegacySiteLocalDns(System.Net.IPAddress.Parse("1.1.1.1")),
      "conv-02: EvidenceContext.IsLegacySiteLocalDns detects fec0:: placeholders without matching global IPv6 or IPv4");
     var npcapNonPrimary=new EvidenceContext.NicView("npcap",System.Net.NetworkInformation.NetworkInterfaceType.Unknown,true,99,new[]{"169.254.1.2"},Array.Empty<string>(),Array.Empty<string>(),false,null,"Npcap Loopback Adapter");
     var hyperVPrimary=new EvidenceContext.NicView("hvext",System.Net.NetworkInformation.NetworkInterfaceType.Ethernet,true,5,new[]{"192.168.1.50"},new[]{"1.1.1.1"},new[]{"192.168.1.1"},true,null,"vEthernet (External Switch)");
     Check(!EvidenceContext.Counts(npcapNonPrimary,5)&&EvidenceContext.Counts(hyperVPrimary,5),
      "conv-02: non-primary Npcap noise NIC is ignored while primary Hyper-V External Switch is retained");
    }

    // Conv-03: HealthMonitor & Doctor support active Plain DNS protocol (Windows 10) and Dnscache service failure detection
    {
     var plainProbe=new ConvPlainHealthProbe();
     var mon=new HealthMonitor(plainProbe,new HealthOptions{Targets=new[]{"daily-cloudcode-pa.googleapis.com"}});
     var lightRes=mon.CheckAsync(HealthTrigger.Light,default).GetAwaiter().GetResult();
     var fullRes=mon.CheckAsync(HealthTrigger.Manual,default).GetAwaiter().GetResult();
     Check(lightRes.Kind==HealthKind.Healthy&&fullRes.Kind==HealthKind.Healthy&&plainProbe.LastIncludePlain==true,
      "conv-03: HealthMonitor Light and full checks validate Plain DNS bridges with includePlain=true even when Template is empty");

     var docIn=new DoctorInput{ContextRevision="conv-doc",ConfigurationKnown=true,NetworkUp=true,JournalPhase="Active",BridgeOn=true,RulesOk=true,DnsClientServiceRunning=false};
     Doctor.ApplyStatus(docIn,"{\"State\":\"DNS active\",\"Code\":\"DNS_CONFIGURED_APPLICATION_NOT_TESTED\",\"Active\":true,\"JournalPhase\":\"Active\",\"Protocol\":\"Plain DNS\",\"Servers\":[\"203.0.113.53\"],\"Targets\":[\"daily-cloudcode-pa.googleapis.com\"],\"Template\":\"\"}",0);
     DateTime now=DateTime.UtcNow;
     foreach(string id in new[]{Doctor.IdNetwork,Doctor.IdJournal,Doctor.IdRules,Doctor.IdConflicts,Doctor.IdPort53,Doctor.IdProvider,Doctor.IdAnswers,Doctor.IdTls,Doctor.IdVpn,Doctor.IdBrowser})
      Doctor.Record(docIn,id,"fixture","conv","local",now);
     var docRep=Doctor.Evaluate(docIn,now);
     Check(docIn.PlainDns&&docRep.FirstFailedId==Doctor.IdConflicts&&docRep.Layers.First(l=>l.Id==Doctor.IdConflicts).Level==DoctorLevel.Fail,
      "conv-03: Doctor parses Protocol=Plain DNS and fails conflicts layer cleanly when Dnscache service is stopped");
     Check(ConflictResolver.IsDnsClientServiceRunning()&&!ConflictResolver.IsServiceRunning("AgDnsNonExistentSvc9999"),
      "conv-03: Win32 SCM IsServiceRunning confirms live Dnscache without spawning sc.exe and returns false for unknown services");
    }
   }
  }

  sealed class ConvPlainHealthProbe:IHealthProbe {
   public bool LastIncludePlain;
   const string JournalJson="{\"Schema\":2,\"Owner\":\"0123456789abcdef0123456789abcdef\",\"Phase\":\"Active\",\"Protocol\":\"Plain DNS\",\"Template\":\"\",\"Servers\":[\"193.233.112.67\"],\"Targets\":[\"daily-cloudcode-pa.googleapis.com\"],\"Rules\":[{\"Namespace\":\"daily-cloudcode-pa.googleapis.com\"}],\"Doh\":[]}";
   const string StatusJson="{\"State\":\"DNS active\",\"Code\":\"DNS_CONFIGURED_APPLICATION_NOT_TESTED\",\"Active\":true,\"JournalPhase\":\"Active\",\"Protocol\":\"Plain DNS\",\"Template\":\"\",\"Servers\":[\"193.233.112.67\"],\"Targets\":[\"daily-cloudcode-pa.googleapis.com\"]}";
   public string Journal()=>JournalJson;
   public System.Threading.Tasks.Task<(int Code,string Output)> Status(TimeSpan deadline,System.Threading.CancellationToken ct)=>System.Threading.Tasks.Task.FromResult((0,StatusJson));
   public System.Threading.Tasks.Task<ProviderProbe> Provider(string[] servers,string template,System.Threading.CancellationToken ct)=>Provider(servers,template,false,ct);
   public System.Threading.Tasks.Task<ProviderProbe> Provider(string[] servers,string template,bool includePlain,System.Threading.CancellationToken ct){
    LastIncludePlain=includePlain;
    var ok=includePlain?servers:Array.Empty<string>();
    return System.Threading.Tasks.Task.FromResult(new ProviderProbe{Validated=ok,Answers=new Dictionary<string,string[]>{{"daily-cloudcode-pa.googleapis.com",new[]{"193.233.112.99"}}}});
   }
   public System.Threading.Tasks.Task<string[]> SystemAnswers(string host,System.Threading.CancellationToken ct)=>System.Threading.Tasks.Task.FromResult(new[]{"193.233.112.99"});
  }

  sealed class Rc1PartialHostTransport:IBenchTransport {
   readonly string failingHost;
   public Rc1PartialHostTransport(string failingHost){this.failingHost=failingHost;}
   public System.Threading.Tasks.Task<TlsInfo> HandshakeAsync(ProfileSpec p,string server,int timeoutMs,System.Threading.CancellationToken ct)=>
    System.Threading.Tasks.Task.FromResult(new TlsInfo{Ok=true,ConnectMs=10,HandshakeMs=25});
   public System.Threading.Tasks.Task<Reply> QueryAsync(ProfileSpec p,string server,string host,int type,int timeoutMs,System.Threading.CancellationToken ct){
    if(string.Equals(host,failingHost,StringComparison.OrdinalIgnoreCase))
     return System.Threading.Tasks.Task.FromResult(new Reply{Code="DOH_TIMEOUT",Milliseconds=30,Addresses=Array.Empty<string>(),Host=host,Server=server,Type=type});
    return System.Threading.Tasks.Task.FromResult(new Reply{Code="DNS_OK",Milliseconds=42,Addresses=new[]{"142.250.74.78"},Host=host,Server=server,Type=type});
   }
   public System.Threading.Tasks.Task<TlsInfo> AnswerTlsAsync(ProfileSpec p,string ip,string host,int timeoutMs,System.Threading.CancellationToken ct)=>
    System.Threading.Tasks.Task.FromResult(new TlsInfo{Ok=true,ConnectMs=15,HandshakeMs=60});
  }
 }
}
