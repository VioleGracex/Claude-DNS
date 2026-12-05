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

  static string FindFromShortcuts(params string[] keywords) {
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

  static string FindFromUninstallRegistry(params string[] keywords) {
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

  internal static string FindBuiltInExe(int slot,IEnumerable<string> selectedBrowsers,IBrowserEnv env) {
   string localApp=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
   string progFiles=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
   try {
    if(slot==0) {
     foreach(var c in new[]{Path.Combine(localApp,@"Programs\Antigravity\Antigravity.exe"),Path.Combine(localApp,@"Programs\Antigravity IDE\Antigravity IDE.exe")})
      if(File.Exists(c))return c;
     return FindRunningProcessExe("Antigravity")??FindFromUninstallRegistry("Antigravity")??FindFromShortcuts("Antigravity");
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
