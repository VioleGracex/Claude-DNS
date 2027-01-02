using System;

namespace AntigravityGeminiDns {
 public sealed partial class MainForm {
  internal Func<string> AutostartFilePicker;
  internal Func<string,bool> DeleteConfirm;
  internal Action<string> Notice;
  internal Func<string,bool> RunningProbe;
  partial void PickAutostartFileForTests(ref bool handled,ref string path){path=AutostartFilePicker?.Invoke();handled=AutostartFilePicker!=null;}
  partial void ConfirmPreviousCopyForTests(string path,ref bool? decision){if(DeleteConfirm!=null)decision=DeleteConfirm(path);}
  partial void NoticeForTests(string text,ref bool handled){if(Notice!=null){handled=true;Notice(text);}}
  partial void RunningProbeForTests(ref Func<string,bool> probe)=>probe=RunningProbe;
  internal (bool Handled,string Path) PickAutostartOverrideForTest(){bool handled=false;string path=null;PickAutostartFileForTests(ref handled,ref path);return(handled,path);}
  internal bool? ConfirmAutostartOverrideForTest(string path){bool? decision=null;ConfirmPreviousCopyForTests(path,ref decision);return decision;}
  internal bool NoticeOverrideForTest(string text){bool handled=false;NoticeForTests(text,ref handled);return handled;}
  internal string AutostartPathForTest=>settings.AutostartPath;
  internal void RememberPreviousCopyForTest(string path)=>settings.PreviousCopy=path;
  internal void DeletePreviousCopyEntryForTest()=>OnDeletePreviousCopy();
  internal void TellEntryForTest(string text)=>Tell(text);
 }
}
