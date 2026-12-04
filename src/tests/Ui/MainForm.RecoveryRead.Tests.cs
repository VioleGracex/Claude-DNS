using System;

namespace AntigravityGeminiDns {
 public sealed partial class MainForm {
  internal Func<string> JournalReader=()=>Recovery.ReadJournal();
  internal Func<bool> CanRepairSilently=()=>Program.IsAdmin();
  partial void ReadRecoveryJournalForTests(ref bool handled,ref string journal){handled=true;journal=JournalReader();}
  partial void OverrideRepairPrivilegeForTests(ref bool? allowed){allowed=CanRepairSilently();}
  internal string JournalReadEntryForTest()=>ReadRecoveryJournal();
  internal bool RepairPrivilegeEntryForTest()=>CanRepairWithoutPrompt();
 }
}
