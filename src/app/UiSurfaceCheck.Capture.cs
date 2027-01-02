using System;
using System.Collections.Immutable;
using System.Threading;

namespace AntigravityGeminiDns {
 public static partial class UiSurfaceCheck {
  internal static PatchTargetStatus[] PatchCaptureStates(){
   var noRules=ImmutableArray<PatchRuleSummary>.Empty;
   return new[]{
    new PatchTargetStatus(PatchTargetId.Antigravity,"Antigravity",PatchState.Patched,"",@"C:\Apps\Antigravity\resources\bin\language_server.exe","2.36.0","Fixture",new string('A',64),1048576,true,false,true,null,null,null,null,noRules,Architecture:"x64"),
    new PatchTargetStatus(PatchTargetId.AntigravityIde,"Antigravity IDE",PatchState.IncompatibleVersion,"",@"C:\Apps\Antigravity IDE\resources\app\main.js","2.36.0","Fixture",new string('B',64),262144,false,false,false,null,PatcherCodes.NoVerifiedRuleForBuild,null,null,noRules),
    new PatchTargetStatus(PatchTargetId.CliAgy,"CLI (agy)",PatchState.NotInstalled,"",null,null,null,null,0,false,false,false,null,PatcherCodes.NotInstalled,null,null,noRules)
   };
  }
  internal static PatchTargetStatus[] PatchCaptureReadyStates(){
   var noRules=ImmutableArray<PatchRuleSummary>.Empty;
   var rule=new PatchRuleSummary("antigravity-ls-region-x64","Отключение проверки региона (language_server.exe)","Disable region check (language_server.exe)",true,"Совместимо с v2.36.0");
   return new[]{
    new PatchTargetStatus(PatchTargetId.Antigravity,"Antigravity",PatchState.Unpatched,"",@"C:\Apps\Antigravity\resources\bin\language_server.exe","2.36.0","AsarHeader",new string('A',64),1048576,true,true,false,null,"READY_TO_PATCH",null,null,ImmutableArray.Create(rule),Architecture:"x64",SignatureState:PatchSignatureState.Valid,SignatureMatched:true),
    new PatchTargetStatus(PatchTargetId.AntigravityIde,"Antigravity IDE",PatchState.IncompatibleVersion,"",@"C:\Apps\Antigravity IDE\resources\app\main.js","2.36.0","PackageJson",new string('B',64),262144,false,false,false,null,PatcherCodes.NoVerifiedRuleForBuild,null,null,noRules),
    new PatchTargetStatus(PatchTargetId.CliAgy,"CLI (agy)",PatchState.NotInstalled,"",null,null,null,null,0,false,false,false,null,PatcherCodes.NotInstalled,null,null,noRules)
   };
  }

  internal static void CheckVisualContracts(MainForm form){
   var nav=(NavBar)form.NavControl;
   for(int x=0;x<nav.Width;x++){
    int index=NavBar.CellAt(x,nav.Width);
    if(index<0||!NavBar.Pill(index,nav.Width,nav.Height,1f,NavBar.Count).Contains(x,0))throw new InvalidOperationException("NAV_TAB_MISMATCH x="+x);
   }
   var tabs=nav.AccessibilityObject;
   if(tabs.GetChildCount()!=NavBar.Count)throw new InvalidOperationException("NAV_ACCESSIBILITY_COUNT");
   tabs.GetChild(NavBar.InfoIndex).DoDefaultAction();
   if(nav.Selected!=NavBar.InfoIndex||tabs.GetSelected()?.Name!=L.T(NavBar.Labels[NavBar.InfoIndex]))throw new InvalidOperationException("NAV_ACCESSIBILITY_ACTION");
   form.SelectTab(0);

   using var show=new EventWaitHandle(true,EventResetMode.AutoReset);
   using var early=new MainForm(true);
   early.RegisterShowEvent(show);
   for(int attempt=0;attempt<30&&!early.Visible;attempt++)Pump(20);
   if(!early.Visible||early.Opacity!=1d)throw new InvalidOperationException("UI_EARLY_REOPEN");
   bool motionWasEnabled=Motion.Enabled;
   try{
    Motion.Enabled=true;
    for(int attempt=0;attempt<3;attempt++){
     early.Hide();early.ShowWindow();
     if(!early.Visible||early.Opacity!=1d)throw new InvalidOperationException("UI_REOPEN_FRAME");
    }
   }finally{Motion.Enabled=motionWasEnabled;}
   Console.WriteLine("UI_PRESENTATION_CONTRACTS_PASS");
  }
 }
}
