using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 public sealed partial class MainForm {
  internal void ConnectionOutcome(Func<string> note){connectionOutcomeFn=note;UpdateDetailsText();}
  string statusDetail=>detailFn?.Invoke();
  string CompactStatusDetail=>statusDetail?.Replace("\r","").Replace("\n"," ");
  void Title(Func<string> f){titleFn=f;statusLabel.Text=f();}
  void Detail(Func<string> f){detailFn=f;}
  CodeInfo SwitchOfferStatus(string from,string to){Title(()=>BridgeTitle);Detail(()=>CodeTable.SwitchOfferText(from,to)+"\n"+CodeTable.Lookup("PROVIDER_SWITCH_OFFERED").Action);return CodeTable.Lookup("PROVIDER_SWITCH_OFFERED");}
  bool partialBridge;
  static bool IsConflictCode(string c)=>c=="NRPT_CONFLICT"||c=="NRPT_OR_HOSTS_CONFLICT"||c=="HOSTS_CONFLICT"||c=="NRPT_GPO_CONFLICT"||c=="VPN_DNS_BLOCKED"||c=="DOH_REGISTRATION_CONFLICT"||c=="OWNED_RULE_CHANGED"||c=="NRPT_NOT_EFFECTIVE"||c=="ALT_HOSTS_ACTIVE"||c=="FIREWALL_BLOCKED"||c=="VPN_KILLSWITCH_BLOCKING"||c=="ZAPRET_INTERFERENCE"||c=="DEAD_LOCAL_PROXY";
  bool HasBlockingPolicyConflict=>!needsRestore&&!isActive&&!altHostsActive&&statusDetail!=null&&
   (lastCode=="NRPT_CONFLICT"||lastCode=="NRPT_OR_HOSTS_CONFLICT"||lastCode=="HOSTS_CONFLICT"||lastCode=="NRPT_GPO_CONFLICT");
  bool CanOpenConflictResolver=>IsConflictCode(lastCode)||hasConflictBackup||altHostsActive||ConflictResolver.HasUserBackup();
  EnvReport envReport;
  string lastConflictServices,lastConflictTargets;bool lastConflictAgUnlocker;
  bool envChecking;
  async Task RefreshEnvironmentBannerAsync(){
   if(envChecking||IsDisposed)return;
   envChecking=true;
   try{
    bool activeSnap=isActive,conflictSnap=HasBlockingPolicyConflict;
    string svcSnap=lastConflictServices;
    var r=await Task.Run(()=>EnvironmentInspector.Inspect(activeSnap,conflictSnap,svcSnap));
    if(IsDisposed)return;
    envReport=r;
    UpdateEnvBanner();
   }catch{}finally{envChecking=false;}
  }
  void UpdateEnvBanner(){
   if(detailsLink==null||envReport==null)return;
   if(exitLagHomeActive){detailsLink.Visible=false;RefreshExitLagHome();return;}
   detailsLink.Text=envReport.BannerText;
   Color col=envReport.HasConflict?Theme.Red:envReport.HasOverlap?Theme.Amber:envReport.VpnOrProxyActive?Theme.StatusInfo:Theme.Green;
   detailsLink.LinkColor=col;detailsLink.VisitedLinkColor=col;
   detailsLink.Visible=true;
   RefreshExitLagHome();
  }
  void OpenBridgeDetails(){
   var parts=new List<string>();
   if(envReport!=null&&!string.IsNullOrWhiteSpace(envReport.DetailText))parts.Add(envReport.DetailText);
   string text=IsConflictCode(lastCode)?statusDetail:null;
   if(!string.IsNullOrWhiteSpace(text))parts.Add(text);
   if(HasBlockingPolicyConflict)parts.Add(L.En?
    "Press “Resolve…” below to detect the exact layer, remove or isolate conflicting rules with backup, or enable scoped fallback hosts mode.":
    "Нажмите «Устранить…» ниже, чтобы определить точный слой конфликта, убрать чужие правила с резервной копией или включить запасной режим hosts.");
   ShowDetails(envReport!=null&&(envReport.VpnOrProxyActive||envReport.HasConflict)?(L.En?"VPN, Proxy & Conflicts":"VPN, прокси и конфликты"):null,parts.Count>0?string.Join("\r\n\r\n",parts):null);
  }
  readonly struct BridgePresentation {
   public readonly string Title,Subtitle,TrayTooltip,TrayStatus;
   public readonly Color TitleInk;
   public readonly TrayState Tray;
   public readonly bool LogoActive;
   public BridgePresentation(string title,string subtitle,Color titleInk,TrayState tray,string trayTooltip,string trayStatus,bool logoActive){
    Title=title;Subtitle=subtitle;TitleInk=titleInk;Tray=tray;TrayTooltip=trayTooltip;TrayStatus=trayStatus;LogoActive=logoActive;
   }
  }
  bool IsBridgeVerified=>isActive&&(ServiceReady||(checksPassed&&!evidenceUncertain))&&!ServiceHasWarnings&&!partialBridge&&!trustRevokedWhileActive;
  string SafeToOpenSummary(){
   var apps=new List<string>();
   var sc=isActive&&activeBridgeScope!=BridgeScope.None?activeBridgeScope:ScopeNow;
   if((sc&(BridgeScope.Core|BridgeScope.Ide|BridgeScope.Cli))!=0){apps.Add("Claude CLI");apps.Add("Antigravity");}
   if(sc.HasFlag(BridgeScope.Gemini))apps.Add("Claude Desktop");
   if(sc.HasFlag(BridgeScope.Google))apps.Add(BrowserSummaryShort());
   if(sc.HasFlag(BridgeScope.Discord))apps.Add("Discord");
   return apps.Count>0?string.Join(", ",apps):"Claude CLI, Antigravity";
  }
  BridgePresentation ResolveBridgePresentation(bool showFix,bool showAlt){
   string title=BridgeTitle;
   bool checkedReady=IsBridgeVerified;
   string subtitle;
   if(busy)subtitle="";
   else if(Checking)subtitle=L.T("Читаем системные правила и журнал…");
   else if(trustRevokedWhileActive)subtitle=L.En?"Checks revoked after UAC · Click Test → Diagnostics to re-verify":"Проверки после UAC отозваны; откройте «Замер → Диагностика»";
   else if(partialBridge)subtitle=L.En?"Some domains are blocked by another rule · Click 'Check conflict' or Diagnostics":"Часть доменов занята другим правилом · Нажмите «Проверить конфликт» или «Диагностику»";
   else if(ServiceHasWarnings)subtitle=L.En?"Some checks have warnings · Open Test → Diagnostics to see why":"Есть предупреждения · Откройте «Замер → Диагностика»";
   else{
    string outcome=needsRestore?connectionOutcomeFn?.Invoke():null;
    if(!string.IsNullOrEmpty(outcome))subtitle=outcome;
    else if(checkedReady)subtitle=(L.En?"Working (":"Работает (")+Current.Name+") · "+(L.En?"Safe to open: ":"Можно открывать: ")+SafeToOpenSummary();
    else if(isActive)subtitle=L.En?"Rules applied, not verified yet · Open Test → Diagnostics to check":"Правила применены, проверка не запускалась · Откройте «Замер → Диагностика»";
    else if(altHostsActive)subtitle=L.T("Выбранные домены в hosts (без NRPT). Нажмите «Отключить запасной режим» для отката.");
    else subtitle=L.T("Мост DNS не используется.");
   }
   Color ink=checkedReady?Theme.Green
    :showAlt?Theme.StatusInfo
    :(busy||Checking)?Theme.Text
    :(recoveryNeeded||trustRevokedWhileActive||ServiceHasWarnings||partialBridge||evidenceUncertain||altHostsActive)?Theme.Amber
    :!isActive&&statusDetail!=null?Theme.Red
    :Theme.Text;
   bool trayCaution=Checking||evidenceUncertain||altHostsActive||(isActive&&(!ServiceReady||ServiceHasWarnings||partialBridge||trustRevokedWhileActive));
   var trayState=TrayColor.From(isActive||altHostsActive,trayCaution,busy,recoveryNeeded,showFix);
   string working=L.T("Выполняю…")+(recoveryNeeded?" · "+L.T("требуется восстановление"):"");
   string trayTip=busy?"AI DNS — "+working
    :evidenceUncertain?L.T("AI DNS — требуется проверка")
    :trustRevokedWhileActive?L.T("AI DNS — требуется перепроверка")
    :(ServiceHasWarnings||partialBridge)?L.T("AI DNS — мост подключён частично")
    :altHostsActive&&!isActive?L.T("AI DNS — запасной режим активен")
    :checkedReady?L.T("AI DNS — мост подключён")+(speed!=null&&speed.Ms>=0?L.T(", пинг ")+speed.Ms+L.T(" мс"):"")
    :isActive?L.T("AI DNS — правила применены; доступ не проверен")
    :recoveryNeeded?L.T("AI DNS — требуется восстановление")
    :L.T("AI DNS — мост отключён");
   string trayStat=L.T("Мост: ")+(busy?working
    :showFix?L.T("требует починки")
    :evidenceUncertain?L.T("проверка неполна")
    :trustRevokedWhileActive?L.T("требует перепроверки")
    :(ServiceHasWarnings||partialBridge)?L.T("подключён частично")
    :altHostsActive&&!isActive?L.T("запасной режим")
    :Checking?L.T("проверяю…")
    :checkedReady?L.T("подключён")
    :isActive?L.T("подключён (не проверен)")
    :recoveryNeeded?L.T("требуется восстановление")
    :needsRestore?L.T("требует внимания")
    :L.T("отключён"));
   return new BridgePresentation(title,subtitle,ink,trayState,trayTip,trayStat,checkedReady);
  }
  bool ServiceHasWarnings=>ServiceReady&&serviceReport?.HasWarnings==true;
  string BridgeTitle=>recoveryNeeded||health?.Kind==HealthKind.Drift||needsRestore&&!isActive||!known?(L.En?"Bridge needs repair":"Мост требует исправления"):trustRevokedWhileActive?L.T("Мост требует перепроверки"):(ServiceHasWarnings||partialBridge)?L.T("Мост подключён частично"):altHostsActive&&!needsRestore?L.T("Запасной режим активен"):isActive?L.T("Мост подключён"):L.T("Мост отключён");
  string BridgeContextSummary()=>ResolveBridgePresentation(health!=null&&health.Kind==HealthKind.Drift&&health.CanFix&&!recoveryNeeded&&needsRestore&&offer==null,offer!=null&&!recoveryNeeded).Subtitle;
  static string ConflictTargetDetail(string targets){
   if(string.IsNullOrWhiteSpace(targets))return "";
   if(targets.IndexOf("googleapis.com",StringComparison.OrdinalIgnoreCase)>=0||targets.IndexOf("google.com",StringComparison.OrdinalIgnoreCase)>=0)
    return "\n"+(L.En?"Another DNS tool (like AGDNS) already manages Antigravity/Google domains.":"Другая DNS-программа (напр. AGDNS) уже управляет доменами Antigravity/Google.");
   if(targets.IndexOf("anthropic.com",StringComparison.OrdinalIgnoreCase)>=0||targets.IndexOf("claude",StringComparison.OrdinalIgnoreCase)>=0)
    return "\n"+(L.En?"Another DNS tool already manages Claude domains.":"Другая DNS-программа уже управляет доменами Claude.");
   return "";
  }
  static string ConflictSourceDetail(bool agUnlocker,string conflictServices=null){
   if(!string.IsNullOrWhiteSpace(conflictServices))return "\n"+(L.En?"Blocked by: ":"Мешает сервис/правило: ")+conflictServices;
   return agUnlocker?"\n"+Doctor.AgUnlockerMarkerText:"";
  }
  CodeInfo StatusInfo(string code,string conflictTargets=null,bool agUnlocker=false,string conflictServices=null){lastCode=CodeTable.TokenOf(code);lastConflictTargets=conflictTargets;lastConflictAgUnlocker=agUnlocker;Title(()=>BridgeTitle);Detail(()=>{var i=CodeTable.Lookup(code);return code==HealthMonitor.ProviderDown?(L.En?"Check the selected DNS profile below.":"Проверьте выбранный DNS-профиль ниже."):i.Text+ConflictTargetDetail(conflictTargets)+ConflictSourceDetail(agUnlocker,conflictServices)+"\n"+i.Action;});return CodeTable.Lookup(code);}
  void Settle(string engineOutput,long? evidenceRevision=null,string networkRevision=null){
   evidenceUncertain=false;networkEvidenceUtc=DateTime.UtcNow;offer=null;health=null;lastNotifiedCode=null;lastCheck=null;Present(engineOutput);
   if(evidenceRevision.HasValue&&(evidenceRevision.Value!=Volatile.Read(ref evidenceSerial)||networkRevision==null||networkRevision!=NetworkRevisionForEvidence()))InvalidateNetworkEvidence();
  }
  void BuildMain(Panel pg){
   // Classic laconic top-to-bottom composition: logo -> status -> context -> main button -> services -> DNS profile -> details link.
   
   bigLogo.Bounds=new Rectangle((W-LogoS)/2,LogoY,LogoS,LogoS);bigLogo.Visible=true;bigLogo.Badge=LogoBadge.Off;pg.Controls.Add(bigLogo);
   statusLabel.Bounds=new Rectangle(24,StatusY,W-48,24);statusLabel.Font=Theme.FontStatus();statusLabel.ForeColor=Theme.Text;statusLabel.BackColor=Color.Transparent;statusLabel.TextAlign=ContentAlignment.MiddleCenter;statusLabel.UseMnemonic=false;Title(()=>L.T("Проверяю мост…"));pg.Controls.Add(statusLabel);
   subLabel.Bounds=new Rectangle(24,96,W-48,20);subLabel.Font=Theme.FontSupport();subLabel.ForeColor=Theme.Muted;subLabel.BackColor=Color.Transparent;subLabel.TextAlign=ContentAlignment.TopCenter;subLabel.UseMnemonic=false;subLabel.AutoEllipsis=false;subLabel.DotSource=ProfileLineDot;
   subLabel.Click+=(_,__)=>{if(DetailsWorthShowing(false))OpenBridgeDetails();};
   pg.Controls.Add(subLabel);
   heroStrip.Bounds=new Rectangle(22,MainY+MainH+8,W-44,HeroStripH);
   heroStrip.Click+=(_,__)=>{if(DetailsWorthShowing(false))OpenBridgeDetails();};
   heroStripTip=Theme.CreateToolTip(7000);pg.Disposed+=(_,__)=>heroStripTip?.Dispose();
   pg.Controls.Add(heroStrip);
   bridge.OrbitToggle=false;bridge.Icon=IconKind.Power;fixBtn.Icon=IconKind.Wrench;altBtn.Icon=IconKind.Refresh;checkDnsBtn.Visible=false;switchProfileBtn.Visible=false;
   BtnAsync(pg,bridge,L.T("Подключить мост"),new Rectangle(14,MainY,W-28,MainH),Theme.Accent,async()=>{
    if(altHostsActive&&!needsRestore){
     await RollbackConflictsFromUiAsync();
     return;
    }
    if(HasBlockingPolicyConflict){
     await RefreshStatus(conflictCheck:true);
     if(!IsDisposed&&!busy&&HasBlockingPolicyConflict)OpenBridgeDetails();
     return;
    }
    if(HasPendingScopeChange||!needsRestore)await Mutate("enable");else await Mutate("restore");
   });
   pg.Controls.Add(profileCaption);profileCaption.Text=L.En?"DNS profile":"DNS-профиль";profileCaption.Bounds=new Rectangle(28,ProfileCapY,W-56,CapH);profileCaption.ForeColor=Theme.Muted;profileCaption.Font=Theme.FontMeta();profileCaption.BackColor=Color.Transparent;profileCaption.AutoSize=false;
   profileSelect.Font=Theme.FontBody(true);profileSelect.Bounds=new Rectangle(14,ProfileY,W-28,ProfileCardFullH);pg.Controls.Add(profileSelect);
   profileSelect.Detail=PingDetail;profileSelect.DropDownOpening+=(_,__)=>{_=MeasureProfilesAsync(false);};profileSelect.ReserveExpandedChanged+=(_,__)=>{_=MeasureProfilesAsync(false);};
   pg.Controls.Add(scopeCaption);scopeCaption.Text=ScopeNote;scopeCaption.TextAlign=ContentAlignment.MiddleCenter;scopeCaption.Bounds=new Rectangle(14,ScopeCapY,W-28,CapH);scopeCaption.ForeColor=Theme.Muted;scopeCaption.Font=Theme.FontMeta();scopeCaption.BackColor=Color.Transparent;scopeCaption.AutoSize=false;
   scopeSel.Items=ScopeItems();scopeSel.Tips=ScopeTips();
   scopeSel.CardClicked+=(_,idx)=>OpenAppDetail(idx);
   scopeSel.Bounds=new Rectangle(14,ScopeY,W-28,ScopeH);pg.Controls.Add(scopeSel);BuildPrecisionProfile();
   BtnAsync(pg,fixBtn,L.T("Починить"),new Rectangle(14,MainY,W-28,MainH),Theme.Accent,async()=>{if(!busy&&known)await Mutate("enable",true);});fixBtn.Visible=false;fixBtn.ForeColor=Theme.ActionOn;
   BtnAsync(pg,altBtn,L.T("Подключить через …"),new Rectangle(14,MainY,W-28,MainH),Theme.Accent,async()=>{await SwitchToOfferedAsync();});altBtn.Visible=false;altBtn.ForeColor=Theme.ActionOn;
   detailsLink=new LinkLabel{Text=L.T("Подробнее"),AutoSize=false,Bounds=new Rectangle(14,SecondY,W-28,SecondH),TextAlign=ContentAlignment.MiddleCenter,LinkColor=Theme.StatusInfo,ActiveLinkColor=Theme.Accent,VisitedLinkColor=Theme.StatusInfo,LinkBehavior=LinkBehavior.HoverUnderline,BackColor=Color.Transparent,Font=Theme.FontSupport(),Visible=false};
   detailsLink.LinkClicked+=(_,__)=>OpenBridgeDetails();pg.Controls.Add(detailsLink);
   LayoutBridge();
  }
  void BuildDetails(){
   detailsPanel=new RoundPanel{Visible=false,Fill=Theme.Card,Radius=Theme.SurfaceRadius};
   detailsPanel.Bounds=new Rectangle(14,10,W-28,PageBottom-20);Controls.Add(detailsPanel);
   int pw=W-28;
   detailsTitle=MakeLabel(L.T("Подробнее"),Theme.Text,Theme.FontPageTitle(),new Rectangle(18,12,pw-130,26));detailsPanel.Controls.Add(detailsTitle);
   Btn(detailsPanel,detailsClose,L.T("Закрыть"),new Rectangle(pw-18-92,12,92,28),Theme.Raised,()=>{detailsPanel.Visible=false;LeaveOverlayFocus();});
   detailsBody=new RoundPanel{Fill=Theme.Field,Border=Theme.Divider,Radius=Theme.RadiusCtrl,Bounds=new Rectangle(18,48,pw-36,PageBottom-20-48-56)};
   detailsPanel.Controls.Add(detailsBody);
   detailsBox=new TextBox{Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.None,WordWrap=true,BorderStyle=BorderStyle.None,BackColor=Theme.Field,ForeColor=Theme.LogText,Font=Theme.FontBody(),TabStop=false};
   detailsScroll=DarkVScrollBar.Attach(detailsBox);
   detailsScroll.VisibleChanged+=(_,__)=>LayoutDetailsBox();
   detailsBody.Controls.Add(detailsBox);detailsBody.Controls.Add(detailsScroll);
   LayoutDetailsBox();
   // The opt-in failover switch lives in «Настройки» and the support report in «Логи»: this panel is only for what a failure says and what to do by hand.
   detailsCopy.Icon=IconKind.Copy;
   Btn(detailsPanel,detailsCopy,L.T("Копировать"),new Rectangle(18,PageBottom-20-46,pw-36,34),Theme.Accent,()=>{if(detailsBox.Text.Length>0&&TryCopyText(detailsBox.Text))Flash(detailsCopy,L.T("Скопировано"));});
   BtnAsync(detailsPanel,detailsResolve,L.T("Устранить…"),new Rectangle(18,PageBottom-20-46,(pw-36-8)/2,34),Theme.Accent,async()=>await OpenConflictResolverAsync());
   detailsResolve.Visible=false;
  }
  void LayoutDetailsActions(){
   if(detailsPanel==null||detailsCopy==null||detailsResolve==null)return;
   float s=LayoutScale;int R(int v)=>(int)Math.Round(v*s);
   int pw=detailsPanel.Width,y=detailsPanel.Height-R(46),fullW=Math.Max(1,pw-R(36)),btnH=R(34);
   bool showResolve=CanOpenConflictResolver&&!busy;
   detailsResolve.Visible=showResolve;
   detailsResolve.Enabled=!busy;
   if(showResolve){
    int gap=R(8),half=(fullW-gap)/2;
    detailsResolve.Bounds=new Rectangle(R(18),y,half,btnH);
    detailsCopy.Bounds=new Rectangle(R(18)+half+gap,y,fullW-half-gap,btnH);
    detailsCopy.SetFill(Theme.Soft);
   }else{
    detailsCopy.Bounds=new Rectangle(R(18),y,fullW,btnH);
    detailsCopy.SetFill(Theme.Accent);
   }
  }
  void LayoutDetailsBox(){
   if(detailsBody==null||detailsBox==null||detailsScroll==null)return;
   float s=LayoutScale;int R(int v)=>(int)Math.Round(v*s);
   int pad=R(10),sbW=detailsScroll.Visible?R(10):0,sbGap=detailsScroll.Visible?R(4):0;
   detailsBox.SetBounds(pad,pad,Math.Max(1,detailsBody.Width-2*pad-sbW-sbGap),Math.Max(1,detailsBody.Height-2*pad));
   detailsScroll.SetBounds(Math.Max(0,detailsBody.Width-pad-sbW),pad,Math.Max(1,sbW),Math.Max(1,detailsBody.Height-2*pad));
  }
  void LogProfileNotes(ProfileItem p){
   var spec=p.Custom?null:ProfileCatalog.BuiltIn.Find(p.Name);
   Log(L.T("Профиль: ")+p.Name+(p.Reserve?L.T(" (резервный профиль)"):"")+(p.Experimental?L.T(" (экспериментальный: не рекомендуется, пока замер не покажет «Работает»)"):p.Custom?L.T(" (свой: не входит в официально поддерживаемые)"):""));
   Log("DoH: "+p.Template+"; "+L.T("Закреплённые адреса: ")+(p.Servers.Length==0?L.T("нет, адреса ищутся при подключении"):string.Join(", ",p.Servers)));
   if(spec==null)return;
   Log(ProviderCatalogEvidence.Summary(spec,L.En));
   if(!string.IsNullOrWhiteSpace(spec.KnownIssue))Log(L.T("\r\nИзвестная проблема: ").Trim()+" "+spec.KnownIssue);
   if(!string.IsNullOrWhiteSpace(spec.Note))Log(L.T("\r\nЗаметка: ").Trim()+" "+spec.Note);
  }
  internal void ShowDetails(string profileName,string extra=null){
   detailsProfile=profileName;detailsExtra=extra;
   var p=profileName==null?Current:(profiles.FirstOrDefault(x=>x.SelectionId==profileName)??profiles.FirstOrDefault(x=>x.Name==profileName)??Current);
   var sb=new System.Text.StringBuilder();
   sb.Append("─── "+L.T("Профиль и статус")+" ───\r\n");
   sb.Append(L.T("Профиль каталога: ")+p.Name+(p.Reserve?L.T(" (резервный профиль)"):"")+(p.Experimental?L.T(" (экспериментальный: не рекомендуется, пока замер не покажет «Работает»)"):p.Custom?L.T(" (свой: не входит в официально поддерживаемые)"):"")+"\r\n");
   sb.Append("DoH: "+p.Template+"\r\n");
   if(p.Custom)sb.Append(L.T("Роль профиля: ")+ProviderRoleTag()+"\r\n");
   sb.Append(L.T("Закреплённые адреса: ")+(p.Servers.Length==0?L.T("нет, адреса ищутся при подключении"):string.Join(", ",p.Servers))+"\r\n");
   if(isActive&&addrSource.Length>0&&p==Current)sb.Append(addrSource+"\r\n");
   if(isActive&&p==Current){
    string verifyText=trustRevokedWhileActive?L.T("отозваны после смены UAC; требуется перепроверка")
     :ServiceHasWarnings?L.T("пройдены с предупреждениями (есть недоступные сервисы)")
     :ServiceReady?L.T("DNS и TLS проверены; работа приложений не проверяется автоматически")
     :(checksPassed&&!evidenceUncertain&&DateTime.UtcNow-networkEvidenceUtc<Doctor.Freshness)?L.T("пройдены при подключении")
     :L.T("не выполнялись (вкладка «Замер» → «Логи» → «Диагностика»)");
    sb.Append(L.T("Сетевые проверки: ")+verifyText+"\r\n");
   }
   if(isActive&&p==Current&&speed!=null&&speed.Ms>=0)sb.Append(L.T("Пинг до сервера-посредника провайдера: ")+speed.Ms+L.T(" мс (")+speed.Proxy+", "+speed.Utc.ToLocalTime().ToString("HH:mm")+")\r\n");
   var br=lastBench?.Results?.FirstOrDefault(r=>r.Id==p.SelectionId&&r.Template==p.Template&&r.Final);
   if(br!=null&&Measured(lastBench,out var benchAt))sb.Append(L.T("Последний замер DoH: ")+BenchTable.VerdictText(br.Verdict)+" · "+Benchmark.LatencyDescription(br,L.En)+(br.TlsMs>=0?" · TLS "+br.TlsMs+L.T(" мс"):"")+" · "+br.Successes+"/"+br.Attempts+" ("+Age(benchAt.ToUniversalTime())+")\r\n");
   if(profileName==null&&(isActive||needsRestore)){sb.Append("\r\n─── "+L.T("Изменения в системе")+" ───\r\n");AppendActiveChanges(sb);}
   var spec=p.Custom?null:ProfileCatalog.BuiltIn.Find(p.Name);
   if(spec!=null||!string.IsNullOrWhiteSpace(extra)||!string.IsNullOrEmpty(lastCode)||!string.IsNullOrWhiteSpace(lastInstruction)){
    sb.Append("\r\n─── "+L.T("Справка и восстановление")+" ───\r\n");
   }
   if(spec!=null){
    sb.Append(ProviderCatalogEvidence.Summary(spec,L.En)+"\r\n");
    if(!string.IsNullOrWhiteSpace(spec.KnownIssue))sb.Append(L.T("\r\nИзвестная проблема: ")+spec.KnownIssue+"\r\n");
    if(!string.IsNullOrWhiteSpace(spec.Note))sb.Append(L.T("\r\nЗаметка: ")+spec.Note+"\r\n");
   }
   if(!string.IsNullOrWhiteSpace(extra))sb.Append("\r\n"+extra.Replace("\r\n","\n").Replace("\n","\r\n")+"\r\n");
   if(!string.IsNullOrEmpty(lastCode)){
    var info=CodeTable.Lookup(lastCode);
    sb.Append(L.T("\r\nПоследнее сообщение: ")+info.Text+"\r\n"+(info.Action.Contains(L.T("«Подробнее»"))?"":L.T("Что делать: ")+info.Action+"\r\n")+L.T("Код: ")+lastCode+"\r\n");
   }
   if(IsConflictCode(lastCode)&&!string.IsNullOrWhiteSpace(lastConflictTargets))
    sb.Append((L.En?"Conflicting domains: ":"Конфликтующие домены: ")+lastConflictTargets+"\r\n"+(string.IsNullOrWhiteSpace(lastConflictServices)?"":(L.En?"Blocked by: ":"Мешает сервис/правило: ")+lastConflictServices+"\r\n")+(lastConflictAgUnlocker?Doctor.AgUnlockerMarkerText+"\r\n":""));
   if(!string.IsNullOrWhiteSpace(lastInstruction))sb.Append(L.T("\r\nИнструкция по ручному восстановлению:\r\n")+lastInstruction.Replace("\r\n","\n").Replace("\n","\r\n"));
   detailsBox.Text=sb.ToString();detailsBox.SelectionStart=0;detailsBox.SelectionLength=0;
   float s=LayoutScale;
   detailsPanel.Bounds=new Rectangle((int)Math.Round(14*s),(int)Math.Round(10*s),(int)Math.Round((W-28)*s),(int)Math.Round((PageBottom-20)*s));
   detailsPanel.Visible=true;detailsPanel.BringToFront();
   FitServiceViewport();
   detailsScroll?.SyncFromTarget();
   LayoutDetailsBox();
   LayoutDetailsActions();
   EnterOverlayFocus(detailsClose);
  }
  async Task OpenConflictResolverAsync(){
   if(busy||IsDisposed)return;
   SetBusy(true);
   ConflictScanReport report=null;
   try{
    var p=Current;
    report=await ConflictResolver.ScanLiveAsync(last,p.Servers,p.Template,Program.Targets,!WindowsCapabilities.NativeDohSupported,lifeCts.Token);
   }catch(OperationCanceledException){return;}
   catch(Exception e){Log("Сканирование конфликтов не удалось: "+e.Message);return;}
   finally{if(!IsDisposed)SetBusy(false);}
   if(IsDisposed||report==null)return;
   using var dlg=new ConflictResolveForm(report,!altHostsActive&&!isActive&&!needsRestore);
   if(dlg.ShowDialog(this)!=DialogResult.OK)return;
   if(dlg.Action==ConflictFormAction.Rollback){await RollbackConflictsFromUiAsync();return;}
   if(dlg.Action!=ConflictFormAction.Resolve||dlg.SelectedPlan==null)return;

   if(IsDisposed||busy)return;
   if(detailsPanel!=null)detailsPanel.Visible=false;
   currentCts?.Cancel();currentCts?.Dispose();currentCts=CancellationTokenSource.CreateLinkedTokenSource(lifeCts.Token);
   SetBusy(true);
   ConflictResolutionOutcome outcome=null;
   try{
    var p=Current;
    Title(()=>L.T("Выполняю…"));
    outcome=await ConflictResolver.ExecuteAsync(dlg.SelectedPlan,report,p.Servers,p.Template,currentCts.Token,p.Custom?null:p.Name);
    Log("Устранение конфликтов: "+(outcome.Code??"UNKNOWN")+(outcome.AppliedZapretFiles>0?"; zapret files="+outcome.AppliedZapretFiles:"")+(outcome.CleanedProxy?"; proxy cleaned":""));
    if(!string.IsNullOrWhiteSpace(outcome.EngineJson))LogBlock(outcome.EngineJson);
    history.Append("resolve-conflicts",outcome.Code??"ENGINE_ERROR",outcome.Ok,p.Custom?"custom":p.Name);
    InvalidateNetworkEvidence();
   }catch(OperationCanceledException){Title(()=>L.T("Операция отменена"));return;}
   catch(Exception e){Log("Устранение конфликтов завершилось ошибкой: "+e.Message);ShowFailure("ENGINE_ERROR");return;}
   finally{if(!IsDisposed)SetBusy(false);}

   await RefreshStatus();
   if(!IsDisposed&&outcome!=null&&!outcome.Ok){ShowFailure(outcome.Code??"ENGINE_ERROR");return;}
   if(!IsDisposed&&outcome!=null&&outcome.Ok&&outcome.AppliedZapretFiles>0){
    Detail(()=>L.En?"Zapret exclusions saved. Restart Zapret/winws, then click “Connect bridge”.":"Исключения Zapret сохранены. Перезапустите Zapret/winws, затем нажмите «Подключить мост».");
    UpdateDetailsText();UpdateButtons();
    return;
   }
   if(!IsDisposed&&outcome!=null&&outcome.Ok&&!dlg.SelectedPlan.EnableAltHosts&&!altHostsActive&&!HasBlockingPolicyConflict&&!isActive&&!needsRestore){
    await Mutate("enable");
   }
  }
  async Task RollbackConflictsFromUiAsync(){
   if(busy||IsDisposed)return;
   if(detailsPanel!=null)detailsPanel.Visible=false;
   currentCts?.Cancel();currentCts?.Dispose();currentCts=CancellationTokenSource.CreateLinkedTokenSource(lifeCts.Token);
   SetBusy(true);
   ConflictResolutionOutcome res=null;
   try{
    var p=Current;
    res=await ConflictResolver.RollbackAllAsync(p.Servers,p.Template,currentCts.Token);
    Log("Откат конфликтов: "+(res.Code??"UNKNOWN"));
    history.Append("rollback-conflicts",res.Code??"ENGINE_ERROR",res.Ok,p.Custom?"custom":p.Name);
    InvalidateNetworkEvidence();
   }catch(OperationCanceledException){Title(()=>L.T("Операция отменена"));return;}
   catch(Exception e){Log("Откат конфликтов завершился ошибкой: "+e.Message);ShowFailure("ENGINE_ERROR");return;}
   finally{if(!IsDisposed)SetBusy(false);}
   await RefreshStatus();
   if(!IsDisposed&&res!=null&&!res.Ok)ShowFailure(res.Code??"ENGINE_ERROR");
  }
  void AppendActiveChanges(System.Text.StringBuilder sb){
   sb.Append("\r\n"+L.T("Последняя запись журнала:")+"\r\n");
   string activeProf=profiles.FirstOrDefault(x=>x.Template==activeTemplate)?.Name??Current.Name;
   string appliedScope=activeBridgeScope!=BridgeScope.None?ScopeName(activeBridgeScope):Scope;
   var nsList=new List<string>();string owner=null;string phase=null;var dohLines=new List<string>();
   string journal=ReadRecoveryJournal();
   if(!string.IsNullOrWhiteSpace(journal)){
    try{
     using var doc=JsonDocument.Parse(journal);var r=doc.RootElement;
     if(r.TryGetProperty("Phase",out var ph)&&ph.ValueKind==JsonValueKind.String)phase=ph.GetString();
     if(r.TryGetProperty("Owner",out var ow)&&ow.ValueKind==JsonValueKind.String)owner=ow.GetString();
     if(r.TryGetProperty("Rules",out var rl)&&rl.ValueKind==JsonValueKind.Array){
      foreach(var item in rl.EnumerateArray())if(item.TryGetProperty("Namespace",out var nsp)&&nsp.ValueKind==JsonValueKind.String){string v=nsp.GetString();if(!string.IsNullOrWhiteSpace(v)&&!nsList.Contains(v))nsList.Add(v);}
     }
     if(nsList.Count==0&&r.TryGetProperty("Targets",out var tg)&&tg.ValueKind==JsonValueKind.Array){
      foreach(var item in tg.EnumerateArray()){string v=item.GetString();if(!string.IsNullOrWhiteSpace(v)&&!nsList.Contains(v))nsList.Add(v);}
     }
     if(r.TryGetProperty("Doh",out var dh)&&dh.ValueKind==JsonValueKind.Array){
      foreach(var item in dh.EnumerateArray()){
       string srv=item.TryGetProperty("Server",out var sp)&&sp.ValueKind==JsonValueKind.String?sp.GetString():null;
       string own=item.TryGetProperty("Ownership",out var op)&&op.ValueKind==JsonValueKind.String?op.GetString():null;
       if(!string.IsNullOrWhiteSpace(srv))dohLines.Add(srv+" ("+DohOwnershipText(own)+")");
      }
     }
    }catch{}
   }
   if(!string.IsNullOrEmpty(phase))sb.Append(L.T("  Фаза журнала: ")+phase+"\r\n");
   sb.Append(L.T("  Правила NRPT: ")+(nsList.Count==0?L.T("отсутствуют"):string.Join(", ",nsList))+(string.IsNullOrEmpty(owner)?"":" [ClaudeDns:"+owner+"]")+"\r\n");
   if(dohLines.Count>0)sb.Append(L.T("  Серверы DoH: ")+string.Join("; ",dohLines)+"\r\n");
   sb.Append("\r\n"+L.T("Обнаружено сейчас:")+"\r\n");
   sb.Append(L.T("  Профиль и охват: ")+activeProf+" · "+appliedScope+(HasPendingScopeChange?L.T(" (выбрано далее: ")+Scope+")":"")+"\r\n");
   if(activeTargets.Length>0)sb.Append(L.T("  Правила NRPT: ")+string.Join(", ",activeTargets)+"\r\n");
   if(dohLines.Count==0&&activeServers.Length>0)sb.Append(L.T("  Серверы DoH: ")+string.Join(", ",activeServers.Select(s=>s+" ("+L.T("активный")+")"))+"\r\n");
   sb.Append(L.T("  Действует системно для DNS Windows (без изоляции отдельных приложений).")+"\r\n");
  }
  static string DohOwnershipText(string ownership)=>ownership switch{
   "Owned"=>L.T("создан программой (Owned)"),
   "Shared"=>L.T("общий системный (Shared)"),
   "Pending"=>L.T("ожидает проверки (Pending)"),
   "Relinquished"=>L.T("сохранён как общий (Relinquished)"),
   _=>string.IsNullOrEmpty(ownership)?L.T("неизвестно"):ownership};
  internal static BridgeScope ScopeNow=>(Program.Core?BridgeScope.Core:0)|(Program.Gemini?BridgeScope.Gemini:0)|(Program.Google?BridgeScope.Google:0)|(Program.Ide?BridgeScope.Ide:0)|(Program.Cli?BridgeScope.Cli:0)|(Program.Discord?BridgeScope.Discord:0);
  internal static BridgeScope ScopeOf(IEnumerable<string> targets)=>(Program.HasCore(targets)?BridgeScope.Core:0)|(Program.HasGemini(targets)?BridgeScope.Gemini:0)|(Program.HasGoogle(targets)?BridgeScope.Google:0)|(Program.HasDiscord(targets)?BridgeScope.Discord:0);
  static BridgeScope ReconcileJournalScope(IEnumerable<string> targets,BridgeScope current){
   const BridgeScope coreMask=BridgeScope.Core|BridgeScope.Ide|BridgeScope.Cli;
   BridgeScope j=ScopeOf(targets);
   if(j.HasFlag(BridgeScope.Core)&&(current&coreMask)!=0)j=(j&~BridgeScope.Core)|(current&coreMask);
   return j;
  }
  static bool SameEffectiveTargets(BridgeScope a,BridgeScope b){
   bool aCore=(a&(BridgeScope.Core|BridgeScope.Ide|BridgeScope.Cli))!=0;
   bool bCore=(b&(BridgeScope.Core|BridgeScope.Ide|BridgeScope.Cli))!=0;
   return aCore==bCore&&a.HasFlag(BridgeScope.Gemini)==b.HasFlag(BridgeScope.Gemini)&&a.HasFlag(BridgeScope.Google)==b.HasFlag(BridgeScope.Google)&&a.HasFlag(BridgeScope.Discord)==b.HasFlag(BridgeScope.Discord);
  }
  static string ScopeName(BridgeScope v){
   var parts=new List<string>();
   if(v.HasFlag(BridgeScope.Core)||v.HasFlag(BridgeScope.Cli)||v.HasFlag(BridgeScope.Ide))parts.Add("Antigravity + CLI");
   if(v.HasFlag(BridgeScope.Gemini))parts.Add("Claude Desktop");
   if(v.HasFlag(BridgeScope.Google))parts.Add(L.En?"Browser":"Браузер");
   if(v.HasFlag(BridgeScope.Discord))parts.Add("Discord");
   return parts.Count==0?"Antigravity + CLI":string.Join("/",parts);
  }
  string BrowserShortName=>BrowserSummaryShort();
  string[] ScopeItems()=>new[]{"Antigravity + CLI","Claude Desktop",BrowserShortName,"Discord"};
  readonly bool?[] scopeInstalled=new bool?[]{true,true,true,true};
  bool appScanStarted;
  async Task RefreshInstalledAppsAsync(){
   if(appScanStarted||IsDisposed)return;appScanStarted=true;
   try{
    var detected=await OffUi(()=>{
     var r=new bool?[]{true,true,true,true};
     try{
      string localApp=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
      string appData=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
      string userProfile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
      bool cliFound=File.Exists(Path.Combine(userProfile,@".local\bin\claude.exe"))
       ||File.Exists(Path.Combine(appData,@"npm\claude.cmd"))
       ||File.Exists(Path.Combine(appData,@"npm\claude.ps1"))
       ||File.Exists(Path.Combine(localApp,@"Programs\claude\claude.exe"))
       ||(Environment.GetEnvironmentVariable("PATH")??"").Split(';').Any(dir=>!string.IsNullOrWhiteSpace(dir)&&(File.Exists(Path.Combine(dir.Trim(),"claude.exe"))||File.Exists(Path.Combine(dir.Trim(),"claude.cmd"))));
      bool desktopFound=File.Exists(Path.Combine(localApp,@"AnthropicClaude\claude.exe"))
       ||File.Exists(Path.Combine(localApp,@"Programs\claude-desktop\Claude.exe"))
       ||File.Exists(Path.Combine(localApp,@"Programs\Claude\Claude.exe"))
       ||File.Exists(Path.Combine(appData,@"Claude\claude_desktop_config.json"))
       ||ClaudeGuard.DiscoverClaudeExecutables().Any(c=>c.IndexOf("AnthropicClaude",StringComparison.OrdinalIgnoreCase)>=0||c.IndexOf("Claude.exe",StringComparison.OrdinalIgnoreCase)>=0);
      bool discordFound=File.Exists(Path.Combine(localApp,@"Discord\Update.exe"))
       ||Directory.Exists(Path.Combine(localApp,@"Discord"));
      r[0]=cliFound;
      r[1]=desktopFound;
      r[3]=discordFound;
     }catch{}
     try{r[2]=BrowserCatalog.Detect(browserUi.Environment).Count>0||settings.Browser==BrowserCatalog.OtherId;}catch{}
     return r;
    });
    if(IsDisposed)return;
    for(int i=0;i<scopeInstalled.Length&&i<detected.Length;i++)scopeInstalled[i]=detected[i];
    UpdateScopeTiles();
   }catch{}
  }
  static string[] ScopeTips()=>new[]{
   L.T("Домены Claude CLI и Antigravity (api.anthropic.com, platform.claude.com, claude.ai, daily-cloudcode-pa, generativelanguage)."),
   L.T("Домены Claude Desktop (claude.com, sso.claude.com, assets-proxy.anthropic.com)."),
   L.T("Все домены Claude и Google в выбранных браузерах (.anthropic.com, .claude.ai, .google.com и др.)."),
   L.En?"Discord domains (.discord.com, .discord.gg, .discordapp.com, .discordapp.net, .discord.media).":"Домены Discord (.discord.com, .discord.gg, .discordapp.com, .discordapp.net, .discord.media)."
  };
  string[] BuildScopeTips(ServiceTileState[] states){
   var bases=new[]{
    L.T("Claude CLI + Antigravity (api.anthropic.com, claude.ai, cloudcode-pa)"),
    L.T("Claude Desktop (claude.com, sso.claude.com, assets-proxy)"),
    L.T("Мульти-браузер (.anthropic.com, .claude.ai, .google.com)"),
    "Discord (.discord.com, .discord.gg, .discordapp.com)"
   };
   var tips=new string[ServicePicker.Count];
   for(int i=0;i<ServicePicker.Count;i++){
    string st=states[i] switch{
     ServiceTileState.Verified=>L.T(" · правило активно, DNS/TLS проверены"),
     ServiceTileState.Configured=>L.T(" · правило активно, доступ не проверен"),
     ServiceTileState.Pending=>L.T(" · применится после нажатия кнопки"),
     ServiceTileState.SelectedIdle=>L.T(" · выбран (включится с мостом)"),
     ServiceTileState.Unavailable=>(scopeInstalled[i]==false?L.T(" · приложение не найдено"):L.T(" · недоступен"))+(scopeSel.IsOn(i)?L.T(" (выбран)"):""),
     _=>L.T(" · выключен")
    };
    tips[i]=bases[i]+st;
   }
   return tips;
  }
  void UpdateScopeTiles(){
   if(scopeSel==null)return;
   var activeSc=isActive&&activeBridgeScope!=BridgeScope.None?activeBridgeScope:ScopeNow;
   bool activeCore=(activeSc&(BridgeScope.Core|BridgeScope.Ide|BridgeScope.Cli))!=0;
   bool pendingScope=HasPendingScopeChange;
   var states=new ServiceTileState[ServicePicker.Count];
   for(int i=0;i<ServicePicker.Count;i++){
    bool on=scopeSel.IsOn(i),inst=scopeInstalled[i]??true;
    if(!isActive){
     states[i]=!inst?ServiceTileState.Unavailable:on?ServiceTileState.SelectedIdle:ServiceTileState.Off;
     continue;
    }
    bool ruleActive=i switch{
     0=>on?activeCore:(pendingScope&&activeSc.HasFlag(BridgeScope.Core)),
     1=>activeSc.HasFlag(BridgeScope.Gemini),
     2=>activeSc.HasFlag(BridgeScope.Google),
     3=>activeSc.HasFlag(BridgeScope.Discord),
     _=>false
    };
    if(ruleActive!=on)states[i]=ServiceTileState.Pending;
    else if(!on)states[i]=!inst?ServiceTileState.Unavailable:ServiceTileState.Off;
    else states[i]=!inst?ServiceTileState.Unavailable:(i!=2&&ServiceReady&&!ServiceHasWarnings&&!trustRevokedWhileActive)?ServiceTileState.Verified:ServiceTileState.Configured;
   }
   scopeSel.SetStates(states,scopeInstalled);
   var subs=new string[ServicePicker.Count];
   var subTones=new Color[ServicePicker.Count];
   for(int i=0;i<ServicePicker.Count;i++){
    bool on=scopeSel.IsOn(i);
    string dnsTxt=!on?(L.En?"DNS Off":"DNS выкл"):states[i]==ServiceTileState.Pending?(L.En?"DNS Pending":"Ожидает"):isActive?(IsBridgeVerified?(L.En?"DNS Active":"DNS активен"):(L.En?"DNS On":"DNS вкл")):(L.En?"Selected":"Выбран");
    Color dnsCol=!on?Theme.Muted:states[i]==ServiceTileState.Pending?Theme.Amber:isActive&&IsBridgeVerified?Theme.Green:Theme.StatusInfo;
    if(i==0||i==1){
     var tid=i==0?PatchTargetId.Antigravity:PatchTargetId.ClaudeDesktop;
     if(patchStatuses.TryGetValue(tid,out var pst)){
      bool locked=pst.State==PatchState.Unpatched&&patchInUse.TryGetValue(tid,out bool iu)&&iu;
      string pTxt=pst.State==PatchState.Patched||pst.State==PatchState.ExternalPatch?(L.En?"Patched":"Патч есть"):locked?(L.En?"Close app":"Закройте"):pst.State==PatchState.Unpatched?(L.En?"Needs patch":"Нужен патч"):(L.En?"Not found":"Не найден");
      subs[i]=dnsTxt+" · "+pTxt;
      subTones[i]=locked?Theme.Amber:(on&&isActive&&IsBridgeVerified&&(pst.State==PatchState.Patched||pst.State==PatchState.ExternalPatch))?Theme.Green:dnsCol;
     }else{subs[i]=dnsTxt;subTones[i]=dnsCol;}
    }else if(i==2){
     subs[i]=dnsTxt+" · "+(L.En?"Browser":"Браузер");subTones[i]=dnsCol;
    }else{
     subs[i]=dnsTxt+" · "+(L.En?"DNS only":"Только DNS");subTones[i]=dnsCol;
    }
   }
   scopeSel.SetSubtitles(subs,subTones);
   scopeSel.Tips=BuildScopeTips(states);
  }
  internal static string InfoTextFor(BridgeScope scope)=>L.T("Утилита для восстановления стабильного доступа к Claude CLI (Claude Code), Claude Desktop и сервисам Anthropic без перенаправления всего сетевого трафика.");
  void SetScope(BridgeScope v){
   if(v==BridgeScope.None)v=BridgeScope.Core;
   if(v!=ScopeNow)connectionOutcomeFn=null;
   scopeUpdating=true;try{scopeSel.SetOn(v.HasFlag(BridgeScope.Core),v.HasFlag(BridgeScope.Gemini),v.HasFlag(BridgeScope.Cli),v.HasFlag(BridgeScope.Ide),v.HasFlag(BridgeScope.Google),v.HasFlag(BridgeScope.Discord));}finally{scopeUpdating=false;}
   Program.Core=v.HasFlag(BridgeScope.Core);Program.Gemini=v.HasFlag(BridgeScope.Gemini);Program.Ide=Program.Core;Program.Cli=Program.Core;Program.Google=v.HasFlag(BridgeScope.Google);Program.Discord=v.HasFlag(BridgeScope.Discord);
   if(settings.Core!=Program.Core||settings.Gemini!=Program.Gemini||settings.Ide!=Program.Ide||settings.Cli!=Program.Cli||settings.Google!=Program.Google||settings.Discord!=Program.Discord){
    settings.Core=Program.Core;settings.Gemini=Program.Gemini;settings.Ide=Program.Ide;settings.Cli=Program.Cli;settings.Google=Program.Google;settings.Discord=Program.Discord;
    if(windowSession.Interactive)SaveSettings();
   }
   if(healthOptions!=null)healthOptions.Targets=Program.Hosts;
   UpdateDetailsText();
  }
  void SetGemini(bool value)=>SetScope(value?BridgeScope.CoreGemini:BridgeScope.Core);
  BridgeScope activeBridgeScope;
  bool scopePendingApply;
  bool HasPendingScopeChange=>isActive&&needsRestore&&!recoveryNeeded&&activeBridgeScope!=BridgeScope.None&&!SameEffectiveTargets(ScopeNow,activeBridgeScope);
  BridgeScope PickerScope=>(scopeSel.IsOn(0)?(BridgeScope.Core|BridgeScope.Cli):0)|(scopeSel.IsOn(1)?BridgeScope.Gemini:0)|(scopeSel.IsOn(2)?BridgeScope.Google:0)|(scopeSel.IsOn(3)?BridgeScope.Discord:0);
  async void OnScopeSelected(){
   if(scopeUpdating||scopeApplying)return;
   var want=PickerScope;var prev=ScopeNow;
   try{
    if(busy||benchRunning){SetScope(ScopeNow);return;}
    if(want.HasFlag(BridgeScope.Google)&&!prev.HasFlag(BridgeScope.Google)){
     scopeApplying=true;UpdateButtons();
     try{if(!await AskBrowserAsync()){SetScope(ScopeNow);return;}}
     finally{scopeApplying=false;UpdateButtons();}
     if(busy||benchRunning){SetScope(ScopeNow);return;}
    }
    if(needsRestore&&isActive){
     if(activeBridgeScope==BridgeScope.None)activeBridgeScope=prev;
     SetScope(want);
     scopePendingApply=!SameEffectiveTargets(want,activeBridgeScope);
     Log("Через мост: "+ScopeName(want)+(scopePendingApply?" — применится при нажатии на мост.":""));
     UpdateButtons();
     return;
    }
    SetScope(want);scopePendingApply=false;Log("Через мост: "+ScopeName(want)+" (со следующего подключения).");UpdateButtons();
   }catch(Exception e){scopeApplying=false;SetScope(prev);UpdateButtons();Log("Выбор сервисов: "+e.Message);}
  }
  bool SyncGeminiFromJournal(){
   try{
    string j=ReadRecoveryJournal();if(string.IsNullOrWhiteSpace(j))return false;
    using(var doc=JsonDocument.Parse(j)){
     var r=doc.RootElement;if(r.TryGetProperty("Phase",out var ph)&&ph.ValueKind==JsonValueKind.String&&ph.GetString()=="Restored")return false;
     if(!r.TryGetProperty("Targets",out var t)||t.ValueKind!=JsonValueKind.Array)return false;
     var scope=t.EnumerateArray().Select(x=>x.GetString()).Where(x=>x!=null).ToList();
     if(scope.Count==0)return false;
     var sc=ReconcileJournalScope(scope,ScopeNow);activeBridgeScope=sc;scopePendingApply=false;if(sc!=BridgeScope.None&&sc!=ScopeNow)SetScope(sc);return true;
    }
   }catch{return false;}
  }
  string Scope=>ScopeName(ScopeNow);
  Color ProfileLineDot(){
   if(busy||Checking||statusDetail!=null||recoveryNeeded||trustRevokedWhileActive)return Color.Empty;
   if(ServiceHasWarnings||partialBridge)return Theme.Amber;
   return ServiceReady||isActive&&checksPassed&&!evidenceUncertain&&!recoveryNeeded?Theme.Green:Theme.Muted;
  }
  void UpdateDetailsText(){UpdatePrecisionProfile();UpdateScopeTiles();scopeCaption.Text=ScopeNote;scopeSel.AccessibleDescription=ScopeNote;subLabel.Text=CompactStatusDetail??BridgeContextSummary();}
  (string text,Color dot) PingDetail(int i){
   if(i<0||i>=profiles.Count)return ("",Color.Empty);
   var p=profiles[i];SpeedResult r=null;
   if(isActive&&!busy&&activeTemplate!=null&&string.Equals(p.Template,activeTemplate,StringComparison.OrdinalIgnoreCase)){
    if(Checking)return ("",Color.Empty);
    r=speed;if(r==null)return speedRunning?("…",Color.Empty):("",Color.Empty);
   }else lock(pings){if(!pings.TryGetValue(p.Template??"",out r)||DateTime.UtcNow-r.Utc>PingShown)r=null;if(r==null&&pingPending.Contains(p.Template??""))return ("…",Color.Empty);}
   if(r==null)return ("",Color.Empty);
   if(r.Utc>DateTime.UtcNow||DateTime.UtcNow-r.Utc>PingShown)return (L.T("устарело"),Theme.Muted);
   if(r.Ms>=0)return (r.Ms+L.T(" мс"),r.Ms<=200?Theme.Green:Theme.Amber);
   return (L.T("не ответил"),Theme.Amber);
  }
  void UpdateSummary(){UpdatePrecisionProfile();profileSelect.Tip=string.IsNullOrEmpty(PingDetail(profileSelect.SelectedIndex).text)?null:PingTip;profileSelect.RefreshDetails();}
  internal string PingTip=>L.T("Задержка до сервера-посредника провайдера: время TCP-соединения с адресом, который провайдер отдаёт для ")+Program.Target+".";
  bool DetailsWorthShowing(bool other)=>!busy&&!Checking&&!other&&(isActive||statusDetail!=null||recoveryNeeded||!string.IsNullOrWhiteSpace(lastInstruction));
  int CardUnits=>BridgeCardUnits;
  void UpdateButtons(){
   if(!needsRestore||!isActive){activeBridgeScope=BridgeScope.None;scopePendingApply=false;}
   bool showFix=health!=null&&health.Kind==HealthKind.Drift&&health.CanFix&&!recoveryNeeded&&needsRestore;
   bool showAlt=offer!=null&&!recoveryNeeded;showFix=showFix&&!showAlt;
   // One main button: "Починить" / "Подключить через …" take the big top slot and push the plain connect/disconnect button to the small bottom slot as a secondary one.
   bool other=showFix||showAlt;
   bool pendingScope=HasPendingScopeChange&&!other&&!busy;
   string bridgeActionText=recoveryNeeded?L.T("Восстановить"):needsRestore?L.T("Отключить мост"):L.T("Подключить мост");
   bool bridgeActionEnabled=!busy&&known;
   detailsLink.Visible=!exitLagHomeActive&&envReport!=null;
   if(!exitLagHomeActive&&envReport!=null)UpdateEnvBanner();
   subLabel.Cursor=DetailsWorthShowing(other)?Cursors.Hand:Cursors.Default;
   FitServiceViewport();UpdateSummary();UpdateServiceStatus();
   bridge.Text=pendingScope?L.T("Применить к мосту"):bridgeActionText;bridge.AccessibleName=bridge.Text;bridge.Icon=recoveryNeeded?IconKind.Wrench:IconKind.Power;bridge.Glyph=null;
   if(altHostsActive&&!needsRestore&&!other&&!busy&&!Checking){bridge.Text=L.T("Отключить запасной режим");bridge.AccessibleName=bridge.Text;bridge.Icon=IconKind.Power;}
   else if(!needsRestore&&!other&&statusDetail!=null&&!busy&&!Checking){bridge.Text=L.T(HasBlockingPolicyConflict?"Проверить конфликт":"Повторить попытку");bridge.AccessibleName=bridge.Text;bridge.Icon=HasBlockingPolicyConflict?IconKind.Search:IconKind.Refresh;}
   detailsLink.Text=envReport!=null?envReport.BannerText:((statusDetail!=null&&!isActive&&IsConflictCode(lastCode))?L.T("Подробнее о конфликте"):L.T("Подробнее"));
   altBtn.Visible=showAlt;altBtn.Enabled=!busy&&known;if(showAlt)altBtn.Text=L.T("Подключить через ")+offer.ProfileId;
   bridge.Visible=!other;
   checkDnsBtn.Visible=false;switchProfileBtn.Visible=false;
   bridge.Enabled=bridgeActionEnabled&&!(HasBlockingPolicyConflict&&refreshing);
   Color bridgeFill=pendingScope?Theme.Accent:(altHostsActive&&!needsRestore?Theme.Red:(!needsRestore&&!other&&statusDetail!=null&&!busy&&!Checking?Theme.Accent:BridgeFillFor(other,recoveryNeeded,needsRestore)));
   bool bridgeSubtle=!pendingScope&&!other&&!recoveryNeeded&&needsRestore&&statusDetail==null&&!busy&&!Checking;
   bridge.SetFill(bridgeFill);
   bridge.Subtle=bridgeSubtle;
   bridge.ForeColor=bridgeSubtle?Theme.Text:(bridgeFill==Theme.Accent||bridgeFill==Theme.Danger?Theme.ActionOn:Theme.Text);
   LayoutDetailsActions();
   fixBtn.Visible=showFix;fixBtn.Enabled=bridgeActionEnabled;fixBtn.SetFill(Theme.Accent);fixBtn.ForeColor=Theme.ActionOn;
   if(trayFix!=null){trayFix.Visible=showFix;trayFix.Enabled=bridgeActionEnabled;}
   profileSelect.Enabled=!busy&&!recoveryNeeded;diagBtn.Enabled=!busy;doctorBtn.Enabled=!busy;tgAutostart.Enabled=!busy&&!elevatedBusy;tgElevated.Enabled=!busy&&!elevatedBusy;tgQuiet.Enabled=!busy&&!elevatedBusy&&tgAutostart.Checked;scopeSel.Busy=scopeApplying;scopeSel.Enabled=scopeApplying||(!busy&&!(needsRestore&&!isActive));langSel.Enabled=!busy;
   resetSettingsRow.Enabled=!busy&&!benchRunning&&!elevatedBusy;
   if(!busy&&titleFn!=null)statusLabel.Text=titleFn();
   scopeCaption.Text=ScopeNote;scopeSel.AccessibleDescription=ScopeNote;
   FitServiceTypography(other);
   LayoutBridge();
   var pres=ResolveBridgePresentation(showFix,showAlt);
   UpdateHeroStrip(DetailsWorthShowing(other));
   subLabel.Invalidate();bigLogo.Active=pres.LogoActive;bigLogo.Spinning=busy||(refreshing&&checking);bigLogo.Badge=ResolveLogoBadge();
   if(pages[TabBridge] is BridgeHeroPage heroPage)heroPage.SetHero(new Rectangle((int)Math.Round(14*LayoutScale),(int)Math.Round(HeroY*LayoutScale)+pages[TabBridge].AutoScrollPosition.Y,Math.Max(1,pages[TabBridge].ClientSize.Width-(int)Math.Round(28*LayoutScale)),Math.Max(1,(int)Math.Round((ComputeBridgeLayout().HeroBottom-HeroY)*LayoutScale))),ResolveHeroTone());
   statusLabel.ForeColor=pres.TitleInk;
   if(tray!=null){
    var ti=TrayIconFor(isActive||altHostsActive,pres.Tray);
    if(tray.Icon!=ti)tray.Icon=ti;
    tray.Text=pres.TrayTooltip;
    trayToggle.Text=(altHostsActive&&!needsRestore)?L.T("Отключить запасной режим"):bridgeActionText;trayToggle.Enabled=bridgeActionEnabled;
    trayStatus.Text=pres.TrayStatus;
   }
   var want=pres.LogoActive?iconOn:iconOff;if(Icon!=want)Icon=want;
   UpdateBenchButtons();
   RefreshExitLagHome();
  }
  string AddressSourceText(JsonElement status,string template){
   if(!status.TryGetProperty("Servers",out var arr)||arr.ValueKind!=JsonValueKind.Array)return "";
   var active=arr.EnumerateArray().Select(x=>x.GetString()).Where(x=>x!=null).ToList();if(active.Count==0)return "";
   var last=(settings.LastAddrServers??"").Split(new[]{','},StringSplitOptions.RemoveEmptyEntries);
   if((settings.LastAddrSource=="found"||settings.LastAddrSource=="saved")&&settings.LastAddrTemplate==template&&active.All(a=>last.Contains(a))&&DateTime.TryParse(settings.LastAddrTime,null,System.Globalization.DateTimeStyles.RoundtripKind,out var when))return L.T("Адреса: ")+AddressResolver.SourceText(settings.LastAddrSource,when);
   var item=profiles.FirstOrDefault(p=>p.Template==template);
   if(item!=null&&item.Servers.Length>0&&active.All(a=>item.Servers.Contains(a)))return L.T("Адреса: закреплённые");
   return L.T("Адреса: найдены ранее");
  }
  void ShowFailure(string code,string instruction=null,bool? gemini=null,string conflictTargets=null,bool agUnlocker=false,string conflictServices=null){
   var info=CodeTable.Lookup(code);
   lastCode=string.IsNullOrEmpty(info.Code)?code:info.Code;lastInstruction=instruction;
   bool gem=gemini??(Program.Gemini||Program.Google||!Program.EffectiveCore);
   string action=CodeTable.ActionFor(info,gem);
   Detail(()=>{
    var i=CodeTable.Lookup(code);
    return i.Text+ConflictTargetDetail(conflictTargets)+ConflictSourceDetail(agUnlocker,conflictServices)+"\n"+CodeTable.ActionFor(i,gem);
   });
   Title(()=>BridgeTitle);
   // A profile switch where neither the new nor the previous profile could be applied leaves a clean (Restored) journal: nothing to restore, so do not claim it.
   if(info.Code=="RECOVERY_REQUIRED"&&!recoveryNeeded){Detail(()=>L.T(CodeTable.ProfileNotAppliedText)+"\n"+L.T(CodeTable.ProfileNotAppliedAction));}
   subLabel.Text=CompactStatusDetail;
   detailsLink.LinkColor=info.Kind==ActionKind.Details||instruction!=null?Theme.Amber:Theme.StatusInfo;
   Log(info.Title+": "+info.Text+" "+action+" ["+lastCode+"]");
   if(!string.IsNullOrWhiteSpace(instruction)){Log("Что делать вручную:");LogBlock(instruction);ShowDetails(null);}
  }
  void ShowOperationFailure(string json,bool? gemini=null){
   try{using(var doc=JsonDocument.Parse(json)){var r=doc.RootElement;string code=r.TryGetProperty("Code",out var c)&&c.ValueKind==JsonValueKind.String?c.GetString():"";string ins=r.TryGetProperty("Instruction",out var i)&&i.ValueKind==JsonValueKind.String?i.GetString():null;string det=r.TryGetProperty("Detail",out var d)&&d.ValueKind==JsonValueKind.String?d.GetString():null;if(!string.IsNullOrWhiteSpace(det))Log("Подробности ошибки: "+det);ShowFailure(code,ins,gemini);}}
   catch{ShowFailure("ENGINE_ERROR");}
  }
  void SetBusy(bool value){busy=value;if(value){connectionOutcomeFn=null;opSerial++;checking=false;Title(()=>L.T("Выполняю…"));Detail(null);UpdateDetailsText();}UpdateButtons();}
  void Present(string output){
   last=output;bool wasActive=isActive;
   try{
    using(var doc=JsonDocument.Parse(output)){
     var root=doc.RootElement;var status=root.TryGetProperty("Status",out var st)?st:root;
     bool? dohSup=status.TryGetProperty("DohSupported",out var ds)&&(ds.ValueKind==JsonValueKind.True||ds.ValueKind==JsonValueKind.False)?ds.GetBoolean():(bool?)null;
     bool? nrptSup=status.TryGetProperty("NrptSupported",out var ns)&&(ns.ValueKind==JsonValueKind.True||ns.ValueKind==JsonValueKind.False)?ns.GetBoolean():(bool?)null;
     WindowsCapabilities.UpdateFromEngineSnapshot(dohSup,nrptSup);
     bool active=status.TryGetProperty("Active",out var a)&&a.ValueKind==JsonValueKind.True&&status.TryGetProperty("State",out var vs)&&(vs.GetString()=="DNS active"||vs.GetString()=="Partial active");
     bool altHosts=status.TryGetProperty("AltHostsActive",out var ah)&&ah.ValueKind==JsonValueKind.True;
     hasConflictBackup=status.TryGetProperty("HasConflictBackup",out var hb)&&hb.ValueKind==JsonValueKind.True;
     killSwitchActive=status.TryGetProperty("KillSwitchActive",out var ks)&&ks.ValueKind==JsonValueKind.True;
     bool hasPhase=status.TryGetProperty("JournalPhase",out var phase);known=hasPhase;
     string ph=hasPhase?phase.GetString():null;
     // The engine could not answer (WMI hangs, timeout) but the journal file can: a pending restore must keep "Восстановить" available and its manual steps reachable.
     if(!hasPhase){string journal=ReadRecoveryJournal();string fp=Recovery.PhaseOfJournal(journal);if(fp!=null){hasPhase=true;known=true;ph=fp;if(fp!="Active"&&fp!="Restored")lastInstruction=Recovery.BuildInstruction(journal);}}
     if(hasPhase)needsRestore=ph!="Absent"&&ph!="Restored";
     altHostsActive=altHosts&&!needsRestore;
     // "Requires recovery": the journal is neither Active nor Restored (an interrupted apply or restore). One button: "Восстановить".
     recoveryNeeded=hasPhase&&(ph=="Applying"||ph=="Restoring"||ph=="Failed");
     if(hasPhase&&!needsRestore)health=null;   // switched off (or never on): there is nothing left to repair and the automation must not suggest otherwise
     string code=(status.TryGetProperty("Code",out var c)&&c.ValueKind==JsonValueKind.String?c.GetString():null)??(root.TryGetProperty("Code",out var rc)&&rc.ValueKind==JsonValueKind.String?rc.GetString():"");
     if(root.TryGetProperty("Detail",out var rootDet)&&rootDet.ValueKind==JsonValueKind.String&&!string.IsNullOrWhiteSpace(rootDet.GetString()))Log("Подробности ответа: "+rootDet.GetString());
     // A drift the health check found stays visible until a check (or the user's own operation) clears it; a routine status must not repaint it green.
     bool drift=health!=null&&health.Kind==HealthKind.Drift&&hasPhase&&needsRestore&&!recoveryNeeded;
     if(drift&&health.Code!=HealthMonitor.ProviderDown)active=false;
     bool partial=status.TryGetProperty("Partial",out var pr)&&pr.ValueKind==JsonValueKind.True||status.TryGetProperty("PartialTargets",out var pt)&&pt.ValueKind==JsonValueKind.Array&&pt.GetArrayLength()>0;
     partialBridge=active&&partial;
     isActive=active;if(!active)checksPassed=false;else offer=null;   // a bridge that works needs no offer to leave it
     Detail(null);
     string codeTok=CodeTable.TokenOf(code);
     if(drift&&health.Code==HealthMonitor.ProviderDown){var hi=StatusInfo(health.Code);lastCode=hi.Code;}
     else if(active){if(partialBridge)lastCode="PARTIAL_BRIDGE_ACTIVE";Title(()=>BridgeTitle);}
     else if(altHostsActive){lastCode="ALT_HOSTS_ACTIVE";Title(()=>L.T("Запасной режим активен"));Detail(()=>L.T("Выбранные домены в hosts (без NRPT). Нажмите «Отключить запасной режим» для отката."));}
     else if(drift){var hi=StatusInfo(health.Code);lastCode=hi.Code;}
     else if(recoveryNeeded){var ri=StatusInfo("RECOVERY_REQUIRED");lastCode=ri.Code;}
     else if(hasPhase&&!needsRestore&&codeTok!="NRPT_OR_HOSTS_CONFLICT"&&codeTok!="HOSTS_CONFLICT"&&codeTok!="NRPT_GPO_CONFLICT"&&codeTok!="NRPT_CONFLICT"){lastCode="";Title(()=>L.T("Мост отключён"));}
     else{string csvc=AssistedConflictServices(status);lastConflictServices=csvc;var ci=StatusInfo(code,AssistedConflictTargets(status),Doctor.HasAgUnlockerMarker(status),csvc);lastCode=ci.Code;}
     string pName=status.TryGetProperty("ProfileName",out var pe)&&pe.ValueKind==JsonValueKind.String?pe.GetString():null;
     string pTmpl=status.TryGetProperty("Template",out var te)&&te.ValueKind==JsonValueKind.String?te.GetString():null;
     int hit=active||needsRestore?profiles.FindIndex(p=>p.SelectionId==settings.Profile&&pTmpl!=null&&p.Template==pTmpl):-1;
     if(hit<0&&(active||needsRestore)&&pTmpl!=null)hit=profiles.FindIndex(p=>p.Template==pTmpl);
     if(hit<0&&(active||needsRestore)&&pName!=null){var known0=ProfileCatalog.BuiltIn.Find(pName);hit=profiles.FindIndex(p=>p.Name==pName||(known0!=null&&p.Name==known0.Id));}
     if(hit<0&&(active||needsRestore)&&Uri.TryCreate(pTmpl??"",UriKind.Absolute,out var retiredUri))hit=AddRetiredItem(string.IsNullOrWhiteSpace(pName)?retiredUri.IdnHost:pName,pTmpl);
     else if(!active&&!needsRestore&&profiles.Any(p=>p.Retired))DropRetiredItems();
     if(hit>=0)profileSelect.SetSelectedSilently(hit);
     // The scope of a bridge that exists is the journal's, not a cancelled/failed change; keep user's pending selection when awaiting click on "Применить к мосту".
     if(needsRestore&&status.TryGetProperty("Targets",out var tgs)&&tgs.ValueKind==JsonValueKind.Array){
      var scope=tgs.EnumerateArray().Select(x=>x.GetString()).Where(x=>x!=null).ToList();
      var sc=ReconcileJournalScope(scope,ScopeNow);
      activeBridgeScope=sc;
      if(sc!=BridgeScope.None&&SameEffectiveTargets(ScopeNow,sc))scopePendingApply=false;
      if(scope.Count>0&&sc!=BridgeScope.None&&!scopePendingApply&&!SameEffectiveTargets(sc,ScopeNow))SetScope(sc);
     }else if(!needsRestore){activeBridgeScope=BridgeScope.None;scopePendingApply=false;}
     addrSource=active?AddressSourceText(status,pTmpl):"";
     activeTemplate=active?pTmpl:null;activeServers=active&&status.TryGetProperty("Servers",out var asv)&&asv.ValueKind==JsonValueKind.Array?asv.EnumerateArray().Select(x=>x.GetString()).Where(x=>!string.IsNullOrEmpty(x)).ToArray():new string[0];
     activeTargets=active&&status.TryGetProperty("Targets",out var atg)&&atg.ValueKind==JsonValueKind.Array?atg.EnumerateArray().Select(x=>x.GetString()).Where(x=>!string.IsNullOrEmpty(x)).ToArray():new string[0];
     if(!active)speed=null;
     Log("Статус: "+statusLabel.Text+(string.IsNullOrEmpty(code)?"":" ("+code+")"));
    }
   }catch{var ei=StatusInfo("ENGINE_ERROR");Log("Ответ служебного скрипта не удалось разобрать");}
   AdoptPending();UpdateDetailsText();UpdateButtons();lastStatus=DateTime.UtcNow;
   if(wasActive!=isActive)Notify(isActive?L.T("Мост подключён"):L.T("Мост отключён"));
   if(isActive)_=MeasureSpeedAsync(false);
   else EnforceClaudeGuard();
   _=RefreshEnvironmentBannerAsync();
  }
  internal static bool TryCopyText(string text){if(string.IsNullOrEmpty(text))return false;try{Clipboard.SetText(text);return true;}catch{return false;}}
  internal static Color BridgeFillFor(bool other,bool recoveryNeeded,bool needsRestore)=>other?Theme.Raised:recoveryNeeded?Theme.Accent:needsRestore?Theme.Red:Theme.Accent;
 }
}
