using System;
using System.Drawing;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 public sealed partial class MainForm {
  internal Func<Rectangle> WorkAreaForTest;
  partial void OverrideWorkAreaForTests(ref bool handled,ref Rectangle area){if(WorkAreaForTest!=null){area=WorkAreaForTest();handled=true;}}
  internal void FitWorkAreaForTest(Rectangle area){WorkAreaForTest=()=>area;FixWindowSize();FitServiceViewport();UpdateButtons();}
  internal void FixWindowSizeForTest()=>FixWindowSize();
  internal bool FixingWindowForTest=>fixingWindow;
  internal Rectangle WindowWorkAreaForTest()=>WindowWorkArea();
  internal bool FixedWindowForTest=>FormBorderStyle==FormBorderStyle.None&&!MaximizeBox&&MinimumSize==MaximumSize&&MinimumSize==Size;
  internal int ChromeBottomForTest=>windowBar.Bottom;
  internal Size NativeClientSizeForTest=>GetClientRect(Handle,out var client)?new Size(client.Right,client.Bottom):Size.Empty;
  internal void SystemCommandForTest(int command)=>SendMessage(Handle,0x0112,(IntPtr)command,IntPtr.Zero);
  internal void CaptionMinimizeForTest()=>windowMinimize.ClickForTest();
  internal void CaptionCloseForTest()=>windowClose.ClickForTest();
  internal BenchTable BenchForTest=>bench;
  internal bool CompactBodyForTest(){
   FitServiceViewport();var page=pages[TabBridge];
   return page.Top>=windowBar.Bottom&&page.Bottom<=nav.Top&&profileSelect.Bottom<=page.ClientSize.Height&&page.AutoScrollPosition==Point.Empty;
  }
 }
 internal sealed partial class CaptionButton {
  internal void ClickForTest()=>OnClick(EventArgs.Empty);
 }
}
