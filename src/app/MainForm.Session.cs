using System;
using System.Drawing;

namespace AntigravityGeminiDns {
 public sealed partial class MainForm {
  // Construction policy is private and immutable. The product only creates the live session;
  // the stand implements its isolated environment in its own partial, before any UI work starts.
  interface IUiSession {
   bool Interactive {get;}
   bool AcceptSyntheticMeasurements {get;}
   bool InitiallyKnown {get;}
   bool ShowWithoutActivation {get;}
   AppSettings LoadSettings();
   string HistoryPath {get;}
   Point FitLocation(Point fitted);
   string NetworkRevision();
   void ConfigureWindow(MainForm form);
   void InitializePresentation(MainForm form);
   IBrowserUiServices CreateBrowserServices();
   IReadOnlyUiServices CreateReadOnlyServices();
   IDiagnosticUiServices CreateDiagnosticServices(Action<string> preview);
   IElevatedStartupBackend CreateElevatedBackend();
  }
  sealed class LiveUiSession:IUiSession {
   public bool Interactive=>true;
   public bool AcceptSyntheticMeasurements=>false;
   public bool InitiallyKnown=>false;
   public bool ShowWithoutActivation=>false;
   public AppSettings LoadSettings()=>AppSettings.Load();
   public string HistoryPath=>null;
   public Point FitLocation(Point fitted)=>fitted;
   public string NetworkRevision()=>EvidenceContext.NetworkRevision();
   public void ConfigureWindow(MainForm form){}
   public void InitializePresentation(MainForm form){}
   public IBrowserUiServices CreateBrowserServices()=>new LiveBrowserUiServices();
   public IReadOnlyUiServices CreateReadOnlyServices()=>new LiveReadOnlyUiServices();
   public IDiagnosticUiServices CreateDiagnosticServices(Action<string> preview)=>new LiveDiagnosticUiServices(preview);
   public IElevatedStartupBackend CreateElevatedBackend()=>new LiveElevatedStartupBackend();
  }
  readonly IUiSession windowSession;
#if !TESTS
  public MainForm(bool startHidden=false):this(new LiveUiSession(),startHidden){}
#endif
 }
}
