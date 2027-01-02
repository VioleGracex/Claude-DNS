using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 public sealed partial class MainForm {
  readonly ToolTip benchTip=Theme.CreateToolTip(8000);
  readonly PillButton benchApply=new PillButton();
  string inspectedBenchId;
  int benchRunTotal,benchRunBudgetSec=10;
  void BenchStatus(Func<string> f){benchFn=f;benchStatus.Text=f()??"";LayoutBench();}
  void InspectBenchRow(BenchRow row){
   if(row==null)return;
   inspectedBenchId=row.Id;
   MarkSelectedRow();
   UpdateBenchButtons();
  }
  void ApplyInspectedBenchProfile(){
   if(busy||recoveryNeeded)return;
   string targetId=(inspectedBenchId!=null&&profiles.Any(p=>p.SelectionId==inspectedBenchId))?inspectedBenchId:bench.FocusedRow?.Id;
   if(string.IsNullOrEmpty(targetId)||targetId==Current.SelectionId)return;
   inspectedBenchId=targetId;
   ChooseProfile(targetId);
   MarkSelectedRow();
   UpdateBenchButtons();
  }
  void BuildBench(Panel pg){
   int pageH=PageBottom-HeaderH;
   bench.Bounds=new Rectangle(14,2,W-28,0);pg.Controls.Add(bench);
   // height is fixed after profiles are known (RebuildBenchRows)
   // Under the table: the one line about the measurement, explicit profile apply button, then «Замер» and «Логи» side by side.
   Btn(pg,benchApply,L.T("Выбрать профиль"),new Rectangle(14,pageH-82,W-28,32),Theme.Soft,ApplyInspectedBenchProfile);
   benchApply.Font=Theme.F(8.8f,true);benchApply.AccessibleRole=AccessibleRole.PushButton;
   Btn(pg,benchRun,L.T("Замер"),new Rectangle(14,pageH-44,(W-36)/2,36),Theme.Accent,()=>{var _=ToggleBenchmark();});
   benchRun.Icon=IconKind.Stopwatch;
   benchStatus.Bounds=new Rectangle(18,pageH-118,W-36,32);benchStatus.Font=Theme.FontSecondary();benchStatus.ForeColor=Theme.Muted;benchStatus.BackColor=Color.Transparent;benchStatus.TextAlign=ContentAlignment.MiddleCenter;
   benchStatus.UseMnemonic=false;benchStatus.AutoEllipsis=true;
   benchStatus.TextChanged+=(_,__)=>benchTip.SetToolTip(benchStatus,benchStatus.Text);
   pg.Disposed+=(_,__)=>benchTip.Dispose();
   BenchStatus(()=>"");pg.Controls.Add(benchStatus);
   RebuildBenchRows();
  }
  void LayoutBench(){
   if(bench==null||pages[TabBench]==null)return;
   float sc=LayoutScale;int R(int v)=>(int)Math.Round(v*sc);
   var pg=pages[TabBench];
   int cw=Math.Max(1,pg.ClientSize.Width-R(28));
   int pageH=Math.Max(R(240),pg.ClientSize.Height);
   bool hasStatus=!string.IsNullOrWhiteSpace(benchStatus.Text);
   benchStatus.Visible=hasStatus;
   int statusH=hasStatus?Math.Max(R(22),benchStatus.GetPreferredSize(new Size(Math.Max(1,cw-R(8)),0)).Height+R(2)):0;
   int statusGap=hasStatus?R(6):0;
   int applyH=R(34),btnH=R(36),below=R(4)+statusH+statusGap+R(6)+applyH+R(6)+btnH+R(8);
   bench.SetBounds(R(14),R(4),cw,Math.Max(R(120),pageH-below));
   benchStatus.SetBounds(R(18),bench.Bottom+R(4),Math.Max(1,cw-R(8)),Math.Max(1,statusH));
   benchApply.SetBounds(R(14),(hasStatus?benchStatus.Bottom:bench.Bottom)+R(6),cw,applyH);
   int halfW=Math.Max(1,(cw-R(8))/2),rightW=Math.Max(1,cw-halfW-R(8));
   benchRun.SetBounds(R(14),benchApply.Bottom+R(6),halfW,btnH);
   if(benchLogs!=null)benchLogs.SetBounds(benchRun.Right+R(8),benchRun.Top,rightW,btnH);
  }
  void RebuildBenchRows(){
   var old=benchRows.ToDictionary(r=>r.Id,r=>r.Result);
   benchRows.Clear();
   foreach(var p in profiles){
    var spec=ProfileCatalog.BuiltIn.Find(p.Name);
    string note=spec==null||p.Custom?null:string.Join("\n",new[]{spec.Reserve?L.T("Резервный профиль: используйте, если основной пул недоступен в вашей сети."):null,spec.Experimental?L.T("Экспериментальный профиль: не рекомендуется, пока замер не покажет «Работает»."):null,spec.KnownIssue,spec.Note}.Where(x=>!string.IsNullOrWhiteSpace(x)));
    benchRows.Add(new BenchRow{Id=p.SelectionId,Name=p.Name,Slot=p.Slot,Reserve=p.Reserve,CatalogNote=string.IsNullOrEmpty(note)?null:note,Result=old.TryGetValue(p.SelectionId,out var r)?r:null});
   }
   bench.Rows.Clear();bench.Rows.AddRange(benchRows);MarkSelectedRow();
   LayoutBench();
   bench.Invalidate();
  }
  void LoadBenchHistory(){
   try{
    var runs=Benchmark.LoadHistory();benchHistory=runs;var last=runs.LastOrDefault(r=>!r.Synthetic);
    if(last==null)return;
    // A measurement from an earlier session is shown with its date and never offered as a fresh recommendation.
    lastBench=last;lastBenchStale=true;foreach(var r in last.Results)r.Best=false;ApplyBenchResults(last);
    string when=DateTime.TryParse(last.StartedUtc,null,System.Globalization.DateTimeStyles.RoundtripKind,out var dt)?dt.ToLocalTime().ToString("dd.MM HH:mm"):"?";
    BenchStatus(()=>L.T("Прошлый запуск, замер от ")+when);
   }catch{}
  }
  void MarkSelectedRow(){
   var id=profiles.Count>0?Current.SelectionId:null;
   bool bridgeLive=isActive&&needsRestore&&!recoveryNeeded;
   string inspected=inspectedBenchId;
   foreach(var r in benchRows){
    r.Selected=r.Id==id;
    r.ActiveOnBridge=r.Selected&&bridgeLive;
    r.Inspected=!string.IsNullOrEmpty(inspected)&&r.Id==inspected&&!r.Selected;
   }
   bench.Invalidate();
  }
  void ApplyBenchResults(BenchRun run){
   foreach(var row in benchRows){var r=run.Results.FirstOrDefault(x=>x.Id==row.Id);row.Result=r;row.Running=false;row.Stale=lastBenchStale;row.Note=r==null?L.T("не измерялся"):null;}
   var ordered=benchRows.OrderBy(r=>r.Result==null?int.MaxValue:(r.Result.Rank==0?int.MaxValue-1:r.Result.Rank)).ToList();
   bench.Rows.Clear();bench.Rows.AddRange(ordered);bench.Invalidate();UpdatePrecisionProfile();profileSelect.Invalidate();
  }
  async Task ToggleBenchmark(){
   if(benchRunning){benchCts?.Cancel();BenchStatus(()=>L.T("Отменяю…"));return;}
   if(DateTime.UtcNow<benchCooldownUntil){int wait=Math.Max(1,(int)(benchCooldownUntil-DateTime.UtcNow).TotalSeconds+1);BenchStatus(()=>L.T("Повторный замер через ")+wait+L.T(" с."));return;}
   PerfLog.Mark("bench begin");var uiClock=Stopwatch.StartNew();benchRunning=true;benchNetwork=BenchmarkContext();benchCts?.Dispose();benchCts=new CancellationTokenSource();benchStarted=DateTime.UtcNow;benchDone=0;var benchmarkToken=benchCts.Token;
   bool includeReserve=bench.ReserveExpanded||(profiles.Count>0&&Current.Reserve);
   var specs=profiles.Where(p=>!p.Retired&&(includeReserve||!p.Reserve)).Select(p=>p.ToSpec()).ToList();
   var specIds=new HashSet<string>(specs.Select(s=>s.Id),StringComparer.OrdinalIgnoreCase);
   var options=new BenchOptions{TotalBudgetMs=Math.Max(25000,Math.Min(65000,specs.Count*3500))};
   benchRunTotal=specs.Count;benchRunBudgetSec=options.TotalBudgetMs/1000;
   foreach(var row in benchRows){
    bool runRow=specIds.Contains(row.Id);
    if(runRow){row.Result=null;row.Running=true;row.Stale=false;row.Note=null;}
    else{row.Running=false;}
   }
   bench.Rows.Clear();bench.Rows.AddRange(benchRows);bench.Progress=0;bench.Invalidate();
   benchTimer.Start();UpdateBenchButtons();UpdateBenchStatus();
   Log("Замер профилей: старт ("+specs.Count+" профилей)");
   var progress=new Progress<BenchProgress>(OnBenchProgress);
   BenchRun run=null;
   try{
    using(var live=new LiveTransport())run=await Task.Run(()=>Benchmark.RunAsync(specs,options,live,progress,benchmarkToken));
   }catch(Exception e){if(!IsDisposed)Log("Замер не удался: "+e.Message);}
   finally{benchRunning=false;if(!IsDisposed){benchTimer.Stop();bench.Progress=-1;}benchCts?.Dispose();benchCts=null;benchCooldownUntil=DateTime.UtcNow.AddSeconds(4);}
   if(IsDisposed)return;
   if(run!=null){
    lastBench=run;lastBenchStale=benchNetwork==null||benchNetwork!=BenchmarkContext();ApplyBenchResults(run);
    if(run.Results.Any(r=>r.Attempts>0)){if(windowSession.Interactive)Benchmark.AppendHistory(run);benchHistory.Add(run);UpdatePrecisionProfile();}
    // the Top-3 working profiles of this measurement: the first ones a switch checks (a synthetic or cancelled run leaves the pool as it was)
    var pool=ProviderPool.From(run,DateTime.UtcNow);if(pool.Count>0){settings.Pool=pool;SaveSettings();}
    var best=run.Results.FirstOrDefault(r=>r.Best);
    bool partial=run.Results.Any(r=>r.Truncated);
    BenchStatus(()=>run.Cancelled?L.T("Замер отменён. Показаны результаты до остановки.")
     :best!=null?L.T("Лучший: ")+DisplayProfile(best.Id)+" · "+best.Score+L.T(" баллов · медиана ")+(best.MedianMs<0?"—":best.MedianMs+L.T(" мс"))+(run.Truncated?L.T(" · не все профили успели (лимит ")+(options.TotalBudgetMs/1000)+L.T(" с)"):partial?L.T(" · часть проверок не завершена"):"")
     :partial?L.T("Замер неполный: часть проверок не завершена. Попробуйте ещё раз.")
     :L.T("Подходящего профиля нет: ни один не прошёл проверку всех доменов на этой сети."));
    Log(benchStatus.Text);
   }
   UpdateBenchButtons();UpdateButtons();
   PerfLog.Mark("bench end (caller wall "+(run==null?-1:run.DurationMs)+" ms, first "+(run==null?-1:run.FirstResultMs)+" ms)");if(run!=null)Log("Benchmark firstMs="+run.FirstResultMs+" lastMs="+run.LastResultMs+" callerWallMs="+run.DurationMs+" uiFinishedMs="+uiClock.ElapsedMilliseconds);
   // brief cooldown so a double click cannot hammer the providers
   var cool=new System.Windows.Forms.Timer{Interval=4000};cool.Tick+=(_,__)=>{cool.Stop();cool.Dispose();if(!IsDisposed)UpdateBenchButtons();};cool.Start();
  }
  void OnBenchProgress(BenchProgress p){
   if(IsDisposed)return;
   var row=benchRows.FirstOrDefault(r=>r.Id==p.ProfileId);if(row==null)return;
   row.Result=p.Partial;row.Running=!p.ProfileFinished;if(p.ProfileFinished)PerfLog.Mark("bench profile done: "+p.ProfileId+" ("+(p.Partial?.Attempts)+" attempts, "+p.Partial?.Verdict+")");
   if(p.ProfileFinished){benchDone=p.Done;bench.Progress=benchRunTotal<=0?0:(float)benchDone/benchRunTotal;}
   bench.Invalidate();
  }
  void UpdateBenchStatus(){
   if(!benchRunning)return;
   BenchStatus(()=>L.T("Идёт замер: ")+benchDone+L.T(" из ")+(benchRunTotal>0?benchRunTotal:profiles.Count)+L.T(" профилей, ")+(int)(DateTime.UtcNow-benchStarted).TotalSeconds+L.T(" с (лимит ")+benchRunBudgetSec+L.T(" с). «Отмена» остановит замер."));
  }
  void UpdateBenchButtons(){
   benchRun.Text=benchRunning?L.T("Отмена"):L.T("Замер");benchRun.Icon=benchRunning?IconKind.None:IconKind.Stopwatch;benchRun.Glyph=benchRunning?"\uE711":null;benchRun.SetFill(benchRunning?Theme.Raised:Theme.Accent);
   benchRun.Enabled=benchRunning||DateTime.UtcNow>=benchCooldownUntil;
   string targetId=(inspectedBenchId!=null&&profiles.Any(p=>p.SelectionId==inspectedBenchId))?inspectedBenchId:bench.FocusedRow?.Id;
   bool isCurrent=string.IsNullOrEmpty(targetId)||profiles.Count==0||targetId==Current.SelectionId;
   bool activeMode=isActive&&needsRestore&&!recoveryNeeded;
   bool canApply=!isCurrent&&!busy&&!recoveryNeeded;
   benchApply.Text=isCurrent?L.T("Текущий профиль"):(activeMode?L.T("Применить профиль"):L.T("Выбрать профиль"));
   benchApply.AccessibleName=benchApply.Text;
   benchApply.Enabled=canApply;
   benchApply.SetFill(canApply?Theme.GreenSolid:Theme.Soft);
   benchApply.ForeColor=canApply?Theme.ActionOn:Theme.Muted;
   MarkSelectedRow();
   if(lastBench!=null&&!lastBenchStale&&(!Benchmark.IsFresh(lastBench,DateTime.UtcNow,Program.Hosts)||benchNetwork==null||benchNetwork!=BenchmarkContext())){
    MarkBenchStale();
   }
  }
  void MarkBenchStale(){
   lastBenchStale=true;
   foreach(var row in benchRows)row.Stale=true;
   if(lastBench!=null){
    foreach(var r in lastBench.Results)r.Best=false;
    BenchStatus(()=>"");
   }
   bench.Invalidate();
  }
  bool CachedWinnerMatches(){
   var selected=profiles.FirstOrDefault(p=>p.SelectionId==lastBench?.Winner);var measured=lastBench?.Results?.FirstOrDefault(r=>r.Id==lastBench.Winner);
   if(selected==null||!Benchmark.CanSelect(measured)||!string.Equals(measured.Template,selected.Template,StringComparison.OrdinalIgnoreCase))return false;
   if(selected.Custom&&(selected.Servers==null||selected.Servers.Length==0))return true;
   return (measured.Servers??Array.Empty<string>()).SequenceEqual(selected.Servers??Array.Empty<string>(),StringComparer.OrdinalIgnoreCase);
  }
  void SelectBestProfile(){
   if(lastBenchStale||!Benchmark.IsFresh(lastBench,DateTime.UtcNow,Program.Hosts)||benchNetwork==null||benchNetwork!=BenchmarkContext()||!CachedWinnerMatches())return;
   int i=profiles.FindIndex(p=>p.SelectionId==lastBench.Winner);if(i<0)return;
   Log("Выбран лучший профиль по замеру: "+profiles[i].Name);
   ChooseProfile(profiles[i].SelectionId);
   nav.Selected=TabBridge;
  }
  internal bool ChooseProfile(string id){
   if(busy)return false;
   int i=profiles.FindIndex(p=>p.SelectionId==id);if(i<0)return false;
   if(i==profileSelect.SelectedIndex){MarkSelectedRow();return false;}
   profileSelect.SelectedIndex=i;return true;   // SelectedIndexChanged saves it and applies it to a connected bridge
  }
  partial void ProfileOverrideAvailableForTests(ref bool available);
  partial void OverrideProfileApplyForTests(ref bool handled,ref Task work);
  async Task ApplyChosenProfileAsync(int prevIdx=-1,string prevId=null){
   bool available=false;ProfileOverrideAvailableForTests(ref available);
   if(!windowSession.Interactive&&!available)return;
   if(busy||!known||!needsRestore||!isActive||recoveryNeeded)return;   // only a working bridge follows the choice; an idle one uses it on the next connect
   Log("Смена профиля на подключённом мосте: "+Current.Name);
   bool handled=false,failed=false;Task work=null;
   string prevCode=lastCode;DateTime prevStatus=lastStatus;Func<string> prevDetail=detailFn;
   try{OverrideProfileApplyForTests(ref handled,ref work);if(handled)await work;else await MutateCore("enable",false,false);}
   catch(Exception e){failed=true;Log("Смена профиля не удалась: "+e.Message);}
   if(IsDisposed)return;
   bool outcomeRecorded=!handled||failed||lastCode!=prevCode||lastStatus!=prevStatus||!ReferenceEquals(detailFn,prevDetail);
   if(outcomeRecorded&&needsRestore&&!recoveryNeeded&&!string.IsNullOrEmpty(prevId)&&!string.IsNullOrEmpty(activeTemplate)&&!string.Equals(activeTemplate,Current.Template,StringComparison.OrdinalIgnoreCase)){
    int revertIdx=profiles.FindIndex(p=>p.SelectionId==prevId);
    if(revertIdx<0)revertIdx=prevIdx;
    if(revertIdx>=0&&revertIdx<profiles.Count){
     profileSelect.SetSelectedSilently(revertIdx);
     settings.Profile=prevId;SaveSettings();UpdateDetailsText();MarkSelectedRow();
    }
   }
  }
  async Task MeasureSpeedAsync(bool force){
   if(!isActive||busy||speedRunning||exiting||IsDisposed)return;
   if(!readUi.CanMeasure)return;
   string tmpl=activeTemplate;var servers=activeServers;
   if(string.IsNullOrEmpty(tmpl)||servers.Length==0)return;
   string host=Program.Target,key=tmpl+"|"+string.Join(",",servers)+"|"+host;
   bool fresh=speed!=null&&speedKey==key&&DateTime.UtcNow-speed.Utc<BridgeSpeed.Fresh;
   if(fresh&&!force)return;
   bool announce=force||speedKey!=key;
   speedRunning=true;if(announce)speed=null;speedKey=key;int serial=opSerial;UpdateSummary();
   SpeedResult r=null;
   try{
    r=await readUi.MeasureSingleAsync(tmpl,servers,host,lifeCts.Token);
   }catch(OperationCanceledException){}
   catch(Exception e){Log("Пинг не измерен: "+e.Message);}
   finally{speedRunning=false;}
   if(IsDisposed)return;
   if(r!=null&&isActive&&serial==opSerial&&speedKey==key){
    speed=r;
    if(announce||r.Ms<0)Log(r.Ms>=0?"Пинг до сервера-посредника провайдера: "+r.Ms+" мс ("+r.Proxy+")":"Пинг не измерен: "+r.Error+(r.Proxy==null?"":" ("+r.Proxy+")"));
   }
   UpdateButtons();
  }
  string[] ServersFor(ProfileItem p){
   if(p.Servers!=null&&p.Servers.Length>0)return p.Servers;
   return SavedAddresses.Usable(SavedAddresses.Find(settings.SavedAddrs,p.Template),DateTime.UtcNow);
  }
  async Task MeasureProfilesAsync(bool force){
   if(busy||benchRunning||pingsRunning||exiting||IsDisposed)return;
   if(!readUi.CanMeasure)return;
   var jobs=profiles.Where(p=>!(isActive&&string.Equals(p.Template,activeTemplate,StringComparison.OrdinalIgnoreCase))).OrderBy(p=>p.Reserve?1:0).Select(p=>(Template:p.Template,Servers:ServersFor(p))).Where(j=>j.Servers.Length>0).ToList();
   lock(pings)jobs=jobs.Where(j=>force||!pings.TryGetValue(j.Template,out var old)||DateTime.UtcNow-old.Utc>=BridgeSpeed.Fresh).ToList();
   if(jobs.Count==0)return;
   pingsRunning=true;PerfLog.Mark("pings begin ("+jobs.Count+")");string host=Program.Target;long revision=Volatile.Read(ref evidenceSerial);var gate=new SemaphoreSlim(3);
   lock(pings)foreach(var j in jobs)pingPending.Add(j.Template);
   UpdateSummary();
   try{
    using var session=readUi.OpenProfileMeasurementSession();
    await Task.WhenAll(jobs.Select(async j=>{
     await gate.WaitAsync(lifeCts.Token);
     try{
      if(revision!=Volatile.Read(ref evidenceSerial)||host!=Program.Target)return;
      SpeedResult r;
      try{r=await readUi.MeasureProfileAsync(j.Template,j.Servers,host,lifeCts.Token);}
      catch(OperationCanceledException){return;}
      catch{return;}
      if(IsDisposed||revision!=Volatile.Read(ref evidenceSerial)||host!=Program.Target)return;
      lock(pings){pings[j.Template]=r;pingPending.Remove(j.Template);}
      try{if(IsHandleCreated&&!IsDisposed)BeginInvoke(new Action(()=>{if(!IsDisposed)UpdateSummary();}));}catch{}
     }finally{gate.Release();}
    }));
   }catch(Exception){}   // cancelled, or the window went away while a measurement ran
   finally{pingsRunning=false;PerfLog.Mark("pings end");gate.Dispose();lock(pings)pingPending.Clear();if(!IsDisposed)UpdateSummary();}
  }
 }
}
