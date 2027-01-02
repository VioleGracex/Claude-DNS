using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 public sealed partial class MainForm {
  internal IElevatedStartupBackend ElevatedBackend;
  partial void InitializeElevatedBackendForTests()=>ElevatedBackend=elevatedBackend;
  partial void OverrideElevatedBackendForTests(ref IElevatedStartupBackend backend)=>backend=ElevatedBackend;
  internal Task RefreshElevatedEntryForTest()=>RefreshElevatedStartupAsync();
  internal bool ElevatedBusyForTest=>elevatedBusy;
  internal ElevatedStartupInfo ElevatedInfoForTest=>elevatedInfo;
  internal void ToggleElevatedEntryForTest(bool value)=>tgElevated.Checked=value;
 }
}
