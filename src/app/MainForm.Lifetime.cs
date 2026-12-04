using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 public sealed partial class MainForm {
  const int DwmCloak=13; // DWMWA_CLOAK
  const uint RedrawFirstFrame=0x0001|0x0004|0x0080|0x0100; // RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN | RDW_UPDATENOW
  [DllImport("user32.dll")]static extern bool RedrawWindow(IntPtr hwnd,IntPtr updateRect,IntPtr updateRegion,uint flags);
  [DllImport("dwmapi.dll")]static extern int DwmFlush();
  bool firstFramePublished,firstFrameCloaked;
  System.Windows.Forms.Timer startupTimer;
  protected override bool ShowWithoutActivation=>windowSession?.ShowWithoutActivation??false;
  void InitTray(bool visible=true){
   var menu=new ContextMenuStrip{Renderer=new ToolStripProfessionalRenderer(new DarkColors()){RoundedEdges=false},ShowImageMargin=false,BackColor=Theme.Card,ForeColor=Theme.Text,Font=Theme.F(9.5f)};
   var open=trayOpen=new ToolStripMenuItem(L.T("Открыть окно")){ForeColor=Theme.Text,Padding=new Padding(4,5,4,5)};open.Click+=(_,__)=>ShowWindow();
   trayStatus=new ToolStripMenuItem(L.T("Мост: проверяю…")){Enabled=false,ForeColor=Theme.Muted};
   trayToggle=new ToolStripMenuItem(L.T("Подключить мост")){ForeColor=Theme.Text,Padding=new Padding(4,5,4,5)};trayToggle.Click+=async(_,__)=>{try{if(!busy&&known){if(altHostsActive&&!needsRestore){await RollbackConflictsFromUiAsync();return;}if(HasPendingScopeChange){ShowWindow();await Mutate("enable");}else await Mutate(needsRestore?"restore":"enable");}}catch(Exception e){Log("Ошибка: "+e.Message);}};
   trayFix=new ToolStripMenuItem(L.T("Починить мост")){ForeColor=Theme.Amber,Padding=new Padding(4,5,4,5),Visible=false};trayFix.Click+=async(_,__)=>{try{if(!busy&&known&&health!=null&&health.CanFix)await Mutate("enable",true);}catch(Exception e){Log("Ошибка: "+e.Message);}};
   AddServiceTray(menu);
   var exit=trayExit=new ToolStripMenuItem(L.T("Выход")){ForeColor=Theme.Text,Padding=new Padding(4,5,4,5)};exit.Click+=(_,__)=>{if(needsRestore)Log(L.T("Выход из программы: активные правила DNS сохраняются в Windows."));exiting=true;Close();};
   menu.Items.AddRange(new ToolStripItem[]{open,trayStatus,new ToolStripSeparator(),trayFix,trayToggle,new ToolStripSeparator(),exit});
   trayOn=new Icon(iconOn,SystemInformation.SmallIconSize);trayOff=new Icon(iconOff,SystemInformation.SmallIconSize);
   tray=new NotifyIcon{Icon=trayOff,Text="AGDNS",Visible=visible,ContextMenuStrip=menu};
   tray.MouseClick+=(_,e)=>{if(e.Button==MouseButtons.Left)ToggleWindow();};
  }
  void ToggleWindow(){if(Visible&&WindowState!=FormWindowState.Minimized)Hide();else ShowWindow();}
  public void ShowWindow(){
   if(IsDisposed||Disposing)return;
   if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
   if(!Visible)Show();
   Activate();BringToFront();
  }
  static void Flash(PillButton b,string text,int ms=1400){
   var prev=b.Tag as Tuple<string,System.Windows.Forms.Timer>;string orig=prev?.Item1??b.Text;
   if(prev!=null){prev.Item2.Stop();prev.Item2.Dispose();}
   var t=new System.Windows.Forms.Timer{Interval=ms};b.Tag=Tuple.Create(orig,t);b.Text=text;
   t.Tick+=(_,__)=>{t.Stop();t.Dispose();if(b.IsDisposed)return;b.Tag=null;b.Text=L.Swap(L.Swap(orig,false),L.En);};t.Start();
  }
  public void RegisterShowEvent(EventWaitHandle evt){
   // A duplicate can signal before the form is constructed. Keep that signal queued until
   // there is a window handle to dispatch it to, including during start-to-tray.
   _=Handle;
   showRegistration?.Unregister(null);
   showRegistration=ThreadPool.RegisterWaitForSingleObject(evt,(_,__)=>{
    try{BeginInvoke(new Action(ShowWindow));}catch(InvalidOperationException){}
   },null,-1,false);
  }
  void Notify(string text){if(tray!=null&&settings.Notify&&!Visible)try{tray.ShowBalloonTip(2500,"AGDNS",text,ToolTipIcon.Info);}catch{}}
  protected override void SetVisibleCore(bool value){
   if(value&&hideOnStart){hideOnStart=false;if(!IsHandleCreated)CreateHandle();value=false;}
   base.SetVisibleCore(value);
  }
  protected override void OnHandleCreated(EventArgs e){
   base.OnHandleCreated(e);
   try{
    int one=1;
    // Let DWM compose the first complete native paint before showing the new window.
    if(windowSession?.Interactive==true&&!firstFramePublished)firstFrameCloaked=DwmSetWindowAttribute(Handle,DwmCloak,ref one,4)==0;
    WindowsCapabilities.ApplyDarkChrome(Handle,Theme.Bg,Theme.Text);
   }catch{}
  }
  protected override void OnPaint(PaintEventArgs e){
   base.OnPaint(e);
   if(!WindowsCapabilities.SupportsDwmBorderColor){
    using var pen=new Pen(Theme.Line,1f);
    e.Graphics.DrawRectangle(pen,0,0,ClientSize.Width-1,ClientSize.Height-1);
   }
  }
  void PublishFirstFrame(){
   firstFramePublished=true;
   if(!firstFrameCloaked||!IsHandleCreated)return;
   var hwnd=Handle;
   try{
    RedrawWindow(hwnd,IntPtr.Zero,IntPtr.Zero,RedrawFirstFrame);
    DwmFlush();
   }finally{
    int off=0;
    int result=DwmSetWindowAttribute(hwnd,DwmCloak,ref off,4);
    firstFrameCloaked=false;
    if(result==0&&Visible&&!ShowWithoutActivation)Activate();
   }
  }
  bool PatchWriteBusy=>patchBusyKind==PatchBusyKind.Applying||patchBusyKind==PatchBusyKind.Restoring;
  bool PatchReadBusy=>patchBusyKind==PatchBusyKind.Scanning||patchBusyKind==PatchBusyKind.DryRun;
  internal bool AbortedBusyOnClose{get;private set;}
  void OnFormClosing(object s,FormClosingEventArgs e){
   SaveWindowPosition();
   if(PatchWriteBusy&&windowSession.Interactive&&e.CloseReason==CloseReason.UserClosing){
    e.Cancel=true;exiting=false;
    MessageBox.Show(this,L.T("Идёт запись или восстановление файла патча. Дождитесь завершения операции, чтобы избежать повреждения файла."),Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);
    return;
   }
   if(windowSession.Interactive&&!exiting&&e.CloseReason==CloseReason.UserClosing&&settings.CloseToTray&&tray!=null){
    e.Cancel=true;Hide();
    if(!settings.TrayHintShown){settings.TrayHintShown=true;SaveSettings();try{tray.ShowBalloonTip(3000,"Claude DNS",L.T("Программа осталась в трее. Выход — в меню значка."),ToolTipIcon.Info);}catch{}}
    return;
   }
   // Windows shutdown or log-off is never held by a dialog: the operation is cancelled and its journal is recovered on the next start.
   if(busy||benchRunning){if(windowSession.Interactive&&e.CloseReason==CloseReason.UserClosing&&MessageBox.Show(this,L.T("Операция ещё идёт. Прервать её и закрыть программу?"),Text,MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes){e.Cancel=true;exiting=false;return;}if(busy)AbortedBusyOnClose=true;reportCts?.Cancel();currentCts?.Cancel();benchCts?.Cancel();}
   if(PatchWriteBusy)AbortedBusyOnClose=true;
   if(PatchReadBusy)patchCts?.Cancel();
  }
  void OnUserPreferenceChanged(object s,Microsoft.Win32.UserPreferenceChangedEventArgs e){
   Motion.RefreshFromSystem(windowSession.Interactive);
   try{if(IsHandleCreated&&!IsDisposed)BeginInvoke(new Action(()=>{if(!IsDisposed){UpdateButtons();Invalidate(true);}}));}catch{}
  }
  protected override void Dispose(bool disposing){
   if(disposing){
    try{Microsoft.Win32.SystemEvents.UserPreferenceChanged-=OnUserPreferenceChanged;}catch{}
    try{currentCts?.Cancel();currentCts?.Dispose();}catch(ObjectDisposedException){}
    try{benchCts?.Cancel();benchCts?.Dispose();}catch(ObjectDisposedException){}
    try{patchCts?.Cancel();patchCts?.Dispose();}catch(ObjectDisposedException){}
    try{updateCts?.Cancel();updateCts?.Dispose();}catch(ObjectDisposedException){}
    try{lifeCts.Cancel();lifeCts.Dispose();}catch(ObjectDisposedException){}
    showRegistration?.Unregister(null);showRegistration=null;StopHealth();assistedBackend?.Dispose();
    currentCts=null;benchCts=null;patchCts=null;updateCts=null;startupTimer?.Stop();startupTimer?.Dispose();startupTimer=null;benchTimer.Dispose();pingTimer?.Dispose();if(tray!=null){tray.Visible=false;var tm=tray.ContextMenuStrip;tray.ContextMenuStrip=null;tm?.Font?.Dispose();tm?.Dispose();tray.Dispose();}
    serviceBrowserIcon?.Dispose();serviceBrowserIcon=null;scopeSel.BrowserIcon=null;
    Icon=null;iconOn?.Dispose();iconOff?.Dispose();iconOn=iconOff=null;trayOn?.Dispose();trayOff?.Dispose();foreach(var dot in trayDots.Values)dot.Dispose();trayDots.Clear();
   }
   base.Dispose(disposing);
   if(disposing){serviceFonts?.Dispose();serviceFonts=null;}
  }
  Control overlayFocusOrigin;
  bool AnyOverlayVisible=>(detailsPanel?.Visible==true)||(logsPanel?.Visible==true)||(diagnosticPanel?.Visible==true)||(browserPanel?.Visible==true);
  bool IsOverlayControl(Control c){
   for(var cur=c;cur!=null;cur=cur.Parent){
    if(cur==detailsPanel||cur==logsPanel||cur==diagnosticPanel||cur==browserPanel)return true;
   }
   return false;
  }
  void EnterOverlayFocus(Control initialFocus){
   if(overlayFocusOrigin==null&&ActiveControl!=null&&!IsOverlayControl(ActiveControl))overlayFocusOrigin=ActiveControl;
   if(pages!=null)foreach(var p in pages)if(p!=null)p.Enabled=false;
   if(initialFocus!=null&&initialFocus.CanFocus)initialFocus.Focus();
  }
  void LeaveOverlayFocus(){
   if(AnyOverlayVisible)return;
   if(pages!=null)foreach(var p in pages)if(p!=null)p.Enabled=true;
   var target=overlayFocusOrigin;overlayFocusOrigin=null;
   if(target!=null&&!target.IsDisposed&&target.Visible&&target.Enabled&&target.CanFocus)target.Focus();
  }
  protected override bool ProcessCmdKey(ref Message msg,Keys keyData){
   if(keyData==Keys.Escape&&diagnosticPanel!=null&&diagnosticPanel.Visible){doctorCts?.Cancel();diagnosticPanel.Visible=false;LeaveOverlayFocus();return true;}
   if(keyData==Keys.Escape&&logsPanel!=null&&logsPanel.Visible){logsPanel.Visible=false;LeaveOverlayFocus();return true;}
   if(keyData==Keys.Escape&&browserPanel!=null&&browserPanel.Visible){CloseBrowserPanel(false);return true;}
   if(keyData==Keys.Escape&&detailsPanel!=null&&detailsPanel.Visible){detailsPanel.Visible=false;LeaveOverlayFocus();return true;}
   if(keyData==Keys.Escape&&doctorRunning){doctorCts?.Cancel();return true;}
   if(keyData==Keys.Escape&&busy){reportCts?.Cancel();currentCts?.Cancel();return true;}
   if(keyData==Keys.Escape&&PatchReadBusy){patchCts?.Cancel();return true;}
   if(keyData==Keys.Escape&&PatchWriteBusy)return true;
   if(keyData==Keys.F6){var _=DoctorAsync();return true;}
   if(keyData==Keys.F5&&!busy){var _=RefreshStatus();return true;}
   if((keyData&Keys.Control)==Keys.Control){int n=(int)(keyData&Keys.KeyCode)-(int)Keys.D1;if(n>=0&&n<NavBar.Count&&(keyData&~Keys.KeyCode)==Keys.Control){nav.Selected=n;return true;}}
   return base.ProcessCmdKey(ref msg,keyData);
  }
  void SaveWindowPosition(){
   if(!windowSession.Interactive||WindowState!=FormWindowState.Normal||!Visible)return;
   if(settings.WinX!=Left||settings.WinY!=Top){settings.WinX=Left;settings.WinY=Top;SaveSettings();}
  }
  internal static bool TitleBarOnScreen(Rectangle r,Rectangle[] screens)=>screens.Any(s=>s.Contains(new Point(r.Left+40,r.Top+10))&&s.Contains(new Point(r.Right-40,r.Top+10)));
  void RestoreWindowPosition(){
   if(settings.WinX==int.MinValue)return;
   var r=new Rectangle(settings.WinX,settings.WinY,Width,Height);
   if(!TitleBarOnScreen(r,Screen.AllScreens.Select(s=>s.WorkingArea).ToArray()))return;
   StartPosition=FormStartPosition.Manual;Location=r.Location;
  }
  internal Icon TrayIconFor(bool active,TrayState state){
   var key=(active,state);
   if(!trayDots.TryGetValue(key,out var icon)){icon=TrayColor.Compose(active?iconOn:iconOff,state,SystemInformation.SmallIconSize.Width);trayDots[key]=icon;}
   return icon;
  }
 }
}
