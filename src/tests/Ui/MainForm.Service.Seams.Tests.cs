using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 public sealed partial class MainForm {
  internal PillButton BridgeActionForTest=>bridge;
  internal bool ContextFitsForTest=>ContextTextHeight()<=subLabel.Height;
  internal bool MainEdgesForTest=>scopeSel.Left==profileSelect.Left&&scopeSel.Right==profileSelect.Right&&Math.Abs(bridge.Left+bridge.Width/2-profileSelect.Left-profileSelect.Width/2)<=2;
  internal bool ServiceReadyForTest=>ServiceReady;
  internal string ServiceKeyboardDiagnosticsForTest{get;private set;}
  internal bool ServiceKeyboardForTest(){
   Activate();bridge.Select();Application.DoEvents();
   // Native foreground focus can move to another verification window. The
   // form's ActiveControl still records the actual WinForms keyboard route.
   // When this form owns native focus, also require the destination to own it.
   bool At(Control control)=>ActiveControl==control&&(!ContainsFocus||control.Focused);
   bool primary=At(bridge);string start=$"primary={primary}, active={ActiveControl?.GetType().Name}, native={ContainsFocus}/{bridge.Focused}";
   bool next=SelectNextControl(bridge,true,true,true,false);bool services=At(scopeSel);
   bool profileNext=SelectNextControl(scopeSel,true,true,true,false);bool profile=At(profileSelect);
   bool previous=SelectNextControl(profileSelect,false,true,true,false);bool back=At(scopeSel);
   ServiceKeyboardDiagnosticsForTest=$"{start}; next={next}/{services}; profile={profileNext}/{profile}; reverse={previous}/{back}; active={ActiveControl?.GetType().Name}, native={ContainsFocus}/{scopeSel.Focused}; tabs={bridge.TabIndex}/{scopeSel.TabIndex}/{profileSelect.TabIndex}, stops={bridge.TabStop}/{scopeSel.TabStop}/{profileSelect.TabStop}";
   return primary&&next&&services&&profileNext&&profile&&previous&&back&&scopeSel.AccessibleName==L.T("Сервисы")&&serviceDoctor.Parent==logsPanel;
  }
  internal bool ServiceScrollReachableForTest(){
   FitServiceViewport();var page=pages[TabBridge];page.ScrollControlIntoView(profileSelect);Application.DoEvents();
   var actual=page.RectangleToClient(profileSelect.RectangleToScreen(profileSelect.ClientRectangle));
   bool accessible=actual.Bottom<=page.ClientRectangle.Bottom&&actual.Top>=0&&nav.Bottom<=Height;
   page.AutoScrollPosition=Point.Empty;return accessible;
  }
  internal bool DetailsFooterReachableForTest(){
   ShowDetails(null);FitServiceViewport();
   bool visible=GetClientRect(Handle,out var rect)&&detailsPanel.Bottom<=rect.Bottom&&detailsCopy.Bottom<=detailsPanel.ClientRectangle.Bottom&&detailsBox.Bottom<=detailsCopy.Top;
   detailsPanel.Visible=false;return visible;
  }
 }
}
