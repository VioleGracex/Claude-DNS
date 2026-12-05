using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;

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

  internal static string FindBuiltInExe(int slot,IEnumerable<string> selectedBrowsers,IBrowserEnv env) {
   string localApp=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
   try {
    if(slot==0) {
     foreach(var c in new[]{Path.Combine(localApp,@"Programs\Antigravity\Antigravity.exe"),Path.Combine(localApp,@"Programs\Antigravity IDE\Antigravity IDE.exe")})
      if(File.Exists(c))return c;
    }else if(slot==1) {
     foreach(var c in ClaudeGuard.DiscoverClaudeExecutables())
      if(c.IndexOf("AnthropicClaude",StringComparison.OrdinalIgnoreCase)>=0
       ||c.IndexOf("claude-desktop",StringComparison.OrdinalIgnoreCase)>=0
       ||c.IndexOf(@"\Programs\Claude\",StringComparison.OrdinalIgnoreCase)>=0
       ||c.IndexOf(@"\WindowsApps\Claude_",StringComparison.OrdinalIgnoreCase)>=0)return c;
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
    }
   }catch{}
   return null;
  }
 }
}
