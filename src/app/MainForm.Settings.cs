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
  readonly ToolTip settingsTip=Theme.CreateToolTip(8000);
  void BuildSettings(Panel pg){
   int pad=20,cw=W-2*pad;
   var a=settingsCardA=new RoundPanel{Fill=Theme.Bg,Border=Color.Empty,Radius=0,Bounds=new Rectangle(pad,0,cw,186)};pg.Controls.Add(a);
   pg.ClientSizeChanged+=(_,__)=>LayoutSettings();
   pg.Disposed+=(_,__)=>settingsTip.Dispose();
   a.Controls.Add(MakeLabel(L.T("ЗАПУСК И ТРЕЙ"),Theme.Muted,Theme.FontSection(),new Rectangle(0,10,cw,16)));
   void T(ToggleRow t,IconKind icon,string text,string tip,int y){t.Icon=icon;t.ShowIconTile=false;t.Text=text;t.Subtitle="";t.Divider=false;t.Font=Theme.FontBody();t.Bounds=new Rectangle(0,y,cw,32);a.Controls.Add(t);if(!string.IsNullOrEmpty(tip))settingsTip.SetToolTip(t,tip);}
   T(tgAutostart,IconKind.Power,L.T("Запуск вместе с Windows"),"",28);
   tgAutostart.CheckedChanged+=(_,__)=>{tgQuiet.Enabled=!busy&&!elevatedBusy&&tgAutostart.Checked;};
   T(tgElevated,IconKind.Shield,L.T("Запуск от имени администратора"),"",60);
   T(tgQuiet,IconKind.Tray,L.T("Запускать свёрнутым"),"",92);
   T(tgCloseTray,IconKind.Minimize,L.T("Сворачивать в трей"),"",124);
   T(tgNotify,IconKind.Bell,L.T("Уведомления о сбоях"),"",156);
   prevCopy.Divider=false;prevCopy.Visible=false;a.Controls.Add(prevCopy);
   prevDelete.Visible=false;
   var b=settingsCardB=new RoundPanel{Fill=Theme.Bg,Border=Color.Empty,Radius=0,Bounds=new Rectangle(pad,196,cw,188)};pg.Controls.Add(b);
   b.Controls.Add(MakeLabel(L.T("ПРОГРАММА"),Theme.Muted,Theme.FontSection(),new Rectangle(0,8,cw,16)));
   langRow.Icon=IconKind.Globe;langRow.ShowIconTile=false;langRow.Text=L.T("Язык");langRow.Subtitle="";langRow.Font=Theme.FontBody();langRow.Cursor=Cursors.Default;langRow.Bounds=new Rectangle(0,26,cw-150,32);langRow.ShowChevron=false;langRow.TabStop=false;b.Controls.Add(langRow);
   langSel.Items=new[]{"Русский","English"};langSel.Font=Theme.FontBody();langSel.Bounds=new Rectangle(cw-142,29,142,26);b.Controls.Add(langSel);langSel.BringToFront();
   browserRow.Icon=IconKind.Compass;browserRow.ShowIconTile=false;browserRow.Text=L.T("Браузеры");browserRow.Subtitle="";browserRow.Font=Theme.FontBody();browserRow.ShowChevron=true;browserRow.Cursor=Cursors.Hand;browserRow.AccessibleRole=AccessibleRole.Link;browserRow.TabStop=true;browserRow.Divider=false;browserRow.Bounds=new Rectangle(0,58,cw,32);b.Controls.Add(browserRow);UpdateBrowserRow();
   browserRow.Click+=(_,__)=>ShowBrowserPanel(false);
   // v1.3 opt-in: a confirmed provider failure is offered, never switched
   tgFailover.Icon=IconKind.Sliders;tgFailover.ShowIconTile=false;tgFailover.Text=L.T("Предлагать резерв");tgFailover.Subtitle="";tgFailover.Font=Theme.FontBody();tgFailover.Divider=false;tgFailover.Bounds=new Rectangle(0,90,cw,32);b.Controls.Add(tgFailover);
   settingsTip.SetToolTip(tgFailover,L.T("Только предложение, без переключения"));
   tgFailover.Checked=settings.AutoFailover;tgFailover.CheckedChanged+=(_,__)=>{settings.AutoFailover=tgFailover.Checked;SaveSettings();};
   tgGuard.Icon=IconKind.Shield;tgGuard.ShowIconTile=false;tgGuard.Text=L.En?"Block Claude on an unsafe connection":"Блокировать Claude при небезопасном соединении";tgGuard.Subtitle="";tgGuard.Font=Theme.FontBody();tgGuard.Divider=false;tgGuard.Bounds=new Rectangle(0,122,cw,32);b.Controls.Add(tgGuard);
   settingsTip.SetToolTip(tgGuard,L.T("Блокировать соединения Claude Desktop/CLI в брандмауэре, если соединение небезопасно или без моста не проверено (приложение не закрывается)"));
   tgGuard.Checked=settings.GuardClaude;tgGuard.CheckedChanged+=async(_,__)=>await OnGuardToggledAsync();
   tgGeo.Icon=IconKind.Globe;tgGeo.ShowIconTile=false;tgGeo.Text=L.En?"Block Claude on a bad location":"Блокировать Claude при плохой локации";tgGeo.Subtitle="";tgGeo.Font=Theme.FontBody();tgGeo.Divider=false;tgGeo.Bounds=new Rectangle(0,154,cw,32);b.Controls.Add(tgGeo);
   settingsTip.SetToolTip(tgGeo,GeoTip);
   tgGeo.Checked=settings.GuardLocation;tgGeo.CheckedChanged+=(_,__)=>{if(guardUpdating)return;settings.GuardLocation=tgGeo.Checked;SaveSettings();locationMon.Reset();_=CheckClaudeLocationAsync(true);RefreshLocationRow();};
   geoRow.Icon=IconKind.Shield;geoRow.ShowIconTile=false;geoRow.Font=Theme.FontBody();geoRow.ShowChevron=true;geoRow.Cursor=Cursors.Hand;geoRow.AccessibleRole=AccessibleRole.Link;geoRow.TabStop=true;geoRow.Divider=false;geoRow.Bounds=new Rectangle(0,186,cw,32);b.Controls.Add(geoRow);
   geoRow.Click+=(_,__)=>EditBlockedCountries();
   RefreshLocationRow();
   tgAutoUpdate.Icon=IconKind.Download;tgAutoUpdate.ShowIconTile=false;tgAutoUpdate.Text=L.T("Проверять обновления");tgAutoUpdate.Subtitle="";tgAutoUpdate.Font=Theme.FontBody();tgAutoUpdate.Divider=false;tgAutoUpdate.Bounds=new Rectangle(0,154,cw,32);b.Controls.Add(tgAutoUpdate);
   settingsTip.SetToolTip(tgAutoUpdate,L.T("Не чаще раза в 24 часа на GitHub"));
   tgAutoUpdate.Checked=settings.AutoCheckUpdates;tgAutoUpdate.CheckedChanged+=(_,__)=>{settings.AutoCheckUpdates=tgAutoUpdate.Checked;SaveSettings();};
   resetSettingsRow.Icon=IconKind.Refresh;resetSettingsRow.ShowIconTile=false;resetSettingsRow.Text=L.T("Сбросить настройки по умолчанию");resetSettingsRow.Subtitle="";resetSettingsRow.Font=Theme.FontBody();resetSettingsRow.Divider=false;resetSettingsRow.ShowChevron=true;resetSettingsRow.Bounds=new Rectangle(0,186,cw,32);b.Controls.Add(resetSettingsRow);
   resetSettingsRow.Click+=(_,__)=>ResetSettingsToDefaults();
  }
  partial void ConfirmResetSettingsForTests(bool bridgeActive,ref bool? decision);
  internal bool ResetSettingsToDefaults(){
   if(busy||benchRunning||elevatedBusy||IsDisposed)return false;
   bool bridgeActive=isActive||needsRestore||recoveryNeeded||altHostsActive;
   bool? decision=null;ConfirmResetSettingsForTests(bridgeActive,ref decision);
   if(decision==null){
    string msg=bridgeActive
     ?L.T("Мост сейчас активен — его работа и системные правила DNS не будут затронуты.\n\nСбросить только безопасные настройки интерфейса (язык, трей, уведомления, кэш замеров и браузер) к значениям по умолчанию? Сохранённое доверие к активному провайдеру сохранится.")
     :L.T("Сбросить настройки программы, кэш замеров и сохранённое доверие к провайдерам к значениям по умолчанию?\n\nАвтозапуск Windows и файлы патчера не затрагиваются.");
    using var dlg=new CompactDialog{Text=L.T("Сброс настроек"),FormBorderStyle=FormBorderStyle.None,ShowInTaskbar=false,MaximizeBox=false,MinimizeBox=false,StartPosition=FormStartPosition.CenterParent,ClientSize=new Size(390,236),BackColor=Theme.Bg,ForeColor=Theme.Text,Font=Theme.F(9.5f)};
    var body=new RoundPanel{Dock=DockStyle.Fill,Padding=new Padding(14),Fill=Theme.Card,Border=Theme.Divider,Radius=Theme.RadiusCtrl};
    var lbl=new Label{Dock=DockStyle.Fill,Text=msg.Replace("\n","\r\n"),ForeColor=Theme.Text,BackColor=Color.Transparent,Font=Theme.FontBody(),UseMnemonic=false};
    body.Controls.Add(lbl);
    var wrap=new Panel{Dock=DockStyle.Fill,Padding=new Padding(14,10,14,0),BackColor=Theme.Bg};wrap.Controls.Add(body);
    var actions=new TableLayoutPanel{Dock=DockStyle.Bottom,Height=58,Padding=new Padding(10,10,10,14),ColumnCount=2,RowCount=1,BackColor=Theme.Bg};
    actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));actions.RowStyles.Add(new RowStyle(SizeType.Percent,100));
    var ok=new PillButton{Text=L.En?"Reset":"Сбросить",Font=Theme.F(9.5f,true),ForeColor=Theme.ActionOn,Dock=DockStyle.Fill};ok.SetFill(Theme.Danger);
    var cancel=new PillButton{Text=L.En?"Cancel":"Отмена",Font=Theme.F(9.5f,true),ForeColor=Theme.Text,Dock=DockStyle.Fill};cancel.SetFill(Theme.Raised);
    ok.Click+=(_,__)=>{dlg.DialogResult=DialogResult.Yes;dlg.Close();};cancel.Click+=(_,__)=>{dlg.DialogResult=DialogResult.Cancel;dlg.Close();};
    actions.Controls.Add(cancel,0,0);actions.Controls.Add(ok,1,0);dlg.Controls.Add(wrap);dlg.Controls.Add(actions);
    var buildChrome=typeof(CompactDialog).GetMethod("BuildDialogChrome",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
    buildChrome?.Invoke(dlg,null);wrap.BringToFront();
    decision=dlg.ShowDialog(this)==DialogResult.Yes;
   }
   if(decision!=true)return false;
   string keepProfile=bridgeActive?(profiles.FirstOrDefault(p=>!p.Retired&&string.Equals(p.Template,activeTemplate,StringComparison.OrdinalIgnoreCase))?.SelectionId??settings.Profile):null;
   settings.ResetToDefaults(preserveActiveBridgeScope:bridgeActive,preserveProfile:keepProfile);
   if(windowSession.Interactive){
    AppSettings.ClearLocalUserCache(AppSettings.UserDataDir);
    if(!bridgeActive)ConnectionTrust.Revoke();
   }
   SaveSettings();
   tgCloseTray.Checked=settings.CloseToTray;
   tgQuiet.Checked=settings.StartHidden;
   tgNotify.Checked=settings.Notify;
   tgFailover.Checked=settings.AutoFailover;
   guardUpdating=true;try{tgGuard.Checked=settings.GuardClaude;tgGeo.Checked=settings.GuardLocation;}finally{guardUpdating=false;}
   Program.KillSwitchEnabled=settings.GuardClaude;RefreshLocationRow();
   tgAutoUpdate.Checked=settings.AutoCheckUpdates;
   if(!bridgeActive){
    SetScope(BridgeScope.Core|BridgeScope.Ide|BridgeScope.Cli);
    int defIdx=profiles.FindIndex(p=>p.SelectionId==ProfileCatalog.BuiltIn.Default);
    profileSelect.SetSelectedSilently(defIdx<0?0:defIdx);
   }
   lastBench=null;lastBenchStale=false;benchHistory.Clear();
   foreach(var r in benchRows){r.Result=null;r.Stale=false;r.Note=null;}
   bench.Invalidate();
   BenchStatus(()=>L.T("Замер ничего не меняет в системе: только DoH-запросы и проверка TLS."));
   offer=null;speed=null;lock(pings){pings.Clear();}
   langSel.SelectedIndex=settings.Language=="en"?1:0;
   ApplyLanguage(settings.Language=="en");
   if(bridgeActive&&!string.IsNullOrEmpty(activeTemplate)&&profiles.All(p=>!string.Equals(p.Template,activeTemplate,StringComparison.OrdinalIgnoreCase))){
    int ret=AddRetiredItem(string.IsNullOrWhiteSpace(keepProfile)?activeTemplate:keepProfile,activeTemplate);
    profileSelect.SetSelectedSilently(ret);
   }
   UpdateBrowserRow();UpdateDetailsText();UpdateButtons();UpdatePrecisionProfile();
   Log(bridgeActive?"Настройки интерфейса сброшены по умолчанию (активный мост сохранён)":"Настройки сброшены по умолчанию");
   return true;
  }
  void OnLanguageSelected(){
   string want=langSel.SelectedIndex==1?"en":"ru";
   if(settings.Language==want)return;
   if(busy||benchRunning){langSel.SelectedIndex=L.En?1:0;return;}
   settings.Language=want;SaveSettings();
   ApplyLanguage(want=="en");
  }
  internal void ApplyLanguage(bool en){
   bool keepLangFocus=langSel.Focused;
   L.En=en;
   if(!string.IsNullOrWhiteSpace(lastInstruction))lastInstruction=Recovery.BuildInstruction(ReadRecoveryJournal())??lastInstruction;
   SuspendLayout();
   try{
    SwapTexts(this,en);settingsTip.SetToolTip(tgFailover,L.T("Только предложение, без переключения"));settingsTip.SetToolTip(tgGuard,L.T("Блокировать соединения Claude Desktop/CLI в брандмауэре, если соединение небезопасно или без моста не проверено (приложение не закрывается)"));settingsTip.SetToolTip(tgAutoUpdate,L.T("Не чаще раза в 24 часа на GitHub"));settingsTip.SetToolTip(tgGeo,GeoTip);tgGeo.Text=L.En?"Block Claude on a bad location":"Блокировать Claude при плохой локации";RefreshLocationRow();profileCaption.Text=L.En?"DNS profile":"DNS-профиль";scopeCaption.Text=ScopeNote;scopeSel.AccessibleDescription=ScopeNote;
    BuildProfiles();int pi=profiles.FindIndex(x=>x.SelectionId==settings.Profile);profileSelect.SetSelectedSilently(pi<0?0:pi);
    scopeSel.Items=ScopeItems();
    nav.AccessibleName=L.T(NavBar.Labels[nav.Selected]);
    scopeSel.Tips=ScopeTips();
    if(titleFn!=null)statusLabel.Text=titleFn();
    if(benchFn!=null)benchStatus.Text=benchFn();
    RelabelInfoPage();RelabelLogsPanel();
    UpdateDetailsText();UpdateButtons();UpdateAutostartNote();UpdateBrowserRow();RelabelPatchPage();
    LayoutSettings();FitServiceViewport();
    if(lastBench!=null)ApplyBenchResults(lastBench);
    if(trayOpen!=null){trayOpen.Text=L.T("Открыть окно");trayFix.Text=L.T("Починить мост");trayExit.Text=L.T("Выход");}
    if(detailsPanel!=null&&detailsPanel.Visible)ShowDetails(detailsProfile,detailsExtra);
    if(browserPanel!=null&&browserPanel.Visible)RelabelBrowserPanel();
   }finally{ResumeLayout(true);}
   if(keepLangFocus&&langSel.CanFocus)langSel.Focus();
   Invalidate(true);
  }
  static void SwapTexts(Control root,bool en){
   foreach(Control c in root.Controls){
    switch(c){
     case PillButton b:b.Text=L.Swap(b.Text,en);break;
     case ToggleRow t:t.Text=L.Swap(t.Text,en);t.Subtitle=L.Swap(t.Subtitle,en);break;
     case LinkRow r:r.Text=L.Swap(r.Text,en);r.Subtitle=L.Swap(r.Subtitle,en);break;
     case Segmented s:s.Items=s.Items.Select(x=>L.Swap(x,en)).ToArray();s.Tips=s.Tips.Select(x=>L.Swap(x,en)).ToArray();break;
     case ServicePicker:break;   // the picker is relabelled by ApplyLanguage (the browser's own name stays)
     case Label l:l.Text=L.Swap(l.Text,en);break;
    }
    if(c.HasChildren)SwapTexts(c,en);
   }
  }
  string AutostartExe=>!string.IsNullOrWhiteSpace(settings.AutostartPath)&&File.Exists(settings.AutostartPath)?settings.AutostartPath:Environment.ProcessPath;
  partial void PickAutostartFileForTests(ref bool handled,ref string path);
  void ChooseAutostartFile(){
   bool handled=false;string path=null;PickAutostartFileForTests(ref handled,ref path);
   if(!handled){
    using var dlg=new OpenFileDialog{Title=L.T("Файл автозапуска"),Filter=L.T("Программа")+" (*.exe)|*.exe",CheckFileExists=true,RestoreDirectory=true};
    try{var cur=AutostartHelper.CurrentTarget()??AutostartExe;dlg.InitialDirectory=Path.GetDirectoryName(cur);dlg.FileName=Path.GetFileName(cur);}catch{}
    if(dlg.ShowDialog(this)!=DialogResult.OK)return;
    path=dlg.FileName;
   }
   if(string.IsNullOrWhiteSpace(path)||!File.Exists(path))return;
   if(!AutostartHelper.SetEnabled(true,path)){Tell(L.T("Не удалось обновить запись автозапуска в реестре."));return;}
   settings.AutostartPath=AutostartHelper.SamePath(path,Environment.ProcessPath??"")?"":path;
   if(!string.IsNullOrEmpty(settings.PreviousCopy)&&AutostartHelper.SamePath(settings.PreviousCopy,path))settings.PreviousCopy="";
   SaveSettings();Log("Автозапуск: "+path);
   autostartUpdating=true;tgAutostart.Checked=true;autostartUpdating=false;
   UpdateAutostartNote();
  }
  bool dualAutostartWarned;
  void UpdateAutostartNote(){
   string target=AutostartHelper.CurrentTarget();
   autostartRow.Subtitle=target==null||!windowSession.Interactive?L.T("Не задан: нажмите, чтобы выбрать .exe"):target;
   bool elevatedActive=elevatedInfo!=null&&(elevatedInfo.State==ElevatedStartupState.On||elevatedInfo.State==ElevatedStartupState.Stale);
   bool dual=elevatedActive&&target!=null;
   bool other=target!=null&&!AutostartHelper.SamePath(target,AutostartExe??"");
   tgAutostart.Subtitle=(dual||other)?L.T("Требуется восстановление"):"";
   tgAutostart.SubtitleColor=(dual||other)?Theme.Amber:Theme.Muted;
   if(settingsTip!=null){
    settingsTip.SetToolTip(tgAutostart,dual?L.T("Найдена лишняя запись автозапуска (Run) при задаче администратора"):other?L.T("Запись автозапуска указывает на другую программу или недоступна. Нажмите, чтобы обновить запись на текущую копию AGDNS."):"");
   }
   if(dual&&!dualAutostartWarned){dualAutostartWarned=true;Log("Внимание: обнаружены одновременно запись Run ("+target+") и задача планировщика администратора.");}
   else if(!dual)dualAutostartWarned=false;
   tgQuiet.Enabled=!busy&&!elevatedBusy&&tgAutostart.Checked;
   if(!string.IsNullOrEmpty(settings.PreviousCopy)&&(!File.Exists(settings.PreviousCopy)||AutostartHelper.SamePath(settings.PreviousCopy,Environment.ProcessPath??""))){settings.PreviousCopy="";SaveSettings();}
   prevCopy.Visible=false;prevDelete.Visible=false;tgAutostart.Divider=false;
   LayoutSettings();
  }
  void LayoutSettings(){
   if(settingsCardA==null||settingsLayingOut)return;
   settingsLayingOut=true;
   try{
    var page=pages[TabSettings];
    int savedY=-page.AutoScrollPosition.Y;
    if(page.AutoScrollMinSize!=Size.Empty)page.AutoScrollMinSize=Size.Empty;
    int need=LayoutSettingsCore();
    if(need>page.ClientSize.Height){
     page.AutoScrollMinSize=new Size(0,need);
     if(savedY>0)page.AutoScrollPosition=new Point(0,savedY);
     LayoutSettingsCore();
    }
   }finally{settingsLayingOut=false;}
  }
  int LayoutSettingsCore(){
   float s=LayoutScale;int R(int v)=>(int)Math.Round(v*s);
   var page=pages[TabSettings];
   int availW=Math.Max(R(220),page.ClientSize.Width),margin=R(20);
   int iwPx=Math.Max(1,availW-2*margin);
   int scroll=page.AutoScrollPosition.Y;
   int RowH(Control row,string title,string sub,int textAvailW){
    int baseH=R(31);
    if(string.IsNullOrEmpty(sub))return baseH;
    using var sf=Theme.PaintFont(8.25f,s);
    int titleH=TextRenderer.MeasureText(string.IsNullOrEmpty(title)?"Ag":title,row.Font,Size.Empty,TextFormatFlags.SingleLine|TextFormatFlags.NoPadding).Height;
    int subH=TextRenderer.MeasureText(sub,sf,new Size(Math.Max(1,textAvailW),int.MaxValue),TextFormatFlags.WordBreak|TextFormatFlags.NoPadding).Height;
    return Math.Max(R(36),titleH+subH+R(6));
   }

   int yA=R(4);
   var capA=settingsCardA.Controls.OfType<Label>().FirstOrDefault();
   if(capA!=null)capA.Bounds=new Rectangle(0,yA,iwPx,R(16));
   yA+=R(20);
   int togTextW=Math.Max(1,iwPx-R(72));
   int hAuto=RowH(tgAutostart,tgAutostart.Text,tgAutostart.Subtitle,togTextW);
   tgAutostart.Bounds=new Rectangle(0,yA,iwPx,hAuto);yA+=hAuto;
   int hElev=RowH(tgElevated,tgElevated.Text,tgElevated.Subtitle,togTextW);
   tgElevated.Bounds=new Rectangle(0,yA,iwPx,hElev);yA+=hElev;
   int hQuiet=RowH(tgQuiet,tgQuiet.Text,tgQuiet.Subtitle,togTextW);
   tgQuiet.Bounds=new Rectangle(0,yA,iwPx,hQuiet);yA+=hQuiet;
   int hTray=RowH(tgCloseTray,tgCloseTray.Text,tgCloseTray.Subtitle,togTextW);
   tgCloseTray.Bounds=new Rectangle(0,yA,iwPx,hTray);yA+=hTray;
   int hNotify=RowH(tgNotify,tgNotify.Text,tgNotify.Subtitle,togTextW);
   tgNotify.Bounds=new Rectangle(0,yA,iwPx,hNotify);yA+=hNotify;
   int cardAH=yA+R(4);
   settingsCardA.Bounds=new Rectangle(margin,R(4)+scroll,iwPx,cardAH);

   int yB=R(4);
   var capB=settingsCardB.Controls.OfType<Label>().FirstOrDefault();
   if(capB!=null)capB.Bounds=new Rectangle(0,yB,iwPx,R(16));
   yB+=R(20);
   int langW=Math.Min(R(142),Math.Max(R(110),iwPx/2));
   int langRowW=Math.Max(1,iwPx-langW-R(8));
   int hLang=Math.Max(R(31),RowH(langRow,langRow.Text,langRow.Subtitle,langRowW-R(26)));
   langRow.Bounds=new Rectangle(0,yB,langRowW,hLang);
   langSel.Bounds=new Rectangle(iwPx-langW,yB+(hLang-R(26))/2,langW,R(26));
   yB+=hLang;
   int hBrowser=R(31);
   browserRow.Bounds=new Rectangle(0,yB,iwPx,hBrowser);yB+=hBrowser;
   int hFail=RowH(tgFailover,tgFailover.Text,tgFailover.Subtitle,togTextW);
   tgFailover.Bounds=new Rectangle(0,yB,iwPx,hFail);yB+=hFail;
   int hGuard=RowH(tgGuard,tgGuard.Text,tgGuard.Subtitle,togTextW);
   tgGuard.Bounds=new Rectangle(0,yB,iwPx,hGuard);yB+=hGuard;
   int hGeo=RowH(tgGeo,tgGeo.Text,tgGeo.Subtitle,togTextW);
   tgGeo.Bounds=new Rectangle(0,yB,iwPx,hGeo);yB+=hGeo;
   int hGeoRow=Math.Max(R(31),RowH(geoRow,geoRow.Text,geoRow.Subtitle,togTextW));
   geoRow.Bounds=new Rectangle(0,yB,iwPx,hGeoRow);yB+=hGeoRow;
   int hUpd=RowH(tgAutoUpdate,tgAutoUpdate.Text,tgAutoUpdate.Subtitle,togTextW);
   tgAutoUpdate.Bounds=new Rectangle(0,yB,iwPx,hUpd);yB+=hUpd;
   int hReset=R(31);
   resetSettingsRow.Bounds=new Rectangle(0,yB,iwPx,hReset);yB+=hReset;
   int cardBH=yB+R(4);
   settingsCardB.Bounds=new Rectangle(margin,R(4)+cardAH+R(10)+scroll,iwPx,cardBH);

   return settingsCardB.Bottom-scroll+R(6);
  }
  async Task OnGuardToggledAsync(){
   if(guardUpdating||IsDisposed)return;
   bool want=tgGuard.Checked;
   settings.GuardClaude=want;
   Program.KillSwitchEnabled=want;
   SaveSettings();
   if(!windowSession.Interactive)return;
   if(want){
    if(!IsBridgeSafeForClaude){
     EnforceClaudeGuard(forceClose:true);
     if(!busy&&!killSwitchActive&&guardPending==null){
      guardPending="add";tgGuard.Enabled=false;RefreshExitLagHome();
      try{
       var res=await Program.Elevate("killswitch-on",cancellationToken:lifeCts.Token);
       if(!IsDisposed&&res.Code==0){killSwitchActive=true;Log(L.En?"Firewall kill-switch on for Claude.":"Kill-Switch брандмауэра включён для Claude.");}
      }catch{}
      finally{guardPending=null;if(!IsDisposed)tgGuard.Enabled=true;}
     }
    }
   }else{
    if(!busy&&guardPending==null){
     guardPending="remove";tgGuard.Enabled=false;RefreshExitLagHome();
     try{
      var res=await Program.Elevate("killswitch-off",cancellationToken:lifeCts.Token);
      if(!IsDisposed&&res.Code==0){killSwitchActive=false;Log(L.En?"Firewall kill-switch off.":"Kill-Switch брандмауэра отключён.");}
     }catch{}
     finally{guardPending=null;if(!IsDisposed)tgGuard.Enabled=true;}
    }
   }
   if(IsDisposed)return;
   RefreshExitLagHome();
   RefreshAppDetail();
  }
  string GeoTip=>L.En
   ?"Before Claude may run, asks Anthropic's own edge (claude.ai / api.anthropic.com) which IP and country it sees through the bridge. Blocked country, local/private IP, Tor, split paths, your real IP leaking, or an API 403: Claude's connections are blocked in the Firewall (the app stays open). A check that cannot run does not block."
   :"Перед запуском Claude спрашивает у самого Anthropic (claude.ai / api.anthropic.com), какой IP и страну он видит через мост. Запрещённая страна, локальный IP, Tor, расщеплённый путь, утечка реального IP или ответ 403 — соединения Claude блокируются в брандмауэре (приложение не закрывается). Если проверить не удалось, Claude не блокируется.";
  internal void RefreshLocationRow(){
   if(geoRow==null||geoRow.IsDisposed)return;
   var set=ClaudeLocationGuard.NormalizeCountries(settings.BlockedCountries);
   geoRow.Text=(L.En?"Blocked: Anthropic's ":"Запрещено: по списку Anthropic ")+ClaudeLocationGuard.AnthropicUnsupported.Length+(set.Count>0?(L.En?" + your ":" + ваши ")+set.Count:"")+(L.En?" (click to edit / recheck)":" (нажмите: изменить / перепроверить)");
   var v=locationVerdict;
   geoRow.Subtitle=!settings.GuardLocation?(L.En?"Location guard is off":"Защита местоположения выключена")
    :v==null?(L.En?"Checking what Anthropic sees…":"Проверяю, что видит Anthropic…")
    :(v.Safe?"✓ ":"✕ ")+v.Summary;
   if(settings.GuardLocation&&locationMon.RecentIncident is GuardIncident gi)
    geoRow.Subtitle+="\n"+(gi.Protected?"⚠ ":"⚠⚠ ")+gi.Local.ToString("HH:mm")+" — "+gi.Reason+" "+(gi.Protected?(L.En?"Claude was blocked.":"Claude был заблокирован."):(L.En?"Claude was NOT blocked (admin prompt declined or pending).":"Claude НЕ был заблокирован (запрос администратора отклонён или ожидает)."));
  }
  void EditBlockedCountries(){
   using var f=new Form{Text=L.En?"Blocked countries (ISO codes)":"Запрещённые страны (ISO-коды)",FormBorderStyle=FormBorderStyle.FixedDialog,StartPosition=FormStartPosition.CenterParent,MinimizeBox=false,MaximizeBox=false,ClientSize=new Size(420,230),BackColor=Theme.Bg,ForeColor=Theme.Text,Font=Theme.FontBody()};
   var hint=new Label{Text=L.En?"Your EXTRA blocked countries (two-letter codes, commas). Anthropic's unsupported list ("+string.Join(", ",ClaudeLocationGuard.AnthropicUnsupported)+") is always blocked.":"ВАШИ дополнительные запрещённые страны (коды через запятую). Неподдерживаемые Anthropic ("+string.Join(", ",ClaudeLocationGuard.AnthropicUnsupported)+") блокируются всегда.",Bounds=new Rectangle(12,10,396,36),ForeColor=Theme.Muted};
   var box=new TextBox{Multiline=true,Bounds=new Rectangle(12,50,396,120),Text=string.Join(", ",ClaudeLocationGuard.NormalizeCountries(settings.BlockedCountries).OrderBy(x=>x)),ScrollBars=ScrollBars.Vertical,BackColor=Theme.Raised,ForeColor=Theme.Text,BorderStyle=BorderStyle.FixedSingle};
   var reset=new Button{Text=L.En?"Clear":"Очистить",Bounds=new Rectangle(12,184,100,30),FlatStyle=FlatStyle.Flat};
   var recheck=new Button{Text=L.En?"Recheck now":"Перепроверить",Bounds=new Rectangle(118,184,108,30),FlatStyle=FlatStyle.Flat};
   recheck.Click+=(_,__)=>{f.DialogResult=DialogResult.Retry;f.Close();};
   var ok=new Button{Text="OK",DialogResult=DialogResult.OK,Bounds=new Rectangle(232,184,84,30),FlatStyle=FlatStyle.Flat};
   var cancel=new Button{Text=L.En?"Cancel":"Отмена",DialogResult=DialogResult.Cancel,Bounds=new Rectangle(324,184,84,30),FlatStyle=FlatStyle.Flat};
   reset.Click+=(_,__)=>box.Text="";
   f.Controls.AddRange(new Control[]{hint,box,reset,recheck,ok,cancel});f.AcceptButton=ok;f.CancelButton=cancel;
   var dr=f.ShowDialog(this);
   if(dr==DialogResult.Retry){locationMon.Invalidate();_=CheckClaudeLocationAsync(true);RefreshLocationRow();return;}
   if(dr!=DialogResult.OK)return;
   settings.BlockedCountries=ClaudeLocationGuard.NormalizeCountries(new[]{box.Text}).OrderBy(x=>x).ToList();
   SaveSettings();
   locationMon.Reset();
   _=CheckClaudeLocationAsync(true);
   RefreshLocationRow();
  }
  internal async Task ToggleAnthropicBlockRuleAsync(){
   if(busy||IsDisposed||guardPending!=null)return;
   bool next=!(killSwitchActive||settings.GuardClaude);
   guardUpdating=true;try{tgGuard.Checked=next;}finally{guardUpdating=false;}
   settings.GuardClaude=next;Program.KillSwitchEnabled=next;SaveSettings();
   if(!windowSession.Interactive)return;
   guardPending=next?"add":"remove";tgGuard.Enabled=false;RefreshExitLagHome();
   try{
    var res=await Program.Elevate(next?"killswitch-on":"killswitch-off",cancellationToken:lifeCts.Token);
    if(!IsDisposed&&res.Code==0){killSwitchActive=next;Log(next?(L.En?"Anthropic block rule added (Firewall + Guard).":"Правило блокировки Anthropic добавлено (брандмауэр + защита)."):(L.En?"Anthropic block rule removed.":"Правило блокировки Anthropic удалено."));}
   }catch{}
   finally{guardPending=null;if(!IsDisposed)tgGuard.Enabled=true;}
   if(!IsDisposed){RefreshExitLagHome();RefreshAppDetail();}
  }
  partial void ConfirmPreviousCopyForTests(string path,ref bool? decision);
  bool ConfirmPreviousCopy(string path){
   bool? decision=null;ConfirmPreviousCopyForTests(path,ref decision);
   return decision??(MessageBox.Show(this,L.T("Удалить файл прежней копии?\n")+path+L.T("\n\nУдалится только этот файл программы, больше ничего."),L.T("Прежняя копия"),MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes);
  }
  partial void NoticeForTests(string text,ref bool handled);
  void Tell(string text){bool handled=false;NoticeForTests(text,ref handled);if(!handled)MessageBox.Show(this,text,Text,MessageBoxButtons.OK,MessageBoxIcon.Information);}
  partial void RunningProbeForTests(ref Func<string,bool> probe);
  partial void InitializeElevatedBackendForTests();
  partial void OverrideElevatedBackendForTests(ref IElevatedStartupBackend backend);
  IElevatedStartupBackend StartupBackend{get{var backend=elevatedBackend;OverrideElevatedBackendForTests(ref backend);return backend;}}
  bool ElevatedUiAvailable=>!IsDisposed&&!Disposing&&!exiting;
  bool ElevatedUiCurrent(int revision)=>ElevatedUiAvailable&&revision==elevatedRevision;
  static bool UnderInstallDir(string path){try{return path!=null&&Path.GetFullPath(path).StartsWith(Path.GetFullPath(ElevatedStartup.InstallDir)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);}catch{return false;}}
  internal static string ElevatedMessage(int code)=>code switch{
   ElevatedStartup.Cancelled=>L.T("Операция автозапуска отменена."),
   StartupProtocol.Pending=>L.T("Предыдущая операция автозапуска ещё не завершена. Повторный запуск временно запрещён."),
   StartupProtocol.Unconfirmed=>L.T("Результат операции автозапуска не подтверждён. Повторный запуск запрещён до подтверждения завершения."),
   StartupProtocol.Expired=>L.T("Срок подтверждения операции автозапуска истёк."),
   ElevatedStartup.AccountMismatch=>L.T("Подтвердите запрос Windows от той же учётной записи, под которой открыта программа."),
   ElevatedStartup.CopyFailed=>L.T("Не удалось подготовить защищённую копию программы (возможно, она запущена): закройте её и повторите."),
   ElevatedStartup.UnsafeFolder=>L.T("Папка защищённой копии доступна обычным пользователям: задача не создана."),
   ElevatedStartup.TaskFailed or ElevatedStartup.VerifyFailed=>L.T("Не удалось подтвердить изменение задачи входа. Проверьте текущее состояние автозапуска."),
   _=>L.T("Не удалось изменить автозапуск с правами администратора.")};
  Task elevatedQueryTask;
  void RefreshElevatedStartup(){if(StartupBackend!=null)elevatedQueryTask=RefreshElevatedStartupAsync();}
  async Task RefreshElevatedStartupAsync(){
   var backend=StartupBackend;if(backend==null||elevatedBusy||!ElevatedUiAvailable)return;int revision=++elevatedRevision;
   try{var info=await backend.QueryAsync(default);if(ElevatedUiCurrent(revision)&&!elevatedBusy)ApplyElevatedInfo(info);}catch{if(ElevatedUiCurrent(revision)&&!elevatedBusy)ApplyElevatedInfo(new ElevatedStartupInfo(ElevatedStartupState.Unknown,null,"QUERY_FAILED"));}
  }
  internal void ApplyElevatedInfo(ElevatedStartupInfo info){
   elevatedInfo=info;elevatedUpdating=true;
   try{
    tgElevated.Checked=info.State==ElevatedStartupState.On;
    tgElevated.Subtitle=info.State switch{
     ElevatedStartupState.Stale=>L.T("Копия устарела: включите, чтобы обновить"),
     ElevatedStartupState.Unknown=>L.T("Не удалось проверить задачу"),
     _=>""};
    tgElevated.SubtitleColor=info.State==ElevatedStartupState.Stale||info.State==ElevatedStartupState.Unknown?Theme.Amber:Theme.Muted;
    if(info.State==ElevatedStartupState.On||info.State==ElevatedStartupState.Stale){autostartUpdating=true;try{tgAutostart.Checked=true;}finally{autostartUpdating=false;}}
   }finally{elevatedUpdating=false;}
   tgQuiet.Enabled=!busy&&!elevatedBusy&&tgAutostart.Checked;
   UpdateAutostartNote();
  }
  void OnElevatedToggled(){
   if(elevatedUpdating||!ElevatedUiAvailable)return;
   if(StartupBackend==null||busy||elevatedBusy){elevatedUpdating=true;try{tgElevated.Checked=elevatedInfo?.State==ElevatedStartupState.On;}finally{elevatedUpdating=false;}return;}
   _=SwitchElevatedAsync(tgElevated.Checked,false);
  }
  internal async Task SwitchElevatedAsync(bool want,bool fromAutostartOff){
   var backend=StartupBackend;if(backend==null||elevatedBusy||!ElevatedUiAvailable)return;
   int revision=++elevatedRevision;elevatedBusy=true;
   try{
    tgElevated.Subtitle=L.T("Требуется подтверждение прав администратора (UAC)");
    tgElevated.SubtitleColor=Theme.Muted;
    LayoutSettings();
    UpdateButtons();int code;
    try{code=backend is IStartupChangeBackend protocol?await protocol.ChangeAsync(want,fromAutostartOff,default):want?await backend.EnableAsync(default):await backend.DisableAsync(default);}catch(Exception ex){if(ElevatedUiAvailable)Log("Автозапуск с правами администратора: "+ex.GetType().Name);code=ElevatedStartup.Failed;}
    if(code==ElevatedStartup.Ok){
     if(want){if(backend is not IStartupChangeBackend)AutostartHelper.SetEnabled(false);if(ElevatedUiAvailable)Log("Автозапуск с правами администратора включён (защищённая копия)");}   // the task replaces the plain entry: both would start two copies
     else if(fromAutostartOff){if(backend is not IStartupChangeBackend)AutostartHelper.SetEnabled(false);if(ElevatedUiAvailable)Log("Автозапуск выключен (задача удалена)");}
     else if(!UnderInstallDir(Environment.ProcessPath)){if(backend is not IStartupChangeBackend)AutostartHelper.EnableForCurrent(Environment.ProcessPath,out _);if(ElevatedUiAvailable)Log("Задача администратора удалена; обычный автозапуск восстановлен");}
     else if(ElevatedUiAvailable)Log("Задача администратора удалена");
    }else{
     if(ElevatedUiAvailable){Log("Изменение автозапуска с правами администратора не подтверждено, код "+code);Tell(ElevatedMessage(code));}
    }
    if(!ElevatedUiCurrent(revision))return;
    try{var info=await backend.QueryAsync(default);if(ElevatedUiCurrent(revision))ApplyElevatedInfo(info);}catch{if(ElevatedUiCurrent(revision))ApplyElevatedInfo(new ElevatedStartupInfo(ElevatedStartupState.Unknown,null,"QUERY_FAILED"));}
    if(!ElevatedUiCurrent(revision))return;
    if(code!=ElevatedStartup.Ok&&(code==ElevatedStartup.Cancelled||code==ElevatedStartup.AccountMismatch||code==ElevatedStartup.NotAdmin)&&elevatedInfo?.State==ElevatedStartupState.Off){
     tgElevated.Subtitle=L.T("Нужны права администратора (UAC)");tgElevated.SubtitleColor=Theme.Amber;LayoutSettings();
    }
    if(code==ElevatedStartup.Ok&&!want){autostartUpdating=true;try{tgAutostart.Checked=AutostartHelper.IsEnabled(AutostartExe);}finally{autostartUpdating=false;}}
    UpdateAutostartNote();
   }finally{elevatedBusy=false;if(ElevatedUiAvailable)UpdateButtons();}
  }
  async void OnAutostartToggled(){
   if(autostartUpdating)return;
   bool want=tgAutostart.Checked;
   if(windowSession.Interactive&&StartupBackend!=null&&elevatedInfo==null){
    var pending=elevatedQueryTask??RefreshElevatedStartupAsync();
    try{await pending;}catch{}
    if(!ElevatedUiAvailable||elevatedBusy)return;
    autostartUpdating=true;try{tgAutostart.Checked=want;}finally{autostartUpdating=false;}
   }
   if(!want&&elevatedInfo!=null&&(elevatedInfo.State==ElevatedStartupState.On||elevatedInfo.State==ElevatedStartupState.Stale)){_=SwitchElevatedAsync(false,true);return;}
   try{
    if(want){
     string exe=AutostartExe;
     if(!AutostartHelper.EnableForCurrent(exe,out string previous))throw new InvalidOperationException(L.T("Не удалось обновить запись автозапуска в реестре."));
     if(previous!=null){settings.PreviousCopy=previous;SaveSettings();Log("Автозапуск переведён на эту копию: "+exe+"; прежняя: "+previous);}
     else Log("Автозапуск включён: "+exe);
    }else{
     if(!AutostartHelper.SetEnabled(false))throw new InvalidOperationException(L.T("Не удалось обновить запись автозапуска в реестре."));
     Log("Автозапуск выключен");
    }
    UpdateAutostartNote();
   }catch(Exception ex){MessageBox.Show(this,L.T("Автозапуск не изменён: ")+ex.Message,Text);autostartUpdating=true;tgAutostart.Checked=!want;autostartUpdating=false;}
  }
  void OnDeletePreviousCopy(){
   string path=settings.PreviousCopy;if(string.IsNullOrEmpty(path))return;
   if(!ConfirmPreviousCopy(path))return;
   Func<string,bool> probe=null;RunningProbeForTests(ref probe);
   var r=AutostartHelper.RemovePreviousCopy(path,Environment.ProcessPath,probe);
   switch(r){
    case AutostartHelper.CopyRemoval.Removed:Log("Прежняя копия удалена: "+path);settings.PreviousCopy="";SaveSettings();break;
    case AutostartHelper.CopyRemoval.AlreadyGone:settings.PreviousCopy="";SaveSettings();break;
    case AutostartHelper.CopyRemoval.Running:Tell(L.T("Прежняя копия сейчас запущена. Закройте её и повторите."));break;
    case AutostartHelper.CopyRemoval.NotOurs:Tell(L.T("Это не файл этой программы: ничего не удалено."));settings.PreviousCopy="";SaveSettings();break;
    case AutostartHelper.CopyRemoval.ThisCopy:settings.PreviousCopy="";SaveSettings();break;
    default:Tell(L.T("Не удалось удалить файл: ")+path);break;
   }
   UpdateAutostartNote();
  }
  bool SaveSettings(bool retainForSession=true){
   bool ok=settings.Save();if(!ok&&!IsDisposed){string message=L.En?"Settings were not saved. Check folder access and retry.":"Настройки не сохранены. Проверьте доступ к папке и повторите.";
    if(retainForSession)message+=L.En?" Changes apply to this session only.":" Изменения действуют только в этом сеансе.";
    Log(message+" ("+settings.LastSaveError+")");
    if(windowSession.Interactive)MessageBox.Show(this,message,Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);
   }
   return ok;
  }
 }
}
