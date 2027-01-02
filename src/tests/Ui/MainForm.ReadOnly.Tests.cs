using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 public sealed partial class MainForm {
  internal FakeReadOnlyUiServices ReadOnlyTestServices=>readUi as FakeReadOnlyUiServices??throw new InvalidOperationException("Read-only test services require a smoke form");
  [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
  internal Func<string,string[],CancellationToken,Task<SpeedResult>> SpeedSource{get=>ReadOnlyTestServices.Speed;set=>ReadOnlyTestServices.Speed=value;}
  [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
  internal Func<CancellationToken,Task<(int Code,string Output)>> StatusSource{get=>ReadOnlyTestServices.Status;set=>ReadOnlyTestServices.Status=value;}
  internal Task MeasureSpeedForTest(bool force)=>MeasureSpeedAsync(force);
  internal Task MeasureProfilesForTest(bool force)=>MeasureProfilesAsync(force);
  internal SpeedResult CurrentSpeed=>speed;
  internal Task RefreshForTest()=>RefreshStatus();
 }
}
