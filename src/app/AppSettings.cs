using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace AntigravityGeminiDns {
 public sealed class AppSettings {
  public bool CloseToTray=true;
  public bool StartHidden=true;
  public bool Notify=true;
  public bool Core=true;   // Claude CLI (Claude Code): core Anthropic/Claude hosts; on by default
  public bool Gemini=true;   // Claude Desktop: extra desktop/asset/SSO hosts; on by default
  bool? ide,cli;
  public bool Ide{get=>ide??Core;set=>ide=value;}
  public bool Cli{get=>cli??Core;set=>cli=value;}
  public bool Cline;   // Cline (VS Code extension / CLI): uses the core Anthropic hosts like Claude CLI; off by default
  public bool Google;   // Browser / All Claude: suffix namespaces (.anthropic.com, .claude.ai, .claude.com, .claudeusercontent.com)
  public bool Discord;   // Discord: suffix namespaces (.discord.com, .discord.gg, .discordapp.com, .discordapp.net, .discord.media)
  [System.Text.Json.Serialization.JsonIgnore]public bool EffectiveCore=>Core||Ide||Cli||Cline;
  public string UiLanguage="en";   // web UI language: "en" or "ru"
  public string Language="ru";   // "ru" or "en"; switching restarts the program
  [System.Text.Json.Serialization.JsonIgnore]public bool NoSave;   // a render run or the self-test works on defaults and never writes the owner's file
  public string Browser="";   // primary browser id (legacy single-select compatibility)
  public List<string> Browsers=new List<string>();   // multi-browser selection
  public string[] GetSelectedBrowsers()=>Browsers!=null&&Browsers.Count>0?Browsers.Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray():(!string.IsNullOrWhiteSpace(Browser)?new[]{Browser}:Array.Empty<string>());
  public void SetSelectedBrowsers(IEnumerable<string> ids){
   Browsers=(ids??Array.Empty<string>()).Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
   Browser=Browsers.FirstOrDefault()??"";
  }
  public bool TrayHintShown;
  public bool StartupTaskSeen=false;          // the admin logon task existed at the last look: the switches open right, before Windows has answered
  public string AutostartPath="";              // the exe the user chose for autostart («Файл автозапуска»); empty = this running copy
  public string PreviousCopy="";               // the exe the autostart entry named before it was moved here; offered for deletion, never deleted on its own
  public string Profile=ProfileCatalog.BuiltIn.Default;
  public string CustomName="";
  public string CustomServers="";
  public string CustomTemplate="";
  public int WinX=int.MinValue,WinY=int.MinValue;   // last window position (screen pixels); restored only if it is still on a screen
  // Where the addresses of the last successful connect came from: "pinned" or "found" (bootstrap) at LastAddrTime (UTC, round-trip format).
  public string LastAddrSource="",LastAddrTime="",LastAddrServers="",LastAddrTemplate="";
  // up to four addresses per profile that an earlier bootstrap found, with the date; tried after the pins and before a new bootstrap.
  public List<SavedAddr> SavedAddrs=new List<SavedAddr>();
  // v1.3: the Top-3 working profiles of the last measurement (checked first on a switch) and the opt-in offer of a working provider after a confirmed failure
  public List<PoolEntry> Pool=new List<PoolEntry>();
  public int SettingsVersion=SettingsRecovery.CurrentVersion;   // a file from a newer program is not read (see SettingsRecovery)
  public bool AutoFlushDns=true;   // clear the Windows DNS cache after AI DNS changes the hosts file
  public bool AutoFailover;   // off by default: a confirmed provider failure is offered, never switched by itself
  public bool AutoCheckUpdates=false;
  public bool GuardClaude=true;   // close Claude Desktop & CLI and enforce Firewall kill-switch when bridge is down
  public bool GuardLocation=true;   // also require Anthropic's edge to see an allowed country before Claude may run (fail-closed)
  public List<string> BlockedCountries=new List<string>(ClaudeLocationGuard.DefaultBlockedCountries);   // ISO-3166 alpha-2 codes
  public string LastUpdateCheckUtc="",LastUpdateLatestVersion="",LastUpdateReleaseUrl="";
  public string PatchAntigravityPath="",PatchIdePath="",PatchCliPath="",PatchClaudeCliPath="",PatchClaudeDesktopPath="";
  public sealed class CustomAppEntry{public string Id="",Name="",ExePath="";public bool Enabled=true;}
  public List<CustomAppEntry> CustomApps=new List<CustomAppEntry>();
  public Dictionary<string,string> AppProfiles=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
  public Dictionary<string,string> AppLaunchPaths=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
  public string UiTheme="obsidian";
  public Dictionary<string,bool> BrowserStates=new Dictionary<string,bool>(StringComparer.OrdinalIgnoreCase);
  public List<string> HiddenApps=new List<string>();
  public List<string> AdapterDnsPresets=new List<string>();   // "name|primary|alternate" user presets for the adapter DNS editor
  public List<string> DirectApps=new List<string>();   // "name|1|a.com,b.com": apps whose domains skip the Bridge, smart DNS and zapret
  public List<string> GameHosts=new List<string>();    // "game id|a.com,-b.com": server names added to (or taken off) a game on the Games page
  public List<string> ManualGames=new List<string>();  // "name|exe": games added by hand
  public List<string> HiddenGames=new List<string>();  // game ids hidden from the list
  public string DirectDns="auto";   // "auto" = the provider/router DNS (DHCP); or "ip,ip" for the direct apps' domains
  public string DirectApplied="";
  public List<string> ServiceDns=new List<string>();   // "claude|custom|ip,ip": per-service DNS inside the Bridge (bridge / custom / system)
  public string ServiceDnsApplied="";   // the -ServerOverrides value of the last successful Bridge apply   // DirectApps.Signature of what is in Windows now
  // v1.8: local Telegram MTProto-over-WebSocket proxy (tg-ws-proxy-rs, external MIT engine)
  public bool TgProxyEnabled;
  public int TgProxyPort=1443;
  public bool TgProxyAllowLan;
  public bool TgProxyCfHttpFallback = true;   // retry a timed-out Cloudflare WebSocket over plain HTTP :80 (idea from FreeTG "CF Port 80")
  public string TgProxyWorkerDomain = "";       // optional own Cloudflare Worker (*.workers.dev) for the --cf-worker-domain tier
  public bool TgProxyUseSystemProxy = true;   // send the engine through the Windows system proxy/VPN when one is on
  public string ZapretStrategy = "";      // bundled zapret strategy chosen in AI DNS ("" = best tested / general)
  public string ZapretYtMode = "ws-disorder";   // zapret 2.0 "Youtube WS" mode: disabled / ws-disorder / ws-disorder2 / ws-fake
  public string ZapretVpnMine = "";            // user's own VPN configs / host:port lines for the revive auto test
  public int ZapretVpnRevive = 0;               // 0 = off, else igareck Golden strategy 1..45 as a catch-all TLS layer
  public string ZapretGameFilter = "off";       // off / all / tcp / udp
  public bool PublicNodesAcknowledged;          // user accepted the risk of free public VPN servers
  public bool ZapretPopularSites = true;         // zapret also opens the built-in list: social networks, itch.io, news…
  public string ZapretSites = "";               // the user's own blocked sites on top of it
  public bool ZapretForClaude = false;          // fallback: let zapret's DPI bypass also carry Claude/Anthropic (default: Claude is excluded)
  public bool ZapretAutostart = true;           // service starts with Windows
  // The Telegram proxy secret is stored encrypted for this Windows user (DPAPI). Files from before 2.2.2 kept it in plain text
  // under "TgProxySecret": it is read once and written back encrypted on the next save.
  [System.Text.Json.Serialization.JsonIgnore]public string TgProxySecret{get=>SecretBox.Unprotect(TgProxySecretProtected);set=>TgProxySecretProtected=SecretBox.Protect(value);}
  public string TgProxySecretProtected="";
  [System.Text.Json.Serialization.JsonPropertyName("TgProxySecret")][System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
  public string LegacyTgProxySecret{get=>null;set{if(!string.IsNullOrEmpty(value)&&string.IsNullOrEmpty(TgProxySecretProtected))TgProxySecret=value;}}
  public string TgProxyEnginePath="";
  public static string UserDataDir=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),AppIdentity.StorageName);
  internal static string FilePath=>Path.Combine(UserDataDir,"settings.json");
  // a file that cannot be used (broken, wrong types, a newer version) gives the defaults; the file is kept as a dated copy and the reason is noted in LoadNote
  public static string LoadNote;
  public static AppSettings Load(){
   try{
    if(File.Exists(FilePath)){
     var parsed=SettingsRecovery.Parse(File.ReadAllText(FilePath));
     if(parsed.Settings!=null)return parsed.Settings;
     SettingsRecovery.Quarantine(FilePath,parsed.Reason,DateTime.UtcNow);
     LoadNote=parsed.Reason;
    }
   }catch{LoadNote="READ_FAILED";}
   return new AppSettings();
  }
  public const string CustomProfileId="__custom__";
  public int ProfileIdentityVersion;
  [System.Text.Json.Serialization.JsonIgnore]public string LastSaveError {get;private set;}
  // Old files used the display name as identity, including names colliding with built-ins.
  // Preserve that user's endpoint on migration; subsequent selections use an explicit ID.
  // A built-in that left the catalog (retired providers such as xbox-dns.ru) or any unknown name selects the default; the own profile's fields stay as they are.
  public void NormalizeProfileIdentity(){
   ide??=Core;cli??=Core;
   if(!EffectiveCore&&!Gemini&&!Google)Core=true;
   if(Language!="ru"&&Language!="en")Language="ru";
   if(ProfileIdentityVersion<1){if(!string.IsNullOrWhiteSpace(CustomTemplate)&&string.Equals((Profile??"").Trim(),(CustomName??"").Trim(),StringComparison.OrdinalIgnoreCase))Profile=CustomProfileId;ProfileIdentityVersion=1;}
   if(Profile==CustomProfileId&&!MainForm.TryParseCustom(CustomName,CustomServers,CustomTemplate,out _,out _,out _,out _))Profile=ProfileCatalog.BuiltIn.Default;
   if(Profile!=CustomProfileId&&ProfileCatalog.BuiltIn.Find(Profile??"")==null)Profile=ProfileCatalog.BuiltIn.Default;
  }
  public void ResetToDefaults(bool preserveActiveBridgeScope=false,string preserveProfile=null){
   CloseToTray=true;StartHidden=true;Notify=true;
   Language="ru";Browser="";Browsers=new List<string>();TrayHintShown=false;AutostartPath="";PreviousCopy="";
   CustomName="";CustomServers="";CustomTemplate="";
   WinX=int.MinValue;WinY=int.MinValue;
   LastAddrSource="";LastAddrTime="";LastAddrServers="";LastAddrTemplate="";
   SavedAddrs=new List<SavedAddr>();Pool=new List<PoolEntry>();
   SettingsVersion=SettingsRecovery.CurrentVersion;ProfileIdentityVersion=1;
   AutoFlushDns=true;AutoFailover=false;AutoCheckUpdates=false;GuardClaude=true;GuardLocation=true;BlockedCountries=new List<string>(ClaudeLocationGuard.DefaultBlockedCountries);
   LastUpdateCheckUtc="";LastUpdateLatestVersion="";LastUpdateReleaseUrl="";
   PatchAntigravityPath="";PatchIdePath="";PatchCliPath="";PatchClaudeCliPath="";PatchClaudeDesktopPath="";
   if(!preserveActiveBridgeScope){
    Core=true;Ide=true;Cli=true;Gemini=true;Google=false;
    Profile=ProfileCatalog.BuiltIn.Default;
   }else{
    Profile=!string.IsNullOrWhiteSpace(preserveProfile)&&ProfileCatalog.BuiltIn.Find(preserveProfile)!=null?preserveProfile:ProfileCatalog.BuiltIn.Default;
   }
  }
  public static void ClearLocalUserCache(string userDataDir){
   if(string.IsNullOrWhiteSpace(userDataDir)||!Directory.Exists(userDataDir))return;
   foreach(string name in new[]{"benchmark-history.json","operations.json","last-operation.json","ui-errors.log","settings-recovery.log"}){
    try{string p=Path.Combine(userDataDir,name);if(File.Exists(p))File.Delete(p);}catch{}
   }
   try{
    foreach(string broken in Directory.EnumerateFiles(userDataDir,"settings.json.broken-*",SearchOption.TopDirectoryOnly)){
     try{File.Delete(broken);}catch{}
    }
   }catch{}
  }
  public bool Save()=>TrySaveTo(FilePath);
  internal bool TrySaveTo(string path){
   try{SaveTo(path);LastSaveError=null;return true;}
   catch(Exception e) when(e is IOException||e is UnauthorizedAccessException||e is System.Security.SecurityException){LastSaveError=e.GetType().Name;return false;}
  }
  internal void SaveChecked()=>SaveTo(FilePath);
  internal void SaveTo(string path){
   if(NoSave)return;
   Directory.CreateDirectory(Path.GetDirectoryName(path));
   string key=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant()))).Substring(0,16);
   using var mutex=new System.Threading.Mutex(false,"Local\\ClaudeDnsSettings-"+key);
   bool held=false;
   try{
    try{held=mutex.WaitOne(2000);}catch(System.Threading.AbandonedMutexException){held=true;}
    if(!held)throw new IOException("Settings file is busy in another instance.");
    string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
    try{
     byte[] bytes=System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(this,Program.JsonOptions));
     using(var fs=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,FileOptions.WriteThrough)){
      fs.Write(bytes,0,bytes.Length);
      fs.Flush(true);
     }
     int[] backoff={30,60,120,200};
     for(int attempt=0;;attempt++){
      try{
       if(File.Exists(path))File.Replace(tmp,path,null,ignoreMetadataErrors:true);
       else File.Move(tmp,path);
       break;
      }catch(Exception ex) when(attempt<backoff.Length&&((ex is IOException io&&((io.HResult&0xffff)==32||(io.HResult&0xffff)==33||(io.HResult&0xffff)==1175||(io.HResult&0xffff)==1176))||(ex is UnauthorizedAccessException&&File.Exists(path)))){
       System.Threading.Thread.Sleep(backoff[attempt]);
      }
     }
    }finally{try{if(File.Exists(tmp))File.Delete(tmp);}catch{}}
   }finally{if(held)mutex.ReleaseMutex();}
  }
 }
}
