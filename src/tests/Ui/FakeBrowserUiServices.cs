using System;
using System.Drawing;

namespace AntigravityGeminiDns {
 internal sealed class FakeBrowserUiServices:IBrowserUiServices {
  internal IBrowserEnv BrowserEnvironment;
  internal Action<BrowserInfo> Launcher;
  internal Func<bool> Elevated;
  internal Func<string,Bitmap> Icons;
  internal Action<string> Clipboard;
  public IBrowserEnv Environment=>BrowserEnvironment;
  public bool IsElevated=>Elevated?.Invoke()??Program.IsAdmin();
  public Bitmap LoadIcon(string executable)=>Icons?.Invoke(executable);
  public void LaunchSettings(BrowserInfo browser)=>Launcher?.Invoke(browser);
  public void CopySettingsAddress(string address)=>Clipboard?.Invoke(address);
 }
}
