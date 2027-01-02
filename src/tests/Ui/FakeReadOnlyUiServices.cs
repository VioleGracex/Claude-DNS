using System;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 internal sealed class FakeReadOnlyUiServices:IReadOnlyUiServices {
  internal Func<string,string[],CancellationToken,Task<SpeedResult>> Speed;
  internal Func<CancellationToken,Task<(int Code,string Output)>> Status;
  internal Func<IDisposable> ProfileScope;
  public bool CanMeasure=>Speed!=null;
  public bool CanReadStatus=>Status!=null;
  public Task<SpeedResult> MeasureSingleAsync(string template,string[] servers,string host,CancellationToken token)
   =>(Speed??throw new InvalidOperationException("Configure a fake speed source"))(template,servers,token);
  public IDisposable OpenProfileMeasurementSession()=>ProfileScope?.Invoke();
  public Task<SpeedResult> MeasureProfileAsync(string template,string[] servers,string host,CancellationToken token)
   =>(Speed??throw new InvalidOperationException("Configure a fake speed source"))(template,servers,token);
  public Task<(int Code,string Output)> ReadStatusAsync(string[] servers,string template,string profileName,CancellationToken token)
   =>(Status??throw new InvalidOperationException("Configure a fake status source"))(token);
 }
}
