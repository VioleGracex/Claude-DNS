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
  RoundPanel appDetailPanel,appDetailRouteCard,appDetailActionCard;
  Label appDetailTitle,appDetailBadge,appDetailSub,appDetailDiscordResult;
  readonly PillButton appDetailBack=new PillButton(),appDetailReset=new PillButton(),appDetailApply=new PillButton(),appDetailLaunch=new PillButton();
  readonly PillButton appDetailPatchBtn=new PillButton(),appDetailDryBtn=new PillButton(),appDetailRestoreBtn=new PillButton(),appDetailOpenPatcher=new PillButton(),appDetailTestDiscord=new PillButton();
  readonly RouteDiagramCanvas appRouteDiagram=new RouteDiagramCanvas();
  int appDetailIndex=-1;
  bool appDetailTestingDiscord;

  sealed class RouteDiagramCanvas:Surface {
   public string LeftNode="Your PC",MidNode="AI DNS Bridge",MidSub="DoH + TLS",RightNode="Target App",PingText="— ms",StatusText="";
   public Color Tone=Theme.Muted;
   public RouteDiagramCanvas(){DoubleBuffered=true;}
   protected override void OnPaint(PaintEventArgs e){
    var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;float k=K;
    using(var bg=new SolidBrush(Theme.Field))using(var p=Theme.Round(new RectangleF(0,0,Width-1,Height-1),Theme.RadiusCtrl*k))using(var pen=new Pen(Theme.Line,k)){
     g.FillPath(bg,p);g.DrawPath(pen,p);
    }
    float padX=16*k,cy=Height/2f,boxH=48*k;
    float leftW=92*k,midW=184*k,rightW=130*k;
    float totalW=Width-2*padX;
    float gap=Math.Max(28*k,(totalW-leftW-midW-rightW)/2f);
    float x0=padX,x1=x0+leftW+gap,x2=x1+midW+gap;
    if(x2+rightW>Width-padX){
     float scale=(totalW-56*k)/(leftW+midW+rightW);
     leftW*=scale;midW*=scale;rightW*=scale;gap=28*k;
     x1=x0+leftW+gap;x2=x1+midW+gap;
    }
    using(var lp=new Pen(Theme.Mix(Theme.Line,Tone,.55f),1.5f*k)){
     g.DrawLine(lp,x0+leftW,cy,x1,cy);
     g.DrawLine(lp,x1+midW,cy,x2,cy);
    }
    void DrawPill(float x,string txt){
     var pr=new RectangleF(x-22*k,cy-10*k,44*k,18*k);
     using var pp=Theme.Round(pr,4*k);using var pb=new SolidBrush(Theme.Card);using var pen=new Pen(Theme.Line,k);
     g.FillPath(pb,pp);g.DrawPath(pen,pp);
     using var f=Theme.PaintFont(7.2f,k);
     TextRenderer.DrawText(g,txt,f,Rectangle.Round(pr),Tone==Theme.Muted?Theme.TextSub:Tone,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding|TextFormatFlags.SingleLine);
    }
    DrawPill((x0+leftW+x1)/2f,PingText);
    DrawPill((x1+midW+x2)/2f,StatusText);

    void DrawNode(RectangleF r,string title,string sub,Color border){
     using var np=Theme.Round(r,8*k);using var nb=new SolidBrush(Theme.Card);using var pen=new Pen(border,1.4f*k);
     g.FillPath(nb,np);g.DrawPath(pen,np);
     using var tf=Theme.PaintFont(8.2f,k,true);
     using var sf=Theme.PaintFont(7.1f,k,false);
     if(string.IsNullOrEmpty(sub)){
      TextRenderer.DrawText(g,title,tf,Rectangle.Round(r),Theme.Text,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine);
     }else{
      TextRenderer.DrawText(g,title,tf,new Rectangle((int)r.X+6,(int)(r.Y+6*k),(int)r.Width-12,(int)(r.Height*0.48f)),Theme.Text,TextFormatFlags.HorizontalCenter|TextFormatFlags.Bottom|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine);
      TextRenderer.DrawText(g,sub,sf,new Rectangle((int)r.X+6,(int)(r.Y+r.Height*0.52f),(int)r.Width-12,(int)(r.Height*0.42f)),border==Theme.Line?Theme.Muted:border,TextFormatFlags.HorizontalCenter|TextFormatFlags.Top|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine);
     }
    }
    DrawNode(new RectangleF(x0,cy-boxH/2f,leftW,boxH),LeftNode,"Windows",Theme.Line);
    DrawNode(new RectangleF(x1,cy-boxH/2f,midW,boxH),MidNode,MidSub,Tone==Theme.Muted?Theme.Line:Tone);
    DrawNode(new RectangleF(x2,cy-boxH/2f,rightW,boxH),RightNode,Tone==Theme.Green?"Ready":"Route",Tone==Theme.Muted?Theme.Line:Tone);
   }
  }

  void BuildAppDetail(){
   int pw=W-28,ph=PageBottom-20;
   appDetailPanel=new RoundPanel{Visible=false,Fill=Theme.Card,Border=Theme.Divider,Radius=Theme.SurfaceRadius,Bounds=new Rectangle(14,10,pw,ph)};
   Controls.Add(appDetailPanel);

   Btn(appDetailPanel,appDetailBack,"←",new Rectangle(14,12,34,30),Theme.Raised,CloseAppDetail);
   appDetailTitle=MakeLabel("",Theme.Text,Theme.F(11.5f,true),new Rectangle(56,12,210,22));appDetailPanel.Controls.Add(appDetailTitle);
   appDetailBadge=MakeLabel("",Theme.Green,Theme.F(8.2f,true),new Rectangle(56,34,240,18));appDetailPanel.Controls.Add(appDetailBadge);

   BtnAsync(appDetailPanel,appDetailReset,L.En?"Reset":"Сбросить",new Rectangle(pw-278,12,82,30),Theme.Raised,async()=>{await ResetAppDetailAsync();});
   BtnAsync(appDetailPanel,appDetailApply,L.En?"Apply routes":"Применить",new Rectangle(pw-190,12,92,30),Theme.Accent,async()=>{await ApplyAppDetailRoutesAsync();});
   Btn(appDetailPanel,appDetailLaunch,L.En?"Launch":"Запустить",new Rectangle(pw-92,12,78,30),Theme.GreenSolid,LaunchSelectedDetailApp);
   appDetailApply.ForeColor=Theme.ActionOn;appDetailLaunch.ForeColor=Theme.ActionOn;

   appDetailRouteCard=new RoundPanel{Fill=Theme.Field,Border=Theme.Divider,Radius=Theme.RadiusCtrl,Bounds=new Rectangle(14,58,pw-28,154)};
   appDetailPanel.Controls.Add(appDetailRouteCard);
   var diagCap=MakeLabel(L.En?"ROUTE DIAGRAM":"СХЕМА МАРШРУТА",Theme.Muted,Theme.FontMeta(),new Rectangle(14,10,220,16));
   appDetailRouteCard.Controls.Add(diagCap);
   appRouteDiagram.Bounds=new Rectangle(14,32,pw-56,108);
   appDetailRouteCard.Controls.Add(appRouteDiagram);

   appDetailActionCard=new RoundPanel{Fill=Theme.Field,Border=Theme.Divider,Radius=Theme.RadiusCtrl,Bounds=new Rectangle(14,222,pw-28,ph-236)};
   appDetailPanel.Controls.Add(appDetailActionCard);
   appDetailSub=MakeLabel("",Theme.TextSub,Theme.FontBody(),new Rectangle(14,14,pw-56,64));
   appDetailActionCard.Controls.Add(appDetailSub);

   BtnAsync(appDetailActionCard,appDetailPatchBtn,L.T("Применить патч"),new Rectangle(14,88,160,34),Theme.Accent,async()=>{await ApplyPatchFromDetailAsync();});
   BtnAsync(appDetailActionCard,appDetailDryBtn,L.T("Анализ"),new Rectangle(182,88,110,34),Theme.Raised,async()=>{await DryRunFromDetailAsync();});
   BtnAsync(appDetailActionCard,appDetailRestoreBtn,L.T("Восстановить оригинал"),new Rectangle(300,88,150,34),Theme.Raised,async()=>{await RestoreFromDetailAsync();});
   Btn(appDetailActionCard,appDetailOpenPatcher,L.En?"Open Patcher":"Открыть патчер",new Rectangle(pw-174,88,132,34),Theme.Raised,()=>{if(appDetailIndex==2){CloseAppDetail();ShowBrowserPanel(false);}else{CloseAppDetail();nav.Selected=TabPatch;}});
   BtnAsync(appDetailActionCard,appDetailTestDiscord,L.En?"Test Discord":"Проверить Discord",new Rectangle(14,88,170,34),Theme.Accent,async()=>{await TestDiscordFromDetailAsync();});
   appDetailPatchBtn.ForeColor=Theme.ActionOn;appDetailTestDiscord.ForeColor=Theme.ActionOn;
   appDetailDiscordResult=MakeLabel("",Theme.Muted,Theme.FontSupport(),new Rectangle(14,132,pw-56,80));
   appDetailActionCard.Controls.Add(appDetailDiscordResult);
  }

  void OpenAppDetail(int index){
   if(index<0||index>=ServicePicker.Count||IsDisposed)return;
   appDetailIndex=index;
   if(detailsPanel!=null)detailsPanel.Visible=false;
   if(browserPanel!=null)browserPanel.Visible=false;
   RefreshAppDetail();
   float s=LayoutScale;int R(int v)=>(int)Math.Round(v*s);
   appDetailPanel.Bounds=new Rectangle(R(14),R(10),R(W-28),R(PageBottom-20));
   appDetailPanel.Visible=true;appDetailPanel.BringToFront();
   EnterOverlayFocus(appDetailBack);
  }

  void CloseAppDetail(){
   if(appDetailPanel==null||!appDetailPanel.Visible)return;
   appDetailPanel.Visible=false;appDetailIndex=-1;LeaveOverlayFocus();
  }

  void RefreshAppDetail(){
   if(appDetailPanel==null||appDetailIndex<0)return;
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

   appRouteDiagram.Tone=tone;
   appRouteDiagram.MidNode=Current.Name;
   appRouteDiagram.MidSub=WindowsCapabilities.NativeDohSupported?"DoH + TLS":"NRPT";
   appRouteDiagram.RightNode=appDetailTitle.Text;
   appRouteDiagram.PingText=speed!=null&&speed.Ms>=0?speed.Ms+" ms":"— ms";
   appRouteDiagram.StatusText=tone==Theme.Green?"OK":tone==Theme.Amber?(L.En?"Pending":"Ждёт"):tone==Theme.Red?(L.En?"Blocked":"Сбой"):(L.En?"Off":"Выкл");
   appRouteDiagram.Invalidate();

   bool showApply=!isActive||HasPendingScopeChange||!dnsOn;
   appDetailApply.Visible=showApply;
   appDetailApply.Text=!dnsOn?(L.En?"Enable & Apply":"Включить"):HasPendingScopeChange?(L.En?"Apply routes":"Применить"):(L.En?"Connect":"Подключить");
   appDetailApply.Enabled=!busy&&known;

   bool showPatchButtons=idx==0||idx==1;
   appDetailPatchBtn.Visible=showPatchButtons;
   appDetailDryBtn.Visible=showPatchButtons;
   appDetailRestoreBtn.Visible=showPatchButtons;
   appDetailOpenPatcher.Visible=showPatchButtons;
   appDetailTestDiscord.Visible=idx==3;
   appDetailDiscordResult.Visible=idx==3||showPatchButtons;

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
    appDetailDiscordResult.Text=st!=null&&!string.IsNullOrWhiteSpace(st.TargetPath)?st.TargetPath:"";
   }else if(idx==2){
    appDetailSub.Text=L.En
     ?"Browser traffic for Claude, Anthropic, and Google domains goes through Windows NRPT when Browser Secure DNS is turned off or set to OS Default."
     :"Трафик браузера для Claude, Anthropic и Google идёт через мост, если в браузере отключён собственный «Безопасный DNS».";
    appDetailOpenPatcher.Visible=true;
    appDetailOpenPatcher.Text=L.En?"Select Browsers":"Выбрать браузеры";
    appDetailDiscordResult.Text="";
   }else if(idx==3){
    appDetailSub.Text=L.En
     ?"Discord uses DNS routing only (no binary patch). Note: DoH DNS only unblocks Discord if the chosen provider proxies Discord; Discord Voice (UDP) may still need a VPN/proxy if UDP is blocked by your ISP."
     :"Discord использует только DNS-маршрут (патч не требуется). Примечание: если провайдер не проксирует Discord или провайдер режет UDP-голос, может потребоваться VPN/прокси.";
    appDetailTestDiscord.Enabled=!appDetailTestingDiscord;
   }
  }

  string PatchSummaryForDetail(PatchTargetId tid,bool dnsActive,bool dnsOn){
   string dnsPart=dnsActive?(L.En?"DNS Connected":"DNS подключён"):dnsOn?(L.En?"DNS Pending":"Ожидает"):(L.En?"DNS Off":"DNS выкл");
   if(!patchStatuses.TryGetValue(tid,out var st))return dnsPart;
   string pPart=st.State==PatchState.Patched||st.State==PatchState.ExternalPatch?(L.En?"Patched":"Патч есть"):st.State==PatchState.Unpatched?(L.En?"Needs patch":"Нужен патч"):(L.En?"Check patch":"См. патч");
   return dnsPart+" · "+pPart;
  }

  async Task ApplyAppDetailRoutesAsync(){
   if(appDetailIndex<0||busy)return;
   if(appDetailIndex==0&&!Program.EffectiveCore)SetScope(ScopeNow|BridgeScope.Core|BridgeScope.Cli|BridgeScope.Ide);
   else if(appDetailIndex==1&&!Program.Gemini)SetScope(ScopeNow|BridgeScope.Gemini);
   else if(appDetailIndex==2&&!Program.Google){if(await AskBrowserAsync())SetScope(ScopeNow|BridgeScope.Google);else return;}
   else if(appDetailIndex==3&&!Program.Discord)SetScope(ScopeNow|BridgeScope.Discord);
   await Mutate("enable");
   if(!IsDisposed)RefreshAppDetail();
  }

  async Task ResetAppDetailAsync(){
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

  async Task ApplyPatchFromDetailAsync(){
   patchTarget=appDetailIndex==1?PatchTargetId.ClaudeDesktop:PatchTargetId.Antigravity;
   await ApplyPatchAsync();
   RefreshAppDetail();
  }
  async Task DryRunFromDetailAsync(){
   patchTarget=appDetailIndex==1?PatchTargetId.ClaudeDesktop:PatchTargetId.Antigravity;
   await DryRunPatchAsync();
   if(patchSummaries.TryGetValue(patchTarget,out var s))appDetailDiscordResult.Text=s;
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
   appDetailDiscordResult.Text=L.En?"Testing discord.com via "+Current.Name+"…":"Проверяем discord.com через "+Current.Name+"…";
   try{
    var p=Current;
    var res=await Task.Run(()=>ProbeDiscordViaProvider(p.Servers,p.Template));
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
    string exe=null,args="";
    string localApp=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    if(appDetailIndex==0){
     foreach(var c in new[]{Path.Combine(localApp,@"Programs\Antigravity\Antigravity.exe"),Path.Combine(localApp,@"Programs\Antigravity IDE\Antigravity IDE.exe")}){if(File.Exists(c)){exe=c;break;}}
    }else if(appDetailIndex==1){
     foreach(var c in ClaudeGuard.DiscoverClaudeExecutables()){if(c.IndexOf("AnthropicClaude",StringComparison.OrdinalIgnoreCase)>=0||c.IndexOf("Claude.exe",StringComparison.OrdinalIgnoreCase)>=0){exe=c;break;}}
    }else if(appDetailIndex==2){
     var b=BrowserCatalog.Detect(browserUi.Environment).FirstOrDefault(x=>settings.GetSelectedBrowsers().Contains(x.Id,StringComparer.OrdinalIgnoreCase))??BrowserCatalog.Detect(browserUi.Environment).FirstOrDefault();
     exe=b?.Exe;
    }else if(appDetailIndex==3){
     string up=Path.Combine(localApp,@"Discord\Update.exe");
     if(File.Exists(up)){exe=up;args="--processStart Discord.exe";}
    }
    if(string.IsNullOrEmpty(exe)||!File.Exists(exe)){
     MessageBox.Show(this,L.En?"Executable not found automatically.":"Исполняемый файл не найден автоматически.",Text);
     return;
    }
    Process.Start(new ProcessStartInfo(exe,args){UseShellExecute=true});
   }catch(Exception ex){MessageBox.Show(this,ex.Message,Text);}
  }
 }
}
