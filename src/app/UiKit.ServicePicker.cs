using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Forms;

namespace AntigravityGeminiDns {

 internal sealed partial class Segmented:Surface{
  string[] items=new string[0],tips=new string[0];int sel;readonly Anim pos;int hot=-1;
  readonly BusyPulse busyPulse;
  readonly ToolTip tip=Theme.CreateToolTip(10000);
  // Busy: a choice is being applied. The highlight breathes, the pointer shows work, clicks are ignored; the control still looks alive (not greyed out).
  bool busy=>busyPulse.Active;
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public bool Busy{get=>busyPulse.Active;set=>busyPulse.Active=value;}
  protected override void OnVisibleChanged(EventArgs e){base.OnVisibleChanged(e);busyPulse.OnVisibleChanged();}
  internal float BusyPhase=>busyPulse.Phase;
  protected override void Dispose(bool disposing){if(disposing)tip.Dispose();base.Dispose(disposing);}
  public event EventHandler SelectedIndexChanged;   // raised by the user's click only
  protected override AccessibleObject CreateAccessibilityInstance()=>new SelectionAccessible(this);
  sealed class SelectionAccessible:ControlAccessibleObject{
   readonly Segmented owner;public SelectionAccessible(Segmented c):base(c){owner=c;}
   public override string Value {get=>owner.sel>=0&&owner.sel<owner.items.Length?owner.items[owner.sel]:"";set{}}
   public override int GetChildCount()=>owner.items.Length;
   public override AccessibleObject GetChild(int index)=>index>=0&&index<GetChildCount()?new ItemAccessible(owner,index):null;
   public override AccessibleObject GetSelected()=>GetChild(owner.sel);
  }
  sealed class ItemAccessible:AccessibleObject{
   readonly Segmented owner;readonly int index;public ItemAccessible(Segmented c,int i){owner=c;index=i;}
   public override string Name {get=>index<owner.items.Length?owner.items[index]:"";set{}}
   public override AccessibleRole Role=>AccessibleRole.PageTab;
   public override AccessibleObject Parent=>owner.AccessibilityObject;
   public override AccessibleStates State=>AccessibleStates.Selectable|(owner.Enabled&&!owner.Busy?AccessibleStates.None:AccessibleStates.Unavailable)|(owner.sel==index?AccessibleStates.Selected:AccessibleStates.None)|(owner.Focused&&owner.sel==index?AccessibleStates.Focused:AccessibleStates.None);
   public override Rectangle Bounds=>owner.RectangleToScreen(owner.ClientRectangle);
   public override void Select(AccessibleSelection flags){if(owner.Enabled&&!owner.Busy){owner.SelectedIndex=index;owner.SelectedIndexChanged?.Invoke(owner,EventArgs.Empty);}}
   public override void DoDefaultAction()=>Select(AccessibleSelection.TakeSelection);
  }
  public Segmented(){AccessibleRole=AccessibleRole.PageTabList;Cursor=Cursors.Hand;Font=Theme.F(8.5f,true);pos=new Anim(this,0f,200);busyPulse=new BusyPulse(this);}
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public string[] Items{get=>items;set{items=value??new string[0];AccessibilityNotifyClients(AccessibleEvents.NameChange,-1);AccessibilityNotifyClients(AccessibleEvents.ValueChange,-1);Invalidate();}}
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public string[] Tips{get=>tips;set{tips=value??new string[0];}}
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public int SelectedIndex{get=>sel;set{if(value<0||value>=items.Length)return;sel=value;pos.To(value);AccessibilityNotifyClients(AccessibleEvents.Selection,-1);AccessibilityNotifyClients(AccessibleEvents.ValueChange,-1);}}
  int At(int x)=>items.Length==0?-1:Math.Max(0,Math.Min(items.Length-1,x*items.Length/Math.Max(1,Width)));
  protected override void OnMouseMove(MouseEventArgs e){base.OnMouseMove(e);int i=At(e.X);if(i!=hot){hot=i;Invalidate();}}
  protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hot=-1;Invalidate();}
  protected override void OnEnabledChanged(EventArgs e){Invalidate();base.OnEnabledChanged(e);}
  protected override void OnMouseClick(MouseEventArgs e){Focus();base.OnMouseClick(e);if(!Enabled||Busy)return;int i=At(e.X);if(i>=0&&i!=sel){SelectedIndex=i;SelectedIndexChanged?.Invoke(this,EventArgs.Empty);}}
  protected override bool IsInputKey(Keys key)=>key==Keys.Left||key==Keys.Right||base.IsInputKey(key);
  protected override void OnKeyDown(KeyEventArgs e){if(Enabled&&!Busy&&items.Length>0&&(e.KeyCode==Keys.Left||e.KeyCode==Keys.Right)){int next=Math.Clamp(sel+(e.KeyCode==Keys.Right?1:-1),0,items.Length-1);if(next!=sel){SelectedIndex=next;SelectedIndexChanged?.Invoke(this,EventArgs.Empty);}e.Handled=true;}base.OnKeyDown(e);}
  
  // The rectangle of the highlight in client pixels (the settled one when the animation is over).
  internal RectangleF PillRect(float at){float k=K,w=(Width-6*k)/Math.Max(1,items.Length);return new RectangleF(3*k+at*w,3*k,w,Height-6*k-1);}
  partial void RecordPaintFailureForTests();   // a paint that failed is counted (the self-test requires 0) instead of turning the control into the framework's red cross
  protected override void OnPaint(PaintEventArgs e){try{PaintCore(e.Graphics);if(ShowFocusCues)Theme.FocusRing(e.Graphics,this,Theme.RadiusMd);}catch(Exception ex){RecordPaintFailureForTests();UiDiag.Paint("Segmented",ex);}}
  void PaintCore(Graphics g){
   g.SmoothingMode=SmoothingMode.AntiAlias;float k=K;if(items.Length==0)return;
   using(var p=Theme.Round(new RectangleF(0,0,Width-1,Height-1),Theme.RadiusMd*k))using(var b=new SolidBrush(Theme.Field))using(var pen=new Pen(Theme.Line)){g.FillPath(b,p);g.DrawPath(pen,p);}
   float w=(Width-6*k)/items.Length;
   var pill=PillRect(pos.Value);
   float bp=BusyPhase;
   using(var p=Theme.Round(pill,Theme.RadiusSm*k))using(var b=new SolidBrush(Enabled?Theme.Mix(Theme.NavSel,Theme.Accent,.30f*bp):Theme.Soft))using(var pen=new Pen(Enabled?Theme.Mix(Theme.SegmentRim,Theme.AccentHover,.8f*bp):Theme.Line)){g.FillPath(b,p);g.DrawPath(pen,p);}
   for(int i=0;i<items.Length;i++){
    float near=Math.Max(0f,1f-Math.Abs(i-pos.Value));
    Color c=!Enabled?Theme.Muted:Theme.Mix(i==hot?Theme.Text:Theme.Muted,Color.White,near);
    var itemRect=new Rectangle((int)(3*k+i*w),0,(int)w,Height);
    DrawItem(g,items[i],itemRect,c,k);
   }
  }
  void DrawItem(Graphics g,string text,Rectangle r,Color c,float k){
   TextRenderer.DrawText(g,text,Font,r,c,TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPadding|TextFormatFlags.EndEllipsis|TextFormatFlags.HorizontalCenter);
  }

 }

 // The services behind the bridge: five independent switches in a compact 2-row inset track (3 top + 2 bottom; at least one stays on).
 // Each tile distinguishes selection, rule application, verification, unavailability, and off state via both shape/mark and border/fill.
 internal enum ServiceTileState { Off, SelectedIdle, Pending, Configured, Verified, Unavailable }

 internal sealed partial class ServicePicker:Surface{
  public const int Count=4;
  static readonly float[] Row0Splits={0f,0.28f,0.55f,0.785f,1f};
  string[] items=new string[Count],tips=new string[Count],subtitles=new string[Count];readonly Color[] subtitleTones=new Color[Count];readonly bool[] on=new bool[Count];readonly Anim[] fill=new Anim[Count];readonly Anim hoverAll;int hot=-1,focus;
  readonly ServiceTileState[] states=new ServiceTileState[Count];
  readonly bool?[] installed=new bool?[Count];
  readonly ToolTip tip=Theme.CreateToolTip(10000);
  readonly System.Windows.Forms.Timer hoverTipTimer=new System.Windows.Forms.Timer{Interval=Theme.TooltipInitialDelayMs};
  int tipPending=-1;
  readonly BusyPulse busyPulse;
  public Image BrowserIcon;
  public event EventHandler SelectionChanged;   // raised when the user toggles the ON/OFF switch
  public event EventHandler<int> CardClicked;   // raised when the user clicks the card body to inspect/manage the app
  public ServicePicker(){AccessibleRole=AccessibleRole.Grouping;Cursor=Cursors.Hand;Font=Theme.F(8f,true);for(int i=0;i<Count;i++)fill[i]=new Anim(this,0f,180);hoverAll=new Anim(this,0f,Theme.HoverMs);busyPulse=new BusyPulse(this);hoverTipTimer.Tick+=OnHoverTipTick;}
  protected override void Dispose(bool disposing){if(disposing){hoverTipTimer.Stop();hoverTipTimer.Dispose();tip.Dispose();}base.Dispose(disposing);}
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public string[] Items{get=>items;set{items=value??new string[Count];AccessibilityNotifyClients(AccessibleEvents.NameChange,-1);Invalidate();}}
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public string[] Tips{get=>tips;set{tips=value??new string[Count];if(tipPending>=0&&tipPending<Count&&IsHandleCreated&&string.IsNullOrEmpty(tips[tipPending])){hoverTipTimer.Stop();tip.Hide(this);}}}
  bool busy=>busyPulse.Active;
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public bool Busy{get=>busyPulse.Active;set{busyPulse.Active=value;if(value)CancelHoverTip();}}
  protected override void OnVisibleChanged(EventArgs e){base.OnVisibleChanged(e);busyPulse.OnVisibleChanged();if(!Visible)CancelHoverTip();}
  void CancelHoverTip(){hoverTipTimer.Stop();tipPending=-1;if(IsHandleCreated)try{tip.Hide(this);}catch{}}
  void ScheduleHoverTip(int index){
   hoverTipTimer.Stop();tipPending=index;
   if(IsHandleCreated)try{tip.Hide(this);}catch{}
   if(index>=0&&index<Count&&!busy&&IsHandleCreated&&Visible&&!string.IsNullOrEmpty(tips[index]))hoverTipTimer.Start();
  }
  void OnHoverTipTick(object sender,EventArgs e){
   hoverTipTimer.Stop();
   int idx=tipPending;
   if(IsDisposed||!IsHandleCreated||!Visible||busy||idx<0||idx>=Count||idx!=hot)return;
   var pt=PointToClient(Cursor.Position);
   if(!ClientRectangle.Contains(pt)||At(pt.X,pt.Y)!=idx)return;
   string text=tips[idx]??"";
   if(string.IsNullOrEmpty(text))return;
   var cell=CellRect(idx);
   try{tip.Show(text,this,(int)cell.Left,(int)cell.Bottom+(int)(4*K),8000);}catch{}
  }
  internal float BusyPhase=>busyPulse.Phase;
  public bool IsOn(int i)=>i>=0&&i<Count&&on[i];
  public int OnCount=>on.Count(x=>x);
  internal ServiceTileState TileStateOf(int i)=>i>=0&&i<Count?states[i]:ServiceTileState.Off;
  internal bool? InstalledOf(int i)=>i>=0&&i<Count?installed[i]:null;
  internal void SetStates(ServiceTileState[] nextStates,bool?[] nextInstalled){
   bool changed=false;
   for(int i=0;i<Count;i++){
    var st=nextStates!=null&&i<nextStates.Length?nextStates[i]:(on[i]?ServiceTileState.SelectedIdle:ServiceTileState.Off);
    bool? inst=nextInstalled!=null&&i<nextInstalled.Length?nextInstalled[i]:null;
    if(states[i]!=st||installed[i]!=inst){states[i]=st;installed[i]=inst;changed=true;}
   }
   if(changed){AccessibilityNotifyClients(AccessibleEvents.NameChange,-1);Invalidate();}
  }
  internal void SetSubtitles(string[] nextSubtitles,Color[] nextTones){
   bool changed=false;
   for(int i=0;i<Count;i++){
    string s=nextSubtitles!=null&&i<nextSubtitles.Length?(nextSubtitles[i]??""):"";
    Color c=nextTones!=null&&i<nextTones.Length?nextTones[i]:Theme.Muted;
    if(subtitles[i]!=s||subtitleTones[i]!=c){subtitles[i]=s;subtitleTones[i]=c;changed=true;}
   }
   if(changed)Invalidate();
  }
  // The state the program decided on (not a click): no event, the highlight settles at once.
  public void SetOn(bool core,bool gemini,bool cli,bool ide,bool google,bool discord=false){on[0]=core;on[1]=gemini;on[2]=google;on[3]=discord;for(int i=0;i<Count;i++)fill[i].To(on[i]?1f:0f,true);AccessibilityNotifyClients(AccessibleEvents.Selection,-1);AccessibilityNotifyClients(AccessibleEvents.ValueChange,-1);Invalidate();}
  public void SetOn(bool core,bool gemini,bool google,bool discord=false)=>SetOn(core,gemini,core,core,google,discord);
  int At(int x)=>At(x,(int)(Height*0.25f));
  int At(int x,int y){
   int col=x<Width*0.5f?0:1;
   int row=y<Height*0.5f?0:1;
   return Math.Clamp(row*2+col,0,Count-1);
  }
  internal RectangleF CellRect(int i){
   float k=K,x0=3*k,y0=3*k,w=Math.Max(1f,Width-6*k),h=Math.Max(1f,Height-6*k-1),colGap=4*k,rowGap=4*k;
   if(i<0)i=0;if(i>=Count)i=Count-1;
   int col=i%2,row=i/2;
   float cellW=Math.Max(1f,(w-colGap)/2f),cellH=Math.Max(1f,(h-rowGap)/2f);
   return new RectangleF(x0+col*(cellW+colGap),y0+row*(cellH+rowGap),cellW,cellH);
  }
  internal bool ToggleSlot(int i)=>Toggle(i);
  // A toggle from the user. The last service that is on cannot be switched off.
  bool Toggle(int i){
   if(!Enabled||Busy||i<0||i>=Count)return false;
   if(on[i]&&OnCount==1){if(IsHandleCreated)tip.Show(L.En?"At least one service stays selected":"Должен остаться хотя бы один сервис",this,(int)CellRect(i).Left,(int)CellRect(i).Bottom+(int)(4*K),1800);return false;}
   on[i]=!on[i];fill[i].To(on[i]?1f:0f);
   AccessibilityNotifyClients(AccessibleEvents.Selection,-1);AccessibilityNotifyClients(AccessibleEvents.ValueChange,-1);
   SelectionChanged?.Invoke(this,EventArgs.Empty);return true;
  }

  // The whole selection at once, as one change (tests; a user changes one switch per click).

  protected override void OnMouseMove(MouseEventArgs e){base.OnMouseMove(e);int i=At(e.X,e.Y);if(i!=hot){hot=i;ScheduleHoverTip(i);Invalidate();}}
  protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hoverAll.To(1f);}
  protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hot=-1;CancelHoverTip();hoverAll.To(0f);Invalidate();}
  protected override void OnEnabledChanged(EventArgs e){if(!Enabled)CancelHoverTip();Invalidate();base.OnEnabledChanged(e);}
  protected override void OnMouseClick(MouseEventArgs e){
   CancelHoverTip();Focus();base.OnMouseClick(e);if(e.Button!=MouseButtons.Left)return;
   focus=At(e.X,e.Y);
   var cell=CellRect(focus);
   if(e.X>=cell.Right-48*K||CardClicked==null)Toggle(focus);
   else CardClicked.Invoke(this,focus);
  }
  protected override bool IsInputKey(Keys key)=>key==Keys.Left||key==Keys.Right||key==Keys.Up||key==Keys.Down||key==Keys.Space||key==Keys.Enter||base.IsInputKey(key);
  protected override void OnKeyDown(KeyEventArgs e){
   if(e.KeyCode==Keys.Left){focus=(focus+Count-1)%Count;Invalidate();e.Handled=true;}
   else if(e.KeyCode==Keys.Right){focus=(focus+1)%Count;Invalidate();e.Handled=true;}
   else if(e.KeyCode==Keys.Down){focus=(focus+2)%Count;Invalidate();e.Handled=true;}
   else if(e.KeyCode==Keys.Up){focus=(focus+Count-2)%Count;Invalidate();e.Handled=true;}
   else if(e.KeyCode==Keys.Space||e.KeyCode==Keys.Enter){Toggle(focus);e.Handled=true;}
   base.OnKeyDown(e);
  }
  protected override AccessibleObject CreateAccessibilityInstance()=>new PickerAccessible(this);
  sealed class PickerAccessible:ControlAccessibleObject{
   readonly ServicePicker owner;public PickerAccessible(ServicePicker c):base(c){owner=c;}
   public override string Value{get=>string.Join(", ",Enumerable.Range(0,Count).Where(owner.IsOn).Select(i=>i<owner.items.Length?owner.items[i]:""));set{}}
   public override int GetChildCount()=>Count;
   public override AccessibleObject GetChild(int index)=>index>=0&&index<Count?new CellAccessible(owner,index):null;
  }
  sealed class CellAccessible:AccessibleObject{
   readonly ServicePicker owner;readonly int index;public CellAccessible(ServicePicker c,int i){owner=c;index=i;}
   public override string Name{get=>index<owner.items.Length?owner.items[index]:"";set{}}
   public override string Description=>index<owner.tips.Length?owner.tips[index]??"":"";
   public override AccessibleRole Role=>AccessibleRole.CheckButton;
   public override AccessibleObject Parent=>owner.AccessibilityObject;
   public override AccessibleStates State=>AccessibleStates.Focusable|(owner.Enabled&&!owner.Busy?AccessibleStates.None:AccessibleStates.Unavailable)|(owner.on[index]?AccessibleStates.Checked:AccessibleStates.None)|(owner.Focused&&owner.focus==index?AccessibleStates.Focused:AccessibleStates.None);
   public override Rectangle Bounds=>owner.RectangleToScreen(Rectangle.Round(owner.CellRect(index)));
   public override string DefaultAction=>L.En?"Toggle":"Переключить";
   public override void DoDefaultAction(){owner.Toggle(index);}
  }
  partial void RecordPaintFailureForTests();   // a paint that failed is counted (the self-test requires 0) instead of turning the control into the framework's red cross
  protected override void OnPaint(PaintEventArgs e){try{PaintCore(e.Graphics);if(ShowFocusCues)Theme.FocusRing(e.Graphics,this,Theme.RadiusMd);}catch(Exception ex){RecordPaintFailureForTests();UiDiag.Paint("ServicePicker",ex);}}
  static void PaintStatusBadge(Graphics g,RectangleF r,ServiceTileState st,bool isOn,bool? isInstalled,bool enabled,float k){
   Color ink=st switch{
    ServiceTileState.Verified=>Theme.Green,
    ServiceTileState.Pending=>Theme.Amber,
    ServiceTileState.Unavailable=>Theme.Red,
    ServiceTileState.Configured=>Theme.AccentHover,
    ServiceTileState.SelectedIdle=>isInstalled==false?Theme.Amber:Theme.AccentHover,
    _=>Theme.MutedDim
   };
   if(!enabled)ink=Theme.MutedDim;
   Color bg=Theme.Mix(Theme.Field,ink,isOn||st==ServiceTileState.Unavailable?.18f:.08f);
   Color edge=Theme.Mix(Theme.Field,ink,isOn||st==ServiceTileState.Unavailable?.55f:.30f);
   using(var p=Theme.Round(r,3.5f*k))using(var b=new SolidBrush(bg))using(var pen=new Pen(edge,1f)){g.FillPath(b,p);g.DrawPath(pen,p);}
   float cx=r.X+r.Width/2f,cy=r.Y+r.Height/2f;
   using var gp=new Pen(ink,1.35f*k){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
   if(isInstalled==false&&st!=ServiceTileState.Verified){
    float rad=3.2f*k;
    g.DrawEllipse(gp,cx-rad,cy-rad,rad*2,rad*2);
    g.DrawLine(gp,cx-rad*.7f,cy+rad*.7f,cx+rad*.7f,cy-rad*.7f);
    return;
   }
   switch(st){
    case ServiceTileState.Verified:
     g.DrawLines(gp,new[]{new PointF(cx-3.2f*k,cy+.2f*k),new PointF(cx-.8f*k,cy+2.6f*k),new PointF(cx+3.4f*k,cy-2.4f*k)});
     break;
    case ServiceTileState.Pending:
     g.DrawArc(gp,cx-3.2f*k,cy-3.2f*k,6.4f*k,6.4f*k,-70f,250f);
     g.DrawLine(gp,cx,cy-1.4f*k,cx,cy+.4f*k);
     g.DrawLine(gp,cx,cy+.4f*k,cx+1.6f*k,cy+1.2f*k);
     break;
    case ServiceTileState.Unavailable:
     g.DrawLine(gp,cx,cy-3.2f*k,cx,cy+.7f*k);
     using(var fb=new SolidBrush(ink))g.FillEllipse(fb,cx-.9f*k,cy+2.1f*k,1.8f*k,1.8f*k);
     break;
    case ServiceTileState.Configured:
     g.DrawEllipse(gp,cx-3.0f*k,cy-3.0f*k,6.0f*k,6.0f*k);
     using(var fb=new SolidBrush(ink))g.FillEllipse(fb,cx-1.0f*k,cy-1.0f*k,2.0f*k,2.0f*k);
     break;
    case ServiceTileState.SelectedIdle:
     if(isOn){
      g.DrawLines(gp,new[]{new PointF(cx-3.0f*k,cy+.2f*k),new PointF(cx-.7f*k,cy+2.4f*k),new PointF(cx+3.2f*k,cy-2.2f*k)});
     }else{
      g.DrawLine(gp,cx-2.6f*k,cy,cx+2.6f*k,cy);
     }
     break;
    default:
     g.DrawLine(gp,cx-2.6f*k,cy,cx+2.6f*k,cy);
     break;
   }
  }
  // Five spaced interactive tiles arranged cleanly in a 3+2 balanced grid.
  void PaintCore(Graphics g){
   g.SmoothingMode=SmoothingMode.AntiAlias;float k=K,bp=BusyPhase,hv=Enabled?hoverAll.Value:0f;
   using(var p=Theme.Round(new RectangleF(0,0,Width-1,Height-1),Theme.RadiusMd*k))using(var b=new SolidBrush(Theme.Field))using(var pen=new Pen(Theme.Mix(Theme.Field,Theme.Line,.75f+.25f*hv))){g.FillPath(b,p);g.DrawPath(pen,p);}
   Color lit=Enabled?Theme.Mix(Theme.Mix(Theme.Field,Theme.Accent,.24f),Theme.Accent,.32f*bp):Theme.Soft;
   Color rim=Enabled?Theme.Mix(Theme.Mix(Theme.Field,Theme.AccentHover,.34f),Theme.AccentHover,.6f*bp):Theme.Line;
   float inner=Theme.RadiusSm*k;
   for(int i=0;i<Count;i++){
    var cell=CellRect(i);float a=fill[i].Value;bool hovering=i==hot&&Enabled&&!Busy;
    var st=states[i];
    Color stateRim=st==ServiceTileState.Verified?Theme.Green:st==ServiceTileState.Pending?Theme.Amber:st==ServiceTileState.Unavailable?Theme.Red:rim;
    if(a<=0.01f){
     Color offFill=Theme.Mix(Theme.Field,Theme.Soft,hovering?.85f:.22f);
     Color offRim=st==ServiceTileState.Pending||st==ServiceTileState.Unavailable?Theme.Mix(Theme.Field,stateRim,.55f):Theme.Mix(Theme.Field,Theme.Line,hovering?.65f:.32f);
     using(var p=Theme.Round(cell,inner))using(var b=new SolidBrush(offFill))using(var pen=new Pen(offRim,k)){g.FillPath(b,p);g.DrawPath(pen,p);}
     continue;
    }
    Color c=Theme.Mix(Theme.Field,hovering?Theme.Mix(lit,Theme.AccentHover,.10f):lit,a);
    Color effectiveRim=st==ServiceTileState.Verified||st==ServiceTileState.Pending||st==ServiceTileState.Unavailable?Theme.Mix(rim,stateRim,.65f):rim;
    using(var p=Theme.Round(cell,inner))using(var b=new LinearGradientBrush(RectangleF.Inflate(cell,0,1),Theme.Mix(c,Color.White,.07f*a),c,90f))using(var pen=new Pen(Theme.Mix(Theme.Field,effectiveRim,a),k)){g.FillPath(b,p);g.DrawPath(pen,p);}
   }
   for(int i=0;i<Count;i++){
    var cell=CellRect(i);float a=fill[i].Value;
    string label=i<items.Length?items[i]??"":"";
    string sub=i<subtitles.Length?subtitles[i]??"":"";
    Color subCol=i<subtitleTones.Length&&subtitleTones[i]!=Color.Empty?subtitleTones[i]:Theme.Muted;
    Color c=!Enabled?Theme.Muted:Theme.Mix(i==hot?Theme.Text:Theme.TextSub,Color.White,a);
    float padL=8*k,padR=8*k,iconBoxSz=26*k,iconSz=15*k,gap=8*k;
    float swW=32*k,swH=16*k;
    float swX=cell.Right-padR-swW,swY=cell.Top+(cell.Height-swH)/2f;
    float cy=cell.Top+cell.Height/2f;
    var iconBg=new RectangleF(cell.Left+padL,cy-iconBoxSz/2f,iconBoxSz,iconBoxSz);
    using(var ip=Theme.Round(iconBg,6*k))using(var ib=new SolidBrush(Theme.Mix(Theme.Field,Theme.Raised,.6f)))g.FillPath(ib,ip);
    var iconBox=new RectangleF(iconBg.X+(iconBoxSz-iconSz)/2f,iconBg.Y+(iconBoxSz-iconSz)/2f,iconSz,iconSz);
    float strength=Enabled?.65f+.35f*Math.Max(a,i==hot?.35f:0f):.42f;
    if(i==0)Icons.Draw(g,IconKind.Cli,iconBox,c);
    else if(i==1)Icons.Draw(g,IconKind.Globe,iconBox,c);
    else if(i==2){if(BrowserIcon!=null)DrawArtwork(g,BrowserIcon,iconBox,strength);else Icons.Draw(g,IconKind.Compass,iconBox,c);}
    else Icons.Draw(g,IconKind.Globe,iconBox,c);

    int textX=(int)Math.Round(iconBg.Right+gap);
    int textW=Math.Max(1,(int)Math.Floor(swX-8*k-textX));
    const TextFormatFlags textFlags=TextFormatFlags.NoPadding|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.Left;
    using var titleFont=Theme.PaintFont(8.5f,k,true);
    using var subFont=Theme.PaintFont(7.2f,k,false);
    if(!string.IsNullOrEmpty(sub)){
     int topH=(int)Math.Round(cell.Height*0.52f);
     TextRenderer.DrawText(g,label,titleFont,new Rectangle(textX,(int)Math.Round(cell.Top+4*k),textW,topH),c,TextFormatFlags.Bottom|textFlags);
     TextRenderer.DrawText(g,sub,subFont,new Rectangle(textX,(int)Math.Round(cell.Top+cell.Height*0.52f),textW,(int)Math.Round(cell.Height*0.44f)),Enabled?subCol:Theme.MutedDim,TextFormatFlags.Top|textFlags);
    }else{
     TextRenderer.DrawText(g,label,titleFont,new Rectangle(textX,(int)Math.Round(cell.Top),textW,(int)Math.Round(cell.Height)),c,TextFormatFlags.VerticalCenter|textFlags);
    }

    var st=states[i];if(st==ServiceTileState.Off&&on[i])st=ServiceTileState.SelectedIdle;
    Color trackCol=!Enabled?Theme.Disabled:on[i]?(st==ServiceTileState.Verified?Theme.GreenSolid:st==ServiceTileState.Pending?Theme.AmberSolid:st==ServiceTileState.Unavailable?Theme.Danger:Theme.Accent):Theme.TrackOff;
    var track=new RectangleF(swX,swY,swW,swH);
    using(var tp=Theme.Round(track,swH/2f))using(var tb=new SolidBrush(trackCol))g.FillPath(tb,tp);
    float knob=swH-4*k;
    float kx=on[i]?track.Right-knob-2*k:track.Left+2*k;
    using(var kb=new SolidBrush(Enabled?Color.White:Theme.Muted))g.FillEllipse(kb,kx,swY+2*k,knob,knob);
   }
   if(Focused&&ShowFocusCues){var f=CellRect(focus);f.Inflate(-2*k,-2*k);using(var p=Theme.Round(f,Theme.RadiusSm*k))using(var pen=new Pen(Theme.Focus,1.5f*k))g.DrawPath(pen,p);}
  }
  // A service's mark at full colour when it is on; desaturated and slightly boosted when it is off, so dark marks stay legible on dark tiles.
  static void DrawArtwork(Graphics g,Image image,RectangleF r,float strength){
   if(strength>=.999f){g.DrawImage(image,r);return;}
   float s=Math.Clamp(strength,0f,1f),gray=1f-s,lift=1f+.22f*gray,lr=.299f*gray*lift,lg=.587f*gray*lift,lb=.114f*gray*lift,sl=s*lift;
   var m=new ColorMatrix(new[]{new[]{sl+lr,lr,lr,0f,0f},new[]{lg,sl+lg,lg,0f,0f},new[]{lb,lb,sl+lb,0f,0f},new[]{0f,0f,0f,.68f+.32f*s,0f},new[]{0f,0f,0f,0f,1f}});
   using(var ia=new ImageAttributes()){ia.SetColorMatrix(m);g.DrawImage(image,Rectangle.Round(r),0,0,image.Width,image.Height,GraphicsUnit.Pixel,ia);}
  }
 }
}
