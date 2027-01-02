using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 public sealed partial class MainForm {
  internal string PrecisionMetricsForTest(BenchRun run){lastBench=run;UpdatePrecisionProfile();return profileTelemetry.Summary;}
  internal long[] PrecisionTrendForTest(IEnumerable<BenchRun> history){benchHistory=history.ToList();UpdatePrecisionProfile();return profileTelemetry.Trend;}
  internal ProfileSpec PrecisionProfileForTest=>Current.ToSpec();
  internal bool ProfileCardForTest=>profileTelemetry.Parent==profileSelect&&profileSelect.ClientRectangle.Contains(profileTelemetry.Bounds)&&scopeSel.Bottom<profileSelect.Top;
  internal bool AdaptiveViewportForTest=>nav.Left>=0&&nav.Right<=NativeClientSizeForTest.Width&&nav.Bottom<=NativeClientSizeForTest.Height&&profileSelect.Right<=pages[TabBridge].ClientSize.Width&&scopeSel.Right<=pages[TabBridge].ClientSize.Width&&!pages[TabBridge].HorizontalScroll.Visible;
  internal bool AdaptiveActionsReachableForTest(){
   var page=pages[TabBridge];bool fits=true;
   foreach(Control control in new Control[]{bridge,scopeSel,profileSelect,profileTelemetry,detailsLink}){
    if(!control.Visible)continue;
    page.ScrollControlIntoView(control);Application.DoEvents();
    var bounds=page.RectangleToClient(control.RectangleToScreen(control.ClientRectangle));
    if(control.Height<=page.ClientSize.Height&&(bounds.Top<0||bounds.Bottom>page.ClientSize.Height+1))fits=false;
   }
   page.AutoScrollPosition=Point.Empty;UpdateButtons();return fits;
  }
  internal bool AmbientForTest=>false;
  internal bool PrecisionHitRegionForTest=>!bridge.OrbitToggle&&windowMark.Visible;
  internal (string text,Color dot) Stage01ProviderStatusForTest=>ProviderStatus();
  internal TelemetryData Stage01TelemetryForTest=>profileTelemetry.Data;
  internal int TelemetryWidthForTest=>profileTelemetry.Width;
  internal void Stage01ClickMetricsForTest()=>profileTelemetry.ClickForTest();
  internal void Stage01ClickBenchmarkForTest()=>nav.Selected=TabBench;
  internal int Stage01TabForTest=>nav.Selected;
  internal bool Stage01NeutralCardForTest=>!profileSelect.AccentBorder;
  internal bool Stage01BrowserReadOnlyForTest=>browserRow.TabStop&&browserRow.ShowChevron&&browserRow.AccessibleRole==AccessibleRole.Link;
  internal void ClickBrowserChangeForTest()=>browserRow.ClickForTest();
  internal bool Stage01QuietEnabledForTest=>tgQuiet.Enabled;
  internal bool Stage01AutostartFileHiddenForTest=>autostartRow.Parent==null;
  internal bool Stage01OnlyOneBridgeActionForTest=>MainButtons.Count(b=>b.Visible)==1;
  internal bool Stage01SingleDiagnosticEntryForTest=>serviceDoctor.Parent==logsPanel&&doctorBtn.Parent==null&&!OpenBenchmarkLinkForTest;
  internal void Stage01SetBenchmarkForTest(BenchRun run){lastBench=run;lastBenchStale=false;benchNetwork=BenchmarkContext();UpdateBenchButtons();}
  internal void Stage01SelectBestForTest()=>SelectBestProfile();
  internal bool Stage01MenuFitsForTest(){
   var viewport=pages[TabBridge].RectangleToScreen(pages[TabBridge].ClientRectangle);var anchor=profileSelect.RectangleToScreen(profileSelect.ClientRectangle);
   int row=(int)Math.Round(34*LayoutScale),gap=(int)Math.Round(4*LayoutScale),desired=profileSelect.Items.Count*row+(int)Math.Round(8*LayoutScale)+4;
   var popup=PillSelect.PopupBounds(viewport,anchor,profileSelect.Width,desired,gap);
   return viewport.Contains(popup)&&popup.Height<=desired&&popup.Width<=profileSelect.Width;
  }
 }
}
