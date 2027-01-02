using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Linq;
using System.Windows.Forms;
namespace AntigravityGeminiDns {
 internal class CompactDialog:Form {
  protected const int ChromeH=34;
#if TESTS
  bool offscreenCapture;
  protected override bool ShowWithoutActivation=>offscreenCapture||base.ShowWithoutActivation;
  internal void PrepareForCapture(){
   offscreenCapture=true;ShowInTaskbar=false;
   StartPosition=FormStartPosition.Manual;Location=new Point(-4000,-4000);
  }
#endif
  [DllImport("user32.dll")]static extern bool ReleaseCapture();
  [DllImport("user32.dll")]static extern IntPtr SendMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam);
  Panel chromeBar;
  protected void BuildDialogChrome(){
   float k=Theme.ScaleOf(this);
   var bar=chromeBar=new Panel{Dock=DockStyle.Top,Height=(int)Math.Round(ChromeH*k),BackColor=Theme.Bg};
   var title=new Label{Text=Text,Dock=DockStyle.Fill,Padding=new Padding((int)Math.Round(16*k),0,0,1),TextAlign=ContentAlignment.MiddleLeft,ForeColor=Theme.Text,Font=Theme.F(9,true)};
   var close=new CaptionButton(true){Dock=DockStyle.Right,Width=(int)Math.Round(38*k),AccessibleName=L.T("Закрыть")};
   close.Click+=(_,__)=>Close();bar.Controls.Add(title);bar.Controls.Add(close);Controls.Add(bar);bar.BringToFront();
   bar.Paint+=(_,e)=>{using(var pen=new Pen(Theme.Divider))e.Graphics.DrawLine(pen,0,bar.Height-1,bar.Width,bar.Height-1);};
   void Drag(object s,MouseEventArgs e){if(e.Button!=MouseButtons.Left)return;ReleaseCapture();SendMessage(Handle,0x00A1,(IntPtr)2,IntPtr.Zero);}
   title.MouseDown+=Drag;bar.MouseDown+=Drag;
  }
  static IEnumerable<PillButton> WalkButtons(Control root){
   foreach(Control c in root.Controls){
    if(c is PillButton pb)yield return pb;
    foreach(var nested in WalkButtons(c))yield return nested;
   }
  }
  internal void FitToWorkArea(){
   var work=Screen.FromControl(this).WorkingArea;if(Height>work.Height)Height=work.Height;if(Width>work.Width)Width=work.Width;
   float k=Theme.ScaleOf(this);
   if(chromeBar!=null)chromeBar.Height=(int)Math.Round(ChromeH*k);
   int margin=(int)Math.Round(14*k),gap=(int)Math.Round(8*k);
   var buttons=WalkButtons(this).OrderBy(b=>b.Parent==this?b.Left:PointToClient(b.Parent.PointToScreen(b.Location)).X).ToArray();
   if(buttons.Length==2){
    if(buttons[0].Parent==this&&buttons[1].Parent==this){
     int width=Math.Max(40,(ClientSize.Width-2*margin-gap)/2);
     buttons[0].Left=margin;buttons[0].Width=width;buttons[1].Left=margin+width+gap;buttons[1].Width=width;
    }else if(buttons[0].Parent is TableLayoutPanel tlp&&buttons[1].Parent==tlp){
     int padV=(int)Math.Round(10*k),padB=(int)Math.Round(14*k),btnH=(int)Math.Round(34*k);
     tlp.Padding=new Padding((int)Math.Round(10*k),padV,(int)Math.Round(10*k),padB);
     tlp.Height=Math.Min(Math.Max(btnH+padV+padB,tlp.Height),Math.Max(btnH+8,ClientSize.Height/3));
     var m=new Padding((int)Math.Round(4*k),0,(int)Math.Round(4*k),0);
     buttons[0].Margin=m;buttons[1].Margin=m;
     tlp.PerformLayout();
    }
   }
   if(!ShowWithoutActivation)Location=new Point(Math.Clamp(Left,work.Left,work.Right-Width),Math.Clamp(Top,work.Top,work.Bottom-Height));
  }
  protected override void OnHandleCreated(EventArgs e){
   base.OnHandleCreated(e);
   WindowsCapabilities.ApplyDarkChrome(Handle,Theme.Bg,Theme.Text);
  }
  protected override void OnPaint(PaintEventArgs e){
   base.OnPaint(e);
   if(!WindowsCapabilities.SupportsDwmBorderColor){
    using var pen=new Pen(Theme.Line,1f);
    e.Graphics.DrawRectangle(pen,0,0,ClientSize.Width-1,ClientSize.Height-1);
   }
  }
  protected override void OnShown(EventArgs e){base.OnShown(e);FitToWorkArea();}
  protected override bool ProcessCmdKey(ref Message msg,Keys key){if(key==Keys.Escape){Close();return true;}return base.ProcessCmdKey(ref msg,key);}
 }
}
