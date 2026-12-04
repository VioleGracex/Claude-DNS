using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace AntigravityGeminiDns {
 public static partial class OfflineTests {
  public static int RunBrowserBoundaryContracts(string productAssembly=null) {
   try {
    RunBrowserTests();
    if(productAssembly!=null)CheckBrowserProductBoundary(productAssembly);
    var testType=typeof(MainForm);
    Check(testType.GetProperty("BrowserLauncher",BindingFlags.Instance|BindingFlags.NonPublic)!=null&&
     testType.GetMethod("SmokeBrowsers",BindingFlags.Static|BindingFlags.NonPublic)!=null,
     "browser boundary: test assembly retains fake controls and smoke factory");
    Console.WriteLine("BROWSER_UI_BOUNDARY_PASS "+passed);return 0;
   }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
  }
  static void CheckBrowserProductBoundary(string path) {
   using var stream=File.OpenRead(path);using var pe=new PEReader(stream);var metadata=pe.GetMetadataReader();
   var types=metadata.TypeDefinitions.Select(h=>metadata.GetTypeDefinition(h)).ToArray();
   var names=types.Select(t=>metadata.GetString(t.Name)).ToArray();
   Check(!names.Any(n=>n=="MemoryBrowserEnv"||n=="FakeBrowserUiServices"||n=="BrowserSmokeMessage"),
    "browser boundary: product metadata contains no browser fake environment or smoke pump type");
   Check(names.Contains("IBrowserUiServices")&&names.Contains("LiveBrowserUiServices"),
    "browser boundary: product owns its contract and live adapter");
   var form=types.Single(t=>metadata.GetString(t.Name)=="MainForm");
   var members=form.GetMethods().Select(h=>metadata.GetString(metadata.GetMethodDefinition(h).Name))
    .Concat(form.GetFields().Select(h=>metadata.GetString(metadata.GetFieldDefinition(h).Name)))
    .Concat(form.GetProperties().Select(h=>metadata.GetString(metadata.GetPropertyDefinition(h).Name))).ToArray();
   string[] forbidden={"BrowserEnv","BrowserLauncher","BrowserElevated","IconSource","BrowserClipboard",
    "SmokeBrowsers","SmokeBrowserPanel","PumpBrowser","PumpBrowserMessages","BrowserPanelVisible",
    "BrowserListIcons","BrowserPanelHeight","BrowserContentHeight","BrowserFooterReachableForTest",
    "BrowserLayout","BrowserWork","BrowserNames","BrowserHeadline","BrowserTone","VerdictControl",
    "BrowserOpenVisible","BrowserContinueEnabled","BrowserBackVisible","BrowserBackText","BrowserBackForTest",
    "BrowserForScope","BrowserRowText","SettingsBrowser","SelectBrowserForTest","BrowserContinueForTest",
    "BrowserCancelForTest","OpenBrowserSettingsForTest","ShowBrowserPanelForTest","ClickBrowserRowForTest",
    "BrowserPanelControls","ConfigureBrowserTestServices"};
   Check(!members.Intersect(forbidden,StringComparer.Ordinal).Any(),
    "browser boundary: product metadata has no four delegate seams, test properties, accessors or partial hook");
   var list=types.Single(t=>metadata.GetString(t.Name)=="BrowserList");
   Check(!list.GetMethods().Any(h=>metadata.GetString(metadata.GetMethodDefinition(h).Name)=="ClickForTest"),
    "browser boundary: product BrowserList has no synthetic click entry");
  }
 }
}
