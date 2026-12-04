using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 // UI tests: autostart, immediate scope changes, profile latency,
 // the browser screen (order, one-sentence verdict, «Назад»), the language switched without a restart, the symmetric highlight of the tab bar.
 public static partial class OfflineTests {
  static bool PumpUntil(Func<bool> done,int maxMs=5000){var sw=Stopwatch.StartNew();while(!done()&&sw.ElapsedMilliseconds<maxMs){Application.DoEvents();System.Threading.Thread.Sleep(5);}Application.DoEvents();return done();}
  static bool IsPill(Bitmap b,int x,int y){var c=b.GetPixel(x,y);return Math.Abs(c.R-Theme.NavSel.R)+Math.Abs(c.G-Theme.NavSel.G)+Math.Abs(c.B-Theme.NavSel.B)<=6;}

  static void RunUiV4Tests() {
   RunVisualBrandTests();RunCompactDesignTests();
   RunS11Tests();RunV4NavTests();RunV4ControlTests();RunV4ScaleTests();RunV4AutostartUiTests();RunV4SettingsAndLogsTests();RunV4ProfileChoiceTests();RunV4ScopeTests();RunV4LanguageTests();RunV4BrowserOrderTests();RunV4ReviewTests();RunUpdateCheckerTests();
  }

  // The selected navigation sector meets the panel edges. Validate actual pixels,
  // including first/last sectors, fractional DPI and both label sets.
  static void RunV4NavTests() {
   bool en0=L.En;var bad=new List<string>();int shots=0;
   try {
    foreach(bool en in new[]{false,true}){
     L.En=en;
     foreach(float k in new[]{1f,1.25f,1.5f,1.75f,2f}){
      int w=(int)Math.Round(376*k),h=(int)Math.Round(54*k);
      for(int sel=0;sel<NavBar.Count;sel++){
       using(var bmp=new Bitmap(w,h)){
        bmp.SetResolution(96*k,96*k);
        using var g=Graphics.FromImage(bmp);g.Clear(Theme.Bg);
        NavBar.Paint(g,w,h,k,sel);shots++;
        var sector=NavBar.Pill(sel,w,h,k,NavBar.Count);
        string who=(en?"en ":"ru ")+(int)(k*96)+"dpi tab"+sel;
        if(sector.Top!=0||sector.Bottom!=h)bad.Add(who+" detached selection");
        int inset=Math.Max(1,(int)Math.Floor(2*k));
        if(IsPill(bmp,sector.Left+inset,h/2)||IsPill(bmp,sector.Right-1-inset,h/2)||IsPill(bmp,sector.Left+sector.Width/2,h-inset))bad.Add(who+" selection pill missing 4*k inset");
        int innerY=h-(int)Math.Ceiling(6*k),innerLeft=sector.Left+(int)Math.Ceiling(6*k),innerRight=sector.Right-1-(int)Math.Ceiling(6*k);
        if(!IsPill(bmp,innerLeft,h/2)||!IsPill(bmp,innerRight,h/2)||!IsPill(bmp,sector.Left+sector.Width/2,innerY))bad.Add(who+" rounded selection pill not filled inside inset");
        if(IsPill(bmp,(int)Math.Round(sector.Left+4*k),(int)Math.Round(4*k)))bad.Add(who+" selection pill top-left corner is square instead of rounded");
        var barPx=bmp.GetPixel(sector.Left+sector.Width/2,(int)Math.Floor(5*k));
        if(Math.Abs(barPx.R-Theme.Accent.R)+Math.Abs(barPx.G-Theme.Accent.G)+Math.Abs(barPx.B-Theme.Accent.B)>20)bad.Add(who+" missing 2*k Theme.Accent top bar inside pill");
        if(bmp.GetPixel(sector.Left+sector.Width/2,0).ToArgb()==Theme.AccentHover.ToArgb())bad.Add(who+" hard accent line at y=0");
        for(int i=0;i<NavBar.Count;i++)if(i!=sel){
         var other=NavBar.Pill(i,w,h,k,NavBar.Count);
         if(IsPill(bmp,other.Left+other.Width/2,innerY))bad.Add(who+" selection leaks into another sector");
        }
        for(int part=0;part<2;part++){
         int minX=w,maxX=-1;
         int top=part==0?(int)Math.Ceiling(7*k):h/2+(int)(2*k),bottom=part==0?h/2+(int)(1*k):h-(int)(6*k);
         for(int y=top;y<bottom;y++)for(int x=sector.Left+1;x<sector.Right-1;x++){
          var px=bmp.GetPixel(x,y);
          if(Math.Max(px.R,Math.Max(px.G,px.B))>120){minX=Math.Min(minX,x);maxX=Math.Max(maxX,x);}
         }
         if(maxX<0)bad.Add(who+" missing "+(part==0?"icon":"label"));
         else if(Math.Abs((minX+maxX+1)/2.0-(sector.Left+sector.Right)/2.0)>2+ k)bad.Add(who+" content off centre");
        }
       }
      }
      var first=NavBar.Pill(0,w,h,k,NavBar.Count);var last=NavBar.Pill(NavBar.Count-1,w,h,k,NavBar.Count);
      if(first.Left!=0||last.Right!=w)bad.Add("navigation does not meet outer edges");
      for(int i=1;i<NavBar.Count;i++)if(NavBar.Pill(i-1,w,h,k,NavBar.Count).Right!=NavBar.Pill(i,w,h,k,NavBar.Count).Left)bad.Add("gap between sectors");
     }
    }
    Check(bad.Count==0,"tab bar: rounded inset selection pill, top accent bar, centred icons and labels, no gaps or leakage — "+shots+" renders"+(bad.Count==0?"":" — "+string.Join("; ",bad.Take(8))));
    using(var nav=new NavBar()){
     int changes=0;nav.SelectedChanged+=(_,__)=>changes++;
     nav.Selected=-1;nav.Selected=NavBar.Count;Check(nav.Selected==0&&changes==0,"tab bar: invalid selection preserves the current page");
     nav.Selected=4;nav.Selected=4;Check(nav.Selected==4&&changes==1&&nav.AccessibleName==L.T(NavBar.Labels[4]),"tab bar: one change event and accessible name for the selected page");
    }
    using(var form=new MainForm(true)){
     form.Show();Application.DoEvents();var nav=form.NavControl;
     Check(nav.Bottom==form.ClientSize.Height&&nav.Left==0&&nav.Width==form.ClientSize.Width,"tab bar: initial panel meets the client bottom and both sides");
     var fixedSize=form.NativeClientSizeForTest;form.ClientSize=new Size(form.ClientSize.Width+160,form.ClientSize.Height+300);Application.DoEvents();
     Check(form.NativeClientSizeForTest==fixedSize&&form.FixedWindowForTest&&nav.Bottom==fixedSize.Height,"compact: attempted resizing preserves the native fixed canvas and bottom navigation");
     form.Close();
    }
   }finally{L.En=en0;}
  }

  // the controls of this pass: levels while busy, the field with its ping
  static void RunV4ControlTests() {
   using(var seg=new ServicePicker{Bounds=new Rectangle(0,0,320,68),Items=new[]{"A","B","C","D","E"}}) {
    seg.SetOn(true,false,false,false,false);int changes=0;seg.SelectionChanged+=(_,__)=>changes++;
    using(var calm=new Bitmap(320,68))using(var busy=new Bitmap(320,68)) {
     seg.DrawToBitmap(calm,new Rectangle(0,0,320,68));
     seg.Busy=true;seg.DrawToBitmap(busy,new Rectangle(0,0,320,68));
     int diff=0;for(int y=4;y<64;y++)for(int x=8;x<200;x++){var p=calm.GetPixel(x,y);var q=busy.GetPixel(x,y);if(Math.Abs(p.R-q.R)+Math.Abs(p.G-q.G)+Math.Abs(p.B-q.B)>12)diff++;}
     Check(diff>200,"levels: while a choice is being applied the highlight looks different (busy tone), so the control does not look idle or greyed out ("+diff+" px)");
    }
    seg.ClickForTest(1);Check(changes==0&&!seg.IsOn(1),"levels: while busy a click changes nothing");
    seg.Busy=false;seg.ClickForTest(1);seg.ClickForTest(3);Check(changes==2&&seg.IsOn(1)&&seg.IsOn(3),"levels: once the work is done clicks toggle top and bottom row services");
   }
   // the profile field: the name on the left, the ping (dot and words) before the chevron; a long name gives way, the ping never does
   float sysK;using(var probe=new Panel())sysK=probe.DeviceDpi/96f;   // a control paints at the scale of the screen it is on
   foreach(float k in new[]{sysK}) {
    int w=(int)Math.Round(332*k),h=(int)Math.Round(38*k);
    using(var host=new Panel{BackColor=Theme.Bg,Bounds=new Rectangle(0,0,w,h)})using(var ps=new PillSelect{Bounds=new Rectangle(0,0,w,h),Font=Theme.F(9.5f)}) {
     host.Controls.Add(ps);
     ps.Items.Add("dns.a-very-long-provider-name.example · P9  ·  эксп.");ps.SetSelectedSilently(0);
     Color dot=Theme.Green;string text="123 мс";ps.Detail=i=>(text,dot);
     using(var bmp=new Bitmap(w,h)) {
      host.DrawToBitmap(bmp,new Rectangle(0,0,w,h));
      int dotMin=int.MaxValue,dotMax=-1;for(int y=0;y<h;y++)for(int x=0;x<w;x++){var p=bmp.GetPixel(x,y);if(Math.Abs(p.R-dot.R)+Math.Abs(p.G-dot.G)+Math.Abs(p.B-dot.B)<40){dotMin=Math.Min(dotMin,x);dotMax=Math.Max(dotMax,x);}}
      int nameMax=-1,detailMin=int.MaxValue,detailMax=-1;for(int y=0;y<h;y++)for(int x=0;x<w;x++){var p=bmp.GetPixel(x,y);if(Math.Min(p.R,Math.Min(p.G,p.B))>=170){if(dotMax>=0&&x<dotMin)nameMax=Math.Max(nameMax,x);else if(dotMax>=0&&x>dotMax){detailMin=Math.Min(detailMin,x);detailMax=Math.Max(detailMax,x);}}}
      Check(dotMax>=0&&dotMin>w*.55&&dotMax<w-30*k&&nameMax>0&&nameMax<=dotMin-3*k&&detailMin>dotMax&&detailMax<w-30*k,"profile field "+(int)(k*96)+"%: the green dot and «123 мс» sit before the chevron and the long name stops short of them (name ends "+nameMax+", dot "+dotMin+"–"+dotMax+", words "+detailMin+"–"+detailMax+" of "+w+")");
      text="";ps.Invalidate();host.DrawToBitmap(bmp,new Rectangle(0,0,w,h));
      bool anyDot=false;for(int y=0;y<h&&!anyDot;y++)for(int x=0;x<w;x++){var p=bmp.GetPixel(x,y);if(Math.Abs(p.R-dot.R)+Math.Abs(p.G-dot.G)+Math.Abs(p.B-dot.B)<40){anyDot=true;break;}}
      Check(!anyDot,"profile field: no ping known -> no dot and no «—» in the field itself");
     }
    }
   }
   // a row of the list: a known ping has its dot and words, an unknown one is «—» without a dot
   using(var bmp=new Bitmap(120,30))using(var g=Graphics.FromImage(bmp))using(var f=Theme.F(9.5f)) {
    g.Clear(Theme.Card);PillSelect.PaintDetail(g,f,("",Color.Empty),new Rectangle(0,0,120,30),1f,true);
    int ink=0,green=0;for(int y=0;y<30;y++)for(int x=0;x<120;x++){var p=bmp.GetPixel(x,y);if((p.R+p.G+p.B)/3>70)ink++;if(Math.Abs(p.R-Theme.Green.R)+Math.Abs(p.G-Theme.Green.G)+Math.Abs(p.B-Theme.Green.B)<40)green++;}
    Check(ink>5&&green==0,"profile list: a row whose ping is not known shows «—» and no dot");
    g.Clear(Theme.Card);PillSelect.PaintDetail(g,f,("42 мс",Theme.Green),new Rectangle(0,0,120,30),1f,true);
    green=0;for(int y=0;y<30;y++)for(int x=0;x<120;x++){var p=bmp.GetPixel(x,y);if(Math.Abs(p.R-Theme.Green.R)+Math.Abs(p.G-Theme.Green.G)+Math.Abs(p.B-Theme.Green.B)<40)green++;}
    Check(green>=20,"profile list: a row with a known ping shows its dot");
   }
  }

  // 3. the dense block under the logo at the scale of this screen (the other scales: a fresh process per scale, --ui-smoke --dpi N, see verify.ps1)
  static void RunV4ScaleTests() {
   bool en0=L.En;var bad=new List<string>();
   try {
    foreach(bool en in new[]{false,true}){
     L.En=en;
     using(var form=new MainForm(true)) {
      form.Show();Application.DoEvents();
      foreach(var p in form.ScaleProblems())bad.Add((en?"en ":"ru ")+p);
      form.Close();
     }
    }
   } finally { L.En=en0; }
   Check(bad.Count==0,"main block: at this screen's scale, in both languages, the button, the profile field and the levels keep equal gaps, equal fields and equal margins, nothing overlaps, everything stays on the page"+(bad.Count==0?"":" — "+string.Join("; ",bad.Take(6))));
  }

  // T4 A04: inspecting, clicking, focusing, or sorting benchmark rows never mutates settings or active DNS; explicit button selects (idle) or applies (active).
  static void RunV4ProfileChoiceTests() {
   using var form=new MainForm(true);
   form.Show();Application.DoEvents();
   int applied=0;form.ApplyProfileHook=()=>{applied++;return Task.CompletedTask;};
   var ids=ProfileCatalog.BuiltIn.Profiles.Select(p=>p.Id).ToArray();
   form.SmokeState("idle");form.SelectTab(1);Application.DoEvents();string first=form.CurrentProfileId,other=ids.First(x=>x!=first);
   // Inspecting/clicking/sorting in idle must NOT change CurrentProfileId or mutate
   form.ClickBenchRowForTest(other);
   form.BenchForTest.SortColumn(2);
   Check(form.CurrentProfileId==first&&applied==0&&form.BenchApplyEnabledForTest&&form.BenchApplyTextForTest==L.T("Выбрать профиль"),"T4 A04 idle: clicking/sorting bench row only inspects and enables «Выбрать профиль» without mutating");
   // Explicit click on «Выбрать профиль» in idle selects the profile without mutating DNS
   form.ApplyInspectedBenchRowForTest();
   Check(form.CurrentProfileId==other&&form.BenchRowSelected(other)&&applied==0,"T4 A04 idle: explicit Select profile changes CurrentProfileId without mutating");
   // Inspecting/clicking in active bridge must NOT mutate DNS
   form.SmokeState("active");form.SelectTab(1);Application.DoEvents();
   Check(form.ProfileSelectEnabled,"profile choice: the profile list stays open while the bridge is connected");
   string third=ids.First(x=>x!=other);
   form.ClickBenchRowForTest(third);
   Check(form.CurrentProfileId==other&&applied==0&&form.BenchApplyEnabledForTest&&form.BenchApplyTextForTest==L.T("Применить профиль"),"T4 A04 active: clicking bench row never mutates and enables «Применить профиль»");
   // Explicit click on «Применить профиль» applies to active bridge
   form.ApplyInspectedBenchRowForTest();
   Check(form.CurrentProfileId==third&&applied==1,"T4 A04 active: explicit Apply profile applies to connected bridge");
   form.ClickBenchRowForTest(third);form.ApplyInspectedBenchRowForTest();
   Check(applied==1&&!form.BenchApplyEnabledForTest,"T4 A04 active: current profile cannot be re-applied redundantly");
   // Failed/cancelled apply via explicit button still reverts selection and persisted setting
   form.SmokeState("active");form.SelectTab(1);Application.DoEvents();
   string activeId=form.CurrentProfileId,targetId=ids.First(x=>x!=activeId);
   int calls=0;bool done=false;
   form.MutateHook=(a,r)=>{calls++;form.ShowFailureForTest("UAC_CANCELLED");done=true;return Task.CompletedTask;};
   form.ApplyProfileHook=()=>form.MutationEntryForTest("enable");
   form.ClickBenchRowForTest(targetId);
   Check(calls==0&&form.CurrentProfileId==activeId,"T4 A04 active: inspecting target row before Apply triggers zero mutations");
   form.ApplyInspectedBenchRowForTest();
   var stField=typeof(MainForm).GetField("settings",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
   var stVal=(AppSettings)stField.GetValue(form);
   Check(PumpUntil(()=>done,2000)&&calls==1&&form.BridgeActive&&form.CurrentProfileId==activeId&&form.BenchRowSelected(activeId)&&stVal.Profile==activeId,"profile choice: failed or cancelled switch on active bridge reverts profile selection and persisted setting");
  }

  // 1. autostart in the window
  static void RunV4AutostartUiTests() {
   const string isoKey=@"Software\AgDnsTest\RunUi";string realKey=AutostartHelper.KeyName;
   Microsoft.Win32.Registry.CurrentUser.CreateSubKey(isoKey).Dispose();AutostartHelper.KeyName=isoKey;
   string dir=Path.Combine(Path.GetTempPath(),"agdns-asui-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
   bool en0=L.En;
   try {
    string self=Environment.ProcessPath;string other=Path.Combine(dir,"AntigravityGeminiDns.exe");File.Copy(self,other,true);File.SetAttributes(other,FileAttributes.Normal); // seed copy is ReadOnly; the disposable copy must be writable so the product delete path is exercised (R-E read-only fixture note)
    string foreign=Path.Combine(dir,"foreign","PING.EXE");Directory.CreateDirectory(Path.GetDirectoryName(foreign));File.Copy(Environment.SystemDirectory+@"\PING.EXE",foreign,true);
    AutostartHelper.SetEnabled(true,other);
    using(var form=new MainForm(true)) {
     form.Show();Application.DoEvents();form.SelectTab(3);Application.DoEvents();
     Check(!form.AutostartOn&&form.AutostartSubtitle=="Требуется восстановление"&&!form.PreviousCopyVisible&&AutostartHelper.SamePath(AutostartHelper.CurrentTarget(),other),"autostart window: an entry that names another copy shows the switch off and says repair required; the non-interactive window changed nothing");
     form.ToggleAutostartForTest(true);
     Check(form.AutostartOn&&AutostartHelper.IsEnabled(self)&&form.AutostartSubtitle==""&&!form.PreviousCopyVisible,"autostart window: turning it on moves the entry to this exe cleanly without permanent previous-copy row");
     form.ToggleAutostartForTest(false);
     Check(!form.AutostartOn&&AutostartHelper.CurrentTarget()==null,"autostart window: turning it off removes the entry");
     form.ToggleAutostartForTest(true);
     Check(form.AutostartOn&&AutostartHelper.IsEnabled(self)&&!form.PreviousCopyVisible,"autostart window: turning it on with no entry names this exe");
     // «Файл автозапуска»: the chosen exe goes into the entry, the switch stays on, and a later off/on keeps the chosen file
     form.AutostartFilePicker=()=>foreign;form.ChooseAutostartFileForTest();
     Check(form.AutostartOn&&AutostartHelper.SamePath(AutostartHelper.CurrentTarget(),foreign)&&form.AutostartSubtitle=="","autostart file: a chosen exe is what autostart runs, the switch shows it on");
     form.ToggleAutostartForTest(false);form.ToggleAutostartForTest(true);
     Check(AutostartHelper.SamePath(AutostartHelper.CurrentTarget(),foreign),"autostart file: switching off and on keeps the chosen file");
     form.AutostartFilePicker=()=>self;form.ChooseAutostartFileForTest();
     Check(form.AutostartOn&&AutostartHelper.IsEnabled(self),"autostart file: choosing this copy again points the entry back here");
    }
    AutostartHelper.SetEnabled(false);
    AutostartHelper.SetEnabled(true,other);
    Check(AutostartHelper.RebindOwnCopy(self)&&AutostartHelper.IsEnabled(self),"autostart migration: RebindOwnCopy silently migrates AGDNS copy to current exe");
    AutostartHelper.SetEnabled(false);
   } finally { L.En=en0;AutostartHelper.KeyName=realKey;try{Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\AgDnsTest",false);}catch{}try{Directory.Delete(dir,true);}catch{} }
  }

  static void RunV4SettingsAndLogsTests() {
   bool en0=L.En;
   string tmpPrev=Path.Combine(Path.GetTempPath(),"agdns-prev-layout-"+Guid.NewGuid().ToString("N")+".exe");
   File.WriteAllText(tmpPrev,"stub");
   try {
    var bad=new List<string>();
    foreach(bool en in new[]{false,true}){
     L.En=en;
     using(var form=new MainForm(true)){
      form.Show();Application.DoEvents();form.ApplyLanguage(en);
      foreach(int dpi in new[]{96,120,144,192}){
       UiSurfaceCheck.ChangeDpi(form,dpi);Application.DoEvents();
       form.SelectTab(3);Application.DoEvents();
       foreach(var p in form.SettingsLayoutProblemsForTest())bad.Add((en?"en ":"ru ")+dpi+": "+p);
       form.SetPreviousCopyForTest(tmpPrev);
       form.ApplyElevatedInfo(new ElevatedStartupInfo(ElevatedStartupState.Stale,null,"FAKE"));
       Application.DoEvents();
       foreach(var p in form.SettingsLayoutProblemsForTest())bad.Add((en?"en ":"ru ")+dpi+"+prev+stale: "+p);
       form.SetPreviousCopyForTest("");
       form.ApplyElevatedInfo(new ElevatedStartupInfo(ElevatedStartupState.Off,null,"FAKE"));
       foreach(var p in form.LogsLayoutProblemsForTest())bad.Add((en?"en ":"ru ")+dpi+" logs: "+p);
      }
      form.FitWorkAreaForTest(new Rectangle(0,0,640,480));Application.DoEvents();
      form.SelectTab(3);Application.DoEvents();
      foreach(var p in form.SettingsLayoutProblemsForTest())bad.Add((en?"en ":"ru ")+"640x480: "+p);
      foreach(var p in form.LogsLayoutProblemsForTest())bad.Add((en?"en ":"ru ")+"640x480 logs: "+p);
     }
    }
    Check(bad.Count==0,"settings & logs layout: zero horizontal scroll, zero clipped/overflowing controls across 96-192 DPI and 640x480 in RU & EN"+(bad.Count==0?"":" — "+string.Join("; ",bad.Take(8))));
    // Verify settings bindings & persistence (without mutating host registry/autostart)
    L.En=false;
    using(var form=new MainForm(true)){
     form.Show();Application.DoEvents();form.SelectTab(3);Application.DoEvents();
     var bindErrs=form.VerifySettingsBindingsForTest();
     Check(bindErrs.Length==0,"settings bindings: CloseToTray, StartHidden, Notify, AutoFailover, AutoCheckUpdates, Language, and Browser persist in model"+(bindErrs.Length==0?"":" — "+string.Join("; ",bindErrs)));
    }
    // Verify Logs secret redaction
    string dirty="Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.secret123\nX-Api-Key: my-secret-key\nhttps://example.test/cb?access_token=tok999&api_key=k123&password=pw1\nhttps://dns.malw.link/dns-query";
    string clean=MainForm.RedactLogSecrets(dirty);
    Check(!clean.Contains("secret123")&&!clean.Contains("my-secret-key")&&!clean.Contains("tok999")&&!clean.Contains("k123")&&!clean.Contains("pw1")&&clean.Contains("https://dns.malw.link/dns-query"),"logs redaction: masks Bearer/Authorization/API keys/passwords while keeping provider URLs intact");
   } finally { L.En=en0; try{if(File.Exists(tmpPrev))File.Delete(tmpPrev);}catch{} }
  }

  // 2. non-disruptive service selection + explicit Apply on active bridge
  static void RunV4ScopeTests() {
   var cat=ProfileCatalog.BuiltIn;bool g0=Program.Gemini,g1=Program.Google;
   using(var form=new MainForm(true)) {
    form.Show();Application.DoEvents();
    try {
     string J(string[] targets)=>"{\"Phase\":\"Active\",\"Targets\":[\""+string.Join("\",\"",targets)+"\"]}";
     string core=J(cat.Targets),gem=J(cat.TargetsFor(true)),all=J(cat.TargetsForGoogle());string journal=core;form.JournalReader=()=>journal;
     int hooked=0;form.MutateHook=(a,r)=>{hooked++;return Task.CompletedTask;};
     // no bridge: remembered only, no operation, no busy state
     form.SmokeState("idle");form.SetScopeForTest(MainForm.BridgeScope.Core);form.ClickScopeForTest(MainForm.BridgeScope.CoreGemini);
     Check(hooked==0&&Program.Gemini&&!Program.Google&&form.ScopeSelected==MainForm.BridgeScope.CoreGemini&&!form.ScopeBusy&&!form.BrowserPanelVisible,"levels: with no bridge a click is only remembered for the next connect (no operation, no question)");
     // a working bridge: toggling NEVER disconnects or runs Mutate; it stages pending scope & "Применить к мосту" until clicked
     form.SmokeState("active");form.SetScopeForTest(MainForm.BridgeScope.Core);journal=core;hooked=0;
     form.MutateHook=(a,r)=>{hooked++;journal=gem;form.PresentForTest("{\"State\":\"DNS active\",\"Active\":true,\"JournalPhase\":\"Active\",\"Servers\":[],\"Template\":\"x\"}");return Task.CompletedTask;};
     form.ClickScopeForTest(MainForm.BridgeScope.CoreGemini);
     Application.DoEvents();
     Check(hooked==0&&form.BridgeActive&&!form.ScopeBusy&&!form.BrowserPanelVisible&&form.ScopeSelected==MainForm.BridgeScope.CoreGemini&&Program.Gemini&&!Program.Google,"levels: toggling a service on a working bridge never interrupts or disconnects it");
     Check(form.BridgeText=="Применить к мосту"&&form.BridgeFill==Theme.Accent&&form.ScopeControl.AccessibleDescription=="Изменения применятся после нажатия на мост","levels: pending scope turns main CTA to Primary «Применить к мосту» and updates scope caption");
     // toggling back to active scope cancels pending state
     form.ClickScopeForTest(MainForm.BridgeScope.Core);Application.DoEvents();
     Check(hooked==0&&form.BridgeText=="Отключить мост"&&form.BridgeFill==Theme.Red&&form.BridgeSubtle&&form.ScopeControl.AccessibleDescription=="DNS-мост включён (доступ не проверен)","levels: reverting selection clears pending state without mutating");
     // staging again and clicking the bridge button applies once
     form.ClickScopeForTest(MainForm.BridgeScope.CoreGemini);Application.DoEvents();
     form.MainButtons.First(b=>b.Visible).PerformClickForTest();
     bool done=PumpUntil(()=>hooked>=1&&!form.Busy,4000);
     Check(done&&hooked==1&&form.ScopeSelected==MainForm.BridgeScope.CoreGemini&&Program.Gemini&&!Program.Google,"levels: pressing «Применить к мосту» runs one enable operation and settles");
     // a failure when applying pending scope: error shown, active bridge stays connected
     hooked=0;journal=gem;form.SmokeState("active");form.SetScopeForTest(MainForm.BridgeScope.CoreGemini);
     form.MutateHook=(a,r)=>{hooked++;form.ShowFailureForTest("UAC_CANCELLED");return Task.CompletedTask;};
     form.ClickScopeForTest(MainForm.BridgeScope.Core|MainForm.BridgeScope.Gemini|MainForm.BridgeScope.Google);
     Pump(form.BrowserWork);
     if(form.BrowserPanelVisible){Pump(form.BrowserWork);form.SelectBrowserForTest("edge");Pump(form.BrowserWork);form.BrowserContinueForTest();}
     Check(hooked==0&&form.BridgeText=="Применить к мосту","levels: after browser selection «Применить к мосту» waits for button click");
     form.MainButtons.First(b=>b.Visible).PerformClickForTest();
     done=PumpUntil(()=>hooked>=1&&!form.Busy,4000);
     Check(done&&form.StatusText=="Мост подключён"&&form.SubText.Contains(CodeTable.Lookup("UAC_CANCELLED").Text)&&form.BridgeActive,"levels: refusal remains in the detail and active bridge stays connected (done="+done+" st="+form.StatusText+" sub="+form.SubText+" act="+form.BridgeActive+")");
     // «+ Браузер» with a working bridge: the browser panel, then staged pending apply until bridge button click
     hooked=0;form.SmokeState("active");form.SetScopeForTest(MainForm.BridgeScope.Core);journal=core;
     form.MutateHook=(a,r)=>{hooked++;journal=all;form.PresentForTest("{\"State\":\"DNS active\",\"Active\":true,\"JournalPhase\":\"Active\",\"Servers\":[],\"Template\":\"x\"}");return Task.CompletedTask;};
     form.ClickScopeForTest(MainForm.BridgeScope.All);Pump(form.BrowserWork);
     if(form.BrowserPanelVisible){Check(hooked==0,"levels: unconfirmed browser applies nothing before the decision");form.SelectBrowserForTest("edge");Pump(form.BrowserWork);form.BrowserContinueForTest();}
     Check(hooked==0&&form.ScopeSelected==MainForm.BridgeScope.All&&Program.Google&&form.BridgeText=="Применить к мосту","levels: after «Продолжить» «+ Браузер» stages «Применить к мосту» cleanly");
     form.MainButtons.First(b=>b.Visible).PerformClickForTest();
     done=PumpUntil(()=>hooked>=1&&!form.Busy,4000);
     Check(done&&hooked==1&&form.ScopeSelected==MainForm.BridgeScope.All&&Program.Google,"levels: clicking «Применить к мосту» applies «+ Браузер» once");
     form.MutateHook=null;form.SmokeState("idle");form.SetScopeForTest(MainForm.BridgeScope.Core);
    } finally { Program.Gemini=g0;Program.Google=g1;form.Close(); }
   }
  }

  // 5. language without a restart
  static void RunV4LanguageTests() {
   var shared=L.SharedEnglish().ToList();
   Check(shared.Count==0,"language: no two Russian phrases share one English phrase, so a switch back to Russian is exact"+(shared.Count==0?"":" — "+string.Join(" | ",shared.Take(6))));
   Check(L.Swap("Мост подключён",true)=="Bridge connected"&&L.Swap("Bridge connected",false)=="Мост подключён"&&L.Swap("@your_sister_loves_me",true)=="@your_sister_loves_me"&&L.Swap("",false)==""&&L.Swap(null,true)==null&&L.Swap("42 ms",false)=="42 ms","language: a known phrase swaps both ways; a name, a number or nothing stays");
   bool en0=L.En;
   try {
    L.En=false;
    using(var form=new MainForm(true)) {
     form.Show();Application.DoEvents();var bad=new List<string>();int rounds=0;
     foreach(string mode in new[]{"idle","checking","active","active-unchecked","recovery","conflict","wmi","drift","switch","noprovider"}){
      form.SmokeState(mode);
      for(int tab=0;tab<form.TabCount;tab++){
       form.SelectTab(tab);Application.DoEvents();rounds++;
       var ru=form.AllVisibleTexts().ToList();
       form.LanguageControl.ClickForTest(1);var en=form.AllVisibleTexts().ToList();
       form.LanguageControl.ClickForTest(0);var ru2=form.AllVisibleTexts().ToList();
       string who=mode+"/tab"+tab;
       var cyr=en.Where(t=>Cyr.IsMatch(t)&&t!="Русский"&&t!="Русский · English").Take(2).ToList();if(cyr.Count>0)bad.Add(who+" still Russian: «"+string.Join("», «",cyr)+"»");
       if(!ru.SequenceEqual(ru2)){int i=0;while(i<ru.Count&&i<ru2.Count&&ru[i]==ru2[i])i++;bad.Add(who+" not restored: «"+(i<ru.Count?ru[i]:"")+"» vs «"+(i<ru2.Count?ru2[i]:"")+"»");}
       if(en.SequenceEqual(ru))bad.Add(who+" did not change");
      }
     }
     Check(bad.Count==0,"language: switching at once rewrites every text of every state and tab in English, and back in Russian, exactly as it was ("+rounds+" screens)"+(bad.Count==0?"":" — "+string.Join("; ",bad.Take(6))));
     // the saved choice, the tooltips, the profile list, nothing restarted
     form.SmokeState("idle");form.LanguageControl.ClickForTest(1);
     Check(L.En&&form.SettingsLanguage=="en"&&form.LanguageControl.SelectedIndex==1,"language: the choice is remembered in the settings and the window stays the same window");
     Check(form.ScopePicker.Tips[0].Contains("shared Core domains")&&form.ScopePicker.Items[4]=="Browser"&&form.ProfileLabels.All(l=>!l.Contains("эксп.")),"language: the tooltips, the levels and the profile list follow at once");
     form.LanguageControl.ClickForTest(0);
     Check(!L.En&&form.SettingsLanguage=="ru"&&form.ScopePicker.Tips[0].Contains("общие домены Core"),"language: and back");
     // a message from the table (a failure) is written again in the other language, title and text and action
     form.ShowFailureForTest("UAC_CANCELLED");var ruTitle=form.StatusText;var ruSub=form.SubText;
     form.LanguageControl.ClickForTest(1);
     Check(form.StatusText=="Bridge disconnected"&&form.SubText.Contains("declined")&&form.SubText.Contains("Try again")&&ruTitle=="Мост отключён"&&ruSub.Contains("отклонён"),"language: the stable bridge title and failure detail both follow the selected language");
     form.LanguageControl.ClickForTest(0);Check(form.StatusText=="Мост отключён"&&form.SubText==ruSub,"language: and rewritten back to the same Russian");
     // the open screens: the details panel and the browser panel
     form.SmokeDetails("dns.zapret.moe",false);form.LanguageControl.ClickForTest(1);
     Check(form.DetailsVisible&&form.DetailsText.Contains("Catalog profile: ")&&!Cyr.IsMatch(form.DetailsText.Split('\n')[0]),"language: an open «Подробнее» panel is rewritten");
     form.LanguageControl.ClickForTest(0);form.SelectTab(0);
     form.SmokeState("idle");form.SmokeBrowserPanel("chrome",true);var ruHead=form.BrowserHeadline;form.LanguageControl.ClickForTest(1);
     Check(form.BrowserPanelVisible&&form.BrowserBackText=="Back"&&form.BrowserHeadline.Contains("Secure DNS")&&form.BrowserNames.Last()=="Other / not sure"&&ruHead.Contains("Безопасный DNS"),"language: an open browser panel is rewritten (the back button, the sentence, the last row)");
     form.LanguageControl.ClickForTest(0);Check(form.BrowserBackText=="Назад"&&form.BrowserHeadline==ruHead&&form.BrowserNames.Last()=="Другой / не знаю","language: and back");
     form.BrowserCancelForTest();
     // no switch in the middle of an operation
     form.SetBusyForTest(true);form.LanguageControl.ClickForTest(1);
     Check(!L.En&&form.LanguageControl.SelectedIndex==0,"language: no switch while an operation runs, the selector goes back");
     form.SetBusyForTest(false);
     // the tray
     form.SmokeState("idle");form.InitTrayForTest();var trayRu=form.TrayTexts;
     form.LanguageControl.ClickForTest(1);var trayEn=form.TrayTexts;form.LanguageControl.ClickForTest(0);var trayBack=form.TrayTexts;
     Check(trayEn.Length==6&&trayEn[0]=="Open window"&&trayEn[2]=="Connect bridge"&&trayEn[4]=="Exit"&&trayEn[5]=="AI DNS — bridge disconnected"&&trayEn.All(t=>!Cyr.IsMatch(t))&&trayRu.SequenceEqual(trayBack)&&trayRu[0]=="Открыть окно","language: the tray menu and its tooltip follow at once and come back exactly");
     form.SmokeState("active-checked");var trayOnRu=form.TrayTexts;form.LanguageControl.ClickForTest(1);
     Check(form.TrayTexts[1]=="Bridge: connected"&&form.TrayTexts[2]=="Disconnect"&&form.TrayTexts[5].StartsWith("AI DNS — bridge connected"),"language: the tray follows the state of the bridge too (connected)");
     form.LanguageControl.ClickForTest(0);
     // B1-01: exercise the real projection and both click routes with a backend-free mutation boundary.
     var fields=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
     var mainAction=(PillButton)typeof(MainForm).GetField("bridge",fields).GetValue(form);
     var trayAction=(ToolStripMenuItem)typeof(MainForm).GetField("trayToggle",fields).GetValue(form);
     var mutateBefore=form.MutateHook;
     try{foreach(bool english in new[]{false,true}){
      form.LanguageControl.ClickForTest(english?1:0);
      foreach(var state in new[]{("idle","Подключить мост","Connect bridge","enable"),("active","Отключить мост","Disconnect","restore"),("recovery","Восстановить","Restore","restore")}){
       form.SmokeState(state.Item1);
       string expected=english?state.Item3:state.Item2;var actions=new List<string>();
       form.MutateHook=(action,repair)=>{actions.Add(action);return System.Threading.Tasks.Task.CompletedTask;};
       Check(mainAction.Text==expected&&trayAction.Text==expected&&mainAction.Enabled&&trayAction.Enabled,"B1-01 GUI/tray action projection "+state.Item1+" "+english);
       mainAction.PerformClickForTest();trayAction.PerformClick();
       Check(actions.SequenceEqual(new[]{state.Item4,state.Item4}),"B1-01 GUI/tray actual click routing "+state.Item1+" "+english);
       form.SetBusyForTest(true);mainAction.PerformClickForTest();trayAction.PerformClick();
       Check(!mainAction.Enabled&&!trayAction.Enabled&&actions.Count==2,"B1-01 busy GUI/tray refuse clicks "+state.Item1+" "+english);
       form.SetBusyForTest(false);
      }
      form.SmokeState("idle");form.ShowFailureForTest("UAC_CANCELLED");form.SetBusyForTest(false);
      Check(mainAction.Text==(english?"Try again":"Повторить попытку")&&trayAction.Text==(english?"Connect bridge":"Подключить мост"),"B1-01 GUI retry retains distinct tray connect wording "+english);
     }}finally{form.MutateHook=mutateBefore;form.SetBusyForTest(false);form.LanguageControl.ClickForTest(0);}
     // the same, from a progress state that holds a function of the language (checking the provider)
     form.SmokeState("busy");string busyRu=form.StatusText;form.SetBusyForTest(false);
     form.Close();
    }
   } finally { L.En=en0; }
  }

  // 4. the browsers: Chrome and Edge first, the rest as found, «Другой» last
  static void RunV4BrowserOrderTests() {
   var env=new MemoryBrowserEnv();
   foreach(var pair in new[]{("waterfox.exe",@"C:\Waterfox\waterfox.exe"),("oddbrowser.exe",@"C:\Odd\oddbrowser.exe"),("firefox.exe",FirefoxExe),("brave.exe",@"C:\b\brave.exe"),("msedge.exe",EdgeExe),("chrome.exe",ChromeExe)})
    env.AddFile(pair.Item2).SetReg(true,@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\"+pair.Item1,null,pair.Item2);
   env.SetReg(true,@"SOFTWARE\Clients\StartMenuInternet\Odd\shell\open\command",null,"\"C:\\Odd\\oddbrowser.exe\"");   // registered first by Windows
   var ids=BrowserCatalog.Detect(env).Select(b=>b.Id).ToList();
   Check(ids.Take(2).SequenceEqual(new[]{"chrome","edge"})&&ids.Count==6&&ids.Contains("exe:oddbrowser.exe"),"browsers: Chrome and Edge come first however Windows lists them, the others follow ("+string.Join(",",ids)+")");
   using(var form=new MainForm(true)) {
    form.Show();Application.DoEvents();
    try {
     form.BrowserEnv=env;form.SelectTab(3);form.ShowBrowserPanelForTest(false);Pump(form.BrowserWork);
     var names=form.BrowserNames;
     Check(names.Length==6&&names[0]=="Google Chrome"&&names[1]=="Microsoft Edge"&&names.Last()=="Другой / не знаю","browser window: the list reads Chrome, Edge, the others found, «Другой / не знаю» last");
     Check(!form.BrowserPanelControls.Any(c=>c.GetType().Name=="VerdictBox"),"browser window: there is no card for the verdict any more");
     // the verdict is one line in the sub-title position: right under the question, above the list, with its dot
     var lay=form.BrowserLayout();
     Check(lay[1].Top>=lay[6].Bottom&&lay[1].Bottom<=lay[0].Top&&form.VerdictControl.Visible&&lay[1].Height<=(int)(40*form.LayoutScale),"browser window: the verdict sits right under the question, above the list, in a line of at most two rows");
     form.BrowserBackForTest();
     Check(!form.BrowserPanelVisible,"browser window: «Назад» closes the screen");
     form.ShowBrowserPanelForTest(false);Pump(form.BrowserWork);form.KeyForTest(Keys.Escape);
     Check(!form.BrowserPanelVisible,"browser window: Esc closes the screen too");
    } finally { form.Close(); }
   }
  }

  // review of 2026-10-14 (evening): a flash on a button and a language switch; the autostart path comparison; a wrong --dpi
  static void RunV4ReviewTests() {
   bool en0=L.En;
   try {
    L.En=false;
    using(var b=new PillButton{Text="Копировать"}) {
     MainForm.FlashForTest(b,"Скопировано",30);PumpUntil(()=>b.Text=="Копировать",2000);
     L.En=true;b.Text=L.Swap(b.Text,true);   // what the switch does to a button
     MainForm.FlashForTest(b,"Copied",30);bool back=PumpUntil(()=>b.Text!="Copied",2000);
     Check(back&&b.Text=="Copy","buttons: after a language switch a flash returns to the label in the new language, not the one of the first flash");
     L.En=false;MainForm.FlashForTest(b,"Скопировано",60);L.En=true;b.Text=L.Swap(b.Text,true);PumpUntil(()=>b.Tag==null,2000);
     Check(b.Text=="Copy","buttons: a switch in the middle of a flash ends with the label in the new language");
    }
   } finally { L.En=en0; }
   const string isoKey=@"Software\AgDnsTest\RunReview";string realKey=AutostartHelper.KeyName;
   Microsoft.Win32.Registry.CurrentUser.CreateSubKey(isoKey).Dispose();AutostartHelper.KeyName=isoKey;
   try {
    string self=Environment.ProcessPath;string dir=Path.GetDirectoryName(self);
    using(var k=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(isoKey))k.SetValue(AutostartHelper.ValueName,"\""+Path.Combine(dir,".",Path.GetFileName(self)).ToUpperInvariant()+"\" --minimized");
    Check(AutostartHelper.IsEnabled(self),"autostart: an entry that names this exe in another spelling (./, case) counts as this exe");
   } finally { AutostartHelper.KeyName=realKey;try{Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\AgDnsTest",false);}catch{} }
   int code=Program.Main(new[]{"--ui-smoke",Path.Combine(Path.GetTempPath(),"agdns-dpi-"+Guid.NewGuid().ToString("N")+".png"),"--dpi","abc"});
   Check(code==1,"--ui-smoke: a --dpi that is not a scale is refused, not quietly ignored");
   var memClip=new UiSurfaceCheck.MemoryClipboard();
   memClip.SetText("initial");
   UiSurfaceCheck.ClipboardRoundTrip(memClip);
   Check(memClip.GetText()=="initial","clipboard seam: MemoryClipboard preserves pre-image without touching live desktop clipboard");
   using(var form=new MainForm(true)){
    form.Show();Application.DoEvents();
    form.SelectTab(2);Application.DoEvents();
    Check(form.SelectedTabIndex==2&&form.PageTopUnits(2)<=12,"patch tab: TabPatch=2 renders cleanly under header margin");
    form.ApplyLanguage(true);Application.DoEvents();
    form.ApplyLanguage(false);Application.DoEvents();
    Check(!form.IsDisposed,"patch tab: RU/EN live switch renders safely without crash");
    foreach(bool en in new[]{false,true}){
     form.ApplyLanguage(en);
     form.SmokeState("switch");
     Check(form.ContextFitsForTest,"switch offer: subLabel fits without clipping en="+en);
     form.SelectTab(1);Application.DoEvents();
     Check(form.BenchLayoutValidForTest(),"bench layout: only Замер and amber Логи on TabBench, centered status, Doctor in Logs en="+en);
    }
    // Settings reset to defaults (idle vs active bridge) + ClearLocalUserCache safety + legacy __custom__ fallback
    {
     var stField=typeof(MainForm).GetField("settings",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
     var formSettings=(AppSettings)stField.GetValue(form);
     form.SmokeState("idle");
     form.SetScopeForTest(MainForm.BridgeScope.All);
     formSettings.CloseToTray=false;formSettings.Notify=false;formSettings.AutoFailover=true;formSettings.Browser="edge";
     form.ResetSettingsConfirmHook=_=>false;
     Check(!form.ResetSettingsForTest()&&!formSettings.CloseToTray,"settings reset: cancelling leaves settings unchanged");
     form.ResetSettingsConfirmHook=_=>true;
     Check(form.ResetSettingsForTest()&&formSettings.CloseToTray&&formSettings.Notify&&!formSettings.AutoFailover&&formSettings.Browser==""&&formSettings.Core&&!formSettings.Gemini&&!formSettings.Google&&form.CurrentProfileId==ProfileCatalog.BuiltIn.Default,"settings reset: idle reset restores all defaults");
     form.SmokeState("active");
     form.SetScopeForTest(MainForm.BridgeScope.CoreGemini);
     formSettings.CloseToTray=false;formSettings.AutoFailover=true;formSettings.Browser="chrome";
     bool sawActive=false;
     form.ResetSettingsConfirmHook=active=>{sawActive=active;return true;};
     Check(form.ResetSettingsForTest()&&sawActive&&formSettings.CloseToTray&&!formSettings.AutoFailover&&formSettings.Browser==""&&formSettings.Gemini&&form.ScopeSelected.HasFlag(MainForm.BridgeScope.Gemini),"settings reset: active bridge reset preserves active scope while resetting UI prefs");
     form.SmokeState("idle");
     string tmpCache=Path.Combine(Path.GetTempPath(),"agdns-cache-reset-"+Guid.NewGuid().ToString("N"));
     Directory.CreateDirectory(tmpCache);
     try{
      File.WriteAllText(Path.Combine(tmpCache,"benchmark-history.json"),"[]");
      File.WriteAllText(Path.Combine(tmpCache,"operations.json"),"[]");
      File.WriteAllText(Path.Combine(tmpCache,"ui-errors.log"),"err");
      File.WriteAllText(Path.Combine(tmpCache,"settings.json.broken-20260101-000000"),"{");
      File.WriteAllText(Path.Combine(tmpCache,"conflict-user-backup.json"),"{}");
      File.WriteAllText(Path.Combine(tmpCache,"pending-123.json"),"{}");
      File.WriteAllText(Path.Combine(tmpCache,"session.json"),"{}");
      AppSettings.ClearLocalUserCache(tmpCache);
      Check(!File.Exists(Path.Combine(tmpCache,"benchmark-history.json"))&&!File.Exists(Path.Combine(tmpCache,"operations.json"))&&!File.Exists(Path.Combine(tmpCache,"ui-errors.log"))&&!File.Exists(Path.Combine(tmpCache,"settings.json.broken-20260101-000000")),"settings reset: ClearLocalUserCache removes cache/log files");
      Check(File.Exists(Path.Combine(tmpCache,"conflict-user-backup.json"))&&File.Exists(Path.Combine(tmpCache,"pending-123.json"))&&File.Exists(Path.Combine(tmpCache,"session.json")),"settings reset: ClearLocalUserCache preserves conflict backup, pending elevation, and session marker");
     }finally{try{Directory.Delete(tmpCache,true);}catch{}}
     var legacyCustom=SettingsRecovery.Parse("{\"Profile\":\"__custom__\",\"CustomName\":\"Old\",\"CustomTemplate\":\"https://dns.google/dns-query\"}").Settings;
     Check(legacyCustom!=null&&legacyCustom.Profile==AppSettings.CustomProfileId,"settings compat: SettingsRecovery parses legacy __custom__ without crash");
    }
    // Pass 01 UI integrity checks: idle provider is never green "Активен", trust revocation and Doctor warnings degrade clearly
    form.ApplyLanguage(false);
    form.SmokeState("idle");
    Check(form.Stage01ProviderStatusForTest.dot!=Theme.Green&&form.Stage01ProviderStatusForTest.text=="Выбран","integrity: disconnected bridge never shows green Active provider status");
    form.SmokeState("active");
    form.trustRevokedWhileActive=true;
    form.PresentForTest(HealthyStatus);
    Check(!form.ServiceReadyForTest&&form.StatusText=="Мост требует перепроверки"&&form.StatusInkForTest==Theme.Amber,"integrity: trust revocation while active revokes green readiness");
    form.trustRevokedWhileActive=false;
    var warnDoctor=new DoctorReport{Utc=DateTime.UtcNow,Readiness=new ReadinessResult{State=ReadinessState.Ready,Completeness=EvidenceCompleteness.Complete,Required=2,Confirmed=2},Layers=new[]{new DoctorLayer{Id="http",Level=DoctorLevel.Warning,Summary="403"}}};
    form.DoctorSource=ct=>Task.FromResult(warnDoctor);
    var wt=form.DoctorForTest();
    Check(PumpUntil(()=>wt.IsCompleted)&&form.StatusText=="Мост подключён частично"&&form.StatusInkForTest==Theme.Amber&&form.ProfileLineDotForTest==Theme.Amber,"integrity: Doctor warnings show amber Partial availability instead of green");
    form.ApplyLanguage(false);
    form.Close();
   }
   foreach(bool en in new[]{false,true})foreach(int dpi in new[]{96,144}){
    L.En=en;
    using var consent=new ProviderConsentForm(L.T("Подтверждение доверия"),"Test detail\nLine 2");
    consent.StartPosition=FormStartPosition.Manual;consent.Location=new Point(-3000,-3000);
    consent.Show();Application.DoEvents();
    UiSurfaceCheck.ChangeDpi(consent,dpi);Application.DoEvents();
    var head=consent.Controls.OfType<Label>().FirstOrDefault();
    Check(head!=null&&head.Height>=head.Font.Height,"consent DPI "+dpi+" en="+en+": dynamic headline fits cleanly");
    consent.Close();
   }
   bool enPrev=L.En;
   try{
    foreach(bool en in new[]{false,true})foreach(int dpi in new[]{96,144}){
     L.En=en;
     using var preview=new ReportPreviewForm("line1\nline2\n"+new string('x',400));
     preview.StartPosition=FormStartPosition.Manual;preview.Location=new Point(-3000,-3000);
     preview.Show();Application.DoEvents();
     UiSurfaceCheck.ChangeDpi(preview,dpi);preview.FitToWorkArea();Application.DoEvents();
     Rectangle RectInForm(Control c)=>preview.RectangleToClient(c.RectangleToScreen(c.ClientRectangle));
     var card=RectInForm(preview.Box.Parent);
     var box=RectInForm(preview.Box);
     var btns=preview.Controls.OfType<TableLayoutPanel>().SelectMany(t=>t.Controls.OfType<PillButton>()).Concat(preview.Controls.OfType<PillButton>()).Select(RectInForm).ToArray();
     var hintLbl=preview.Controls.OfType<Label>().FirstOrDefault();
     Check(btns.Length==2&&card.Contains(box)&&btns.All(b=>preview.ClientRectangle.Contains(b)&&b.Top>=card.Bottom&&!b.IntersectsWith(card))&&(hintLbl==null||(RectInForm(hintLbl).Bottom<=card.Top&&hintLbl.GetPreferredSize(new Size(Math.Max(1,hintLbl.ClientSize.Width-hintLbl.Padding.Horizontal),0)).Height<=hintLbl.ClientSize.Height-hintLbl.Padding.Vertical+1)),"report preview DPI "+dpi+" en="+en+": card/box stays inside client bounds without overlapping bottom buttons");
     preview.Close();
    }
    }finally{L.En=enPrev;}
  }

  sealed class FakeUpdateHandler:System.Net.Http.HttpMessageHandler {
   readonly Func<System.Net.Http.HttpRequestMessage,System.Threading.CancellationToken,System.Threading.Tasks.Task<System.Net.Http.HttpResponseMessage>> fn;
   public FakeUpdateHandler(Func<System.Net.Http.HttpRequestMessage,System.Threading.CancellationToken,System.Threading.Tasks.Task<System.Net.Http.HttpResponseMessage>> fn){this.fn=fn;}
   protected override System.Threading.Tasks.Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage req,System.Threading.CancellationToken ct)=>fn(req,ct);
  }

  sealed class StalledUpdateStream:MemoryStream {
   public StalledUpdateStream():base(new byte[1]){}
   public override async Task<int> ReadAsync(byte[] buffer,int offset,int count,System.Threading.CancellationToken token){
    await Task.Delay(TimeSpan.FromSeconds(5),token).ConfigureAwait(false);
    throw new IOException("Updater did not cancel its stalled response body.");
   }
  }

  static void RunUpdateCheckerTests() {
   Check(UpdateChecker.CompareVersions("v1.2.0","1.2.0")==0,"update: v-prefix normalizes in equality");
   Check(UpdateChecker.CompareVersions("1.2.0","v1.3.0")<0,"update: 1.2.0 < v1.3.0");
   Check(UpdateChecker.CompareVersions("1.2.0","v1.1.0")>0,"update: 1.2.0 > v1.1.0");
   Check(UpdateChecker.CompareVersions("1.2.0-rc1","1.2.0")<0,"update: prerelease < stable release");
   Check(UpdateChecker.CompareVersions("1.2.0-rc2","1.2.0-rc10")<0&&UpdateChecker.CompareVersions("1.2.0-rc.2","1.2.0-rc.10")<0&&UpdateChecker.CompareVersions("1.2.0-1","1.2.0-alpha")<0,"update: SemVer numeric prerelease ordering");

   // Staged Primary -> Reserve ordering in ProviderSwitch
   {
    var pPrim=new ProfileSpec{Id="prim1",Template="https://prim1.test/dns-query",Servers=new[]{"193.233.112.67"},Reserve=false};
    var pRes=new ProfileSpec{Id="res1",Template="https://res1.test/dns-query",Servers=new[]{"193.233.112.68"},Reserve=true};
    var catPool=ProviderSwitch.Pool(ProfileCatalog.BuiltIn,new List<SavedAddr>(),new DateTime(2026,11,26,18,0,0,DateTimeKind.Utc));
    Check(catPool.Any(x=>!x.Reserve)&&catPool.Any(x=>x.Reserve),"switch pool: preserves Reserve flag from catalog");
    var tStage=SyntheticTransport.Load(System.Text.Json.JsonSerializer.Serialize(new{attempts=6,profiles=new object[]{
     ProfX("prim1",new[]{"193.233.112.67"},new[]{Ok(Program.Targets[0],40,"193.233.112.67")},new[]{Ok(Program.Targets[1],40,"193.233.112.88")}),
     ProfX("res1",new[]{"193.233.112.68"},new[]{Ok(Program.Targets[0],10,"193.233.112.67")},new[]{Ok(Program.Targets[1],10,"193.233.112.88")})
    }}));
    tStage.Profiles[0].Reserve=false;tStage.Profiles[1].Reserve=true;
    var stRes=Program.InScope(true,false,false,()=>Sync(()=>ProviderSwitch.FindAsync(tStage.Profiles,"dead",tStage,tStage.Options,System.Threading.CancellationToken.None)));
    Check(stRes.Kind==SwitchKind.Offer&&stRes.Offer.ProfileId=="prim1"&&stRes.Checked==1,"switch staging: working primary profile stops before probing reserve pool");
   }

   RunUpdateInstallTests();
   RunUpdateCheckAndUiTests();
  }

  static void RunUpdateInstallTests() {
    string relJson=@"{
     ""tag_name"":""v1.3.0"",
     ""html_url"":""https://github.com/narechiyaprincess/Antigravity-Gemini-DNS/releases/tag/v1.3.0"",
     ""draft"":false,""prerelease"":false,
     ""assets"":[
      {""name"":""AntigravityGeminiDns-1.3.0-source.zip"",""size"":100,""browser_download_url"":""https://github.com/narechiyaprincess/Antigravity-Gemini-DNS/releases/download/v1.3.0/AntigravityGeminiDns-1.3.0-source.zip""},
      {""name"":""AntigravityGeminiDns-1.3.0-win-x64.zip"",""size"":1024,""browser_download_url"":""https://github.com/narechiyaprincess/Antigravity-Gemini-DNS/releases/download/v1.3.0/AntigravityGeminiDns-1.3.0-win-x64.zip""},
      {""name"":""SHA256SUMS.txt"",""size"":120,""browser_download_url"":""https://github.com/narechiyaprincess/Antigravity-Gemini-DNS/releases/download/v1.3.0/SHA256SUMS.txt""},
      {""name"":""evil.zip"",""size"":50,""browser_download_url"":""https://evil.example/releases/download/v1.3.0/evil.zip""}
     ]}";
    var parsed=UpdateChecker.ParseGitHubReleaseJson(relJson,"1.2.0",new DateTime(2026,11,26,18,0,0,DateTimeKind.Utc));
    Check(parsed.State==UpdateState.UpdateAvailable&&parsed.AssetName=="AntigravityGeminiDns-1.3.0-win-x64.zip"&&parsed.ChecksumAssetName=="SHA256SUMS.txt"&&parsed.CanSelfUpdate,"update: selects win-x64 zip and SHA256SUMS.txt while ignoring source/foreign assets");
    Check(UpdateChecker.TryParseSha256Sums("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa  AntigravityGeminiDns-1.3.0-win-x64.zip\r\n","AntigravityGeminiDns-1.3.0-win-x64.zip",out string h1)&&h1==new string('A',64),"update: parses SHA256SUMS.txt standard format");
    Check(UpdateChecker.TryParseSha256Sums("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb *./AntigravityGeminiDns-1.3.0-win-x64.zip\n","AntigravityGeminiDns-1.3.0-win-x64.zip",out string h2)&&h2==new string('B',64),"update: parses SHA256SUMS.txt binary-mode format");
    Check(!UpdateChecker.TryParseSha256Sums("cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc  other.zip","AntigravityGeminiDns-1.3.0-win-x64.zip",out _),"update: rejects missing asset in SHA256SUMS.txt");

    static byte[] MakeSyntheticPe(ushort machine,byte marker){
     var pe=new byte[1024];
     pe[0]=0x4D;pe[1]=0x5A; // MZ
     BitConverter.GetBytes(0x80).CopyTo(pe,0x3C);
     pe[0x80]=0x50;pe[0x81]=0x45;pe[0x82]=0;pe[0x83]=0; // PE\0\0
     BitConverter.GetBytes(machine).CopyTo(pe,0x84);
     pe[512]=marker;
     return pe;
    }
    static byte[] MakeZip(params (string Name,byte[] Data)[] entries){
     using var ms=new MemoryStream();
     using(var z=new System.IO.Compression.ZipArchive(ms,System.IO.Compression.ZipArchiveMode.Create,true)){
      foreach(var (nm,dt) in entries){
       var e=z.CreateEntry(nm);
       using var s=e.Open();s.Write(dt,0,dt.Length);
      }
     }
     return ms.ToArray();
    }

    string updRoot=Path.Combine(Path.GetTempPath(),"agdns-upd-test-"+Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(updRoot);
    try{
     byte[] peOld=MakeSyntheticPe(0x8664,0x12);
     byte[] peNew=MakeSyntheticPe(0x8664,0x13);
     byte[] zipGood=MakeZip(("AntigravityGeminiDns.exe",peNew),("README.md",System.Text.Encoding.UTF8.GetBytes("ok")));
     string zipGoodSha=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(zipGood));
     string sumsGood=zipGoodSha+"  AntigravityGeminiDns-1.3.0-win-x64.zip\r\n";

     // 1. Happy path via 302 redirect to objects.githubusercontent.com
     using(var hOk=new FakeUpdateHandler((req,_)=>{
      string u=req.RequestUri.AbsoluteUri;
      if(u.EndsWith("SHA256SUMS.txt"))return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new System.Net.Http.StringContent(sumsGood)});
      if(u.Contains("github.com")&&u.EndsWith(".zip")){
       var rd=new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Found);
       rd.Headers.Location=new Uri("https://objects.githubusercontent.com/github-production-release-asset/good.zip");
       return Task.FromResult(rd);
      }
      if(u.Contains("objects.githubusercontent.com"))return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new System.Net.Http.ByteArrayContent(zipGood)});
      return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
     })){
      var st=UpdateChecker.DownloadAndStageAsync(parsed,null,System.Threading.CancellationToken.None,hOk,updRoot,(_,__)=>Task.FromResult("1.3.0")).GetAwaiter().GetResult();
      Check(st.Ok&&st.PackageSha256==zipGoodSha&&File.Exists(st.StagedExePath),"update stage: HTTPS redirect + SHA-256 + PE x64 + version probe succeed");

      // Controlled atomic swap simulation preserving settings.json and state.json
      string installDir=Path.Combine(updRoot,"install");Directory.CreateDirectory(installDir);
      string targetExe=Path.Combine(installDir,"AntigravityGeminiDns.exe");
      string settingsFile=Path.Combine(installDir,"settings.json");
      string stateFile=Path.Combine(installDir,"state.json");
      File.WriteAllBytes(targetExe,peOld);
      File.WriteAllText(settingsFile,"{\"Profile\":\"dns.malw.link\"}");
      File.WriteAllText(stateFile,"{\"Phase\":\"Active\",\"Rules\":[\"{1}\"]}");
      string oldSha=UpdateChecker.ComputeFileSha256(targetExe);
      string errorLog=Path.Combine(updRoot,"last-update-error.log");

      // Failed swap rollback simulation
      bool failSwapped=UpdateChecker.ApplyUpdateFromStage(st.StagedExePath,targetExe,0,st.StagedExeSha256,launchUpdated:false,minimized:false,out string failErr,()=>throw new IOException("simulated replace fault"),errorLog);
      Check(!failSwapped&&failErr=="REPLACE_FAILED"&&UpdateChecker.ComputeFileSha256(targetExe)==oldSha&&File.ReadAllText(settingsFile).Contains("dns.malw.link")&&File.ReadAllText(stateFile).Contains("Active"),"update rollback: failed swap restores original EXE and preserves settings/state");

      // The fixture has an x64 PE header but cannot be started by Windows.
      bool relaunched=UpdateChecker.ApplyUpdateFromStage(st.StagedExePath,targetExe,0,st.StagedExeSha256,true,false,out string startError,errorLogPath:errorLog);
      Check(!relaunched&&startError=="RELAUNCH_FAILED"&&File.ReadAllText(errorLog).Contains(startError)&&UpdateChecker.ComputeFileSha256(targetExe)==oldSha,"update rollback: actual process start refusal restores the original and records failure");
      string consumedErr=UpdateChecker.ConsumeLastUpdateError(errorLog);
      Check(!string.IsNullOrEmpty(consumedErr)&&consumedErr.Contains("RELAUNCH_FAILED")&&!File.Exists(errorLog),"update error notice: ConsumeLastUpdateError reads and clears error log");
      bool premature=UpdateChecker.ApplyUpdateFromStage(st.StagedExePath,targetExe,Environment.ProcessId,st.StagedExeSha256,false,false,out string parentError,errorLogPath:errorLog);
      Check(!premature&&parentError=="PARENT_STILL_RUNNING"&&UpdateChecker.ComputeFileSha256(targetExe)==oldSha,"update: a live parent prevents replacement");
      var external=MakeSyntheticPe(0x8664,0x33);
      bool conflict=UpdateChecker.ApplyUpdateFromStage(st.StagedExePath,targetExe,0,st.StagedExeSha256,false,false,out string changeError,()=>File.WriteAllBytes(targetExe,external),errorLog);
      Check(!conflict&&changeError=="TARGET_CHANGED"&&File.ReadAllBytes(targetExe).SequenceEqual(external),"update: concurrent edits to the target survive apply and rollback");
      File.WriteAllBytes(targetExe,peOld);

      // Stale stage directory cleanup removes aged stage-* folders without touching recent ones
      string oldStage=Path.Combine(updRoot,"stage-oldtest");Directory.CreateDirectory(oldStage);
      Directory.SetLastWriteTimeUtc(oldStage,DateTime.UtcNow.AddHours(-2));
      UpdateChecker.CleanupStaleStageDirectories(TimeSpan.FromHours(1),updRoot);
      Check(!Directory.Exists(oldStage)&&Directory.Exists(st.StageDir),"update cleanup: stale stage directory removed while active stage preserved");

      // Successful atomic swap simulation
      bool okSwapped=UpdateChecker.ApplyUpdateFromStage(st.StagedExePath,targetExe,0,st.StagedExeSha256,launchUpdated:false,minimized:false,out string okErr,errorLogPath:errorLog);
      Check(okSwapped&&string.IsNullOrEmpty(okErr)&&UpdateChecker.ComputeFileSha256(targetExe)==st.StagedExeSha256&&File.ReadAllText(settingsFile).Contains("dns.malw.link")&&File.ReadAllText(stateFile).Contains("Active")&&Directory.GetFiles(installDir,"*.tmp").Length==0&&Directory.GetFiles(installDir,"*.bak").Length==0,"update swap: atomic EXE replacement succeeds, cleans temp/bak, and preserves settings/state");
     }

     using(var stalled=new FakeUpdateHandler((_,__)=>Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new System.Net.Http.StreamContent(new StalledUpdateStream())}))){
      var limit=TimeSpan.FromMilliseconds(200);
      var check=UpdateChecker.CheckAsync("1.2.0",System.Threading.CancellationToken.None,stalled,limit).GetAwaiter().GetResult();
      Check(check.ErrorCode=="TIMEOUT","update check: deadline includes response body after headers");
      var stage=UpdateChecker.DownloadAndStageAsync(parsed,null,System.Threading.CancellationToken.None,stalled,updRoot,timeout:limit).GetAwaiter().GetResult();
      Check(stage.ErrorCode=="TIMEOUT","update stage: deadline includes checksum body after headers");
     }

     // 2. Unsafe redirect rejected
     using(var hBadRedir=new FakeUpdateHandler((req,_)=>{
      if(req.RequestUri.AbsoluteUri.EndsWith("SHA256SUMS.txt"))return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new System.Net.Http.StringContent(sumsGood)});
      var rd=new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Found);
      rd.Headers.Location=new Uri("https://evil.example/payload.zip");
      return Task.FromResult(rd);
     })){
      var st=UpdateChecker.DownloadAndStageAsync(parsed,null,System.Threading.CancellationToken.None,hBadRedir,updRoot,(_,__)=>Task.FromResult("1.3.0")).GetAwaiter().GetResult();
      Check(!st.Ok&&st.ErrorCode=="UNSAFE_REDIRECT","update stage: rejects redirect to foreign host");
     }

     // 3. Checksum mismatch rejected
     using(var hBadSha=new FakeUpdateHandler((req,_)=>{
      if(req.RequestUri.AbsoluteUri.EndsWith("SHA256SUMS.txt"))return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new System.Net.Http.StringContent(new string('0',64)+"  AntigravityGeminiDns-1.3.0-win-x64.zip")});
      return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new System.Net.Http.ByteArrayContent(zipGood)});
     })){
      var st=UpdateChecker.DownloadAndStageAsync(parsed,null,System.Threading.CancellationToken.None,hBadSha,updRoot,(_,__)=>Task.FromResult("1.3.0")).GetAwaiter().GetResult();
      Check(!st.Ok&&st.ErrorCode=="CHECKSUM_MISMATCH","update stage: rejects SHA-256 checksum mismatch");
     }

     // 4. Zip Slip rejected
     byte[] zipSlip=MakeZip(("../escape.exe",peNew),("AntigravityGeminiDns.exe",peNew));
     string zipSlipSha=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(zipSlip));
     using(var hSlip=new FakeUpdateHandler((req,_)=>{
      if(req.RequestUri.AbsoluteUri.EndsWith("SHA256SUMS.txt"))return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new System.Net.Http.StringContent(zipSlipSha+"  AntigravityGeminiDns-1.3.0-win-x64.zip")});
      return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new System.Net.Http.ByteArrayContent(zipSlip)});
     })){
      var st=UpdateChecker.DownloadAndStageAsync(parsed,null,System.Threading.CancellationToken.None,hSlip,updRoot,(_,__)=>Task.FromResult("1.3.0")).GetAwaiter().GetResult();
      Check(!st.Ok&&st.ErrorCode=="ARCHIVE_INVALID","update stage: rejects Zip Slip path traversal entry");
     }

     // 5. Wrong PE architecture rejected (x86 0x014C)
     byte[] zipX86=MakeZip(("AntigravityGeminiDns.exe",MakeSyntheticPe(0x014C,0x99)));
     string zipX86Sha=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(zipX86));
     using(var hX86=new FakeUpdateHandler((req,_)=>{
      if(req.RequestUri.AbsoluteUri.EndsWith("SHA256SUMS.txt"))return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new System.Net.Http.StringContent(zipX86Sha+"  AntigravityGeminiDns-1.3.0-win-x64.zip")});
      return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new System.Net.Http.ByteArrayContent(zipX86)});
     })){
      var st=UpdateChecker.DownloadAndStageAsync(parsed,null,System.Threading.CancellationToken.None,hX86,updRoot,(_,__)=>Task.FromResult("1.3.0")).GetAwaiter().GetResult();
      Check(!st.Ok&&st.ErrorCode=="UNSUPPORTED_ARCH","update stage: rejects non-x64 PE executable");
     }

     // 6. Version probe mismatch rejected
     using(var hVerBad=new FakeUpdateHandler((req,_)=>{
      if(req.RequestUri.AbsoluteUri.EndsWith("SHA256SUMS.txt"))return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new System.Net.Http.StringContent(sumsGood)});
      return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new System.Net.Http.ByteArrayContent(zipGood)});
     })){
      var st=UpdateChecker.DownloadAndStageAsync(parsed,null,System.Threading.CancellationToken.None,hVerBad,updRoot,(_,__)=>Task.FromResult("1.1.0")).GetAwaiter().GetResult();
      Check(!st.Ok&&st.ErrorCode=="VERSION_PROBE_MISMATCH","update stage: rejects EXE whose --version does not match release");
     }

     // 7. Missing checksum refused fail-closed
     var noSums=new UpdateCheckResult{State=UpdateState.UpdateAvailable,CurrentVersion="1.2.0",LatestVersion="1.3.0",AssetName=parsed.AssetName,AssetUrl=parsed.AssetUrl};
     Check(!noSums.CanSelfUpdate,"update: CanSelfUpdate is false without checksum asset or digest");
     var stNoSum=UpdateChecker.DownloadAndStageAsync(noSums,null,System.Threading.CancellationToken.None,null,updRoot).GetAwaiter().GetResult();
     Check(!stNoSum.Ok&&stNoSum.ErrorCode=="CHECKSUM_MISSING","update stage: refuses download when checksum is absent");

     // 8. CLI validation for --apply-update & --post-update-cleanup
     Program.ValidateCliArgs(new[]{"--apply-update","--update-target",@"C:\Temp\AntigravityGeminiDns.exe","--update-pid","1234","--update-expected-sha",new string('A',64)});
     Program.ValidateCliArgs(new[]{"--post-update-cleanup",@"C:\Temp\stage"});
     bool badApplyRejected=false;
     try{Program.ValidateCliArgs(new[]{"--apply-update","--update-target",@"C:\Temp\a.exe"});}catch(ArgumentException){badApplyRejected=true;}
     Check(badApplyRejected,"update CLI: malformed --apply-update rejected");
    }finally{try{Directory.Delete(updRoot,true);}catch{}}
   }

  static void RunUpdateCheckAndUiTests() {
   var now=new DateTime(2026,11,26,18,0,0,DateTimeKind.Utc);
   var s=new AppSettings();
   Check(UpdateChecker.ShouldAutoCheck(s,now),"update: auto-check runs when never checked");
   s.AutoCheckUpdates=false;
   Check(!UpdateChecker.ShouldAutoCheck(s,now),"update: auto-check respects AutoCheckUpdates=false");
   s.AutoCheckUpdates=true;s.LastUpdateCheckUtc=now.AddHours(-12).ToString("o");
   Check(!UpdateChecker.ShouldAutoCheck(s,now),"update: auto-check throttled within 24h");
   s.LastUpdateCheckUtc=now.AddHours(-25).ToString("o");
   Check(UpdateChecker.ShouldAutoCheck(s,now),"update: auto-check runs after 24h");

   var draft=UpdateChecker.ParseGitHubReleaseJson("{\"tag_name\":\"v1.3.0\",\"draft\":true,\"prerelease\":false}", "1.2.0", now);
   Check(draft.State==UpdateState.Error&&draft.ErrorCode=="NO_STABLE_RELEASE","update: draft release ignored");
   var pre=UpdateChecker.ParseGitHubReleaseJson("{\"tag_name\":\"v1.3.0-rc1\",\"draft\":false,\"prerelease\":true}", "1.2.0", now);
   Check(pre.State==UpdateState.Error&&pre.ErrorCode=="NO_STABLE_RELEASE","update: prerelease ignored");
   var badJson=UpdateChecker.ParseGitHubReleaseJson("{broken", "1.2.0", now);
   Check(badJson.State==UpdateState.Error&&badJson.ErrorCode=="INVALID_RESPONSE","update: malformed JSON handled");

   using(var h200=new FakeUpdateHandler((_,__)=>Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new System.Net.Http.StringContent("{\"tag_name\":\"v1.3.0\",\"html_url\":\"https://github.com/narechiyaprincess/Antigravity-Gemini-DNS/releases/tag/v1.3.0\",\"draft\":false,\"prerelease\":false}")}))){
    var r=UpdateChecker.CheckAsync("1.2.0",System.Threading.CancellationToken.None,h200).GetAwaiter().GetResult();
    Check(r.State==UpdateState.UpdateAvailable&&r.LatestVersion=="1.3.0"&&r.ReleaseUrl.EndsWith("/v1.3.0"),"update: HTTP 200 newer tag -> UpdateAvailable");
   }
   using(var h404=new FakeUpdateHandler((_,__)=>Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.NotFound)))){
    var r=UpdateChecker.CheckAsync("1.2.0",System.Threading.CancellationToken.None,h404).GetAwaiter().GetResult();
    Check(r.State==UpdateState.Error&&r.ErrorCode=="NO_RELEASE","update: HTTP 404 -> NO_RELEASE");
   }
   using(var h429=new FakeUpdateHandler((_,__)=>Task.FromResult(new System.Net.Http.HttpResponseMessage((System.Net.HttpStatusCode)429)))){
    var r=UpdateChecker.CheckAsync("1.2.0",System.Threading.CancellationToken.None,h429).GetAwaiter().GetResult();
    Check(r.State==UpdateState.Error&&r.ErrorCode=="RATE_LIMIT","update: HTTP 429 -> RATE_LIMIT");
   }
   using(var hNet=new FakeUpdateHandler((_,__)=>Task.FromException<System.Net.Http.HttpResponseMessage>(new System.Net.Http.HttpRequestException("offline")))){
    var r=UpdateChecker.CheckAsync("1.2.0",System.Threading.CancellationToken.None,hNet).GetAwaiter().GetResult();
    Check(r.State==UpdateState.Error&&r.ErrorCode=="NETWORK","update: network error -> NETWORK");
   }
   using(var hTo=new FakeUpdateHandler((_,__)=>Task.FromException<System.Net.Http.HttpResponseMessage>(new TaskCanceledException("timeout")))){
    var r=UpdateChecker.CheckAsync("1.2.0",System.Threading.CancellationToken.None,hTo).GetAwaiter().GetResult();
    Check(r.State==UpdateState.Error&&r.ErrorCode=="TIMEOUT","update: timeout -> TIMEOUT");
   }

   bool en0=L.En;
   try{
    foreach(bool en in new[]{false,true}){
     L.En=en;
     using var form=new MainForm(true);
     form.Show();Application.DoEvents();form.ApplyLanguage(en);form.SelectTab(4);Application.DoEvents();
     var states=new[]{
      new UpdateCheckResult{State=UpdateState.NotChecked,CurrentVersion="1.2.0"},
      new UpdateCheckResult{State=UpdateState.Checking,CurrentVersion="1.2.0"},
      new UpdateCheckResult{State=UpdateState.UpToDate,CurrentVersion="1.2.0"},
      new UpdateCheckResult{State=UpdateState.UpdateAvailable,CurrentVersion="1.2.0",LatestVersion="1.3.0",ReleaseUrl=UpdateChecker.ReleasesPageUrl},
      new UpdateCheckResult{State=UpdateState.UpdateAvailable,CurrentVersion="1.2.0",LatestVersion="1.3.0",ReleaseUrl=UpdateChecker.ReleasesPageUrl,AssetName="AntigravityGeminiDns-1.3.0-win-x64.zip",AssetUrl="https://github.com/narechiyaprincess/Antigravity-Gemini-DNS/releases/download/v1.3.0/AntigravityGeminiDns-1.3.0-win-x64.zip",ChecksumAssetName="SHA256SUMS.txt",ChecksumAssetUrl="https://github.com/narechiyaprincess/Antigravity-Gemini-DNS/releases/download/v1.3.0/SHA256SUMS.txt"},
      new UpdateCheckResult{State=UpdateState.AheadOfRelease,CurrentVersion="1.2.0",LatestVersion="1.1.0"},
      new UpdateCheckResult{State=UpdateState.Error,CurrentVersion="1.2.0",ErrorCode="NETWORK"}
     };
     foreach(var st in states){
      form.SetUpdateStateForTest(st);Application.DoEvents();
      var probs=form.InfoLayoutProblems();
      Check(probs.Count==0&&form.NavUpdateDotForTest==(st.State==UpdateState.UpdateAvailable),"update UI state "+st.State+" en="+en+": fits cleanly"+(probs.Count==0?"":" — "+string.Join("; ",probs)));
     }
    }
   }finally{L.En=en0;}
   RunT1StateSemanticsTests();
   RunUiPolishAndPoolTests();
  }
  static void RunUiPolishAndPoolTests(){
   bool en0=L.En;
   try{
    // Item 2: calm tooltip delays app-wide
    Check(Theme.TooltipInitialDelayMs>=800&&Theme.TooltipReshowDelayMs>=400,"UI polish: global tooltip delays are calm (>=800ms initial, >=400ms reshow)");
    using(var tip=Theme.CreateToolTip(9000)){
     Check(tip.InitialDelay==Theme.TooltipInitialDelayMs&&tip.ReshowDelay==Theme.TooltipReshowDelayMs&&tip.AutoPopDelay==9000,"UI polish: Theme.CreateToolTip applies calm initial/reshow delays");
    }
    // Item 6: exact Info text in RU and EN
    L.En=false;
    Check(MainForm.InfoTextFor(MainForm.BridgeScope.Core)=="Утилита для восстановления стабильного доступа к Antigravity, Gemini и поддерживаемым сервисам Google без перенаправления всего сетевого трафика.","UI polish: Info tab Russian text matches exact specification");
    L.En=true;
    Check(MainForm.InfoTextFor(MainForm.BridgeScope.Core)=="Utility for restoring stable access to Antigravity, Gemini, and supported Google services without redirecting all network traffic.","UI polish: Info tab English text matches specification");

    var bf=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
    foreach(bool en in new[]{false,true}){
     L.En=en;
     using var form=new MainForm(true);
     form.Show();form.ApplyLanguage(en);Application.DoEvents();
     // Item 3: titlebar shows AGDNS only, version label hidden
     var wTitle=(Label)typeof(MainForm).GetField("windowTitle",bf).GetValue(form);
     var wVer=(Label)typeof(MainForm).GetField("windowVersion",bf).GetValue(form);
     Check(wTitle.Text=="AGDNS"&&!wVer.Visible&&string.IsNullOrEmpty(wVer.Text),"UI polish: titlebar shows AGDNS without version label en="+en);

     var bridgeBtn=(Control)typeof(MainForm).GetField("bridge",bf).GetValue(form);
     var card=(Control)typeof(MainForm).GetField("profileSelect",bf).GetValue(form);
     var detLink=(LinkLabel)typeof(MainForm).GetField("detailsLink",bf).GetValue(form);
     var pagesArr=(Panel[])typeof(MainForm).GetField("pages",bf).GetValue(form);

     // Item 1 & Item 4 across states and DPIs
     foreach(int dpi in new[]{96,120,144,192}){
      UiSurfaceCheck.ChangeDpi(form,dpi);Application.DoEvents();
      foreach(string st in new[]{"idle","active-checked","active-unchecked","partial"}){
       form.SmokeState(st);Application.DoEvents();
       int pw=pagesArr[0].ClientSize.Width,ph=pagesArr[0].ClientSize.Height;
       int rightMargin=pw-bridgeBtn.Right;
       Check(bridgeBtn.Width<card.Width&&Math.Abs(bridgeBtn.Left-rightMargin)<=2,"UI polish: main bridge button is trimmed narrower than card and horizontally centered ("+st+", dpi="+dpi+", en="+en+", w="+bridgeBtn.Width+"<"+card.Width+")");
       Check(!detLink.Visible,"UI polish: detailsLink stays hidden on Bridge tab ("+st+", dpi="+dpi+", en="+en+")");
       bool clampedToSmallMonitor=pagesArr[0].AutoScrollMinSize.Height>ph+1;
       if(!clampedToSmallMonitor){
        Check(card.Bottom<=ph,"UI polish: profile card fits cleanly above nav bar ("+st+", dpi="+dpi+", en="+en+", bottom="+card.Bottom+"<="+ph+")");
       }
      }
     }

     // Item 7: Benchmark primary + collapsible reserve pool
     UiSurfaceCheck.ChangeDpi(form,96);
     form.SelectTab(1);Application.DoEvents();
     var bt=form.BenchForTest;
     int primaryCount=ProfileCatalog.BuiltIn.Profiles.Count(p=>!p.Reserve);
     int reserveCount=ProfileCatalog.BuiltIn.Profiles.Count(p=>p.Reserve);
     Check(primaryCount==10&&reserveCount==12,"DNS pool: 10 primary + 12 reserve profiles in catalog en="+en);
     Check(!bt.ReserveExpanded&&bt.HasReserve&&bt.DisplayRows.Length==primaryCount&&bt.Rows.Count(r=>r.Reserve)==reserveCount,"BenchTable: reserve pool starts collapsed showing 10 primary rows with 12 reserve ready en="+en);
     bt.ReserveExpanded=true;Application.DoEvents();
     Check(bt.ReserveExpanded&&bt.DisplayRows.Length==primaryCount+reserveCount,"BenchTable: reserve pool expands cleanly to all 22 profiles en="+en);
     bt.ReserveExpanded=false;Application.DoEvents();
     Check(!bt.ReserveExpanded&&bt.DisplayRows.Length==primaryCount,"BenchTable: reserve pool collapses cleanly back to primary pool en="+en);
    }
   }finally{L.En=en0;}
  }
  static void RunT1StateSemanticsTests(){
   bool en0=L.En;
   try{
    foreach(bool en in new[]{false,true}){
     L.En=en;
     using var form=new MainForm(true);
     form.JournalReader=()=>"";
     form.CatalogRevisionSource=()=>"synthetic-catalog";
     form.Show();form.ApplyLanguage(en);form.InitTrayForTest();Application.DoEvents();
     // A01: idle must have Gray tray (never Yellow due to !ServiceReady)
     form.SmokeState("idle");
     Check(form.TrayStateForTest==TrayState.Gray,"T1 A01 idle tray is Gray en="+en);
     // E02: checking must not duplicate title and subtitle
     form.SmokeState("checking");
     Check(!string.IsNullOrWhiteSpace(form.SubText)&&form.StatusText!=form.SubText,"T1 E02 checking subtitle differs from title en="+en);
     // E03 / A01: active-checked vs active-unchecked must be distinct in UI and tray
     form.SmokeState("active-checked");
     string chkSub=form.SubText,chkTrayStat=form.TrayTexts[1],chkTrayTip=form.TrayTexts[5];
     var chkInk=form.StatusInkForTest;var chkTray=form.TrayStateForTest;
     bool chkReady=form.ServiceReadyForTest;
     form.SmokeState("active-unchecked");
     Check(chkTray==TrayState.Green&&form.TrayStateForTest==TrayState.Yellow,"T1 A01 active-checked Green vs active-unchecked Yellow en="+en+" (chk="+chkTray+", unchk="+form.TrayStateForTest+", ready="+chkReady+")");
     Check(chkInk==Theme.Green&&form.StatusInkForTest!=Theme.Green,"T1 E03 active-checked ink Green vs active-unchecked non-Green en="+en);
     Check(chkSub!=form.SubText&&chkTrayStat!=form.TrayTexts[1]&&chkTrayTip!=form.TrayTexts[5],"T1 E03 active-checked and active-unchecked texts differ en="+en);
     // E04: partial, upgrade-available, alt-hosts
     form.SmokeState("partial");
     Check(form.TrayStateForTest==TrayState.Yellow&&form.StatusInkForTest==Theme.Amber,"T1 E04 partial is Amber/Yellow en="+en);
     form.SmokeState("alt-hosts");
     Check(form.TrayStateForTest==TrayState.Yellow&&form.StatusInkForTest==Theme.Amber,"T1 E04 alt-hosts is Amber/Yellow en="+en);
     form.SmokeState("upgrade-available");
     Check(form.FixVisible,"T1 E04 upgrade-available shows Fix CTA en="+en);
     // E09: recovery details separate catalog profile, journal record, and detected now
     form.SmokeState("recovery");form.SmokeDetails(null,true);
     string det=form.DetailsText;
     Check(det.Contains(L.T("Профиль каталога: "))&&det.Contains(L.T("Последняя запись журнала:"))&&det.Contains(L.T("Обнаружено сейчас:")),"T1 E09 recovery details separate sources en="+en);
     // T3 A05: overlay disables underlying page and Esc re-enables it
     var pagesField=(Panel[])typeof(MainForm).GetField("pages",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(form);
     Check(!pagesField[0].Enabled,"T3 A05 Details overlay traps underlying page en="+en);
     form.KeyForTest(Keys.Escape);Application.DoEvents();
     Check(!form.DetailsVisible&&pagesField[0].Enabled,"T3 A05 Esc closes overlay and restores underlying page en="+en);
     // T3 E01/A09: long error subtitles wrap with zero clipping and clean geometry
     foreach(string mode in new[]{"noprovider","conflict","recovery"}){
      form.SmokeState(mode);Application.DoEvents();
      Check(form.ContextFitsForTest&&form.MainGeometryProblems().Count==0,"T3 E01/A09 "+mode+" wraps cleanly without clipping en="+en);
     }
     // T5: W3C contrast ratios, adaptive ServicePicker, ReducedMotion & no ambientTimer
     double Lum(Color c){double Ch(byte v){double n=v/255d;return n<=.04045?n/12.92:Math.Pow((n+.055)/1.055,2.4);}return .2126*Ch(c.R)+.7152*Ch(c.G)+.0722*Ch(c.B);}
     double Ratio(Color a,Color b)=>(Math.Max(Lum(a),Lum(b))+.05)/(Math.Min(Lum(a),Lum(b))+.05);
     Check(Ratio(Theme.ActionOn,Theme.Accent)>=4.5&&Ratio(Theme.ActionOn,Theme.AccentHover)>=3.8&&Ratio(Theme.ActionOn,Theme.AccentPressed)>=4.5,"T5 contrast: Primary CTA >= 4.5:1 (hover >= 3.8:1)");
     Check(Ratio(Theme.ActionOn,Theme.Danger)>=4.5&&Ratio(Theme.ActionOn,Theme.DangerHover)>=4.5&&Ratio(Theme.ActionOn,Theme.DangerPressed)>=4.5,"T5 contrast: Danger CTA >= 4.5:1");
     Check(Ratio(Theme.Text,Theme.Raised)>=4.5&&Ratio(Theme.Text,Theme.NeutralHover)>=4.5&&Ratio(Theme.Text,Theme.NeutralPressed)>=4.5,"T5 contrast: Neutral CTA >= 4.5:1");
     Check(Ratio(Theme.Focus,Theme.Bg)>=3.0&&Ratio(Theme.Focus,Theme.Raised)>=3.0&&Ratio(Theme.ControlBorder,Theme.Field)>=3.0,"T5 contrast: FocusRing & ControlBorder >= 3.0:1");
     Check(!form.AmbientForTest,"T5 motion: LogoBox ambientTimer loop removed");
    }
   }finally{L.En=en0;}
  }
 }
}
