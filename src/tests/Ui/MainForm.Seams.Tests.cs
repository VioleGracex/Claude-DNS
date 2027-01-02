using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 public sealed partial class MainForm {
  internal bool Busy=>busy;
  internal void PresentForTest(string engineOutput)=>Present(engineOutput);
  internal void SettleForTest(string engineOutput,long? revision=null,string network=null)=>Settle(engineOutput,revision,network);
  internal bool BridgeActive=>isActive;
  internal bool BridgeEnabled=>bridge.Enabled;
  internal string BridgeText=>bridge.Text;
  internal bool RecoveryNeeded=>recoveryNeeded;
  internal string StatusText=>statusLabel.Text;
  internal Color StatusInkForTest=>statusLabel.ForeColor;
  internal string LastInstruction=>lastInstruction;
  internal void SetBusyForTest(bool value)=>SetBusy(value);
  internal Control AutostartControl=>tgAutostart;
  internal void SelectTab(int i){nav.Selected=i;}
  internal int TabCount=>NavBar.Count;
  internal void SmokeState(string mode){
   known=true;detailsPanel.Visible=false;if(logsPanel!=null)logsPanel.Visible=false;if(diagnosticPanel!=null)diagnosticPanel.Visible=false;LeaveOverlayFocus();nav.Selected=TabBridge;health=null;offer=null;checking=false;refreshing=false;busy=false;partialBridge=false;altHostsActive=false;hasConflictBackup=false;trustRevokedWhileActive=false;evidenceUncertain=false;serviceReport=null;serviceContext=null;lastCode="";connectionOutcomeFn=null;activeBridgeScope=BridgeScope.None;scopePendingApply=false;
   switch(mode){
    case "search-provider":SmokeState("drift");Title(FindingProviderTitle);break;
    case "fallback-active":{
     SmokeState("active");
     var selected=profiles.FirstOrDefault(x=>x.Name!=Current.Name)??Current;
     var result=new AssistedResult(AssistedOutcome.NativeVerified,"DNS_CONFIGURED_APPLICATION_NOT_TESTED",true,"NATIVE",null,Attempts:System.Collections.Immutable.ImmutableArray.Create(new AssistedAttempt(selected.Name,"BOOTSTRAP_TIMEOUT","synthetic fixture"),new AssistedAttempt(Current.Name,"DNS_CONFIGURED_APPLICATION_NOT_TESTED","synthetic fixture")));
     ConnectionOutcome(()=>ConnectionReplacementNote(result,selected.Name,L.En));break;
    }
    case "allfailed":case "selection-timeout":{
     SmokeState("idle");ShowConnectionUnavailable(new AssistedResult(AssistedOutcome.Refused,mode=="allfailed"?"ALL_PROVIDERS_UNAVAILABLE":"CONNECTION_SELECTION_TIMEOUT",false,"NONE",null));break;
    }
    case "active":needsRestore=true;isActive=true;recoveryNeeded=false;checksPassed=true;activeBridgeScope=ScopeNow;scopePendingApply=false;Title(()=>BridgeTitle);Detail(null);addrSource=L.T("Адреса: найдены сейчас, 12.10 15:30");activeTemplate=Current.Template;speed=new SpeedResult{Ms=42,Proxy="203.0.113.10",Utc=DateTime.UtcNow};break;
    case "active-checked":needsRestore=true;isActive=true;recoveryNeeded=false;checksPassed=true;activeBridgeScope=ScopeNow;scopePendingApply=false;serviceRevision=Volatile.Read(ref evidenceSerial);serviceContext=HealthContext();serviceReport=new DoctorReport{Utc=DateTime.UtcNow.AddSeconds(-1),ContextRevision=serviceContext,Readiness=new ReadinessResult{State=ReadinessState.Ready,Completeness=EvidenceCompleteness.Complete,Required=5,Confirmed=5,Reason="SYNTHETIC_READY"}};Title(()=>BridgeTitle);Detail(null);addrSource=L.T("Адреса: найдены сейчас, 12.10 15:30");activeTemplate=Current.Template;speed=new SpeedResult{Ms=42,Proxy="203.0.113.10",Utc=DateTime.UtcNow};break;
    case "partial":needsRestore=true;isActive=true;recoveryNeeded=false;checksPassed=true;partialBridge=true;lastCode="PARTIAL_BRIDGE_ACTIVE";activeBridgeScope=ScopeNow;scopePendingApply=false;Title(()=>BridgeTitle);Detail(null);addrSource=L.T("Адреса: закреплённые");activeTemplate=Current.Template;speed=null;break;
    case "upgrade-available":needsRestore=true;isActive=true;recoveryNeeded=false;checksPassed=true;partialBridge=true;lastCode="PARTIAL_BRIDGE_ACTIVE";activeBridgeScope=ScopeNow;scopePendingApply=false;health=new HealthReport{Kind=HealthKind.Drift,Code=HealthMonitor.DriftRules,Detail="PARTIAL_UPGRADE_AVAILABLE",CanFix=true,Utc=DateTime.UtcNow};Title(()=>BridgeTitle);Detail(()=>L.T("Конфликт устранён — можно перевести мост в полный режим."));addrSource=L.T("Адреса: закреплённые");activeTemplate=Current.Template;speed=null;break;
    case "alt-hosts":needsRestore=false;isActive=false;recoveryNeeded=false;checksPassed=false;altHostsActive=true;hasConflictBackup=true;lastCode="ALT_HOSTS_ACTIVE";Title(()=>L.T("Запасной режим активен"));Detail(()=>L.T("Выбранные домены в hosts (без NRPT). Нажмите «Отключить запасной режим» для отката."));addrSource="";speed=null;break;
    case "active-unchecked":needsRestore=true;isActive=true;recoveryNeeded=false;checksPassed=false;activeBridgeScope=ScopeNow;scopePendingApply=false;Title(()=>BridgeTitle);Detail(null);addrSource=L.T("Адреса: закреплённые");activeTemplate=Current.Template;speed=null;break;
    case "recovery":{needsRestore=true;isActive=false;recoveryNeeded=true;checksPassed=false;addrSource="";var ri=StatusInfo("RECOVERY_REQUIRED");break;}
    case "conflict":{needsRestore=false;isActive=false;recoveryNeeded=false;checksPassed=false;addrSource="";var ci=StatusInfo("NRPT_CONFLICT");break;}
    case "conflict-hosts":{needsRestore=false;isActive=false;recoveryNeeded=false;checksPassed=false;addrSource="";var ci=StatusInfo("HOSTS_CONFLICT");break;}
    case "conflict-vpn":{needsRestore=false;isActive=false;recoveryNeeded=false;checksPassed=false;addrSource="";var ci=StatusInfo("VPN_DNS_BLOCKED");break;}
    case "drift":{needsRestore=true;isActive=false;recoveryNeeded=false;checksPassed=false;addrSource="";health=new HealthReport{Kind=HealthKind.Drift,Code=HealthMonitor.ProviderDown,CanFix=true,Utc=DateTime.UtcNow};var di=StatusInfo(HealthMonitor.ProviderDown);break;}
    case "switch":{needsRestore=false;isActive=false;recoveryNeeded=false;checksPassed=false;addrSource="";var pi=profiles.FirstOrDefault(x=>!x.Experimental&&x.Name!=Current.Name)??Current;offer=new SwitchOffer{ProfileId=pi.Name,FromId=Current.Name,Reason="BOOTSTRAP_NO_ADDRESS"};var si=SwitchOfferStatus(Current.Name,pi.Name);break;}
    case "noprovider":{needsRestore=false;isActive=false;recoveryNeeded=false;checksPassed=false;addrSource="";var ni=StatusInfo("NO_WORKING_PROVIDER");break;}
    case "wmi":{needsRestore=false;isActive=false;recoveryNeeded=false;checksPassed=false;addrSource="";var wi=StatusInfo("WMI_NOT_RESPONDING");break;}
    case "checking":needsRestore=true;isActive=false;recoveryNeeded=false;checksPassed=false;checking=true;refreshing=true;Title(()=>L.T("Проверка DNS…"));Detail(null);addrSource="";break;
    case "busy":needsRestore=false;isActive=false;recoveryNeeded=false;checksPassed=false;busy=true;Title(()=>L.T("Подключение…"));Detail(null);addrSource="";break;
    case "disconnecting":needsRestore=true;isActive=false;recoveryNeeded=false;checksPassed=false;busy=true;Title(()=>L.T("Отключение…"));Detail(null);addrSource="";break;
    default:health=null;needsRestore=false;isActive=false;recoveryNeeded=false;checksPassed=false;addrSource="";Title(()=>L.T("Мост отключён"));Detail(null);break;
   }
   UpdateDetailsText();UpdateButtons();Application.DoEvents();
  }
  internal void OverlayDetails(Bitmap target){
   foreach(var panel in new Panel[]{detailsPanel,browserPanel,logsPanel}){
    if(panel==null||!panel.Visible)continue;
    using(var pb=new Bitmap(panel.Width,panel.Height)){
     panel.DrawToBitmap(pb,new Rectangle(Point.Empty,pb.Size));
     var origin=PointToScreen(Point.Empty);
     // a button that became visible after the panel was already on screen comes out blank in the panel's own snapshot: paint every button with its own code
     // (on its own bitmap over the panel colour, because text drawing ignores a graphics transform)
     foreach(Control ch in panel.Controls)if(ch is PillButton btn&&ch.Visible)using(var cb=new Bitmap(ch.Width,ch.Height)){
      using(var gc=Graphics.FromImage(cb)){gc.Clear(panel is RoundPanel rp?rp.Fill:Theme.Card);btn.PaintForSnapshot(gc);}
      using(var gp=Graphics.FromImage(pb))gp.DrawImage(cb,ch.Left,ch.Top);
     }
     using(var g=Graphics.FromImage(target))g.DrawImage(pb,origin.X-Left+panel.Left,origin.Y-Top+panel.Top);
    }
   }
  }
  internal void SmokeDetails(string profile,bool withInstruction){
   lastCode=withInstruction?"RESTORE_UNCONFIRMED":"";
   lastInstruction=withInstruction?Recovery.BuildInstruction("{\"Schema\":1,\"Owner\":\""+new string('a',32)+"\",\"Phase\":\"Restoring\",\"Rules\":[{\"Namespace\":\""+Program.Targets[0]+"\",\"Name\":\"{82c33f7e-1111-4222-8333-444455556666}\"},{\"Namespace\":\""+Program.Targets[1]+"\",\"Name\":\"{a99b6302-aaaa-4bbb-8ccc-ddddeeeeffff}\"}],\"Doh\":[{\"Server\":\""+Program.Servers[0]+"\",\"Created\":true,\"Ownership\":\"Owned\"},{\"Server\":\""+Program.Servers[1]+"\",\"Created\":true,\"Ownership\":\"Owned\"}]}"):null;
   ShowDetails(profile);Application.DoEvents();
  }
  internal void RunBenchmarkForSmoke(Func<string,bool> snapshot,int midRunMs){
   nav.Selected=TabBench;Application.DoEvents();
   var t=ToggleBenchmark();var sw=Stopwatch.StartNew();bool midShot=false;
   while(!t.IsCompleted&&sw.ElapsedMilliseconds<60000){
    Application.DoEvents();Thread.Sleep(30);
    if(!midShot&&sw.ElapsedMilliseconds>=midRunMs){midShot=true;snapshot("running");}
   }
   Application.DoEvents();snapshot("done");
   Console.WriteLine(logBox.Lines.LastOrDefault(line=>line.Contains("Benchmark firstMs=",StringComparison.Ordinal))??"UI_BENCHMARK_NO_TIMING");
  }
  internal LinkRow ResetSettingsRow=>resetSettingsRow;
  internal Func<bool,bool> ResetSettingsConfirmHook;
  partial void ConfirmResetSettingsForTests(bool bridgeActive,ref bool? decision){if(ResetSettingsConfirmHook!=null)decision=ResetSettingsConfirmHook(bridgeActive);}
  internal bool ResetSettingsForTest()=>ResetSettingsToDefaults();
  internal bool BenchLayoutValidForTest(){
   var pg=pages[TabBench];
   var btns=pg.Controls.OfType<PillButton>().Where(b=>b.Visible).ToList();
   if(btns.Count!=3||!btns.Contains(benchRun)||!btns.Contains(benchLogs)||!btns.Contains(benchApply))return false;
   if(benchLogs.Fill!=Theme.Raised||benchLogs.Subtle)return false;
   if(benchStatus.TextAlign!=ContentAlignment.MiddleCenter)return false;
   if(serviceDoctor.Parent!=logsPanel)return false;
   var cr=pg.ClientRectangle;
   if(!cr.Contains(benchRun.Bounds)||!cr.Contains(benchLogs.Bounds)||!cr.Contains(benchApply.Bounds))return false;
   if(benchRun.Bounds.IntersectsWith(benchLogs.Bounds)||benchApply.Bounds.IntersectsWith(benchRun.Bounds)||benchApply.Bounds.IntersectsWith(benchLogs.Bounds))return false;
   if(benchStatus.Bottom>benchApply.Top||benchApply.Bottom>benchRun.Top||bench.Bottom>benchStatus.Top)return false;
   return true;
  }
  internal void ApplyInspectedBenchRowForTest()=>benchApply.PerformClickForTest();
  internal string BenchApplyTextForTest=>benchApply.Text;
  internal bool BenchApplyEnabledForTest=>benchApply.Enabled;
  internal bool PatchDetailsAlwaysExpandedForTest=>patchOutput.Visible&&!patchOutputCard.Controls.OfType<LinkLabel>().Any();
  internal int InfoContentBottom=>infoAuthorLabel==null?0:infoAuthorLabel.Bottom;
  internal int InfoPageClientHeightForTest=>pages[TabInfo].ClientSize.Height;
  internal bool InfoPageScrollsForTest=>pages[TabInfo].VerticalScroll.Visible;
  internal List<string> InfoLayoutProblems(){
   var bad=new List<string>();if(infoTitle==null)return bad;
   FitServiceViewport();
   var page=pages[TabInfo];
   foreach(Label l in page.Controls.OfType<Label>()){
    if(!l.Visible)continue;
    int need=l.GetPreferredSize(new Size(Math.Max(1,l.Width),0)).Height;
    if(!l.AutoEllipsis&&need>l.Height+1)bad.Add("«"+l.Text.Substring(0,Math.Min(24,l.Text.Length))+"» needs "+need+" px, has "+l.Height);
    if(l.Right>page.ClientSize.Width)bad.Add("«"+l.Text.Substring(0,Math.Min(24,l.Text.Length))+"» leaves page width");
   }
   foreach(InfoLinkRow r in page.Controls.OfType<InfoLinkRow>())if(r.Right>page.ClientSize.Width)bad.Add("row «"+r.Text+"» leaves page width");
   if(infoDiv1!=null&&infoDescDetail!=null&&infoDiv1.Top<infoDescDetail.Bottom)bad.Add("div1 overlaps description");
   if(infoDiv2!=null&&updateStatusSub!=null&&infoDiv2.Top<updateStatusSub.Bottom)bad.Add("div2 overlaps update block");
   if(githubLinkRow!=null&&newsLinkRow!=null&&githubLinkRow.Bottom>newsLinkRow.Top)bad.Add("link rows overlap");
   if(infoAuthorLabel!=null&&newsLinkRow!=null&&infoAuthorLabel.Top<newsLinkRow.Bottom)bad.Add("author overlaps link rows");
   return bad;
  }
  internal void LogProfileNotesForTest()=>LogProfileNotes(Current);
  internal string LogTextForTest=>logBox.Text;
  internal void SyncGeminiFromJournalForTest()=>SyncGeminiFromJournal();
  internal bool GeminiOn=>Program.Gemini&&scopeSel.IsOn(3);
  internal bool OffDesktopForTest=>Bounds.Right<0&&Bounds.Bottom<0;
  internal bool GeminiToggleEnabled=>scopeSel.Enabled;
  internal string ButtonStateForTest=>"busy="+busy+" needsRestore="+needsRestore+" active="+isActive+" applying="+scopeApplying+" refreshing="+refreshing+" known="+known;
  internal void SetGeminiForTest(bool value)=>SetGemini(value);
  internal void SetScopeForTest(BridgeScope v){activeBridgeScope=needsRestore&&isActive?v:BridgeScope.None;scopePendingApply=false;SetScope(v);UpdateButtons();}
  internal void ClickScopeForTest(BridgeScope v)=>scopeSel.SelectForTest(v.HasFlag(BridgeScope.Core),v.HasFlag(BridgeScope.Gemini),v.HasFlag(BridgeScope.Cli),v.HasFlag(BridgeScope.Ide),v.HasFlag(BridgeScope.Google));
  internal bool ScopeIsOn(int index)=>scopeSel.IsOn(index);
  internal BridgeScope ScopeSelected=>PickerScope;
  internal string InfoText=>infoText.Text;
  internal bool PreviousCopyVisible=>prevCopy.Visible;
  internal string PreviousCopyText=>prevCopy.Text;
  internal void ClickDeletePreviousCopyForTest()=>prevDelete.PerformClickForTest();
  internal void ToggleAutostartForTest(bool on){tgAutostart.Checked=on;}
  internal void ChooseAutostartFileForTest()=>ChooseAutostartFile();
  internal void ClickBenchRowForTest(string id){var row=benchRows.FirstOrDefault(r=>r.Id==id);if(row!=null)bench.ClickRowForTest(row);}
  internal bool ProfileSelectEnabled=>profileSelect.Enabled;
  internal string CurrentProfileId=>Current.SelectionId;
  internal bool BenchRowSelected(string id)=>benchRows.Any(r=>r.Id==id&&r.Selected);
  internal string AutostartSubtitle=>tgAutostart.Subtitle;
  internal bool AutostartOn=>tgAutostart.Checked;
  internal bool ElevatedOn=>tgElevated.Checked;
  internal string ElevatedSubtitle=>tgElevated.Subtitle;
  internal int PageHeightOf(int tab)=>pages[tab].Height;
  internal int SettingsContentHeight=>Math.Max(pages[TabSettings].ClientSize.Height,pages[TabSettings].AutoScrollMinSize.Height);
  internal bool SettingsFooterReachableForTest(){var page=pages[TabSettings];page.ScrollControlIntoView(resetSettingsRow);Application.DoEvents();var r=page.RectangleToClient(resetSettingsRow.RectangleToScreen(resetSettingsRow.ClientRectangle));bool fits=r.Top>=0&&r.Bottom<=page.ClientSize.Height;page.AutoScrollPosition=Point.Empty;return fits;}
  internal string SettingsPreviousCopy()=>settings.PreviousCopy;
  internal void SetPreviousCopyForTest(string path){settings.PreviousCopy=path;UpdateAutostartNote();}
  internal int ScrollSettingsForTest(bool toFooter){var page=pages[TabSettings];if(toFooter)page.ScrollControlIntoView(resetSettingsRow);else page.AutoScrollPosition=Point.Empty;Application.DoEvents();return page.AutoScrollPosition.Y;}
  internal Rectangle[] SettingsRows=>new[]{settingsCardA.Bounds,tgAutostart.Bounds,tgElevated.Bounds,tgQuiet.Bounds,tgCloseTray.Bounds,tgNotify.Bounds,settingsCardB.Bounds,resetSettingsRow.Bounds};
  internal void InitTrayForTest(){if(tray==null){InitTray(false);UpdateButtons();}}
  internal TrayState TrayStateForTest=>ResolveBridgePresentation(health!=null&&health.Kind==HealthKind.Drift&&health.CanFix&&!recoveryNeeded&&needsRestore&&offer==null,offer!=null&&!recoveryNeeded).Tray;
  internal string[] TrayTexts=>tray==null?new string[0]:new[]{trayOpen.Text,trayStatus.Text,trayToggle.Text,trayFix.Text,trayExit.Text,tray.Text};
  internal void ShowFailureForTest(string code)=>ShowFailure(code);
  internal string SettingsLanguage=>settings.Language;
  internal static void FlashForTest(PillButton b,string text,int ms)=>Flash(b,text,ms);
  internal Color ProfileLineDotForTest=>ProfileLineDot();
  internal string ProfilePingText(int i)=>PingDetail(i).text;
  internal Color ProfilePingDot(int i)=>PingDetail(i).dot;
  internal string ProfilePingTextNow=>PingDetail(profileSelect.SelectedIndex).text;
  internal Color ProfilePingDotNow=>PingDetail(profileSelect.SelectedIndex).dot;
  internal int ProfileCount=>profiles.Count;
  internal string[] ProfileLabels=>profileSelect.Items.ToArray();
  internal List<string> ScaleProblems(){
   int savedTab=nav.Selected;
   var bad=new List<string>();string at=DeviceDpi+" dpi ";
   foreach(string mode in new[]{"idle","active","drift","switch","busy"}){
    SmokeState(mode);foreach(var g in MainGeometryProblems())bad.Add(at+mode+": "+g);
    var rs=MainPageRects.ToList();int ph=MainPageHeight;
    for(int i=0;i<rs.Count;i++){
     if(rs[i].Item2.Bottom>ph+1)bad.Add(at+mode+": "+rs[i].Item1+" leaves the page");
     for(int j=i+1;j<rs.Count;j++)if(rs[i].Item2.IntersectsWith(rs[j].Item2))bad.Add(at+mode+": "+rs[i].Item1+" over "+rs[j].Item1);
    }
   }
   SmokeState("idle");float k=DeviceDpi/96f;
   using var nameFont=UiSurfaceCheck.CreateInjectedDpiFont(DeviceDpi,9.5f);
   using var pingFont=UiSurfaceCheck.CreateInjectedDpiFont(DeviceDpi,9f);
   foreach(var name in profileSelect.Items.Where(n=>n.Length<24)){
    int nameW=TextRenderer.MeasureText(name,nameFont,Size.Empty,PillSelect.Flags).Width,pingW=TextRenderer.MeasureText(L.T("не ответил"),pingFont,Size.Empty,PillSelect.Flags).Width;
    if(nameW+pingW+(14+11+10+36)*k>profileSelect.Width)bad.Add(at+"«"+name+"» and its ping do not fit the field");
   }
   // savedTab captured at method entry before SmokeState("idle")
   try{
    nav.Selected=TabPatch;ApplyTab();
    int minCardW=(int)Math.Round((W-28)*LayoutScale)-(int)Math.Round(24*LayoutScale);
    if(patchStatusCard.Width<minCardW||patchActionCard.Width<minCardW||patchOutputCard.Width<minCardW||patchTargetSel.Width<minCardW)bad.Add(at+"TabPatch card width collapsed ("+patchStatusCard.Width+" < "+minCardW+")");
    foreach(var button in new[]{patchScanBtn,patchBrowseBtn,patchCopyPathBtn,patchResetPathBtn,patchDryBtn,patchRestoreBtn,patchApplyBtn})
     if(button.Visible&&!button.Parent.ClientRectangle.Contains(button.Bounds))bad.Add(at+"TabPatch button outside card: "+button.AccessibleName+" "+button.Bounds+" in "+button.Parent.ClientRectangle);
   }finally{nav.Selected=savedTab;ApplyTab();}
   return bad;
  }
  internal List<string> MainGeometryProblems(){
   var bad=new List<string>();float s=LayoutScale;int tol=Math.Max(2,(int)Math.Ceiling(1.5*s));
   var vis=MainButtons.Where(b=>b.Visible).OrderBy(b=>b.Top).ToList();if(vis.Count==0){bad.Add("no button");return bad;}
   var main=vis[0];Rectangle pc=scopeCaption.Bounds,pf=scopeSel.Bounds,sc=profileCaption.Bounds,sf=profileSelect.Bounds;
   void Eq(string what,int a,int b){if(Math.Abs(a-b)>tol)bad.Add(what+": "+a+" vs "+b);}
   if(subLabel.Visible&&main.Top<subLabel.Bottom)bad.Add("main button overlaps status context ("+main.Bounds+" vs sub="+subLabel.Bounds+" txt="+subLabel.Text+")");
   if(pc.Top<main.Bottom)bad.Add("service caption overlaps main button");
   if(pf.Top<pc.Bottom)bad.Add("levels overlap service caption");
   if(sf.Top<pf.Bottom)bad.Add("profile overlaps levels");
   if(profileCaption.Visible)Eq("caption → field (profile, levels)",pf.Top-pc.Bottom,sf.Top-sc.Bottom);
   Eq("profile card height",sf.Height,(int)Math.Round(BridgeCardUnits*s));Eq("field left",pf.Left,sf.Left);Eq("field width",pf.Width,sf.Width);Eq("field margins ("+pf.Left+".."+pf.Right+" of "+(int)Math.Round(W*s)+")",pf.Left,pages[TabBridge].ClientSize.Width-pf.Right);   // against the designed width, not the window's (a frame can be a pixel or two off)
   if(pc.Top<main.Bottom||sf.Top<pf.Bottom||sf.Bottom>MainPageHeight)bad.Add("a field leaves its place (button "+main.Top+"–"+main.Bottom+" "+main.Text+", caption "+pc.Top+", levels "+pf.Top+"–"+pf.Bottom+", card "+sf.Top+"–"+sf.Bottom+", page "+pages[TabBridge].Height+", client "+ClientSize+", dpi "+DeviceDpi+")");
   return bad;
  }
  internal Rectangle ProfileBounds=>profileSelect.Bounds;
  internal Rectangle ScopeBounds=>scopeSel.Bounds;
  internal string ProfileCaptionText=>profileCaption.Text;
  internal bool ProfileCaptionVisibleForTest=>profileCaption.Visible;
  internal bool ScopeBusy=>scopeSel.Busy;
  internal Rectangle BridgeBounds=>bridge.Bounds;
  internal bool BridgeSubtle=>bridge.Subtle;
  internal string DetailsText=>detailsBox.Text;
  internal Control ScopeControl=>scopeSel;
  internal Control ProfileControl=>profileSelect;
  internal PillSelect ProfileSelectForTest=>profileSelect;
  internal bool FailoverInSettingsForTest=>tgFailover.Parent==settingsCardB&&settingsCardB.Parent==pages[TabSettings]&&tgFailover.Bottom<=settingsCardB.Height;
  internal bool ReportInLogsForTest=>reportBtn.Parent==logsPanel&&reportBtn.Bottom<=logsPanel.ClientSize.Height&&diagBtn.Bottom<=reportBtn.Top;
  internal bool DetailsPanelHoldsOnlyNotesForTest=>tgFailover.Parent!=detailsPanel&&reportBtn.Parent!=detailsPanel&&detailsCopy.Parent==detailsPanel;
  internal bool FailoverSettingForTest=>settings.AutoFailover;
  internal void SetFailoverForTest(bool value)=>tgFailover.Checked=value;
  internal IntPtr TelemetryHandleForTest=>profileTelemetry.Handle;
  internal Control NavControl=>nav;
  internal ToggleRow[] Toggles=>new[]{tgAutostart,tgElevated,tgQuiet,tgCloseTray,tgNotify};
  internal string[] ToggleTexts=>Toggles.Select(t=>t.Text).ToArray();
  internal InfoLinkRow[] InfoRows=>new[]{githubLinkRow,newsLinkRow};
  internal bool NavUpdateDotForTest=>nav.UpdateAvailable;
  internal Label InfoLabel=>infoText;
  internal LinkRow BrowserRow=>browserRow;
  internal string SubText=>subLabel.Text;
  internal IEnumerable<string> AllVisibleTexts(){
   var stack=new Stack<Control>();stack.Push(this);
   while(stack.Count>0){
    var c=stack.Pop();if(c!=this&&!c.Visible)continue;
    if(c is Label l&&!string.IsNullOrEmpty(l.Text))yield return l.Text;
    else if(c is PillButton b&&!string.IsNullOrEmpty(b.Text))yield return b.Text;
    else if(c is ToggleRow t){yield return t.Text;if(!string.IsNullOrEmpty(t.Subtitle))yield return t.Subtitle;}
    else if(c is LinkRow r){yield return r.Text;if(!string.IsNullOrEmpty(r.Subtitle))yield return r.Subtitle;if(!string.IsNullOrEmpty(r.RightValue))yield return r.RightValue;}
    else if(c is Segmented sg){foreach(var i in sg.Items)yield return i;foreach(var tp in sg.Tips)yield return tp;}
    else if(c is VerdictLine vl){yield return vl.Headline;}
    else if(c is PathLabel pl&&!string.IsNullOrEmpty(pl.Text))yield return pl.Text;
    else if(c is BridgeStatusStrip bs){foreach(var st in bs.VisibleTexts())if(!string.IsNullOrEmpty(st))yield return st;}
    else if(c is BrowserList bl){foreach(var it in bl.Items)yield return it.Name;}
    else if(c is PillSelect ps&&ps.Items.Count>0){yield return ps.Items[Math.Max(0,Math.Min(ps.Items.Count-1,ps.SelectedIndex))];var pd=ps.Detail?.Invoke(ps.SelectedIndex);if(pd!=null&&!string.IsNullOrEmpty(pd.Value.text))yield return pd.Value.text;}
    foreach(Control ch in c.Controls)stack.Push(ch);
   }
  }
  internal Segmented LanguageControl=>langSel;
  internal ServicePicker ScopePicker=>scopeSel;
  internal IconKind LanguageIconForTest=>langRow.Icon;
  internal IconKind BrowserRowIconForTest=>browserRow.Icon;
  internal int MainPageHeight=>Math.Max(pages[TabBridge].Height,pages[TabBridge].AutoScrollMinSize.Height);
  internal IEnumerable<(string,Rectangle)> MainPageRects=>pages[TabBridge].Controls.Cast<Control>().Where(c=>c.Visible).Select(c=>(c.GetType().Name+(c is Label l?":"+l.Text.Length:""),c.Bounds));
  internal bool HeaderControlsVisible=>Controls.Cast<Control>().Any(c=>c.Visible&&(c is Label||c is LogoBox));
  internal int PageTopUnits(int tab)=>(int)Math.Round(pages[tab].Top/LayoutScale)-ChromeH;
  internal IEnumerable<Label> LabelsOf(int tab){var stack=new Stack<Control>();stack.Push(pages[tab]);while(stack.Count>0){var c=stack.Pop();foreach(Control ch in c.Controls){if(ch is Label l&&!(ch is LinkLabel))yield return l;stack.Push(ch);}}}
  internal IEnumerable<string> MainTexts=>LabelsOf(TabBridge).Where(l=>l.Visible).Select(l=>l.Text);
  internal bool DetailsLinkVisible=>detailsLink.Visible;
  internal bool OpenBenchmarkLinkForTest=>pages[TabBridge].Controls.OfType<LinkLabel>().Any(l=>l.Text=="Открыть замер"||l.Text=="Open Benchmark");
  internal int ProfileCardUnitsForTest=>CardUnits;
  internal void ShowJournalHintForTest()=>ShowJournalHint();
  internal void ShowCrashNoticeForTest()=>ShowCrashNotice();
  internal bool CheckingShown=>Checking;
  internal bool LogoSpinning=>bigLogo.Spinning;
  internal bool KeyForTest(Keys k){var m=new Message();return ProcessCmdKey(ref m,k);}
  internal int SelectedTabIndex=>nav.Selected;
  internal bool DetailsVisible=>detailsPanel.Visible;
  internal bool EvidenceUncertain=>evidenceUncertain;
  internal HealthReport CurrentHealth=>health;
  internal bool FixVisible=>fixBtn.Visible;
  internal bool AltVisible=>altBtn.Visible;
  internal Color BridgeFill=>bridge.Fill;
  internal PillButton[] MainButtons=>new[]{bridge,fixBtn,altBtn,checkDnsBtn,switchProfileBtn};
  static bool Primary(PillButton b)=>b.Fill==Theme.Accent||b.Fill==Theme.Danger||b.Fill==Theme.GreenSolid||b.Fill==Theme.Red||b.Fill==Theme.AmberSolid;
  internal Color FixFill=>fixBtn.Fill;
  internal int PrimaryButtons=>MainButtons.Count(b=>b.Visible&&Primary(b));
  internal bool PrimaryButtonOnTop{get{var v=MainButtons.Where(b=>b.Visible).ToList();var p=v.Where(Primary).ToList();return p.Count==1&&v.All(b=>b==p[0]||b.Top>=p[0].Top);}}
  internal bool MainButtonsOverlap{get{var v=MainButtons.Where(b=>b.Visible).ToList();for(int i=0;i<v.Count;i++)for(int j=i+1;j<v.Count;j++)if(v[i].Bounds.IntersectsWith(v[j].Bounds))return true;return false;}}
  internal bool OfferActive=>offer!=null;
  internal void SetOfferForTest(string profileId){offer=new SwitchOffer{ProfileId=profileId,FromId=Current.Name,Reason="BOOTSTRAP_NO_ADDRESS"};UpdateButtons();}
  internal string AltText=>altBtn.Text;
  internal void SmokeHealth(HealthReport r){known=true;needsRestore=true;isActive=false;recoveryNeeded=false;checksPassed=false;addrSource="";ApplyHealth(r);Application.DoEvents();}
  internal string[] SettingsLayoutProblemsForTest(){
   SelectTab(TabSettings);Application.DoEvents();
   if(pages[TabSettings].HorizontalScroll.Visible)return new[]{"Settings.HorizontalScroll.Visible"};
   var client=pages[TabSettings].ClientRectangle;var probs=new System.Collections.Generic.List<string>();
   void CheckCtrl(string name,Control c){
    if(c==null||!c.Visible)return;
    var r=pages[TabSettings].RectangleToClient(c.Parent.RectangleToScreen(c.Bounds));
    if(r.Left<0||r.Right>client.Right)probs.Add($"{name}.OutOfBounds:{r.Left}..{r.Right}>{client.Right}");
   }
   CheckCtrl("settingsCardA",settingsCardA);CheckCtrl("settingsCardB",settingsCardB);
   CheckCtrl("langRow",langRow);CheckCtrl("langSel",langSel);
   CheckCtrl("tgAutostart",tgAutostart);CheckCtrl("tgElevated",tgElevated);CheckCtrl("tgQuiet",tgQuiet);
   CheckCtrl("tgCloseTray",tgCloseTray);CheckCtrl("tgNotify",tgNotify);CheckCtrl("tgFailover",tgFailover);CheckCtrl("tgAutoUpdate",tgAutoUpdate);
   CheckCtrl("browserRow",browserRow);
   CheckCtrl("resetSettingsRow",resetSettingsRow);
   void CheckOverlap(string aName,Control a,string bName,Control b){
    if(a==null||b==null||!a.Visible||!b.Visible)return;
    var ra=pages[TabSettings].RectangleToClient(a.Parent.RectangleToScreen(a.Bounds));
    var rb=pages[TabSettings].RectangleToClient(b.Parent.RectangleToScreen(b.Bounds));
    if(ra.IntersectsWith(rb))probs.Add($"{aName}_Intersects_{bName}:{ra}&{rb}");
   }
   CheckOverlap("langRow",langRow,"langSel",langSel);
   return probs.ToArray();
  }
  internal string[] LogsLayoutProblemsForTest(){
   SelectTab(TabBench);ShowLogs();Application.DoEvents();
   var client=logsPanel.ClientRectangle;var probs=new System.Collections.Generic.List<string>();
   foreach(var (name,c) in new (string,Control)[]{("logsTitle",logsTitle),("logsBackBtn",logsBackBtn),("logCard",logCard),("logBox",logBox),("diagBtn",diagBtn),("copyBtn",copyBtn),("clearBtn",clearBtn),("serviceDoctor",serviceDoctor),("reportBtn",reportBtn)}){
    if(c==null||!c.Visible)continue;
    var r=logsPanel.RectangleToClient(c.Parent.RectangleToScreen(c.Bounds));
    if(r.Left<0||r.Right>client.Right)probs.Add($"{name}.OutOfBounds:{r.Left}..{r.Right}>{client.Right}");
   }
   void CheckOverlap(string aName,Control a,string bName,Control b){
    if(a==null||b==null||!a.Visible||!b.Visible)return;
    var ra=logsPanel.RectangleToClient(a.Parent.RectangleToScreen(a.Bounds));
    var rb=logsPanel.RectangleToClient(b.Parent.RectangleToScreen(b.Bounds));
    if(ra.IntersectsWith(rb))probs.Add($"{aName}_Intersects_{bName}:{ra}&{rb}");
   }
   CheckOverlap("diagBtn",diagBtn,"copyBtn",copyBtn);
   CheckOverlap("copyBtn",copyBtn,"clearBtn",clearBtn);
   CheckOverlap("serviceDoctor",serviceDoctor,"reportBtn",reportBtn);
   logsPanel.Visible=false;LeaveOverlayFocus();
   return probs.ToArray();
  }
  internal string[] VerifySettingsBindingsForTest(){
   SmokeState("idle");
   var errs=new System.Collections.Generic.List<string>();
   bool origQuiet=settings.StartHidden,origTray=settings.CloseToTray,origNotify=settings.Notify,origFail=settings.AutoFailover,origUpd=settings.AutoCheckUpdates,origEn=L.En;
   string origLang=settings.Language,origBrowser=settings.Browser;
   try{
    tgQuiet.Checked=!origQuiet;if(settings.StartHidden!=!origQuiet)errs.Add("StartHidden.Toggle");
    tgCloseTray.Checked=!origTray;if(settings.CloseToTray!=!origTray)errs.Add("CloseToTray.Toggle");
    tgNotify.Checked=!origNotify;if(settings.Notify!=!origNotify)errs.Add("Notify.Toggle");
    tgFailover.Checked=!origFail;if(settings.AutoFailover!=!origFail)errs.Add("AutoFailover.Toggle");
    tgAutoUpdate.Checked=!origUpd;if(settings.AutoCheckUpdates!=!origUpd)errs.Add("AutoCheckUpdates.Toggle");
    langSel.ClickForTest(1);if(!L.En||settings.Language!="en")errs.Add("Lang.En");
    langSel.ClickForTest(0);if(L.En||settings.Language!="ru")errs.Add("Lang.Ru");
    settings.Browser="chrome";UpdateBrowserRow();
    if(string.IsNullOrWhiteSpace(browserRow.RightValue))errs.Add("Browser.Set");
   }finally{
    settings.StartHidden=origQuiet;settings.CloseToTray=origTray;settings.Notify=origNotify;settings.AutoFailover=origFail;settings.AutoCheckUpdates=origUpd;
    settings.Browser=origBrowser;settings.Language=origLang;
    tgQuiet.Checked=origQuiet;tgCloseTray.Checked=origTray;tgNotify.Checked=origNotify;tgFailover.Checked=origFail;tgAutoUpdate.Checked=origUpd;
    langSel.SelectedIndex=origLang=="en"?1:0;
    ApplyLanguage(origEn);UpdateBrowserRow();
   }
   return errs.ToArray();
  }
  internal Bitmap SmokeDoctor(DoctorReport report,int dpi=0){
   ShowDiagnostic(report);Application.DoEvents();var bmp=new Bitmap(Width,Height);DrawToBitmap(bmp,new Rectangle(Point.Empty,bmp.Size));diagnosticPanel.DrawToBitmap(bmp,diagnosticPanel.Bounds);diagnosticPanel.Visible=false;LeaveOverlayFocus();return bmp;
  }
  internal void SmokePatchTarget(int index,bool expand,System.Collections.Generic.IEnumerable<PatchTargetStatus> statuses){
   patchStatuses.Clear();
   foreach(var st in statuses)patchStatuses[st.TargetId]=st;
   patchScanned=true;patchScanLang=L.En;
   patchTargetSel.SelectedIndex=Math.Clamp(index,0,PatchTargets.Length-1);
   patchTarget=PatchTargets[patchTargetSel.SelectedIndex];
   RenderPatchTarget();
   Application.DoEvents();
  }
  internal void SmokeVisualBenchmark(bool running){
   SelectTab(TabBench);
   int measuredCount=running?3:Math.Min(7,profiles.Count);
   var results=profiles.Take(measuredCount).Select((p,i)=>{
    long ms=i==0?167:46+73*i;
    bool ok=i<4;
    return new ProfileResult{Id=p.SelectionId,Template=p.Template,Servers=p.Servers,Rank=i+1,Final=true,
     Attempts=6,Successes=ok?6:4,Availability=ok?1d:2d/3,MedianMs=ms,P95Ms=ms+185,TlsMs=ms+48,WorstMs=ms+185,
     SampleCount=10,Samples=new[]{ms/2,ms-9,ms,ms+25,ms+185},Verdict=ok?"Good":"Partial",DomainsOk=ok,
     Domains=new[]{new DomainResult{Host="a.example.test",Resolved=true,TlsOk=true},new DomainResult{Host="b.example.test",Resolved=true,TlsOk=ok}}};
   }).ToArray();
   lastBench=new BenchRun{StartedUtc=DateTime.UtcNow.AddMinutes(-3).ToString("O"),Synthetic=true,CatalogVersion=ProfileCatalog.BuiltIn.Version,Targets=Program.Hosts,Results=results};
   lastBenchStale=!running;benchNetwork=BenchmarkContext();
   ApplyBenchResults(lastBench);
   benchRunning=running;benchStarted=DateTime.UtcNow.AddSeconds(-2);benchDone=measuredCount;
   bench.Progress=running?(float)measuredCount/profiles.Count:-1;
   if(running){
    foreach(var row in benchRows.Where(r=>r.Result==null)){row.Note=null;row.Running=true;}
    UpdateBenchStatus();
   }else BenchStatus(()=>"");
   UpdateBenchButtons();
   Application.DoEvents();
  }
  internal void SmokeVisualLogs(){
   logBox.Clear();rawLogBuffer.Clear();lastLogMsg=null;lastLogRepeat=0;string line1="DNS · "+L.T("Мост отключён");string line2="WARN · "+L.T("Сеть или условия изменились — старый замер устарел. Измерьте заново.");rawLogBuffer.Append("[15:30:00] ").Append(line1).Append("\r\n[15:30:01] ").Append(line2).Append("\r\n");AppendSemanticLogLine("15:30:00",InferLogTag(line1),line1);AppendSemanticLogLine("15:30:01",InferLogTag(line2),line2);ShowLogs();Application.DoEvents();
  }
  internal Bitmap SmokeDoctorExpanded(DoctorReport report,int dpi=0){
   ShowDiagnostic(report);Application.DoEvents();
   var rowsPanel=(Panel)typeof(DoctorView).GetField("rows",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)?.GetValue(diagnosticView);
   if(rowsPanel!=null){
    foreach(Control row in rowsPanel.Controls){
     if(row.Controls.Count>=4){
      typeof(Control).GetMethod("OnClick",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)?.Invoke(row.Controls[3],new object[]{EventArgs.Empty});
      break;
     }
    }
   }
   Application.DoEvents();
   var bmp=new Bitmap(Width,Height);DrawToBitmap(bmp,new Rectangle(Point.Empty,bmp.Size));diagnosticPanel.DrawToBitmap(bmp,diagnosticPanel.Bounds);diagnosticPanel.Visible=false;LeaveOverlayFocus();return bmp;
  }
  internal void SmokeBenchmarkPreviousRun(){
   SmokeVisualBenchmark(false);
   BenchStatus(()=>L.T("Прошлый запуск, замер от ")+"29.11 21:30");
   Application.DoEvents();
  }
  internal void SmokeBenchmarkReserveScrolled(){
   SmokeVisualBenchmark(false);
   bench.ReserveExpanded=true;
   bench.SetScrollForTest((int)Math.Round(165f*bench.DeviceDpi/96f));
   Application.DoEvents();
  }
  internal Bitmap SmokeProfileDropdown(bool expandReserve){
   SelectTab(TabBridge);
   SmokeState("active");
   profileSelect.Detail=i=>i==0?("18 мс",Theme.Green):i==1?("42 мс",Theme.Green):i==2?("124 мс",Theme.Amber):i==3?("не ответил",Theme.Muted):("28 мс",Theme.Green);
   Application.DoEvents();
   var bmp=new Bitmap(Math.Max(1,Width),Math.Max(1,Height));
   DrawToBitmap(bmp,new Rectangle(Point.Empty,bmp.Size));
   profileSelect.ReserveExpanded=false;
   profileSelect.OpenForTest();
   Application.DoEvents();
   if(expandReserve){profileSelect.ToggleDropdownReserveForTest();Application.DoEvents();}
   var m=profileSelect.OpenMenu;
   if(m!=null&&!m.IsDisposed&&m.Width>0&&m.Height>0){
    using var mb=new Bitmap(m.Width,m.Height);
    m.DrawToBitmap(mb,new Rectangle(Point.Empty,mb.Size));
    var anchorInForm=new Rectangle(PointToClient(profileSelect.PointToScreen(Point.Empty)),profileSelect.Size);
    var viewInForm=profileSelect.Parent!=null?new Rectangle(PointToClient(profileSelect.Parent.PointToScreen(Point.Empty)),profileSelect.Parent.ClientSize):ClientRectangle;
    var popupRect=PillSelect.PopupBounds(viewInForm,anchorInForm,m.Width,m.Height,(int)Math.Round(4f*DeviceDpi/96f));
    using var g=Graphics.FromImage(bmp);
    g.DrawImageUnscaled(mb,popupRect.Location);
    using var border=new Pen(Theme.Line,1f);
    g.DrawRectangle(border,popupRect.X,popupRect.Y,m.Width-1,m.Height-1);
    m.Close();
    Application.DoEvents();
   }
   profileSelect.ReserveExpanded=false;
   return bmp;
  }
  internal void SmokeOpenBridgeDetails(){
   OpenBridgeDetails();Application.DoEvents();
  }
  internal Bitmap SmokeTrayMenu(){
   InitTrayForTest();
   var cms=tray?.ContextMenuStrip;
   if(cms==null)return null;
   cms.Show(new Point(-2000,-2000));Application.DoEvents();
   var bmp=new Bitmap(Math.Max(1,cms.Width),Math.Max(1,cms.Height));
   cms.DrawToBitmap(bmp,new Rectangle(Point.Empty,bmp.Size));
   cms.Close();Application.DoEvents();
   return bmp;
  }
  internal Dictionary<string,object> SmokePresentationSnapshot(string mode){
   InitTrayForTest();
   return new Dictionary<string,object>{
    ["Mode"]=mode,
    ["Title"]=statusLabel.Text??"",
    ["SubText"]=subLabel.Text??"",
    ["BridgeText"]=bridge.Text??"",
    ["BridgeVisible"]=bridge.Visible,
    ["BridgeEnabled"]=bridge.Enabled,
    ["FixVisible"]=fixBtn.Visible,
    ["AltVisible"]=altBtn.Visible,
    ["DetailsLinkVisible"]=detailsLink.Visible,
    ["DetailsLinkText"]=detailsLink.Text??"",
    ["TrayText"]=tray?.Text??"",
    ["TrayStatus"]=trayStatus?.Text??"",
    ["TrayToggle"]=trayToggle?.Text??""
   };
  }
 }
}
