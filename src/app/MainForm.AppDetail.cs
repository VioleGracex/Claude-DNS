using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 public sealed partial class MainForm {
  RoundPanel appDetailPanel,appDetailProfileCard,appDetailRouteCard,appDetailActionCard;
  Label appDetailTitle,appDetailBadge,appDetailSub,appDetailDiscordResult,appDetailProfileCap;
  readonly PillSelect appDetailProfileSelect=new PillSelect();
  readonly PillButton appDetailBack=new PillButton(),appDetailReset=new PillButton(),appDetailApply=new PillButton(),appDetailLaunch=new PillButton(),appDetailTestAllBtn=new PillButton();
  readonly PillButton appDetailPatchBtn=new PillButton(),appDetailDryBtn=new PillButton(),appDetailRestoreBtn=new PillButton(),appDetailOpenPatcher=new PillButton(),appDetailTestDiscord=new PillButton(),appDetailAutoDetectPath=new PillButton(),appDetailAdjustPath=new PillButton(),appDetailResetPath=new PillButton();
  readonly RouteDiagramCanvas appRouteDiagram=new RouteDiagramCanvas();
  int appDetailIndex=-1;
  AppSettings.CustomAppEntry activeCustomApp;
  bool appDetailTestingDiscord,appDetailUpdatingProfile;

  sealed class RouteDiagramCanvas:Surface {
   public string LeftNode="Your PC",MidNode="AI DNS Bridge",MidSub="DoH + TLS",RightNode="Target App",PingText="— ms",StatusText="";
   public Color Tone=Theme.Muted;
   public RouteDiagramCanvas(){DoubleBuffered=true;}
   protected override void OnPaint(PaintEventArgs e){
    var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;float k=K;
    using(var bg=new SolidBrush(Theme.Field))using(var p=Theme.Round(new RectangleF(0,0,Width-1,Height-1),Theme.RadiusCtrl*k))using(var pen=new Pen(Theme.Line,k)){
     g.FillPath(bg,p);g.DrawPath(pen,p);
    }
    float padX=16*k,cy=Height/2f,boxH=54*k;
    float leftW=106*k,midW=Math.Min(230*k,Math.Max(150*k,Width*0.30f)),rightW=Math.Min(170*k,Math.Max(120*k,Width*0.22f));
    float totalW=Math.Max(1f,Width-2*padX);
    float gap=Math.Max(34*k,(totalW-leftW-midW-rightW)/2f);
    float x0=padX,x1=x0+leftW+gap,x2=x1+midW+gap;
    if(x2+rightW>Width-padX){
     float scale=Math.Max(0.5f,(totalW-72*k)/(leftW+midW+rightW));
     leftW*=scale;midW*=scale;rightW*=scale;gap=34*k;
     x1=x0+leftW+gap;x2=x1+midW+gap;
    }
    using(var lp=new Pen(Theme.Mix(Theme.Line,Tone,.55f),1.5f*k)){
     g.DrawLine(lp,x0+leftW,cy,x1,cy);
     g.DrawLine(lp,x1+midW,cy,x2,cy);
    }
    void DrawPill(float x,string txt){
     float pw=52*k;
     var pr=new RectangleF(x-pw/2f,cy-10*k,pw,20*k);
     using var pp=Theme.Round(pr,4*k);using var pb=new SolidBrush(Theme.Card);using var pen=new Pen(Theme.Line,k);
     g.FillPath(pb,pp);g.DrawPath(pen,pp);
     using var f=Theme.PaintFont(7.1f,k);
     TextRenderer.DrawText(g,txt,f,Rectangle.Round(pr),Tone==Theme.Muted?Theme.TextSub:Tone,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding|TextFormatFlags.SingleLine);
    }
    DrawPill((x0+leftW+x1)/2f,PingText);
    DrawPill((x1+midW+x2)/2f,StatusText);

    void DrawNode(RectangleF r,string title,string sub,Color border){
     using var np=Theme.Round(r,8*k);using var nb=new SolidBrush(Theme.Card);using var pen=new Pen(border,1.4f*k);
     g.FillPath(nb,np);g.DrawPath(pen,np);
     using var tf=Theme.PaintFont(8.3f,k,true);
     using var sf=Theme.PaintFont(7.1f,k,false);
     if(string.IsNullOrEmpty(sub)){
      TextRenderer.DrawText(g,title,tf,Rectangle.Round(r),Theme.Text,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine);
     }else{
      int pad=(int)Math.Round(6*k);
      int yTop=(int)Math.Round(r.Y+9*k);
      int lineH=(int)Math.Round(18*k);
      TextRenderer.DrawText(g,title,tf,new Rectangle((int)r.X+pad,yTop,(int)r.Width-pad*2,lineH),Theme.Text,TextFormatFlags.HorizontalCenter|TextFormatFlags.Top|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine|TextFormatFlags.NoPadding);
      TextRenderer.DrawText(g,sub,sf,new Rectangle((int)r.X+pad,yTop+lineH+2,(int)r.Width-pad*2,lineH),border==Theme.Line?Theme.Muted:border,TextFormatFlags.HorizontalCenter|TextFormatFlags.Top|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine|TextFormatFlags.NoPadding);
     }
    }
    DrawNode(new RectangleF(x0,cy-boxH/2f,leftW,boxH),LeftNode,"Windows",Theme.Line);
    DrawNode(new RectangleF(x1,cy-boxH/2f,midW,boxH),MidNode,MidSub,Tone==Theme.Muted?Theme.Line:Tone);
    string rightSub=Tone==Theme.Green?(L.En?"Ready":"Готов"):Tone==Theme.StatusInfo?(L.En?"Active":"Активен"):Tone==Theme.Amber?(L.En?"Pending":"Ждёт"):Tone==Theme.Red?(L.En?"Blocked":"Сбой"):(L.En?"Off":"Выкл");
    DrawNode(new RectangleF(x2,cy-boxH/2f,rightW,boxH),RightNode,rightSub,Tone==Theme.Muted?Theme.Line:Tone);
   }
  }

  void BuildAppDetail(){
   int pw=W-NavW-28,ph=PageBottom-20;
   appDetailPanel=new RoundPanel{Visible=false,Fill=Theme.Card,Border=Theme.Divider,Radius=Theme.SurfaceRadius,Bounds=new Rectangle(NavW+14,ChromeH+10,pw,ph)};
   Controls.Add(appDetailPanel);

   Btn(appDetailPanel,appDetailBack,"←",new Rectangle(14,12,34,30),Theme.Raised,CloseAppDetail);
   appDetailTitle=MakeLabel("",Theme.Text,Theme.F(11.5f,true),new Rectangle(56,10,240,22));appDetailPanel.Controls.Add(appDetailTitle);
   appDetailBadge=MakeLabel("",Theme.Green,Theme.F(8.2f,true),new Rectangle(56,32,280,18));appDetailPanel.Controls.Add(appDetailBadge);

   BtnAsync(appDetailPanel,appDetailReset,L.En?"Reset":"Сбросить",new Rectangle(pw-290,12,82,30),Theme.Raised,async()=>{await ResetAppDetailAsync();});
   BtnAsync(appDetailPanel,appDetailApply,L.En?"Apply routes":"Применить",new Rectangle(pw-200,12,98,30),Theme.Accent,async()=>{await ApplyAppDetailRoutesAsync();});
   Btn(appDetailPanel,appDetailLaunch,L.En?"Launch":"Запустить",new Rectangle(pw-96,12,82,30),Theme.GreenSolid,LaunchSelectedDetailApp);
   appDetailApply.ForeColor=Theme.ActionOn;appDetailLaunch.ForeColor=Theme.ActionOn;

   appDetailProfileCard=new RoundPanel{Fill=Theme.Field,Border=Theme.Divider,Radius=Theme.RadiusCtrl,Bounds=new Rectangle(14,56,pw-28,50)};
   appDetailPanel.Controls.Add(appDetailProfileCard);
   appDetailProfileCap=MakeLabel(L.En?"DNS Profile":"DNS-профиль",Theme.Muted,Theme.FontSupport(),new Rectangle(14,15,96,20));
   appDetailProfileCard.Controls.Add(appDetailProfileCap);
   appDetailProfileSelect.Font=Theme.FontBody();
   appDetailProfileSelect.Bounds=new Rectangle(116,8,Math.Max(180,pw-278),34);
   appDetailProfileSelect.Detail=AppDetailPingDetail;
   appDetailProfileSelect.IsReserve=i=>i>0&&i-1<profiles.Count&&profiles[i-1].Reserve;
   appDetailProfileSelect.DropDownOpening+=(_,__)=>{_=MeasureProfilesAsync(false);};
   appDetailProfileSelect.ReserveExpandedChanged+=(_,__)=>{_=MeasureProfilesAsync(false);};
   appDetailProfileSelect.SelectedIndexChanged+=(_,__)=>OnAppDetailProfileChanged();
   appDetailProfileCard.Controls.Add(appDetailProfileSelect);
   BtnAsync(appDetailProfileCard,appDetailTestAllBtn,L.En?"Test All":"Проверить все",new Rectangle(pw-152,9,110,32),Theme.Raised,async()=>{_=MeasureProfilesAsync(true);nav.Selected=TabBench;await Task.CompletedTask;});

   appDetailRouteCard=new RoundPanel{Fill=Theme.Field,Border=Theme.Divider,Radius=Theme.RadiusCtrl,Bounds=new Rectangle(14,116,pw-28,138)};
   appDetailPanel.Controls.Add(appDetailRouteCard);
   var diagCap=MakeLabel(L.En?"ROUTE DIAGRAM":"СХЕМА МАРШРУТА",Theme.Muted,Theme.FontMeta(),new Rectangle(14,8,220,16));
   appDetailRouteCard.Controls.Add(diagCap);
   appRouteDiagram.Bounds=new Rectangle(14,28,pw-56,98);
   appDetailRouteCard.Controls.Add(appRouteDiagram);

   appDetailActionCard=new RoundPanel{Fill=Theme.Field,Border=Theme.Divider,Radius=Theme.RadiusCtrl,Bounds=new Rectangle(14,264,pw-28,Math.Max(180,ph-278))};
   appDetailPanel.Controls.Add(appDetailActionCard);
   appDetailSub=MakeLabel("",Theme.TextSub,Theme.FontBody(),new Rectangle(14,12,pw-56,54));
   appDetailActionCard.Controls.Add(appDetailSub);

   BtnAsync(appDetailActionCard,appDetailPatchBtn,L.T("Применить патч"),new Rectangle(14,74,140,32),Theme.Accent,async()=>{await ApplyPatchFromDetailAsync();});
   BtnAsync(appDetailActionCard,appDetailDryBtn,L.T("Анализ"),new Rectangle(162,74,96,32),Theme.Raised,async()=>{await DryRunFromDetailAsync();});
   BtnAsync(appDetailActionCard,appDetailRestoreBtn,L.T("Восстановить оригинал"),new Rectangle(266,74,146,32),Theme.Raised,async()=>{await RestoreFromDetailAsync();});
   Btn(appDetailActionCard,appDetailOpenPatcher,L.En?"Open Patcher":"Открыть патчер",new Rectangle(420,74,120,32),Theme.Raised,()=>{if(appDetailIndex==2){CloseAppDetail();ShowBrowserPanel(false);}else{CloseAppDetail();nav.Selected=TabPatch;}});
   Btn(appDetailActionCard,appDetailAutoDetectPath,L.En?"Auto-detect Path":"Найти путь",new Rectangle(14,114,132,32),Theme.Raised,AutoDetectAppDetailPath);
   Btn(appDetailActionCard,appDetailAdjustPath,L.En?"Adjust Path":"Указать путь",new Rectangle(154,114,120,32),Theme.Raised,AdjustAppDetailPath);
   Btn(appDetailActionCard,appDetailResetPath,L.En?"Reset Path":"Сбросить путь",new Rectangle(142,114,110,32),Theme.Raised,ResetAppDetailPath);
   BtnAsync(appDetailActionCard,appDetailTestDiscord,L.En?"Test Discord":"Проверить Discord",new Rectangle(14,74,150,32),Theme.Accent,async()=>{await TestDiscordFromDetailAsync();});
   appDetailPatchBtn.ForeColor=Theme.ActionOn;appDetailTestDiscord.ForeColor=Theme.ActionOn;
   appDetailDiscordResult=MakeLabel("",Theme.Muted,Theme.FontSupport(),new Rectangle(14,154,pw-56,48));
   appDetailActionCard.Controls.Add(appDetailDiscordResult);
  }

  void LayoutAppDetail(){
   if(appDetailPanel==null||!appDetailPanel.Visible)return;
   float s=LayoutScale;int R(int v)=>(int)Math.Round(v*s);
   int pw=appDetailPanel.ClientSize.Width,ph=appDetailPanel.ClientSize.Height;
   appDetailBack.SetBounds(R(14),R(12),R(34),R(30));

   int rx=pw-R(14);
   foreach(var b in new[]{appDetailLaunch,appDetailApply,appDetailReset}){
    if(!b.Visible)continue;
    int bw=Math.Max(R(78),b.PreferredWidth()+R(14));
    rx-=bw;
    b.SetBounds(rx,R(12),bw,R(30));
    rx-=R(8);
   }
   int titleW=Math.Max(R(120),rx-R(56));
   appDetailTitle.SetBounds(R(56),R(10),titleW,R(22));
   appDetailBadge.SetBounds(R(56),R(32),titleW,R(18));

   int cardW=Math.Max(R(260),pw-R(28));
   appDetailProfileCard.SetBounds(R(14),R(56),cardW,R(50));
   appDetailProfileCap.SetBounds(R(14),R(15),R(96),R(20));
   int testW=R(112);
   appDetailTestAllBtn.SetBounds(cardW-testW-R(12),R(9),testW,R(32));
   appDetailProfileSelect.SetBounds(R(116),R(8),Math.Max(R(140),cardW-R(136)-testW),R(34));

   appDetailRouteCard.SetBounds(R(14),R(114),cardW,R(138));
   appRouteDiagram.SetBounds(R(14),R(28),Math.Max(R(200),cardW-R(28)),R(98));

   int actY=R(260),actH=Math.Max(R(170),ph-actY-R(14));
   appDetailActionCard.SetBounds(R(14),actY,cardW,actH);
   int innerW=Math.Max(R(180),cardW-R(28));
   appDetailSub.SetBounds(R(14),R(12),innerW,R(46));

   int bx=R(14),by=R(64),rowH=R(32),gap=R(8);
   foreach(var b in new[]{appDetailPatchBtn,appDetailDryBtn,appDetailRestoreBtn,appDetailOpenPatcher,appDetailTestDiscord,appDetailAutoDetectPath,appDetailAdjustPath,appDetailResetPath}){
    if(!b.Visible)continue;
    int bw=Math.Max(R(96),b.PreferredWidth()+R(12));
    if(bx+bw>cardW-R(14)&&bx>R(14)){bx=R(14);by+=rowH+gap;}
    b.SetBounds(bx,by,bw,rowH);
    bx+=bw+gap;
   }
   int resY=by+rowH+R(10);
   appDetailDiscordResult.SetBounds(R(14),resY,innerW,Math.Max(R(28),actH-resY-R(8)));
  }

  (string text,Color dot) AppDetailPingDetail(int i){
   if(i==0)return (L.En?"Auto":"Авто",Theme.Green);
   return PingDetail(i-1);
  }
  string AppKeyForDetail()=>activeCustomApp!=null?"custom:"+activeCustomApp.Id:appDetailIndex switch{0=>"antigravity",1=>"claude",2=>"browser",3=>"discord",_=>"antigravity"};

  void PopulateAppDetailProfiles(){
   appDetailUpdatingProfile=true;
   try{
    appDetailProfileSelect.Items.Clear();
    appDetailProfileSelect.Items.Add(L.En?"Auto (Best Ping & Stability)":"Авто (лучший пинг и стабильность)");
    foreach(var p in profiles)appDetailProfileSelect.Items.Add(p.Label);
    string key=AppKeyForDetail();
    settings.AppProfiles.TryGetValue(key,out string savedId);
    int idx=0;
    if(!string.IsNullOrWhiteSpace(savedId)&&savedId!="auto"){
     int hit=profiles.FindIndex(p=>p.SelectionId==savedId);
     if(hit>=0)idx=hit+1;
    }
    appDetailProfileSelect.SetSelectedSilently(idx);
   }finally{appDetailUpdatingProfile=false;}
  }

  void OnAppDetailProfileChanged(){
   if(appDetailUpdatingProfile||appDetailPanel==null||!appDetailPanel.Visible)return;
   string key=AppKeyForDetail();
   int sel=appDetailProfileSelect.SelectedIndex;
   settings.AppProfiles[key]=sel<=0?"auto":profiles[sel-1].SelectionId;
   SaveSettings();
   RefreshAppDetail();
  }

  ProfileItem ResolveBestAutoProfile(){
   ProfileItem best=null;long bestMs=long.MaxValue;
   lock(pings){
    foreach(var p in profiles){
     if(p.Retired||p.Reserve)continue;
     if(pings.TryGetValue(p.Template??"",out var sr)&&sr!=null&&sr.Ms>=0&&sr.Ms<bestMs){bestMs=sr.Ms;best=p;}
    }
   }
   return best??Current;
  }

  ProfileItem EffectiveProfileForAppDetail(){
   string key=AppKeyForDetail();
   if(settings.AppProfiles.TryGetValue(key,out string saved)&&!string.IsNullOrWhiteSpace(saved)&&saved!="auto"){
    var hit=profiles.FirstOrDefault(p=>p.SelectionId==saved);
    if(hit!=null)return hit;
   }
   return ResolveBestAutoProfile();
  }

  void OpenAppDetail(int index){
   if(index<0||index>=ServicePicker.Count||IsDisposed)return;
   activeCustomApp=null;
   appDetailIndex=index;
   if(detailsPanel!=null)detailsPanel.Visible=false;
   if(browserPanel!=null)browserPanel.Visible=false;
   PopulateAppDetailProfiles();
   RefreshAppDetail();
   _=MeasureProfilesAsync(false);
   appDetailPanel.Visible=true;appDetailPanel.BringToFront();
   FitServiceViewport();
   EnterOverlayFocus(appDetailBack);
  }

  void OpenCustomAppDetail(AppSettings.CustomAppEntry app){
   if(app==null||IsDisposed)return;
   activeCustomApp=app;
   appDetailIndex=-1;
   if(detailsPanel!=null)detailsPanel.Visible=false;
   if(browserPanel!=null)browserPanel.Visible=false;
   PopulateAppDetailProfiles();
   RefreshAppDetail();
   _=MeasureProfilesAsync(false);
   appDetailPanel.Visible=true;appDetailPanel.BringToFront();
   FitServiceViewport();
   EnterOverlayFocus(appDetailBack);
  }

  void CloseAppDetail(){
   if(appDetailPanel==null||!appDetailPanel.Visible)return;
   appDetailPanel.Visible=false;appDetailIndex=-1;activeCustomApp=null;LeaveOverlayFocus();
  }

  void RefreshAppDetail(){
   if(appDetailPanel==null||(appDetailIndex<0&&activeCustomApp==null))return;
   if(activeCustomApp!=null){
    appDetailTitle.Text=activeCustomApp.Name;
    Color cTone=isActive?(IsBridgeVerified?Theme.Green:Theme.StatusInfo):Theme.Muted;
    appDetailBadge.ForeColor=cTone;
    appDetailBadge.Text=isActive?(L.En?"Bridge Active · Custom App":"Мост активен · Своё приложение"):(L.En?"Bridge Off":"Мост отключён");
    var prof=EffectiveProfileForAppDetail();
    appRouteDiagram.Tone=cTone;
    appRouteDiagram.MidNode=prof.Name;
    appRouteDiagram.MidSub=WindowsCapabilities.NativeDohSupported?"DoH + TLS":"NRPT";
    appRouteDiagram.RightNode=activeCustomApp.Name;
    appRouteDiagram.PingText=speed!=null&&speed.Ms>=0?((int)speed.Ms)+" ms":"— ms";
    appRouteDiagram.StatusText=cTone==Theme.Green?(L.En?"Verified":"Проверен"):cTone==Theme.StatusInfo?(L.En?"Active":"Активен"):(L.En?"Off":"Выкл");
    appRouteDiagram.Invalidate();
    appDetailApply.Visible=!isActive;appDetailApply.Text=L.En?"Connect":"Подключить";appDetailApply.Enabled=!busy&&known;
    appDetailPatchBtn.Visible=appDetailDryBtn.Visible=appDetailRestoreBtn.Visible=appDetailOpenPatcher.Visible=appDetailTestDiscord.Visible=false;
    appDetailAdjustPath.Visible=true;appDetailResetPath.Visible=true;appDetailResetPath.Text=L.En?"Remove App":"Удалить";
    appDetailSub.Text=L.En?"Custom app launched with the active AI DNS bridge. Use Adjust Path to change the executable.":"Своё приложение для запуска с активным мостом AI DNS.";
    appDetailDiscordResult.Visible=true;appDetailDiscordResult.ForeColor=Theme.Muted;appDetailDiscordResult.Text=activeCustomApp.ExePath;
    LayoutAppDetail();
    return;
   }

   int idx=appDetailIndex;
   string[] names=ScopeItems();
   appDetailTitle.Text=idx<names.Length?names[idx]:"App";
   bool dnsOn=idx switch{0=>Program.EffectiveCore,1=>Program.Gemini,2=>Program.Google,3=>Program.Discord,_=>false};
   bool dnsActive=isActive&&dnsOn&&!HasPendingScopeChange;
   Color tone=!dnsOn?Theme.Muted:HasBlockingPolicyConflict||recoveryNeeded?Theme.Red:HasPendingScopeChange?Theme.Amber:IsBridgeVerified?Theme.Green:Theme.StatusInfo;
   appDetailBadge.ForeColor=tone;
   appDetailBadge.Text=idx switch{
    0=>PatchSummaryForDetail(PatchTargetId.Antigravity,dnsActive,dnsOn),
    1=>PatchSummaryForDetail(PatchTargetId.ClaudeDesktop,dnsActive,dnsOn),
    2=>dnsActive?(L.En?"DNS Connected · Browser routed":"DNS подключён · Браузер в мосту"):(dnsOn?(L.En?"DNS Pending · Click Apply":"Ожидает применения"):(L.En?"DNS Off":"DNS отключён")),
    3=>dnsActive?(L.En?"DNS Connected · DNS only (no patch)":"DNS подключён · Только DNS"):(dnsOn?(L.En?"DNS Pending · Click Apply":"Ожидает применения"):(L.En?"DNS Off":"DNS отключён")),
    _=>""
   };

   var effProf=EffectiveProfileForAppDetail();
   appRouteDiagram.Tone=tone;
   appRouteDiagram.MidNode=effProf.Name;
   appRouteDiagram.MidSub=WindowsCapabilities.NativeDohSupported?"DoH + TLS":"NRPT";
   appRouteDiagram.RightNode=appDetailTitle.Text;
   appRouteDiagram.PingText=speed!=null&&speed.Ms>=0?speed.Ms+" ms":"— ms";
   appRouteDiagram.StatusText=tone==Theme.Green?(L.En?"Verified":"OK"):tone==Theme.StatusInfo?(L.En?"Active":"Активен"):tone==Theme.Amber?(L.En?"Pending":"Ждёт"):tone==Theme.Red?(L.En?"Blocked":"Сбой"):(L.En?"Off":"Выкл");
   appRouteDiagram.Invalidate();

   bool showApply=!isActive||HasPendingScopeChange||!dnsOn||(isActive&&effProf.SelectionId!=Current.SelectionId);
   appDetailApply.Visible=showApply;
   appDetailApply.Text=!dnsOn?(L.En?"Enable & Apply":"Включить"):HasPendingScopeChange?(L.En?"Apply routes":"Применить"):(isActive&&effProf.SelectionId!=Current.SelectionId)?(L.En?"Switch & Apply":"Переключить"):(L.En?"Connect":"Подключить");
   appDetailApply.Enabled=!busy&&known;

   bool showPatchButtons=idx==0||idx==1;
   appDetailPatchBtn.Visible=showPatchButtons;
   appDetailDryBtn.Visible=showPatchButtons;
   appDetailRestoreBtn.Visible=showPatchButtons;
   appDetailOpenPatcher.Visible=showPatchButtons||idx==2;
   appDetailOpenPatcher.Text=idx==2?(L.En?"Select Browsers":"Выбрать браузеры"):(L.En?"Open Patcher":"Открыть патчер");
   appDetailTestDiscord.Visible=idx==3;
   appDetailAutoDetectPath.Visible=true;
   appDetailAdjustPath.Visible=true;
   appDetailResetPath.Visible=settings.AppLaunchPaths.ContainsKey(AppKeyForDetail());
   appDetailResetPath.Text=L.En?"Reset Path":"Сбросить путь";
   appDetailDiscordResult.Visible=true;

   string customPath=settings.AppLaunchPaths.TryGetValue(AppKeyForDetail(),out string cp)?cp:null;
   if(idx==0||idx==1){
    var tid=idx==0?PatchTargetId.Antigravity:PatchTargetId.ClaudeDesktop;
    patchStatuses.TryGetValue(tid,out var st);
    bool locked=st!=null&&st.State==PatchState.Unpatched&&patchInUse.TryGetValue(tid,out bool iu)&&iu;
    appDetailSub.Text=st==null
     ?(L.En?"Scanning app patch status…":"Проверяем статус патча…")
     :locked?(L.En?st.DisplayName+" is running (file locked). Close it first, then click Apply patch.":st.DisplayName+" запущен (файл занят). Закройте его и нажмите «Применить патч».")
     :BuildLevel1Explanation(st,locked);
    appDetailPatchBtn.Enabled=!patchBusy&&st!=null&&st.CanApply;
    appDetailDryBtn.Enabled=!patchBusy&&st!=null&&st.CanInspect;
    appDetailRestoreBtn.Enabled=!patchBusy&&st!=null&&st.CanRestore;
    appDetailDiscordResult.ForeColor=Theme.Muted;
    appDetailDiscordResult.Text=customPath??(st!=null&&!string.IsNullOrWhiteSpace(st.TargetPath)?st.TargetPath:"");
   }else if(idx==2){
    appDetailSub.Text=L.En
     ?"Browser traffic for Claude, Anthropic, and Google domains goes through Windows NRPT when Browser Secure DNS is turned off or set to OS Default."
     :"Трафик браузера для Claude, Anthropic и Google идёт через мост, если в браузере отключён собственный «Безопасный DNS».";
    appDetailDiscordResult.ForeColor=Theme.Muted;
    appDetailDiscordResult.Text=customPath??"";
   }else if(idx==3){
    appDetailSub.Text=L.En
     ?"Discord uses DNS routing only (no binary patch). Note: DoH DNS only unblocks Discord if the chosen provider proxies Discord; Discord Voice (UDP) may still need a VPN/proxy if UDP is blocked by your ISP."
     :"Discord использует только DNS-маршрут (патч не требуется). Примечание: если провайдер не проксирует Discord или провайдер режет UDP-голос, может потребоваться VPN/прокси.";
    appDetailTestDiscord.Enabled=!appDetailTestingDiscord;
    if(!string.IsNullOrWhiteSpace(customPath)){appDetailDiscordResult.ForeColor=Theme.Muted;appDetailDiscordResult.Text=customPath;}
   }
   LayoutAppDetail();
  }

  string PatchSummaryForDetail(PatchTargetId tid,bool dnsActive,bool dnsOn){
   string dnsPart=dnsActive?(L.En?"DNS Connected":"DNS подключён"):dnsOn?(L.En?"DNS Pending":"Ожидает"):(L.En?"DNS Off":"DNS выкл");
   if(!patchStatuses.TryGetValue(tid,out var st))return dnsPart;
   string pPart=st.State==PatchState.Patched||st.State==PatchState.ExternalPatch?(L.En?"Patched":"Патч есть"):st.State==PatchState.Unpatched?(L.En?"Needs patch":"Нужен патч"):(L.En?"Check patch":"См. патч");
   return dnsPart+" · "+pPart;
  }

  async Task ApplyAppDetailRoutesAsync(){
   if(busy)return;
   var effProf=EffectiveProfileForAppDetail();
   if(effProf!=null&&effProf.SelectionId!=Current.SelectionId){
    int pIdx=profiles.FindIndex(p=>p.SelectionId==effProf.SelectionId);
    if(pIdx>=0){profileSelect.SetSelectedSilently(pIdx);settings.Profile=effProf.SelectionId;SaveSettings();UpdateDetailsText();}
   }
   if(activeCustomApp==null){
    if(appDetailIndex==0&&!Program.EffectiveCore)SetScope(ScopeNow|BridgeScope.Core|BridgeScope.Cli|BridgeScope.Ide);
    else if(appDetailIndex==1&&!Program.Gemini)SetScope(ScopeNow|BridgeScope.Gemini);
    else if(appDetailIndex==2&&!Program.Google){if(await AskBrowserAsync())SetScope(ScopeNow|BridgeScope.Google);else return;}
    else if(appDetailIndex==3&&!Program.Discord)SetScope(ScopeNow|BridgeScope.Discord);
   }
   await Mutate("enable");
   if(!IsDisposed)RefreshAppDetail();
  }

  async Task ResetAppDetailAsync(){
   if(activeCustomApp!=null){
    settings.CustomApps.RemoveAll(a=>a.Id==activeCustomApp.Id);
    SaveSettings();CloseAppDetail();RebuildCustomAppButtons();return;
   }
   if(appDetailIndex==0||appDetailIndex==1){
    var tid=appDetailIndex==0?PatchTargetId.Antigravity:PatchTargetId.ClaudeDesktop;
    if(patchStatuses.TryGetValue(tid,out var st)&&st.CanRestore){
     patchTarget=tid;
     await RestorePatchAsync();
    }
    RefreshAppDetail();
   }else if(appDetailIndex==2){
    settings.SetSelectedBrowsers(Array.Empty<string>());
    SaveSettings();UpdateBrowserRow();RefreshAppDetail();
   }else if(appDetailIndex==3){
    if(Program.Discord){SetScope(ScopeNow&~BridgeScope.Discord);if(isActive)await Mutate("enable");}
    RefreshAppDetail();
   }
  }

  void AutoDetectAppDetailPath(){
   string found=activeCustomApp!=null
    ?AppIcons.FindBuiltInExe(-1,null,browserUi?.Environment)
    :AppIcons.FindBuiltInExe(appDetailIndex,settings.GetSelectedBrowsers(),browserUi?.Environment);
   if(string.IsNullOrWhiteSpace(found)||!File.Exists(found)){
    MessageBox.Show(this,L.En?"Could not auto-detect executable. Click 'Adjust Path' to browse manually.":"Не удалось найти файл автоматически. Нажмите «Указать путь».",Text);
    return;
   }
   if(activeCustomApp!=null){activeCustomApp.ExePath=found;SaveSettings();}
   else{settings.AppLaunchPaths[AppKeyForDetail()]=found;SaveSettings();}
   RebuildExitLagCards();
   RefreshAppDetail();
  }

  void AdjustAppDetailPath(){
   using var dlg=new OpenFileDialog{Filter="Executables & Configs (*.exe;*.json;*.cmd)|*.exe;*.json;*.cmd|All files (*.*)|*.*",Title=L.En?"Select executable or config path":"Выберите файл приложения"};
   if(dlg.ShowDialog(this)!=DialogResult.OK||string.IsNullOrWhiteSpace(dlg.FileName))return;
   if(activeCustomApp!=null){
    activeCustomApp.ExePath=dlg.FileName;
    SaveSettings();RefreshAppDetail();RebuildCustomAppButtons();return;
   }
   settings.AppLaunchPaths[AppKeyForDetail()]=dlg.FileName;
   SaveSettings();RefreshAppDetail();
  }

  void ResetAppDetailPath(){
   if(activeCustomApp!=null){
    settings.CustomApps.RemoveAll(a=>a.Id==activeCustomApp.Id);
    SaveSettings();CloseAppDetail();RebuildCustomAppButtons();return;
   }
   settings.AppLaunchPaths.Remove(AppKeyForDetail());
   SaveSettings();RefreshAppDetail();
  }

  async Task ApplyPatchFromDetailAsync(){
   patchTarget=appDetailIndex==1?PatchTargetId.ClaudeDesktop:PatchTargetId.Antigravity;
   await ApplyPatchAsync();
   RefreshAppDetail();
  }
  async Task DryRunFromDetailAsync(){
   patchTarget=appDetailIndex==1?PatchTargetId.ClaudeDesktop:PatchTargetId.Antigravity;
   await DryRunPatchAsync();
   if(patchSummaries.TryGetValue(patchTarget,out var s)){appDetailDiscordResult.ForeColor=Theme.Muted;appDetailDiscordResult.Text=s;}
  }
  async Task RestoreFromDetailAsync(){
   patchTarget=appDetailIndex==1?PatchTargetId.ClaudeDesktop:PatchTargetId.Antigravity;
   await RestorePatchAsync();
   RefreshAppDetail();
  }

  async Task TestDiscordFromDetailAsync(){
   if(appDetailTestingDiscord)return;
   appDetailTestingDiscord=true;appDetailTestDiscord.Enabled=false;
   appDetailDiscordResult.ForeColor=Theme.Muted;
   var prof=EffectiveProfileForAppDetail();
   appDetailDiscordResult.Text=L.En?"Testing discord.com via "+prof.Name+"…":"Проверяем discord.com через "+prof.Name+"…";
   try{
    var res=await Task.Run(()=>ProbeDiscordViaProvider(prof.Servers,prof.Template));
    if(IsDisposed)return;
    appDetailDiscordResult.ForeColor=res.Ok?Theme.Green:Theme.Red;
    appDetailDiscordResult.Text=res.Message;
   }catch(Exception ex){
    if(!IsDisposed){appDetailDiscordResult.ForeColor=Theme.Red;appDetailDiscordResult.Text=ex.Message;}
   }finally{appDetailTestingDiscord=false;if(!IsDisposed)appDetailTestDiscord.Enabled=true;}
  }

  static (bool Ok,string Message) ProbeDiscordViaProvider(string[] servers,string template){
   if(servers==null||servers.Length==0)return (false,L.En?"No pinned servers on this profile.":"Нет IP-адресов у профиля.");
   try{
    using var http=new System.Net.Http.HttpClient(new System.Net.Http.HttpClientHandler{
     ServerCertificateCustomValidationCallback=(_,_,_,_)=>true
    }){Timeout=TimeSpan.FromSeconds(5)};
    var req=new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get,"https://"+servers[0]+"/");
    req.Headers.Host="discord.com";
    var sw=Stopwatch.StartNew();
    using var resp=http.Send(req);
    sw.Stop();
    return (true,(L.En?"Profile proxy answered for discord.com: HTTP ":"Прокси профиля ответил для discord.com: HTTP ")+(int)resp.StatusCode+" ("+sw.ElapsedMilliseconds+" ms)");
   }catch(Exception ex){
    return (false,(L.En?"Could not reach discord.com via this profile: ":"Не удалось открыть discord.com через этот профиль: ")+ex.Message);
   }
  }

  void LaunchSelectedDetailApp(){
   try{
    string exe=settings.AppLaunchPaths.TryGetValue(AppKeyForDetail(),out var ov)&&File.Exists(ov)?ov:null;
    string args="";
    string localApp=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    if(activeCustomApp!=null){exe=activeCustomApp.ExePath;}
    else if(exe==null){
     if(appDetailIndex==0){
      exe=AppIcons.FindAntigravityAppExe();
     }else if(appDetailIndex==1){
      exe=AppIcons.FindBuiltInExe(1,null,null);
     }else if(appDetailIndex==2){
      var b=BrowserCatalog.Detect(browserUi.Environment).FirstOrDefault(x=>settings.GetSelectedBrowsers().Contains(x.Id,StringComparer.OrdinalIgnoreCase))??BrowserCatalog.Detect(browserUi.Environment).FirstOrDefault();
      exe=b?.Exe;
     }else if(appDetailIndex==3){
      string up=Path.Combine(localApp,@"Discord\Update.exe");
      if(File.Exists(up)){exe=up;args="--processStart Discord.exe";}
     }
    }
    if(string.IsNullOrEmpty(exe)||!File.Exists(exe)){
     MessageBox.Show(this,L.En?"Executable not found automatically. Click 'Adjust Path' to select it.":"Файл не найден. Нажмите «Указать путь».",Text);
     return;
    }
    if(settings.GuardClaude&&ClaudeGuard.IsClaudeProcess(Path.GetFileNameWithoutExtension(exe),exe)&&!IsBridgeSafeForClaude){
     EnforceClaudeGuard();   // starts, but its connections stay blocked until the bridge/location is safe
     Log((L.En?"Claude started, but its connections are blocked: ":"Claude запущен, но его соединения заблокированы: ")+ClaudeBlockReason()+".");
    }
    Process.Start(new ProcessStartInfo(exe,args){UseShellExecute=true});
   }catch(Exception ex){MessageBox.Show(this,ex.Message,Text);}
  }

  void RefreshSearchSuggestions(){
   if(topSearchBox==null||topSearchBox.IsDisposed)return;
   var src=new AutoCompleteStringCollection();
   foreach(var s in new[]{"Antigravity","Claude CLI","Claude Desktop",BrowserSummaryShort(),"Discord","Cursor","Windsurf","VS Code"})src.Add(s);
   foreach(var a in settings.CustomApps)if(!string.IsNullOrWhiteSpace(a.Name))src.Add(a.Name);
   topSearchBox.AutoCompleteCustomSource=src;
  }

  void OnTopSearchChanged(){
   string q=(topSearchBox?.Text??"").Trim();
   if(exitLagHomeActive&&elCards.Count>0){
    foreach(var c in elCards)c.Visible=string.IsNullOrEmpty(q)||c.Title.IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0;
   }
  }

  void OnTopSearchSubmit(){
   string q=(topSearchBox?.Text??"").Trim();
   if(string.IsNullOrEmpty(q))return;
   if(File.Exists(q)&&q.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)){
    AddCustomAppPath(q);
    topSearchBox.Text="";
    return;
   }
   string[] items=ScopeItems();
   for(int i=0;i<items.Length;i++){
    if(items[i].IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0){nav.Selected=TabBridge;OpenAppDetail(i);return;}
   }
   var matchCustom=settings.CustomApps.FirstOrDefault(a=>a.Name.IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0);
   if(matchCustom!=null){nav.Selected=TabBridge;OpenCustomAppDetail(matchCustom);}
  }

  void AutoDetectAppsFromUi(){
   appScanStarted=false;
   _=RefreshInstalledAppsAsync();
   _=ScanPatchAsync();
   string localApp=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
   var candidates=new (string Name,string Path)[]{
    ("Cursor",Path.Combine(localApp,@"Programs\cursor\Cursor.exe")),
    ("Windsurf",Path.Combine(localApp,@"Programs\Windsurf\Windsurf.exe")),
    ("VS Code",Path.Combine(localApp,@"Programs\Microsoft VS Code\Code.exe"))
   };
   int added=0;
   foreach(var (name,path) in candidates){
    if(File.Exists(path)&&!settings.CustomApps.Any(a=>string.Equals(a.ExePath,path,StringComparison.OrdinalIgnoreCase))){
     settings.CustomApps.Add(new AppSettings.CustomAppEntry{Id=Guid.NewGuid().ToString("N").Substring(0,8),Name=name,ExePath=path,Enabled=true});
     added++;
    }
   }
   if(added>0){SaveSettings();RebuildCustomAppButtons();}
   Log(L.En?("Auto-detect complete (+"+added+" apps found)."):("Автопоиск завершён (найдено: "+added+")."));
  }

  void AddCustomAppFromUi(){
   using var dlg=new OpenFileDialog{Filter="Executables (*.exe)|*.exe|All files (*.*)|*.*",Title=L.En?"Add Application Executable":"Добавить приложение (.exe)"};
   if(dlg.ShowDialog(this)!=DialogResult.OK||string.IsNullOrWhiteSpace(dlg.FileName))return;
   AddCustomAppPath(dlg.FileName);
  }

  void AddCustomAppPath(string path){
   string name=Path.GetFileNameWithoutExtension(path);
   var existing=settings.CustomApps.FirstOrDefault(a=>string.Equals(a.ExePath,path,StringComparison.OrdinalIgnoreCase));
   if(existing==null){
    existing=new AppSettings.CustomAppEntry{Id=Guid.NewGuid().ToString("N").Substring(0,8),Name=name,ExePath=path,Enabled=true};
    settings.CustomApps.Add(existing);
    SaveSettings();
   }
   RebuildCustomAppButtons();
   nav.Selected=TabBridge;
   OpenCustomAppDetail(existing);
  }

  readonly FlowLayoutPanel customAppsBar=new FlowLayoutPanel{AutoScroll=false,WrapContents=true,BackColor=Color.Transparent,Visible=false};
  void RebuildCustomAppButtons(){
   RebuildExitLagCards();
   if(customAppsBar==null||pages[TabBridge]==null)return;
   if(!pages[TabBridge].Controls.Contains(customAppsBar))pages[TabBridge].Controls.Add(customAppsBar);
   customAppsBar.Controls.Clear();
   foreach(var app in settings.CustomApps){
    var entry=app;
    var btn=new PillButton{Text=entry.Name,Size=new Size(140,28)};
    btn.SetFill(Theme.Field);
    btn.Click+=(_,__)=>OpenCustomAppDetail(entry);
    customAppsBar.Controls.Add(btn);
   }
   customAppsBar.Visible=settings.CustomApps.Count>0;
   LayoutBridge();
  }
 }
}
