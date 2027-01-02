using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace AntigravityGeminiDns {
 public enum ConflictLayer {
  Nrpt,
  Hosts,
  Doh,
  Port53,
  Firewall,
  Zapret,
  Vpn,
  Proxy,
  Routing
 }

 public enum ConflictSeverity {
  Info,       // detected background software that is currently compatible / non-blocking
  AutoSafe,   // stale AGDNS leftover; safe to remove without changing active third-party settings
  Blocking,   // actively blocks bridge or endpoint resolution; consent + backup recommended
  HardPolicy  // Windows GPO or VPN strict kill switch that cannot be overridden via local NRPT
 }

 public sealed class ConflictItem {
  public string Id;
  public ConflictLayer Layer;
  public ConflictSeverity Severity;
  public string Source;         // e.g., AgUnlockerMarker, Zapret, AmneziaVPN, WindowsFirewall, GroupPolicy, Proxy, System
  public string Title;
  public string Detail;
  public string ActionHint;
  public bool CanAutoResolve;
  public bool RequiresConsent;
  public bool SuggestAltHosts;
  public string[] AffectedTargets=Array.Empty<string>();
 }

 public sealed class ForeignTargetHealthRecord {
  public string Target;
  public bool Healthy;
  public string Detail;
 }

 public sealed class NrptConflictRecord {
  public string Name,Namespace,NameServers,DisplayName,Comment,Kind,Source;
 }

 public sealed class FirewallBlockRecord {
  public string Name,DisplayName,Program,Protocol,RemotePort;
 }

 public sealed class ZapretState {
  public bool ActiveProcess;
  public bool ServiceInstalled;
  public bool ServiceRunning;
  public string InstallDir;
  public string StrategySummary;
  public string[] MissingHostExclusions=Array.Empty<string>();
  public string[] MissingIpExclusions=Array.Empty<string>();
  public bool HasExclusionConflict=>MissingHostExclusions.Length>0||MissingIpExclusions.Length>0;
 }

 public sealed class AmneziaState {
  public bool Installed;
  public bool ServiceRunning;
  public bool AdapterUp;
  public bool StrictKillSwitch;
  public bool SplitTunnelEnabled;
  public bool Port53BlockedLikely;
  public string[] AdapterNames=Array.Empty<string>();
  public string[] ActiveLoopbackClients=Array.Empty<string>();
 }

 public sealed class ProxyState {
  public bool WinInetEnabled;
  public string ProxyServer;
  public string AutoConfigUrl;
  public string WinHttpProxy;
  public bool IsLoopback;
  public bool? LoopbackReachable;
  public string[] EnvVars=Array.Empty<string>();
  public string[] IdeOverrides=Array.Empty<string>(); // "filePath|key=value"
  public bool IdeOverridesProbed;
  public string[] DeadIdeOverrides=Array.Empty<string>();
  public bool HasDeadLocalProxy=>WinInetEnabled&&IsLoopback&&LoopbackReachable==false;
 }

 public sealed class ConflictScanInput {
  public string EngineCode;
  public string JournalPhase;
  public bool BridgeActive;
  public bool PartialBridge;
  public bool CanPartialActivate;
  public bool UpgradeAvailable;
  public bool AltHostsActive;
  public bool HasConflictBackup;
  public bool PlainDnsMode;
  public string[] Targets=Array.Empty<string>();
  public string[] AppliedTargets=Array.Empty<string>();
  public string[] SkippedTargets=Array.Empty<string>();
  public string[] NarrowerForeignTargets=Array.Empty<string>();
  public ForeignTargetHealthRecord[] ForeignHealth=Array.Empty<ForeignTargetHealthRecord>();
  public string[] Servers=Array.Empty<string>();
  public string Template;
  public NrptConflictRecord[] NrptConflicts=Array.Empty<NrptConflictRecord>();
  public string[] StaleAgdnsRuleNames=Array.Empty<string>();
  public string[] HostsConflicts=Array.Empty<string>();
  public LocalPort53.Holder[] Port53Holders=Array.Empty<LocalPort53.Holder>();
  public bool AgDnsProcessRunning;
  public string[] AgDnsLoopbackConnections=Array.Empty<string>();
  public string[] AgDnsLoopbackListeners=Array.Empty<string>();
  public bool FirewallDefaultOutboundBlock;
  public FirewallBlockRecord[] FirewallBlockRules=Array.Empty<FirewallBlockRecord>();
  public ZapretState Zapret=new ZapretState();
  public AmneziaState Amnezia=new AmneziaState();
  public string[] OtherVpnAdapters=Array.Empty<string>();
  public ProxyState Proxy=new ProxyState();
  public string[] ProviderRoutes=Array.Empty<string>();
  public bool DohRegistrationConflict;
  public bool HasUserBackup;
 }

 public sealed class ConflictScanReport {
  public ConflictScanInput Input;
  public ConflictItem[] Items=Array.Empty<ConflictItem>();
  public bool HasAnyActionable=>Items.Any(i=>i.Severity!=ConflictSeverity.Info);
  public bool HasBlocking=>Items.Any(i=>i.Severity==ConflictSeverity.Blocking||i.Severity==ConflictSeverity.HardPolicy);
  public bool HasAutoSafeOnly=>Items.Any(i=>i.Severity==ConflictSeverity.AutoSafe)&&!HasBlocking;
  public bool HasGpoBlock=>Items.Any(i=>i.Source=="GroupPolicy"||i.Id=="nrpt-gpo");
  public bool HasAltHostsCandidate=>HasGpoBlock||Items.Any(i=>i.SuggestAltHosts);
  public bool CanResolveStale=>Items.Any(i=>i.Severity==ConflictSeverity.AutoSafe);
  public bool CanResolveNrpt=>Items.Any(i=>i.Layer==ConflictLayer.Nrpt&&i.RequiresConsent);
  public bool CanResolveHosts=>Items.Any(i=>i.Layer==ConflictLayer.Hosts&&i.Severity==ConflictSeverity.Blocking);
  public bool CanResolveDoh=>Items.Any(i=>i.Layer==ConflictLayer.Doh&&i.Severity==ConflictSeverity.Blocking);
  public bool CanResolveFirewall=>Items.Any(i=>i.Layer==ConflictLayer.Firewall&&i.Severity==ConflictSeverity.Blocking&&i.RequiresConsent);
  public bool CanResolveZapret=>Items.Any(i=>i.Layer==ConflictLayer.Zapret&&i.Severity==ConflictSeverity.Blocking);
  public bool CanResolveProxy=>Items.Any(i=>i.Layer==ConflictLayer.Proxy&&i.Severity==ConflictSeverity.Blocking&&i.RequiresConsent);
  public bool HasAnyBackup=>(Input?.HasConflictBackup??false)||(Input?.HasUserBackup??false);
 }

 public sealed class ConflictResolutionPlan {
  public bool ResolveStale=true;
  public bool ResolveNrpt;
  public bool ResolveHosts;
  public bool ResolveDoh;
  public bool ResolveFirewall;
  public bool ResolveZapret;
  public bool CleanDeadProxy;
  public bool CleanIdeProxy;
  public bool EnableAltHosts;
  public bool PermanentCleanup;
 }

 public sealed class ConflictResolutionOutcome {
  public bool Ok;
  public string Code;
  public string Message;
  public string EngineJson;
  public bool AltHostsActive;
  public int AppliedZapretFiles;
  public bool CleanedProxy;
 }

 internal sealed class UserConflictBackup {
  public int Schema{get;set;}=1;
  public string UpdatedUtc{get;set;}
  public string ProxyRestorePolicy{get;set;}="RestoreOnDisconnect";
  public int? ProxyEnable{get;set;}
  public string ProxyServer{get;set;}
  public string AutoConfigUrl{get;set;}
  public bool ProxySaved{get;set;}
  public List<IdeBackupEntry> IdeEntries{get;set;}=new List<IdeBackupEntry>();
  public List<ZapretFileBackup> ZapretFiles{get;set;}=new List<ZapretFileBackup>();
 }

 internal sealed class IdeBackupEntry {
  public string Path{get;set;}
  public string Key{get;set;}
  public string OriginalJsonValue{get;set;}
  public bool Existed{get;set;}
  public string RestorePolicy{get;set;}="RestoreOnDisconnect";
 }

 internal sealed class ZapretFileBackup {
  public string Path{get;set;}
  public bool Existed{get;set;}
  public string OriginalContent{get;set;}
  public string RestorePolicy{get;set;}="RestoreOnDisconnect";
 }

 public static class ConflictResolver {
  internal static string UserBackupPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),AppIdentity.StorageName,"conflict-user-backup.json");

  static bool IsEn=>L.En;
  static string T(string ru,string en)=>IsEn?en:ru;

  public static ConflictScanReport Scan(ConflictScanInput input) {
   if(input==null)throw new ArgumentNullException(nameof(input));
   var items=new List<ConflictItem>();

   // 1. Auto-safe stale AGDNS remnants
   if(input.StaleAgdnsRuleNames.Length>0){
    items.Add(new ConflictItem{
     Id="nrpt-stale-agdns",Layer=ConflictLayer.Nrpt,Severity=ConflictSeverity.AutoSafe,Source="AgDnsStale",
     Title=T("Устаревшие правила AGDNS ("+input.StaleAgdnsRuleNames.Length+")","Stale AGDNS rules ("+input.StaleAgdnsRuleNames.Length+")"),
     Detail=T("Оставшиеся правила прошлого запуска безопасно удалятся автоматически.","Leftover rules from an earlier run can be safely removed automatically."),
     CanAutoResolve=true,RequiresConsent=false
    });
   }

   // 2. Active/leftover NRPT conflicts
   var gpo=input.NrptConflicts.Where(r=>r.Kind=="GpoPolicy").ToArray();
   if(gpo.Length>0){
    var gpoTargets=gpo.Select(g=>g.Namespace).Where(x=>!string.IsNullOrEmpty(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    items.Add(new ConflictItem{
     Id="nrpt-gpo",Layer=ConflictLayer.Nrpt,Severity=ConflictSeverity.HardPolicy,Source="GroupPolicy",
     Title=T("Политика Windows (NRPT GPO)","Windows Group Policy (NRPT)"),
     Detail=string.Join(", ",gpoTargets),
     ActionHint=T("Групповая политика сильнее локального NRPT; используйте запасной режим hosts или измените GPO.","Group Policy overrides local NRPT; use Scoped Alternative hosts mode or update GPO."),
     SuggestAltHosts=true,
     AffectedTargets=gpoTargets
    });
   }

   var nonGpo=input.NrptConflicts.Where(r=>r.Kind!="GpoPolicy"&&r.Kind!="OwnedRuleDrifted").ToArray();
   if(nonGpo.Length>0){
    bool hasAgUnlocker=nonGpo.Any(r=>r.Source=="AgUnlockerMarker"||(r.Comment??"").Contains("AG_UNLOCKER",StringComparison.OrdinalIgnoreCase));
    string owner=hasAgUnlocker?(input.AgDnsProcessRunning?T("AG Unlocker (активен ag_dns.exe)","AG Unlocker (active ag_dns.exe)"):T("Оставшиеся правила AG Unlocker","Leftover AG Unlocker rules")):T("Стороннее правило NRPT","Third-party NRPT rule");
    var affected=nonGpo.Select(r=>r.Namespace).Where(x=>!string.IsNullOrEmpty(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    string ns=string.Join(", ",affected.Take(4));
    bool partialHealthy=input.PartialBridge&&input.ForeignHealth!=null&&input.ForeignHealth.Length>0&&input.ForeignHealth.All(h=>h.Healthy);
    items.Add(new ConflictItem{
     Id=hasAgUnlocker?"nrpt-ag-unlocker":"nrpt-foreign",Layer=ConflictLayer.Nrpt,
     Severity=partialHealthy?ConflictSeverity.Info:ConflictSeverity.Blocking,
     Source=hasAgUnlocker?"AgUnlockerMarker":"ForeignNrpt",
     Title=partialHealthy?(owner+T(" (сосуществует в частичном режиме)"," (coexisting in partial mode)")):owner,
     Detail=ns+(hasAgUnlocker&&input.AgDnsProcessRunning?T(" (перехватывает DNS через 127.0.0.53 / 53129)"," (intercepting DNS via 127.0.0.53 / 53129)"):"")
      +(input.AgDnsLoopbackConnections.Length>0?T("; активные сокеты: "," ; active sockets: ")+string.Join(", ",input.AgDnsLoopbackConnections):""),
     RequiresConsent=true,
     AffectedTargets=affected
    });
   }

   var drifted=input.NrptConflicts.Where(r=>r.Kind=="OwnedRuleDrifted").ToArray();
   if(drifted.Length>0){
    var driftTargets=drifted.Select(d=>d.Namespace).Where(x=>!string.IsNullOrEmpty(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    items.Add(new ConflictItem{
     Id="nrpt-owned-drifted",Layer=ConflictLayer.Nrpt,Severity=ConflictSeverity.Blocking,Source="OwnedRuleDrifted",
     Title=T("Правило AGDNS изменено извне","AGDNS NRPT rule modified externally"),
     Detail=string.Join(", ",driftTargets),
     ActionHint=T("Используйте «Восстановить» или разрешите сброс правила.","Use Restore or allow rule repair."),
     AffectedTargets=driftTargets
    });
   }

   // 3. Hosts conflicts (Engine.ps1 already ignores AGDNS_ALT_HOSTS_BEGIN..END)
   if(input.HostsConflicts.Length>0){
    items.Add(new ConflictItem{
     Id="hosts-conflict",Layer=ConflictLayer.Hosts,Severity=ConflictSeverity.Blocking,Source="Hosts",
     Title=T("Конфликтующие записи в файле hosts","Conflicting hosts file entries"),
     Detail=string.Join(", ",input.HostsConflicts.Take(4)),
     RequiresConsent=true
    });
   }

   // 4. DoH registration conflict
   if(input.DohRegistrationConflict||input.EngineCode=="DOH_REGISTRATION_CONFLICT"){
    items.Add(new ConflictItem{
     Id="doh-conflict",Layer=ConflictLayer.Doh,Severity=ConflictSeverity.Blocking,Source="WindowsDoh",
     Title=T("Чужая DoH-регистрация в Windows","Conflicting Windows DoH server registration"),
     Detail=T("Адрес DNS уже зарегистрирован с другим шаблоном DoH или разрешён fallback на UDP.","Server IP already registered with another DoH template or UDP fallback enabled."),
     RequiresConsent=true
    });
   }

   // 5. Port 53 / ag_dns.exe & 127.65.71.x:443 loopback proxy analysis
   if(input.AgDnsLoopbackListeners!=null&&input.AgDnsLoopbackListeners.Length>0){
    items.Add(new ConflictItem{
     Id="ag-unlocker-loopback",Layer=ConflictLayer.Proxy,
     Severity=ConflictSeverity.Blocking,
     Source="AgUnlocker",
     Title=T("Сторонний процесс AG Unlocker (ag_dns.exe) слушает 127.65.71.x:443","Third-party AG Unlocker (ag_dns.exe) is listening on 127.65.71.x:443"),
     Detail=string.Join(", ",input.AgDnsLoopbackListeners.Take(4)),
     ActionHint=T("Это не процесс AGDNS. Остановите или деактивируйте AG Unlocker (ag_dns.exe), чтобы убрать перехват HTTPS и ошибки 502 / TLS Reset.","This is not AGDNS. Stop or deactivate AG Unlocker (ag_dns.exe) to clear HTTPS interception and 502 / TLS Reset errors."),
     RequiresConsent=false
    });
   }
   if(input.Port53Holders.Length>0){
    bool agDnsOn53=input.Port53Holders.Any(h=>(h.Process??"").Contains("ag_dns",StringComparison.OrdinalIgnoreCase));
    items.Add(new ConflictItem{
     Id=agDnsOn53?"port53-agdns":"port53-info",Layer=ConflictLayer.Port53,
     Severity=ConflictSeverity.Info,
     Source=agDnsOn53?"AgUnlocker":"LocalPort53",
     Title=agDnsOn53?T("Порт 53 занят AG Unlocker (ag_dns.exe)","Port 53 held by AG Unlocker (ag_dns.exe)"):T("Порт 53 занят локальной службой (не мешает DoH)","Port 53 held by local service (does not block DoH)"),
     Detail=LocalPort53.Describe(input.Port53Holders),
     RequiresConsent=false
    });
   }

   // 6. Windows Firewall
   if(input.FirewallBlockRules.Length>0){
    string detail=string.Join(", ",input.FirewallBlockRules.Select(r=>string.IsNullOrEmpty(r.DisplayName)?r.Name:r.DisplayName).Take(3));
    items.Add(new ConflictItem{
     Id="firewall-explicit-block",Layer=ConflictLayer.Firewall,Severity=ConflictSeverity.HardPolicy,Source="WindowsFirewall",
     Title=T("Явная блокировка в Windows Firewall","Explicit Windows Firewall outbound block"),
     Detail=detail,
     ActionHint=T("Явное правило Block имеет приоритет над Allow; AGDNS не отключает правила безопасности. Разрешите DoH (порт 443) в брандмауэре Windows вручную.","An explicit Block rule overrides Allow rules; AGDNS does not disable security rules. Allow DoH (port 443) in Windows Firewall manually."),
     RequiresConsent=false
    });
   }else if(input.FirewallDefaultOutboundBlock){
    items.Add(new ConflictItem{
     Id="firewall-outbound-block",Layer=ConflictLayer.Firewall,Severity=ConflictSeverity.Blocking,Source="WindowsFirewall",
     Title=T("Блокировка в Windows Firewall","Windows Firewall outbound block"),
     Detail=T("Активный профиль Windows Firewall блокирует исходящий трафик по умолчанию","Active Windows Firewall profile defaults to Outbound Block"),
     ActionHint=T("Добавить точечные правила Allow для выбранного DoH (порт 443) без отключения защиты Windows.","Add scoped Outbound Allow rules for DoH (port 443) without disabling Windows Firewall."),
     RequiresConsent=true
    });
   }

   // 7. Zapret (winws.exe / zapret service)
   if(input.Zapret!=null&&(input.Zapret.ActiveProcess||input.Zapret.ServiceRunning)){
    bool needsExcl=input.Zapret.HasExclusionConflict;
    items.Add(new ConflictItem{
     Id=needsExcl?"zapret-no-exclusion":"zapret-compatible",Layer=ConflictLayer.Zapret,
     Severity=needsExcl?ConflictSeverity.Blocking:ConflictSeverity.Info,
     Source="Zapret",
     Title=needsExcl?T("Zapret (winws) может вмешиваться в DoH/HTTPS","Zapret (winws) may interfere with DoH/HTTPS"):T("Zapret активен с исключениями для моста","Zapret active with bridge exclusions"),
     Detail=needsExcl?T("Не хватает исключений: ","Missing exclusions: ")+string.Join(", ",input.Zapret.MissingHostExclusions.Concat(input.Zapret.MissingIpExclusions).Take(4)):(input.Zapret.StrategySummary??"list-exclude-user.txt / ipset-exclude-user.txt"),
     RequiresConsent=needsExcl
    });
   }

   // 8. AmneziaVPN & routing
   if(input.Amnezia!=null&&(input.Amnezia.AdapterUp||input.Amnezia.ServiceRunning)){
    bool realVpnProblem=input.Amnezia.StrictKillSwitch||input.EngineCode=="VPN_DNS_BLOCKED"||(input.PlainDnsMode&&input.Amnezia.AdapterUp);
    if(realVpnProblem){
     items.Add(new ConflictItem{
      Id=input.Amnezia.StrictKillSwitch?"amnezia-killswitch":"amnezia-dns-block",Layer=ConflictLayer.Vpn,
      Severity=input.Amnezia.StrictKillSwitch?ConflictSeverity.HardPolicy:ConflictSeverity.Blocking,
      Source="AmneziaVPN",
      Title=input.Amnezia.StrictKillSwitch?T("AmneziaVPN Kill Switch ограничивает трафик","AmneziaVPN Kill Switch restricts non-tunnel traffic"):T("AmneziaVPN блокирует порт 53 или перехватывает DNS","AmneziaVPN blocks port 53 or intercepts DNS"),
      Detail=string.Join("; ",new[]{input.Amnezia.AdapterNames.Length>0?string.Join(", ",input.Amnezia.AdapterNames):null,input.Amnezia.SplitTunnelEnabled?T("Split tunneling включён","Split tunneling enabled"):null}.Where(s=>!string.IsNullOrEmpty(s))),
      ActionHint=T("Включите DoH (443) или запасной режим hosts (без отключения kill switch).","Use DoH (443) or Scoped Alternative hosts mode (kill switch stays enabled)."),
      SuggestAltHosts=true
     });
     }else{
     items.Add(new ConflictItem{
      Id="amnezia-info",Layer=ConflictLayer.Vpn,Severity=ConflictSeverity.Info,Source="AmneziaVPN",
      Title=T("AmneziaVPN активен (без жёсткого kill switch)","AmneziaVPN active (no strict kill switch)"),
      Detail=string.Join(", ",input.Amnezia.AdapterNames)
     });
    }
   }

   if(input.OtherVpnAdapters!=null&&input.OtherVpnAdapters.Length>0){
    bool vpnBlocked=input.EngineCode=="VPN_DNS_BLOCKED"||input.PlainDnsMode;
    items.Add(new ConflictItem{
     Id="vpn-other-active",Layer=ConflictLayer.Vpn,
     Severity=vpnBlocked?ConflictSeverity.Blocking:ConflictSeverity.Info,
     Source="VpnAdapter",
     Title=vpnBlocked?T("Активный VPN/TUN может перехватывать DNS","Active VPN/TUN adapter may intercept DNS"):T("Обнаружен активный VPN/TUN-адаптер","Active VPN/TUN adapter detected"),
     Detail=string.Join(", ",input.OtherVpnAdapters.Take(4)),
     ActionHint=vpnBlocked?T("Проверьте split-tunneling, fake-IP (198.18.0.0/15) и системный DNS в настройках VPN-клиента.","Check split-tunneling, fake-IP (198.18.0.0/15), and system DNS settings in your VPN client."):null,
     SuggestAltHosts=vpnBlocked
    });
   }

   // 9. Proxy & IDE settings
   if(input.Proxy!=null){
    if(input.Proxy.HasDeadLocalProxy){
     items.Add(new ConflictItem{
      Id="proxy-dead-local",Layer=ConflictLayer.Proxy,Severity=ConflictSeverity.Blocking,Source="SystemProxy",
      Title=T("Неработающий локальный системный прокси","Unreachable local system proxy"),
      Detail=input.Proxy.ProxyServer+T(" не отвечает"," is unreachable"),
      RequiresConsent=true
     });
    }else if(input.Proxy.WinInetEnabled&&!string.IsNullOrEmpty(input.Proxy.ProxyServer)){
     items.Add(new ConflictItem{
      Id="proxy-active-info",Layer=ConflictLayer.Proxy,Severity=ConflictSeverity.Info,Source="SystemProxy",
      Title=T("Активен системный прокси","System proxy is active"),
      Detail=input.Proxy.ProxyServer
     });
    }
    if(!string.IsNullOrWhiteSpace(input.Proxy.AutoConfigUrl)){
     items.Add(new ConflictItem{
      Id="proxy-pac-info",Layer=ConflictLayer.Proxy,Severity=ConflictSeverity.Info,Source="SystemProxy",
      Title=T("Настроен PAC-скрипт прокси (AutoConfigURL)","Proxy PAC script configured (AutoConfigURL)"),
      Detail=input.Proxy.AutoConfigUrl
     });
    }
    if(!string.IsNullOrWhiteSpace(input.Proxy.WinHttpProxy)){
     items.Add(new ConflictItem{
      Id="proxy-winhttp-info",Layer=ConflictLayer.Proxy,Severity=ConflictSeverity.Info,Source="WinHttpProxy",
      Title=T("Настроен системный WinHTTP-прокси","System WinHTTP proxy is configured"),
      Detail=input.Proxy.WinHttpProxy
     });
    }
    if(input.Proxy.EnvVars!=null&&input.Proxy.EnvVars.Length>0){
     items.Add(new ConflictItem{
      Id="proxy-env-info",Layer=ConflictLayer.Proxy,Severity=ConflictSeverity.Info,Source="EnvProxy",
      Title=T("Заданы переменные окружения прокси","Proxy environment variables detected"),
      Detail=string.Join(", ",input.Proxy.EnvVars.Take(4))
     });
    }
    if(input.Proxy.IdeOverrides.Length>0){
     bool deadIde=input.Proxy.IdeOverridesProbed
      ?input.Proxy.DeadIdeOverrides.Length>0
      :input.Proxy.IdeOverrides.Any(o=>o.Contains("127.0.0.1")||o.Contains("localhost")||o.Contains("::1"));
     items.Add(new ConflictItem{
      Id="proxy-ide-override",Layer=ConflictLayer.Proxy,
      Severity=deadIde?ConflictSeverity.Blocking:ConflictSeverity.Info,
      Source="IdeSettings",
      Title=deadIde?T("Неработающий локальный прокси/URL в настройках Antigravity","Unreachable localhost proxy/URL override in Antigravity settings"):T("Настройки прокси в Antigravity","Proxy settings in Antigravity"),
      Detail=string.Join("; ",(deadIde&&input.Proxy.DeadIdeOverrides.Length>0?input.Proxy.DeadIdeOverrides:input.Proxy.IdeOverrides).Take(3)),
      RequiresConsent=deadIde
     });
    }
   }

   return new ConflictScanReport{Input=input,Items=items.ToArray()};
  }

  public static ConflictResolutionPlan DefaultPlan(ConflictScanReport report) {
   bool resolveNrpt=report.Items.Any(i=>i.Layer==ConflictLayer.Nrpt&&i.RequiresConsent&&i.Severity!=ConflictSeverity.Info);
   bool cleanDeadProxy=report.Input?.Proxy?.HasDeadLocalProxy??false;
   bool cleanIdeProxy=(report.Input?.Proxy!=null&&(report.Input.Proxy.IdeOverridesProbed?report.Input.Proxy.DeadIdeOverrides.Length>0:report.Input.Proxy.IdeOverrides.Any(o=>o.Contains("127.0.0.1")||o.Contains("localhost")||o.Contains("::1"))));
   bool onlyDeadAgUnlockerLeftover=
    resolveNrpt&&!report.CanResolveHosts&&!report.CanResolveDoh&&!report.CanResolveFirewall&&!report.CanResolveZapret&&!report.HasGpoBlock&&
    !(report.Input?.AgDnsProcessRunning??false)&&
    (report.Input?.AgDnsLoopbackListeners==null||report.Input.AgDnsLoopbackListeners.Length==0)&&
    report.Input?.NrptConflicts!=null&&report.Input.NrptConflicts.Length>0&&
    report.Input.NrptConflicts.All(r=>r.Source=="AgUnlockerMarker"||(r.Comment??"").Contains("AG_UNLOCKER",StringComparison.OrdinalIgnoreCase));
   bool onlyDeadLocalProxy=!resolveNrpt&&!report.CanResolveHosts&&!report.CanResolveDoh&&!report.CanResolveFirewall&&!report.CanResolveZapret&&!report.HasGpoBlock&&(cleanDeadProxy||cleanIdeProxy);
   var plan=new ConflictResolutionPlan{
    ResolveStale=report.CanResolveStale,
    ResolveNrpt=resolveNrpt,
    ResolveHosts=report.CanResolveHosts,
    ResolveDoh=report.CanResolveDoh,
    ResolveFirewall=report.CanResolveFirewall,
    ResolveZapret=report.CanResolveZapret,
    CleanDeadProxy=cleanDeadProxy,
    CleanIdeProxy=cleanIdeProxy,
    EnableAltHosts=report.HasGpoBlock&&!report.CanResolveHosts,
    PermanentCleanup=onlyDeadAgUnlockerLeftover||onlyDeadLocalProxy
   };
   return plan;
  }

  public static async Task<ConflictScanReport> ScanLiveAsync(string statusJson,string[] servers,string template,string[] targets,bool plainMode,CancellationToken ct) {
   var input=new ConflictScanInput{
    PlainDnsMode=plainMode,
    Servers=servers??Program.Servers,
    Template=string.IsNullOrWhiteSpace(template)?Program.DefaultTemplate:template,
    Targets=(targets!=null&&targets.Length>0)?targets:Program.Targets,
    HasUserBackup=HasUserBackup()
   };
   ParseEngineStatus(input,statusJson);
   await Task.Run(()=>{
    ct.ThrowIfCancellationRequested();
    try{input.Port53Holders=LocalPort53.Find(53,out _);}catch{}
    input.AgDnsProcessRunning=HasRunningProcess("ag_dns");
    input.AgDnsLoopbackListeners=FindAgDnsLoopbackListeners();
    if(input.AgDnsProcessRunning||input.AgDnsLoopbackListeners.Length>0){
     input.AgDnsLoopbackConnections=FindLoopbackConnectionsToPorts(new[]{53,443,53129,53130});
    }
    input.ProviderRoutes=Interference.Routes(input.Servers,EvidenceContext.BestInterfaceFor);
    ReadFirewallState(input);
    input.Zapret=InspectZapret(input.Servers,input.Template,input.Targets);
    input.Amnezia=InspectAmnezia();
    input.OtherVpnAdapters=InspectOtherVpns(input.Amnezia);
   },ct).ConfigureAwait(false);
   input.Proxy=await InspectProxyAsync(ct).ConfigureAwait(false);
   if((input.SkippedTargets.Length>0||input.NarrowerForeignTargets.Length>0)&&input.ForeignHealth.Length==0){
    input.ForeignHealth=await ProbeForeignTargetsAsync(input.SkippedTargets.Concat(input.NarrowerForeignTargets),ct).ConfigureAwait(false);
   }
   return Scan(input);
  }

  static readonly HashSet<string> ExtraDiagnosticForeignHosts=new HashSet<string>(StringComparer.OrdinalIgnoreCase){
   "a-api.anthropic.com","statsig.anthropic.com"
  };

  static async Task<ForeignTargetHealthRecord[]> ProbeForeignTargetsAsync(IEnumerable<string> targets,CancellationToken ct) {
   var list=new List<ForeignTargetHealthRecord>();
   var hosts=targets.Select(t=>(t??"").Trim().TrimStart('.')).Where(h=>!string.IsNullOrEmpty(h)&&(Program.Hosts.Contains(h)||ExtraDiagnosticForeignHosts.Contains(h))).Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToArray();
   if(hosts.Length==0)return list.ToArray();
   using var _=NetworkLifetime.OpenSession();
   foreach(string h in hosts){
    ct.ThrowIfCancellationRequested();
    try{
     object res=await Wire.SystemQueryAsync(h,1,ct).ConfigureAwait(false);
     string[] addrs=Array.Empty<string>();
     if(res is JsonElement je&&je.TryGetProperty("Addresses",out var ae)&&ae.ValueKind==JsonValueKind.Array){
      addrs=ae.EnumerateArray().Select(x=>x.GetString()).Where(s=>!string.IsNullOrEmpty(s)).ToArray();
     }
     bool anyBogus=addrs.Any(a=>AnswerSanity.IsBogus(a));
     bool ok=addrs.Length>0&&!anyBogus;
     list.Add(new ForeignTargetHealthRecord{Target=h,Healthy=ok,Detail=ok?string.Join(", ",addrs.Take(2)):(addrs.Length==0?"no A record":"bogus/loopback: "+string.Join(", ",addrs.Take(2)))});
    }catch(OperationCanceledException){throw;}
    catch(Exception ex){list.Add(new ForeignTargetHealthRecord{Target=h,Healthy=false,Detail=ex.Message});}
   }
   return list.ToArray();
  }

  internal static void ParseEngineStatus(ConflictScanInput input,string statusJson) {
   if(string.IsNullOrWhiteSpace(statusJson))return;
   try{
    using var doc=JsonDocument.Parse(statusJson);
    var root=doc.RootElement;
    if(root.ValueKind!=JsonValueKind.Object)return;
    if(root.TryGetProperty("Status",out var nested)&&nested.ValueKind==JsonValueKind.Object)root=nested;
    input.EngineCode=Str(root,"Code");
    input.JournalPhase=Str(root,"JournalPhase");
    input.BridgeActive=Bool(root,"Active");
    input.PartialBridge=Bool(root,"Partial");
    input.CanPartialActivate=Bool(root,"CanPartialActivate");
    input.UpgradeAvailable=Bool(root,"UpgradeAvailable");
    input.AltHostsActive=Bool(root,"AltHostsActive");
    input.HasConflictBackup=Bool(root,"HasConflictBackup");
    input.DohRegistrationConflict=input.EngineCode=="DOH_REGISTRATION_CONFLICT";
    input.AppliedTargets=StrArray(root,"AppliedTargets");
    input.SkippedTargets=StrArray(root,"SkippedTargets");
    input.NarrowerForeignTargets=StrArray(root,"NarrowerForeignTargets");
    if(root.TryGetProperty("ForeignHealth",out var fh)&&fh.ValueKind==JsonValueKind.Array){
     var fhList=new List<ForeignTargetHealthRecord>();
     foreach(var f in fh.EnumerateArray()){
      if(f.ValueKind!=JsonValueKind.Object)continue;
      string host=Str(f,"Host")??Str(f,"Target");
      string fhSt=Str(f,"Status")??"";
      if(!string.IsNullOrEmpty(host))fhList.Add(new ForeignTargetHealthRecord{Target=host,Healthy=fhSt=="Public",Detail=fhSt});
     }
     input.ForeignHealth=fhList.ToArray();
    }
    if(root.TryGetProperty("Conflicts",out var cf)&&cf.ValueKind==JsonValueKind.Array){
     var list=new List<NrptConflictRecord>();
     foreach(var c in cf.EnumerateArray()){
      if(c.ValueKind!=JsonValueKind.Object)continue;
      string ns=c.TryGetProperty("Namespace",out var nsv)?(nsv.ValueKind==JsonValueKind.Array?string.Join(",",nsv.EnumerateArray().Select(x=>x.GetString())):nsv.GetString()):"";
      string srv=c.TryGetProperty("NameServers",out var sv)?(sv.ValueKind==JsonValueKind.Array?string.Join(",",sv.EnumerateArray().Select(x=>x.GetString())):sv.GetString()):"";
      list.Add(new NrptConflictRecord{Name=Str(c,"Name"),Namespace=ns,NameServers=srv,DisplayName=Str(c,"DisplayName"),Comment=Str(c,"Comment"),Kind=Str(c,"Kind"),Source=Str(c,"Source")});
     }
     input.NrptConflicts=list.ToArray();
    }
    if(root.TryGetProperty("StaleAgdnsRules",out var st)&&st.ValueKind==JsonValueKind.Array){
     input.StaleAgdnsRuleNames=st.EnumerateArray().Select(s=>s.ValueKind==JsonValueKind.Object?Str(s,"Name"):s.GetString()).Where(s=>!string.IsNullOrEmpty(s)).ToArray();
    }
    if(root.TryGetProperty("HostsConflicts",out var hc)&&hc.ValueKind==JsonValueKind.Array){
     input.HostsConflicts=hc.EnumerateArray().Select(h=>h.ValueKind==JsonValueKind.Object?(Str(h,"Host")??Str(h,"Target")):h.GetString()).Where(s=>!string.IsNullOrEmpty(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
   }catch{}
  }

  static void ReadFirewallState(ConflictScanInput input) {
   dynamic fw=null;
   try{
    var fwType=Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
    if(fwType==null)return;
    fw=Activator.CreateInstance(fwType);
    int activeTypes=(int)fw.CurrentProfileTypes;
    if((activeTypes&1)!=0&&(int)fw.DefaultOutboundAction[1]==0)input.FirewallDefaultOutboundBlock=true;
    if((activeTypes&2)!=0&&(int)fw.DefaultOutboundAction[2]==0)input.FirewallDefaultOutboundBlock=true;
    if((activeTypes&4)!=0&&(int)fw.DefaultOutboundAction[4]==0)input.FirewallDefaultOutboundBlock=true;
    var blocks=new List<FirewallBlockRecord>();
    string exeLow=(Environment.ProcessPath??"").ToLowerInvariant();
    string currentSid=null;try{currentSid=System.Security.Principal.WindowsIdentity.GetCurrent()?.User?.Value;}catch{}
    foreach(dynamic rule in fw.Rules){
     try{
      if(!(bool)rule.Enabled)continue;
      if((int)rule.Direction!=2)continue; // NET_FW_RULE_DIR_OUT = 2
      if((int)rule.Action!=0)continue;    // NET_FW_ACTION_BLOCK = 0
      int rProfiles=(int)rule.Profiles;
      if(activeTypes!=0&&rProfiles!=0&&(rProfiles&activeTypes)==0)continue;
      int proto=(int)rule.Protocol;
      if(proto!=6&&proto!=17&&proto!=256)continue;
      string pkg=null;try{pkg=(string)rule.LocalAppPackageId;}catch{}
      if(!string.IsNullOrEmpty(pkg))continue; // AppContainer/UWP rules never apply to desktop binaries
      string owner=null;try{owner=(string)rule.LocalUserOwner;}catch{}
      if(!string.IsNullOrEmpty(owner)&&!string.IsNullOrEmpty(currentSid)&&!owner.Equals(currentSid,StringComparison.OrdinalIgnoreCase))continue;
      string authUsers=null;try{authUsers=(string)rule.LocalUserAuthorizedList;}catch{}
      if(IsRuleScopedToOtherLocalUser(authUsers,currentSid))continue;
      string svc=null;try{svc=(string)rule.serviceName;}catch{}
      if(!string.IsNullOrEmpty(svc)&&!svc.Equals("*",StringComparison.OrdinalIgnoreCase)&&!svc.Equals("Dnscache",StringComparison.OrdinalIgnoreCase))continue;
      string raddr="*";try{raddr=(string)rule.RemoteAddresses??"*";}catch{}
      if(IsLoopbackOnlyAddressSpec(raddr))continue;
      string rawApp=(string)rule.ApplicationName??"";
      string app=Environment.ExpandEnvironmentVariables(rawApp).ToLowerInvariant();
      string rports=(string)rule.RemotePorts??"";
      int dohPort=443;
      if(!string.IsNullOrWhiteSpace(input.Template)&&Uri.TryCreate(input.Template,UriKind.Absolute,out var tu)&&tu.Port>0&&tu.Port<=65535)dohPort=tu.Port;
      bool matchApp=string.IsNullOrEmpty(app)||app==exeLow||app.Contains("svchost.exe")||app.Contains("antigravity")||app.Contains("language_server");
      bool matchDoh=PortMatches(rports,dohPort)||(dohPort!=443&&PortMatches(rports,443));
      bool match53=PortMatches(rports,53);
      bool matchPort=input.PlainDnsMode?(match53||matchDoh):(matchDoh&&(proto==6||proto==256));
      if(!matchPort)continue;
      bool addrOverlap=AddressesOverlapServers(raddr,input.Servers);
      if(matchApp&&matchPort&&addrOverlap){
       blocks.Add(new FirewallBlockRecord{Name=(string)rule.Name,DisplayName=(string)rule.Name,Program=app,Protocol=proto.ToString(),RemotePort=rports});
      }
     }catch{}
     finally{try{if(rule!=null&&Marshal.IsComObject(rule))Marshal.FinalReleaseComObject(rule);}catch{}}
    }
    input.FirewallBlockRules=blocks.ToArray();
   }catch{}
   finally{try{if(fw!=null&&Marshal.IsComObject(fw))Marshal.FinalReleaseComObject(fw);}catch{}}
  }
  internal static bool IsRuleScopedToOtherLocalUser(string authorizedUsersSddl,string currentSid){
   if(string.IsNullOrWhiteSpace(authorizedUsersSddl)||authorizedUsersSddl=="*"||authorizedUsersSddl.Equals("Any",StringComparison.OrdinalIgnoreCase))return false;
   if(string.IsNullOrWhiteSpace(currentSid))return false;
   // SDDL format e.g. O:LSD:(A;;CC;;;S-1-5-21-...) — applies to current user only if currentSid or a universal well-known SID is listed.
   if(authorizedUsersSddl.IndexOf(currentSid,StringComparison.OrdinalIgnoreCase)>=0)return false;
   if(Regex.IsMatch(authorizedUsersSddl,@";;;(?:WD|AU|BU|BA|SY)\b",RegexOptions.IgnoreCase))return false;
   return Regex.IsMatch(authorizedUsersSddl,@"S-1-5-\d+",RegexOptions.IgnoreCase);
  }
  static bool PortMatches(string spec,int target){
   if(string.IsNullOrWhiteSpace(spec)||spec=="*")return true;
   foreach(string part in spec.Split(new[]{','},StringSplitOptions.RemoveEmptyEntries)){
    string s=part.Trim();
    if(int.TryParse(s,out int p)&&p==target)return true;
    int dash=s.IndexOf('-');
    if(dash>0&&int.TryParse(s.Substring(0,dash),out int lo)&&int.TryParse(s.Substring(dash+1),out int hi)&&target>=lo&&target<=hi)return true;
   }
   return false;
  }
  static bool IsLoopbackOnlyAddressSpec(string raddr){
   if(string.IsNullOrWhiteSpace(raddr)||raddr=="*")return false;
   var parts=raddr.Split(new[]{','},StringSplitOptions.RemoveEmptyEntries);
   return parts.Length>0&&parts.All(p=>{string s=p.Trim();return s.StartsWith("127.",StringComparison.Ordinal)||s=="::1"||s.StartsWith("::1/",StringComparison.Ordinal)||s.StartsWith("fe80:",StringComparison.OrdinalIgnoreCase)||s.StartsWith("169.254.",StringComparison.Ordinal);});
  }
  internal static bool AddressesOverlapServers(string raddr,string[] servers){
   if(string.IsNullOrWhiteSpace(raddr)||raddr=="*"||servers==null||servers.Length==0)return true;
   var parts=raddr.Split(new[]{','},StringSplitOptions.RemoveEmptyEntries).Select(x=>x.Trim()).ToArray();
   if(parts.Any(p=>p=="*"||p=="0.0.0.0/0.0.0.0"||p=="0.0.0.0/0"||p=="::/0"))return true;
   foreach(string srv in servers){
    if(!IPAddress.TryParse(srv,out var srvIp))continue;
    foreach(string p in parts){
     if(IpSpecMatches(p,srvIp))return true;
    }
   }
   return false;
  }
  static bool IpSpecMatches(string spec,IPAddress target){
   if(string.IsNullOrWhiteSpace(spec))return false;
   int slash=spec.IndexOf('/');
   if(slash>0){
    if(!IPAddress.TryParse(spec.Substring(0,slash),out var net)||net.AddressFamily!=target.AddressFamily)return false;
    string maskPart=spec.Substring(slash+1);
    byte[] tb=target.GetAddressBytes(),nb=net.GetAddressBytes();
    if(int.TryParse(maskPart,out int prefix)){
     int bits=tb.Length*8;if(prefix<0||prefix>bits)return false;
     int full=prefix/8,rem=prefix%8;
     for(int i=0;i<full;i++)if(tb[i]!=nb[i])return false;
     if(rem>0){byte m=(byte)(0xFF<<(8-rem));if((tb[full]&m)!=(nb[full]&m))return false;}
     return true;
    }
    if(IPAddress.TryParse(maskPart,out var maskIp)&&maskIp.AddressFamily==target.AddressFamily){
     byte[] mb=maskIp.GetAddressBytes();
     for(int i=0;i<tb.Length;i++)if((tb[i]&mb[i])!=(nb[i]&mb[i]))return false;
     return true;
    }
    return false;
   }
   int dash=spec.IndexOf('-');
   if(dash>0){
    if(!IPAddress.TryParse(spec.Substring(0,dash),out var lo)||!IPAddress.TryParse(spec.Substring(dash+1),out var hi))return false;
    if(lo.AddressFamily!=target.AddressFamily||hi.AddressFamily!=target.AddressFamily)return false;
    byte[] tb=target.GetAddressBytes(),lb=lo.GetAddressBytes(),hb=hi.GetAddressBytes();
    int Cmp(byte[] a,byte[] b){for(int i=0;i<a.Length;i++){if(a[i]!=b[i])return a[i].CompareTo(b[i]);}return 0;}
    return Cmp(tb,lb)>=0&&Cmp(tb,hb)<=0;
   }
   return IPAddress.TryParse(spec,out var single)&&single.Equals(target);
  }

  internal static ZapretState InspectZapret(string[] servers,string template,string[] targets,string overrideDir=null) {
   var z=new ZapretState{ActiveProcess=HasRunningProcess("winws")||HasRunningProcess("winws2")};
   string imgPath=null;
   try{
    using var svcKey=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\zapret");
    if(svcKey!=null){z.ServiceInstalled=true;imgPath=svcKey.GetValue("ImagePath") as string;}
   }catch{}
   z.ServiceRunning=z.ServiceInstalled&&IsServiceRunning("zapret");
   string dir=overrideDir;
   if(string.IsNullOrEmpty(dir)&&!string.IsNullOrEmpty(imgPath))dir=ExtractZapretDirFromCommandLine(imgPath);
   if(string.IsNullOrEmpty(dir)&&z.ActiveProcess)dir=TryGetProcessDirectory("winws")??TryGetProcessDirectory("winws2");
   z.InstallDir=dir;
   if(!z.ActiveProcess&&!z.ServiceRunning)return z;
   var desiredHosts=DesiredZapretHosts(template,targets);
   var desiredIps=servers??Array.Empty<string>();
   if(!string.IsNullOrEmpty(dir)&&Directory.Exists(dir)){
    string listBase=Path.Combine(dir,"lists","list-exclude.txt");
    string listUser=Path.Combine(dir,"lists","list-exclude-user.txt");
    string ipBase=Path.Combine(dir,"lists","ipset-exclude.txt");
    string ipUser=Path.Combine(dir,"lists","ipset-exclude-user.txt");
    var hostSet=ReadLinesSet(listUser);hostSet.UnionWith(ReadLinesSet(listBase));
    var rawIpSet=ReadLinesSet(ipUser);rawIpSet.UnionWith(ReadLinesSet(ipBase));
    var ipSet=new HashSet<string>(rawIpSet.Select(NormalizeZapretIp),StringComparer.OrdinalIgnoreCase);
    z.MissingHostExclusions=desiredHosts.Where(h=>!hostSet.Contains(h)).ToArray();
    z.MissingIpExclusions=desiredIps.Where(ip=>!ipSet.Contains(NormalizeZapretIp(ip))).ToArray();
    bool hasListGoogle=File.Exists(Path.Combine(dir,"lists","list-google.txt"));
    z.StrategySummary="dir="+Path.GetFileName(dir)+"; host-exclusions="+(desiredHosts.Length-z.MissingHostExclusions.Length)+"/"+desiredHosts.Length
     +(hasListGoogle?"; list-google.txt present (restart winws after changes)":"");
   }else{
    z.MissingHostExclusions=desiredHosts;z.MissingIpExclusions=desiredIps;
    z.StrategySummary="winws active (directory unknown)";
   }
   return z;
  }
  static string NormalizeZapretIp(string ip){
   string s=(ip??"").Trim();
   if(s.EndsWith("/32",StringComparison.Ordinal))s=s.Substring(0,s.Length-3);
   else if(s.EndsWith("/128",StringComparison.Ordinal))s=s.Substring(0,s.Length-4);
   return s;
  }

  internal static string[] DesiredZapretHosts(string template,string[] targets) {
   var list=new List<string>();
   if(Uri.TryCreate(template,UriKind.Absolute,out var u)&&!string.IsNullOrWhiteSpace(u.IdnHost)&&!IPAddress.TryParse(u.IdnHost,out _)){
    list.Add(u.IdnHost.ToLowerInvariant());
   }
   foreach(string t in targets??Array.Empty<string>()){
    if(string.IsNullOrWhiteSpace(t))continue;
    list.Add(t.Trim().TrimStart('.').ToLowerInvariant());
   }
   return list.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
  }

  internal static string ExtractZapretDirFromCommandLine(string cmd) {
   if(string.IsNullOrWhiteSpace(cmd))return null;
   var m=Regex.Match(cmd,"([A-Za-z]:\\\\[^\"\\r\\n]+?\\\\(?:bin\\\\winws2?\\.exe|winws2?\\.exe))",RegexOptions.IgnoreCase);
   if(!m.Success)return null;
   string exe=m.Groups[1].Value;
   string dir=Path.GetDirectoryName(exe);
   if(dir!=null&&Path.GetFileName(dir).Equals("bin",StringComparison.OrdinalIgnoreCase))dir=Path.GetDirectoryName(dir);
   return dir;
  }

  static AmneziaState InspectAmnezia() {
   var a=new AmneziaState();
   bool explicitStrictKs=false,regularKs=false;
   try{
    foreach(string sub in new[]{@"SOFTWARE\AmneziaVPN.ORG\AmneziaVPN",@"SOFTWARE\AmneziaVPN\AmneziaVPN"}){
     using var key=Registry.LocalMachine.OpenSubKey(sub);
     if(key!=null){
      a.Installed=true;
      if(key.GetValue("strictKillSwitchEnabled")!=null)explicitStrictKs|=ReadBoolOrInt(key.GetValue("strictKillSwitchEnabled"));
      if(key.GetValue("killSwitchEnabled")!=null)regularKs|=ReadBoolOrInt(key.GetValue("killSwitchEnabled"));
      a.SplitTunnelEnabled|=ReadBoolOrInt(key.GetValue("splitTunnelingEnabled"))||ReadBoolOrInt(key.GetValue("appSplitTunnelingEnabled"))||ReadBoolOrInt(key.GetValue("sitesSplitTunnelingEnabled"))||ReadBoolOrInt(key.GetValue("appsSplitTunnelingEnabled"));
     }
    }
   }catch{}
   try{
    using var cu=Registry.CurrentUser.OpenSubKey(@"Software\AmneziaVPN.ORG\AmneziaVPN\Conf");
    if(cu!=null){
     a.Installed=true;
     object ks=cu.GetValue("killSwitchEnabled");
     if(ks!=null)regularKs|=ReadBoolOrInt(ks);
     object sks=cu.GetValue("strictKillSwitchEnabled");
     if(sks!=null)explicitStrictKs|=ReadBoolOrInt(sks);
     a.SplitTunnelEnabled|=ReadBoolOrInt(cu.GetValue("sitesSplitTunnelingEnabled"))||ReadBoolOrInt(cu.GetValue("appsSplitTunnelingEnabled"))||ReadBoolOrInt(cu.GetValue("splitTunnelingEnabled"));
    }
   }catch{}
   a.ServiceRunning=IsServiceRunning("AmneziaVPN-service")||IsServiceRunning("AmneziaWGTunnel$AmneziaVPN")||IsServiceRunning("AmneziaWG");
   try{
    var nics=NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up&&((n.Name+" "+n.Description).Contains("Amnezia",StringComparison.OrdinalIgnoreCase)||((a.Installed||a.ServiceRunning)&&(n.Name+" "+n.Description).Contains("WireGuard",StringComparison.OrdinalIgnoreCase)))).ToArray();
    a.AdapterNames=nics.Select(n=>n.Name).ToArray();
    a.AdapterUp=nics.Length>0;
   }catch{}
   // Regular killSwitchEnabled only restricts traffic while the tunnel is active; strictKillSwitchEnabled applies even when disconnected.
   a.StrictKillSwitch=explicitStrictKs||(a.AdapterUp&&regularKs);
   a.Port53BlockedLikely=a.AdapterUp&&a.ServiceRunning;
   return a;
  }

  static string[] InspectOtherVpns(AmneziaState amnezia) {
   try{
    var amnSet=new HashSet<string>(amnezia?.AdapterNames??Array.Empty<string>(),StringComparer.OrdinalIgnoreCase);
    var nics=NetworkInterface.GetAllNetworkInterfaces().Select(n=>(n.Name,n.Description,n.NetworkInterfaceType==NetworkInterfaceType.Tunnel,n.OperationalStatus==OperationalStatus.Up));
    return Doctor.VpnNames(nics).Where(name=>!amnSet.Contains(name)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
   }catch{return Array.Empty<string>();}
  }

  [StructLayout(LayoutKind.Sequential)]
  struct WINHTTP_PROXY_INFO {
   public uint dwAccessType;
   public IntPtr lpszProxy;
   public IntPtr lpszProxyBypass;
  }
  [DllImport("winhttp.dll",SetLastError=true)]
  static extern bool WinHttpGetDefaultProxyConfiguration(ref WINHTTP_PROXY_INFO proxyInfo);
  [DllImport("kernel32.dll",SetLastError=true)]
  static extern IntPtr GlobalFree(IntPtr hMem);

  static string ReadWinHttpDefaultProxy() {
   var info=new WINHTTP_PROXY_INFO();
   try{
    if(!WinHttpGetDefaultProxyConfiguration(ref info))return null;
    if(info.dwAccessType==3&&info.lpszProxy!=IntPtr.Zero){ // WINHTTP_ACCESS_TYPE_NAMED_PROXY = 3
     string px=Marshal.PtrToStringUni(info.lpszProxy);
     return string.IsNullOrWhiteSpace(px)?null:px.Trim();
    }
   }catch{}
   finally{
    if(info.lpszProxy!=IntPtr.Zero)try{GlobalFree(info.lpszProxy);}catch{}
    if(info.lpszProxyBypass!=IntPtr.Zero)try{GlobalFree(info.lpszProxyBypass);}catch{}
   }
   return null;
  }

  static async Task<ProxyState> InspectProxyAsync(CancellationToken ct) {
   var p=new ProxyState{EnvVars=Interference.ProxySignals(Environment.GetEnvironmentVariable).ToArray(),WinHttpProxy=ReadWinHttpDefaultProxy()};
   try{
    using var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings",false);
    if(key!=null){
     p.WinInetEnabled=key.GetValue("ProxyEnable") is int en&&en==1;
     p.ProxyServer=key.GetValue("ProxyServer") as string;
     p.AutoConfigUrl=key.GetValue("AutoConfigURL") as string;
    }
   }catch{}
   if(p.WinInetEnabled&&!string.IsNullOrWhiteSpace(p.ProxyServer)){
    var ports=TryParseLoopbackEndpoints(p.ProxyServer);
    if(ports.Length>0){
     p.IsLoopback=true;
     bool anyAlive=false;
     foreach(int port in ports){if(await ProbeLoopbackTcpAsync(port,300,ct).ConfigureAwait(false)){anyAlive=true;break;}}
     p.LoopbackReachable=anyAlive;
    }
   }
   p.IdeOverrides=InspectIdeOverrides();
   p.IdeOverridesProbed=true;
   var deadIde=new List<string>();
   foreach(string item in p.IdeOverrides){
    int eq=item.IndexOf('=');
    if(eq<0||eq+1>=item.Length)continue;
    string val=item.Substring(eq+1);
    var ports=TryParseLoopbackEndpoints(val);
    if(ports.Length==0)continue;
    bool anyAlive=false;
    foreach(int port in ports){if(await ProbeLoopbackTcpAsync(port,300,ct).ConfigureAwait(false)){anyAlive=true;break;}}
    if(!anyAlive)deadIde.Add(item);
   }
   p.DeadIdeOverrides=deadIde.ToArray();
   return p;
  }

  internal static string[] InspectIdeOverrides() {
   var found=new List<string>();
   try{
    string root=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    if(string.IsNullOrEmpty(root)||!Directory.Exists(root))return found.ToArray();
    foreach(string dir in Directory.EnumerateDirectories(root,"Antigravity*").Take(16)){
     string path=Path.Combine(dir,"User","settings.json");
     if(!File.Exists(path))continue;
     try{
      using var fs=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
      if(fs.Length>256*1024)continue;
      using var sr=new StreamReader(fs,Encoding.UTF8);
      using var doc=JsonDocument.Parse(sr.ReadToEnd().TrimStart('\uFEFF'),new JsonDocumentOptions{AllowTrailingCommas=true,CommentHandling=JsonCommentHandling.Skip});
      if(doc.RootElement.ValueKind!=JsonValueKind.Object)continue;
      foreach(string key in new[]{"http.proxy","jetski.cloudCodeUrl"}){
       if(doc.RootElement.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String&&!string.IsNullOrWhiteSpace(v.GetString())){
        found.Add(path+"|"+key+"="+v.GetString());
       }
      }
     }catch{}
    }
   }catch{}
   return found.ToArray();
  }

  internal static int[] TryParseLoopbackEndpoints(string proxyServer) {
   var ports=new List<int>();
   if(string.IsNullOrWhiteSpace(proxyServer))return Array.Empty<int>();
   foreach(string part in proxyServer.Split(';')){
    string ep=part.Contains('=')?part.Substring(part.IndexOf('=')+1):part;
    ep=ep.Trim();
    if(string.IsNullOrEmpty(ep))continue;
    if(!Uri.TryCreate(ep.Contains("://")?ep:"http://"+ep,UriKind.Absolute,out var u))continue;
    string host=u.DnsSafeHost;
    if(host=="127.0.0.1"||host.Equals("localhost",StringComparison.OrdinalIgnoreCase)||host=="::1"||host.StartsWith("127.",StringComparison.Ordinal)){
     if(u.Port>0&&u.Port<=65535&&!ports.Contains(u.Port))ports.Add(u.Port);
    }
   }
   return ports.ToArray();
  }

  static async Task<bool> ProbeLoopbackTcpAsync(int port,int timeoutMs,CancellationToken ct) {
   foreach(var addr in new[]{IPAddress.Loopback,IPAddress.IPv6Loopback}){
    try{
     using var tcp=new TcpClient(addr.AddressFamily);
     using var linked=CancellationTokenSource.CreateLinkedTokenSource(ct);
     linked.CancelAfter(timeoutMs);
     await tcp.ConnectAsync(addr,port,linked.Token).ConfigureAwait(false);
     return true;
    }catch(OperationCanceledException){if(ct.IsCancellationRequested)throw;}
    catch{}
   }
   return false;
  }

  public static async Task<ConflictResolutionOutcome> ExecuteAsync(ConflictResolutionPlan plan,ConflictScanReport scan,string[] servers,string template,CancellationToken ct,string profileName=null) {
   if(plan==null)throw new ArgumentNullException(nameof(plan));
   bool needEngine=plan.ResolveStale||plan.ResolveNrpt||plan.ResolveHosts||plan.ResolveDoh||plan.ResolveFirewall||plan.EnableAltHosts;
   string engineJson=null;string code="CONFLICT_RESOLVED";bool altHostsActive=false;
   if(needEngine){
    var opts=new ConflictActionOptions{
     Stale=plan.ResolveStale,Nrpt=plan.ResolveNrpt,Hosts=plan.ResolveHosts,
     Doh=plan.ResolveDoh,Firewall=plan.ResolveFirewall,AltHosts=plan.EnableAltHosts,
     PermanentCleanup=plan.PermanentCleanup
    };
    string preparedRev=null;long? preparedUntil=null;
    bool plain=scan?.Input?.PlainDnsMode??!WindowsCapabilities.NativeDohSupported;
    var prep=await Program.Engine("prepare",false,plain,servers,template,profileName,ct).ConfigureAwait(false);
    if(prep.Code!=0||string.IsNullOrWhiteSpace(prep.Output)){
     string prepCode=ExtractCode(prep.Output);
     return new ConflictResolutionOutcome{Ok=false,Code=prepCode,Message=L.Code(CodeTable.Lookup(prepCode)).Text,EngineJson=prep.Output};
    }
    try{
     using(var doc=JsonDocument.Parse(prep.Output)){
      if(doc.RootElement.TryGetProperty("Revision",out var r)&&r.ValueKind==JsonValueKind.String)preparedRev=r.GetString();
      if(doc.RootElement.TryGetProperty("ExpiresUtcMs",out var u)&&u.TryGetInt64(out long uv))preparedUntil=uv;
     }
    }catch{
     return new ConflictResolutionOutcome{Ok=false,Code="ENGINE_INVALID_RESPONSE",Message=L.Code(CodeTable.Lookup("ENGINE_INVALID_RESPONSE")).Text,EngineJson=prep.Output};
    }
    preparedUntil??=DateTimeOffset.UtcNow.AddSeconds(240).ToUnixTimeMilliseconds();
    var res=Program.IsAdmin()
     ?await Program.RunAdmittedAdminMutationAsync("resolve-conflicts",false,plain,servers,template,profileName,ct,false,opts,preparedRev,preparedUntil).ConfigureAwait(false)
     :await Program.Elevate("resolve-conflicts",false,plain,servers,template,profileName,ct,false,null,preparedRev,preparedUntil,null,null,null,opts).ConfigureAwait(false);
    engineJson=res.Output;
    code=ExtractCode(res.Output);
    bool engineOk=res.Code==0&&(code=="CONFLICT_RESOLVED"||code=="ALT_HOSTS_ACTIVE");
    if(!engineOk){
     return new ConflictResolutionOutcome{
      Ok=false,Code=code,Message=L.Code(CodeTable.Lookup(code)).Text,EngineJson=res.Output,
      AltHostsActive=code=="ALT_HOSTS_ACTIVE"
     };
    }
    altHostsActive=code=="ALT_HOSTS_ACTIVE";
   }

   int zapretApplied=0;bool cleanedProxy=false;bool zapretFailed=false;bool userBackupUnreadable=false;
   string userPolicy=plan.PermanentCleanup?"PermanentCleanup":"RestoreOnDisconnect";
   bool needUserWork=plan.CleanDeadProxy||plan.CleanIdeProxy||plan.ResolveZapret;
   if(needUserWork){
    await Task.Run(()=>{
     WithUserBackupLock(()=>{
      var loaded=LoadUserBackup(null,out bool unreadable);
      if(unreadable){userBackupUnreadable=true;return;}
      var backup=loaded??new UserConflictBackup();
      try{
       if(plan.CleanDeadProxy){cleanedProxy|=BackupAndCleanWinInetProxy(backup,userPolicy);}
       if(plan.CleanIdeProxy){
        string[] deadOnly=scan?.Input?.Proxy!=null&&scan.Input.Proxy.IdeOverridesProbed?scan.Input.Proxy.DeadIdeOverrides:null;
        cleanedProxy|=BackupAndCleanIdeOverrides(backup,deadOnly,userPolicy);
       }
       if(plan.ResolveZapret){
        if(scan?.Input?.Zapret!=null&&!string.IsNullOrEmpty(scan.Input.Zapret.InstallDir)){
         zapretApplied=ApplyZapretExclusions(scan.Input.Zapret.InstallDir,servers,template,scan.Input.Targets,backup,userPolicy);
         if(zapretApplied==0&&scan.Input.Zapret.HasExclusionConflict)zapretFailed=true;
        }else{zapretFailed=true;}
       }
      }finally{SaveUserBackup(backup);}
     });
    },ct).ConfigureAwait(false);
   }

   if(userBackupUnreadable){
    return new ConflictResolutionOutcome{
     Ok=false,Code="USER_BACKUP_UNREADABLE",
     Message=T("Файл пользовательской резервной копии повреждён (conflict-user-backup.json). Удалите или проверьте его вручную перед изменением прокси/Zapret.","User conflict backup file is corrupt (conflict-user-backup.json). Remove or inspect it before modifying proxy/Zapret settings."),
     EngineJson=engineJson,AltHostsActive=altHostsActive,AppliedZapretFiles=zapretApplied,CleanedProxy=cleanedProxy
    };
   }

   if(plan.ResolveZapret&&zapretFailed){
    return new ConflictResolutionOutcome{
     Ok=false,Code="ZAPRET_EXCLUSION_FAILED",
     Message=T("Не удалось записать исключения Zapret (папка не найдена или нет прав записи).","Could not write Zapret exclusions (folder unknown or access denied)."),
     EngineJson=engineJson,AltHostsActive=altHostsActive,AppliedZapretFiles=zapretApplied,CleanedProxy=cleanedProxy
    };
   }

   string okMsg=L.Code(CodeTable.Lookup(code)).Text;
   if(zapretApplied>0){
    okMsg+=" "+T("Перезапустите Zapret/winws, чтобы новые исключения вступили в силу.","Restart Zapret/winws for the new exclusions to take effect.");
   }
   return new ConflictResolutionOutcome{
    Ok=true,Code=code,Message=okMsg,EngineJson=engineJson,
    AltHostsActive=altHostsActive,AppliedZapretFiles=zapretApplied,CleanedProxy=cleanedProxy
   };
  }

  public static async Task<ConflictResolutionOutcome> RollbackAllAsync(string[] servers,string template,CancellationToken ct) {
   string machineBackup=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),AppIdentity.StorageName,"conflict-backup.json");
   if(!File.Exists(machineBackup)&&HasUserBackup()){
    bool userOk=await Task.Run(()=>RollbackUserBackup(),ct).ConfigureAwait(false);
    if(!userOk)return new ConflictResolutionOutcome{Ok=false,Code="USER_BACKUP_ROLLBACK_FAILED",Message=T("Не удалось откатить часть пользовательских настроек (прокси/Zapret). Проверьте права доступа и conflict-user-backup.json.","Could not roll back some user settings (proxy/Zapret). Check permissions and conflict-user-backup.json.")};
    return new ConflictResolutionOutcome{Ok=true,Code="CONFLICT_ROLLBACK_DONE",Message=L.Code(CodeTable.Lookup("CONFLICT_ROLLBACK_DONE")).Text};
   }
   var res=Program.IsAdmin()
    ?await Program.RunAdmittedAdminMutationAsync("rollback-conflicts",false,false,servers,template,null,ct).ConfigureAwait(false)
    :await Program.Elevate("rollback-conflicts",false,false,servers,template,null,ct).ConfigureAwait(false);
   string code=ExtractCode(res.Output);
   bool ok=res.Code==0;
   if(ok&&HasUserBackup()){
    bool userOk=await Task.Run(()=>RollbackUserBackup(),ct).ConfigureAwait(false);
    if(!userOk)return new ConflictResolutionOutcome{Ok=false,Code="USER_BACKUP_ROLLBACK_FAILED",Message=T("Системные правила восстановлены, но не удалось откатить пользовательские настройки (прокси/Zapret).","System rules were restored, but user settings (proxy/Zapret) could not be rolled back."),EngineJson=res.Output};
   }
   return new ConflictResolutionOutcome{Ok=ok,Code=code,Message=L.Code(CodeTable.Lookup(code)).Text,EngineJson=res.Output};
  }

  [DllImport("wininet.dll",SetLastError=true)]
  static extern bool InternetSetOption(IntPtr hInternet,int dwOption,IntPtr lpBuffer,int dwBufferLength);
  static void NotifyWinInetProxyChanged(){
   try{
    InternetSetOption(IntPtr.Zero,39,IntPtr.Zero,0); // INTERNET_OPTION_SETTINGS_CHANGED
    InternetSetOption(IntPtr.Zero,37,IntPtr.Zero,0); // INTERNET_OPTION_REFRESH
   }catch{}
  }

  internal static bool BackupAndCleanWinInetProxy(UserConflictBackup backup,string restorePolicy="RestoreOnDisconnect") {
   try{
    using var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings",true);
    if(key==null)return false;
    int? en=key.GetValue("ProxyEnable") as int?;
    string srv=key.GetValue("ProxyServer") as string;
    if(en!=1)return false;
    if(!backup.ProxySaved){backup.ProxySaved=true;backup.ProxyRestorePolicy=restorePolicy;backup.ProxyEnable=en;backup.ProxyServer=srv;backup.AutoConfigUrl=null;}
    key.SetValue("ProxyEnable",0,RegistryValueKind.DWord);
    NotifyWinInetProxyChanged();
    return true;
   }catch{return false;}
  }

  static Dictionary<string,JsonElement> ParseJsonObjectMap(string raw) {
   return JsonSerializer.Deserialize<Dictionary<string,JsonElement>>(raw.TrimStart('\uFEFF'),new JsonSerializerOptions{AllowTrailingCommas=true,ReadCommentHandling=JsonCommentHandling.Skip});
  }

  internal static bool BackupAndCleanIdeOverrides(UserConflictBackup backup,string[] onlyDeadItems=null,string restorePolicy="RestoreOnDisconnect") {
   bool any=false;
   var allowedDead=onlyDeadItems!=null?new HashSet<string>(onlyDeadItems,StringComparer.OrdinalIgnoreCase):null;
   foreach(string item in InspectIdeOverrides()){
    if(allowedDead!=null&&!allowedDead.Contains(item))continue;
    int sep=item.IndexOf('|');int eq=item.IndexOf('=',sep+1);
    if(sep<=0||eq<=sep)continue;
    string path=item.Substring(0,sep),keyName=item.Substring(sep+1,eq-sep-1),val=item.Substring(eq+1);
    if(TryParseLoopbackEndpoints(val).Length==0)continue;
    try{
     string raw=File.ReadAllText(path,Encoding.UTF8);
     var map=ParseJsonObjectMap(raw);
     if(map==null||!map.TryGetValue(keyName,out var existing))continue;
     if(!backup.IdeEntries.Any(e=>e.Path.Equals(path,StringComparison.OrdinalIgnoreCase)&&e.Key==keyName)){
      backup.IdeEntries.Add(new IdeBackupEntry{Path=path,Key=keyName,OriginalJsonValue=existing.GetRawText(),Existed=true,RestorePolicy=restorePolicy});
     }
     // Preserve JSONC comments when the target property is a single line; otherwise fall back to re-serialization.
     string propPattern=@"(?m)^[ \t]*"""+Regex.Escape(keyName)+@"""[ \t]*:[ \t]*""(?:\\.|[^""\\])*""[ \t]*,?[ \t]*(?://[^\r\n]*)?\r?\n?";
     string edited=Regex.Replace(raw,propPattern,"");
     bool validEdited=edited!=raw;
     if(validEdited){try{using var check=JsonDocument.Parse(edited.TrimStart('\uFEFF'),new JsonDocumentOptions{AllowTrailingCommas=true,CommentHandling=JsonCommentHandling.Skip});validEdited=!check.RootElement.TryGetProperty(keyName,out _);}catch{validEdited=false;}}
     if(validEdited){WriteTextAtomic(path,edited);}
     else{map.Remove(keyName);WriteTextAtomic(path,JsonSerializer.Serialize(map,new JsonSerializerOptions{WriteIndented=true}));}
     any=true;
    }catch{}
   }
   return any;
  }

  internal static int ApplyZapretExclusions(string zapretDir,string[] servers,string template,string[] targets,UserConflictBackup backup,string restorePolicy="RestoreOnDisconnect") {
   try{
    int updated=0;
    string listsDir=Path.Combine(zapretDir,"lists");
    Directory.CreateDirectory(listsDir);
    updated+=AppendScopedExclusionFile(Path.Combine(listsDir,"list-exclude-user.txt"),DesiredZapretHosts(template,targets),backup,restorePolicy);
    updated+=AppendScopedExclusionFile(Path.Combine(listsDir,"ipset-exclude-user.txt"),servers??Array.Empty<string>(),backup,restorePolicy);
    return updated;
   }catch(UnauthorizedAccessException){return 0;}
   catch(IOException){return 0;}
  }

  static int AppendScopedExclusionFile(string path,IEnumerable<string> entries,UserConflictBackup backup,string restorePolicy="RestoreOnDisconnect") {
   var toAdd=entries.Where(e=>!string.IsNullOrWhiteSpace(e)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
   if(toAdd.Length==0)return 0;
   bool existed=File.Exists(path);
   string orig=existed?File.ReadAllText(path,Encoding.UTF8):"";
   var existingSet=new HashSet<string>(orig.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries).Select(l=>{
    string clean=l.Split('#')[0].Trim();
    if(clean.EndsWith("/32",StringComparison.Ordinal))clean=clean.Substring(0,clean.Length-3);
    else if(clean.EndsWith("/128",StringComparison.Ordinal))clean=clean.Substring(0,clean.Length-4);
    return clean;
   }),StringComparer.OrdinalIgnoreCase);
   var missing=toAdd.Where(e=>!existingSet.Contains(e)).ToArray();
   if(missing.Length==0)return 0;
   if(!backup.ZapretFiles.Any(z=>z.Path.Equals(path,StringComparison.OrdinalIgnoreCase))){
    backup.ZapretFiles.Add(new ZapretFileBackup{Path=path,Existed=existed,OriginalContent=orig,RestorePolicy=restorePolicy});
   }
   var sb=new StringBuilder(orig);
   if(sb.Length>0&&!orig.EndsWith("\n",StringComparison.Ordinal))sb.AppendLine();
   foreach(string item in missing)sb.AppendLine(item);
   WriteTextAtomic(path,sb.ToString());
   return 1;
  }

  internal static bool RollbackUserBackup(string backupPath=null,bool onlyRestoreOnDisconnect=false) {
   string bp=backupPath??UserBackupPath;
   bool allOk=true;
   try{
    WithUserBackupLock(()=>{
     var backup=LoadUserBackup(bp,out bool unreadable);
     if(unreadable){allOk=false;return;}
     if(backup==null)return;
     var remaining=new UserConflictBackup();
     if(backup.ProxySaved){
      bool shouldRestore=!onlyRestoreOnDisconnect||string.IsNullOrEmpty(backup.ProxyRestorePolicy)||backup.ProxyRestorePolicy=="RestoreOnDisconnect";
      if(!shouldRestore){
       remaining.ProxySaved=true;remaining.ProxyRestorePolicy=backup.ProxyRestorePolicy;remaining.ProxyEnable=backup.ProxyEnable;remaining.ProxyServer=backup.ProxyServer;remaining.AutoConfigUrl=backup.AutoConfigUrl;
      }else{
       try{
        using var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings",true);
        if(key==null)throw new UnauthorizedAccessException("Internet Settings key unavailable");
        if(backup.ProxyEnable.HasValue)key.SetValue("ProxyEnable",backup.ProxyEnable.Value,RegistryValueKind.DWord);
        if(backup.ProxyServer!=null)key.SetValue("ProxyServer",backup.ProxyServer,RegistryValueKind.String);
        if(backup.AutoConfigUrl!=null)key.SetValue("AutoConfigURL",backup.AutoConfigUrl,RegistryValueKind.String);
        NotifyWinInetProxyChanged();
       }catch{
        allOk=false;
        remaining.ProxySaved=true;remaining.ProxyRestorePolicy=backup.ProxyRestorePolicy;remaining.ProxyEnable=backup.ProxyEnable;remaining.ProxyServer=backup.ProxyServer;remaining.AutoConfigUrl=backup.AutoConfigUrl;
       }
      }
     }
     foreach(var ide in backup.IdeEntries){
      bool shouldRestore=!onlyRestoreOnDisconnect||string.IsNullOrEmpty(ide.RestorePolicy)||ide.RestorePolicy=="RestoreOnDisconnect";
      if(!shouldRestore){remaining.IdeEntries.Add(ide);continue;}
      try{
       if(!File.Exists(ide.Path))continue;
       var map=ParseJsonObjectMap(File.ReadAllText(ide.Path,Encoding.UTF8))??new Dictionary<string,JsonElement>();
       if(ide.Existed){using var vdoc=JsonDocument.Parse(ide.OriginalJsonValue);map[ide.Key]=vdoc.RootElement.Clone();}
       else map.Remove(ide.Key);
       WriteTextAtomic(ide.Path,JsonSerializer.Serialize(map,new JsonSerializerOptions{WriteIndented=true}));
      }catch{allOk=false;remaining.IdeEntries.Add(ide);}
     }
     foreach(var z in backup.ZapretFiles){
      bool shouldRestore=!onlyRestoreOnDisconnect||string.IsNullOrEmpty(z.RestorePolicy)||z.RestorePolicy=="RestoreOnDisconnect";
      if(!shouldRestore){remaining.ZapretFiles.Add(z);continue;}
      try{
       if(!z.Existed){if(File.Exists(z.Path))File.Delete(z.Path);}
       else WriteTextAtomic(z.Path,z.OriginalContent??"");
      }catch{allOk=false;remaining.ZapretFiles.Add(z);}
     }
     SaveUserBackup(remaining,bp);
    });
   }catch{allOk=false;}
   return allOk;
  }

  static void WithUserBackupLock(Action action){
   Mutex m=null;bool acquired=false;
   try{
    m=new Mutex(false,@"Local\"+AppIdentity.StorageName+"UserConflictBackup");
    try{acquired=m.WaitOne(5000);}catch(AbandonedMutexException){acquired=true;}
    if(!acquired)throw new TimeoutException("USER_BACKUP_LOCK_TIMEOUT");
    action();
   }finally{
    if(acquired){try{m?.ReleaseMutex();}catch{}}
    m?.Dispose();
   }
  }

  internal static bool HasUserBackup(string backupPath=null) {
   var b=LoadUserBackup(backupPath,out bool unreadable);
   return unreadable||(b!=null&&(b.ProxySaved||b.IdeEntries.Count>0||b.ZapretFiles.Count>0));
  }

  internal static UserConflictBackup LoadUserBackup(string backupPath=null)=>LoadUserBackup(backupPath,out _);

  internal static UserConflictBackup LoadUserBackup(string backupPath,out bool unreadable) {
   unreadable=false;
   string bp=backupPath??UserBackupPath;
   try{
    if(!File.Exists(bp))return null;
    return JsonSerializer.Deserialize<UserConflictBackup>(File.ReadAllText(bp,Encoding.UTF8));
   }catch{unreadable=File.Exists(bp);return null;}
  }

  internal static void SaveUserBackup(UserConflictBackup backup,string backupPath=null) {
   string bp=backupPath??UserBackupPath;
   if(backup==null||(!backup.ProxySaved&&backup.IdeEntries.Count==0&&backup.ZapretFiles.Count==0)){
    try{if(File.Exists(bp))File.Delete(bp);}catch{}
    return;
   }
   backup.UpdatedUtc=DateTime.UtcNow.ToString("o");
   Directory.CreateDirectory(Path.GetDirectoryName(bp));
   WriteTextAtomic(bp,JsonSerializer.Serialize(backup,new JsonSerializerOptions{WriteIndented=true}));
  }

  static void WriteTextAtomic(string path,string content) {
   if(File.Exists(path)&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("CONFLICT_BACKUP_REPARSE_POINT");
   string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
   byte[] bytes=new UTF8Encoding(false).GetBytes(content??"");
   try{
    using(var fs=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,FileOptions.WriteThrough)){fs.Write(bytes,0,bytes.Length);fs.Flush(true);}
    if(File.Exists(path))File.Replace(tmp,path,null,true);else File.Move(tmp,path);
   }finally{try{if(File.Exists(tmp))File.Delete(tmp);}catch{}}
  }

  static HashSet<string> ReadLinesSet(string path) {
   var set=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   try{
    if(!File.Exists(path))return set;
    foreach(string line in File.ReadAllLines(path,Encoding.UTF8)){
     string clean=line.Split('#')[0].Trim();
     if(!string.IsNullOrEmpty(clean))set.Add(clean);
    }
   }catch{}
   return set;
  }

  static bool HasRunningProcess(string name) {
   try{var p=Process.GetProcessesByName(name);bool any=p.Length>0;foreach(var x in p)x.Dispose();return any;}
   catch{return false;}
  }

  static string TryGetProcessDirectory(string name) {
   Process[] procs=null;
   try{
    procs=Process.GetProcessesByName(name);
    foreach(var p in procs){
     try{string fn=p.MainModule?.FileName;if(!string.IsNullOrEmpty(fn)){string d=Path.GetDirectoryName(fn);if(d!=null&&Path.GetFileName(d).Equals("bin",StringComparison.OrdinalIgnoreCase))d=Path.GetDirectoryName(d);return d;}}catch{}
    }
   }catch{}
   finally{if(procs!=null)foreach(var p in procs)try{p.Dispose();}catch{}}
   return null;
  }

  const uint ScManagerConnect=0x0001;
  const uint ServiceQueryStatus=0x0004;
  const uint ServiceRunningState=0x00000004;
  [StructLayout(LayoutKind.Sequential)]
  struct SERVICE_STATUS {
   public uint dwServiceType,dwCurrentState,dwControlsAccepted,dwWin32ExitCode,dwServiceSpecificExitCode,dwCheckPoint,dwWaitHint;
  }
  [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
  static extern IntPtr OpenSCManagerW(string machineName,string databaseName,uint desiredAccess);
  [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
  static extern IntPtr OpenServiceW(IntPtr scm,string serviceName,uint desiredAccess);
  [DllImport("advapi32.dll",SetLastError=true)]
  static extern bool QueryServiceStatus(IntPtr service,out SERVICE_STATUS status);
  [DllImport("advapi32.dll",SetLastError=true)]
  static extern bool CloseServiceHandle(IntPtr handle);

  internal static bool IsDnsClientServiceRunning()=>IsServiceRunning("Dnscache");

  // Direct Win32 SCM query: locale-independent, zero subprocess spawn, works unelevated with SERVICE_QUERY_STATUS.
  internal static bool IsServiceRunning(string serviceName) {
   if(string.IsNullOrWhiteSpace(serviceName))return false;
   IntPtr scm=IntPtr.Zero,svc=IntPtr.Zero;
   try{
    scm=OpenSCManagerW(null,null,ScManagerConnect);
    if(scm==IntPtr.Zero)return false;
    svc=OpenServiceW(scm,serviceName,ServiceQueryStatus);
    if(svc==IntPtr.Zero)return false;
    return QueryServiceStatus(svc,out var st)&&st.dwCurrentState==ServiceRunningState;
   }catch{return false;}
   finally{
    if(svc!=IntPtr.Zero)try{CloseServiceHandle(svc);}catch{}
    if(scm!=IntPtr.Zero)try{CloseServiceHandle(scm);}catch{}
   }
  }

  static bool ReadBoolOrInt(object v)=>v is int iv?iv!=0:v is string sv&&(sv.Equals("true",StringComparison.OrdinalIgnoreCase)||sv=="1");

  [DllImport("iphlpapi.dll",SetLastError=true)]
  static extern uint GetExtendedTcpTable(IntPtr table,ref int size,bool order,int af,int tableClass,uint reserved);
  static string FormatIpv4LittleEndian(uint addr) =>
   (addr&0xFF)+"."+((addr>>8)&0xFF)+"."+((addr>>16)&0xFF)+"."+((addr>>24)&0xFF);

  internal static bool IsAgUnlockerLoopbackAddress(uint addrLittleEndian) =>
   (addrLittleEndian&0xFF)==127&&((addrLittleEndian>>8)&0xFF)==65&&((addrLittleEndian>>16)&0xFF)==71;

  static bool TryReadExtendedTcpTable(out IntPtr buf,out int size) {
   buf=IntPtr.Zero;size=0;
   for(int attempt=0;attempt<4;attempt++){
    uint rc=GetExtendedTcpTable(IntPtr.Zero,ref size,false,2,5,0);
    if(size<=4)return false;
    IntPtr mem=Marshal.AllocHGlobal(size);
    rc=GetExtendedTcpTable(mem,ref size,false,2,5,0);
    if(rc==0){buf=mem;return true;}
    Marshal.FreeHGlobal(mem);
    if(rc!=122)return false; // ERROR_INSUFFICIENT_BUFFER
   }
   return false;
  }

  static string[] FindAgDnsLoopbackListeners() {
   var found=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   try{
    if(!TryReadExtendedTcpTable(out IntPtr buf,out int size))return Array.Empty<string>();
    try{
     int count=Marshal.ReadInt32(buf);int rowSize=24;
     for(int i=0;i<count&&4+(i+1)*rowSize<=size;i++){
      IntPtr row=IntPtr.Add(buf,4+i*rowSize);
      int state=Marshal.ReadInt32(row,0);if(state!=2)continue; // MIB_TCP_STATE_LISTEN = 2
      uint lAddr=(uint)Marshal.ReadInt32(row,4);
      int lPort=((Marshal.ReadByte(row,8)<<8)|Marshal.ReadByte(row,9));
      int pid=Marshal.ReadInt32(row,20);
      string procName="pid "+pid;
      try{using var pr=Process.GetProcessById(pid);procName=pr.ProcessName+".exe";}catch{}
      bool isAgDnsProc=procName.Contains("ag_dns",StringComparison.OrdinalIgnoreCase);
      if(IsAgUnlockerLoopbackAddress(lAddr)||(isAgDnsProc&&(lAddr&0xFF)==127)){
       found.Add(procName+" @ "+FormatIpv4LittleEndian(lAddr)+":"+lPort);
      }
     }
    }finally{Marshal.FreeHGlobal(buf);}
   }catch{}
   return found.ToArray();
  }

  static string[] FindLoopbackConnectionsToPorts(int[] remotePorts) {
   var found=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   try{
    if(!TryReadExtendedTcpTable(out IntPtr buf,out int size))return Array.Empty<string>();
    try{
     int count=Marshal.ReadInt32(buf);int rowSize=24;
     for(int i=0;i<count&&4+(i+1)*rowSize<=size;i++){
      IntPtr row=IntPtr.Add(buf,4+i*rowSize);
      int state=Marshal.ReadInt32(row,0);if(state!=5)continue; // MIB_TCP_STATE_ESTAB
      uint rAddr=(uint)Marshal.ReadInt32(row,12);
      if((rAddr&0xFF)!=127)continue;
      int rPort=((Marshal.ReadByte(row,16)<<8)|Marshal.ReadByte(row,17));
      if(!IsAgUnlockerLoopbackAddress(rAddr)&&!remotePorts.Contains(rPort))continue;
      int pid=Marshal.ReadInt32(row,20);
      try{using var pr=Process.GetProcessById(pid);found.Add(pr.ProcessName+".exe -> "+FormatIpv4LittleEndian(rAddr)+":"+rPort);}catch{}
     }
    }finally{Marshal.FreeHGlobal(buf);}
   }catch{}
   return found.ToArray();
  }

  static string Str(JsonElement e,string name)=>e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
  static bool Bool(JsonElement e,string name)=>e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.True;
  static string[] StrArray(JsonElement e,string name){
   if(!e.TryGetProperty(name,out var v)||v.ValueKind!=JsonValueKind.Array)return Array.Empty<string>();
   return v.EnumerateArray().Where(x=>x.ValueKind==JsonValueKind.String).Select(x=>x.GetString()).Where(s=>!string.IsNullOrEmpty(s)).ToArray();
  }
  static string ExtractCode(string json){
   if(string.IsNullOrWhiteSpace(json))return "ENGINE_ERROR";
   try{using var doc=JsonDocument.Parse(json);return Str(doc.RootElement,"Code")??"ENGINE_ERROR";}
   catch{return "ENGINE_ERROR";}
  }
 }
}
