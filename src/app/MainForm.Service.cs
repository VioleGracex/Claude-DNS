using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 public sealed partial class MainForm {
  internal enum HeroTone{Idle,Busy,Applied,Verified,Warning,Error}

  sealed class BridgeHeroPage:Panel{
   Rectangle heroRect;HeroTone tone=HeroTone.Idle;
   public BridgeHeroPage(){SetStyle(ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);}
   public void SetHero(Rectangle rect,HeroTone newTone){
    if(heroRect==rect&&tone==newTone)return;
    heroRect=rect;tone=newTone;Invalidate();
   }
   protected override void OnPaintBackground(PaintEventArgs e){
    var g=e.Graphics;
    g.Clear(BackColor);
    if(heroRect.Width<20||heroRect.Height<20)return;
    float k=Theme.ScaleOf(this);
    Color accent=tone switch{
     HeroTone.Verified=>Theme.Green,
     HeroTone.Applied=>Theme.AccentHover,
     HeroTone.Busy=>Theme.Accent,
     HeroTone.Warning=>Theme.Amber,
     HeroTone.Error=>Theme.Red,
     _=>Theme.BorderStrong
    };
    float rad=Theme.SurfaceRadius*k;
    var rf=new RectangleF(heroRect.X,heroRect.Y,heroRect.Width-1,heroRect.Height-1);
    var saved=g.Save();
    g.SmoothingMode=SmoothingMode.AntiAlias;
    using(var cardPath=Theme.Round(rf,rad)){
     Color topFill=tone==HeroTone.Idle?Theme.Mix(Theme.Card,Theme.Raised,.22f):Theme.Mix(Theme.Card,accent,tone==HeroTone.Verified?.10f:.075f);
     Color botFill=Theme.Mix(Theme.Bg,Theme.Card,.68f);
     using(var bg=new LinearGradientBrush(rf,topFill,botFill,LinearGradientMode.Vertical))g.FillPath(bg,cardPath);
     g.SetClip(cardPath,CombineMode.Intersect);
     // Soft top-center ambient glow behind the logo mark (pure vector gradient, no timer)
     float glowW=rf.Width*.64f,glowH=rf.Height*.58f;
     var glowRect=new RectangleF(rf.X+(rf.Width-glowW)/2f,rf.Y-glowH*.18f,glowW,glowH);
     using(var gp=new GraphicsPath()){
      gp.AddEllipse(glowRect);
      using(var pgb=new PathGradientBrush(gp)){
       int glowAlpha=tone==HeroTone.Idle?26:tone==HeroTone.Verified?56:42;
       pgb.CenterColor=Color.FromArgb(glowAlpha,accent);
       pgb.SurroundColors=new[]{Color.FromArgb(0,accent)};
       g.FillPath(pgb,gp);
      }
     }
     // Subtle flowing aurora ribbon across the upper hero backdrop
     float wy=rf.Y+rf.Height*.23f,amp=18f*k;
     int waveAlpha=tone==HeroTone.Idle?20:tone==HeroTone.Verified?48:34;
     using(var w1=new GraphicsPath()){
      w1.AddBezier(rf.X-12*k,wy+amp*.65f,rf.X+rf.Width*.28f,wy-amp*1.05f,rf.X+rf.Width*.68f,wy+amp*1.10f,rf.Right+12*k,wy-amp*.45f);
      w1.AddLine(rf.Right+12*k,wy-amp*.45f,rf.Right+12*k,wy+amp*.6f);
      w1.AddBezier(rf.Right+12*k,wy+amp*.6f,rf.X+rf.Width*.66f,wy+amp*1.85f,rf.X+rf.Width*.30f,wy-amp*.10f,rf.X-12*k,wy+amp*1.45f);
      w1.CloseFigure();
      using(var wb=new LinearGradientBrush(new RectangleF(rf.X,wy-amp*1.2f,rf.Width,amp*3.4f),Color.FromArgb(0,accent),Color.FromArgb(waveAlpha,accent),LinearGradientMode.Horizontal)){
       var blend=new ColorBlend(4){
        Colors=new[]{Color.FromArgb(0,accent),Color.FromArgb(waveAlpha,accent),Color.FromArgb((int)(waveAlpha*.75f),accent),Color.FromArgb(0,accent)},
        Positions=new[]{0f,.32f,.68f,1f}
       };
       wb.InterpolationColors=blend;
       g.FillPath(wb,w1);
      }
     }
     using(var w2=new GraphicsPath()){
      w2.AddBezier(rf.X-10*k,wy+amp*.15f,rf.X+rf.Width*.34f,wy+amp*1.25f,rf.X+rf.Width*.72f,wy-amp*.85f,rf.Right+10*k,wy+amp*.35f);
      using(var wp=new Pen(Color.FromArgb(tone==HeroTone.Idle?18:36,Theme.Mix(accent,Color.White,.25f)),1.1f*k))g.DrawPath(wp,w2);
     }
     g.ResetClip();
     Color borderCol=tone==HeroTone.Idle?Theme.Line:Theme.Mix(Theme.Line,accent,tone==HeroTone.Verified?.42f:.34f);
     using(var pen=new Pen(borderCol,1f))g.DrawPath(pen,cardPath);
    }
    g.Restore(saved);
   }
  }

  internal sealed class BridgeStatusStrip:Surface{
   public enum TileIcon{Connection,DnsTls,Route}
   public struct TileData{
    public TileIcon Icon;public string Label;public string Value;public Color Tone;
   }
   readonly TileData[] tiles=new TileData[3];
   public BridgeStatusStrip(){SetStyle(ControlStyles.Selectable,false);TabStop=false;AccessibleRole=AccessibleRole.Grouping;}
   public void SetTiles(TileData a,TileData b,TileData c){
    if(Equals(tiles[0],a)&&Equals(tiles[1],b)&&Equals(tiles[2],c))return;
    tiles[0]=a;tiles[1]=b;tiles[2]=c;
    AccessibleName=string.Format("{0}: {1}; {2}: {3}; {4}: {5}",a.Label,a.Value,b.Label,b.Value,c.Label,c.Value);
    Invalidate();
   }
   public string[] VisibleTexts()=>new[]{tiles[0].Label??"",tiles[0].Value??"",tiles[1].Label??"",tiles[1].Value??"",tiles[2].Label??"",tiles[2].Value??""};
   protected override void OnPaint(PaintEventArgs e){
    var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;float k=K;
    float gap=6f*k,tw=Math.Max(1f,(Width-2f*gap)/3f),th=Math.Max(1f,Height-1f);
    var flags=TextFormatFlags.SingleLine|TextFormatFlags.NoPadding|TextFormatFlags.EndEllipsis;
    using(var capFont=Theme.PaintFont(6.85f,k))
    for(int i=0;i<3;i++){
     var t=tiles[i];
     float x=i*(tw+gap);
     var rect=new RectangleF(x,0,tw-(i==2?1f:0f),th);
     bool muted=t.Tone==Theme.Muted||t.Tone==Theme.TextSub||t.Tone==Color.Empty;
     Color ink=t.Tone==Color.Empty?Theme.Muted:t.Tone;
     Color fill=muted?Theme.Mix(Theme.Field,Theme.Card,.35f):Theme.Mix(Theme.Field,ink,.09f);
     Color rim=muted?Theme.Divider:Theme.Mix(Theme.Divider,ink,.34f);
     using(var p=Theme.Round(rect,Theme.RadiusMd*k))using(var br=new SolidBrush(fill))using(var pen=new Pen(rim,1f)){
      g.FillPath(br,p);g.DrawPath(pen,p);
     }
     float iconSz=14f*k,ix=rect.X+8f*k,iy=rect.Y+(rect.Height-iconSz)/2f;
     DrawMiniIcon(g,t.Icon,new RectangleF(ix,iy,iconSz,iconSz),ink);
     int tx=(int)Math.Ceiling(ix+iconSz+6f*k),tRoom=Math.Max(1,(int)Math.Floor(rect.Right-6f*k-tx));
     int capH=TextRenderer.MeasureText(g,"Ag",capFont,Size.Empty,flags).Height;
     int topY=(int)Math.Round(rect.Y+Math.Max(3f*k,(rect.Height-capH*2.25f)/2f));
     TextRenderer.DrawText(g,t.Label??"",capFont,new Rectangle(tx,topY,tRoom,capH+1),Theme.Muted,flags);
     string val=t.Value??"";
     using(var vf=Theme.Fit(g,val,8f,6.75f,tRoom,true,scale:k)){
      int valH=TextRenderer.MeasureText(g,"Ag",vf,Size.Empty,flags).Height;
      TextRenderer.DrawText(g,val,vf,new Rectangle(tx,topY+capH+(int)(1*k),tRoom,valH+1),ink,flags);
     }
    }
   }
   static void DrawMiniIcon(Graphics g,TileIcon kind,RectangleF box,Color ink){
    var sv=g.Save();var po=g.PixelOffsetMode;g.PixelOffsetMode=PixelOffsetMode.Half;
    float s=box.Width/16f;
    g.TranslateTransform(box.X,box.Y);g.ScaleTransform(s,s);
    using(var pen=new Pen(ink,1.45f){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round})
    using(var fill=new SolidBrush(ink)){
     if(kind==TileIcon.Connection){
      g.FillEllipse(fill,6.8f,6.8f,2.4f,2.4f);
      g.DrawArc(pen,4.2f,4.2f,7.6f,7.6f,-45f,90f);
      g.DrawArc(pen,4.2f,4.2f,7.6f,7.6f,135f,90f);
      g.DrawArc(pen,1.6f,1.6f,12.8f,12.8f,-45f,90f);
      g.DrawArc(pen,1.6f,1.6f,12.8f,12.8f,135f,90f);
     }else if(kind==TileIcon.DnsTls){
      using(var sh=new GraphicsPath()){
       sh.AddBezier(8f,1.8f,10.2f,3.4f,12f,3.6f,13.4f,3.7f);
       sh.AddBezier(13.4f,3.7f,13.4f,9.6f,11.6f,12.4f,8f,14.2f);
       sh.AddBezier(8f,14.2f,4.4f,12.4f,2.6f,9.6f,2.6f,3.7f);
       sh.AddBezier(2.6f,3.7f,4f,3.6f,5.8f,3.4f,8f,1.8f);
       sh.CloseFigure();g.DrawPath(pen,sh);
      }
      g.DrawLines(pen,new[]{new PointF(5.6f,8f),new PointF(7.3f,9.7f),new PointF(10.6f,6.1f)});
     }else{
      g.DrawEllipse(pen,1.8f,10.4f,3.6f,3.6f);
      g.DrawEllipse(pen,6.2f,6.2f,3.6f,3.6f);
      g.DrawEllipse(pen,10.6f,2.0f,3.6f,3.6f);
      g.DrawLine(pen,4.8f,11.0f,6.8f,9.0f);
      g.DrawLine(pen,9.2f,6.8f,11.2f,4.8f);
     }
    }
    g.PixelOffsetMode=po;g.Restore(sv);
   }
  }

  readonly BridgeStatusStrip heroStrip=new BridgeStatusStrip();
  ToolTip heroStripTip;

  sealed class BridgeFonts:IDisposable{
   internal readonly float Scale;
   internal readonly Font Title,CompactTitle,Primary,Secondary,Offer;
   internal readonly Font[] Context;
   internal BridgeFonts(float scale){
    Scale=scale;
    Title=Theme.PaintFont(13.5f,scale,true);CompactTitle=Theme.PaintFont(11.5f,scale,true);
    Primary=Theme.PaintFont(10f,scale,true);Secondary=Theme.PaintFont(9.5f,scale,true);Offer=Theme.PaintFont(9.75f,scale,true);
    Context=new[]{Theme.PaintFont(8.5f,scale),Theme.PaintFont(8f,scale)};
   }
   public void Dispose(){
    Title.Dispose();CompactTitle.Dispose();Primary.Dispose();Secondary.Dispose();Offer.Dispose();
    foreach(var font in Context)font.Dispose();
   }
  }
  BridgeFonts serviceFonts;
  void FitServiceTypography(bool secondaryAction){
   float scale=LayoutScale;
   var previous=serviceFonts;
   if(serviceFonts==null||scale!=serviceFonts.Scale)serviceFonts=new BridgeFonts(scale);
   statusLabel.Font=TextRenderer.MeasureText(statusLabel.Text,serviceFonts.Title).Width>statusLabel.Width?serviceFonts.CompactTitle:serviceFonts.Title;
   int maxSubH=(int)Math.Round(52*scale);
   foreach(var font in serviceFonts.Context){
    subLabel.Font=font;
    if(ContextTextHeight()<=maxSubH)break;
   }
   bridge.Font=secondaryAction?serviceFonts.Secondary:serviceFonts.Primary;
   fixBtn.Font=serviceFonts.Primary;
   altBtn.Font=serviceFonts.Offer;
   if(previous!=serviceFonts)previous?.Dispose();
  }
  int ContextTextHeight()=>subLabel.GetPreferredSize(new Size(Math.Max(1,subLabel.Width),0)).Height;
  internal readonly struct BridgeLayoutInfo{
   public readonly bool SubVisible;public readonly int SubY,SubH,MainY,StripY,HeroBottom,ScopeCapY,ScopeY,ProfileY,ProfileH,SecondY;
   public BridgeLayoutInfo(bool subVis,int subY,int subH,int mainY,int stripY,int heroBottom,int scopeCapY,int scopeY,int profileY,int profileH,int secondY){
    SubVisible=subVis;SubY=subY;SubH=subH;MainY=mainY;StripY=stripY;HeroBottom=heroBottom;ScopeCapY=scopeCapY;ScopeY=scopeY;ProfileY=profileY;ProfileH=profileH;SecondY=secondY;
   }
  }
  internal BridgeLayoutInfo ComputeBridgeLayout(){
   bool hasSub=!string.IsNullOrWhiteSpace(subLabel.Text);
   int subY=96,subH=0,mainY=102;
   if(hasSub){
    float sc=Math.Max(1f,LayoutScale);
    int maxW=subLabel.Width>0?subLabel.Width:(int)Math.Round((W-48)*sc);
    int measuredPx=Math.Max(subLabel.Font.Height,subLabel.GetPreferredSize(new Size(Math.Max(1,maxW),0)).Height);
    subH=Math.Max(16,Math.Min(110,(int)Math.Ceiling(measuredPx/sc)+2));
    mainY=subY+subH+6;
   }
   int stripY=mainY+MainH+8;
   int heroBottom=stripY+HeroStripH+9;
   bool compactSub=hasSub&&subH>24;
   int heroToScope=compactSub?6:8;
   int scopeToProfile=compactSub?6:8;
   int scopeCapY=heroBottom+heroToScope,scopeY=scopeCapY+CapH+CapGap,profileY=scopeY+ScopeH+scopeToProfile;
   float scNow=Math.Max(1f,LayoutScale);
   int pageH=PageBottom+HeaderH;
   if(pages[TabBridge]!=null&&pages[TabBridge].ClientSize.Height>0){
    int actualH=(int)Math.Round(pages[TabBridge].ClientSize.Height/scNow);
    if(actualH>=240)pageH=actualH;
   }
   int bottomMargin=10;
   int availForCard=pageH-bottomMargin-profileY;
   int profileH=Math.Max(134,Math.Min(170,availForCard));
   int cardBottom=profileY+profileH;
   int secondY=cardBottom+6;
   return new BridgeLayoutInfo(hasSub,subY,subH,mainY,stripY,heroBottom,scopeCapY,scopeY,profileY,profileH,secondY);
  }
  internal int BridgeCardUnits=>ComputeBridgeLayout().ProfileH;
  internal void LayoutMainActionButtons(){
   if(exitLagHomeActive)return;
   var page=pages[TabBridge];
   if(page==null||bridge==null)return;
   float scale=LayoutScale;int R(int value)=>(int)Math.Round(value*scale);
   int available=page.ClientSize.Width>0?page.ClientSize.Width:R(W);
   int fullW=Math.Max(1,available-R(28)),leftX=R(14),btnH=R(MainH);
   int mainTop=R(ComputeBridgeLayout().MainY)+page.AutoScrollPosition.Y;
   int minW=R(210),maxBtnW=Math.Max(minW,available-R(48));
   foreach(var action in new[]{bridge,fixBtn,altBtn}){
    if(action==null)continue;
    int targetW=Math.Min(maxBtnW,Math.Max(minW,action.PreferredWidth()));
    int btnX=leftX+(fullW-targetW)/2;
    action.SetBounds(btnX,mainTop,targetW,btnH);
   }
  }
  internal void LayoutBridge(){
   if(exitLagHomeActive){LayoutExitLagHome();return;}
   if(scopeSel==null||pages[TabBridge]==null)return;
   var page=pages[TabBridge];
   float scale=LayoutScale;int R(int value)=>(int)Math.Round(value*scale);
   var lay=ComputeBridgeLayout();
   int extent=lay.ProfileY+lay.ProfileH+10;
   page.AutoScrollMinSize=new Size(0,R(extent));
   int available=page.ClientSize.Width,scroll=page.AutoScrollPosition.Y;
   int logoPx=R(LogoS);
   bigLogo.SetBounds((available-logoPx)/2,R(LogoY)+scroll,logoPx,logoPx);
   statusLabel.SetBounds(R(24),R(StatusY)+scroll,Math.Max(1,available-R(48)),R(24));
   subLabel.Visible=lay.SubVisible;
   subLabel.SetBounds(R(24),R(lay.SubY)+scroll,Math.Max(1,available-R(48)),R(lay.SubH));
   LayoutMainActionButtons();
   heroStrip.SetBounds(R(22),R(lay.StripY)+scroll,Math.Max(1,available-R(44)),R(HeroStripH));
   if(page is BridgeHeroPage hp){
    var heroRect=new Rectangle(R(14),R(HeroY)+scroll,Math.Max(1,available-R(28)),Math.Max(1,R(lay.HeroBottom-HeroY)));
    hp.SetHero(heroRect,ResolveHeroTone());
   }
   if(profileCaption!=null)profileCaption.Visible=false;
   scopeCaption.SetBounds(R(14),R(lay.ScopeCapY)+scroll,Math.Max(1,available-R(28)),R(CapH));
   scopeSel.SetBounds(R(14),R(lay.ScopeY)+scroll,Math.Max(1,available-R(28)),R(ScopeH));
   int customH=customAppsBar!=null&&customAppsBar.Visible?R(34):0;
   if(customAppsBar!=null&&customAppsBar.Visible)customAppsBar.SetBounds(R(14),R(lay.ScopeY+ScopeH+4)+scroll,Math.Max(1,available-R(28)),customH);
   int profTop=R(lay.ProfileY)+customH+(customH>0?R(4):0)+scroll;
   profileSelect.SetBounds(R(14),profTop,Math.Max(1,available-R(28)),R(lay.ProfileH));
   if(customH>0)page.AutoScrollMinSize=new Size(0,profTop-scroll+R(lay.ProfileH+10));
   profileTelemetry.SetBounds(R(14),R(CardHeaderH+8),Math.Max(1,profileSelect.Width-R(28)),Math.Max(1,profileSelect.Height-R(CardHeaderH+16)));
   if(detailsLink!=null){
    int linkH=R(SecondH);
    int stripTop=profileSelect.Bottom;
    int stripBottom=Math.Max(stripTop+linkH+R(8),page.ClientSize.Height+scroll);
    int optical=Math.Max(1,(int)Math.Round(1f*scale));
    int linkTop=Math.Min(stripBottom-linkH-R(2),stripTop+(stripBottom-stripTop-linkH)/2+optical);
    detailsLink.SetBounds(R(14),linkTop,Math.Max(1,available-R(28)),linkH);
   }
  }
  HeroTone ResolveHeroTone(){
   if(busy||Checking)return HeroTone.Busy;
   if(recoveryNeeded||(!isActive&&!altHostsActive&&statusDetail!=null))return HeroTone.Error;
   if(IsBridgeVerified)return HeroTone.Verified;
   if(partialBridge||ServiceHasWarnings||trustRevokedWhileActive||evidenceUncertain||altHostsActive||(needsRestore&&!isActive))return HeroTone.Warning;
   if(isActive)return HeroTone.Applied;
   return HeroTone.Idle;
  }
  LogoBadge ResolveLogoBadge(){
   if(busy||Checking)return LogoBadge.None;
   return ResolveHeroTone() switch{
    HeroTone.Verified=>LogoBadge.Verified,
    HeroTone.Applied=>LogoBadge.Applied,
    HeroTone.Warning=>LogoBadge.Warning,
    HeroTone.Error=>LogoBadge.Error,
    _=>LogoBadge.Off
   };
  }
  void UpdateHeroStrip(bool showDetails){
   bool checkedReady=IsBridgeVerified;
   bool freshConnectCheck=isActive&&checksPassed&&!evidenceUncertain&&networkEvidenceUtc!=default&&DateTime.UtcNow-networkEvidenceUtc<Doctor.Freshness;
   bool netErr=!isActive&&statusDetail!=null&&(lastCode.Contains("TLS")||lastCode.Contains("DNS")||lastCode.Contains("DOH")||lastCode.Contains("BOGUS")||lastCode.Contains("PROVIDER"));
   string connVal;Color connTone;
   if(busy||Checking){connVal=L.T("Проверяю…");connTone=Theme.StatusInfo;}
   else if(checkedReady){connVal=L.T("Активно");connTone=Theme.Green;}
   else if(recoveryNeeded||(needsRestore&&!isActive)){connVal=L.T("Требует починки");connTone=Theme.Red;}
   else if(isActive&&(partialBridge||ServiceHasWarnings||trustRevokedWhileActive)){connVal=L.T("Частично");connTone=Theme.Amber;}
   else if(isActive){connVal=L.T("Включено");connTone=Theme.StatusInfo;}
   else if(altHostsActive&&!needsRestore){connVal=L.T("Запасной");connTone=Theme.Amber;}
   else if(statusDetail!=null){connVal=L.T("Ошибка");connTone=Theme.Red;}
   else{connVal=L.T("Отключено");connTone=Theme.Muted;}

   string dnsVal;Color dnsTone;
   if(busy||Checking){dnsVal=L.T("Проверяю…");dnsTone=Theme.StatusInfo;}
   else if(checkedReady){dnsVal=L.T("Проверено");dnsTone=Theme.Green;}
   else if(isActive&&ServiceHasWarnings){dnsVal=L.T("Замечания");dnsTone=Theme.Amber;}
   else if(isActive&&trustRevokedWhileActive){dnsVal=L.T("Устарело");dnsTone=Theme.Amber;}
   else if(freshConnectCheck){dnsVal=L.T("Проверено");dnsTone=Theme.Green;}
   else if(isActive){dnsVal=L.T("Без проверки");dnsTone=Theme.Amber;}
   else if(altHostsActive&&!needsRestore){dnsVal=L.T("Без проверки");dnsTone=Theme.Amber;}
   else if(netErr){dnsVal=L.T("Сбой");dnsTone=Theme.Red;}
   else{dnsVal=L.T("Без проверки");dnsTone=Theme.Muted;}

   string routeVal;Color routeTone;
   if(busy||Checking){routeVal=L.T("Обновление…");routeTone=Theme.StatusInfo;}
   else if(recoveryNeeded||(needsRestore&&!isActive)){routeVal=L.T("Не завершён");routeTone=Theme.Red;}
   else if(isActive&&partialBridge){routeVal=L.T("Частичный");routeTone=Theme.Amber;}
   else if(isActive){
    routeVal=WindowsCapabilities.NativeDohSupported?(L.En?"Via bridge":"Через мост"):"NRPT · DNS";
    routeTone=checkedReady?Theme.Green:(ServiceHasWarnings||trustRevokedWhileActive?Theme.Amber:Theme.StatusInfo);
   }else if(altHostsActive&&!needsRestore){routeVal=L.T("Через hosts");routeTone=Theme.Amber;}
   else if(HasBlockingPolicyConflict){routeVal=L.T("Конфликт");routeTone=Theme.Red;}
   else{routeVal=L.T("Прямой");routeTone=Theme.Muted;}

   heroStrip.SetTiles(
    new BridgeStatusStrip.TileData{Icon=BridgeStatusStrip.TileIcon.Connection,Label=L.T("Соединение"),Value=connVal,Tone=connTone},
    new BridgeStatusStrip.TileData{Icon=BridgeStatusStrip.TileIcon.DnsTls,Label="DNS / TLS",Value=dnsVal,Tone=dnsTone},
    new BridgeStatusStrip.TileData{Icon=BridgeStatusStrip.TileIcon.Route,Label=L.T("Маршрут"),Value=routeVal,Tone=routeTone}
   );
   heroStrip.Cursor=showDetails?Cursors.Hand:Cursors.Default;
   heroStripTip?.SetToolTip(heroStrip,heroStrip.AccessibleName);
  }
  
  

  readonly PillButton serviceDoctor=new PillButton(),benchLogs=new PillButton();
  ToolStripMenuItem trayDoctor;
  DoctorReport serviceReport;string serviceContext;long serviceRevision;
  bool doctorRunning;CancellationTokenSource doctorCts;
  string observedCatalogRevision;
  string CatalogEvidenceRevision()=>diagnosticUi.CatalogRevision();
  [StructLayout(LayoutKind.Sequential)]struct ServiceClientRect{public int Left,Top,Right,Bottom;}
  [DllImport("user32.dll")]static extern bool GetClientRect(IntPtr window,out ServiceClientRect rectangle);
  readonly System.Collections.Generic.Dictionary<Control,int> pageDesignWidths=new System.Collections.Generic.Dictionary<Control,int>();
  void RememberPageWidths(){for(int i=1;i<pages.Length;i++)foreach(Control child in pages[i].Controls)pageDesignWidths[child]=child.Width;}
  bool CurrentServiceReport=>serviceReport!=null&&serviceRevision==Volatile.Read(ref evidenceSerial)&&serviceContext==HealthContext()&&serviceReport.Utc<=DateTime.UtcNow&&DateTime.UtcNow-serviceReport.Utc<Doctor.Freshness;
  bool ServiceReady=>!busy&&!recoveryNeeded&&!evidenceUncertain&&!trustRevokedWhileActive&&!partialBridge&&CurrentServiceReport&&(serviceReport.Readiness.State==ReadinessState.Ready||serviceReport.Readiness.State==ReadinessState.LikelyReady)&&serviceReport.Readiness.Completeness==EvidenceCompleteness.Complete&&serviceReport.Readiness.Required>0&&serviceReport.Readiness.Confirmed==serviceReport.Readiness.Required;
  void BuildServiceStatus(Panel page){
   var diagnostics=pages[TabBench];
   Btn(diagnostics,benchLogs,L.T("Логи"),new Rectangle(22+(W-36)/2,PageBottom-HeaderH-44,(W-36)/2,36),Theme.Raised,ShowLogs);
   benchLogs.Icon=IconKind.Terminal;benchLogs.Subtle=false;benchLogs.Font=benchRun.Font;
   BtnAsync(logsPanel,serviceDoctor,L.T("Диагностика"),new Rectangle(14,PageBottom-HeaderH-42,(W-36)/2,34),Theme.Soft,()=>DoctorAsync());
   serviceDoctor.Icon=IconKind.Pulse;serviceDoctor.Font=Theme.F(8.5f,true);
   bridge.AccessibleName=L.T("Основная команда");scopeSel.AccessibleName=L.T("Сервисы");profileSelect.AccessibleName=L.T("Провайдер");
   bridge.AccessibleRole=AccessibleRole.PushButton;serviceDoctor.AccessibleRole=AccessibleRole.PushButton;benchLogs.AccessibleRole=AccessibleRole.PushButton;
   scopeSel.AccessibleRole=AccessibleRole.Grouping;profileSelect.AccessibleRole=AccessibleRole.ComboBox;
   bridge.TabIndex=0;scopeSel.TabIndex=1;profileSelect.TabIndex=2;benchLogs.TabIndex=3;
   LayoutBench();
   UpdateServiceStatus();
   FitServiceViewport();
  }
  // Windows can cap a fixed form to the monitor while WinForms still caches the
  // requested DPI-scaled ClientSize. Use the actual client rectangle and keep
  // every page scrollable; the navigation bar always remains reachable.
  void FitServiceViewport(){
   if(!IsHandleCreated||nav==null||!GetClientRect(Handle,out var rect))return;
   float scale=LayoutScale;int R(int value)=>(int)Math.Round(value*scale);
   int navW=R(NavW);
   nav.SetBounds(0,0,navW,Math.Max(100,rect.Bottom));
   nav.BringToFront();LayoutChrome(scale,rect.Right);
   int areaW=Math.Max(R(320),rect.Right-navW);
   int bottom=Math.Max(100,rect.Bottom);
   for(int i=0;i<pages.Length;i++){
    var page=pages[i];if(page==null)continue;
    page.AutoScroll=true;
    int top=R(ChromeH+(i==TabBridge?0:HeaderH));
    int pageH=bottom-top-(i==TabBridge?0:R(HeaderH));
    page.SetBounds(navW,top,areaW,Math.Max(80,pageH));
    if(i!=TabBridge){
     void FitWidths(){
      int edge=page.ClientSize.Width-R(14);
      foreach(Control child in page.Controls)if(pageDesignWidths.TryGetValue(child,out var width))child.Width=Math.Max(1,Math.Min(Math.Max(R(width),edge-child.Left),edge-child.Left));
     }
     if(i==TabSettings){
      LayoutSettings();
     }else if(i==TabInfo){
      int width=page.ClientSize.Width;
      LayoutInfo();
      if(page.ClientSize.Width!=width)LayoutInfo();
     }else if(i==TabPatch){
      page.AutoScrollMinSize=Size.Empty;FitWidths();int need=LayoutPatch();
      if(need>page.ClientSize.Height){page.AutoScrollMinSize=new Size(0,need);FitWidths();LayoutPatch();}
     }else if(i==TabBench){
      LayoutBench();
     }else{
      FitWidths();
     }
    }
    if(i==TabBridge)LayoutBridge();
   }
   int overlayW=Math.Max(1,areaW-R(28));
   int overlayH=Math.Max(R(220),bottom-R(ChromeH+20));
   foreach(var overlay in new[]{detailsPanel,browserPanel,appDetailPanel})if(overlay!=null){
    overlay.Left=navW+R(14);overlay.Top=R(ChromeH+10);overlay.Width=overlayW;
    if(overlay!=detailsPanel){
     overlay.AutoScroll=true;
     overlay.AutoScrollMinSize=new Size(0,R(PageBottom-20));
     overlay.Height=overlayH;
    }
   }
   if(appDetailPanel!=null&&appDetailPanel.Visible)LayoutAppDetail();
   FitDiagnostic();
   FitLogs();
   if(detailsPanel!=null&&detailsBox!=null){
    detailsPanel.Height=overlayH;
    detailsClose.Bounds=new Rectangle(Math.Max(R(18),detailsPanel.Width-R(18)-R(92)),R(12),R(92),R(28));
    detailsTitle.Bounds=new Rectangle(R(18),R(12),Math.Max(1,detailsClose.Left-R(26)),R(26));
    detailsCopy.Bounds=new Rectangle(R(18),detailsPanel.Height-R(46),Math.Max(1,detailsPanel.Width-R(36)),R(34));
    if(detailsBody!=null){
     detailsBody.Bounds=new Rectangle(R(18),R(48),Math.Max(1,detailsPanel.Width-R(36)),Math.Max(R(40),detailsCopy.Top-R(10)-R(48)));
     LayoutDetailsBox();
    }else{
     detailsBox.Height=Math.Max(R(40),detailsCopy.Top-R(10)-detailsBox.Top);
    }
    detailsScroll?.SyncFromTarget();
    LayoutDetailsActions();
   }
  }
  protected override void OnSizeChanged(EventArgs e){
   base.OnSizeChanged(e);FitServiceViewport();
   if(IsHandleCreated&&!IsDisposed)BeginInvoke(new Action(()=>{if(!IsDisposed)UpdateButtons();}));
  }
  protected override void OnShown(EventArgs e){
   PerfLog.Mark("form shown");
   try{base.OnShown(e);FixWindowSize();FitServiceViewport();UpdateButtons();}
   finally{PublishFirstFrame();}
   if(windowSession.Interactive)_=RefreshInstalledAppsAsync();
   if(PerfLog.On){
    EventHandler idle=null;
    idle=(_,__)=>{Application.Idle-=idle;PerfLog.Mark("first idle after shown");};
    Application.Idle+=idle;
   }
  }
  protected override void OnDpiChanged(DpiChangedEventArgs e){
   base.OnDpiChanged(e);
   if(IsHandleCreated&&!IsDisposed)BeginInvoke(new Action(()=>{if(!IsDisposed){FixWindowSize();FitServiceViewport();UpdateButtons();}}));
  }
  void UpdateServiceStatus(){
   string revision=CatalogEvidenceRevision();
   if(observedCatalogRevision!=null&&observedCatalogRevision!=revision){
    Interlocked.Increment(ref evidenceSerial);opSerial++;checksPassed=false;networkEvidenceUtc=default;speed=null;evidenceUncertain=needsRestore;
    serviceReport=null;offer=null;
   }
   observedCatalogRevision=revision;
   scopeSel.AccessibleName=L.T("Сервисы");profileSelect.AccessibleName=L.T("Провайдер");
   serviceDoctor.Enabled=!busy&&!doctorRunning;
   diagnosticView?.SetRunning(busy||doctorRunning);
   if(trayDoctor!=null){trayDoctor.Text=L.T("Диагностика (F6)");trayDoctor.Enabled=serviceDoctor.Enabled;}
  }
  void AddServiceTray(ContextMenuStrip menu){
   trayDoctor=new ToolStripMenuItem();trayDoctor.Click+=async(_,__)=>{ShowWindow();await DoctorAsync();};
   menu.Items.Add(trayDoctor);
  }
  async Task DoctorAsync(){
   if(busy||doctorRunning||IsDisposed||!diagnosticUi.CanRunDoctor)return;
   nav.Selected=TabBench;
   doctorRunning=true;
   try{
    UpdateButtons();if(windowSession.Interactive)ShowDiagnostic();
    int operationAtStart=opSerial;
    var captured=CaptureDiagnosticContext();
    using var cts=CancellationTokenSource.CreateLinkedTokenSource(lifeCts.Token);
    doctorCts=cts;cts.CancelAfter(TimeSpan.FromSeconds(45));
    var report=await diagnosticUi.RunDoctorAsync(cts.Token);
    if(IsDisposed)return;
    // Even a no-change operation supersedes in-flight evidence from before it.
    if(cts.IsCancellationRequested||busy||operationAtStart!=opSerial||captured.Revision!=Volatile.Read(ref evidenceSerial)||captured.Context!=HealthContext()){
     if(windowSession.Interactive&&diagnosticPanel.Visible)ShowDiagnostic(null,L.En?"Context changed · run the check again":"Условия изменились · повторите проверку");
     return;
    }
    serviceReport=report;serviceContext=captured.Context;serviceRevision=captured.Revision;
    if(windowSession.Interactive&&diagnosticPanel.Visible)ShowDiagnostic(report);
   }catch(OperationCanceledException){if(windowSession.Interactive&&!IsDisposed&&diagnosticPanel.Visible)ShowDiagnostic(null,L.En?"Check cancelled":"Проверка отменена");}catch(Exception e){if(!IsDisposed){Log("Doctor: "+e.Message);if(windowSession.Interactive&&diagnosticPanel.Visible)ShowDiagnostic(null,L.En?"Check failed · see Logs":"Проверка не завершена · см. Логи");}}
   finally{doctorCts=null;doctorRunning=false;if(!IsDisposed)UpdateButtons();}
  }
  
  
  
  
  
  
 }
}
