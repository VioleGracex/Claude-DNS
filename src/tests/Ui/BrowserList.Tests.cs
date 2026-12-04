using System;
namespace AntigravityGeminiDns {
 internal sealed partial class BrowserList {
  internal void ClickForTest(int i){if(i>=0&&i<Items.Count&&i!=sel){sel=i;Invalidate();SelectedChanged?.Invoke(this,EventArgs.Empty);}}
 }
}
