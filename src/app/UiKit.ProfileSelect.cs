using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;

namespace AntigravityGeminiDns {

 internal sealed partial class PillSelect:Surface{
  public int HeaderHeight;
  public bool AccentBorder;   // the card of the chosen profile: its outline is the accent colour, not the neutral line
  public readonly List<string> Items=new List<string>();int sel;ContextMenuStrip menu;ProfileDropdownList dropdownList;readonly Anim hoverA;
  public event EventHandler SelectedIndexChanged;
  public event EventHandler DropDownOpening;   // the list is about to open (the owner may start measuring)
  public event EventHandler ReserveExpandedChanged;
  public Func<int,(string text,Color dot)> Detail;
  public Func<int,bool> IsReserve;
  public bool ReserveExpanded;
  public Func<(string text,Color dot)> HeaderStatus;
  public Func<string> HeaderTag;
  readonly ToolTip tip=Theme.CreateToolTip(10000);string tipText;
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public string Tip{get=>tipText;set=>tipText=value;}   // kept for accessibility/tests; never shown as a hover popup
  protected override void Dispose(bool disposing){if(disposing)tip.Dispose();base.Dispose(disposing);}
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public int SelectedIndex{get=>sel;set{if(value<0||value>=Items.Count||value==sel)return;sel=value;Invalidate();AccessibilityNotifyClients(AccessibleEvents.Selection,-1);AccessibilityNotifyClients(AccessibleEvents.ValueChange,-1);SelectedIndexChanged?.Invoke(this,EventArgs.Empty);}}
  public void SetSelectedSilently(int i){if(i>=0&&i<Items.Count){sel=i;Invalidate();AccessibilityNotifyClients(AccessibleEvents.Selection,-1);AccessibilityNotifyClients(AccessibleEvents.ValueChange,-1);}}

  public void RefreshDetails(){Invalidate();if(dropdownList!=null&&!dropdownList.IsDisposed)dropdownList.Invalidate();if(menu!=null&&!menu.IsDisposed)menu.Invalidate();}
  internal int DropdownRowCount=>dropdownList!=null&&!dropdownList.IsDisposed?dropdownList.DisplayRowCount:0;
  internal Rectangle DropdownRowBounds(int displayIndex)=>dropdownList!=null&&!dropdownList.IsDisposed?dropdownList.RowBoundsInHost(displayIndex):Rectangle.Empty;
#if TESTS
  internal void ToggleDropdownReserveForTest(){if(dropdownList!=null&&!dropdownList.IsDisposed)dropdownList.TriggerReserveToggleForTest();}
#endif
  protected override AccessibleObject CreateAccessibilityInstance()=>new SelectionAccessible(this);
  sealed class SelectionAccessible:ControlAccessibleObject{
   readonly PillSelect owner;public SelectionAccessible(PillSelect c):base(c){owner=c;}
   public override string DefaultAction=>L.En?"Open":"Открыть";
   public override void DoDefaultAction(){if(owner.Enabled)owner.OnClick(EventArgs.Empty);}
   public override string Value {get=>owner.sel>=0&&owner.sel<owner.Items.Count?owner.Items[owner.sel]:"";set{}}
   public override int GetChildCount()=>owner.Items.Count;
   public override AccessibleObject GetChild(int index)=>index>=0&&index<GetChildCount()?new ItemAccessible(owner,index):null;
   public override AccessibleObject GetSelected()=>GetChild(owner.sel);
  }
  sealed class ItemAccessible:AccessibleObject{
   readonly PillSelect owner;readonly int index;public ItemAccessible(PillSelect c,int i){owner=c;index=i;}
   public override string Name {get=>index<owner.Items.Count?owner.Items[index]:"";set{}}
   public override AccessibleRole Role=>AccessibleRole.ListItem;
   public override AccessibleObject Parent=>owner.AccessibilityObject;
   public override AccessibleStates State=>AccessibleStates.Selectable|(owner.Enabled?AccessibleStates.None:AccessibleStates.Unavailable)|(owner.sel==index?AccessibleStates.Selected:AccessibleStates.None)|(owner.Focused&&owner.sel==index?AccessibleStates.Focused:AccessibleStates.None);
   public override Rectangle Bounds=>owner.RectangleToScreen(owner.ClientRectangle);
   public override void Select(AccessibleSelection flags){if(owner.Enabled){owner.SelectedIndex=index;}}
   public override void DoDefaultAction()=>Select(AccessibleSelection.TakeSelection);
  }
  public PillSelect(){Cursor=Cursors.Hand;Font=Theme.F(10);AccessibleRole=AccessibleRole.ComboBox;hoverA=new Anim(this,0f,Theme.HoverMs);}
  protected override bool IsInputKey(Keys key)=>key==Keys.Space||key==Keys.Enter||key==Keys.Down||key==Keys.Up||base.IsInputKey(key);
  protected override void OnKeyDown(KeyEventArgs e){if(e.KeyCode==Keys.Space||e.KeyCode==Keys.Enter||e.KeyCode==Keys.Down){OnClick(EventArgs.Empty);e.Handled=true;}base.OnKeyDown(e);}
  // Windows reports a leave when the pointer passes onto a child window (the board of the card), although it is still on the card: such a leave is not one.
  [DllImport("user32.dll")]static extern IntPtr WindowFromPoint(Point point);
  [DllImport("user32.dll")]static extern bool IsChild(IntPtr parent,IntPtr window);
  bool PointerOnCard(){if(!IsHandleCreated||!Visible)return false;var at=Cursor.Position;if(!RectangleToScreen(ClientRectangle).Contains(at))return false;var w=WindowFromPoint(at);return w==Handle||IsChild(Handle,w);}
  protected override void OnMouseEnter(EventArgs e){hoverA.To(1f);base.OnMouseEnter(e);}
  protected override void OnMouseMove(MouseEventArgs e){if(Enabled)hoverA.To(1f);base.OnMouseMove(e);}
  protected override void OnMouseLeave(EventArgs e){if(!PointerOnCard())hoverA.To(0f);base.OnMouseLeave(e);}
  protected override void OnEnabledChanged(EventArgs e){if(!Enabled)hoverA.To(0f,true);Invalidate();base.OnEnabledChanged(e);}

  internal const TextFormatFlags Flags=TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPadding;

  sealed class BlankPopupRenderer:ToolStripProfessionalRenderer{
   public BlankPopupRenderer():base(new DarkColors()){RoundedEdges=false;}
   protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e){}
   protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e){using var b=new SolidBrush(Theme.Card);e.Graphics.FillRectangle(b,e.AffectedBounds);}
  }

  // Custom scrollable dropdown list hosted inside ContextMenuStrip (ToolStripControlHost):
  // full mouse-wheel scrolling + rounded scrollbar matching BenchTable, pinned reserve pool toggle,
  // strict GDI clipping, keyboard navigation, and zero native ToolStrip up/down arrow buttons.
  sealed class ProfileDropdownList:Surface{
   readonly PillSelect owner;
   readonly List<int> primaryIdx;
   readonly List<int> reserveIdx;
   readonly float scale;
   readonly Action<int> onPick;
   readonly Action onToggleReserve;
   readonly Action onClose;
   public bool DrawOwnBorder;
   int scrollPx;
   int hotSlot=-2;   // >=0 display row index, -3 reserve toggle footer
   int focusedSlot;
   bool draggingThumb;
   int dragOffsetY;

   public ProfileDropdownList(PillSelect owner,List<int> primaryIdx,List<int> reserveIdx,float scale,Action<int> onPick,Action onToggleReserve,Action onClose){
    this.owner=owner;this.primaryIdx=primaryIdx;this.reserveIdx=reserveIdx;this.scale=scale;
    this.onPick=onPick;this.onToggleReserve=onToggleReserve;this.onClose=onClose;
    BackColor=Theme.Card;ForeColor=Theme.Text;Font=Theme.PaintFont(9.5f,scale);Cursor=Cursors.Hand;
    focusedSlot=DisplayIndexOfItem(owner.sel);
    if(focusedSlot<0)focusedSlot=0;
   }

   bool HasReserve=>reserveIdx.Count>0;
   bool ReserveExpanded=>HasReserve&&owner.ReserveExpanded;
   float RowH=>34*scale;
   float TopPad=>4*scale;
   float ToggleRowH=>HasReserve?30*scale:0f;
   float SectionHeaderH=>ReserveExpanded?22*scale:0f;
   int ViewportTop=>(int)Math.Ceiling(TopPad);
   int ViewportBottom=>Math.Max(ViewportTop+1,(int)Math.Floor(Height-ToggleRowH-4*scale));
   float ViewportH=>Math.Max(1f,ViewportBottom-ViewportTop);
   int DisplayCount=>primaryIdx.Count+(ReserveExpanded?reserveIdx.Count:0);
   float TotalContentH=>DisplayCount*RowH+SectionHeaderH;
   int MaxScroll=>Math.Max(0,(int)Math.Ceiling(TotalContentH-ViewportH));
   bool NeedsScroll=>MaxScroll>1;
   void ClampScroll(){scrollPx=Math.Clamp(scrollPx,0,MaxScroll);}

   public int DesiredHeight(){
    int content=(int)Math.Ceiling(TopPad+TotalContentH+ToggleRowH+4*scale);
    return Math.Max((int)Math.Ceiling(RowH+TopPad*2),content);
   }

   int ItemIndexAt(int displayIdx){
    if(displayIdx<0)return -1;
    if(displayIdx<primaryIdx.Count)return primaryIdx[displayIdx];
    int ri=displayIdx-primaryIdx.Count;
    return ReserveExpanded&&ri>=0&&ri<reserveIdx.Count?reserveIdx[ri]:-1;
   }

   int DisplayIndexOfItem(int itemIdx){
    int p=primaryIdx.IndexOf(itemIdx);
    if(p>=0)return p;
    if(ReserveExpanded){
     int r=reserveIdx.IndexOf(itemIdx);
     if(r>=0)return primaryIdx.Count+r;
    }
    return -1;
   }

   float RowTopInContent(int displayIdx){
    float y=displayIdx*RowH;
    if(ReserveExpanded&&displayIdx>=primaryIdx.Count)y+=SectionHeaderH;
    return y;
   }

   float SectionTopInContent=>primaryIdx.Count*RowH;

   public void ScrollToSelected(){
    int idx=DisplayIndexOfItem(owner.sel);
    if(idx<0)return;
    EnsureVisible(idx);
    Invalidate();
   }

   public void ScrollForReserveToggle(){
    if(ReserveExpanded){
     scrollPx=(int)Math.Round(Math.Max(0,(primaryIdx.Count-2)*RowH));
    }else{
     scrollPx=0;
    }
    ClampScroll();
    Invalidate();
   }

   void EnsureVisible(int displayIdx){
    ClampScroll();
    if(!NeedsScroll)return;
    float top=RowTopInContent(displayIdx),bot=top+RowH;
    if(top<scrollPx)scrollPx=(int)Math.Floor(top);
    else if(bot>scrollPx+ViewportH)scrollPx=(int)Math.Ceiling(bot-ViewportH);
    ClampScroll();
   }

   RectangleF ScrollThumbRect(){
    float pad=4*scale,tw=4*scale,x=Width-tw-4*scale,trackTop=ViewportTop+pad,trackH=Math.Max(1f,ViewportBottom-trackTop-pad);
    float ratio=Math.Clamp(ViewportH/Math.Max(1f,TotalContentH),0f,1f);
    float thumbH=Math.Max(20*scale,Math.Min(trackH,trackH*ratio));
    float t=MaxScroll<=0?0f:Math.Clamp((float)scrollPx/MaxScroll,0f,1f);
    return new RectangleF(x,trackTop+(trackH-thumbH)*t,tw,thumbH);
   }

   int HitTestSlot(int y){
    if(HasReserve&&y>=ViewportBottom)return -3;
    if(y<ViewportTop||y>=ViewportBottom)return -1;
    float cy=y-ViewportTop+scrollPx;
    float primEnd=primaryIdx.Count*RowH;
    if(cy<primEnd){int i=(int)(cy/RowH);return i>=0&&i<primaryIdx.Count?i:-1;}
    if(ReserveExpanded){
     float secEnd=primEnd+SectionHeaderH;
     if(cy<secEnd)return -1;
     int ri=(int)((cy-secEnd)/RowH);
     return ri>=0&&ri<reserveIdx.Count?primaryIdx.Count+ri:-1;
    }
    return -1;
   }

   protected override bool IsInputKey(Keys key)=>key==Keys.Up||key==Keys.Down||key==Keys.Home||key==Keys.End||key==Keys.PageUp||key==Keys.PageDown||key==Keys.Enter||key==Keys.Space||key==Keys.Escape||base.IsInputKey(key);

   protected override void OnKeyDown(KeyEventArgs e){
    if(e.KeyCode==Keys.Escape){onClose();e.Handled=true;return;}
    int count=DisplayCount;
    if(count>0&&(e.KeyCode==Keys.Up||e.KeyCode==Keys.Down||e.KeyCode==Keys.Home||e.KeyCode==Keys.End||e.KeyCode==Keys.PageUp||e.KeyCode==Keys.PageDown)){
     int page=Math.Max(1,(int)(ViewportH/RowH));
     focusedSlot=e.KeyCode switch{
      Keys.Home=>0,
      Keys.End=>count-1,
      Keys.Up=>Math.Clamp(focusedSlot-1,0,count-1),
      Keys.Down=>Math.Clamp(focusedSlot+1,0,count-1),
      Keys.PageUp=>Math.Clamp(focusedSlot-page,0,count-1),
      Keys.PageDown=>Math.Clamp(focusedSlot+page,0,count-1),
      _=>focusedSlot
     };
     hotSlot=focusedSlot;
     EnsureVisible(focusedSlot);
     Invalidate();
     e.Handled=true;
     return;
    }
    if((e.KeyCode==Keys.Enter||e.KeyCode==Keys.Space)&&count>0){
     int pick=ItemIndexAt(Math.Clamp(focusedSlot,0,count-1));
     if(pick>=0)onPick(pick);
     e.Handled=true;
     return;
    }
    base.OnKeyDown(e);
   }

   protected override void OnMouseWheel(MouseEventArgs e){
    base.OnMouseWheel(e);
    if(!NeedsScroll)return;
    int step=(int)Math.Round(RowH*1.5f);
    scrollPx=Math.Clamp(scrollPx-(e.Delta>0?step:-step),0,MaxScroll);
    Invalidate();
   }

   protected override void OnSizeChanged(EventArgs e){base.OnSizeChanged(e);ClampScroll();}
   protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);if(hotSlot!=-2){hotSlot=-2;Invalidate();}}

   protected override void OnMouseDown(MouseEventArgs e){
    base.OnMouseDown(e);
    if(e.Button==MouseButtons.Left&&NeedsScroll&&e.X>=Width-(int)(14*scale)&&e.Y>=ViewportTop&&e.Y<ViewportBottom){
     var thumb=ScrollThumbRect();
     if(e.Y>=thumb.Top&&e.Y<=thumb.Bottom){draggingThumb=true;dragOffsetY=(int)(e.Y-thumb.Top);Capture=true;}
     else{
      int page=(int)Math.Max(RowH,ViewportH-RowH);
      scrollPx=Math.Clamp(scrollPx+(e.Y<thumb.Top?-page:page),0,MaxScroll);
      Invalidate();
     }
    }
   }

   protected override void OnMouseUp(MouseEventArgs e){
    base.OnMouseUp(e);
    if(draggingThumb){draggingThumb=false;Capture=false;Invalidate();}
   }

   protected override void OnMouseMove(MouseEventArgs e){
    base.OnMouseMove(e);
    if(draggingThumb&&NeedsScroll){
     float pad=4*scale,trackTop=ViewportTop+pad,trackH=Math.Max(1f,ViewportBottom-trackTop-pad);
     var thumb=ScrollThumbRect();
     float travel=Math.Max(1f,trackH-thumb.Height);
     float t=Math.Clamp((e.Y-dragOffsetY-trackTop)/travel,0f,1f);
     scrollPx=Math.Clamp((int)Math.Round(t*MaxScroll),0,MaxScroll);
     Invalidate();
     return;
    }
    int slot=NeedsScroll&&e.X>=Width-(int)(14*scale)&&e.Y>=ViewportTop&&e.Y<ViewportBottom?-1:HitTestSlot(e.Y);
    if(slot!=hotSlot){hotSlot=slot;Invalidate();}
    Cursor=slot>=0||slot==-3?Cursors.Hand:Cursors.Default;
   }

   protected override void OnMouseClick(MouseEventArgs e){
    base.OnMouseClick(e);
    if(e.Button!=MouseButtons.Left)return;
    if(NeedsScroll&&e.X>=Width-(int)(14*scale)&&e.Y>=ViewportTop&&e.Y<ViewportBottom)return;
    int slot=HitTestSlot(e.Y);
    if(slot==-3){onToggleReserve();return;}
    int pick=ItemIndexAt(slot);
    if(pick>=0)onPick(pick);
   }

   protected override void OnPaint(PaintEventArgs e){
    var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;float k=scale;
    ClampScroll();
    using(var bg=new SolidBrush(Theme.Card))g.FillRectangle(bg,ClientRectangle);
    bool showScroll=NeedsScroll;
    float scrollReserve=showScroll?12*k:0f;
    float rowW=Math.Max(1f,Width-scrollReserve);
    int clipTop=ViewportTop,clipBot=ViewportBottom;
    var clipFlags=Flags|TextFormatFlags.PreserveGraphicsClipping;
    var clipState=g.Save();
    g.SetClip(new Rectangle(1,clipTop,Math.Max(1,Width-2),Math.Max(1,clipBot-clipTop)));

    bool hasDetail=owner.Detail!=null;
    int colW=hasDetail?(int)Math.Round(DetailW*k):0;
    int pad=(int)Math.Round(16*k);
    int count=DisplayCount;
    for(int d=0;d<count;d++){
     float rowTop=clipTop+RowTopInContent(d)-scrollPx;
     if(rowTop+RowH<=clipTop||rowTop>=clipBot)continue;
     int idx=ItemIndexAt(d);
     if(idx<0||idx>=owner.Items.Count)continue;
     bool current=idx==owner.sel;
     bool hovered=d==hotSlot;
     if(hovered||current){
      var r=new RectangleF(4*k,rowTop+1.5f*k,rowW-8*k,RowH-3*k);
      using(var p=Theme.Round(r,Theme.RadiusMd*k))using(var b=new SolidBrush(hovered?Theme.Soft:Theme.Mix(Theme.Card,Theme.Accent,.10f)))g.FillPath(b,p);
      if(current)using(var p=Theme.Round(new RectangleF(4*k,r.Y+r.Height/2f-8*k,3*k,16*k),1.5f*k))using(var b=new SolidBrush(Theme.AccentHover))g.FillPath(b,p);
     }
     var (name,tag)=SplitLabel(owner.Items[idx]);
     int ry=(int)Math.Round(rowTop),rh=(int)Math.Round(RowH);
     using(var nf=Theme.PaintFont(9.5f,k,current)){
      int room=Math.Max(1,(int)rowW-colW-(hasDetail?3:2)*pad);
      int nw=Math.Min(room,TextRenderer.MeasureText(g,name,nf,Size.Empty,Flags).Width);
      if(tag.Length>0)using(var tf=Theme.PaintFont(7f,k,true))nw=Math.Min(nw,room-TextRenderer.MeasureText(g,tag,tf,Size.Empty,Flags).Width-(int)(20*k));
      TextRenderer.DrawText(g,name,nf,new Rectangle(pad,ry,Math.Max(1,nw),rh),current?Color.White:Theme.Text,clipFlags|TextFormatFlags.EndEllipsis);
      if(tag.Length>0)PaintTag(g,tag,new RectangleF(pad+nw+8*k,ry,0,rh),TagTint(tag),k);
     }
     if(hasDetail)using(var df=Theme.PaintFont(9.5f,k))PaintDetail(g,df,owner.DetailOf(idx),new Rectangle((int)rowW-colW-(int)(12*k),ry,colW,rh),k,true);
    }

    if(ReserveExpanded){
     float secY=clipTop+SectionTopInContent-scrollPx,secH=SectionHeaderH;
     if(secY+secH>clipTop&&secY<clipBot){
      using(var pen=new Pen(Theme.Divider,k))g.DrawLine(pen,12*k,secY+1*k,rowW-12*k,secY+1*k);
      using(var sf=Theme.PaintFont(7.5f,k,true))
       TextRenderer.DrawText(g,L.T("РЕЗЕРВНЫЙ ПУЛ"),sf,new Rectangle(pad,(int)(secY+2*k),Math.Max(1,(int)(rowW-2*pad)),(int)(secH-2*k)),Theme.Muted,clipFlags);
     }
    }
    g.Restore(clipState);

    if(showScroll){
     var thumb=ScrollThumbRect();
     using(var p=Theme.Round(thumb,thumb.Width/2f))using(var b=new SolidBrush(draggingThumb?Theme.Accent:Theme.BorderStrong))g.FillPath(b,p);
    }

    if(HasReserve){
     float togY=clipBot,togH=ToggleRowH;
     using(var pen=new Pen(Theme.Divider,k))g.DrawLine(pen,12*k,togY,Width-12*k,togY);
     var tr=new RectangleF(5*k,togY+2*k,Width-10*k,togH-2*k);
     if(hotSlot==-3)using(var path=Theme.Round(tr,Theme.RadiusSm*k))using(var b=new SolidBrush(Theme.RowHover))g.FillPath(b,path);
     string toggleText=ReserveExpanded?("▾  "+L.T("Скрыть резервный пул")+" ("+reserveIdx.Count+")"):("▸  "+L.T("Резервный пул")+" ("+reserveIdx.Count+")");
     using(var tf=Theme.PaintFont(8.25f,k,true)){
      TextRenderer.DrawText(g,toggleText,tf,Rectangle.Round(tr),hotSlot==-3?Theme.StatusInfo:Theme.Muted,Flags|TextFormatFlags.HorizontalCenter);
     }
    }

    if(DrawOwnBorder){
     using var pen=new Pen(Theme.Line,1f);
     g.DrawRectangle(pen,0,0,Width-1,Height-1);
    }
   }
   internal int DisplayRowCount=>DisplayCount;
   internal bool ShowsScrollbar=>NeedsScroll;
   internal Rectangle RowBoundsInHost(int displayIndex){
    if(displayIndex<0||displayIndex>=DisplayCount)return Rectangle.Empty;
    int y=(int)Math.Round(ViewportTop+RowTopInContent(displayIndex)-scrollPx);
    int h=(int)Math.Round(RowH);
    int w=Math.Max(1,(int)Math.Round(Width-(NeedsScroll?12*scale:0f)));
    return new Rectangle(Location.X,Location.Y+y,w,h);
   }
#if TESTS
   internal void TriggerReserveToggleForTest(){if(HasReserve)onToggleReserve?.Invoke();}
#endif
   internal void HandleWheelDelta(int delta){
    if(!NeedsScroll)return;
    int step=Math.Max(1,(int)Math.Round(RowH*1.5f));
    scrollPx=Math.Clamp(scrollPx-(delta>0?step:-step),0,MaxScroll);
    Invalidate();
   }
  }

  void OpenDropDown(bool fromToggle=false){
   if(!Enabled||Items.Count==0)return;
   if(!fromToggle)DropDownOpening?.Invoke(this,EventArgs.Empty);
   if(!fromToggle&&IsReserve!=null&&sel>=0&&sel<Items.Count&&IsReserve(sel))ReserveExpanded=true;
   float k=K;
   var primaryIdx=new List<int>();var reserveIdx=new List<int>();
   for(int i=0;i<Items.Count;i++){if(IsReserve!=null&&IsReserve(i))reserveIdx.Add(i);else primaryIdx.Add(i);}

   var m=menu=new ContextMenuStrip{
    Renderer=new BlankPopupRenderer(),
    LayoutStyle=ToolStripLayoutStyle.Flow,
    ShowImageMargin=false,ShowCheckMargin=false,
    AutoSize=false,Width=Width,
    BackColor=Theme.Card,ForeColor=Theme.Text,
    Padding=Padding.Empty,Margin=Padding.Empty
   };
   if(m.LayoutSettings is FlowLayoutSettings fls){fls.FlowDirection=FlowDirection.TopDown;fls.WrapContents=false;}

   ProfileDropdownList list=null;
   ToolStripControlHost host=null;

   void SyncHostSize(){
    if(m.IsDisposed||host==null||list==null||list.IsDisposed)return;
    var dr=m.DisplayRectangle;
    var inner=new Size(Math.Max(1,dr.Width>0?dr.Width:m.ClientSize.Width),Math.Max(1,dr.Height>0?dr.Height:m.ClientSize.Height));
    host.Size=inner;
    list.Size=inner;
   }

   void FitPopupBounds(){
    if(m.IsDisposed||list==null||list.IsDisposed)return;
    var hostCtrl=FindForm()??Parent;
    var view=hostCtrl?.RectangleToScreen(hostCtrl.ClientRectangle)??Screen.FromControl(this).WorkingArea;
    var own=RectangleToScreen(ClientRectangle);
    int gap=(int)Math.Round(4*k);
    int desiredH=list.DesiredHeight()+4;
    var popup=PopupBounds(view,own,Width,desiredH,gap);
    m.MaximumSize=popup.Size;
    m.Size=popup.Size;
    SyncHostSize();
    if(m.Visible){
     m.Location=new Point(
      Math.Clamp(popup.Left,view.Left,Math.Max(view.Left,view.Right-m.Width)),
      Math.Clamp(popup.Top,view.Top,Math.Max(view.Top,view.Bottom-m.Height)));
    }
   }

   list=dropdownList=new ProfileDropdownList(
    this,primaryIdx,reserveIdx,k,
    idx=>{m.Close();SelectedIndex=idx;},
    ()=>{
     ReserveExpanded=!ReserveExpanded;
     ReserveExpandedChanged?.Invoke(this,EventArgs.Empty);
     FitPopupBounds();
     list.ScrollForReserveToggle();
    },
    ()=>m.Close()
   );

   var hostVp=FindForm()??Parent;
   var viewport=hostVp?.RectangleToScreen(hostVp.ClientRectangle)??Screen.FromControl(this).WorkingArea;
   var ownRect=RectangleToScreen(ClientRectangle);
   int gapPx=(int)Math.Round(4*k);
   var initialPopup=PopupBounds(viewport,ownRect,Width,list.DesiredHeight()+4,gapPx);
   m.MaximumSize=initialPopup.Size;
   m.Size=initialPopup.Size;
   var initialInner=new Size(Math.Max(1,initialPopup.Width-2),Math.Max(1,initialPopup.Height-2));
   list.Size=initialInner;
   host=new ToolStripControlHost(list){AutoSize=false,Padding=Padding.Empty,Margin=Padding.Empty,Size=initialInner};
   m.Items.Add(host);
   SyncHostSize();

   m.MouseWheel+=(s,a)=>{if(list!=null&&!list.IsDisposed)list.HandleWheelDelta(a.Delta);};
   m.Opened+=(s,a)=>{
    var hostCtrl=FindForm()??Parent;
    var view=hostCtrl?.RectangleToScreen(hostCtrl.ClientRectangle)??Screen.FromControl(this).WorkingArea;
    if(m.Width>view.Width||m.Height>view.Height){
     m.MaximumSize=new Size(Math.Min(m.Width,view.Width),Math.Min(m.Height,view.Height));
     m.Size=m.MaximumSize;
    }
    SyncHostSize();
    m.Location=new Point(Math.Clamp(m.Left,view.Left,Math.Max(view.Left,view.Right-m.Width)),Math.Clamp(m.Top,view.Top,Math.Max(view.Top,view.Bottom-m.Height)));
    bool dwmFramed=RoundPopup(m.Handle);
    list.DrawOwnBorder=!dwmFramed;
    list.ScrollToSelected();
    list.Focus();
   };
   m.Closed+=(s,a)=>{
    if(menu==m)menu=null;
    if(dropdownList==list)dropdownList=null;
    try{if(IsHandleCreated&&!IsDisposed)BeginInvoke(new Action(m.Dispose));else m.Dispose();}catch{}
   };
   m.Show(initialPopup.Location);
  }
  protected override void OnClick(EventArgs e){
   base.OnClick(e);if(!Enabled||Items.Count==0)return;if(menu!=null&&!menu.IsDisposed){menu.Close();return;}
   OpenDropDown(false);
  }
  internal static Rectangle PopupBounds(Rectangle viewport,Rectangle anchor,int width,int desired,int gap){
   int top=Math.Clamp(anchor.Top,viewport.Top,viewport.Bottom),bottom=Math.Clamp(anchor.Bottom,viewport.Top,viewport.Bottom);
   int below=Math.Max(0,viewport.Bottom-bottom-gap),above=Math.Max(0,top-viewport.Top-gap);bool up=desired>below&&above>below;
   int height=Math.Min(desired,Math.Max(1,up?above:below));width=Math.Min(width,viewport.Width);
   return new Rectangle(Math.Clamp(anchor.Left,viewport.Left,viewport.Right-width),up?top-gap-height:bottom+gap,width,height);
  }
  // the profile card's mark: a small tile with a server icon
  static void PaintServerTile(Graphics g,RectangleF r,float k){
   using(var p=Theme.Round(r,Theme.RadiusSm*k))using(var b=new SolidBrush(Theme.Soft))g.FillPath(b,p);
   float box=15*k;
   Icons.Draw(g,IconKind.Server,new RectangleF(r.X+(r.Width-box)/2f,r.Y+(r.Height-box)/2f,box,box),Theme.AccentHover);
  }
  (string text,Color dot) DetailOf(int i)=>Detail!=null?Detail(i):("",Color.Empty);
  internal const float DetailW=100;   // the column of the list that holds a detail (units)
  static string Shown(string text)=>string.IsNullOrEmpty(text)?"—":text;
  internal static float SignalW(float k)=>16*k;
  // The ping as a signal meter: three rising bars, lit by how quick the answer was (the colour says good or slow); a profile that did not answer lights none.
  internal static void PaintSignal(Graphics g,RectangleF r,string text,Color ink,float k){
   int ms=-1;if(!string.IsNullOrEmpty(text)&&char.IsDigit(text[0])){int n=0;while(n<text.Length&&char.IsDigit(text[n]))n++;int.TryParse(text.Substring(0,n),out ms);}
   int lit=ms<0?0:ms<=80?3:ms<=200?2:1;
   float bw=4*k,gap=2*k,h=r.Height;
   var old=g.SmoothingMode;g.SmoothingMode=SmoothingMode.AntiAlias;
   for(int i=0;i<3;i++){
    float bh=h*(.5f+.25f*i);var bar=new RectangleF(r.X+i*(bw+gap),r.Bottom-bh,bw,bh);
    using(var p=Theme.Round(bar,1*k))using(var b=new SolidBrush(i<lit?ink:Theme.Mix(Theme.Card,Theme.Line,.9f)))g.FillPath(b,p);
   }
   g.SmoothingMode=old;
  }
  // A detail at the right of a row: the words right-aligned to the edge, the signal meter just before them.
  internal static void PaintDetail(Graphics g,Font font,(string text,Color dot) d,Rectangle col,float k,bool alwaysShow){
   if(string.IsNullOrEmpty(d.text)&&!alwaysShow)return;
   string text=Shown(d.text);if(text.Length>0&&char.IsDigit(text[0]))text="TCP · "+text;Color ink=string.IsNullOrEmpty(d.text)||d.dot==Theme.Muted?Theme.Muted:Theme.Text;
   float sw=SignalW(k),sh=12*k;int room=Math.Max(0,col.Width-(int)(sw+5*k));
   int tw=Math.Min(room,TextRenderer.MeasureText(g,text,font,Size.Empty,Flags).Width);
   // the meter stands right before the words, both right-aligned to the edge
   if(d.dot!=Color.Empty&&!string.IsNullOrEmpty(d.text))PaintSignal(g,new RectangleF(col.Right-tw-5*k-sw,col.Y+(col.Height-sh)/2f-.5f*k,sw,sh),d.text,d.dot,k);
   TextRenderer.DrawText(g,text,font,new Rectangle(col.X+(int)(sw+5*k),col.Y,room,col.Height),ink,Flags|TextFormatFlags.Right|TextFormatFlags.EndEllipsis|TextFormatFlags.PreserveGraphicsClipping);
  }
  // A label of the list "name  ·  tag" (the catalog marks experimental and own profiles that way): the name, and the tag as a small badge.
  internal static (string name,string tag) SplitLabel(string label){label=label??"";int at=label.LastIndexOf("  ·  ",StringComparison.Ordinal);return at>0?(label.Substring(0,at),label.Substring(at+5).Trim()):(label,"");}
  internal static void PaintTag(Graphics g,string tag,RectangleF at,Color tint,float k){
   using(var f=Theme.PaintFont(7f,k,true)){
    int w=TextRenderer.MeasureText(g,tag,f,Size.Empty,Flags).Width+(int)(12*k),h=(int)(16*k);
    var r=new RectangleF(at.X,at.Y+(at.Height-h)/2f,w,h);
    var old=g.SmoothingMode;g.SmoothingMode=SmoothingMode.AntiAlias;
    using(var p=Theme.Round(r,h/2f))using(var b=new SolidBrush(Theme.Mix(Theme.Card,tint,.16f)))g.FillPath(b,p);
    g.SmoothingMode=old;
    TextRenderer.DrawText(g,tag,f,Rectangle.Round(r),Theme.Mix(tint,Color.White,.15f),Flags|TextFormatFlags.HorizontalCenter|TextFormatFlags.PreserveGraphicsClipping);
   }
  }
  internal static Color TagTint(string tag)=>tag.StartsWith("эксп",StringComparison.Ordinal)||tag.StartsWith("exp",StringComparison.OrdinalIgnoreCase)||tag.IndexOf("другой",StringComparison.Ordinal)>=0||tag.IndexOf("other",StringComparison.Ordinal)>=0||tag.IndexOf("не на",StringComparison.Ordinal)>=0||tag.IndexOf("not on",StringComparison.Ordinal)>=0?Theme.Amber:tag.IndexOf("на мосте",StringComparison.Ordinal)>=0||tag.IndexOf("on bridge",StringComparison.Ordinal)>=0?Theme.Green:Theme.AccentHover;
  static bool RoundPopup(IntPtr handle)=>WindowsCapabilities.ApplyPopupChrome(handle,Theme.Line);
  protected override void OnPaint(PaintEventArgs e){
   var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;float k=K;
   int titleHeight=HeaderHeight>0?Math.Min(Height,(int)Math.Round(HeaderHeight*k)):Height;
   float lift=Enabled?hoverA.Value:0f;   // one eased value drives fill and outline together: no stepped or layered fade
   using(var p=Theme.Round(new RectangleF(0,0,Width-1,Height-1),Theme.RadiusCtrl*k))using(var b=new SolidBrush(Theme.Mix(Theme.Field,Theme.Soft,lift)))using(var pen=new Pen(Focused?Theme.Focus:AccentBorder?Theme.Mix(Theme.Line,Theme.Accent,.8f+.2f*lift):Theme.Mix(Theme.Line,Theme.BorderStrong,lift),AccentBorder?1.3f*k:1f)){g.FillPath(b,p);g.DrawPath(pen,p);}
   string t=sel<Items.Count?Items[sel]:"";
   (string text,Color dot) d=HeaderStatus!=null?HeaderStatus():Detail!=null&&sel<Items.Count?Detail(sel):("",Color.Empty);
   string hTag=HeaderHeight>0?HeaderTag?.Invoke():null;
   int chevron=(int)(36*k),pad=(int)(14*k),detailW=0,tagW=0,rightReserve=chevron;
   if(HeaderHeight>0){float tile=26*k;PaintServerTile(g,new RectangleF(12*k,(titleHeight-tile)/2f,tile,tile),k);pad=(int)(12*k+tile+10*k);}
   if(!string.IsNullOrEmpty(hTag))using(var tf=Theme.PaintFont(7f,k,true))tagW=TextRenderer.MeasureText(g,hTag,tf,Size.Empty,Flags).Width+(int)(14*k);
   if(!string.IsNullOrEmpty(d.text))using(var df=Theme.PaintFont(HeaderStatus!=null?7.5f:9f,k)){
    int tw=TextRenderer.MeasureText(g,d.text,df,Size.Empty,Flags).Width;
    detailW=(HeaderStatus!=null?(int)(10*k):(int)(SignalW(k)+5*k))+tw;
   }
   if(tagW>0&&Width-pad-chevron-tagW-(detailW>0?detailW+(int)(12*k):(int)(8*k))>=(int)(48*k)){
    PaintTag(g,hTag,new RectangleF(Width-chevron-tagW+(int)(2*k),0,tagW,titleHeight),TagTint(hTag),k);
    rightReserve=chevron+tagW+(int)(4*k);
   }
   if(!string.IsNullOrEmpty(d.text)){
    using(var df=Theme.PaintFont(HeaderStatus!=null?7.5f:9f,k)){
     if(HeaderStatus==null)PaintDetail(g,df,d,new Rectangle(Width-rightReserve-detailW,0,detailW,titleHeight),k,false);
     else{
      int nameRoom=Math.Max(1,Width-pad-rightReserve-detailW-(int)(8*k));int nameWidth=Math.Min(nameRoom,TextRenderer.MeasureText(g,t,Font,Size.Empty,Flags).Width);int sx=pad+nameWidth+(int)(8*k);
      using(var dotBrush=new SolidBrush(d.dot))g.FillEllipse(dotBrush,sx,(titleHeight-6*k)/2,6*k,6*k);
      TextRenderer.DrawText(g,d.text,df,new Rectangle(sx+(int)(10*k),0,Math.Max(1,Width-rightReserve-sx-(int)(10*k)),titleHeight),d.dot,Flags|TextFormatFlags.EndEllipsis);
     }
    }
   }
   TextRenderer.DrawText(g,t,Font,new Rectangle(pad,0,Math.Max(0,Width-pad-rightReserve-(detailW>0?detailW+(int)(10*k):0)),titleHeight),Enabled?Theme.Text:Theme.Muted,Flags|TextFormatFlags.EndEllipsis);
   if(HeaderHeight>0&&titleHeight<Height)using(var pen=new Pen(Theme.Divider,k))g.DrawLine(pen,12*k,titleHeight,Width-12*k,titleHeight);   // the header and the board below are one card, divided by a hairline
   Icons.DrawChevron(g,Width-20*k,titleHeight/2f,4*k,Theme.Muted,ChevronDirection.Down,1.6f*k);
  }
 }
}
