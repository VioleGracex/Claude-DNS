using System;
using System.Drawing;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 public sealed partial class MainForm {
  Panel diagnosticPanel;
  DoctorView diagnosticView;
  void ShowDiagnostic(DoctorReport report=null,string message=null){
   if(diagnosticPanel==null){
    diagnosticPanel=new Panel{BackColor=Theme.Bg,Visible=false};
    diagnosticView=new DoctorView{Dock=DockStyle.Fill};
    diagnosticView.CloseRequested+=()=>{doctorCts?.Cancel();diagnosticPanel.Visible=false;LeaveOverlayFocus();};
    diagnosticView.RecheckRequested+=async()=>await DoctorAsync();
    diagnosticPanel.Controls.Add(diagnosticView);Controls.Add(diagnosticPanel);
   }
   diagnosticView.ShowReport(report,message,busy||doctorRunning);
   diagnosticPanel.Visible=true;FitDiagnostic();diagnosticPanel.BringToFront();EnterOverlayFocus(diagnosticView.CloseButton);
  }
  void FitDiagnostic(){
   if(diagnosticPanel==null||!IsHandleCreated)return;
   int top=(int)Math.Round(ChromeH*LayoutScale);
   diagnosticPanel.SetBounds(0,top,nav.Width,Math.Max(1,nav.Top-top));
  }
  
  
  
 }

 // One compact surface shared by the live main window and diagnostic snapshots.
 internal sealed partial class DoctorView:UserControl {
  readonly Label title=new Label(),verdict=new Label(),stamp=new Label();
  readonly RoundPanel summaryCard=new RoundPanel{Fill=Theme.Card,Border=Theme.Divider,Radius=Theme.RadiusCtrl};
  readonly RoundPanel rowsCard=new RoundPanel{Fill=Theme.Card,Border=Theme.Divider,Radius=Theme.RadiusCtrl};
  readonly Panel rows=new Panel();
  readonly PillButton close=new PillButton(),copy=new PillButton(),recheck=new PillButton();
  readonly Font layerNameFont=Theme.F(8.5f,true),layerMetaFont=Theme.F(8);
  internal Control CloseButton=>close;
  DoctorReport report;
  public event Action CloseRequested,RecheckRequested;
  public DoctorView(){
   AutoScaleMode=AutoScaleMode.Dpi;AutoScaleDimensions=new SizeF(96,96);
   BackColor=Theme.Bg;ForeColor=Theme.Text;Font=Theme.F(9);
   title.Text=L.T("Диагностика");title.Font=Theme.FontPageTitle();
   verdict.Font=Theme.FontBody(true);verdict.AutoEllipsis=true;verdict.BackColor=Color.Transparent;
   stamp.Font=Theme.FontMeta();stamp.ForeColor=Theme.Muted;stamp.AutoEllipsis=true;stamp.BackColor=Color.Transparent;
   summaryCard.Controls.AddRange(new Control[]{verdict,stamp});
   rows.AutoScroll=true;rows.BackColor=Theme.Card;
   rows.HandleCreated+=(_,__)=>{try{SetWindowTheme(rows.Handle,"DarkMode_Explorer",null);}catch{}};
   rowsCard.Controls.Add(rows);
   close.Text=L.T("Назад");close.Icon=IconKind.Back;close.Font=Theme.F(8.5f,true);close.SetFill(Theme.Raised);close.ForeColor=Theme.Text;close.Click+=(_,__)=>CloseRequested?.Invoke();
   copy.Text=L.T("Копировать");copy.Icon=IconKind.Copy;copy.Font=Theme.F(9f,true);copy.SetFill(Theme.Raised);copy.ForeColor=Theme.Text;copy.Click+=(_,__)=>{if(report!=null)MainForm.TryCopyText(report.ToText());};
   recheck.Text=L.T("Повторить");recheck.Icon=IconKind.Refresh;recheck.Font=Theme.F(9f,true);recheck.SetFill(Theme.Accent);recheck.ForeColor=Theme.ActionOn;recheck.Click+=(_,__)=>RecheckRequested?.Invoke();
   foreach(var button in new[]{close,copy,recheck}){button.AccessibleRole=AccessibleRole.PushButton;button.AccessibleName=button.Text;}
   close.TabIndex=0;rowsCard.TabIndex=1;copy.TabIndex=2;recheck.TabIndex=3;
   Controls.AddRange(new Control[]{title,summaryCard,rowsCard,close,copy,recheck});
   Resize+=(_,__)=>Arrange();
  }
  int R(int v)=>(int)Math.Round(v*(FindForm()?.DeviceDpi??DeviceDpi)/96f);
  protected override void OnDpiChangedAfterParent(EventArgs e){base.OnDpiChangedAfterParent(e);Arrange();}
  void Arrange(){
   if(rows==null||rowsCard==null)return;
   int pad=R(Theme.ContentInset),width=Math.Max(1,ClientSize.Width-2*pad),btnH=R(32),footer=Math.Max(R(100),ClientSize.Height-btnH-R(12));
   title.SetBounds(pad,R(8),Math.Max(1,width-R(96)),R(26));close.SetBounds(ClientSize.Width-pad-R(88),R(6),R(88),R(28));
   summaryCard.SetBounds(pad,R(38),width,R(54));
   verdict.SetBounds(R(12),R(8),Math.Max(1,width-R(24)),R(22));stamp.SetBounds(R(12),R(32),Math.Max(1,width-R(24)),R(16));
   rowsCard.SetBounds(pad,R(98),width,Math.Max(1,footer-R(106)));
   rows.SetBounds(R(2),R(3),Math.Max(1,rowsCard.Width-R(4)),Math.Max(1,rowsCard.Height-R(6)));
   int half=(width-R(8))/2;copy.SetBounds(pad,footer,half,btnH);recheck.SetBounds(pad+half+R(8),footer,width-half-R(8),btnH);
   int rowW=Math.Max(1,rows.ClientSize.Width-R(16));
   foreach(Control row in rows.Controls){
    row.Width=rowW;
    if(row.Controls.Count>=5){
     var detailHost=row.Controls[4];
     detailHost.Width=rowW;
    }
   }
  }
  public void SetRunning(bool running){recheck.Enabled=!running;}
  static Color VerdictInk(DoctorReport value){
   if(value==null)return Theme.Text;
   switch(value.Readiness.State){
    case ReadinessState.Ready:
    case ReadinessState.LikelyReady:return value.HasWarnings?Theme.Amber:Theme.Green;
    case ReadinessState.Off:return Theme.Muted;
    case ReadinessState.Partial:
    case ReadinessState.Degraded:return Theme.Amber;
    case ReadinessState.Failed:return Theme.Red;
    default:return Theme.Muted;
   }
  }
  sealed class ChevronToggle:Surface{
   public bool Expanded;
   public ChevronToggle(){Cursor=Cursors.Hand;TabStop=false;SetStyle(ControlStyles.Selectable,false);}
   protected override void OnPaint(PaintEventArgs e){
    float k=K,sz=10*k;
    Icons.DrawChevron(e.Graphics,new RectangleF((Width-sz)/2f,(Height-sz)/2f,sz,sz),Expanded?Theme.Text:Theme.Muted,Expanded?ChevronDirection.Down:ChevronDirection.Right,1.5f*k);
   }
  }
  public void ShowReport(DoctorReport value,string message,bool running){
   report=value;
   title.Text=L.T("Диагностика");close.Text=L.T("Назад");copy.Text=L.T("Копировать");recheck.Text=L.T("Повторить");
   foreach(var button in new[]{close,copy,recheck})button.AccessibleName=button.Text;
   verdict.Text=message??value?.Verdict??(L.En?"Checking layers…":"Проверяю слои…");
   verdict.ForeColor=VerdictInk(value);
   summaryCard.Fill=value==null?Theme.Card:value.Readiness.State switch{
    ReadinessState.Ready or ReadinessState.LikelyReady=>value.HasWarnings?Theme.StatusWarnBg:Theme.StatusGoodBg,
    ReadinessState.Partial or ReadinessState.Degraded=>Theme.StatusWarnBg,
    ReadinessState.Failed=>Theme.StatusErrorBg,
    _=>Theme.Card
   };
   stamp.Text=value==null?(L.En?"Read only · Esc to cancel":"Только чтение · Esc — отмена"):(L.En?"Confirmed: ":"Подтверждено: ")+value.Readiness.Confirmed+"/"+value.Readiness.Required+" · "+value.Utc.ToLocalTime().ToString("HH:mm:ss");
   copy.Enabled=value!=null;recheck.Enabled=!running;
   rows.SuspendLayout();while(rows.Controls.Count>0){var c=rows.Controls[0];rows.Controls.RemoveAt(0);c.Dispose();}
   var layers=System.Linq.Enumerable.ToArray(System.Linq.Enumerable.OrderBy(value?.Layers??Array.Empty<DoctorLayer>(),l=>l.Level==DoctorLevel.Fail?0:l.Level==DoctorLevel.Warning?1:l.Level==DoctorLevel.Skipped?2:3));
   int y=R(2);int rowW=Math.Max(1,rows.ClientSize.Width-R(16));
   for(int idx=0;idx<layers.Length;idx++){
    var layer=layers[idx];bool hasNext=idx+1<layers.Length;
    var row=new Panel{BackColor=Theme.Card,Location=new Point(R(8),y),Size=new Size(rowW,R(48))};
    if(hasNext)row.Paint+=(s,e)=>{var p=(Control)s;using(var pen=new Pen(Theme.Divider))e.Graphics.DrawLine(pen,0,p.Height-1,p.Width,p.Height-1);};
    var name=new Label{Text=DoctorPresentation.NameOf(layer.Id),Font=layerNameFont,ForeColor=Theme.Text,Bounds=new Rectangle(0,R(4),Math.Max(1,rowW-R(108)),R(18)),AutoEllipsis=true,Anchor=AnchorStyles.Top|AnchorStyles.Left|AnchorStyles.Right};
    var level=new Label{Text=Doctor.Word(layer.Level),ForeColor=DoctorPresentation.LevelInk(layer.Level),Font=layerMetaFont,TextAlign=ContentAlignment.MiddleRight,Bounds=new Rectangle(rowW-R(108),R(4),R(86),R(18)),Anchor=AnchorStyles.Top|AnchorStyles.Right};
    var summary=new LinkLabel{Text=layer.Summary??"",Font=layerMetaFont,LinkColor=Theme.Muted,ActiveLinkColor=Theme.Text,VisitedLinkColor=Theme.Muted,LinkBehavior=LinkBehavior.HoverUnderline,AutoEllipsis=true,Bounds=new Rectangle(0,R(23),Math.Max(1,rowW-R(24)),R(20)),Anchor=AnchorStyles.Top|AnchorStyles.Left|AnchorStyles.Right};
    var chev=new ChevronToggle{Bounds=new Rectangle(rowW-R(20),0,R(20),R(48)),Anchor=AnchorStyles.Top|AnchorStyles.Right};
    var observation=layer.Observation;
    string detail=((layer.Detail??layer.Summary??"")+(observation==null?"":"\r\n"+observation.Source+" · "+observation.ClientPath+" · "+observation.ObservedUtc.ToLocalTime().ToString("HH:mm:ss"))).Replace("\r\n","\n").Replace("\n","\r\n");
    summary.AccessibleDescription=detail;
    void ToggleDetail(){
     bool opening=row.Controls.Count==4;
     int delta;
     if(opening){
      chev.Expanded=true;chev.Invalidate();
      int textW=Math.Max(40,row.Width-R(28));
      int measured=TextRenderer.MeasureText(detail,layerMetaFont,new Size(textW,int.MaxValue/4),TextFormatFlags.WordBreak|TextFormatFlags.TextBoxControl).Height;
      int boxH=Math.Clamp(measured+R(14),R(38),R(128));
      var detailCard=new RoundPanel{Fill=Theme.Field,Border=Theme.Divider,Radius=Theme.RadiusSm,Padding=new Padding(R(8),R(6),R(6),R(6)),Bounds=new Rectangle(0,R(46),row.Width,boxH),Anchor=AnchorStyles.Top|AnchorStyles.Left|AnchorStyles.Right};
      var scroller=new DarkScrollTextBox{Dock=DockStyle.Fill,Font=layerMetaFont,ForeColor=Theme.LogText,BackColor=Theme.Field,ReadOnly=true,WordWrap=true,Text=detail};
      scroller.Box.HandleCreated+=(_,__)=>scroller.ScrollBar.SyncFromTarget();
      detailCard.Controls.Add(scroller);
      row.Controls.Add(detailCard);
      scroller.ScrollBar.SyncFromTarget();
      delta=detailCard.Height+R(6);
     }else{
      chev.Expanded=false;chev.Invalidate();
      var detailCard=row.Controls[4];
      delta=-(detailCard.Height+R(6));
      row.Controls.Remove(detailCard);detailCard.Dispose();
     }
     row.Height+=delta;foreach(Control next in rows.Controls)if(next!=row&&next.Top>row.Top)next.Top+=delta;
     row.Invalidate();Arrange();
    }
    summary.LinkClicked+=(_,__)=>ToggleDetail();
    chev.Click+=(_,__)=>ToggleDetail();
    row.Controls.AddRange(new Control[]{name,level,summary,chev});rows.Controls.Add(row);y+=R(50);
   }
   rows.AutoScrollPosition=Point.Empty;rows.ResumeLayout();Arrange();
  }
  protected override void Dispose(bool disposing){
   base.Dispose(disposing);
   if(disposing){layerNameFont.Dispose();layerMetaFont.Dispose();}
  }
  [System.Runtime.InteropServices.DllImport("uxtheme.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]static extern int SetWindowTheme(IntPtr hwnd,string app,string ids);
 }
}
