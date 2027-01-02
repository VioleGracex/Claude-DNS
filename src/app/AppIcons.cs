using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace AntigravityGeminiDns {
 internal static class AppIcons {
  static readonly Dictionary<string,Bitmap> cache=new(StringComparer.OrdinalIgnoreCase);

  internal static Bitmap ForExe(string exePath) {
   if(string.IsNullOrWhiteSpace(exePath)||!File.Exists(exePath))return null;
   lock(cache) {
    if(cache.TryGetValue(exePath,out var hit))return hit;
    try {
     using var ico=Icon.ExtractAssociatedIcon(exePath);
     if(ico!=null) {
      var bmp=new Bitmap(ico.ToBitmap(),new Size(32,32));
      cache[exePath]=bmp;
      return bmp;
     }
    }catch{}
    cache[exePath]=null;
    return null;
   }
  }

  internal static string FindFromShortcuts(params string[] keywords) {
   var dirs=new[]{
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),@"Microsoft\Windows\Start Menu\Programs"),
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),@"Microsoft\Windows\Start Menu\Programs"),
    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
   };
   foreach(var d in dirs) {
    if(string.IsNullOrEmpty(d)||!Directory.Exists(d))continue;
    try {
     foreach(var lnk in Directory.EnumerateFiles(d,"*.lnk",SearchOption.AllDirectories)) {
      string name=Path.GetFileNameWithoutExtension(lnk);
      if(!keywords.Any(k=>name.IndexOf(k,StringComparison.OrdinalIgnoreCase)>=0))continue;
      string target=ResolveShortcutTarget(lnk);
      if(!string.IsNullOrWhiteSpace(target)&&File.Exists(target)&&target.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))
       return target;
     }
    }catch{}
   }
   return null;
  }

  static string ResolveShortcutTarget(string lnkPath) {
   try {
    var t=Type.GetTypeFromProgID("WScript.Shell");
    if(t==null)return null;
    dynamic shell=Activator.CreateInstance(t);
    dynamic sc=shell.CreateShortcut(lnkPath);
    string target=sc?.TargetPath as string;
    return target;
   }catch{return null;}
  }

  internal static string FindFromUninstallRegistry(params string[] keywords) {
   foreach(var root in new[]{Registry.CurrentUser,Registry.LocalMachine}) {
    foreach(var sub in new[]{@"Software\Microsoft\Windows\CurrentVersion\Uninstall",@"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"}) {
     try {
      using var key=root.OpenSubKey(sub,false);
      if(key==null)continue;
      foreach(var name in key.GetSubKeyNames()) {
       using var app=key.OpenSubKey(name,false);
       string disp=app?.GetValue("DisplayName") as string;
       if(string.IsNullOrWhiteSpace(disp)||!keywords.Any(k=>disp.IndexOf(k,StringComparison.OrdinalIgnoreCase)>=0))continue;
       string icon=app.GetValue("DisplayIcon") as string;
       if(!string.IsNullOrWhiteSpace(icon)) {
        string clean=icon.Split(',')[0].Trim().Trim('"');
        if(File.Exists(clean)&&clean.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))return clean;
       }
       string loc=app.GetValue("InstallLocation") as string;
       if(!string.IsNullOrWhiteSpace(loc)&&Directory.Exists(loc)) {
        var exe=Directory.EnumerateFiles(loc,"*.exe",SearchOption.TopDirectoryOnly).FirstOrDefault(f=>keywords.Any(k=>Path.GetFileNameWithoutExtension(f).IndexOf(k,StringComparison.OrdinalIgnoreCase)>=0));
        if(exe!=null)return exe;
       }
      }
     }catch{}
    }
   }
   return null;
  }

  static string FindRunningProcessExe(params string[] procKeywords) {
   try {
    foreach(var p in Process.GetProcesses()) {
     using(p) {
      try {
       if(!procKeywords.Any(k=>p.ProcessName.IndexOf(k,StringComparison.OrdinalIgnoreCase)>=0))continue;
       string path=p.MainModule?.FileName;
       if(!string.IsNullOrWhiteSpace(path)&&File.Exists(path))return path;
      }catch{}
     }
    }
   }catch{}
   return null;
  }

  // Antigravity 2.x (the agentic desktop app) and Antigravity IDE (the VS Code fork, which 1.x installers also shipped as
  // "Antigravity.exe") can sit side by side. Prefer the desktop app; fall back to the IDE only when no app is installed.
  internal static bool IsAntigravityIde(string exe) {
   if(string.IsNullOrWhiteSpace(exe))return false;
   string dir=Path.GetDirectoryName(exe)??"";
   if(Path.GetFileNameWithoutExtension(exe).IndexOf("IDE",StringComparison.OrdinalIgnoreCase)>=0)return true;
   if(Path.GetFileName(dir).IndexOf("IDE",StringComparison.OrdinalIgnoreCase)>=0)return true;
   // VS Code forks keep resources\app\product.json; the desktop app is a plain Electron app.asar
   if(File.Exists(Path.Combine(dir,"resources","app","product.json")))return true;
   try{var d=FileVersionInfo.GetVersionInfo(exe);if((d.ProductName??"").IndexOf("IDE",StringComparison.OrdinalIgnoreCase)>=0)return true;}catch{}
   return false;
  }

  internal static string FindAntigravityAppExe() {
   string localApp=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
   string pf=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
   string pf86=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
   var cands=new List<string>();
   void Add(string p){if(!string.IsNullOrWhiteSpace(p)&&File.Exists(p)&&!cands.Contains(p,StringComparer.OrdinalIgnoreCase))cands.Add(p);}
   foreach(var root in new[]{Path.Combine(localApp,"Programs"),pf,pf86,Path.Combine(localApp,"Programs","Google"),Path.Combine(pf,"Google")}){
    if(string.IsNullOrEmpty(root)||!Directory.Exists(root))continue;
    try{foreach(var d in Directory.EnumerateDirectories(root,"Antigravity*")){Add(Path.Combine(d,"Antigravity.exe"));Add(Path.Combine(d,"Antigravity IDE.exe"));}}catch{}
   }
   try{foreach(var p in Process.GetProcessesByName("Antigravity")){using(p){try{Add(p.MainModule?.FileName);}catch{}}}}catch{}
   if(!cands.Any(c=>!IsAntigravityIde(c))){
    Add(FindFromUninstallRegistryWhere(n=>n.StartsWith("Antigravity",StringComparison.OrdinalIgnoreCase)&&n.IndexOf("IDE",StringComparison.OrdinalIgnoreCase)<0));
    Add(FindFromShortcuts("Antigravity"));
    Add(FindFromUninstallRegistry("Antigravity"));
   }
   return cands.FirstOrDefault(c=>!IsAntigravityIde(c))??cands.FirstOrDefault();
  }

  static string FindFromUninstallRegistryWhere(Func<string,bool> match) {
   foreach(var root in new[]{Registry.CurrentUser,Registry.LocalMachine}) {
    foreach(var sub in new[]{@"Software\Microsoft\Windows\CurrentVersion\Uninstall",@"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"}) {
     try {
      using var key=root.OpenSubKey(sub,false);
      if(key==null)continue;
      foreach(var name in key.GetSubKeyNames()) {
       using var e=key.OpenSubKey(name,false);
       string disp=e?.GetValue("DisplayName") as string;
       if(string.IsNullOrWhiteSpace(disp)||!match(disp))continue;
       string loc=(e.GetValue("InstallLocation") as string??"").Trim().Trim('"');
       if(loc.Length>0){string x=Path.Combine(loc,"Antigravity.exe");if(File.Exists(x))return x;}
       string icon=(e.GetValue("DisplayIcon") as string??"").Split(',')[0].Trim().Trim('"');
       if(icon.Length>0){string x=Path.Combine(Path.GetDirectoryName(icon)??"","Antigravity.exe");if(File.Exists(x))return x;}
      }
     }catch{}
    }
   }
   return null;
  }

  internal static string FindBuiltInExe(int slot,IEnumerable<string> selectedBrowsers,IBrowserEnv env) {
   string localApp=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
   string progFiles=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
   try {
    if(slot==0) {
     return FindAntigravityAppExe();
    }else if(slot==1) {
     foreach(var c in ClaudeGuard.DiscoverClaudeExecutables())
      if(c.IndexOf("AnthropicClaude",StringComparison.OrdinalIgnoreCase)>=0
       ||c.IndexOf("claude-desktop",StringComparison.OrdinalIgnoreCase)>=0
       ||c.IndexOf(@"\Programs\Claude\",StringComparison.OrdinalIgnoreCase)>=0
       ||c.IndexOf(@"\WindowsApps\Claude_",StringComparison.OrdinalIgnoreCase)>=0)return c;
     string winApps=Path.Combine(progFiles,"WindowsApps");
     if(Directory.Exists(winApps)) {
      try {
       foreach(var d in Directory.EnumerateDirectories(winApps,"Claude_*")) {
        string exe=Path.Combine(d,"app","Claude.exe");if(File.Exists(exe))return exe;
        exe=Path.Combine(d,"Claude.exe");if(File.Exists(exe))return exe;
       }
      }catch{}
     }
     return FindFromUninstallRegistry("Claude")??FindFromShortcuts("Claude");
    }else if(slot==2&&env!=null) {
     var list=BrowserCatalog.Detect(env);
     var sel=selectedBrowsers?.ToArray()??Array.Empty<string>();
     var b=list.FirstOrDefault(x=>sel.Contains(x.Id,StringComparer.OrdinalIgnoreCase))??list.FirstOrDefault();
     if(b!=null&&File.Exists(b.Exe))return b.Exe;
    }else if(slot==3) {
     string discordDir=Path.Combine(localApp,"Discord");
     if(Directory.Exists(discordDir)) {
      foreach(var sub in Directory.EnumerateDirectories(discordDir,"app-*")) {
       string exe=Path.Combine(sub,"Discord.exe");
       if(File.Exists(exe))return exe;
      }
     }
     string up=Path.Combine(discordDir,"Update.exe");
     if(File.Exists(up))return up;
     return FindRunningProcessExe("Discord")??FindFromShortcuts("Discord");
    }
   }catch{}
   return null;
  }
 }
}
