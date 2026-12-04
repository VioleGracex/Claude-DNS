using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Forms;

namespace AntigravityGeminiDns {

 internal sealed class NavBar:Surface{
  public const int InfoIndex=4;
  public static readonly string[] Glyphs={"\uE7E8","\uE916","\uE90F","\uE713","\uE946"};
  public static readonly IconKind[] TabIcons={IconKind.Power,IconKind.Stopwatch,IconKind.Wrench,IconKind.Sliders,IconKind.Info};
  public static readonly string[] Labels={"Мост","Замер","Патч","Настройки","Инфо"};
  public static int Count=>Labels.Length;
  int sel;public event EventHandler SelectedChanged;
  bool updateDot;
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public bool UpdateAvailable{get=>updateDot;set{if(updateDot!=value){updateDot=value;if(sel==InfoIndex)AccessibleName=value?L.T("Инфо, есть обновление"):L.T(Labels[InfoIndex]);Invalidate();}}}
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public int Selected{get=>sel;set{if(value>=0&&value<Count&&sel!=value){sel=value;selA.To(value);AccessibleName=(value==InfoIndex&&updateDot)?L.T("Инфо, есть обновление"):L.T(Labels[value]);SelectedChanged?.Invoke(this,EventArgs.Empty);}}}
  int hot=-1,pressed=-1;
  readonly Anim selA;public NavBar(){Cursor=Cursors.Hand;AccessibleRole=AccessibleRole.PageTabList;AccessibleName=L.T(Labels[0]);selA=new Anim(this,0f,160);}
  protected override void OnMouseMove(MouseEventArgs e){base.OnMouseMove(e);int next=CellAt(e.X,Width);if(hot!=next){hot=next;Invalidate();}}
  protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hot=-1;Invalidate();}
  protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);if(e.Button==MouseButtons.Left){hot=pressed=CellAt(e.X,Width);Invalidate();}}
  protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);pressed=-1;Invalidate();}
  protected override void OnMouseCaptureChanged(EventArgs e){base.OnMouseCaptureChanged(e);pressed=-1;Invalidate();}
  protected override bool IsInputKey(Keys key)=>key==Keys.Left||key==Keys.Right||key==Keys.Home||key==Keys.End||base.IsInputKey(key);
  protected override void OnKeyDown(KeyEventArgs e){int next=e.KeyCode==Keys.Home?0:e.KeyCode==Keys.End?Count-1:e.KeyCode==Keys.Right?(sel+1)%Count:e.KeyCode==Keys.Left?(sel+Count-1)%Count:sel;if(next!=sel){Selected=next;e.Handled=true;}base.OnKeyDown(e);}
  protected override void OnMouseClick(MouseEventArgs e){if(e.Button!=MouseButtons.Left)return;Focus();Selected=CellAt(e.X,Width);base.OnMouseClick(e);}
  protected override AccessibleObject CreateAccessibilityInstance()=>new TabsAccessible(this);
  sealed class TabsAccessible:ControlAccessibleObject{
   readonly NavBar owner;
   public TabsAccessible(NavBar owner):base(owner){this.owner=owner;}
   public override int GetChildCount()=>Count;
   public override AccessibleObject GetChild(int index)=>index>=0&&index<Count?new TabAccessible(owner,index):null;
   public override AccessibleObject GetSelected()=>GetChild(owner.Selected);
   public override AccessibleObject GetFocused()=>owner.Focused?GetSelected():null;
  }
  sealed class TabAccessible:AccessibleObject{
   readonly NavBar owner;readonly int index;
   public TabAccessible(NavBar owner,int index){this.owner=owner;this.index=index;}
   public override string Name{get=>(index==InfoIndex&&owner.UpdateAvailable)?L.T("Инфо, есть обновление"):L.T(Labels[index]);set{}}
   public override AccessibleObject Parent=>owner.AccessibilityObject;
   public override AccessibleRole Role=>AccessibleRole.PageTab;
   public override AccessibleStates State=>AccessibleStates.Selectable|AccessibleStates.Focusable|
    (owner.Enabled?AccessibleStates.None:AccessibleStates.Unavailable)|
    (owner.Selected==index?AccessibleStates.Selected|(owner.Focused?AccessibleStates.Focused:AccessibleStates.None):AccessibleStates.None);
   public override Rectangle Bounds=>owner.RectangleToScreen(Pill(index,owner.Width,owner.Height,owner.K,Count));
   public override string DefaultAction=>L.En?"Select":"Выбрать";
   public override void DoDefaultAction(){if(owner.Enabled)owner.Selected=index;}
  }
  protected override void OnPaint(PaintEventArgs e){
   Paint(e.Graphics,Width,Height,K,selA.Value,updateDot,hot,pressed);
   e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
   if(Focused&&ShowFocusCues){
    var r=Pill(sel,Width,Height,K,Count);
    var focusRect=new RectangleF(r.X+4*K,4*K,Math.Max(1f,r.Width-8*K),Math.Max(1f,Height-8*K));
    using(var p=Theme.Round(focusRect,Theme.RadiusMd*K))using(var pen=new Pen(Theme.Focus,1.5f*K))e.Graphics.DrawPath(pen,p);
   }
  }

  // Shared sector boundaries for painting and hit testing; rounding adjacent edges
  // together prevents seams at fractional DPI. The selection slides as one piece.
  internal static Rectangle Pill(float pos,int width,int height,float k,int count){
   float cell=width/(float)count;int x=(int)Math.Round(pos*cell),right=(int)Math.Round((pos+1)*cell);
   return new Rectangle(x,0,right-x,height);
  }
  internal static int CellAt(int x,int width){
   if(x<0||x>=width)return -1;
   for(int index=0;index<Count;index++)if(x<Pill(index,width,0,1f,Count).Right)return index;
   return -1;
  }
  internal new static void Paint(Graphics g,int width,int height,float k,float pos)=>Paint(g,width,height,k,pos,false);
  internal new static void Paint(Graphics g,int width,int height,float k,float pos,bool updateAvailable,int hot=-1,int pressed=-1){
   g.SmoothingMode=SmoothingMode.AntiAlias;g.PixelOffsetMode=PixelOffsetMode.Half;
   using(var b=new SolidBrush(Theme.Card))g.FillRectangle(b,0,0,width,height);
   using(var pen=new Pen(Theme.Line,k))g.DrawLine(pen,0,k/2f,width,k/2f);
   int count=Count;
   var pill=Pill(pos,width,height,k,count);
   var activeRect=new RectangleF(pill.X+4*k,4*k,Math.Max(1f,pill.Width-8*k),Math.Max(1f,pill.Height-8*k));
   using(var p=Theme.Round(activeRect,Theme.RadiusMd*k))using(var b=new SolidBrush(Theme.NavSel))g.FillPath(b,p);
   if(hot>=0&&(hot!=pos||hot==pressed)){
    var cell=Pill(hot,width,height,k,count);
    var surface=new RectangleF(cell.X+4*k,4*k,Math.Max(1f,cell.Width-8*k),Math.Max(1f,height-8*k));
    using(var p=Theme.Round(surface,Theme.RadiusMd*k))using(var b=new SolidBrush(Color.FromArgb(hot==pressed?190:140,Theme.RowHover)))g.FillPath(b,p);
   }
   float barW=Math.Min(activeRect.Width*0.44f,22*k),barH=2*k;
   var barRect=new RectangleF(activeRect.X+(activeRect.Width-barW)/2f,activeRect.Y,barW,barH);
   using(var bp=Theme.Round(barRect,barH/2f))using(var bb=new SolidBrush(Theme.Accent))g.FillPath(bb,bp);
   using(var lfNorm=Theme.PaintFont(7.5f,k))using(var lfBold=Theme.PaintFont(7.5f,k,true)){
    const TextFormatFlags f=TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding|TextFormatFlags.SingleLine|TextFormatFlags.NoClipping;
    float iconSz=16*k,gap=4*k;
    int lh=TextRenderer.MeasureText(g,"Ag",lfBold,Size.Empty,TextFormatFlags.NoPadding|TextFormatFlags.SingleLine).Height;
    float top=pill.Y+(pill.Height-(iconSz+gap+lh))/2f+1*k;
    for(int i=0;i<count;i++){
     var cellPill=Pill(i,width,height,k,count);
     float active=Math.Max(0f,1f-Math.Abs(i-pos));
     Color iconInk=Theme.Mix(Theme.Muted,Theme.AccentHover,active);
     Color labelInk=Theme.Mix(Theme.Muted,Theme.Text,active);
     var iconBox=new RectangleF(cellPill.X+(cellPill.Width-iconSz)/2f,top,iconSz,iconSz);
     Icons.Draw(g,TabIcons[i],iconBox,iconInk);
     if(updateAvailable&&i==InfoIndex){
      float dot=5.5f*k;
      using(var db=new SolidBrush(Theme.AccentHover))g.FillEllipse(db,iconBox.Right-1f*k,iconBox.Top-1f*k,dot,dot);
     }
     var lf=active>=0.5f?lfBold:lfNorm;
     TextRenderer.DrawText(g,L.T(Labels[i]),lf,new Rectangle(cellPill.X-(int)(4*k),(int)Math.Round(top+iconSz+gap),cellPill.Width+(int)(8*k),lh),labelInk,f);
    }
   }
  }
 }
}
