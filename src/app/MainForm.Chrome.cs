using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 public sealed partial class MainForm {
  readonly Panel windowBar=new Panel();
  readonly CaptionButton windowMinimize=new CaptionButton(CaptionKind.Min),windowMaximize=new CaptionButton(CaptionKind.Max),windowClose=new CaptionButton(CaptionKind.Close);
  readonly LogoBox windowMark=new LogoBox();
  readonly Label windowTitle=new Label(),windowVersion=new Label();
  readonly TextBox topSearchBox=new TextBox();
  readonly PillButton topDetectBtn=new PillButton(),topAddAppBtn=new PillButton();
  readonly MasterBridgeSwitch masterBridgeSwitch=new MasterBridgeSwitch();
  bool fixingWindow;
  sealed class MasterBridgeSwitch:Surface {
   public bool Active,Pending,Busy;
   public MasterBridgeSwitch(){Cursor=Cursors.Hand;DoubleBuffered=true;}
   protected override void OnPaint(PaintEventArgs e){
    var g=e.Graphics;g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;float k=K;
    var rf=new RectangleF(0,0,Width-1,Height-1);
    Color track=Busy?Theme.Accent:Pending?Theme.AmberSolid:Active?Theme.Green:Theme.TrackOff;
    using(var tp=Theme.Round(rf,Height/2f))using(var tb=new SolidBrush(track))g.FillPath(tb,tp);
    float knob=Height-4*k;
    float kx=Active||Pending?Width-knob-2*k:2*k;
    using(var kb=new SolidBrush(Color.White))g.FillEllipse(kb,kx,2*k,knob,knob);
   }
  }
  void UpdateChromeMasterSwitch(){
   if(masterBridgeSwitch==null)return;
   masterBridgeSwitch.Active=isActive;
   masterBridgeSwitch.Pending=HasPendingScopeChange;
   masterBridgeSwitch.Busy=busy;
   masterBridgeSwitch.Invalidate();
  }
  partial void OverrideWorkAreaForTests(ref bool handled,ref Rectangle area);
  Rectangle WindowWorkArea(){bool handled=false;Rectangle area=default;OverrideWorkAreaForTests(ref handled,ref area);return handled?area:Screen.FromControl(this).WorkingArea;}
  [DllImport("user32.dll")]static extern bool ReleaseCapture();
  [DllImport("user32.dll")]static extern IntPtr SendMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam);

  void BuildChrome(){
   windowBar.BackColor=Theme.Bg;windowBar.TabStop=false;Controls.Add(windowBar);
   windowMark.TabStop=false;windowBar.Controls.Add(windowMark);
   windowMark.Visible=false;
   masterBridgeSwitch.Click+=async(_,__)=>{if(!busy&&known){if(HasPendingScopeChange||!needsRestore)await Mutate("enable");else await Mutate("restore");}};
   windowBar.Controls.Add(masterBridgeSwitch);
   windowTitle.Text="AI DNS";windowTitle.Font=Theme.F(9.5f,true);windowTitle.ForeColor=Theme.Text;
   windowTitle.TextAlign=ContentAlignment.MiddleLeft;windowTitle.BackColor=Theme.Bg;windowTitle.UseMnemonic=false;windowBar.Controls.Add(windowTitle);
   var av=typeof(Program).Assembly.GetName().Version;
   windowVersion.Text="v"+(av!=null?av.Major+"."+av.Minor+"."+av.Build:"1.5.0");windowVersion.Visible=true;windowVersion.Font=Theme.F(8f);windowVersion.ForeColor=Theme.Muted;
   windowVersion.TextAlign=ContentAlignment.MiddleLeft;windowVersion.BackColor=Theme.Bg;windowVersion.UseMnemonic=false;windowBar.Controls.Add(windowVersion);
   topSearchBox.BackColor=Theme.Field;topSearchBox.ForeColor=Theme.Text;topSearchBox.BorderStyle=BorderStyle.FixedSingle;topSearchBox.Font=Theme.F(8.5f);
   topSearchBox.PlaceholderText=L.En?"Search apps or paste .exe path…":"Поиск или путь к .exe…";
   topSearchBox.AutoCompleteMode=AutoCompleteMode.SuggestAppend;
   topSearchBox.AutoCompleteSource=AutoCompleteSource.CustomSource;
   RefreshSearchSuggestions();
   topSearchBox.TextChanged+=(_,__)=>OnTopSearchChanged();
   topSearchBox.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;OnTopSearchSubmit();}};
   windowBar.Controls.Add(topSearchBox);
   Btn(windowBar,topDetectBtn,L.En?"Auto-detect":"Найти",new Rectangle(0,0,84,26),Theme.Raised,()=>AutoDetectAppsFromUi());
   Btn(windowBar,topAddAppBtn,L.En?"+ Add App":"+ Добавить",new Rectangle(0,0,88,26),Theme.Accent,()=>AddCustomAppFromUi());
   topAddAppBtn.ForeColor=Theme.ActionOn;
   windowBar.Controls.Add(windowMinimize);windowBar.Controls.Add(windowMaximize);windowBar.Controls.Add(windowClose);
   windowMinimize.TabIndex=100;windowMaximize.TabIndex=101;windowClose.TabIndex=102;
   windowMinimize.Click+=(_,__)=>WindowState=FormWindowState.Minimized;
   void ToggleMaximize(){WindowState=WindowState==FormWindowState.Maximized?FormWindowState.Normal:FormWindowState.Maximized;FitServiceViewport();}
   windowMaximize.Click+=(_,__)=>ToggleMaximize();
   windowClose.Click+=(_,__)=>Close();
   void Drag(object sender,MouseEventArgs e){if(e.Button!=MouseButtons.Left)return;if(e.Clicks==2){ToggleMaximize();return;}ReleaseCapture();SendMessage(Handle,0x00A1,(IntPtr)2,IntPtr.Zero);}
   windowBar.MouseDown+=Drag;windowTitle.MouseDown+=Drag;windowVersion.MouseDown+=Drag;windowMark.MouseDown+=Drag;
   windowBar.Paint+=(_,e)=>{using(var pen=new Pen(Theme.Divider))e.Graphics.DrawLine(pen,0,windowBar.Height-1,windowBar.Width,windowBar.Height-1);};
   LayoutChrome(1f,W-NavW);
  }
  void LayoutChrome(float scale,int width){
   if(windowBar==null||windowTitle==null)return;
   int R(int value)=>(int)Math.Round(value*scale);
   int barLeft=R(NavW),barW=Math.Max(1,width-barLeft),barH=R(ChromeH);
   windowBar.SetBounds(barLeft,0,barW,barH);
   windowMark.SetBounds(0,0,0,0);
   masterBridgeSwitch.SetBounds(R(14),(barH-R(18))/2,R(36),R(18));
   windowTitle.SetBounds(R(58),0,R(70),barH-1);
   windowVersion.SetBounds(R(128),0,R(52),barH-1);
   int btnRight=barW-R(120);
   int addW=R(88),detW=R(86),gap=R(6);
   int addX=Math.Max(R(186),btnRight-addW-R(8));
   int detX=Math.Max(R(186),addX-gap-detW);
   int searchX=R(186),searchW=Math.Max(0,detX-gap-searchX);
   topSearchBox.Visible=searchW>=R(90);
   topSearchBox.SetBounds(searchX,(barH-R(24))/2,searchW,R(24));
   topDetectBtn.Visible=detX>R(148);
   topDetectBtn.SetBounds(detX,(barH-R(26))/2,detW,R(26));
   topAddAppBtn.Visible=addX>R(148);
   topAddAppBtn.SetBounds(addX,(barH-R(26))/2,addW,R(26));
   windowMinimize.SetBounds(barW-R(120),0,R(40),barH-1);
   windowMaximize.SetBounds(barW-R(80),0,R(40),barH-1);
   windowClose.SetBounds(barW-R(40),0,R(40),barH-1);
   windowMinimize.AccessibleName=L.En?"Minimize":"Свернуть";
   windowMaximize.AccessibleName=L.En?"Maximize":"Развернуть";
   windowClose.AccessibleName=L.En?"Close":"Закрыть";
   windowBar.BringToFront();
  }
  void FixWindowSize(){
   if(fixingWindow||!IsHandleCreated||WindowState==FormWindowState.Minimized)return;
   fixingWindow=true;
   try{
    float scale=DeviceDpi/96f;var work=WindowWorkArea();
    var minSize=new Size(Math.Min(work.Width,(int)Math.Round(MinW*scale)),Math.Min(work.Height,(int)Math.Round(MinH*scale)));
    var defSize=new Size(Math.Min(work.Width,(int)Math.Round(W*scale)),Math.Min(work.Height,(int)Math.Round(H*scale)));
    MinimumSize=minSize;MaximumSize=Size.Empty;
    if(Width<minSize.Width||Height<minSize.Height)Size=defSize;
    var fitted=new Point(Math.Clamp(Left,work.Left,Math.Max(work.Left,work.Right-Width)),Math.Clamp(Top,work.Top,Math.Max(work.Top,work.Bottom-Height)));
    Location=windowSession.FitLocation(fitted);
   }finally{fixingWindow=false;}
  }
  protected override void WndProc(ref Message m){
   if(m.Msg==0x0084&&WindowState==FormWindowState.Normal){
    var pt=PointToClient(new Point((int)(m.LParam.ToInt64()&0xFFFF),(int)((m.LParam.ToInt64()>>16)&0xFFFF)));
    int grip=(int)Math.Round(7*LayoutScale);
    bool l=pt.X<grip,r=pt.X>=ClientSize.Width-grip,t=pt.Y<grip,b=pt.Y>=ClientSize.Height-grip;
    if(t&&l){m.Result=(IntPtr)13;return;}
    if(t&&r){m.Result=(IntPtr)14;return;}
    if(b&&l){m.Result=(IntPtr)16;return;}
    if(b&&r){m.Result=(IntPtr)17;return;}
    if(l){m.Result=(IntPtr)10;return;}
    if(r){m.Result=(IntPtr)11;return;}
    if(t){m.Result=(IntPtr)12;return;}
    if(b){m.Result=(IntPtr)15;return;}
   }
   bool dpi=m.Msg==0x02E0;
   if(dpi){MinimumSize=Size.Empty;MaximumSize=Size.Empty;}
   base.WndProc(ref m);
   if(dpi){FixWindowSize();FitServiceViewport();}
  }
 }

 internal enum CaptionKind{Min,Max,Close}
 internal sealed partial class CaptionButton:Surface {
  readonly CaptionKind kind;bool hot;
  public CaptionButton(CaptionKind kind){this.kind=kind;AccessibleRole=AccessibleRole.PushButton;Cursor=Cursors.Hand;}
  public CaptionButton(bool close):this(close?CaptionKind.Close:CaptionKind.Min){}
  protected override void OnMouseEnter(EventArgs e){hot=true;Invalidate();base.OnMouseEnter(e);}
  protected override void OnMouseLeave(EventArgs e){hot=false;Invalidate();base.OnMouseLeave(e);}
  protected override bool IsInputKey(Keys key)=>key==Keys.Space||key==Keys.Enter||base.IsInputKey(key);
  protected override void OnKeyUp(KeyEventArgs e){if(e.KeyCode==Keys.Space||e.KeyCode==Keys.Enter){OnClick(EventArgs.Empty);e.Handled=true;}base.OnKeyUp(e);}
  protected override void OnPaint(PaintEventArgs e){
   var g=e.Graphics;g.Clear(hot?(kind==CaptionKind.Close?Theme.Danger:Theme.Soft):Theme.Bg);
   g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
   float k=Theme.ScaleOf(this),cx=Width/2f,cy=Height/2f;
   using(var pen=new Pen(hot?Theme.Text:Theme.Muted,1.25f*k)){
    if(kind==CaptionKind.Close){g.DrawLine(pen,cx-4*k,cy-4*k,cx+4*k,cy+4*k);g.DrawLine(pen,cx+4*k,cy-4*k,cx-4*k,cy+4*k);}
    else if(kind==CaptionKind.Max){g.DrawRectangle(pen,cx-4.5f*k,cy-4.5f*k,9*k,9*k);}
    else g.DrawLine(pen,cx-5*k,cy,cx+5*k,cy);
   }
   if(Focused&&ShowFocusCues)Theme.FocusRing(g,this,3);
  }
 }
}
