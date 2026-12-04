using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 public sealed partial class MainForm {
  internal static readonly Point SmokeLocation=new Point(-4000,-4000);
  sealed class SyntheticUiSession:IUiSession {
   readonly int missing;
   internal SyntheticUiSession(int missing=0){this.missing=missing;}
   public bool Interactive=>false;
   public bool AcceptSyntheticMeasurements=>true;
   public bool InitiallyKnown=>true;
   public bool ShowWithoutActivation=>true;
   public AppSettings LoadSettings()=>missing==4?null:new AppSettings{NoSave=true};
   public string HistoryPath=>Path.Combine(Path.GetTempPath(),"agdns-smoke-history-"+Guid.NewGuid().ToString("N")+".json");
   public Point FitLocation(Point fitted)=>SmokeLocation;
   public string NetworkRevision()=>"synthetic-network";
   public void ConfigureWindow(MainForm form){form.StartPosition=FormStartPosition.Manual;form.Location=SmokeLocation;form.ShowInTaskbar=false;}
   public void InitializePresentation(MainForm form){form.known=true;form.Title(()=>L.T("Мост отключён"));form.Log("Готов к работе");form.Log("Профиль: "+form.Current.Name);}
   public IBrowserUiServices CreateBrowserServices()=>missing==1?null:new FakeBrowserUiServices{BrowserEnvironment=SmokeBrowsers()};
   public IReadOnlyUiServices CreateReadOnlyServices()=>missing==2?null:new FakeReadOnlyUiServices();
   public IDiagnosticUiServices CreateDiagnosticServices(Action<string> preview)=>missing==3?null:new FakeDiagnosticUiServices();
   public IElevatedStartupBackend CreateElevatedBackend()=>null;
  }
  public MainForm(bool smoke=false,bool startHidden=false):this(smoke?new SyntheticUiSession():new LiveUiSession(),startHidden){}
  internal bool SessionIsSyntheticForTest=>windowSession is SyntheticUiSession;
  internal bool SessionNoSaveForTest=>settings.NoSave;
  internal bool SessionServicesForTest=>browserUi is FakeBrowserUiServices&&readUi is FakeReadOnlyUiServices&&diagnosticUi is FakeDiagnosticUiServices&&elevatedBackend==null;
  internal bool SessionReadAdmissionForTest=>!readUi.CanMeasure&&!readUi.CanReadStatus&&!diagnosticUi.CanRunDoctor;
  internal bool SessionBackgroundAbsentForTest=>tray==null&&pingTimer==null&&healthTimer==null&&healthCts==null&&!hideOnStart;
  internal string SessionNetworkForTest()=>NetworkRevisionForEvidence();
  internal static bool SessionRejectsMissingForTest(int missing){
   string expected=missing switch{1=>"UI_SESSION_BROWSER_REQUIRED",2=>"UI_SESSION_READ_REQUIRED",3=>"UI_SESSION_DIAGNOSTIC_REQUIRED",4=>"UI_SESSION_SETTINGS_REQUIRED",_=>throw new ArgumentOutOfRangeException(nameof(missing))};
   try{using var form=new MainForm(new SyntheticUiSession(missing),false);return false;}catch(InvalidOperationException ex){return ex.Message==expected;}
  }
  internal static bool SessionRejectsNullForTest(){try{using var form=new MainForm((IUiSession)null,false);return false;}catch(ArgumentNullException){return true;}}
 }
}
