using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 public sealed partial class MainForm {
  bool exitLagHomeActive;
  Label elConnCap,elGoPatchLink,elBridgeTitle,elBridgeSub,elSessionCap,elSessionProf;
  Label[] elMetricVals=new Label[4],elMetricCaps=new Label[4];
  RoundPanel elLeftCard,elRightCard;
  readonly PillButton elSessionTestBtn=new PillButton(),elEnvBannerBtn=new PillButton(),elReadyLaunchBtn=new PillButton(),elKillSwitchBtn=new PillButton();
  readonly FlowLayoutPanel elGrid=new FlowLayoutPanel{AutoScroll=false,WrapContents=true,BackColor=Color.Transparent};
  readonly List<ExitLagAppCard> elCards=new List<ExitLagAppCard>();
  readonly ExitLagAddCard elAddCard=new ExitLagAddCard();
  Label elReadySummary;

  sealed class ExitLagAppCard:Surface {
   public string Title="",Subtitle="";
   public Color SubColor=Theme.Muted;
   public Bitmap AppIcon;
   public IconKind FallbackIcon=IconKind.Globe;
   public bool IsOn,CanRemove,IsVerified,IsPending,IsLocked;
   public event EventHandler CardClick,ToggleClick,RemoveClick;
   bool hot,hotToggle,hotRemove;
   public ExitLagAppCard(){Cursor=Cursors.Hand;DoubleBuffered=true;}
   protected override void OnMouseMove(MouseEventArgs e){
    base.OnMouseMove(e);
    bool ht=ToggleBounds().Contains(e.Location);
    bool hr=CanRemove&&RemoveBounds().Contains(e.Location);
    if(!hot||ht!=hotToggle||hr!=hotRemove){hot=true;hotToggle=ht;hotRemove=hr;Invalidate();}
   }
   protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hot=hotToggle=hotRemove=false;Invalidate();}
   protected override void OnMouseClick(MouseEventArgs e){
    base.OnMouseClick(e);
    if(e.Button!=MouseButtons.Left)return;
    if(CanRemove&&RemoveBounds().Contains(e.Location))RemoveClick?.Invoke(this,EventArgs.Empty);
    else if(ToggleBounds().Contains(e.Location))ToggleClick?.Invoke(this,EventArgs.Empty);
    else CardClick?.Invoke(this,EventArgs.Empty);
   }
   RectangleF ToggleBounds(){float k=K;return new RectangleF(Width-48*k,Height-26*k,36*k,18*k);}
   RectangleF RemoveBounds(){float k=K;return new RectangleF(Width-26*k,6*k,18*k,18*k);}
   protected override void OnPaint(PaintEventArgs e){
    var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;float k=K;
    var rf=new RectangleF(0,0,Width-1,Height-1);
    Color fill=hot?Theme.Mix(Theme.Card,Theme.Raised,.45f):Theme.Card;
    Color rim=IsLocked?Theme.Amber:IsVerified&&IsOn?Theme.GreenSolid:IsPending?Theme.AmberSolid:hot?Theme.BorderStrong:Theme.Divider;
    using(var p=Theme.Round(rf,10*k))using(var b=new SolidBrush(fill))using(var pen=new Pen(rim,1.2f*k)){
     g.FillPath(b,p);g.DrawPath(pen,p);
    }
    float pad=14*k,icBox=36*k,cy=Height/2f;
    var ir=new RectangleF(pad,cy-icBox/2f,icBox,icBox);
    using(var ip=Theme.Round(ir,8*k))using(var ib=new SolidBrush(Theme.Field))g.FillPath(ib,ip);
    if(AppIcon!=null){
     g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
     g.DrawImage(AppIcon,new RectangleF(ir.X+4*k,ir.Y+4*k,icBox-8*k,icBox-8*k));
    }else{
     Icons.Draw(g,FallbackIcon,new RectangleF(ir.X+8*k,ir.Y+8*k,icBox-16*k,icBox-16*k),IsOn?Theme.Text:Theme.Muted);
    }
    int tx=(int)Math.Round(ir.Right+12*k);
    int tw=Math.Max(10,(int)Math.Round(Width-tx-56*k));
    using var tf=Theme.PaintFont(9.5f,k,true);
    using var sf=Theme.PaintFont(7.6f,k,false);
    TextRenderer.DrawText(g,Title,tf,new Rectangle(tx,(int)Math.Round(12*k),tw,(int)Math.Round(22*k)),Theme.Text,TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine|TextFormatFlags.NoPadding);
    TextRenderer.DrawText(g,Subtitle,sf,new Rectangle(tx,(int)Math.Round(36*k),tw,(int)Math.Round(20*k)),SubColor,TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine|TextFormatFlags.NoPadding);

    if(CanRemove){
     var rb=RemoveBounds();
     using var xpen=new Pen(hotRemove?Theme.Text:Theme.Muted,1.4f*k);
     float m=5*k;
     g.DrawLine(xpen,rb.X+m,rb.Y+m,rb.Right-m,rb.Bottom-m);
     g.DrawLine(xpen,rb.Right-m,rb.Y+m,rb.X+m,rb.Bottom-m);
    }

    var tb=ToggleBounds();
    Color track=IsOn?(IsPending?Theme.AmberSolid:Theme.Green):Theme.TrackOff;
    using(var tp=Theme.Round(tb,tb.Height/2f))using(var tbr=new SolidBrush(track))g.FillPath(tbr,tp);
    float knob=tb.Height-4*k;
    float kx=IsOn?tb.Right-knob-2*k:tb.Left+2*k;
    using(var kb=new SolidBrush(Color.White))g.FillEllipse(kb,kx,tb.Y+2*k,knob,knob);
   }
  }

  sealed class ExitLagAddCard:Surface {
   bool hot;
   public ExitLagAddCard(){Cursor=Cursors.Hand;DoubleBuffered=true;}
   protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hot=true;Invalidate();}
   protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hot=false;Invalidate();}
   protected override void OnPaint(PaintEventArgs e){
    var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;float k=K;
    var rf=new RectangleF(0,0,Width-1,Height-1);
    using(var p=Theme.Round(rf,10*k))using(var b=new SolidBrush(hot?Theme.Mix(Theme.Card,Theme.Raised,.35f):Theme.Field))using(var pen=new Pen(hot?Theme.BorderStrong:Theme.Line,1.2f*k){DashStyle=DashStyle.Dash}){
     g.FillPath(b,p);g.DrawPath(pen,p);
    }
    float sz=28*k,cx=Width/2f,cy=Height/2f;
    using(var eb=new SolidBrush(Theme.Raised))g.FillEllipse(eb,cx-sz/2f,cy-sz/2f,sz,sz);
    using(var pen=new Pen(Theme.Text,1.8f*k)) {
     g.DrawLine(pen,cx-6*k,cy,cx+6*k,cy);
     g.DrawLine(pen,cx,cy-6*k,cx,cy+6*k);
    }
   }
  }

  void BuildExitLagHome(){
   var pg=pages[TabBridge];
   if(pg==null)return;
   exitLagHomeActive=true;

   // Hide legacy cramped bridge controls on TabBridge (keep them alive in Controls so existing handlers/tests never null-ref)
   bigLogo.Visible=false;statusLabel.Visible=false;subLabel.Visible=false;heroStrip.Visible=false;
   scopeCaption.Visible=false;scopeSel.Visible=false;customAppsBar.Visible=false;detailsLink.Visible=false;
   if(pg is BridgeHeroPage bhp)bhp.SetHero(Rectangle.Empty,HeroTone.Idle);

   elConnCap=MakeLabel(L.En?"Connections":"Подключения",Theme.Text,Theme.F(13f,true),new Rectangle(24,14,220,26));pg.Controls.Add(elConnCap);
   elGoPatchLink=MakeLabel(L.En?"Open Patcher >":"Открыть патчер >",Theme.TextSub,Theme.F(9f),new Rectangle(400,18,160,20),ContentAlignment.MiddleRight);
   elGoPatchLink.Cursor=Cursors.Hand;elGoPatchLink.Click+=(_,__)=>{nav.Selected=TabPatch;};pg.Controls.Add(elGoPatchLink);

   pg.Controls.Add(elGrid);
   elAddCard.Click+=(_,__)=>AddCustomAppFromUi();

   elLeftCard=new RoundPanel{Fill=Theme.Card,Border=Theme.Divider,Radius=12};pg.Controls.Add(elLeftCard);
   elBridgeTitle=MakeLabel("",Theme.Text,Theme.F(12f,true),new Rectangle(18,14,320,24));elLeftCard.Controls.Add(elBridgeTitle);
   elBridgeSub=MakeLabel("",Theme.Muted,Theme.F(8.5f),new Rectangle(18,40,420,20));elLeftCard.Controls.Add(elBridgeSub);

   // Reparent profileSelect & bridge CTA cleanly inside elLeftCard
   if(bridge.Parent!=elLeftCard){bridge.Parent?.Controls.Remove(bridge);elLeftCard.Controls.Add(bridge);}
   if(fixBtn.Parent!=elLeftCard){fixBtn.Parent?.Controls.Remove(fixBtn);elLeftCard.Controls.Add(fixBtn);}
   if(altBtn.Parent!=elLeftCard){altBtn.Parent?.Controls.Remove(altBtn);elLeftCard.Controls.Add(altBtn);}
   if(profileSelect.Parent!=elLeftCard){profileSelect.Parent?.Controls.Remove(profileSelect);elLeftCard.Controls.Add(profileSelect);}

   Btn(elLeftCard,elEnvBannerBtn,"",new Rectangle(18,220,400,28),Theme.Field,OpenBridgeDetails);
   elEnvBannerBtn.Font=Theme.F(8.2f);

   elRightCard=new RoundPanel{Fill=Theme.Card,Border=Theme.Divider,Radius=12};pg.Controls.Add(elRightCard);
   elSessionCap=MakeLabel(L.En?"Last session & Readiness":"Сессия и готовность",Theme.Text,Theme.F(11.5f,true),new Rectangle(18,14,260,22));elSessionCap.UseMnemonic=false;elRightCard.Controls.Add(elSessionCap);
   elSessionProf=MakeLabel("",Theme.Green,Theme.F(9.5f,true),new Rectangle(18,42,320,20));elRightCard.Controls.Add(elSessionProf);
   BtnAsync(elRightCard,elSessionTestBtn,L.En?"Test / Re-optimize":"Проверить",new Rectangle(300,14,140,28),Theme.Raised,async()=>{nav.Selected=TabBench;await Task.CompletedTask;});

   string[] mNames=L.En?new[]{"Ping","Proxy IP","Protocol","Status"}:new[]{"Пинг","IP прокси","Протокол","Статус"};
   for(int i=0;i<4;i++){
    elMetricCaps[i]=MakeLabel(mNames[i],Theme.Muted,Theme.F(8f),new Rectangle(18+i*110,78,104,16));
    elMetricVals[i]=MakeLabel("—",Theme.Text,Theme.F(10.5f,true),new Rectangle(18+i*110,96,104,22));
    elRightCard.Controls.Add(elMetricCaps[i]);
    elRightCard.Controls.Add(elMetricVals[i]);
   }
   elReadySummary=MakeLabel("",Theme.TextSub,Theme.F(8.5f),new Rectangle(18,136,420,46));
   elRightCard.Controls.Add(elReadySummary);
   Btn(elRightCard,elReadyLaunchBtn,L.En?"Open Antigravity":"Открыть Antigravity",new Rectangle(18,194,170,32),Theme.GreenSolid,()=>{appDetailIndex=0;activeCustomApp=null;LaunchSelectedDetailApp();});
   elReadyLaunchBtn.ForeColor=Theme.ActionOn;
   BtnAsync(elRightCard,elKillSwitchBtn,"",new Rectangle(198,194,230,32),Theme.Raised,async()=>{await ToggleAnthropicBlockRuleAsync();});
   elKillSwitchBtn.Font=Theme.F(8.3f,true);

   RebuildExitLagCards();
   RefreshExitLagHome();
  }

  void RebuildExitLagCards(){
   if(!exitLagHomeActive||elGrid==null)return;
   elGrid.Controls.Clear();
   elCards.Clear();
   var env=browserUi?.Environment;
   var selBrowsers=settings.GetSelectedBrowsers();

   void AddBuiltIn(string title,int scopeIdx,int iconSlot,IconKind fallback){
    var card=new ExitLagAppCard{Title=title,FallbackIcon=fallback,CanRemove=false};
    string exe=AppIcons.FindBuiltInExe(iconSlot,selBrowsers,env);
    card.AppIcon=AppIcons.ForExe(exe);
    card.CardClick+=(_,__)=>OpenAppDetail(scopeIdx);
    card.ToggleClick+=(_,__)=>{scopeSel.ToggleSlot(scopeIdx);};
    elCards.Add(card);
    elGrid.Controls.Add(card);
   }

   AddBuiltIn("Antigravity",0,0,IconKind.Shield);
   AddBuiltIn("Claude CLI",0,99,IconKind.Cli);
   AddBuiltIn("Claude Desktop",1,1,IconKind.Globe);
   AddBuiltIn(BrowserSummaryShort(),2,2,IconKind.Compass);
   AddBuiltIn("Discord",3,3,IconKind.Globe);

   foreach(var cApp in settings.CustomApps){
    var entry=cApp;
    var card=new ExitLagAppCard{Title=entry.Name,FallbackIcon=IconKind.Globe,CanRemove=true,IsOn=entry.Enabled};
    card.AppIcon=AppIcons.ForExe(entry.ExePath);
    card.CardClick+=(_,__)=>OpenCustomAppDetail(entry);
    card.ToggleClick+=(_,__)=>{entry.Enabled=!entry.Enabled;SaveSettings();RefreshExitLagHome();};
    card.RemoveClick+=(_,__)=>{settings.CustomApps.RemoveAll(a=>a.Id==entry.Id);SaveSettings();RebuildExitLagCards();LayoutExitLagHome();};
    elCards.Add(card);
    elGrid.Controls.Add(card);
   }

   elGrid.Controls.Add(elAddCard);
   RefreshExitLagHome();
   LayoutExitLagHome();
  }

  void RefreshExitLagHome(){
   if(!exitLagHomeActive||elGrid==null)return;
   bool verified=IsBridgeVerified;
   string profMode(string key)=>settings.AppProfiles.TryGetValue(key,out var v)&&v!="auto"?v:(L.En?"Automatic":"Авто");

   void UpdateBuiltInCard(int cardIdx,bool dnsOn,string appKey,PatchTargetId? patchId){
    if(cardIdx>=elCards.Count)return;
    var c=elCards[cardIdx];
    c.IsOn=dnsOn;
    c.IsPending=dnsOn&&isActive&&HasPendingScopeChange;
    c.IsVerified=dnsOn&&isActive&&verified&&!HasPendingScopeChange;
    c.IsLocked=false;
    string mode=profMode(appKey);
    string status=c.IsPending?(L.En?"Pending apply":"Ожидает"):!dnsOn?(L.En?"Off":"Выкл"):c.IsVerified?(L.En?"Connected":"Подключён"):isActive?(L.En?"DNS On":"DNS вкл"):(L.En?"Selected":"Выбран");
    if(patchId.HasValue&&patchStatuses.TryGetValue(patchId.Value,out var pst)){
     bool locked=pst.State==PatchState.Unpatched&&patchInUse.TryGetValue(patchId.Value,out bool iu)&&iu;
     c.IsLocked=locked;
     string pTxt=pst.State==PatchState.Patched||pst.State==PatchState.ExternalPatch?(L.En?"Patched":"Патч есть"):locked?(L.En?"Close app":"Закройте"):pst.State==PatchState.Unpatched?(L.En?"Needs patch":"Нужен патч"):"";
     if(!string.IsNullOrEmpty(pTxt))status+=" · "+pTxt;
    }
    c.Subtitle=mode+" · "+status;
    c.SubColor=c.IsLocked||c.IsPending?Theme.Amber:c.IsVerified?Theme.Green:dnsOn&&isActive?Theme.StatusInfo:Theme.Muted;
    c.Invalidate();
   }

   UpdateBuiltInCard(0,Program.EffectiveCore,"antigravity",PatchTargetId.Antigravity);
   UpdateBuiltInCard(1,Program.EffectiveCore,"antigravity",PatchTargetId.ClaudeCli);
   UpdateBuiltInCard(2,Program.Gemini,"claude",PatchTargetId.ClaudeDesktop);
   UpdateBuiltInCard(3,Program.Google,"browser",null);
   UpdateBuiltInCard(4,Program.Discord,"discord",null);

   for(int i=5;i<elCards.Count;i++){
    var c=elCards[i];
    c.IsVerified=c.IsOn&&isActive&&verified;
    c.Subtitle=(c.IsOn&&isActive?(L.En?"Bridge active":"Мост активен"):(L.En?"Ready to launch":"Готов к запуску"));
    c.SubColor=c.IsVerified?Theme.Green:c.IsOn&&isActive?Theme.StatusInfo:Theme.Muted;
    c.Invalidate();
   }

   if(elBridgeTitle!=null){
    elBridgeTitle.Text=BridgeTitle;
    elBridgeTitle.ForeColor=verified?Theme.Green:HasBlockingPolicyConflict||recoveryNeeded?Theme.Red:HasPendingScopeChange?Theme.Amber:Theme.Text;
    elBridgeSub.Text=verified?(L.En?"Safe to open: ":"Можно открывать: ")+SafeToOpenSummary():BridgeContextSummary();
   }
   if(elEnvBannerBtn!=null&&envReport!=null){
    elEnvBannerBtn.Text=envReport.BannerText.Replace("&",",");
    elEnvBannerBtn.ForeColor=envReport.HasConflict?Theme.Red:envReport.HasOverlap?Theme.Amber:envReport.VpnOrProxyActive?Theme.StatusInfo:Theme.Green;
   }
   if(elSessionProf!=null){
    elSessionProf.Text=Current.Name+" · "+(isActive?(verified?(L.En?"Verified":"Проверен"):(L.En?"Active":"Активен")):(L.En?"Idle":"Ожидание"));
    elSessionProf.ForeColor=isActive&&verified?Theme.Green:isActive?Theme.StatusInfo:Theme.Muted;
    elMetricVals[0].Text=speed!=null&&speed.Ms>=0?speed.Ms+" ms":"—";
    elMetricVals[1].Text=speed!=null&&!string.IsNullOrEmpty(speed.Proxy)?speed.Proxy:"—";
    elMetricVals[2].Text=WindowsCapabilities.NativeDohSupported?"DoH + TLS":"NRPT";
    elMetricVals[3].Text=isActive?(verified?(L.En?"Verified":"Проверен"):(L.En?"Active":"Активен")):(L.En?"Idle":"Выкл");
    elReadySummary.Text=isActive
     ?(L.En?"Safe to open: ":"Можно открывать: ")+SafeToOpenSummary()
     :(L.En?"Connect the bridge or toggle an app switch to route its DNS.":"Подключите мост или включите переключатель нужного приложения.");
   }
   if(elKillSwitchBtn!=null){
    // Shows the real firewall state, never just the setting: "armed" means guard is on but no rule exists yet.
    bool ruleOn=killSwitchActive||settings.GuardClaude;
    string pending=guardPending??(locking?"lock":null);
    elKillSwitchBtn.Text=pending=="add"?(L.En?"Anthropic Block: adding rule…":"Блок Anthropic: добавление…")
     :pending=="remove"?(L.En?"Anthropic Block: removing rule…":"Блок Anthropic: удаление…")
     :pending=="lock"?(L.En?"Anthropic Block: blocking Claude…":"Блок Anthropic: блокировка Claude…")
     :killSwitchActive
     ?(L.En?"Anthropic Block: ON (Remove)":"Блок Anthropic: ВКЛ (Убрать)")
     :settings.GuardClaude
     ?(IsBridgeSafeForClaude?(L.En?"Anthropic Block: armed (Remove)":"Блок Anthropic: готов (Убрать)"):(L.En?"Anthropic Block: NO RULE (Remove)":"Блок Anthropic: НЕТ ПРАВИЛА (Убрать)"))
     :(L.En?"Anthropic Block: OFF (Add)":"Блок Anthropic: ВЫКЛ (Добавить)");
    elKillSwitchBtn.SetFill(ruleOn?Theme.AmberSolid:Theme.Raised);
    elKillSwitchBtn.ForeColor=ruleOn?Theme.ActionOn:Theme.Text;
    elKillSwitchBtn.Enabled=!busy&&pending==null;
   }
   UpdateChromeMasterSwitch();
  }

  void LayoutExitLagHome(){
   if(!exitLagHomeActive||pages[TabBridge]==null||elLeftCard==null)return;
   var pg=pages[TabBridge];
   float s=LayoutScale;int R(int v)=>(int)Math.Round(v*s);
   int aw=pg.ClientSize.Width,ah=pg.ClientSize.Height;
   int pad=R(24),cw=Math.Max(R(400),aw-pad*2);
   elConnCap.SetBounds(pad,R(14),R(240),R(26));
   elGoPatchLink.SetBounds(aw-pad-R(180),R(16),R(180),R(22));

   int cols=cw>=R(1100)?4:cw>=R(760)?3:2;
   int gap=R(12);
   int cardW=Math.Max(R(200),(cw-gap*(cols-1))/cols);
   int cardH=R(74);
   foreach(var c in elCards){c.Size=new Size(cardW,cardH);c.Margin=new Padding(0,0,gap,gap);}
   elAddCard.Size=new Size(cardW,cardH);elAddCard.Margin=new Padding(0,0,0,gap);

   int totalCards=elCards.Count+1;
   int rows=(int)Math.Ceiling(totalCards/(double)cols);
   int gridH=rows*(cardH+gap);
   elGrid.SetBounds(pad,R(48),cw+gap,gridH);

   int rowY=R(48)+gridH+R(14);
   int botH=Math.Max(R(250),ah-rowY-R(16));
   int halfW=(cw-gap)/2;

   elLeftCard.SetBounds(pad,rowY,halfW,botH);
   elBridgeTitle.SetBounds(R(18),R(14),halfW-R(180),R(24));
   elBridgeSub.SetBounds(R(18),R(40),halfW-R(36),R(20));
   foreach(var b in new[]{bridge,fixBtn,altBtn})b.SetBounds(halfW-R(160),R(12),R(144),R(32));
   int profH=Math.Min(R(172),Math.Max(R(120),botH-R(124)));
   profileSelect.SetBounds(R(16),R(68),halfW-R(32),profH);
   profileTelemetry.SetBounds(R(14),R(CardHeaderH+8),Math.Max(1,profileSelect.Width-R(28)),Math.Max(1,profileSelect.Height-R(CardHeaderH+16)));
   int bannerY=R(68)+profH+R(10);
   elEnvBannerBtn.SetBounds(R(16),bannerY,halfW-R(32),Math.Max(R(32),botH-bannerY-R(12)));

   elRightCard.SetBounds(pad+halfW+gap,rowY,cw-halfW-gap,botH);
   int rw=elRightCard.Width;
   elSessionCap.SetBounds(R(18),R(14),rw-R(170),R(22));
   elSessionTestBtn.SetBounds(rw-R(150),R(12),R(134),R(28));
   elSessionProf.SetBounds(R(18),R(44),rw-R(36),R(22));
   int mw=Math.Max(R(70),(rw-R(36))/4);
   for(int i=0;i<4;i++){
    elMetricCaps[i].SetBounds(R(18)+i*mw,R(78),mw-R(6),R(16));
    elMetricVals[i].SetBounds(R(18)+i*mw,R(96),mw-R(6),R(24));
   }
   elReadySummary.SetBounds(R(18),R(136),rw-R(36),R(48));
   elReadyLaunchBtn.SetBounds(R(18),botH-R(46),R(164),R(32));
   elKillSwitchBtn.SetBounds(R(190),botH-R(46),Math.Max(R(160),rw-R(208)),R(32));
   pg.AutoScrollMinSize=new Size(0,rowY+botH+R(14));
  }
 }
}
