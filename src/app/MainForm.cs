using System;
using System.Collections.Generic;
using System.Diagnostics;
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
 public sealed partial class MainForm:Form {
  // Retired: the provider of a bridge that is still applied but is no longer in the catalog; shown so the field names the real provider, never connected again.
  sealed class ProfileItem{public string Name,Label,Template,Slot;public string SelectionId=>Custom?AppSettings.CustomProfileId:Name;public string[] Servers;public bool Custom=>false;public bool Experimental,Reserve,Retired;
   public ProfileSpec ToSpec()=>new ProfileSpec{Id=SelectionId,Slot=Slot,Template=Template,Servers=Servers,Custom=Custom,Experimental=Experimental,Reserve=Reserve};}
  const int W=1440,H=810,MinW=960,MinH=600,NavW=64,ChromeH=48,HeaderH=8,NavH=0,PageBottom=762;
  const int TabBridge=0,TabBench=1,TabPatch=2,TabSettings=3,TabInfo=4;
  const string Credit="@narechiyaprincess";
  [DllImport("uxtheme.dll",CharSet=CharSet.Unicode)]static extern int SetWindowTheme(IntPtr hwnd,string app,string ids);
  [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(IntPtr hwnd,int attr,ref int value,int size);

  bool hideOnStart;
  readonly AppSettings settings;   // a render run and the self-test start from defaults: the owner's own choices (browser, own provider, profile) must not change what they check
  readonly List<ProfileItem> profiles=new List<ProfileItem>();
  readonly Panel[] pages=new Panel[NavBar.Count];
  readonly ContextLabel subLabel=new ContextLabel();readonly Label statusLabel=new Label(),benchStatus=new Label();
  // The texts under the logo are kept as functions, so a change of language writes them again in the new language (no engine call, no state change).
  Func<string> titleFn,detailFn,benchFn,connectionOutcomeFn;
  static readonly Func<string> FindingProviderTitle=()=>L.T("Ищу рабочего провайдера…");

     // when set, replaces the profile line under the status (message text + one action from the code table)

  string addrSource="";   // Source of the active bridge addresses, shown in «Подробнее».
  readonly LogoBox bigLogo=new LogoBox();
  readonly PillButton bridge=new PillButton(),checkDnsBtn=new PillButton(),switchProfileBtn=new PillButton(),diagBtn=new PillButton(),doctorBtn=new PillButton(),copyBtn=new PillButton(),clearBtn=new PillButton(),benchRun=new PillButton();
  // Scope of the bridge on the main page (Antigravity / + Gemini / all of Google) and the language switch in the settings.
  readonly ServicePicker scopeSel=new ServicePicker();readonly Segmented langSel=new Segmented();
  RoundPanel settingsCardA,settingsCardB;bool scopeUpdating;readonly PathLabel prevCopy=new PathLabel();readonly PillButton prevDelete=new PillButton();readonly LinkRow browserRow=new LinkRow(),langRow=new LinkRow(),resetSettingsRow=new LinkRow(),geoRow=new LinkRow();
  readonly PillSelect profileSelect=new PillSelect();
  // Ping of the working bridge (shown in the profile field): measured in the background, read-only; never while an operation runs.
  SpeedResult speed;bool speedRunning;string speedKey;
  // Pings of the profiles the list measured (by DoH template): read-only, in the background, at most once per BridgeSpeed.Fresh; shown for a few minutes.
  readonly Dictionary<string,SpeedResult> pings=new Dictionary<string,SpeedResult>(StringComparer.OrdinalIgnoreCase);bool pingsRunning;
  readonly HashSet<string> pingPending=new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // templates being measured now: their rows show an ellipsis instead of a dash
  System.Windows.Forms.Timer pingTimer;
  static readonly TimeSpan PingShown=TimeSpan.FromMinutes(5);string[] activeServers=new string[0],activeTargets=new string[0];string activeTemplate;
  readonly IReadOnlyUiServices readUi;
  readonly IDiagnosticUiServices diagnosticUi;

  // "Подробнее": one in-window panel for provider notes, the last operation's text/action and the manual recovery steps (instead of tooltips).
  RoundPanel detailsPanel,detailsBody;TextBox detailsBox;DarkVScrollBar detailsScroll;Label detailsTitle;readonly PillButton detailsClose=new PillButton(),detailsCopy=new PillButton(),detailsResolve=new PillButton();
  LinkLabel detailsLink;string lastCode="",lastInstruction;bool checksPassed,recoveryNeeded,altHostsActive,hasConflictBackup;bool evidenceUncertain;long evidenceSerial;DateTime networkEvidenceUtc;
  readonly ToggleRow tgFailover=new ToggleRow(),tgAutoUpdate=new ToggleRow(),tgGuard=new ToggleRow(),tgGeo=new ToggleRow();   // «Настройки» / «Программа»
  bool killSwitchActive,guardUpdating;
  readonly ToggleRow tgAutostart=new ToggleRow(),tgCloseTray=new ToggleRow(),tgQuiet=new ToggleRow(),tgNotify=new ToggleRow(),tgElevated=new ToggleRow();
  HealthOptions healthOptions;
  readonly RichTextBox logBox=new RichTextBox();
  readonly NavBar nav=new NavBar();
  readonly BenchTable bench=new BenchTable();
  readonly System.Windows.Forms.Timer benchTimer=new System.Windows.Forms.Timer{Interval=400};
  NotifyIcon tray;ToolStripMenuItem trayToggle,trayStatus,trayFix,trayOpen,trayExit;string detailsProfile,detailsExtra;Icon iconOn,iconOff,trayOn,trayOff;
  readonly Dictionary<(bool Active,TrayState State),Icon> trayDots=new Dictionary<(bool,TrayState),Icon>();   // the tray icon per state, made once and reused (GDI handles are few)
  // 1.5-1 tray health check (read-only, no UAC; "Починить" is always the user's click) and 1.5-2 support report.
  readonly PillButton fixBtn=new PillButton(),reportBtn=new PillButton();
  // another catalog profile that passed the check when the current one has no usable address; offered, never applied by itself.
  SwitchOffer offer;readonly PillButton altBtn=new PillButton();
  readonly FailoverGuard failover=new FailoverGuard();   // in memory: the cooldown and the offer limit restart with the program
  HealthScheduler healthSched;HealthMonitor healthMon;HealthReport health,lastCheck;System.Windows.Forms.Timer healthTimer;CancellationTokenSource healthCts;RouteWatcher routeWatcher;bool healthRunning;string lastNotifiedCode;long providerEvidenceRevision=-1;
  OperationHistory history;
  (int Code,string Output) lastDiagnosis=(-1,null);
  CancellationTokenSource currentCts,benchCts;
  string last="";bool busy,needsRestore,known,isActive,exiting,autostartUpdating,benchRunning;DateTime lastStatus=DateTime.MinValue,benchStarted,benchCooldownUntil=DateTime.MinValue;
  BenchRun lastBench;bool lastBenchStale;int benchDone;string benchNetwork;

  // The live journal read is fixed; the stand supplies its override through an erased partial.

  // The user's own operation settles the state: a stale drift (or a disconnect the automation would undo) must not linger.

  ProfileItem Current=>profiles[Math.Max(0,Math.Min(profiles.Count-1,profileSelect.SelectedIndex))];

  string DisplayProfile(string id)=>profiles.FirstOrDefault(p=>p.SelectionId==id)?.Name??id;

  void BuildProfiles(){
   profiles.Clear();
   foreach(var p in ProfileCatalog.BuiltIn.Profiles)profiles.Add(new ProfileItem{Name=p.Id,Label=p.Label+(p.Experimental?L.T("  ·  эксп."):p.Reserve?L.T("  ·  резерв"):""),Slot=p.Slot,Servers=p.Servers,Template=p.Template,Experimental=p.Experimental,Reserve=p.Reserve});
   profileSelect.Items.Clear();foreach(var p in profiles)profileSelect.Items.Add(p.Label);
   profileSelect.IsReserve=i=>i>=0&&i<profiles.Count&&profiles[i].Reserve;
   RebuildBenchRows();
  }
  int AddRetiredItem(string name,string template){
   int at=profiles.FindIndex(p=>p.Retired&&p.Template==template);if(at>=0)return at;
   profiles.Add(new ProfileItem{Name=name,Label=name+L.T("  ·  вне каталога"),Template=template,Servers=new string[0],Experimental=true,Retired=true});profileSelect.Items.Add(profiles[^1].Label);
   Log("Мост подключён через «"+name+"», которого больше нет в каталоге. Его можно отключить; для нового подключения выберите другой профиль.");
   return profiles.Count-1;
  }
  void DropRetiredItems(){BuildProfiles();int i=profiles.FindIndex(p=>p.SelectionId==settings.Profile);profileSelect.SetSelectedSilently(i<0?0:i);}
  // a custom profile needs only the DoH URL. The name defaults to the host; IPs are an optional advanced field (without them the addresses are found at connect time).
  internal static bool TryParseCustom(string name,string servers,string template,out string[] srv,out string tmpl,out string error,out string finalName){
   srv=null;tmpl=null;error=null;finalName=null;
   if(!Uri.TryCreate((template??"").Trim(),UriKind.Absolute,out var uri)||uri.Scheme!=Uri.UriSchemeHttps||IPAddress.TryParse(uri.IdnHost,out _)){error=L.T("DoH-ссылка должна начинаться с https:// и содержать имя хоста, а не IP.");return false;}
   string nm=string.IsNullOrWhiteSpace(name)?uri.IdnHost:name.Trim();
   if(nm.Length>28||nm.Any(c=>char.IsControl(c)||c=='"')){error=L.T("Название не должно быть длиннее 28 символов и содержать кавычки или управляющие символы.");return false;}
   var parts=(servers??"").Split(new[]{',',';',' ','\r','\n'},StringSplitOptions.RemoveEmptyEntries);
   if(parts.Length>4){error=L.T("Можно указать не больше 4 IP-адресов.");return false;}
   var list=new List<string>();
   foreach(var p in parts){if(!IPAddress.TryParse(p.Trim('[',']'),out var ip)||!Program.PublicIp(ip.ToString())){error=L.T("Неверный или непубличный IP-адрес: ")+p;return false;}list.Add(ip.ToString());}
   srv=list.ToArray();tmpl=uri.AbsoluteUri;finalName=nm;return true;
  }

  Label MakeLabel(string text,Color color,Font font,Rectangle r,ContentAlignment a=ContentAlignment.TopLeft){return new Label{Text=text,ForeColor=color,Font=font,BackColor=Color.Transparent,AutoSize=false,Bounds=r,TextAlign=a};}
  RoundPanel Card(Panel page,int x,int y,int w,int h){var c=new RoundPanel{Bounds=new Rectangle(x,y,w,h)};page.Controls.Add(c);return c;}
  void Btn(Control parent,PillButton b,string text,Rectangle r,Color fill,Action onClick){b.Text=text;b.Bounds=r;b.SetFill(fill);parent.Controls.Add(b);b.Click+=(_,__)=>{try{onClick();}catch(Exception e){MessageBox.Show(this,e.Message,Text);}};}
  void BtnAsync(Control parent,PillButton b,string text,Rectangle r,Color fill,Func<Task> onClick){b.Text=text;b.Bounds=r;b.SetFill(fill);parent.Controls.Add(b);b.Click+=async(_,__)=>{try{await onClick();}catch(Exception e){MessageBox.Show(this,e.Message,Text);}};}

  MainForm(IUiSession session,bool startHidden) {
   PerfLog.Mark("form ctor begin");windowSession=session??throw new ArgumentNullException(nameof(session));settings=windowSession.LoadSettings()??throw new InvalidOperationException("UI_SESSION_SETTINGS_REQUIRED");string loadedProfile=settings.Profile;settings.NormalizeProfileIdentity();UiDiag.Enabled=windowSession.Interactive;hideOnStart=startHidden&&windowSession.Interactive&&settings.StartHidden;
   if(windowSession.Interactive){Program.Core=settings.Core||!(settings.EffectiveCore||settings.Gemini||settings.Google||settings.Discord);Program.Gemini=settings.Gemini;Program.Ide=settings.Ide;Program.Cli=settings.Cli;Program.Google=settings.Google;Program.Discord=settings.Discord;Program.KillSwitchEnabled=settings.GuardClaude;L.En=settings.Language=="en";}
   browserUi=windowSession.CreateBrowserServices()??throw new InvalidOperationException("UI_SESSION_BROWSER_REQUIRED");
   readUi=windowSession.CreateReadOnlyServices()??throw new InvalidOperationException("UI_SESSION_READ_REQUIRED");
   diagnosticUi=windowSession.CreateDiagnosticServices(ShowReportPreview)??throw new InvalidOperationException("UI_SESSION_DIAGNOSTIC_REQUIRED");

   Motion.RefreshFromSystem(windowSession.Interactive);   // smoke renders and self-tests see final states; Windows "Show animations" off = no motion
   if(windowSession.Interactive)Microsoft.Win32.SystemEvents.UserPreferenceChanged+=OnUserPreferenceChanged;
   history=new OperationHistory(windowSession.HistoryPath);
   SuspendLayout();
   AutoScaleDimensions=new SizeF(96f,96f);AutoScaleMode=AutoScaleMode.Dpi;
   Text="AI DNS";FormBorderStyle=FormBorderStyle.None;MaximizeBox=false;SizeGripStyle=SizeGripStyle.Hide;ClientSize=new Size(W,H);BackColor=Theme.Bg;ForeColor=Theme.Text;Font=Theme.F(10);StartPosition=FormStartPosition.CenterScreen;DoubleBuffered=true;
   // A render or self-test window opens off the visible desktop and never activates: the cursor, a click or the focus of whoever works at the
   // computer must not hover, scroll or press anything in it (that made UI checks fail at random). Rendering uses DrawToBitmap, not the screen.
   windowSession.ConfigureWindow(this);
   iconOn=Branding.IconSet(true);iconOff=Branding.IconSet(false);Icon=iconOff;

   // No page has a header: the bar below says where you are, and the logo is on the main page and in the window icon.
   for(int i=0;i<pages.Length;i++){pages[i]=i==TabBridge?new BridgeHeroPage{BackColor=Theme.Bg}:new Panel{BackColor=Theme.Bg};pages[i].HandleCreated+=(sender,__)=>{try{SetWindowTheme(((Control)sender).Handle,"DarkMode_Explorer",null);}catch{}};Controls.Add(pages[i]);}
   var av=typeof(Program).Assembly.GetName().Version;
   nav.Vertical=true;nav.VersionText="v"+(av!=null?av.Major+"."+av.Minor+"."+av.Build:"1.5.0");nav.Bounds=new Rectangle(0,0,NavW,H);Controls.Add(nav);BuildChrome();
   Resize+=(_,__)=>{if(IsHandleCreated&&!fixingWindow)FitServiceViewport();};
   BuildProfiles();BuildMain(pages[TabBridge]);BuildBench(pages[TabBench]);BuildSettings(pages[TabSettings]);BuildLogs();BuildPatch(pages[TabPatch]);BuildInfo(pages[TabInfo]);BuildDetails();BuildBrowserPanel();BuildAppDetail();BuildExitLagHome();RebuildCustomAppButtons();BuildServiceStatus(pages[TabBridge]);
   RememberPageWidths();ApplyTab();

   int idx=profiles.FindIndex(p=>p.SelectionId==settings.Profile);
   if(idx<0){
    settings.Profile=ProfileCatalog.BuiltIn.Default;
    idx=profiles.FindIndex(p=>p.SelectionId==settings.Profile);
   }
   profileSelect.SetSelectedSilently(idx<0?0:idx);UpdateDetailsText();
   if(settings.Profile!=loadedProfile&&!string.IsNullOrWhiteSpace(loadedProfile))Log("Профиль «"+loadedProfile+"» недоступен; выбран «"+settings.Profile+"».");
   profileSelect.SelectedIndexChanged+=async(_,__)=>{string prevId=settings.Profile;int prevIdx=profiles.FindIndex(p=>p.SelectionId==prevId);offer=null;connectionOutcomeFn=null;lastCheck=null;if(health?.Code==HealthMonitor.ProviderDown)health=null;settings.Profile=Current.SelectionId;SaveSettings();UpdateDetailsText();MarkSelectedRow();LogProfileNotes(Current);await ApplyChosenProfileAsync(prevIdx,prevId);};
   nav.SelectedChanged+=(_,__)=>{MarkSelectedRow();ApplyTab();};

   if(windowSession.Interactive&&string.IsNullOrWhiteSpace(settings.AutostartPath))AutostartHelper.RepointIfMissing(Environment.ProcessPath);
   try{autostartUpdating=true;tgAutostart.Checked=AutostartHelper.IsEnabled(AutostartExe);}catch{tgAutostart.Checked=false;}finally{autostartUpdating=false;}
   UpdateAutostartNote();
   tgCloseTray.Checked=settings.CloseToTray;tgQuiet.Checked=settings.StartHidden;tgNotify.Checked=settings.Notify;scopeSel.SetOn(Program.Core,Program.Gemini,Program.Cli,Program.Ide,Program.Google,Program.Discord);langSel.SelectedIndex=L.En?1:0;
   tgAutostart.CheckedChanged+=(_,__)=>OnAutostartToggled();
   elevatedBackend=windowSession.CreateElevatedBackend();InitializeElevatedBackendForTests();tgElevated.CheckedChanged+=(_,__)=>OnElevatedToggled();RefreshElevatedStartup();
   tgCloseTray.CheckedChanged+=(_,__)=>{settings.CloseToTray=tgCloseTray.Checked;SaveSettings();};
   tgQuiet.CheckedChanged+=(_,__)=>{settings.StartHidden=tgQuiet.Checked;SaveSettings();};
   tgNotify.CheckedChanged+=(_,__)=>{settings.Notify=tgNotify.Checked;SaveSettings();};
   scopeSel.SelectionChanged+=(_,__)=>OnScopeSelected();
   langSel.SelectedIndexChanged+=(_,__)=>OnLanguageSelected();
   benchTimer.Tick+=(_,__)=>UpdateBenchStatus();
   bench.RowClicked+=r=>InspectBenchRow(r);   // inspecting a benchmark row never mutates settings or active DNS
   if(windowSession.Interactive)LoadBenchHistory();

   ResumeLayout(false);
   if(windowSession.InitiallyKnown)known=true;
   UpdateButtons();
   if(windowSession.Interactive){
    InitTray();Log("Приложение запущено");ShowJournalHint();ShowCrashNotice();ShowUpdateNotice();InitHealth();RestoreWindowPosition();
    _=Task.Run(()=>UpdateChecker.CleanupStaleStageDirectories());
    startupTimer=new System.Windows.Forms.Timer{Interval=50};startupTimer.Tick+=async(_,__)=>{var st=startupTimer;startupTimer=null;if(st!=null){st.Stop();st.Dispose();}if(IsDisposed||Disposing)return;await RefreshStatus();if(!patchScanned)_=ScanPatchAsync();_=RefreshEnvironmentBannerAsync();_=MeasureProfilesAsync(false);_=CheckUpdatesOnLaunchAsync();};startupTimer.Start();
    Activated+=async(_,__)=>{UpdatePrecisionProfile();_=MeasureProfilesAsync(false);if(!busy&&(DateTime.UtcNow-lastStatus).TotalSeconds>20)await RefreshStatus();};
    // the pings of the card and the list are kept current while the window is on screen (each one is measured again only once it is older than BridgeSpeed.Fresh)
    pingTimer=new System.Windows.Forms.Timer{Interval=60000};pingTimer.Tick+=(_,__)=>{if(!Visible||WindowState==FormWindowState.Minimized)return;_=MeasureProfilesAsync(false);if(isActive)_=MeasureSpeedAsync(false);};pingTimer.Start();   // the card's "N min ago" is recomputed when the window comes back
   }else windowSession.InitializePresentation(this);
   FormClosing+=OnFormClosing;PerfLog.Mark("form ctor end");
  }

  void ApplyTab(){
   var tabClock=PerfLog.On?Stopwatch.StartNew():null;int sel=nav.Selected;if(diagnosticPanel!=null){doctorCts?.Cancel();diagnosticPanel.Visible=false;}if(logsPanel!=null)logsPanel.Visible=false;if(detailsPanel!=null)detailsPanel.Visible=false;if(appDetailPanel!=null)CloseAppDetail();if(browserPanel!=null)CloseBrowserPanel(false);LeaveOverlayFocus();
   float s=LayoutScale;   // layout units were scaled by AutoScale after construction
   int pageW=Math.Max(1,(int)Math.Round((W-NavW)*s));
   for(int i=0;i<pages.Length;i++){
    pages[i].Visible=i==sel;
    pages[i].Bounds=i==TabBridge?new Rectangle((int)Math.Round(NavW*s),(int)Math.Round(ChromeH*s),pageW,(int)Math.Round((PageBottom+HeaderH)*s)):new Rectangle((int)Math.Round(NavW*s),(int)Math.Round((ChromeH+HeaderH)*s),pageW,(int)Math.Round((PageBottom-HeaderH)*s));
   }
   FitServiceViewport();
   if(sel==TabPatch)OnPatchTabEntered();
   if(tabClock!=null){long ms=tabClock.ElapsedMilliseconds;PerfLog.Mark("tab "+sel+" applied in "+ms+" ms");EventHandler idle=null;idle=(_,__)=>{Application.Idle-=idle;PerfLog.Mark("tab "+sel+" idle after "+tabClock.ElapsedMilliseconds+" ms");};Application.Idle+=idle;}
  }

  // pages

  // One dense block under the logo: the main button, the profile field, the levels; each field has its caption right above it, with equal gaps.
  // The gap (Theme.SectionGap) is the same above the profile caption, above the levels' caption and above the secondary button; a caption sits CapGap above its field.
  const int HeroY=6,LogoY=14,LogoS=56,StatusY=74,MainY=120,MainH=36,HeroStripH=46,MainMinW=236,CapH=14,CapGap=4,FieldH=Theme.FieldHeight,ScopeCapY=228,ScopeY=ScopeCapY+CapH+CapGap,ScopeH=108,ProfileCapY=ScopeY+ScopeH+10,ProfileY=ProfileCapY+CapH+CapGap,SecondY=518,SecondH=22,ProfileCardH=SecondY-6-ProfileY,ProfileCardFullH=168,CardHeaderH=36;   // ExitLag-style 2x2 cards layout
  readonly Label profileCaption=new MetricLabel(),scopeCaption=new MetricLabel();

  // benchmark tab
  readonly List<BenchRow> benchRows=new List<BenchRow>();

  // the row of the profile in use gets the accent outline (the same colour as its card on the main page)

  // One way to pick a profile from anywhere (the list on the main page, a row of the measurement): the choice is saved,
  // and a connected bridge moves to it at once (the same native apply as «Подключить мост»).

  // Used by --ui-smoke --states: puts the main page into a given state without touching the system, so each state can be rendered and inspected.

  // DrawToBitmap of the form skips the overlay panel; paint it on top of the form snapshot so the details panel can be inspected like every other state.

  // Used by --ui-smoke --bench: runs the real benchmark through the real UI path and pumps messages until it ends.

  // own provider: a panel over the window, like «Подробнее»

  // Info tab fields live in MainForm.Info.cs.

  // Every label of the page must show all of its text inside its card, and the cards must neither overlap nor leave the page's width: the list of what does not.

  // "Подробнее": provider notes, last operation, manual recovery steps (replaces long tooltips)

  // What the footer link used to show for a healthy bridge (the provider's notes and known issues, its DoH address and pinned servers) is written to the log whenever
  // a profile is chosen, so it stays readable without a permanent link on the main page.

  // The Telegram app when it is installed (tg://), the browser otherwise.

  // What goes through the bridge: any of Antigravity, Gemini and the browser (Google suffixes), in any combination; the hosts and suffixes themselves come from the catalog
  [Flags]internal enum BridgeScope{None=0,Core=1,Gemini=2,Google=4,Ide=8,Cli=16,Discord=32,CoreGemini=Core|Gemini,CoreGoogle=Core|Google,GeminiGoogle=Gemini|Google,All=Core|Gemini|Google|Ide|Cli|Discord}

  // The names on the picker: the browser carries its own short name once the user has told which one it is.

  // A new scope with no bridge: only the next connect changes. With a working bridge the choice is applied at once, as the ordinary connect (compensated switch):
  // the picker shows that it is busy and ignores clicks, a failure puts the picker back and says why in the usual way, and the old bridge stays.
  // Switching the browser on asks first which browser the user uses (a browser with its own secure DNS skips the bridge); backing out puts the picker back.
  bool scopeApplying;

  // The scope of the bridge that exists is the journal's (a plain file, readable without elevation). No journal or a restored one: the selector keeps the user's choice.

  // language: the whole window follows it at once; switching rewrites every text of the window, the tray and the tooltips, nothing restarts

  // Static texts are exchanged through the dictionary (every control that holds a plain phrase); the texts that are built from state are made again by their own
  // functions (status, line under it, buttons, tray, the rows of settings, the benchmark note, the open panels). The log keeps its Russian technical lines.

  // A control's own phrase, when it is one the dictionary knows, is written in the new language; anything built from state is left to the functions above.

  // the selection becomes v, as one change of the picker

  // Autostart: only the switch turns it on, and it always names the running exe; no question, no copy
  // The switch is on when the entry names this exe. An entry that names another file (a copy elsewhere) shows the switch off with a note; turning it on moves the entry
  // here without asking and remembers the other file, which the row «Прежняя копия» offers to delete (the user confirms; nothing is deleted by itself).
  readonly LinkRow autostartRow=new LinkRow();
  // The file autostart runs: the one the user chose, else this copy.

  // The row under the switch takes room from the cards below it; positions are set in pixels from the layout units.
  bool settingsLayingOut;

  // startup with administrator rights: one Windows confirmation creates a logon task for a protected copy; off = the task is deleted
  readonly IElevatedStartupBackend elevatedBackend;ElevatedStartupInfo elevatedInfo;bool elevatedUpdating,elevatedBusy;int elevatedRevision;

  // want = administrator startup on/off. fromAutostartOff: the main autostart switch was turned off, so nothing may start at logon at all.

  // Scrolls the settings page to its footer (or back to the top) and returns the scroll offset the card bounds now include.

  // tray / lifecycle

  // A short confirmation on the button itself instead of a dialog.
  // The original label is held only while a flash runs, and it comes back in the language the window has then (the language may change meanwhile).

  RegisteredWaitHandle showRegistration;

  // state

  internal float LayoutScale=>IsHandleCreated?DeviceDpi/96f:1f;

  readonly CancellationTokenSource lifeCts=new CancellationTokenSource();
  bool checking,refreshing;int opSerial;
  string seenNetwork;
  bool reportRunning;CancellationTokenSource reportCts;
 }
}
