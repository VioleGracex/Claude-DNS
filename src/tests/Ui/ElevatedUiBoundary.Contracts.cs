using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  sealed class ControlledElevatedUiBackend:IElevatedStartupBackend {
   internal Func<Task<ElevatedStartupInfo>> Query;
   internal Func<Task<int>> Enable,Disable;
   internal int Queries,Enables,Disables;
   internal ElevatedStartupState State=ElevatedStartupState.Off;
   public Task<ElevatedStartupInfo> QueryAsync(CancellationToken token){Queries++;return Query!=null?Query():Task.FromResult(new ElevatedStartupInfo(State,null,"FIXTURE"));}
   public Task<int> EnableAsync(CancellationToken token){Enables++;if(Enable!=null)return Enable();State=ElevatedStartupState.On;return Task.FromResult(ElevatedStartup.Ok);}
   public Task<int> DisableAsync(CancellationToken token){Disables++;if(Disable!=null)return Disable();State=ElevatedStartupState.Off;return Task.FromResult(ElevatedStartup.Ok);}
  }
  public static int RunElevatedUiBoundaryContracts(string productAssembly=null) {
   try {
    string isoKey=@"Software\AgDnsTest\ElevatedBoundary-"+Guid.NewGuid().ToString("N"),oldKey=AutostartHelper.KeyName;bool created=false;
    try {
     using(var prior=Registry.CurrentUser.OpenSubKey(isoKey,false))Check(prior==null,"elevated UI: GUID registry key is fresh");
     using(var key=Registry.CurrentUser.CreateSubKey(isoKey)){if(key==null)throw new IOException("Cannot create GUID registry fixture");created=true;}
     AutostartHelper.KeyName=isoKey;
     using var form=new MainForm(true);form.Show();Application.DoEvents();form.Notice=text=>{};
     var initial=new TaskCompletionSource<ElevatedStartupInfo>(TaskCreationOptions.RunContinuationsAsynchronously);var fake=new ControlledElevatedUiBackend();int queries=0;
     fake.Query=()=>++queries==1?initial.Task:Task.FromResult(new ElevatedStartupInfo(fake.State,null,"NEW"));form.ElevatedBackend=fake;
     var refresh=form.RefreshElevatedEntryForTest();
     try {
      Check(!refresh.IsCompleted&&fake.Queries==1,"elevated UI: startup query is controlled and pending");
      var change=form.SwitchElevatedAsync(true,false);Pump(change);
      Check(form.ElevatedOn&&fake.Enables==1,"elevated UI: newer successful mutation and readback show On");
      initial.SetResult(new ElevatedStartupInfo(ElevatedStartupState.Off,null,"OLD"));Pump(refresh);
      Check(form.ElevatedOn,"elevated UI: stale startup snapshot cannot overwrite newer mutation result");
     }finally{initial.TrySetResult(new ElevatedStartupInfo(ElevatedStartupState.Off,null,"DRAIN"));Pump(refresh);}
     form.Dispose();RunAdditionalElevatedUiContracts();
    }finally{AutostartHelper.KeyName=oldKey;if(created)Registry.CurrentUser.DeleteSubKeyTree(isoKey,false);}
    using(var remaining=Registry.CurrentUser.OpenSubKey(isoKey,false))Check(remaining==null&&AutostartHelper.KeyName==oldKey,"elevated UI: only own GUID key removed and routing restored");
    if(productAssembly!=null) {
     CheckElevatedUiProductBoundary(productAssembly);CheckAutostartUiProductBoundary(productAssembly);CheckTrustDependencyProductBoundary(productAssembly);
     string id=new string('a',32),machine=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),AppIdentity.StorageName,"operation-"+id+".json");
     string user=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),AppIdentity.StorageName);
     CheckDurablePathProductBoundary(productAssembly,id,machine,user);CheckRecoveryUiProductBoundary(productAssembly);
     CheckMutationProductBoundary(productAssembly);CheckDiagnosticProductBoundary(productAssembly);
     CheckReadOnlyProductBoundary(productAssembly);CheckBrowserProductBoundary(productAssembly);
    }
    Console.WriteLine("ELEVATED_UI_BOUNDARY_PASS "+passed);return 0;
   }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
  }
  static MainForm ElevatedFixtureForm(ControlledElevatedUiBackend backend) {
   var form=new MainForm(true);form.Notice=text=>{};form.ElevatedBackend=backend;
   form.ApplyElevatedInfo(new ElevatedStartupInfo(ElevatedStartupState.Off,null,"FIXTURE"));return form;
  }
  static void RunAdditionalElevatedUiContracts() {
   using(var form=ElevatedFixtureForm(null)) {
    Check(form.ElevatedBackend==null,"elevated UI: smoke backend remains explicitly absent");
    Pump(form.RefreshElevatedEntryForTest());Pump(form.SwitchElevatedAsync(true,false));form.ToggleElevatedEntryForTest(true);
    Check(!form.ElevatedOn&&!form.ElevatedBusyForTest,"elevated UI: absent backend refuses without live fallback");
   }
   foreach(string mode in new[]{"throw","null","fault","cancel"}) {
    var fake=new ControlledElevatedUiBackend();int notices=0;
    fake.Enable=mode switch{"throw"=>()=>throw new IOException("fixture-enable"),"null"=>()=>null,"fault"=>()=>Task.FromException<int>(new IOException("fixture-task")),_=>()=>Task.FromCanceled<int>(new CancellationToken(true))};
    using var form=ElevatedFixtureForm(fake);form.Notice=text=>notices++;
    Pump(form.SwitchElevatedAsync(true,false));
    Check(fake.Enables==1&&fake.Queries==1&&notices==1&&!form.ElevatedOn&&!form.ElevatedBusyForTest,"elevated UI: enable failure retains readback and releases busy "+mode);
   }
   foreach(string mode in new[]{"throw","null-task","null-info"}) {
    var fake=new ControlledElevatedUiBackend();
    fake.Query=mode switch{"throw"=>()=>throw new IOException("fixture-query"),"null-task"=>()=>null,_=>()=>Task.FromResult<ElevatedStartupInfo>(null)};
    using var form=ElevatedFixtureForm(fake);Pump(form.SwitchElevatedAsync(true,false));
    Check(form.ElevatedInfoForTest.State==ElevatedStartupState.Unknown&&!form.ElevatedBusyForTest,"elevated UI: failed or invalid readback is Unknown and releases busy "+mode);
   }
   {
    var fake=new ControlledElevatedUiBackend{State=ElevatedStartupState.On,Disable=()=>Task.FromResult(ElevatedStartup.TaskFailed)};using var form=ElevatedFixtureForm(fake);
    string notice=null;form.Notice=text=>notice=text;
    form.ApplyElevatedInfo(new ElevatedStartupInfo(fake.State,null,"ON"));Pump(form.SwitchElevatedAsync(false,false));
    Check(form.ElevatedOn&&fake.Disables==1&&fake.Queries==1&&!form.ElevatedBusyForTest,"elevated UI: failed disable retains confirmed On state and releases busy");
    Check(notice==(L.En?"The logon task change could not be confirmed. Check the current startup status.":"Не удалось подтвердить изменение задачи входа. Проверьте текущее состояние автозапуска."),
     "elevated UI: failed task command describes an unconfirmed outcome");
   }
   {
    var fake=new ControlledElevatedUiBackend{Enable=()=>Task.FromResult(ElevatedStartup.TaskFailed)};using var form=ElevatedFixtureForm(fake);
    form.Notice=text=>throw new IOException("fixture-notice");bool threw=false;
    try{Pump(form.SwitchElevatedAsync(true,false));}catch(IOException e){threw=e.Message=="fixture-notice";}
    Check(threw&&!form.ElevatedBusyForTest&&fake.Queries==0,"elevated UI: notice failure propagates but cannot strand busy or run later readback");
   }
   {
    var fake=new ControlledElevatedUiBackend();using var form=ElevatedFixtureForm(fake);
    Check(AutostartHelper.SetEnabled(true,Environment.ProcessPath),"elevated UI: ordinary Run fixture set before enable");
    Pump(form.SwitchElevatedAsync(true,false));
    Check(form.ElevatedOn&&AutostartHelper.CurrentTarget()==null,"elevated UI: confirmed enable removes duplicate ordinary Run entry");
    Pump(form.SwitchElevatedAsync(false,false));
    Check(!form.ElevatedOn&&AutostartHelper.IsEnabled(Environment.ProcessPath)&&fake.Disables==1,"elevated UI: confirmed disable restores ordinary autostart");
    fake.State=ElevatedStartupState.On;form.ApplyElevatedInfo(new ElevatedStartupInfo(fake.State,null,"ON"));Pump(form.SwitchElevatedAsync(false,true));
    Check(AutostartHelper.CurrentTarget()==null&&fake.Disables==2,"elevated UI: autostart-off disable keeps both startup paths off");
   }
   {
    var pending=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);var fake=new ControlledElevatedUiBackend{Enable=()=>pending.Task};
    using var form=ElevatedFixtureForm(fake);var change=form.SwitchElevatedAsync(true,false);
    try {
     Check(form.ElevatedBusyForTest&&!change.IsCompleted,"elevated UI: pending operation owns busy");
     Pump(form.SwitchElevatedAsync(false,false));Pump(form.RefreshElevatedEntryForTest());
     Check(fake.Disables==0&&fake.Queries==0,"elevated UI: reentry and refresh cannot overlap owned mutation");
     var replacement=new ControlledElevatedUiBackend();form.ElevatedBackend=replacement;fake.State=ElevatedStartupState.On;pending.SetResult(ElevatedStartup.Ok);Pump(change);
     Check(fake.Queries==1&&replacement.Queries==0&&form.ElevatedOn&&!form.ElevatedBusyForTest,"elevated UI: operation readback uses its captured backend after stand replacement");
    }finally{pending.TrySetCanceled();Pump(change);}
   }
   foreach(bool oldFails in new[]{false,true}) {
    var first=new TaskCompletionSource<ElevatedStartupInfo>(TaskCreationOptions.RunContinuationsAsynchronously);var second=new TaskCompletionSource<ElevatedStartupInfo>(TaskCreationOptions.RunContinuationsAsynchronously);int queries=0;
    var fake=new ControlledElevatedUiBackend{Query=()=>++queries==1?first.Task:second.Task};using var form=ElevatedFixtureForm(fake);
    var older=form.RefreshElevatedEntryForTest();var newer=form.RefreshElevatedEntryForTest();
    try {
     second.SetResult(new ElevatedStartupInfo(ElevatedStartupState.On,null,"NEWEST"));Pump(newer);
     if(oldFails)first.SetException(new IOException("old query"));else first.SetResult(new ElevatedStartupInfo(ElevatedStartupState.Off,null,"OLD"));Pump(older);
     Check(form.ElevatedOn&&form.ElevatedInfoForTest.Detail=="NEWEST"&&fake.Enables==0,"elevated UI: late older success/failure cannot replace newest refresh "+oldFails);
    }finally{first.TrySetCanceled();second.TrySetCanceled();Pump(older);Pump(newer);}
   }
   {
    var pending=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);var fake=new ControlledElevatedUiBackend{Enable=()=>pending.Task};
    using var form=ElevatedFixtureForm(fake);form.Notice=text=>throw new Exception("disposed notice");AutostartHelper.SetEnabled(true,Environment.ProcessPath);
    var change=form.SwitchElevatedAsync(true,false);
    try {
     form.Dispose();fake.State=ElevatedStartupState.On;pending.SetResult(ElevatedStartup.Ok);Pump(change);
     Check(form.IsDisposed&&!form.ElevatedBusyForTest&&fake.Queries==0&&AutostartHelper.CurrentTarget()==null,
      "elevated UI: close suppresses UI/readback but confirmed operation still normalizes ordinary Run");
     int enables=fake.Enables;Pump(form.SwitchElevatedAsync(true,false));Pump(form.RefreshElevatedEntryForTest());
     Check(fake.Enables==enables&&fake.Queries==0,"elevated UI: disposed form admits no new backend operation");
    }finally{pending.TrySetCanceled();Pump(change);}
   }
   {
    var pending=new TaskCompletionSource<ElevatedStartupInfo>(TaskCreationOptions.RunContinuationsAsynchronously);var fake=new ControlledElevatedUiBackend{Query=()=>pending.Task};
    using var form=ElevatedFixtureForm(fake);var change=form.SwitchElevatedAsync(true,false);
    try {
     Check(form.ElevatedBusyForTest&&fake.Queries==1,"elevated UI: operation owns pending post-mutation readback");
     form.Dispose();pending.SetResult(new ElevatedStartupInfo(ElevatedStartupState.On,null,"LATE"));Pump(change);
     Check(!form.ElevatedBusyForTest&&form.ElevatedInfoForTest.State==ElevatedStartupState.Off,"elevated UI: disposed readback cannot alter UI model and releases busy");
    }finally{pending.TrySetCanceled();Pump(change);}
   }
  }
  static void CheckElevatedUiProductBoundary(string file) {
   var context=new AssemblyLoadContext("elevated-ui-"+Guid.NewGuid().ToString("N"),true);
   try {
    var assembly=context.LoadFromAssemblyPath(Path.GetFullPath(file));var form=assembly.GetType("AntigravityGeminiDns.MainForm",true);
    const BindingFlags flags=BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.DeclaredOnly;
    var members=form.GetFields(flags).Select(x=>x.Name).Concat(form.GetMethods(flags).Select(x=>x.Name));
    Check(!members.Intersect(new[]{"ElevatedBackend","InitializeElevatedBackendForTests","OverrideElevatedBackendForTests","RefreshElevatedEntryForTest","get_ElevatedBusyForTest","get_ElevatedInfoForTest","ToggleElevatedEntryForTest"}).Any(),"elevated product boundary: mutable backend, test initialization/override and entries absent");
    var backend=form.GetField("elevatedBackend",flags);
    Check(backend!=null&&backend.IsInitOnly,"elevated product boundary: production dependency is readonly");
    Check(B003IL(form.GetProperty("StartupBackend",flags).GetMethod).Any(i=>i.Operand is FieldInfo f&&f==backend),"elevated product boundary: compiled backend getter reads fixed dependency");
    var ctor=form.GetConstructors(flags).Single(c=>c.IsPublic&&c.GetParameters().Length==1&&c.GetParameters()[0].Name=="startHidden"&&c.GetParameters()[0].ParameterType==typeof(bool));
    var liveSession=form.GetNestedType("LiveUiSession",BindingFlags.NonPublic);
    var core=form.GetConstructors(flags).Single(c=>c.IsPrivate&&c.GetParameters().Any(p=>p.ParameterType.Name=="IUiSession"));
    Check(liveSession!=null&&B003IL(ctor).Any(i=>i.Operand is ConstructorInfo c&&c.DeclaringType==liveSession)&&
     B003IL(core).Any(i=>i.Operand is MethodBase m&&m.Name=="CreateElevatedBackend")&&
     B003IL(liveSession.GetMethod("CreateElevatedBackend")).Any(i=>i.Operand is ConstructorInfo c&&c.DeclaringType.FullName=="AntigravityGeminiDns.LiveElevatedStartupBackend"),"elevated product boundary: normal constructor retains live backend default through fixed session factory");
    foreach(string method in new[]{"RefreshElevatedStartupAsync","SwitchElevatedAsync"}) {
     var original=form.GetMethod(method,flags);var state=original.GetCustomAttribute<System.Runtime.CompilerServices.AsyncStateMachineAttribute>().StateMachineType;
     var move=state.GetMethod("MoveNext",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic);
     Check(B003IL(move).Any(i=>i.Operand is MethodBase m&&m.DeclaringType==form&&m.Name=="ElevatedUiCurrent"),"elevated product boundary: compiled async path checks current UI revision "+method);
    }
   }finally{context.Unload();}
  }
 }
}
