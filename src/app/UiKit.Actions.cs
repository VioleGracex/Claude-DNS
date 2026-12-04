using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;

namespace AntigravityGeminiDns {

 internal sealed partial class PillButton:Surface{
  public bool OrbitToggle;public bool OrbitBusy;public Color OrbitInk=Theme.Muted;
  Color orbitFrom=Theme.Muted;Anim orbitFade;
  float orbitAngle;long orbitTick;bool orbitRunning;
  public void SetOrbit(bool waiting,Color ink){
   if(orbitFade==null)orbitFade=new Anim(this,1f,Theme.StatusMs);
   if(OrbitInk!=ink){orbitFrom=Theme.Mix(orbitFrom,OrbitInk,orbitFade.Value);OrbitInk=ink;orbitFade.To(0,true);orbitFade.To(1);}
   OrbitBusy=waiting;
   if(waiting&&!orbitRunning&&Motion.Enabled){orbitRunning=true;orbitTick=Stopwatch.GetTimestamp();Motion.Run(OrbitStep);}
   Invalidate();
  }
  bool OrbitStep(){
   if(IsDisposed||!OrbitBusy||!Visible||FindForm()?.WindowState==FormWindowState.Minimized){orbitRunning=false;return false;}
   long now=Stopwatch.GetTimestamp();orbitAngle+=(float)((now-orbitTick)*240d/Stopwatch.Frequency);orbitTick=now;Invalidate();return true;
  }
  protected override void OnVisibleChanged(EventArgs e){base.OnVisibleChanged(e);if(Visible&&OrbitBusy)SetOrbit(true,OrbitInk);}
  protected override void OnSizeChanged(EventArgs e){
   base.OnSizeChanged(e);
   if(!OrbitToggle||Width<=0||Height<=0)return;
   using(var path=new GraphicsPath()){
    float diameter=Math.Min(Width,Height)-1;
    path.AddEllipse((Width-diameter)/2,(Height-diameter)/2,diameter,diameter);
    var previous=Region;Region=new Region(path);previous?.Dispose();
   }
  }
  public Color Fill=Theme.Accent;Color fromFill=Theme.Accent;readonly Anim hoverA,downA,fillA;
  public PillButton(){Cursor=Cursors.Hand;Font=Theme.F(10,true);ForeColor=Color.White;hoverA=new Anim(this,0f,Theme.HoverMs);downA=new Anim(this,0f,Theme.PressMs);fillA=new Anim(this,1f,Theme.ColorMs);}
  // The label is kept here, not in the native window text: a button is only painted, and the native text of a window created late came back empty.
  string label="";
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public override string Text{get=>label;set{value=value??"";if(label==value)return;label=value;AccessibleName=value;OnTextChanged(EventArgs.Empty);}}
  Color CurrentFill=>Theme.Mix(fromFill,Fill,fillA.Value);
  public void SetFill(Color c){if(c==Fill)return;fromFill=CurrentFill;Fill=c;fillA.To(0f,true);fillA.To(1f);}
  protected override void OnMouseEnter(EventArgs e){if(Enabled)hoverA.To(1f);base.OnMouseEnter(e);}
  protected override void OnMouseLeave(EventArgs e){hoverA.To(0f);downA.To(0f);base.OnMouseLeave(e);}
  protected override void OnMouseDown(MouseEventArgs e){if(Enabled)downA.To(1f,!OrbitToggle);base.OnMouseDown(e);}
  protected override void OnMouseUp(MouseEventArgs e){downA.To(0f);base.OnMouseUp(e);}
  protected override void OnEnabledChanged(EventArgs e){if(!Enabled){hoverA.To(0f,true);downA.To(0f,true);}Cursor=Enabled?Cursors.Hand:Cursors.Default;Invalidate();base.OnEnabledChanged(e);}
  protected override void OnTextChanged(EventArgs e){AccessibleName=Text;Invalidate();base.OnTextChanged(e);}
  protected override bool IsInputKey(Keys k)=>k==Keys.Space||k==Keys.Enter||base.IsInputKey(k);
  protected override void OnKeyDown(KeyEventArgs e){if(OrbitToggle&&Enabled&&(e.KeyCode==Keys.Space||e.KeyCode==Keys.Enter))downA.To(1f);base.OnKeyDown(e);}
  protected override void OnKeyUp(KeyEventArgs e){if(e.KeyCode==Keys.Space||e.KeyCode==Keys.Enter){downA.To(0f);if(Enabled)OnClick(EventArgs.Empty);}base.OnKeyUp(e);}
  // Icon: unified 16-grid vector icon drawn before the text. Glyph: legacy icon-font character fallback.
  // Subtle: a quiet tinted button (dark fill, hairline border, coloured text) for an action that is available but should not shout.
  string glyph;bool subtle;IconKind icon;
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public string Glyph{get=>glyph;set{if(glyph!=value){glyph=value;Invalidate();}}}
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public IconKind Icon{get=>icon;set{if(icon!=value){icon=value;Invalidate();}}}
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public bool Subtle{get=>subtle;set{if(subtle!=value){subtle=value;Invalidate();}}}
  const TextFormatFlags One=TextFormatFlags.SingleLine|TextFormatFlags.NoPadding;
  Font GlyphFont()=>new Font(Theme.IconFont,Font.SizeInPoints*.98f);
  float IconBoxSize()=>Math.Clamp(Font.SizeInPoints*1.45f,12f,16f)*K;
  float RadiusUnits()=>Height>=36*K?Theme.RadiusCtrl:Theme.RadiusMd;
  // Width the content needs in device pixels (text, icon/glyph, side padding); used to size the centred main button.
  public int PreferredWidth(){
   int w=TextRenderer.MeasureText(Text??"",Font,Size.Empty,One).Width;
   if(icon!=IconKind.None)w+=(int)Math.Ceiling(IconBoxSize())+(Text.Length>0?(int)(8*K):0);
   else if(!string.IsNullOrEmpty(Glyph))using(var gf=GlyphFont())w+=TextRenderer.MeasureText(Glyph,gf,Size.Empty,One).Width+(int)(9*K);
   return w+(int)(52*K);
  }

  protected override void OnPaint(PaintEventArgs e){
   var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;float k=K;
   if(OrbitToggle){
    float size=Math.Min(Width,Height)-10*k,press=3*k*downA.Value;
    var circle=new RectangleF((Width-size)/2+press,(Height-size)/2+press,size-2*press,size-2*press);
    using(var fill=new SolidBrush(Theme.Mix(Theme.Card,Theme.Soft,hoverA.Value)))g.FillEllipse(fill,circle);
    var circleInk=Theme.Mix(Theme.Mix(orbitFrom,OrbitInk,orbitFade?.Value??1f),Theme.Text,.22f*hoverA.Value);
    using(var pen=new Pen(Theme.Mix(Theme.Line,circleInk,.5f),2*k))g.DrawEllipse(pen,circle);
    using(var pen=new Pen(circleInk,3*k){StartCap=LineCap.Round,EndCap=LineCap.Round}){
     if(OrbitBusy)g.DrawArc(pen,circle,orbitAngle-90,95);else g.DrawEllipse(pen,circle);
    }
    Branding.DrawLogo(g,circle.X+size*.18f,circle.Y+size*.18f,circle.Width*.64f,OrbitInk==Theme.Green?1f:0f,-1,0,false);
    if(Focused&&ShowFocusCues)using(var pen=new Pen(Theme.Focus,2*k)){circle.Inflate(4*k,4*k);g.DrawEllipse(pen,circle);}
    return;
   }
   Color b=CurrentFill,ink=ForeColor,edge=Color.Empty,c;
   if(Theme.HighContrast){
    c=!Enabled?SystemColors.Control:downA.Value>.5f?SystemColors.Highlight:SystemColors.ButtonFace;
    ink=!Enabled?SystemColors.GrayText:downA.Value>.5f?SystemColors.HighlightText:SystemColors.ControlText;
    edge=!Enabled?SystemColors.GrayText:SystemColors.ControlText;
   }else if(!Enabled){
    c=subtle?Theme.Mix(Theme.Disabled,b,.08f):Theme.Disabled;
    ink=ForeColor==Theme.MutedDim?Theme.MutedDim:Theme.Mix(Theme.Muted,Theme.Disabled,.12f);
    edge=subtle?Theme.Mix(Theme.Line,b,.20f):Theme.Line;
   }else if(subtle){
    c=Theme.Mix(Theme.Mix(b,Theme.Bg,.82f),b,.16f*hoverA.Value);
    c=Theme.Mix(c,Color.Black,.14f*downA.Value);
    edge=Theme.Mix(b,Theme.Bg,.38f-.16f*hoverA.Value);
    ink=ForeColor!=Color.White&&ForeColor!=Theme.Text?ForeColor:Theme.Mix(b,Color.White,.55f);
   }else if(b==Theme.Accent){
    Color hovered=Theme.Mix(Theme.Accent,Theme.AccentHover,hoverA.Value);
    c=Theme.Mix(hovered,Theme.AccentPressed,downA.Value);
    ink=Theme.ActionOn;
    edge=Theme.Mix(c,Theme.ActionOn,.08f);
   }else if(b==Theme.Danger){
    Color hovered=Theme.Mix(Theme.Danger,Theme.DangerHover,hoverA.Value);
    c=Theme.Mix(hovered,Theme.DangerPressed,downA.Value);
    ink=Theme.ActionOn;
    edge=Theme.Mix(c,Theme.ActionOn,.08f);
   }else if(b==Theme.Raised){
    Color hovered=Theme.Mix(Theme.Raised,Theme.NeutralHover,hoverA.Value);
    c=Theme.Mix(hovered,Theme.NeutralPressed,downA.Value);
    ink=Theme.Text;
    edge=Theme.Mix(Theme.Line,Theme.BorderStrong,hoverA.Value);
   }else{
    Color hoverTint=b==Theme.GreenSolid?Theme.Green:b==Theme.AmberSolid?Theme.Amber:Theme.BorderStrong;
    Color hovered=Theme.Mix(b,hoverTint,.22f*hoverA.Value);
    Color pressTarget=b==Theme.GreenSolid?Theme.GreenPressed:b==Theme.AmberSolid?Theme.AmberPressed:Theme.Mix(b,Color.Black,.20f);
    c=Theme.Mix(hovered,pressTarget,downA.Value);
    edge=Theme.Mix(c,Color.White,.08f);
   }
   float radUnits=RadiusUnits();
   float rad=Math.Min(Height/2f,radUnits*k);
   using(var p=Theme.Round(new RectangleF(.5f,.5f,Math.Max(1,Width-2),Math.Max(1,Height-2)),rad)){
    using(var br=new SolidBrush(c))g.FillPath(br,p);
    if(edge!=Color.Empty)using(var pen=new Pen(edge,1f))g.DrawPath(pen,p);
   }
   if(ShowFocusCues)Theme.FocusRing(g,this,radUnits);
   var flags=TextFormatFlags.VerticalCenter|One;
   if(icon!=IconKind.None){
    float sz=IconBoxSize();
    if(string.IsNullOrEmpty(Text)){
     Icons.Draw(g,icon,new RectangleF((Width-sz)/2f,(Height-sz)/2f,sz,sz),ink);
     return;
    }
    int tw=TextRenderer.MeasureText(g,Text,Font,Size.Empty,One).Width,iw=(int)Math.Ceiling(sz),gap=(int)(8*k);
    int total=iw+gap+tw,x0=Math.Max((int)(12*k),(Width-total)/2);
    Icons.Draw(g,icon,new RectangleF(x0,(Height-sz)/2f,sz,sz),ink);
    TextRenderer.DrawText(g,Text,Font,new Rectangle(x0+iw+gap,0,Math.Max(0,Width-(x0+iw+gap)-(int)(12*k)),Height),ink,flags|TextFormatFlags.EndEllipsis);
    return;
   }
   if(string.IsNullOrEmpty(Glyph)){TextRenderer.DrawText(g,Text,Font,new Rectangle(0,0,Width,Height),ink,flags|TextFormatFlags.HorizontalCenter|TextFormatFlags.EndEllipsis);return;}
   // glyph and text are centred together as one group
   using(var gf=GlyphFont()){
    int tw=TextRenderer.MeasureText(g,Text??"",Font,Size.Empty,One).Width,gw=TextRenderer.MeasureText(g,Glyph,gf,Size.Empty,One).Width,gap=(int)(9*k);
    int total=gw+gap+tw,x0=Math.Max((int)(12*k),(Width-total)/2);
    TextRenderer.DrawText(g,Glyph,gf,new Rectangle(x0,0,gw,Height),ink,flags);
    TextRenderer.DrawText(g,Text,Font,new Rectangle(x0+gw+gap,0,Math.Max(0,Width-(x0+gw+gap)-(int)(12*k)),Height),ink,flags|TextFormatFlags.EndEllipsis);
   }
  }
 }

 internal sealed class ToggleRow:Surface{
  bool on;readonly Anim onA;string sub;IconKind icon;bool divider;Color subColor=Theme.Muted;
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public bool ShowIconTile{get;set;}=true;
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public bool Checked{get=>on;set{if(on!=value){on=value;onA.To(on?1f:0f);AccessibilityNotifyClients(AccessibleEvents.StateChange,-1);CheckedChanged?.Invoke(this,EventArgs.Empty);}}}
  // Optional second line (what the switch does), an icon on the left and a hairline under the row (rows inside one card).
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public string Subtitle{get=>sub;set{if(sub!=value){sub=value;Invalidate();}}}
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public Color SubtitleColor{get=>subColor;set{if(subColor!=value){subColor=value;Invalidate();}}}
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public IconKind Icon{get=>icon;set{icon=value;Invalidate();}}
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public bool Divider{get=>divider;set{divider=value;Invalidate();}}
  public event EventHandler CheckedChanged;
  protected override AccessibleObject CreateAccessibilityInstance()=>new ToggleAccessible(this);
  sealed class ToggleAccessible:ControlAccessibleObject{
   readonly ToggleRow owner;public ToggleAccessible(ToggleRow c):base(c){owner=c;}
   public override AccessibleStates State=>base.State|(owner.Checked?AccessibleStates.Checked:AccessibleStates.None);
   public override string Value {get=>owner.Checked?"On":"Off";set{}}
   public override string DefaultAction=>L.En?"Toggle":"Переключить";
   public override void DoDefaultAction(){if(owner.Enabled)owner.Checked=!owner.Checked;}
  }
  public ToggleRow(){AccessibleRole=AccessibleRole.CheckButton;Cursor=Cursors.Hand;Font=Theme.F(9);Height=40;onA=new Anim(this,0f,160);}
  protected override void OnClick(EventArgs e){if(Enabled)Checked=!Checked;base.OnClick(e);}
  protected override void OnEnabledChanged(EventArgs e){Cursor=Enabled?Cursors.Hand:Cursors.Default;Invalidate();base.OnEnabledChanged(e);}
  protected override void OnTextChanged(EventArgs e){AccessibleName=Text;Invalidate();base.OnTextChanged(e);}
  protected override bool IsInputKey(Keys k)=>k==Keys.Space||base.IsInputKey(k);
  protected override void OnKeyUp(KeyEventArgs e){if(e.KeyCode==Keys.Space&&Enabled)Checked=!Checked;base.OnKeyUp(e);}
  protected override void OnPaint(PaintEventArgs e){
   var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;float k=K,v=onA.Value;
   int left=RowKit.Icon(g,icon,k,Height,Enabled,ShowIconTile);
   float w=40*k,h=22*k,x=Width-w-2*k,y=(Height-h)/2f;
   RowKit.Texts(g,Text,sub,Font,new Rectangle(left,0,Math.Max(1,(int)(x-left-8*k)),Height),Enabled?Theme.Text:Theme.Muted,Enabled?subColor:Theme.MutedDim,k);
   Color trackFill=Enabled?Theme.Mix(Theme.TrackOff,Theme.Accent,v):Theme.TrackDisabled;
   using(var p=Theme.Round(new RectangleF(x,y,w,h),h/2f)){
    using(var b=new SolidBrush(trackFill))g.FillPath(b,p);
    if(!Enabled||v<0.5f)using(var pen=new Pen(Enabled?Theme.Line:Theme.Divider,1f))g.DrawPath(pen,p);
   }
   float d=h-6*k,kx=x+3*k+(w-d-6*k)*v;
   using(var b=new SolidBrush(Enabled?Color.White:Theme.KnobDisabled))g.FillEllipse(b,kx,y+3*k,d,d);
   if(divider)RowKit.Divider(g,left,Width,Height,k);
   if(ShowFocusCues)Theme.FocusRing(g,this,Theme.RadiusMd);
  }
 }

 internal enum IconKind{None,Power,Tray,Minimize,Bell,Globe,Server,Compass,Download,Shield,Patch,Cli,Refresh,Copy,Search,Pulse,Stopwatch,Sliders,Terminal,Wrench,Info,Back}

 internal enum ChevronDirection{Right,Down,Left,Up}

 // Line icons of one family: a 16-unit grid, 1.5 stroke, round caps and joins, about 12 units of ink. Each is drawn symmetrically about the middle of
 // the grid; Nudge only corrects the few shapes that carry more ink on one side (the bell, the cli prompt), measured by the self-test on the real pixels.
 internal static class Icons{
  public static PointF Nudge(IconKind k){
   switch(k){
    case IconKind.Bell:return new PointF(0f,-.35f);
    case IconKind.Download:return new PointF(0f,-1f);
    case IconKind.Cli:return new PointF(1.3f,-1.4f);
    case IconKind.Search:return new PointF(.6f,.5f);
    case IconKind.Refresh:return new PointF(-.3f,0f);
    case IconKind.Wrench:return new PointF(-.6f,.5f);
    case IconKind.Stopwatch:return new PointF(0f,.4f);
    case IconKind.Back:return new PointF(.85f,0f);
    default:return PointF.Empty;
   }
  }
  public static void DrawChevron(Graphics g,RectangleF box,Color ink,ChevronDirection dir=ChevronDirection.Right,float stroke=1.6f){
   float cx=box.X+box.Width/2f,cy=box.Y+box.Height/2f,r=Math.Min(box.Width,box.Height)*.28f;
   DrawChevron(g,cx,cy,r,ink,dir,stroke);
  }
  public static void DrawChevron(Graphics g,float cx,float cy,float halfSize,Color ink,ChevronDirection dir=ChevronDirection.Right,float stroke=1.6f){
   var old=g.SmoothingMode;g.SmoothingMode=SmoothingMode.AntiAlias;
   PointF[] pts;
   switch(dir){
    case ChevronDirection.Down:pts=new[]{new PointF(cx-halfSize,cy-halfSize*.5f),new PointF(cx,cy+halfSize*.5f),new PointF(cx+halfSize,cy-halfSize*.5f)};break;
    case ChevronDirection.Up:pts=new[]{new PointF(cx-halfSize,cy+halfSize*.5f),new PointF(cx,cy-halfSize*.5f),new PointF(cx+halfSize,cy+halfSize*.5f)};break;
    case ChevronDirection.Left:pts=new[]{new PointF(cx+halfSize*.5f,cy-halfSize),new PointF(cx-halfSize*.5f,cy),new PointF(cx+halfSize*.5f,cy+halfSize)};break;
    default:pts=new[]{new PointF(cx-halfSize*.5f,cy-halfSize),new PointF(cx+halfSize*.5f,cy),new PointF(cx-halfSize*.5f,cy+halfSize)};break;
   }
   using(var pen=new Pen(ink,stroke){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round})g.DrawLines(pen,pts);
   g.SmoothingMode=old;
  }
  public static void Draw(Graphics g,IconKind kind,RectangleF box,Color ink){
   if(kind==IconKind.None||box.Width<=0||box.Height<=0)return;
   var saved=g.Save();var sm=g.SmoothingMode;var po=g.PixelOffsetMode;g.SmoothingMode=SmoothingMode.AntiAlias;g.PixelOffsetMode=PixelOffsetMode.Half;   // Half: coordinates are pixel edges, so a shape centred on the tile is centred on its pixels
   float s=box.Width/16f;var nd=Nudge(kind);
   g.TranslateTransform(box.X,box.Y);g.ScaleTransform(s,s);g.TranslateTransform(nd.X,nd.Y);
   using(var pen=new Pen(ink,1.5f){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round})using(var fill=new SolidBrush(ink)) {
    switch(kind) {
     case IconKind.Power:
      g.DrawArc(pen,new RectangleF(3f,3.4f,10f,10f),-55f,290f);
      g.DrawLine(pen,8f,1.9f,8f,7.4f);
      break;
     case IconKind.Tray:   // a window over its taskbar, with one small icon in the tray corner
      using(var p=Theme.Round(new RectangleF(1.5f,2.5f,13f,11f),2.2f))g.DrawPath(pen,p);
      g.DrawLine(pen,1.5f,10f,14.5f,10f);
      g.FillEllipse(fill,10.6f,11.05f,1.9f,1.9f);
      break;
     case IconKind.Minimize:   // a window with a chevron that folds it away
      using(var p=Theme.Round(new RectangleF(1.5f,2.5f,13f,11f),2.2f))g.DrawPath(pen,p);
      g.DrawLine(pen,1.5f,5.9f,14.5f,5.9f);
      g.DrawLines(pen,new[]{new PointF(5.4f,8.4f),new PointF(8f,11f),new PointF(10.6f,8.4f)});
      break;
     case IconKind.Bell:
      using(var bell=new GraphicsPath()){
       bell.AddBezier(3.2f,11.2f,4.4f,10.2f,4.6f,8.8f,4.6f,6.6f);
       bell.AddBezier(4.6f,6.6f,4.6f,4.4f,6.1f,3.3f,8f,3.3f);
       bell.AddBezier(8f,3.3f,9.9f,3.3f,11.4f,4.4f,11.4f,6.6f);
       bell.AddBezier(11.4f,6.6f,11.4f,8.8f,11.6f,10.2f,12.8f,11.2f);
       bell.CloseFigure();g.DrawPath(pen,bell);
      }
      g.DrawLine(pen,8f,1.7f,8f,3.3f);
      g.DrawArc(pen,new RectangleF(6.2f,10.6f,3.6f,3.2f),0f,180f);
      break;
     case IconKind.Globe:
      g.DrawEllipse(pen,1.8f,1.8f,12.4f,12.4f);
      g.DrawEllipse(pen,5.1f,1.8f,5.8f,12.4f);
      g.DrawLine(pen,1.8f,8f,14.2f,8f);
      break;
     case IconKind.Server:
      using(var a=Theme.Round(new RectangleF(1.7f,2.2f,12.6f,4.6f),1.7f))g.DrawPath(pen,a);
      using(var b=Theme.Round(new RectangleF(1.7f,9.2f,12.6f,4.6f),1.7f))g.DrawPath(pen,b);
      g.FillEllipse(fill,3.7f,3.6f,1.8f,1.8f);g.FillEllipse(fill,3.7f,10.6f,1.8f,1.8f);
      break;
     case IconKind.Compass:
      g.DrawEllipse(pen,1.7f,1.7f,12.6f,12.6f);
      g.FillPolygon(fill,new[]{new PointF(10.9f,5.1f),new PointF(8.9f,9f),new PointF(5.1f,10.9f),new PointF(7.1f,7f)});
      break;
     case IconKind.Shield:   // a shield with a tick: the program runs with administrator rights
      using(var sh=new GraphicsPath()){
       sh.AddBezier(8f,1.8f,10.2f,3.4f,12f,3.6f,13.4f,3.7f);
       sh.AddBezier(13.4f,3.7f,13.4f,9.6f,11.6f,12.4f,8f,14.2f);
       sh.AddBezier(8f,14.2f,4.4f,12.4f,2.6f,9.6f,2.6f,3.7f);
       sh.AddBezier(2.6f,3.7f,4f,3.6f,5.8f,3.4f,8f,1.8f);
       sh.CloseFigure();g.DrawPath(pen,sh);
      }
      g.DrawLines(pen,new[]{new PointF(5.6f,8f),new PointF(7.3f,9.7f),new PointF(10.6f,6.1f)});
      break;
     case IconKind.Download:   // an arrow into a line
      g.DrawLine(pen,8f,2.5f,8f,10.4f);
      g.DrawLines(pen,new[]{new PointF(4.5f,7f),new PointF(8f,10.5f),new PointF(11.5f,7f)});
      g.DrawLine(pen,4.5f,13.5f,11.5f,13.5f);
      break;
     case IconKind.Patch:   // symmetric tile with patch bars
      using(var b=Theme.Round(new RectangleF(2.5f,2.5f,11f,11f),2.5f))g.DrawPath(pen,b);
      g.DrawLine(pen,5.2f,6.3f,10.8f,6.3f);
      g.DrawLine(pen,5.2f,9.7f,10.8f,9.7f);
      break;
     case IconKind.Cli:   // >_ prompt
      g.DrawLines(pen,new[]{new PointF(2.3f,4.2f),new PointF(6.7f,8.0f),new PointF(2.3f,11.8f)});
      g.DrawLine(pen,8.3f,11.8f,13.7f,11.8f);
      break;
     case IconKind.Refresh:   // circular open arrow
      g.DrawArc(pen,new RectangleF(2.4f,2.4f,11.2f,11.2f),-40f,290f);
      g.DrawLines(pen,new[]{new PointF(9.6f,3.0f),new PointF(12.2f,4.1f),new PointF(12.8f,1.4f)});
      break;
     case IconKind.Copy:   // overlapping rounded cards
      using(var back=new GraphicsPath()){
       back.AddLine(2.4f,10.0f,2.4f,3.9f);
       back.AddArc(2.4f,2.4f,3.0f,3.0f,180,90);
       back.AddLine(3.9f,2.4f,10.0f,2.4f);
       g.DrawPath(pen,back);
      }
      using(var front=Theme.Round(new RectangleF(5.4f,5.4f,8.2f,8.2f),1.8f))g.DrawPath(pen,front);
      break;
     case IconKind.Search:   // magnifying glass
      g.DrawEllipse(pen,2.2f,2.2f,8.8f,8.8f);
      g.DrawLine(pen,9.9f,9.9f,13.6f,13.6f);
      break;
     case IconKind.Pulse:   // activity waveform
      g.DrawLines(pen,new[]{new PointF(1.8f,8f),new PointF(4.6f,8f),new PointF(6.3f,3.2f),new PointF(9.7f,12.8f),new PointF(11.4f,8f),new PointF(14.2f,8f)});
      break;
     case IconKind.Stopwatch:   // timer dial with top button and hand
      g.DrawLine(pen,6.4f,1.8f,9.6f,1.8f);
      g.DrawLine(pen,8f,1.8f,8f,3.4f);
      g.DrawEllipse(pen,3.0f,3.4f,10.0f,10.0f);
      g.DrawLine(pen,8f,8.4f,10.4f,6.2f);
      break;
     case IconKind.Sliders:   // three horizontal settings tracks
      g.DrawLine(pen,2.2f,3.6f,4.4f,3.6f);g.DrawEllipse(pen,4.4f,2.3f,2.6f,2.6f);g.DrawLine(pen,7.0f,3.6f,13.8f,3.6f);
      g.DrawLine(pen,2.2f,8.0f,9.0f,8.0f);g.DrawEllipse(pen,9.0f,6.7f,2.6f,2.6f);g.DrawLine(pen,11.6f,8.0f,13.8f,8.0f);
      g.DrawLine(pen,2.2f,12.4f,5.4f,12.4f);g.DrawEllipse(pen,5.4f,11.1f,2.6f,2.6f);g.DrawLine(pen,8.0f,12.4f,13.8f,12.4f);
      break;
     case IconKind.Terminal:   // framed console prompt
      using(var p=Theme.Round(new RectangleF(1.8f,2.5f,12.4f,11f),2.2f))g.DrawPath(pen,p);
      g.DrawLines(pen,new[]{new PointF(4.4f,5.8f),new PointF(6.8f,8.0f),new PointF(4.4f,10.2f)});
      g.DrawLine(pen,8.2f,10.2f,11.6f,10.2f);
      break;
     case IconKind.Wrench:   // repair wrench
      g.DrawLine(pen,3.1f,12.9f,7.9f,8.1f);
      g.DrawArc(pen,new RectangleF(7.3f,2.5f,6.0f,6.0f),-5f,280f);
      break;
     case IconKind.Info:   // circle with i
      g.DrawEllipse(pen,2.0f,2.0f,12.0f,12.0f);
      g.FillEllipse(fill,7.1f,4.4f,1.8f,1.8f);
      g.DrawLine(pen,8f,7.4f,8f,11.4f);
      break;
     case IconKind.Back:   // left arrow
      g.DrawLine(pen,2.6f,8f,13.4f,8f);
      g.DrawLines(pen,new[]{new PointF(7.2f,3.4f),new PointF(2.6f,8f),new PointF(7.2f,12.6f)});
      break;
    }
   }
   g.SmoothingMode=sm;g.PixelOffsetMode=po;g.Restore(saved);
  }
 }

 // Shared drawing of list rows (settings, links): a small rounded icon tile, a title with an optional muted second line, a hairline divider.
 internal static class RowKit{
  // The tile and the line icon inside it. The icon is drawn by code on a 16-unit grid and centred on the tile's middle, so every tile looks the same
  // at every scale (no font metrics, no dependence on which icon font Windows has).
  public static readonly Color TileFill=Theme.IconTileBg;
  public static int Icon(Graphics g,IconKind icon,float k,int h,bool enabled,bool tile=true){
   if(icon==IconKind.None)return 0;
   float box=16*k;
   if(!tile){
    Icons.Draw(g,icon,new RectangleF(2*k,(h-box)/2f,box,box),enabled?Theme.Muted:Theme.MutedDim);
    return (int)(26*k);
   }
   float s=26*k,y=(h-s)/2f;
   using(var p=Theme.Round(new RectangleF(0,y,s,s),Theme.RadiusSm*k))using(var b=new SolidBrush(TileFill))g.FillPath(b,p);
   Icons.Draw(g,icon,new RectangleF((s-box)/2f,y+(s-box)/2f,box,box),enabled?Theme.IconInk:Theme.MutedDim);
   return (int)(s+8*k);
  }
  public static void Texts(Graphics g,string title,string sub,Font font,Rectangle r,Color ink,Color subInk,float k){
   if(r.Width<=0||r.Height<=0)return;
   const TextFormatFlags f=TextFormatFlags.SingleLine|TextFormatFlags.NoPadding|TextFormatFlags.EndEllipsis;
   const TextFormatFlags m=TextFormatFlags.SingleLine|TextFormatFlags.NoPadding;
   Font fitTitle=null;
   try{
    if(!string.IsNullOrEmpty(title)&&TextRenderer.MeasureText(g,title,font,Size.Empty,m).Width>r.Width)
     fitTitle=Theme.Fit(g,title,font.SizeInPoints,7.5f,r.Width,font.Bold);
    var tf=fitTitle??font;
    if(string.IsNullOrEmpty(sub)){TextRenderer.DrawText(g,title,tf,r,ink,f|TextFormatFlags.VerticalCenter);return;}
    Font fitSub=null;
    using(var baseSf=Theme.PaintFont(7.5f,k)){
     try{
      if(TextRenderer.MeasureText(g,sub,baseSf,Size.Empty,m).Width>r.Width)
       fitSub=Theme.Fit(g,sub,7.5f,6.75f,r.Width,scale:k);
      var sf=fitSub??baseSf;
      int th=TextRenderer.MeasureText(g,"Ag",tf,Size.Empty,f).Height,sh=TextRenderer.MeasureText(g,"Ag",sf,Size.Empty,f).Height,gap=(int)(1*k);
      int top=r.Y+(r.Height-th-sh-gap)/2;
      TextRenderer.DrawText(g,title,tf,new Rectangle(r.X,top,r.Width,th),ink,f);
      TextRenderer.DrawText(g,sub,sf,new Rectangle(r.X,top+th+gap,r.Width,sh),subInk,f);
     }finally{fitSub?.Dispose();}
    }
   }finally{fitTitle?.Dispose();}
  }
  public static void Divider(Graphics g,int left,int width,int height,float k){using(var pen=new Pen(Theme.Divider))g.DrawLine(pen,left,height-1,width,height-1);}
 }

 // One muted line of a settings card that holds a file path: the middle of the path gives way when it is too long, the file name stays.
 internal sealed class PathLabel:Surface{
  public bool Divider;
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public int RightReserve=86;
  public PathLabel(){Font=Theme.F(8f);}
  protected override void OnTextChanged(EventArgs e){AccessibleName=Text;Invalidate();base.OnTextChanged(e);}
  protected override void OnPaint(PaintEventArgs e){
   var g=e.Graphics;float k=K;int left=(int)(34*k);
   TextRenderer.DrawText(g,Text,Font,new Rectangle(left,0,Math.Max(0,Width-left-(int)(RightReserve*k)),Height),Theme.Muted,TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPadding|TextFormatFlags.PathEllipsis);
   if(Divider)RowKit.Divider(g,left,Width,Height,k);if(ShowFocusCues)Theme.FocusRing(g,this,Theme.RadiusMd);
  }
 }

 // A clickable list row: icon (a vector icon or the Telegram mark), title, muted second line, chevron. Used for links and for opening an editor.
 internal sealed partial class LinkRow:Surface{
  public enum Mark{Glyph,Telegram}
  public Mark Kind=Mark.Glyph;public IconKind Icon;public bool Divider,ShowChevron=true;string sub,rightVal="";readonly Anim hoverA;
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public bool ShowIconTile{get;set;}=true;
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public string Subtitle{get=>sub;set{if(sub!=value){sub=value;Invalidate();}}}
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public string RightValue{get=>rightVal;set{value=value??"";if(rightVal!=value){rightVal=value;Invalidate();}}}
  public LinkRow(){AccessibleRole=AccessibleRole.Link;Cursor=Cursors.Hand;Font=Theme.F(9.5f,true);Height=48;hoverA=new Anim(this,0f,Theme.HoverMs);}
  protected override void OnMouseEnter(EventArgs e){if(Enabled&&ShowChevron)hoverA.To(1f);base.OnMouseEnter(e);}
  protected override void OnMouseLeave(EventArgs e){hoverA.To(0f);base.OnMouseLeave(e);}
  protected override void OnEnabledChanged(EventArgs e){if(!Enabled)hoverA.To(0f,true);Cursor=Enabled&&ShowChevron?Cursors.Hand:Cursors.Default;Invalidate();base.OnEnabledChanged(e);}
  protected override void OnTextChanged(EventArgs e){AccessibleName=Text;Invalidate();base.OnTextChanged(e);}
  protected override bool IsInputKey(Keys k)=>k==Keys.Space||k==Keys.Enter||base.IsInputKey(k);
  protected override void OnKeyUp(KeyEventArgs e){if(Enabled&&(e.KeyCode==Keys.Space||e.KeyCode==Keys.Enter))OnClick(EventArgs.Empty);base.OnKeyUp(e);}
  protected override void OnClick(EventArgs e){if(!Enabled)return;base.OnClick(e);}

  protected override void OnPaint(PaintEventArgs e){
   var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;float k=K;
   if(Enabled&&hoverA.Value>0&&ShowChevron)using(var p=Theme.Round(new RectangleF(-4*k,2*k,Width+8*k-1,Height-4*k),Theme.RadiusMd*k))using(var b=new SolidBrush(Color.FromArgb((int)(200*hoverA.Value),Theme.RowHover)))g.FillPath(b,p);
   int left;
   if(Kind==Mark.Telegram){float s=26*k;Branding.DrawTelegram(g,new RectangleF(0,(Height-s)/2f,s,s));left=(int)(s+8*k);}
   else left=RowKit.Icon(g,Icon,k,Height,Enabled,ShowIconTile);
   int rightReserve=(int)Math.Round((ShowChevron?24:4)*k);
   if(!string.IsNullOrEmpty(rightVal)){
    using(var rf=Theme.PaintFont(9f,k)){
     int maxValW=Math.Max(1,(int)(Width*0.42f));
     int vw=Math.Min(maxValW,TextRenderer.MeasureText(g,rightVal,rf,Size.Empty,TextFormatFlags.SingleLine|TextFormatFlags.NoPadding).Width);
     int vx=Width-(ShowChevron?(int)(20*k):rightReserve)-vw;
     TextRenderer.DrawText(g,rightVal,rf,new Rectangle(vx,0,vw,(int)Height),Enabled?Theme.Muted:Theme.MutedDim,TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPadding|TextFormatFlags.EndEllipsis|TextFormatFlags.Right);
     rightReserve=Width-vx+(int)(8*k);
    }
   }
   RowKit.Texts(g,Text,sub,Font,new Rectangle(left,0,Math.Max(1,(int)(Width-left-rightReserve)),Height),Enabled?Theme.Text:Theme.Muted,Enabled?Theme.Muted:Theme.MutedDim,k);
   if(ShowChevron){
    Color chevInk=Enabled?Theme.Mix(Theme.Muted,Theme.Text,hoverA.Value):Theme.MutedDim;
    Icons.DrawChevron(g,new RectangleF(Width-16*k,(Height-12*k)/2f,12*k,12*k),chevInk,ChevronDirection.Right,1.5f*k);
   }
   if(Divider)RowKit.Divider(g,left,Width,Height,k);if(ShowFocusCues)Theme.FocusRing(g,this,Theme.RadiusMd);
  }
 }

 // Lightweight custom dark vertical scrollbar (6px visual capsule thumb in a comfortable hit target) for multiline TextBox views.
 internal sealed class DarkVScrollBar:Surface{
  const int WM_VSCROLL=0x0115,WM_MOUSEWHEEL=0x020A,WM_KEYDOWN=0x0100,WM_SETFONT=0x0030;
  const int EM_GETFIRSTVISIBLELINE=0x00CE,EM_GETLINECOUNT=0x00BA,EM_LINESCROLL=0x00B6,EM_REPLACESEL=0x00C2,EM_GETRECT=0x00B2;
  [StructLayout(LayoutKind.Sequential)]struct RECT{public int Left,Top,Right,Bottom;}
  [DllImport("user32.dll")]static extern IntPtr SendMessage(IntPtr hwnd,int msg,IntPtr wParam,IntPtr lParam);
  [DllImport("user32.dll")]static extern IntPtr SendMessage(IntPtr hwnd,int msg,IntPtr wParam,ref RECT rect);

  TextBoxBase target;TextBoxWatcher watcher;
  int totalLines=1,visibleLines=1,firstLine;
  bool hoverThumb,dragging;int dragOffsetY;

  public DarkVScrollBar(){SetStyle(ControlStyles.Selectable,false);TabStop=false;Cursor=Cursors.Default;Width=10;}

  public static DarkVScrollBar Attach(TextBoxBase box){
   var bar=new DarkVScrollBar();
   bar.Bind(box);
   return bar;
  }

  public void Bind(TextBoxBase box){
   if(target==box)return;
   if(watcher!=null){watcher.ReleaseHandle();watcher=null;}
   if(target!=null){
    target.TextChanged-=OnTargetChanged;
    target.SizeChanged-=OnTargetChanged;
    target.KeyUp-=OnTargetKeyUp;
    target.MouseUp-=OnTargetMouseUp;
    target.FontChanged-=OnTargetChanged;
   }
   target=box;
   if(target==null)return;
   if(target is TextBox tb)tb.ScrollBars=ScrollBars.None;
   else if(target is RichTextBox rtb)rtb.ScrollBars=RichTextBoxScrollBars.None;
   target.TextChanged+=OnTargetChanged;
   target.SizeChanged+=OnTargetChanged;
   target.KeyUp+=OnTargetKeyUp;
   target.MouseUp+=OnTargetMouseUp;
   target.FontChanged+=OnTargetChanged;
   watcher=new TextBoxWatcher(this,target);
   SyncFromTarget();
  }

  protected override void Dispose(bool disposing){
   if(disposing){
    if(watcher!=null){watcher.ReleaseHandle();watcher=null;}
    if(target!=null){
     target.TextChanged-=OnTargetChanged;
     target.SizeChanged-=OnTargetChanged;
     target.KeyUp-=OnTargetKeyUp;
     target.MouseUp-=OnTargetMouseUp;
     target.FontChanged-=OnTargetChanged;
     target=null;
    }
   }
   base.Dispose(disposing);
  }

  void OnTargetChanged(object s,EventArgs e)=>SyncFromTarget();
  void OnTargetKeyUp(object s,KeyEventArgs e)=>SyncFromTarget();
  void OnTargetMouseUp(object s,MouseEventArgs e)=>SyncFromTarget();

  internal bool NeedsScroll=>totalLines>visibleLines;

  public void SyncFromTarget(){
   if(target==null||target.IsDisposed||!target.IsHandleCreated){totalLines=1;visibleLines=1;firstLine=0;UpdateVisibility();return;}
   int lines=Math.Max(1,(int)SendMessage(target.Handle,EM_GETLINECOUNT,IntPtr.Zero,IntPtr.Zero));
   int first=Math.Max(0,(int)SendMessage(target.Handle,EM_GETFIRSTVISIBLELINE,IntPtr.Zero,IntPtr.Zero));
   var rc=new RECT();SendMessage(target.Handle,EM_GETRECT,IntPtr.Zero,ref rc);
   int rectH=rc.Bottom>rc.Top?rc.Bottom-rc.Top:target.ClientSize.Height;
   int lineH=Math.Max(1,TextRenderer.MeasureText("Ag",target.Font,Size.Empty,TextFormatFlags.NoPadding).Height);
   int vis=Math.Max(1,rectH/lineH);
   totalLines=lines;visibleLines=vis;firstLine=Math.Clamp(first,0,Math.Max(0,lines-vis));
   UpdateVisibility();
   Invalidate();
  }

  void UpdateVisibility(){
   bool need=NeedsScroll;
   if(Visible!=need)Visible=need;
  }

  RectangleF ThumbRect(){
   float k=K,pad=2*k,trackW=6*k,x=(Width-trackW)/2f,trackH=Math.Max(1f,Height-2*pad);
   if(totalLines<=visibleLines)return new RectangleF(x,pad,trackW,trackH);
   float ratio=Math.Clamp((float)visibleLines/totalLines,0f,1f);
   float thumbH=Math.Max(20*k,Math.Min(trackH,trackH*ratio));
   int maxFirst=Math.Max(1,totalLines-visibleLines);
   float t=Math.Clamp((float)firstLine/maxFirst,0f,1f);
   float y=pad+(trackH-thumbH)*t;
   return new RectangleF(x,y,trackW,thumbH);
  }

  internal void ScrollByWheel(int delta){
   if(target==null||!target.IsHandleCreated||!NeedsScroll)return;
   int lines=-(delta/120)*3;
   if(lines==0)lines=delta>0?-1:1;
   SendMessage(target.Handle,EM_LINESCROLL,IntPtr.Zero,(IntPtr)lines);
   SyncFromTarget();
  }

  void ScrollToFirstLine(int wantFirst){
   if(target==null||!target.IsHandleCreated)return;
   int maxFirst=Math.Max(0,totalLines-visibleLines);
   wantFirst=Math.Clamp(wantFirst,0,maxFirst);
   int cur=(int)SendMessage(target.Handle,EM_GETFIRSTVISIBLELINE,IntPtr.Zero,IntPtr.Zero);
   int delta=wantFirst-cur;
   if(delta!=0)SendMessage(target.Handle,EM_LINESCROLL,IntPtr.Zero,(IntPtr)delta);
   SyncFromTarget();
  }

  protected override void OnMouseMove(MouseEventArgs e){
   base.OnMouseMove(e);
   if(dragging){
    float k=K,pad=2*k,trackH=Math.Max(1f,Height-2*pad);
    var thumb=ThumbRect();
    float travel=Math.Max(1f,trackH-thumb.Height);
    float t=Math.Clamp((e.Y-dragOffsetY-pad)/travel,0f,1f);
    int maxFirst=Math.Max(0,totalLines-visibleLines);
    ScrollToFirstLine((int)Math.Round(t*maxFirst));
    return;
   }
   bool hot=ThumbRect().Contains(e.Location);
   if(hot!=hoverThumb){hoverThumb=hot;Invalidate();}
  }
  protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);if(!dragging&&hoverThumb){hoverThumb=false;Invalidate();}}
  protected override void OnMouseDown(MouseEventArgs e){
   base.OnMouseDown(e);
   if(e.Button!=MouseButtons.Left||!NeedsScroll)return;
   var thumb=ThumbRect();
   if(e.Y>=thumb.Top&&e.Y<=thumb.Bottom){
    dragging=true;dragOffsetY=(int)(e.Y-thumb.Top);Capture=true;Invalidate();
   }else{
    int step=Math.Max(1,visibleLines-1);
    ScrollToFirstLine(e.Y<thumb.Top?firstLine-step:firstLine+step);
   }
  }
  protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);if(dragging){dragging=false;Capture=false;Invalidate();}}
  protected override void OnMouseWheel(MouseEventArgs e){base.OnMouseWheel(e);ScrollByWheel(e.Delta);}

  protected override void OnPaint(PaintEventArgs e){
   if(!NeedsScroll||Width<=0||Height<=0)return;
   var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;float k=K;
   float pad=2*k,trackW=6*k,x=(Width-trackW)/2f;
   using(var tp=Theme.Round(new RectangleF(x,pad,trackW,Math.Max(1,Height-2*pad)),trackW/2f))
   using(var tb=new SolidBrush(Theme.Mix(Theme.Bg,Theme.Divider,.5f)))g.FillPath(tb,tp);
   var thumb=ThumbRect();
   Color thumbColor=dragging?Theme.Accent:hoverThumb?Theme.Muted:Theme.BorderStrong;
   using(var p=Theme.Round(thumb,thumb.Width/2f))using(var b=new SolidBrush(thumbColor))g.FillPath(b,p);
  }

  sealed class TextBoxWatcher:NativeWindow{
   readonly DarkVScrollBar owner;readonly TextBoxBase box;
   public TextBoxWatcher(DarkVScrollBar owner,TextBoxBase box){
    this.owner=owner;this.box=box;
    if(box.IsHandleCreated)AssignHandle(box.Handle);
    box.HandleCreated+=OnHandleCreated;
    box.HandleDestroyed+=OnHandleDestroyed;
   }
   void OnHandleCreated(object s,EventArgs e){if(!box.IsDisposed)AssignHandle(box.Handle);}
   void OnHandleDestroyed(object s,EventArgs e){ReleaseHandle();}
   protected override void WndProc(ref Message m){
    if(m.Msg==WM_MOUSEWHEEL&&owner.NeedsScroll){
     int delta=(short)((m.WParam.ToInt64()>>16)&0xFFFF);
     owner.ScrollByWheel(delta);
     return;
    }
    base.WndProc(ref m);
    if(m.Msg==WM_VSCROLL||m.Msg==EM_LINESCROLL||m.Msg==WM_KEYDOWN||m.Msg==EM_REPLACESEL||m.Msg==WM_SETFONT){
     owner.SyncFromTarget();
    }
   }
  }
 }

 // Host panel wrapping a Borderless TextBox (ScrollBars.None) + thin DarkVScrollBar on the right.
 internal sealed class DarkScrollTextBox:Panel{
  public readonly TextBox Box=new TextBox{Multiline=true,ReadOnly=true,WordWrap=true,BorderStyle=BorderStyle.None,ScrollBars=ScrollBars.None};
  public readonly DarkVScrollBar ScrollBar=new DarkVScrollBar();
  public DarkScrollTextBox(){
   SetStyle(ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
   BackColor=Theme.Field;ForeColor=Theme.LogText;
   Box.BackColor=Theme.Field;Box.ForeColor=Theme.LogText;
   Controls.Add(Box);
   Controls.Add(ScrollBar);
   ScrollBar.Bind(Box);
   ScrollBar.VisibleChanged+=(_,__)=>LayoutChildren();
   LayoutChildren();
  }
  public override Color BackColor{get=>base.BackColor;set{base.BackColor=value;if(Box!=null)Box.BackColor=value;}}
  public override Color ForeColor{get=>base.ForeColor;set{base.ForeColor=value;if(Box!=null)Box.ForeColor=value;}}
  public override Font Font{get=>base.Font;set{base.Font=value;if(Box!=null)Box.Font=value;}}
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public override string Text{get=>Box.Text;set{Box.Text=value;ScrollBar.SyncFromTarget();}}
  public int TextLength=>Box.TextLength;
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public bool ReadOnly{get=>Box.ReadOnly;set=>Box.ReadOnly=value;}
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public bool WordWrap{get=>Box.WordWrap;set{Box.WordWrap=value;ScrollBar.SyncFromTarget();}}
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public int SelectionStart{get=>Box.SelectionStart;set=>Box.SelectionStart=value;}
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public int SelectionLength{get=>Box.SelectionLength;set=>Box.SelectionLength=value;}
  public void AppendText(string text){Box.AppendText(text);ScrollBar.SyncFromTarget();}
  public void Clear(){Box.Clear();ScrollBar.SyncFromTarget();}
  public void ScrollToCaret(){Box.ScrollToCaret();ScrollBar.SyncFromTarget();}
  protected override void OnSizeChanged(EventArgs e){base.OnSizeChanged(e);LayoutChildren();}
  void LayoutChildren(){
   if(Box==null||ScrollBar==null)return;
   float k=Theme.ScaleOf(this);
   int sbW=ScrollBar.Visible?(int)Math.Round(10*k):0;
   int gap=ScrollBar.Visible?(int)Math.Round(4*k):0;
   Box.SetBounds(0,0,Math.Max(1,Width-sbW-gap),Math.Max(1,Height));
   ScrollBar.SetBounds(Math.Max(0,Width-sbW),0,Math.Max(1,sbW),Math.Max(1,Height));
  }
 }
}
