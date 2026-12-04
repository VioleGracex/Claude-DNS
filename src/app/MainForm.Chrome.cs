using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 public sealed partial class MainForm {
  readonly Panel windowBar=new Panel();
  readonly CaptionButton windowMinimize=new CaptionButton(false),windowClose=new CaptionButton(true);
  readonly LogoBox windowMark=new LogoBox();
  readonly Label windowTitle=new Label(),windowVersion=new Label();
  bool fixingWindow;
  partial void OverrideWorkAreaForTests(ref bool handled,ref Rectangle area);
  Rectangle WindowWorkArea(){bool handled=false;Rectangle area=default;OverrideWorkAreaForTests(ref handled,ref area);return handled?area:Screen.FromControl(this).WorkingArea;}
  [DllImport("user32.dll")]static extern bool ReleaseCapture();
  [DllImport("user32.dll")]static extern IntPtr SendMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam);

  void BuildChrome(){
   windowBar.BackColor=Theme.Bg;windowBar.TabStop=false;Controls.Add(windowBar);
   windowMark.TabStop=false;windowBar.Controls.Add(windowMark);
   windowTitle.Text="AI DNS";windowTitle.Font=Theme.F(9f,true);windowTitle.ForeColor=Theme.Text;
   windowTitle.TextAlign=ContentAlignment.MiddleLeft;windowTitle.BackColor=Theme.Bg;windowTitle.UseMnemonic=false;windowBar.Controls.Add(windowTitle);
   windowVersion.Text="";windowVersion.Visible=false;windowVersion.Font=Theme.F(8.25f);windowVersion.ForeColor=Theme.Muted;
   windowVersion.TextAlign=ContentAlignment.MiddleLeft;windowVersion.BackColor=Theme.Bg;windowVersion.UseMnemonic=false;windowBar.Controls.Add(windowVersion);
   windowBar.Controls.Add(windowMinimize);windowBar.Controls.Add(windowClose);
   windowMinimize.TabIndex=100;windowClose.TabIndex=101;
   windowMinimize.Click+=(_,__)=>WindowState=FormWindowState.Minimized;
   windowClose.Click+=(_,__)=>Close();
   void Drag(object sender,MouseEventArgs e){if(e.Button!=MouseButtons.Left)return;ReleaseCapture();SendMessage(Handle,0x00A1,(IntPtr)2,IntPtr.Zero);}
   windowBar.MouseDown+=Drag;windowTitle.MouseDown+=Drag;windowVersion.MouseDown+=Drag;windowMark.MouseDown+=Drag;
   windowBar.Paint+=(_,e)=>{using(var pen=new Pen(Theme.Divider))e.Graphics.DrawLine(pen,0,windowBar.Height-1,windowBar.Width,windowBar.Height-1);};
   LayoutChrome(1f,W);
  }
  void LayoutChrome(float scale,int width){
   if(windowBar==null||windowTitle==null)return;
   int R(int value)=>(int)Math.Round(value*scale);
   windowBar.SetBounds(0,0,width,R(ChromeH));
   windowMark.SetBounds(R(14),R(8),R(18),R(18));
   int titleX=R(40);
   windowTitle.SetBounds(titleX,0,Math.Max(1,width-R(86)-titleX),R(ChromeH)-1);
   windowVersion.SetBounds(0,0,0,0);
   windowMinimize.SetBounds(width-R(80),0,R(40),R(ChromeH)-1);windowClose.SetBounds(width-R(40),0,R(40),R(ChromeH)-1);
   windowMinimize.AccessibleName=L.En?"Minimize":"Свернуть";windowClose.AccessibleName=L.En?"Close":"Закрыть";
   windowBar.BringToFront();
  }
  void FixWindowSize(){
   if(fixingWindow||!IsHandleCreated||WindowState==FormWindowState.Minimized)return;
   fixingWindow=true;
   try{
    float scale=DeviceDpi/96f;var work=WindowWorkArea();
    var size=new Size(Math.Min(work.Width,(int)Math.Round(W*scale)),Math.Min(work.Height,(int)Math.Round(H*scale)));
    MinimumSize=Size.Empty;MaximumSize=Size.Empty;
    if(WindowState==FormWindowState.Maximized)WindowState=FormWindowState.Normal;
    // WinForms may constrain MinimumSize just inside the monitor work area.
    // Lock the other bounds to the accepted value rather than leaving a resize gap.
    MinimumSize=size;size=MinimumSize;MaximumSize=size;Size=size;
    var fitted=new Point(Math.Clamp(Left,work.Left,Math.Max(work.Left,work.Right-Width)),Math.Clamp(Top,work.Top,Math.Max(work.Top,work.Bottom-Height)));
    Location=windowSession.FitLocation(fitted);   // a render/self-test window keeps its size logic but stays off the desktop (see the constructor)
   }finally{fixingWindow=false;}
  }
  protected override void WndProc(ref Message m){
   if(m.Msg==0x0112){long command=m.WParam.ToInt64()&0xFFF0;if(command==0xF000||command==0xF030){m.Result=IntPtr.Zero;return;}}
   bool dpi=m.Msg==0x02E0;
   if(dpi){MinimumSize=Size.Empty;MaximumSize=Size.Empty;}
   base.WndProc(ref m);
   if(dpi){FixWindowSize();FitServiceViewport();}
  }
 }

 internal sealed partial class CaptionButton:Surface {
  readonly bool close;bool hot;
  public CaptionButton(bool close){this.close=close;AccessibleRole=AccessibleRole.PushButton;Cursor=Cursors.Hand;}
  protected override void OnMouseEnter(EventArgs e){hot=true;Invalidate();base.OnMouseEnter(e);}
  protected override void OnMouseLeave(EventArgs e){hot=false;Invalidate();base.OnMouseLeave(e);}
  protected override bool IsInputKey(Keys key)=>key==Keys.Space||key==Keys.Enter||base.IsInputKey(key);
  protected override void OnKeyUp(KeyEventArgs e){if(e.KeyCode==Keys.Space||e.KeyCode==Keys.Enter){OnClick(EventArgs.Empty);e.Handled=true;}base.OnKeyUp(e);}
  protected override void OnPaint(PaintEventArgs e){
   var g=e.Graphics;g.Clear(hot?(close?Theme.Danger:Theme.Soft):Theme.Bg);
   g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
   float k=Theme.ScaleOf(this),cx=Width/2f,cy=Height/2f;
   using(var pen=new Pen(hot?Theme.Text:Theme.Muted,1.25f*k)){
    if(close){g.DrawLine(pen,cx-4*k,cy-4*k,cx+4*k,cy+4*k);g.DrawLine(pen,cx+4*k,cy-4*k,cx-4*k,cy+4*k);}
    else g.DrawLine(pen,cx-5*k,cy,cx+5*k,cy);
   }
   if(Focused&&ShowFocusCues)Theme.FocusRing(g,this,3);
  }
 }
}
