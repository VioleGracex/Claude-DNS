using System;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 public sealed partial class MainForm {
  internal Func<string,bool,Task> MutateHook;
  internal Func<Task> ApplyProfileHook;
  internal Func<string,string,bool> ConsentPrompt;
  partial void MutationOverrideAvailableForTests(ref bool available){available=MutateHook!=null;}
  partial void OverrideMutationForTests(string action,bool repair,ref bool handled,ref Task work){
   if(MutateHook==null)return;
   handled=true;work=MutateHook(action,repair);
  }
  partial void ProfileOverrideAvailableForTests(ref bool available){available=ApplyProfileHook!=null;}
  partial void OverrideProfileApplyForTests(ref bool handled,ref Task work){
   if(ApplyProfileHook==null)return;
   handled=true;work=ApplyProfileHook();
  }
  partial void OverrideConsentForTests(string title,string detail,ref bool? decision){if(ConsentPrompt!=null)decision=ConsentPrompt(title,detail);}
  internal Task MutationEntryForTest(string action,bool repair=false)=>Mutate(action,repair);
  internal Task ProfileApplyEntryForTest()=>ApplyChosenProfileAsync();
  internal bool ConsentEntryForTest(string title,string detail)=>ConfirmConsent(title,detail);
 }
}
