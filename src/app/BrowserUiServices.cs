using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 // Product owns the contract and live adapter. Returned bitmaps are owned/disposed by the form.
 // Orchestration (including the elevated-launch veto) stays in MainForm.
 internal interface IBrowserUiServices {
  IBrowserEnv Environment {get;}
  bool IsElevated {get;}
  Bitmap LoadIcon(string executable);
  void LaunchSettings(BrowserInfo browser);
  void CopySettingsAddress(string address);
 }
 internal sealed class LiveBrowserUiServices:IBrowserUiServices {
  public IBrowserEnv Environment {get;}=new LiveBrowserEnv();
  public bool IsElevated=>Program.IsAdmin();
  public Bitmap LoadIcon(string executable)=>BrowserCatalog.IconOf(executable);
  public void LaunchSettings(BrowserInfo browser) {
   var start=new ProcessStartInfo(browser.Exe){UseShellExecute=false};
   if(!string.IsNullOrEmpty(browser.SettingsUrl))start.ArgumentList.Add(browser.SettingsUrl);
   Process.Start(start);
  }
  public void CopySettingsAddress(string address)=>Clipboard.SetText(address);
 }
}
