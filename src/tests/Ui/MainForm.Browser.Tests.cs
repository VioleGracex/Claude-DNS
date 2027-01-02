using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 public sealed partial class MainForm {
  FakeBrowserUiServices BrowserTestServices=>browserUi as FakeBrowserUiServices??throw new InvalidOperationException("Browser test services require a smoke form");
  [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
  internal IBrowserEnv BrowserEnv{get=>BrowserTestServices.BrowserEnvironment;set=>BrowserTestServices.BrowserEnvironment=value;}
  [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
  internal Action<BrowserInfo> BrowserLauncher{get=>BrowserTestServices.Launcher;set=>BrowserTestServices.Launcher=value;}
  [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
  internal Func<bool> BrowserElevated{get=>BrowserTestServices.Elevated;set=>BrowserTestServices.Elevated=value;}
  [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
  internal Func<string,Bitmap> IconSource{get=>BrowserTestServices.Icons;set=>BrowserTestServices.Icons=value;}
  [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
  internal Action<string> BrowserClipboard{get=>BrowserTestServices.Clipboard;set=>BrowserTestServices.Clipboard=value;}
  // Smoke renders and self-tests read these invented browsers, never this computer: Chrome with its own secure DNS (yellow), Edge with none (green),
  // Firefox with nothing to go by (grey), Brave that never ran (grey).
  internal static MemoryBrowserEnv SmokeBrowsers() {
   var e=new MemoryBrowserEnv();
   void Install(string exe,string path)=>e.AddFile(path).SetReg(true,@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\"+exe,null,path);
   Install("chrome.exe",@"C:\Program Files\Google\Chrome\Application\chrome.exe");
   Install("msedge.exe",@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe");
   Install("firefox.exe",@"C:\Program Files\Mozilla Firefox\firefox.exe");
   Install("brave.exe",@"C:\Program Files\BraveSoftware\Brave-Browser\Application\brave.exe");
   e.SetText(e.LocalAppData+@"\Google\Chrome\User Data\Local State","{\"dns_over_https\":{\"mode\":\"secure\",\"templates\":\"https://dns.example/dns-query\"}}");
   e.SetText(e.LocalAppData+@"\Microsoft\Edge\User Data\Local State","{\"browser\":{}}");
   e.SetText(e.AppData+@"\Mozilla\Firefox\profiles.ini","[Profile0]\nName=default\nIsRelative=1\nPath=Profiles/abc.default\nDefault=1\n");
   e.SetText(e.AppData+@"\Mozilla\Firefox\Profiles\abc.default\prefs.js","user_pref(\"browser.startup.homepage\", \"about:home\");\n");
   return e;
  }
  // Smoke only: the browser panel, optionally with a browser chosen, drawn after the invented browsers are read.
  internal void SmokeBrowserPanel(string id,bool forScope) {
   known=true;detailsPanel.Visible=false;nav.Selected=TabBridge;ShowBrowserPanel(forScope);PumpBrowser();
   if(id!=null){SelectBrowserForTest(id);PumpBrowser();}
   PumpBrowserMessages();
  }
  void PumpBrowser(){
   var sw=Stopwatch.StartNew();
   while(!browserWork.IsCompleted&&sw.ElapsedMilliseconds<5000){PumpBrowserMessages();System.Threading.Thread.Sleep(5);}
   if(!browserWork.IsCompleted)throw new TimeoutException("Browser smoke work did not finish within five seconds");
   browserWork.GetAwaiter().GetResult();
   PumpBrowserMessages();
  }
  // Smoke only: DoEvents can block inside WinForms GetMessage after its PeekMessage check.
  // Remove messages nonblocking and bound each slice so the task deadline remains effective.
  [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
  struct BrowserSmokeMessage {public IntPtr Window;public uint Id;public UIntPtr WParam;public IntPtr LParam;public uint Time;public int X,Y;public uint Private;}
  [System.Runtime.InteropServices.DllImport("user32.dll",EntryPoint="PeekMessageW")]
  static extern bool PeekBrowserSmokeMessage(out BrowserSmokeMessage message,IntPtr window,uint min,uint max,uint remove);
  [System.Runtime.InteropServices.DllImport("user32.dll",EntryPoint="TranslateMessage")]
  static extern bool TranslateBrowserSmokeMessage(ref BrowserSmokeMessage message);
  [System.Runtime.InteropServices.DllImport("user32.dll",EntryPoint="DispatchMessageW")]
  static extern IntPtr DispatchBrowserSmokeMessage(ref BrowserSmokeMessage message);
  [System.Runtime.InteropServices.DllImport("user32.dll",EntryPoint="PostQuitMessage")]
  static extern void PostBrowserSmokeQuit(int code);
  internal static void PumpBrowserMessages(){
   var sw=Stopwatch.StartNew();
   for(int count=0;count<128&&sw.ElapsedMilliseconds<10;count++){
    if(!PeekBrowserSmokeMessage(out var message,IntPtr.Zero,0,0,1))return;
    if(message.Id==0x0012){PostBrowserSmokeQuit(unchecked((int)message.WParam.ToUInt64()));throw new InvalidOperationException("Browser smoke received WM_QUIT");}
    TranslateBrowserSmokeMessage(ref message);DispatchBrowserSmokeMessage(ref message);
   }
  }

  // seams for the self-test and the smoke renders
  internal bool BrowserPanelVisible=>browserPanel.Visible;
  internal Bitmap[] BrowserListIcons=>browserList.Items.Select(i=>i.Icon).Where(b=>b!=null).ToArray();
  internal int BrowserPanelHeight=>browserPanel.Height;
  internal int BrowserContentHeight=>Math.Max(browserPanel.ClientSize.Height,browserPanel.AutoScrollMinSize.Height);
  internal bool BrowserFooterReachableForTest(){browserPanel.ScrollControlIntoView(browserContinue);Application.DoEvents();var r=browserPanel.RectangleToClient(browserContinue.RectangleToScreen(browserContinue.ClientRectangle));bool fits=r.Top>=0&&r.Bottom<=browserPanel.ClientSize.Height;browserPanel.AutoScrollPosition=Point.Empty;return fits;}
  internal Rectangle[] BrowserLayout()=>new[]{browserList.Bounds,verdictLine.Bounds,browserOpen.Bounds,browserRecheck.Bounds,browserContinue.Bounds,browserBack.Bounds,browserTitle.Bounds,browserNote.Bounds};
  internal Task BrowserWork=>browserWork;
  internal string[] BrowserNames=>browserList.Items.Select(i=>i.Name).ToArray();
  internal string BrowserHeadline=>verdictLine.Headline;
  internal Color BrowserTone=>verdictLine.Tone;
  internal Control VerdictControl=>verdictLine;
  internal bool BrowserOpenVisible=>browserOpen.Visible;
  internal bool BrowserContinueEnabled=>browserContinue.Enabled;
  internal bool BrowserBackVisible=>browserBack.Visible&&browserBack.Parent==browserPanel;
  internal string BrowserBackText=>browserBack.Text;
  internal void BrowserBackForTest()=>browserBack.PerformClickForTest();
  internal bool BrowserForScope=>browserForScope;
  internal string BrowserRowText=>browserRow.RightValue;
  internal string SettingsBrowser=>settings.Browser;
  internal void SelectBrowserForTest(string id){int i=browserList.Items.FindIndex(x=>x.Id==id);if(i>=0)browserList.ClickForTest(i);}
  internal void BrowserContinueForTest(){if(browserList.SelectedIndex>=0)CloseBrowserPanel(true);}
  internal void BrowserCancelForTest()=>CloseBrowserPanel(false);   // the same as Esc
  internal void OpenBrowserSettingsForTest()=>OpenBrowserSettings();
  internal void ShowBrowserPanelForTest(bool forScope)=>ShowBrowserPanel(forScope);
  internal void ClickBrowserRowForTest()=>browserRow.ClickForTest();
  internal IEnumerable<Control> BrowserPanelControls{get{var s=new Stack<Control>();s.Push(browserPanel);while(s.Count>0){var c=s.Pop();yield return c;foreach(Control ch in c.Controls)s.Push(ch);}}}
 }
}
