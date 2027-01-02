using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Windows.Forms;
using Microsoft.Win32;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  public static int RunAutostartUiBoundaryContracts(string productAssembly=null) {
   try {
    RunAutostartUiFixture();
    if(productAssembly!=null) {
     CheckAutostartUiProductBoundary(productAssembly);CheckTrustDependencyProductBoundary(productAssembly);
     string id=new string('a',32),machine=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),AppIdentity.StorageName,"operation-"+id+".json");
     string user=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),AppIdentity.StorageName);
     CheckDurablePathProductBoundary(productAssembly,id,machine,user);CheckRecoveryUiProductBoundary(productAssembly);
     CheckMutationProductBoundary(productAssembly);CheckDiagnosticProductBoundary(productAssembly);
     CheckReadOnlyProductBoundary(productAssembly);CheckBrowserProductBoundary(productAssembly);
    }
    Console.WriteLine("AUTOSTART_UI_BOUNDARY_PASS "+passed);return 0;
   }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
  }
  static void RunAutostartUiFixture() {
   string token=Guid.NewGuid().ToString("N"),isoKey=@"Software\AgDnsTest\AutostartBoundary-"+token,oldKey=AutostartHelper.KeyName;
   string root=Path.Combine(Path.GetTempPath(),"agdns-autostart-boundary-"+token);Directory.CreateDirectory(root);
   string self=Environment.ProcessPath,other=Path.Combine(root,"previous-"+token+".exe"),foreign=Path.Combine(root,"foreign.exe"),missing=Path.Combine(root,"missing.exe");
   File.Copy(self,other,false);File.WriteAllBytes(foreign,new byte[]{1,2,3});bool oldLanguage=L.En,created=false;
   Console.WriteLine("AUTOSTART_FIXTURE_RETAINED "+root);
   try {
    using(var prior=Registry.CurrentUser.OpenSubKey(isoKey,false))Check(prior==null,"autostart UI: GUID registry fixture did not exist");
    using(var key=Registry.CurrentUser.CreateSubKey(isoKey)) {if(key==null)throw new IOException("Cannot create GUID registry fixture");created=true;}
    AutostartHelper.KeyName=isoKey;L.En=false;
    Check(AutostartHelper.SetEnabled(true,self),"autostart UI: isolated registry entry initialized");
    using(var form=new MainForm(true)) {
     form.Show();Application.DoEvents();
     Check(form.PickAutostartOverrideForTest().Handled==false&&form.ConfirmAutostartOverrideForTest(other)==null&&!form.NoticeOverrideForTest("not shown"),
      "autostart UI: absent overrides retain the three live dialog decisions without opening a dialog");
     int notices=0,probes=0,asked=0;string notice=null,askedPath=null;
     form.Notice=text=>{notices++;notice=text;};form.RunningProbe=path=>{probes++;return false;};
     string originalTarget=AutostartHelper.CurrentTarget(),originalChoice=form.AutostartPathForTest;
     foreach(string result in new[]{null,"",missing}) {
      int picks=0;form.AutostartFilePicker=()=>{picks++;return result;};form.ChooseAutostartFileForTest();
      Check(picks==1&&AutostartHelper.CurrentTarget()==originalTarget&&form.AutostartPathForTest==originalChoice&&notices==0,
       "autostart UI: configured null/empty/missing picker result cancels without fallback or registry change");
     }
     form.AutostartFilePicker=()=>{form.AutostartFilePicker=null;return other;};var post=form.PickAutostartOverrideForTest();
     Check(!post.Handled&&post.Path==other,"autostart UI: post-callback availability check preserves self-clearing picker behavior");
     form.AutostartFilePicker=()=>throw new IOException("fixture-picker");bool threw=false;
     try{form.ChooseAutostartFileForTest();}catch(IOException e){threw=e.Message=="fixture-picker";}
     Check(threw&&AutostartHelper.CurrentTarget()==originalTarget&&form.AutostartPathForTest==originalChoice,"autostart UI: picker exception propagates before registry/settings");
     form.AutostartFilePicker=()=>other;form.Notice=text=>{notice=text;notices++;Check(form.AutostartPathForTest==originalChoice,"autostart UI: registry failure notice precedes settings update");};
     AutostartHelper.KeyName=null;
     try{form.ChooseAutostartFileForTest();}finally{AutostartHelper.KeyName=isoKey;}
     Check(notices==1&&form.AutostartPathForTest==originalChoice&&AutostartHelper.CurrentTarget()==originalTarget,"autostart UI: failed registry write retains entry and selected setting");
     form.Notice=text=>throw new IOException("fixture-notice");AutostartHelper.KeyName=null;threw=false;
     try{form.ChooseAutostartFileForTest();}catch(IOException e){threw=e.Message=="fixture-notice";}finally{AutostartHelper.KeyName=isoKey;}
     Check(threw&&form.AutostartPathForTest==originalChoice,"autostart UI: notification exception cannot apply a failed selection");
     notices=0;form.Notice=text=>{notices++;notice=text;};form.RememberPreviousCopyForTest(other);form.ChooseAutostartFileForTest();
     Check(AutostartHelper.SamePath(AutostartHelper.CurrentTarget(),other)&&form.AutostartPathForTest==other&&form.SettingsPreviousCopy()=="",
      "autostart UI: valid picker updates registry/settings and clears matching previous copy");
     form.TellEntryForTest("exact notice");
     Check(notices==1&&notice=="exact notice","autostart UI: notice callback receives exact text once");
     form.RememberPreviousCopyForTest(other);form.DeleteConfirm=path=>{asked++;askedPath=path;return false;};notices=0;probes=0;
     form.DeletePreviousCopyEntryForTest();
     Check(asked==1&&askedPath==other&&probes==0&&notices==0&&File.Exists(other)&&form.SettingsPreviousCopy()==other,
      "autostart UI: confirmation refusal precedes every removal guard/probe and preserves file/state");
     form.DeleteConfirm=path=>throw new IOException("fixture-confirm");threw=false;
     try{form.DeletePreviousCopyEntryForTest();}catch(IOException e){threw=e.Message=="fixture-confirm";}
     Check(threw&&probes==0&&File.Exists(other),"autostart UI: confirmation exception propagates before removal");
     form.DeleteConfirm=path=>{asked++;askedPath=path;return true;};form.RunningProbe=path=>{probes++;throw new IOException("fixture-running");};
     form.DeletePreviousCopyEntryForTest();
     Check(probes==1&&File.Exists(other)&&form.SettingsPreviousCopy()==other&&notice.Contains("Не удалось удалить",StringComparison.Ordinal),
      "autostart UI: running-probe exception stays inside removal helper and becomes Failed");
     form.RunningProbe=path=>{probes++;return true;};form.DeletePreviousCopyEntryForTest();
     Check(probes==2&&File.Exists(other)&&form.SettingsPreviousCopy()==other&&notice.Contains("запущена",StringComparison.Ordinal),"autostart UI: running copy is retained with notice");
     form.RunningProbe=path=>{probes++;throw new Exception("guard must precede probe");};int before=probes;
     form.RememberPreviousCopyForTest(foreign);string noticedPrevious=null;form.Notice=text=>{noticedPrevious=form.SettingsPreviousCopy();throw new IOException("fixture-foreign-notice");};threw=false;
     try{form.DeletePreviousCopyEntryForTest();}catch(IOException e){threw=e.Message=="fixture-foreign-notice";}
     Check(threw&&probes==before&&File.Exists(foreign)&&noticedPrevious==foreign&&form.SettingsPreviousCopy()==foreign,
      "autostart UI: foreign-file notice precedes state clear and foreign guard precedes running probe");
     form.Notice=text=>notice=text;form.DeletePreviousCopyEntryForTest();
     Check(probes==before&&File.Exists(foreign)&&form.SettingsPreviousCopy()=="","autostart UI: acknowledged foreign-file refusal clears only remembered path");
     form.RememberPreviousCopyForTest(self);int questions=asked;form.DeletePreviousCopyEntryForTest();
     Check(asked==questions+1&&probes==before&&File.Exists(self)&&form.SettingsPreviousCopy()=="","autostart UI: current-copy guard runs after confirmation and before running probe");
     form.RememberPreviousCopyForTest(missing);questions=asked;form.DeletePreviousCopyEntryForTest();
     Check(asked==questions+1&&probes==before&&form.SettingsPreviousCopy()=="","autostart UI: missing-file guard still follows confirmation and skips probe");
     form.RememberPreviousCopyForTest(other);form.RunningProbe=path=>{probes++;askedPath=path;return false;};form.DeletePreviousCopyEntryForTest();
     Check(probes==before+1&&askedPath==other&&!File.Exists(other)&&File.Exists(self)&&form.SettingsPreviousCopy()=="",
      "autostart UI: confirmed nonrunning fixture copy removed, current program retained");
     File.Copy(self,other,false);form.RememberPreviousCopyForTest(other);form.RunningProbe=null;form.DeletePreviousCopyEntryForTest();
     Check(!File.Exists(other)&&File.Exists(self),"autostart UI: null running override retains ordinary process check on unique fixture copy");
    }
   }finally{
    AutostartHelper.KeyName=oldKey;L.En=oldLanguage;
    if(created)Registry.CurrentUser.DeleteSubKeyTree(isoKey,false);
   }
   using(var remaining=Registry.CurrentUser.OpenSubKey(isoKey,false))Check(remaining==null&&AutostartHelper.KeyName==oldKey,"autostart UI: only GUID fixture key removed and registry routing restored");
  }
  static void CheckAutostartUiProductBoundary(string file) {
   var context=new AssemblyLoadContext("autostart-ui-"+Guid.NewGuid().ToString("N"),true);
   try {
    var assembly=context.LoadFromAssemblyPath(Path.GetFullPath(file));var form=assembly.GetType("AntigravityGeminiDns.MainForm",true);
    const BindingFlags flags=BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.DeclaredOnly;
    var members=form.GetFields(flags).Select(x=>x.Name).Concat(form.GetMethods(flags).Select(x=>x.Name));
    Check(!members.Intersect(new[]{"AutostartFilePicker","DeleteConfirm","Notice","RunningProbe","PickAutostartFileForTests","ConfirmPreviousCopyForTests","NoticeForTests","RunningProbeForTests","PickAutostartOverrideForTest","ConfirmAutostartOverrideForTest","NoticeOverrideForTest","get_AutostartPathForTest","RememberPreviousCopyForTest","DeletePreviousCopyEntryForTest","TellEntryForTest"}).Any(),
     "autostart product boundary: no four fields, partial interception or new stand entries");
    bool Calls(string method,string owner,string name)=>B003IL(form.GetMethod(method,flags)).Any(i=>i.Operand is MethodBase m&&m.DeclaringType.FullName==owner&&m.Name==name);
    Check(Calls("ChooseAutostartFile","System.Windows.Forms.OpenFileDialog",".ctor"),"autostart product boundary: live file dialog retained");
    Check(Calls("ConfirmPreviousCopy","System.Windows.Forms.MessageBox","Show")&&Calls("Tell","System.Windows.Forms.MessageBox","Show"),"autostart product boundary: live confirmation and notification dialogs retained");
    var remove=B003IL(form.GetMethod("OnDeletePreviousCopy",flags));
    int confirm=Array.FindIndex(remove,i=>i.Operand is MethodBase m&&m.DeclaringType==form&&m.Name=="ConfirmPreviousCopy");
    int action=Array.FindIndex(remove,i=>i.Operand is MethodBase m&&m.DeclaringType.FullName=="AntigravityGeminiDns.AutostartHelper"&&m.Name=="RemovePreviousCopy");
    Check(confirm>=0&&action>confirm,"autostart product boundary: compiled removal calls confirmation before helper");
    var helper=assembly.GetType("AntigravityGeminiDns.AutostartHelper",true).GetMethod("RemovePreviousCopy",flags);
    Check(B003IL(helper).Any(i=>i.Operand is MethodBase m&&m.DeclaringType.FullName=="AntigravityGeminiDns.AutostartHelper"&&m.Name=="IsRunning"),
     "autostart product boundary: helper retains real running-process fallback");
   }finally{context.Unload();}
  }
 }
}
