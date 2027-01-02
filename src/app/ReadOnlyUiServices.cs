using System;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 // MainForm owns freshness, UI publication and cancellation. This adapter owns only the live reads.
 internal interface IReadOnlyUiServices {
  bool CanMeasure {get;}
  bool CanReadStatus {get;}
  Task<SpeedResult> MeasureSingleAsync(string template,string[] servers,string host,CancellationToken token);
  IDisposable OpenProfileMeasurementSession();
  Task<SpeedResult> MeasureProfileAsync(string template,string[] servers,string host,CancellationToken token);
  Task<(int Code,string Output)> ReadStatusAsync(string[] servers,string template,string profileName,CancellationToken token);
 }
 internal sealed class LiveReadOnlyUiServices:IReadOnlyUiServices {
  public bool CanMeasure=>true;
  public bool CanReadStatus=>true;
  public Task<SpeedResult> MeasureSingleAsync(string template,string[] servers,string host,CancellationToken token)=>Task.Run(async()=>{
   using var session=NetworkLifetime.OpenSession();
   using var live=new BridgeSpeed.Live();
   return await BridgeSpeed.MeasureAsync(live,template,servers,host,token);
  });
  // Keep the batch scope in the caller's async context: every profile task inherits this one worker.
  public IDisposable OpenProfileMeasurementSession()=>NetworkLifetime.OpenSession();
  public Task<SpeedResult> MeasureProfileAsync(string template,string[] servers,string host,CancellationToken token)=>Task.Run(async()=>{
   using var live=new BridgeSpeed.Live();
   return await BridgeSpeed.MeasureAsync(live,template,servers,host,token);
  });
  public Task<(int Code,string Output)> ReadStatusAsync(string[] servers,string template,string profileName,CancellationToken token)
   =>Program.Engine("status",false,false,servers,template,profileName,token);
 }
}
