using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 // The browsers installed here, one per row: the program's own icon, the name and a radio mark. The last row is always "Другой / не знаю".
 internal sealed partial class BrowserList:Surface {
  public sealed class Item{public string Id,Name;public Bitmap Icon;}
  public readonly List<Item> Items=new List<Item>();
  public readonly HashSet<string> SelectedIds=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  int sel=-1,hot=-1;
  public event EventHandler SelectedChanged;   // raised by the user's click only
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public int SelectedIndex{get=>sel;set{if(value<-1||value>=Items.Count)return;sel=value;if(sel>=0&&sel<Items.Count)SelectedIds.Add(Items[sel].Id);Invalidate();}}
  public string SelectedId=>sel>=0&&sel<Items.Count?Items[sel].Id:SelectedIds.FirstOrDefault();
  public void SetSelectedIds(IEnumerable<string> ids){
   SelectedIds.Clear();
   if(ids!=null)foreach(var id in ids)if(!string.IsNullOrWhiteSpace(id))SelectedIds.Add(id);
   sel=Items.FindIndex(i=>SelectedIds.Contains(i.Id));
   Invalidate();
  }
  void ToggleAt(int index){
   if(index<0||index>=Items.Count)return;
   sel=index;
   string id=Items[index].Id;
   if(!SelectedIds.Add(id))SelectedIds.Remove(id);
   Invalidate();
   SelectedChanged?.Invoke(this,EventArgs.Empty);
  }
  public BrowserList(){Cursor=Cursors.Hand;Font=Theme.F(9.5f);AccessibleRole=AccessibleRole.List;AccessibleName=L.En?"Browsers":"Браузеры";}
  protected override AccessibleObject CreateAccessibilityInstance()=>new ListAccessible(this);
  sealed class ListAccessible:ControlAccessibleObject{
   readonly BrowserList owner;public ListAccessible(BrowserList o):base(o){owner=o;}
   public override AccessibleRole Role=>AccessibleRole.List;
   public override int GetChildCount()=>owner.Items.Count;
   public override AccessibleObject GetChild(int index)=>index>=0&&index<owner.Items.Count?new ItemAccessible(owner,index):null;
   public override AccessibleObject GetSelected()=>owner.sel>=0&&owner.sel<owner.Items.Count?GetChild(owner.sel):null;
  }
  sealed class ItemAccessible:AccessibleObject{
   readonly BrowserList owner;readonly int index;public ItemAccessible(BrowserList o,int i){owner=o;index=i;}
   public override string Name{get=>index<owner.Items.Count?owner.Items[index].Name:"";set{}}
   public override AccessibleRole Role=>AccessibleRole.CheckButton;
   public override AccessibleObject Parent=>owner.AccessibilityObject;
   public override AccessibleStates State=>AccessibleStates.Selectable|AccessibleStates.Focusable|(owner.Enabled?AccessibleStates.None:AccessibleStates.Unavailable)|(index>=0&&index<owner.Items.Count&&owner.SelectedIds.Contains(owner.Items[index].Id)?AccessibleStates.Checked|AccessibleStates.Selected|(owner.Focused&&owner.sel==index?AccessibleStates.Focused:AccessibleStates.None):AccessibleStates.None);
   public override Rectangle Bounds{get{float rh=owner.RowH;return owner.RectangleToScreen(new Rectangle(0,(int)(index*rh),owner.Width,(int)rh));}}
   public override void DoDefaultAction(){if(owner.Enabled&&index>=0&&index<owner.Items.Count)owner.ToggleAt(index);}
  }
  protected override bool IsInputKey(Keys key)=>key==Keys.Up||key==Keys.Down||key==Keys.Home||key==Keys.End||key==Keys.Space||key==Keys.Enter||base.IsInputKey(key);
  protected override void OnKeyDown(KeyEventArgs e){
   if(Enabled&&Items.Count>0&&(e.KeyCode==Keys.Up||e.KeyCode==Keys.Down||e.KeyCode==Keys.Home||e.KeyCode==Keys.End)){
    int next=e.KeyCode==Keys.Home?0:e.KeyCode==Keys.End?Items.Count-1:Math.Clamp(sel+(e.KeyCode==Keys.Up?-1:1),0,Items.Count-1);
    if(next!=sel){sel=next;Invalidate();}e.Handled=true;
   }else if(Enabled&&Items.Count>0&&(e.KeyCode==Keys.Space||e.KeyCode==Keys.Enter)){
    if(sel>=0&&sel<Items.Count)ToggleAt(sel);
    e.Handled=true;
   }base.OnKeyDown(e);
  }
  protected override void Dispose(bool disposing){if(disposing){foreach(var it in Items)it.Icon?.Dispose();Items.Clear();}base.Dispose(disposing);}
  float RowH=>Items.Count==0?Height:Height/(float)Items.Count;
  int At(int y)=>Items.Count==0?-1:Math.Max(0,Math.Min(Items.Count-1,(int)(y/RowH)));
  protected override void OnMouseMove(MouseEventArgs e){base.OnMouseMove(e);int i=At(e.Y);if(i!=hot){hot=i;Invalidate();}}
  protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hot=-1;Invalidate();}
  protected override void OnMouseClick(MouseEventArgs e){base.OnMouseClick(e);if(!Enabled)return;int i=At(e.Y);if(i>=0)ToggleAt(i);}
  protected override void OnPaint(PaintEventArgs e){
   var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;float k=K,rh=RowH;
   for(int i=0;i<Items.Count;i++){
    var it=Items[i];
    var row=new RectangleF(0,i*rh+1,Width-1,rh-2);bool on=SelectedIds.Contains(it.Id);
    using(var p=Theme.Round(row,Theme.RadiusCtrl*k)){
     using(var b=new SolidBrush(on?Theme.NavSel:i==hot?Theme.RowHover:Theme.Field))g.FillPath(b,p);
     using(var pen=new Pen(on?Theme.SegmentRim:Theme.Line))g.DrawPath(pen,p);
    }
    float icon=20*k,ix=12*k,iy=row.Y+(row.Height-icon)/2;
    if(it.Icon!=null){g.InterpolationMode=InterpolationMode.HighQualityBicubic;g.DrawImage(it.Icon,new RectangleF(ix,iy,icon,icon));}
    else using(var p=Theme.Round(new RectangleF(ix-4*k,iy-4*k,icon+8*k,icon+8*k),Theme.RadiusSm*k))using(var b=new SolidBrush(Theme.Raised)){g.FillPath(b,p);Icons.Draw(g,IconKind.Globe,new RectangleF(ix,iy,icon,icon),Theme.TextSub);}
    TextRenderer.DrawText(g,it.Name,Font,new Rectangle((int)(44*k),(int)row.Y,(int)(Width-44*k-40*k),(int)row.Height),Enabled?Theme.Text:Theme.Muted,TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPadding|TextFormatFlags.EndEllipsis);
    float box=15*k,bx=Width-29*k,by=row.Y+(row.Height-box)/2f;
    var cb=new RectangleF(bx,by,box,box);
    using(var cp=Theme.Round(cb,3.5f*k))using(var b=new SolidBrush(on?Theme.Accent:Theme.Field))using(var pen=new Pen(on?Theme.AccentHover:Theme.Muted,1.4f*k)){g.FillPath(b,cp);g.DrawPath(pen,cp);}
    if(on){
     using var ck=new Pen(Color.White,1.8f*k){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
     g.DrawLines(ck,new[]{new PointF(bx+3.5f*k,by+7.8f*k),new PointF(bx+6.5f*k,by+10.8f*k),new PointF(bx+11.5f*k,by+4.6f*k)});
    }
   }
   if(Focused&&ShowFocusCues)Theme.FocusRing(g,this,10);
  }
 }

 // The answer of the browser check: one sentence behind a coloured dot, in the place of the sub-title (at most two lines).
 internal sealed class VerdictLine:Surface{
  public Color Tone=Theme.Muted;public string Headline="";
  public VerdictLine(){Font=Theme.F(8.5f);}
  public void Show(Color tone,string headline){if(Tone==tone&&Headline==headline)return;Tone=tone;Headline=headline;Invalidate();}
  protected override void OnPaint(PaintEventArgs e){
   var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;float k=K;
   const TextFormatFlags f=TextFormatFlags.WordBreak|TextFormatFlags.NoPadding|TextFormatFlags.EndEllipsis;
   int x=(int)(16*k),w=Math.Max(1,Width-x);
   int lh=TextRenderer.MeasureText(g,"Ag",Font,new Size(w,int.MaxValue/4),f).Height;
   using(var br=new SolidBrush(Tone))g.FillEllipse(br,1*k,(lh-8*k)/2f+1*k,8*k,8*k);   // the dot sits on the middle of the first line
   TextRenderer.DrawText(g,Headline,Font,new Rectangle(x,0,w,Height),Theme.Text,f);
  }
 }

 public sealed partial class MainForm {
  RoundPanel browserPanel;Label browserTitle,browserNote;BrowserList browserList;VerdictLine verdictLine;Func<string> verdictFn;
  readonly PillButton browserOpen=new PillButton(),browserRecheck=new PillButton(),browserBack=new PillButton(),browserContinue=new PillButton();
  List<BrowserInfo> browsers=new List<BrowserInfo>();BrowserInfo browserInfo;
  System.Threading.Tasks.TaskCompletionSource<bool> browserTcs;bool browserForScope,browserWarned,browserBypasses;int browserSerial;Task browserWork=Task.CompletedTask;
  readonly IBrowserUiServices browserUi;
  const int BrowserRowH=32,BrowserMaxShown=5;

  // Top to bottom: «Назад», the question, the verdict (one sentence), the list, the button to the browser's own settings (only when it bypasses the bridge),
  // the note about the reconnect (only in the «+ Браузер» question with a working bridge), and at the bottom «Проверить снова» and «Продолжить» / «Готово».
  const int BackY=12,BackH=28,TitleY=52,VerdictY=80,VerdictH=36,ListY=126,BottomH=34;
  void BuildBrowserPanel(){
   int pw=W-28,iw=pw-36;
   browserPanel=new RoundPanel{Visible=false,Fill=Theme.Card,Border=Theme.Divider,Radius=Theme.SurfaceRadius};browserPanel.Bounds=new Rectangle(14,10,pw,PageBottom-20);Controls.Add(browserPanel);
   browserPanel.HandleCreated+=(_,__)=>{try{SetWindowTheme(browserPanel.Handle,"DarkMode_Explorer",null);}catch{}};
   browserBack.Icon=IconKind.Back;browserBack.Font=Theme.F(9f,true);
   Btn(browserPanel,browserBack,L.T("Назад"),new Rectangle(18,BackY,94,BackH),Theme.Raised,()=>CloseBrowserPanel(false));
   browserTitle=MakeLabel(L.T("Какие браузеры для Claude и Google?"),Theme.Text,Theme.F(11.5f,true),new Rectangle(18,TitleY,iw,22));browserPanel.Controls.Add(browserTitle);
   verdictLine=new VerdictLine{Bounds=new Rectangle(18,VerdictY,iw,VerdictH)};browserPanel.Controls.Add(verdictLine);
   browserList=new BrowserList{Bounds=new Rectangle(18,ListY,iw,BrowserRowH*2)};browserPanel.Controls.Add(browserList);
   browserList.SelectedChanged+=(_,__)=>{browserWork=EvaluateBrowserAsync();};
   Btn(browserPanel,browserOpen,L.T("Открыть настройку браузера"),new Rectangle(18,ListY+BrowserRowH*2+8,iw,26),Theme.Raised,OpenBrowserSettings);
   browserNote=MakeLabel("",Theme.Amber,Theme.F(8f),new Rectangle(18,ListY+BrowserRowH*2+8,iw,0));browserNote.BackColor=Theme.StatusWarnBg;browserNote.Padding=new Padding(8,4,8,4);browserNote.Visible=false;browserNote.UseMnemonic=false;browserPanel.Controls.Add(browserNote);
   int by=PageBottom-20-BottomH-6,gap=8,wRe=152;
   browserRecheck.Icon=IconKind.Refresh;
   Btn(browserPanel,browserRecheck,L.T("Проверить снова"),new Rectangle(18,by,wRe,BottomH),Theme.Raised,()=>{browserWork=LoadBrowsersAsync();});
   Btn(browserPanel,browserContinue,L.T("Продолжить"),new Rectangle(18+wRe+gap,by,iw-wRe-gap,BottomH),Theme.Accent,()=>{if(browserList.SelectedIndex>=0)CloseBrowserPanel(true);});
   browserOpen.Font=Theme.F(9f,true);browserRecheck.Font=browserContinue.Font=Theme.F(9f,true);
   browserOpen.Visible=false;
  }
  // The list's height depends on how many browsers there are: the settings button and the note follow it.
  void LayoutBrowserPanel(){
   float s=LayoutScale;int R(int v)=>(int)Math.Round(v*s);
   var scroll=browserPanel.AutoScrollPosition;
   int contentWidth=Math.Max(1,browserPanel.ClientSize.Width-R(36));
   browserList.Bounds=new Rectangle(R(18)+scroll.X,R(ListY)+scroll.Y,contentWidth,(int)Math.Round(browserList.Items.Count*BrowserRowH*s));
   browserOpen.Bounds=new Rectangle(R(18)+scroll.X,browserList.Bottom+R(8),contentWidth,R(26));
   int afterOpen=browserOpen.Visible?browserOpen.Bottom:browserList.Bottom;
   bool hasNote=!string.IsNullOrEmpty(browserNote.Text);
   browserNote.Visible=hasNote;
   if(hasNote){
    int noteH=Math.Max(browserNote.Font.Height,browserNote.GetPreferredSize(new Size(contentWidth,0)).Height);
    browserNote.Bounds=new Rectangle(R(18)+scroll.X,afterOpen+R(8),contentWidth,noteH);
   }else{
    browserNote.Bounds=new Rectangle(R(18)+scroll.X,afterOpen,contentWidth,0);
   }
   int footer=Math.Max(R(PageBottom-20-BottomH-6)+scroll.Y,(hasNote?browserNote.Bottom:afterOpen)+R(10));
   browserRecheck.Top=browserContinue.Top=footer;
   browserRecheck.Width=Math.Min(Math.Max(R(132),browserRecheck.PreferredWidth()),Math.Max(R(132),contentWidth-R(88)));
   browserPanel.AutoScrollMinSize=new Size(0,footer-scroll.Y+R(BottomH+12));
   browserContinue.Left=browserRecheck.Right+R(8);browserContinue.Width=Math.Max(R(80),contentWidth-browserRecheck.Width-R(8));
  }

  // «+ Браузер»: ask which browser first. true = continue with the scope, false = the user backed out.
  async Task<bool> AskBrowserAsync(){
   var ready=new TaskCompletionSource<bool>();browserWork=ready.Task;
   try{
   int tabAtStart=nav.Selected;
   string[] chosen=settings.GetSelectedBrowsers();var env=browserUi.Environment;
   if(chosen.Length==1&&chosen[0]==BrowserCatalog.OtherId)return true;
   if(chosen.Length>0){
    bool canConnect=await OffUi(()=>{
     var detected=BrowserCatalog.Detect(env);
     bool anyFollow=false;
     foreach(string id in chosen){
      if(id==BrowserCatalog.OtherId){anyFollow=true;continue;}
      var saved=detected.FirstOrDefault(b=>b.Id==id);
      if(saved==null)continue;
      var verdict=BrowserCatalog.Evaluate(saved,env);
      if(verdict.Status==BypassStatus.Bypasses)return false;
      if(verdict.Status==BypassStatus.Follows)anyFollow=true;
     }
     return anyFollow;
    });
    if(IsDisposed||exiting||nav.Selected!=tabAtStart)return false;
    if(canConnect&&settings.GetSelectedBrowsers().SequenceEqual(chosen))return true;
   }
   // Missing/unconfirmed/bypassing browsers need a useful decision; simply viewing
   // Settings never gets here. An unchanged verified choice does not open a picker.
   var decision=new TaskCompletionSource<bool>();browserTcs=decision;ShowBrowserPanel(true);
   _=browserWork.ContinueWith(t=>{_=t.Exception;ready.TrySetResult(true);},System.Threading.CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
   return await decision.Task;
   }finally{ready.TrySetResult(true);}
  }
  static string BrowserText(string ru,string en)=>L.Has(ru)?L.T(ru):(L.En?en:ru);
  void UpdateBrowserNote(){
   if(browserBypasses){
    string warn=browserForScope
     ?BrowserText("Внимание: при включённом «Безопасном DNS» браузер обходит правила Windows (NRPT) — профиль «Браузер» не сработает, пока он не отключён или не переключён на DNS системы. Нажимая «Продолжить», вы сохраняете текущий обход.","Warning: while Secure DNS is active, the browser bypasses Windows NRPT rules — the Browser profile will not take effect until it is disabled or switched to OS DNS. Clicking Continue keeps this bypass as-is.")
     :BrowserText("Внимание: при включённом «Безопасном DNS» браузер обходит правила Windows (NRPT). Отключите его или выберите DNS системы в настройках браузера.","Warning: while Secure DNS is active, the browser bypasses Windows NRPT rules. Disable it or switch to OS DNS in browser settings.");
    browserNote.ForeColor=Theme.Amber;
    browserNote.Text=browserWarned?warn+" "+L.T("Мост подключится заново: один запрос Windows. Если не получится, прежний мост останется."):warn;
   }else{
    browserNote.ForeColor=Theme.Muted;
    browserNote.Text=browserWarned?L.T("Мост подключится заново: один запрос Windows. Если не получится, прежний мост останется."):"";
   }
   browserNote.Visible=!string.IsNullOrEmpty(browserNote.Text);
  }
  void ShowBrowserPanel(bool forScope){
   if(detailsPanel!=null)detailsPanel.Visible=false;
   browserForScope=forScope;browserWarned=forScope&&needsRestore&&isActive;browserBypasses=false;
   UpdateBrowserNote();
   browserOpen.SetFill(Theme.Soft);browserContinue.SetFill(Theme.Accent);
   browserContinue.Text=forScope?L.T("Продолжить"):L.T("Готово");
   float sc=LayoutScale;
   browserPanel.Bounds=new Rectangle((int)Math.Round(14*sc),(int)Math.Round(10*sc),(int)Math.Round((W-28)*sc),(int)Math.Round((PageBottom-20)*sc));
   LayoutBrowserPanel();
   if(!browserOpen.IsHandleCreated)_=browserOpen.Handle;   // the settings button appears later: its window is created here, on this thread, while nothing else is going on
   browserPanel.AutoScrollPosition=Point.Empty;browserPanel.Visible=true;browserPanel.BringToFront();FitServiceViewport();EnterOverlayFocus(browserBack);
   browserWork=LoadBrowsersAsync();
  }
  void CloseBrowserPanel(bool ok){
   if(browserPanel==null||!browserPanel.Visible&&browserTcs==null)return;
   if(ok&&browserForScope&&browserList.SelectedIds.Count>0){
    var next=browserList.SelectedIds.OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray();
    if(!settings.GetSelectedBrowsers().SequenceEqual(next,StringComparer.OrdinalIgnoreCase)){
     settings.SetSelectedBrowsers(next);
     if(windowSession.Interactive)SaveSettings();
     UpdateBrowserRow();
    }
   }
   browserPanel.Visible=false;browserSerial++;LeaveOverlayFocus();
   var t=browserTcs;browserTcs=null;t?.TrySetResult(ok);
  }
  // The language changed while the panel is open: its own texts are written again (the buttons and the title are exchanged with the other phrases).
  void RelabelBrowserPanel(){
   if(verdictFn!=null)verdictLine.Show(verdictLine.Tone,verdictFn());
   if(browserList.Items.Count>0&&browserList.Items[browserList.Items.Count-1].Id==BrowserCatalog.OtherId){browserList.Items[browserList.Items.Count-1].Name=L.T("Другой / не знаю");browserList.Invalidate();}
   UpdateBrowserNote();
   LayoutBrowserPanel();
  }

  // Reads on a pool thread; the result arrives on the window's thread by an explicit hand-over, so the code after the "await" may touch controls even where the
  // thread has no WinForms SynchronizationContext (a render run and the self-test have no Application.Run).
  Task<T> OffUi<T>(Func<T> work){
   var tcs=new TaskCompletionSource<T>();
   Task.Run(work).ContinueWith(t=>{
    Action done=()=>{if(t.IsFaulted)tcs.TrySetException(t.Exception.InnerException);else if(t.IsCanceled)tcs.TrySetCanceled();else tcs.TrySetResult(t.Result);};
    try{if(IsHandleCreated&&!IsDisposed)BeginInvoke(done);else done();}catch{done();}
   },TaskScheduler.Default);
   return tcs.Task;
  }
  // Finds the installed browsers (a read of the registry), fills the list, selects the remembered one and checks it.
  async Task LoadBrowsersAsync(){
   int serial=++browserSerial;var env=browserUi.Environment;
   browserList.Enabled=false;browserBypasses=false;UpdateBrowserNote();browserOpen.SetFill(Theme.Soft);browserContinue.SetFill(Theme.Accent);Verdict(Theme.Muted,()=>L.T("Ищу браузеры…"));browserOpen.Visible=false;UpdateBrowserButtons();
   List<BrowserInfo> found;List<Bitmap> icons;
   try{
    var r=await OffUi(()=>{var f=BrowserCatalog.Detect(env);var shown=f.Take(BrowserMaxShown).ToList();
     string keep=settings.Browser;if(!string.IsNullOrEmpty(keep)&&shown.All(b=>b.Id!=keep)){var s=f.FirstOrDefault(b=>b.Id==keep);if(s!=null)shown[shown.Count-1]=s;}
     return (shown,shown.Select(b=>browserUi.LoadIcon(b.Exe)).ToList());});
    found=r.shown;icons=r.Item2;
   }catch{found=new List<BrowserInfo>();icons=new List<Bitmap>();}
   if(serial!=browserSerial||IsDisposed){foreach(var ic in icons)ic?.Dispose();return;}
   browsers=found;browserList.Enabled=true;
   foreach(var old in browserList.Items)old.Icon?.Dispose();
   browserList.Items.Clear();
   for(int i=0;i<found.Count;i++)browserList.Items.Add(new BrowserList.Item{Id=found[i].Id,Name=found[i].Name,Icon=icons[i]});
   browserList.Items.Add(new BrowserList.Item{Id=BrowserCatalog.OtherId,Name=L.T("Другой / не знаю")});
   browserList.SetSelectedIds(settings.GetSelectedBrowsers());LayoutBrowserPanel();
   browserList.Invalidate();
   await EvaluateBrowserAsync();
  }
  List<BrowserInfo> bypassingBrowsers=new List<BrowserInfo>();
  async Task EvaluateBrowserAsync(){
   int serial=++browserSerial;
   var selectedIds=browserList.SelectedIds.ToArray();
   if(selectedIds.Length==0){
    browserInfo=null;bypassingBrowsers.Clear();browserBypasses=false;UpdateBrowserNote();browserOpen.SetFill(Theme.Soft);browserContinue.SetFill(Theme.Accent);
    Verdict(Theme.Muted,()=>L.T("Выберите один или несколько браузеров — проверю обход моста"));
    browserOpen.Visible=false;LayoutBrowserPanel();UpdateBrowserButtons();return;
   }
   if(!browserForScope){
    settings.SetSelectedBrowsers(selectedIds);
    if(windowSession.Interactive)SaveSettings();
    UpdateBrowserRow();
   }
   var env=browserUi.Environment;
   var results=await OffUi(()=>{
    var list=new List<(BrowserList.Item Item,BrowserInfo Info,BrowserVerdict Verdict)>();
    foreach(var id in selectedIds){
     var item=browserList.Items.FirstOrDefault(x=>x.Id==id);if(item==null)continue;
     var info=browsers.FirstOrDefault(b=>b.Id==id);
     var v=info==null?new BrowserVerdict{Status=BypassStatus.Unknown,Code="OTHER"}:BrowserCatalog.Evaluate(info,env);
     list.Add((item,info,v));
    }
    return list;
   });
   if(serial!=browserSerial||IsDisposed||!browserPanel.Visible)return;
   bypassingBrowsers=results.Where(r=>r.Verdict.Status==BypassStatus.Bypasses&&r.Info!=null).Select(r=>r.Info).ToList();
   browserInfo=bypassingBrowsers.FirstOrDefault()??results.FirstOrDefault(r=>r.Info!=null).Info;
   foreach(var r in results){
    Log("Браузер: "+r.Item.Name+" — "+r.Verdict.Status+" ("+r.Verdict.Code+")");
    if(r.Verdict.Status==BypassStatus.Bypasses)Log("ВНИМАНИЕ: "+r.Item.Name+" использует свой «Безопасный DNS» и обходит правила Windows (NRPT).");
   }
   ShowMultiBrowserVerdict(results);UpdateBrowserButtons();
  }
  void Verdict(Color tone,Func<string> text){verdictFn=text;verdictLine.Show(tone,text());}
  void ShowMultiBrowserVerdict(List<(BrowserList.Item Item,BrowserInfo Info,BrowserVerdict Verdict)> results) {
   var bypass=results.Where(r=>r.Verdict.Status==BypassStatus.Bypasses).ToList();
   bool allFollow=results.Count>0&&results.All(r=>r.Verdict.Status==BypassStatus.Follows);
   browserBypasses=bypass.Count>0;
   if(bypass.Count>0){
    string names=string.Join(", ",bypass.Select(b=>b.Item.Name.Replace("Google ","").Replace("Microsoft ","").Replace("Mozilla ","")));
    bool pol=bypass.Any(b=>b.Verdict.ByPolicy);
    Verdict(Theme.Amber,()=>pol?L.F("«Безопасный DNS» задан политикой ({0})",names):L.F("Свой «Безопасный DNS» обходит мост: {0}",names));
   }else if(allFollow){
    Verdict(Theme.Green,()=>results.Count>1?L.T("Все выбранные браузеры идут через мост"):L.T("Трафик в браузере пойдёт через мост"));
   }else{
    string code=results.FirstOrDefault(r=>r.Verdict.Status!=BypassStatus.Follows).Verdict?.Code??"OTHER";
    Verdict(Theme.Muted,()=>UnknownLine(code));
   }
   UpdateBrowserNote();
   browserOpen.Visible=bypass.Any(b=>b.Info!=null&&BrowserCatalog.CanOpenSettings(b.Info,browserUi.Environment))||(browserInfo!=null&&!allFollow&&BrowserCatalog.CanOpenSettings(browserInfo,browserUi.Environment));
   browserOpen.SetFill(browserBypasses&&browserOpen.Visible?Theme.Accent:Theme.Raised);
   browserContinue.SetFill(browserBypasses&&browserForScope?Theme.Raised:Theme.Accent);
   LayoutBrowserPanel();
  }
  string BrowserSummaryShort(){
   var sel=settings.GetSelectedBrowsers();
   if(sel.Length==0)return L.En?"Browser":"Браузер";
   if(sel.Length==1){
    string id=sel[0];
    return id=="other"?(L.En?"Browser":"Браузер"):BrowserCatalog.NameOf(id).Replace("Google ","").Replace("Microsoft ","").Replace("Mozilla ","");
   }
   if(sel.Length==2){
    string a=BrowserCatalog.NameOf(sel[0]).Replace("Google ","").Replace("Microsoft ","").Replace("Mozilla ","");
    string b=BrowserCatalog.NameOf(sel[1]).Replace("Google ","").Replace("Microsoft ","").Replace("Mozilla ","");
    return a+"+"+b;
   }
   return L.En?(sel.Length+" browsers"):(sel.Length+" брауз.");
  }
  static string UnknownLine(string code){
   switch(code){
    case "NO_PROFILE":return L.T("Не удалось определить: файл настроек не найден");
    case "DEFAULT_UNKNOWN":return L.T("Не удалось определить: Firefox мог включить DoH сам");
    case "SECURE_NO_TEMPLATES":return L.T("Не удалось определить: безопасный DNS без адреса");
    case "NOT_VERIFIED":return L.T("Не удалось определить: надёжной проверки нет");
    case "OTHER":return L.T("Проверьте «Безопасный DNS» в своём браузере");
    default:return L.T("Не удалось определить: браузер не проверяется");
   }
  }
  void UpdateBrowserButtons(){browserContinue.Enabled=browserList.SelectedIds.Count>0;browserRecheck.Enabled=true;}
  string serviceBrowserIdentity;
  Bitmap serviceBrowserIcon;
  void UpdateBrowserRow(){
   var sel=settings.GetSelectedBrowsers();
   string chosenName=sel.Length==0?L.T("Не выбран"):BrowserSummaryShort();
   browserRow.Subtitle="";
   browserRow.RightValue=chosenName;
   if(settingsTip!=null)settingsTip.SetToolTip(browserRow,sel.Length==0?L.T("Выберите браузеры для проверки обхода DNS"):string.Join(", ",sel.Select(BrowserCatalog.NameOf)));
   scopeSel.Items=ScopeItems();
   string idKey=string.Join(",",sel);
   if(serviceBrowserIdentity==idKey)return;
   serviceBrowserIdentity=idKey;serviceBrowserIcon?.Dispose();serviceBrowserIcon=null;scopeSel.BrowserIcon=null;
   try{
    string first=sel.FirstOrDefault();
    var chosen=string.IsNullOrEmpty(first)?null:BrowserCatalog.Detect(browserUi.Environment).FirstOrDefault(b=>b.Id==first);
    if(chosen!=null&&windowSession.Interactive)serviceBrowserIcon=browserUi.LoadIcon(chosen.Exe);
   }catch{}
   scopeSel.BrowserIcon=serviceBrowserIcon;scopeSel.Invalidate();
  }

  // The only thing the program starts here: the browser's own program with its settings address, when the user presses the button.
  void OpenBrowserSettings(){
   var targets=(bypassingBrowsers.Count>0?bypassingBrowsers:new List<BrowserInfo>{browserInfo}).Where(b=>b!=null&&BrowserCatalog.CanOpenSettings(b,browserUi.Environment)).ToList();
   if(targets.Count==0)return;
   foreach(var info in targets){
    Log("Открываю настройку браузера: "+info.Name);
    if(browserUi.IsElevated){Log("Окно запущено с правами администратора: браузер не запускаю, адрес настройки только копирую.");}
    else{
     try{browserUi.LaunchSettings(info);}
     catch(Exception e){Log("Не удалось открыть настройку браузера: "+e.Message);}
    }
   }
   var firstUrl=targets.Select(t=>t.SettingsUrl).FirstOrDefault(u=>!string.IsNullOrEmpty(u));
   if(!string.IsNullOrEmpty(firstUrl)){
    try{browserUi.CopySettingsAddress(firstUrl);}catch(Exception e){Log("Адрес не скопирован: "+e.Message);return;}
    Flash(browserOpen,L.T("Адрес скопирован: вставьте его в адресную строку"),3500);
   }
  }


 }
}
