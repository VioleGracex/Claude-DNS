using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;

namespace AntigravityGeminiDns {

 // A paint that fails does not stop the program: the control stays as it was and the failure is written down (a short file next to the settings), so the cause can be read later.
 internal static class UiDiag {
  public static bool Enabled;   // on in the real window only; the self-test and the render run write nothing
  static int written;
  static string FilePath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),AppIdentity.StorageName,"ui-errors.log");
  public static void Thread(Exception e){Write("window",e);}
  public static void Paint(string who,Exception e)=>Write("paint of "+who,e);
  static void Write(string who,Exception e){
   if(!Enabled||written>=20)return;
   try{
    written++;Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
    var fi=new FileInfo(FilePath);if(fi.Exists&&fi.Length>64*1024)return;
    File.AppendAllText(FilePath,DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")+"  "+who+" failed: "+e.ToString()+Environment.NewLine+Environment.NewLine);
   }catch{}
  }
 }

 internal static class Theme {
  public const int ContentInset=14,SectionGap=10,RowGap=6,FieldHeight=36,SurfaceRadius=12;
  public const int RadiusSm=6,RadiusMd=8,RadiusCtrl=10;
  public const int HoverMs=120,PressMs=80,ColorMs=160,StatusMs=180;
  public const int TooltipInitialDelayMs=850,TooltipReshowDelayMs=450;
  public static ToolTip CreateToolTip(int autoPopMs=8000)=>new ToolTip{InitialDelay=TooltipInitialDelayMs,ReshowDelay=TooltipReshowDelayMs,AutoPopDelay=autoPopMs};

  // Clean native dark utility palette
  public static readonly Color
   Bg=Color.FromArgb(16,17,20),
   Field=Color.FromArgb(20,22,26),
   Card=Color.FromArgb(24,26,31),
   Raised=Color.FromArgb(32,35,41),
   Soft=Raised,
   NeutralHover=Color.FromArgb(42,46,55),
   NeutralPressed=Color.FromArgb(28,31,37),
   Disabled=Color.FromArgb(28,30,36),
   Divider=Color.FromArgb(36,40,48),
   Line=Color.FromArgb(44,48,56),
   BorderStrong=Color.FromArgb(68,75,88),
   ControlBorder=Color.FromArgb(96,106,124),
   NavSel=Color.FromArgb(34,41,56),
   Text=Color.FromArgb(232,234,240),
   TextSub=Color.FromArgb(177,185,200),
   Muted=Color.FromArgb(146,152,165),
   MutedDim=Color.FromArgb(124,131,146),
   Accent=Color.FromArgb(66,102,196),
   AccentHover=Color.FromArgb(88,124,214),
   AccentPressed=Color.FromArgb(54,86,174),
   StatusInfo=Color.FromArgb(142,172,240),
   Focus=Color.FromArgb(168,193,255),
   FocusGap=Bg,
   Orange=Color.FromArgb(255,138,61),
   Green=Color.FromArgb(67,209,158),
   GreenSolid=Color.FromArgb(30,126,92),
   GreenPressed=Color.FromArgb(23,100,73),
   Amber=Color.FromArgb(228,182,83),
   AmberSolid=Color.FromArgb(200,152,52),
   AmberPressed=Color.FromArgb(168,126,38),
   Red=Color.FromArgb(217,104,104),
   Danger=Color.FromArgb(170,53,64),
   DangerHover=Color.FromArgb(184,59,68),
   DangerPressed=Color.FromArgb(144,45,56),
   ActionOn=Color.White,
   StatusGoodBg=Color.FromArgb(22,38,34),
   StatusWarnBg=Color.FromArgb(44,36,24),
   StatusErrorBg=Color.FromArgb(46,28,32),
   StatusInfoBg=Color.FromArgb(26,36,56),
   StatusNeutralBg=Raised,
   TrackOff=Color.FromArgb(46,50,58),
   TrackDisabled=Color.FromArgb(30,33,39),
   KnobDisabled=Color.FromArgb(104,111,124),
   IconTileBg=Field,
   IconInk=Color.FromArgb(168,184,220),
   SegmentRim=Color.FromArgb(72,98,166),
   RowHover=Color.FromArgb(26,29,36),
   LogText=Color.FromArgb(208,212,222);

  public static float ScaleOf(Control control)=>((control?.FindForm()?.DeviceDpi??control?.DeviceDpi)??96)/96f;

  public static bool HighContrast=>SystemInformation.HighContrast;
  public static void FocusRing(Graphics g,Control control,float radius=RadiusCtrl){
   if(control==null||!control.Focused)return;
   float k=ScaleOf(control);
   Color ring=HighContrast?SystemColors.Highlight:Color.FromArgb(168,193,255);
   Color gap=HighContrast?SystemColors.Window:Bg;
   using(var pg=Round(new RectangleF(2.5f*k,2.5f*k,Math.Max(1,control.Width-5*k-1),Math.Max(1,control.Height-5*k-1)),Math.Max(1,radius-1)*k))
   using(var penGap=new Pen(gap,1.25f*k))g.DrawPath(penGap,pg);
   using(var p=Round(new RectangleF(1f*k,1f*k,Math.Max(1,control.Width-2*k-1),Math.Max(1,control.Height-2*k-1)),radius*k))
   using(var pen=new Pen(ring,2f*k))g.DrawPath(pen,p);
  }
  public static GraphicsPath Round(RectangleF r,float rad){
   var p=new GraphicsPath();float d=Math.Min(rad*2,Math.Min(r.Width,r.Height));
   if(d<=0){p.AddRectangle(r);return p;}
   p.AddArc(r.X,r.Y,d,d,180,90);p.AddArc(r.Right-d,r.Y,d,d,270,90);p.AddArc(r.Right-d,r.Bottom-d,d,d,0,90);p.AddArc(r.X,r.Bottom-d,d,d,90,90);p.CloseFigure();return p;
  }
  public static Color Mix(Color a,Color b,float t){
   t=Math.Clamp(t,0f,1f);
   return Color.FromArgb((int)(a.R+(b.R-a.R)*t),(int)(a.G+(b.G-a.G)*t),(int)(a.B+(b.B-a.B)*t));
  }
  static readonly HashSet<string> installed=LoadFamilies();
  static HashSet<string> LoadFamilies(){try{using(var c=new System.Drawing.Text.InstalledFontCollection())return new HashSet<string>(c.Families.Select(f=>f.Name),StringComparer.OrdinalIgnoreCase);}catch{return new HashSet<string>();}}
  public static bool Has(string family)=>installed.Contains(family);
  // Clean, consistent native Windows typography scale (Segoe UI across all weights and sizes).
  public static string Family(float pt,bool bold)=>bold?"Segoe UI Semibold":"Segoe UI";
  public static Font F(float pt,bool bold=false)=>new Font(Family(pt,bold),pt);
  // Owner-drawn text uses the same target DPI as its geometry, independent of the paint HDC.
  public static Font PaintFont(float pt,float scale,bool bold=false)=>new Font(Family(pt,bold),pt*scale*96f/72f,GraphicsUnit.Pixel);
  // Unified typography tokens: restrained native hierarchy without oversized headers.
  public static Font FontStatus()=>F(14.5f,true);
  public static Font FontPageTitle()=>F(11.5f,true);
  public static Font FontProduct()=>F(14f,true);
  public static Font FontSection()=>F(8f,true);
  public static Font FontBody(bool bold=false)=>F(9f,bold);
  public static Font FontSupport(bool bold=false)=>F(8.5f,bold);
  public static Font FontSecondary()=>F(8.25f);
  public static Font FontMeta()=>F(8f);
  public static Font FontMono(float pt=8.5f)=>new Font(MonoFont,pt);
  [StructLayout(LayoutKind.Sequential)]struct ParaFormat2{
   public int cbSize;public uint dwMask;public short wNumbering,wEffects;
   public int dxStartIndent,dxRightIndent,dxOffset;public short wAlignment,cTabCount;
   [MarshalAs(UnmanagedType.ByValArray,SizeConst=32)]public int[] rgxTabs;
   public int dySpaceBefore,dySpaceAfter,dyLineSpacing;public short sStyle;
   public byte bLineSpacingRule,bOutlineLevel;public short wShadingWeight,wShadingStyle,wNumberingStart,wNumberingStyle,wNumberingTab,wBorderSpace,wBorderWidth,wBorders;
  }
  [DllImport("user32.dll",CharSet=CharSet.Auto)]static extern IntPtr SendMessage(IntPtr hWnd,int msg,IntPtr wParam,ref ParaFormat2 lParam);
  // Comfortable line-height (1.28x) and subtle paragraph spacing for compact log/console/details RichTextBox surfaces.
  public static void StyleConsole(RichTextBox box,int lineSpacingRule5=25,int spaceAfterTwips=55){
   if(box==null||box.IsDisposed||!box.IsHandleCreated)return;
   try{
    int selStart=box.SelectionStart,selLen=box.SelectionLength;
    box.SelectAll();
    var pf=new ParaFormat2{cbSize=Marshal.SizeOf<ParaFormat2>(),dwMask=0x00000100|0x00000080,bLineSpacingRule=5,dyLineSpacing=lineSpacingRule5,dySpaceAfter=spaceAfterTwips,rgxTabs=new int[32]};
    SendMessage(box.Handle,0x0447,(IntPtr)1,ref pf);   // EM_SETPARAFORMAT, SCF_SELECTION
    box.SelectionStart=selStart;box.SelectionLength=selLen;
   }catch{}
  }
  // The largest size (down to minPt) at which the text fits the width; the caller disposes the font. A text that cannot fit even then keeps the smallest size and is ellipsised by its painter.
  public static Font Fit(Graphics g,string text,float pt,float minPt,int width,bool bold=false,float? scale=null)
   => Fit(g,text,pt,minPt,width,out _,bold,scale);
  public static Font Fit(Graphics g,string text,float pt,float minPt,int width,out float fittedPt,bool bold=false,float? scale=null){
   Font Make(float size)=>scale.HasValue?PaintFont(size,scale.Value,bold):F(size,bold);
   for(float size=pt;size>=minPt;size-=.25f){
    var font=Make(size);
    if(string.IsNullOrEmpty(text)||TextRenderer.MeasureText(g,text,font,Size.Empty,TextFormatFlags.NoPadding|TextFormatFlags.SingleLine).Width<=width){
     fittedPt=size;return font;
    }
    font.Dispose();
   }
   fittedPt=minPt;return Make(minPt);
  }
  public static readonly string IconFont=Has("Segoe Fluent Icons")?"Segoe Fluent Icons":"Segoe MDL2 Assets";
  public static readonly string MonoFont=Has("Cascadia Mono")?"Cascadia Mono":"Consolas";
 }

 // One scale for good / so-so / bad for every measured figure: the benchmark table and the profile card colour their numbers by these limits.
 internal static class Latency {
  public const long GoodBelowMs=300,SlowFromMs=800;   // DoH median, peak and spread: green below 300 ms, amber up to 800 ms, red from there (a median above 700 ms is also the «Медленно» verdict)
  public const double AvailabilityGood=0.9,AvailabilityOk=0.6;
  public static Color Of(long ms)=>ms<0?Theme.Muted:ms<GoodBelowMs?Theme.Green:ms<SlowFromMs?Theme.Amber:Theme.Red;
  public static Color OfTls(long ms)=>ms<0?Theme.Muted:Of(ms/2);   // a TLS handshake takes about two round trips: its limits are twice as wide
  public static Color OfAvailability(double a)=>a>=AvailabilityGood?Theme.Green:a>=AvailabilityOk?Theme.Amber:Theme.Red;
 }

 // One UI-thread clock for every small transition (hover, toggle, navigation, logo). It runs only while something moves.
 // Off in smoke/self-test renders (instant states) and when Windows "Show animations" is off.
 internal static class Motion {
  public static bool Enabled=true;
  [DllImport("user32.dll")]static extern bool SystemParametersInfo(uint uiAction,uint uiParam,out bool pvParam,uint fWinIni);
  public static bool IsReducedMotion(){
   try{
    if(!SystemInformation.UIEffectsEnabled)return true;
    if(SystemParametersInfo(0x1042,0,out bool animOn,0)&&!animOn)return true;
   }catch{}
   return false;
  }
  public static void RefreshFromSystem(bool interactive=true){Enabled=interactive&&!IsReducedMotion();}
  static System.Windows.Forms.Timer timer;
  static readonly List<Func<bool>> steps=new List<Func<bool>>();
  public static void Run(Func<bool> step){
   if(timer==null){timer=new System.Windows.Forms.Timer{Interval=15};timer.Tick+=(_,__)=>{for(int i=steps.Count-1;i>=0;i--){bool more;try{more=steps[i]();}catch{more=false;}if(!more)steps.RemoveAt(i);}if(steps.Count==0)timer.Stop();};}
   if(!steps.Contains(step))steps.Add(step);
   if(!timer.Enabled)timer.Start();
  }
  public static float Ease(float t)=>1f-(1f-t)*(1f-t)*(1f-t);   // ease-out cubic
 }
 internal sealed class Anim {
  readonly Control owner;readonly int ms;float from,to,val;long start;bool running;
  public Anim(Control owner,float initial,int ms){this.owner=owner;val=from=to=initial;this.ms=ms;}
  public float Value=>val;
  public float Target=>to;
  public void To(float target,bool instant=false){
   if(instant||!Motion.Enabled||!owner.IsHandleCreated||!owner.Visible){running=false;val=from=to=target;owner.Invalidate();return;}
   if(target==to)return;
   from=val;to=target;start=Stopwatch.GetTimestamp();
   if(!running){running=true;Motion.Run(Step);}
  }
  bool Step(){
   if(owner.IsDisposed){running=false;return false;}
   float t=(float)((Stopwatch.GetTimestamp()-start)*1000.0/Stopwatch.Frequency/ms);
   if(t>=1f){val=to;running=false;owner.Invalidate();return false;}
   val=from+(to-from)*Motion.Ease(t);owner.Invalidate();return true;
  }
 }

 // Shared breathing pulse for controls with a busy state (Segmented, ServicePicker).
 internal sealed class BusyPulse {
  readonly Control owner;
  bool active;
  public BusyPulse(Control owner){this.owner=owner;}
  public bool Active{
   get=>active;
   set{
    if(active==value)return;
    active=value;
    owner.Cursor=value?Cursors.AppStarting:Cursors.Hand;
    if(value&&Motion.Enabled)Motion.Run(Step);
    owner.Invalidate();
   }
  }
  public void OnVisibleChanged(){if(owner.Visible&&active&&Motion.Enabled)Motion.Run(Step);}
  public float Phase=>!active?0f:!Motion.Enabled?1f:.5f+.5f*(float)Math.Sin(Stopwatch.GetTimestamp()*Math.PI*2/Stopwatch.Frequency/1.2);
  bool Step(){
   if(owner.IsDisposed||!active||!owner.Visible||owner.FindForm()?.WindowState==FormWindowState.Minimized){owner.Invalidate();return false;}
   owner.Invalidate();return true;
  }
 }

 // Shared numeric + unit splitting and baseline-aligned rendering for ProfileTelemetry and BenchTable.
 internal static class ValueUnitLayout {
  public const TextFormatFlags Single=TextFormatFlags.SingleLine|TextFormatFlags.NoPadding;

  public static (string Num,string Unit) Split(string value){
   value=value??"";
   int sp=value.IndexOf(' ');
   return sp>0&&char.IsDigit(value[0])?(value.Substring(0,sp),value.Substring(sp+1)):(value,"");
  }

  public static int MeasureWidth(Graphics g,string text,Font font)=>
   string.IsNullOrEmpty(text)?0:TextRenderer.MeasureText(g,text,font,Size.Empty,Single).Width;

  // Draws left-aligned numeric figure + baseline-aligned unit; returns the X coordinate right after the unit.
  public static float DrawLeft(Graphics g,string num,string unit,Font numFont,Font unitFont,float x,float topY,int numHeight,Color numInk,Color unitInk,float k,int maxWidth){
   int nw=MeasureWidth(g,num,numFont);
   TextRenderer.DrawText(g,num,numFont,new Rectangle((int)x,(int)topY,nw+2,numHeight),numInk,Single);
   float end=x+nw+2*k;
   if(!string.IsNullOrEmpty(unit)&&unitFont!=null){
    int uh=TextRenderer.MeasureText(g,"0",unitFont,Size.Empty,Single).Height;
    int uw=MeasureWidth(g,unit,unitFont);
    int room=Math.Max(1,maxWidth-nw-(int)(2*k));
    TextRenderer.DrawText(g,unit,unitFont,new Rectangle((int)end,(int)(topY+numHeight-uh-numHeight*.1f),room,uh),unitInk,Single);
    end+=uw;
   }
   return end;
  }

  // Draws right-aligned numeric figure + baseline-aligned unit (with optional tinted pill chip) inside cell.
  public static void DrawRight(Graphics g,string text,Font numFont,Font unitFont,RectangleF cell,Color ink,Color unitInk,Color chipBg,float chipMix,float k,float padRight=8f,bool preserveClip=false){
   TextFormatFlags clip=preserveClip?TextFormatFlags.PreserveGraphicsClipping:TextFormatFlags.Default;
   TextFormatFlags f=TextFormatFlags.VerticalCenter|Single|clip;
   var (num,unit)=Split(text);
   int right=(int)(cell.Right-padRight*k);
   int uw=unit.Length>0?MeasureWidth(g,unit,unitFont):0;
   int nw=MeasureWidth(g,num,numFont);
   int nx=right-uw-(unit.Length>0?(int)(2*k):0)-nw;
   if(chipMix>0f){
    float ch=Math.Min(cell.Height-6*k,22*k),cx=Math.Max(cell.X+1*k,nx-6*k),cw=right+6*k-cx;
    var r=new RectangleF(cx,cell.Y+(cell.Height-ch)/2f,cw,ch);
    var old=g.SmoothingMode;g.SmoothingMode=SmoothingMode.AntiAlias;
    using(var p=Theme.Round(r,ch/2f))using(var b=new SolidBrush(Theme.Mix(chipBg,ink,chipMix)))g.FillPath(b,p);
    g.SmoothingMode=old;
   }
   TextRenderer.DrawText(g,num,numFont,new Rectangle(nx,(int)cell.Y,nw+1,(int)cell.Height),ink,f);
   if(unit.Length>0){
    int fh=TextRenderer.MeasureText(g,num,numFont,Size.Empty,TextFormatFlags.VerticalCenter|Single).Height;
    int uh=TextRenderer.MeasureText(g,unit,unitFont,Size.Empty,TextFormatFlags.VerticalCenter|Single).Height;
    float bottom=cell.Y+(cell.Height+fh)/2f-(fh-uh)*.22f;
    TextFormatFlags uf=TextFormatFlags.Bottom|Single|(preserveClip?TextFormatFlags.PreserveGraphicsClipping:TextFormatFlags.NoClipping);
    int uy=(int)Math.Floor(bottom-uh-2*k);
    int uRectH=Math.Max(uh+2,(int)Math.Round(bottom-uy));
    TextRenderer.DrawText(g,unit,unitFont,new Rectangle(right-uw,preserveClip?uy:(int)cell.Y,uw+2,preserveClip?uRectH:(int)Math.Round(bottom-cell.Y)),unitInk,uf);
   }
  }
 }

 internal sealed class DarkColors:ProfessionalColorTable{
  public override Color ToolStripDropDownBackground=>Theme.Card;
  public override Color ImageMarginGradientBegin=>Theme.Card;
  public override Color ImageMarginGradientMiddle=>Theme.Card;
  public override Color ImageMarginGradientEnd=>Theme.Card;
  public override Color MenuBorder=>Theme.Line;
  public override Color MenuItemBorder=>Theme.NavSel;
  public override Color MenuItemSelected=>Theme.Soft;
  public override Color MenuItemSelectedGradientBegin=>Theme.Soft;
  public override Color MenuItemSelectedGradientEnd=>Theme.Soft;
  public override Color SeparatorDark=>Theme.Line;
  public override Color SeparatorLight=>Theme.Line;
 }

 internal class Surface:Control{
  protected Surface(){SetStyle(ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw|ControlStyles.UserPaint|ControlStyles.SupportsTransparentBackColor|ControlStyles.Selectable,true);BackColor=Color.Transparent;}
  protected override void OnGotFocus(EventArgs e){Invalidate();base.OnGotFocus(e);}
  protected override void OnLostFocus(EventArgs e){Invalidate();base.OnLostFocus(e);}
  protected override void OnMouseDown(MouseEventArgs e){if(CanSelect)Focus();base.OnMouseDown(e);}
  protected float K=>Theme.ScaleOf(this);
 }

 internal sealed class RoundPanel:Panel{
  public Color Fill=Theme.Card;public float Radius=Theme.SurfaceRadius;public Color Border=Theme.Line;
  public RoundPanel(){SetStyle(ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw|ControlStyles.UserPaint|ControlStyles.SupportsTransparentBackColor,true);BackColor=Color.Transparent;}
  protected override void OnPaint(PaintEventArgs e){
   var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
   float k=Theme.ScaleOf(this);
   using(var p=Theme.Round(new RectangleF(0,0,Width-1,Height-1),Radius*k))using(var b=new SolidBrush(Fill)){g.FillPath(b,p);if(Border.A>0)using(var pen=new Pen(Border))g.DrawPath(pen,p);}
  }
 }
}
