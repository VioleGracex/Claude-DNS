using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace AntigravityGeminiDns {
 internal sealed class EnvReport {
  public bool VpnOrProxyActive;
  public bool HasOverlap;
  public bool HasConflict;
  public string VpnSource="";
  public string WorkingViaVpn="";
  public string[] ConflictingApps=Array.Empty<string>();
  public string BannerText="";
  public string DetailText="";
 }

 internal static class EnvironmentInspector {
  static readonly (string Proc,string Label,bool IsConflict)[] KnownTools={
   ("Vair","Vair Proxy/VPN",false),
   ("v2rayN","v2rayN",false),
   ("sing-box","sing-box",false),
   ("xray","Xray",false),
   ("clash","Clash",false),
   ("mihomo","Mihomo",false),
   ("nekobox","NekoBox",false),
   ("nekoray","NekoRay",false),
   ("hiddify","Hiddify",false),
   ("AmneziaVPN","AmneziaVPN",false),
   ("ExitLag","ExitLag",false),
   ("Cloudflare WARP","Cloudflare WARP",false),
   ("wireguard","WireGuard",false),
   ("openvpn","OpenVPN",false),
   ("ag_dns","AG Unlocker (ag_dns.exe)",true),
   ("ag_unlocker","AG Unlocker (ag_unlocker.exe)",true),
   ("winws","Zapret (winws.exe)",true),
   ("winws2","Zapret 2 (winws2.exe)",true),
   ("goodbyedpi","GoodbyeDPI",true)
  };

  internal static EnvReport Inspect(bool bridgeActive,bool hasNrptConflict,string conflictServices) {
   var report=new EnvReport();
   var vpnSources=new List<string>();
   var conflictApps=new List<string>();
   string proxyServer=null,pacUrl=null,proxyOwner=null;

   try {
    using var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings",false);
    if(key?.GetValue("ProxyEnable") is int en&&en==1&&key.GetValue("ProxyServer") is string srv&&!string.IsNullOrWhiteSpace(srv))
     proxyServer=srv.Trim();
    if(key?.GetValue("AutoConfigURL") is string pac&&!string.IsNullOrWhiteSpace(pac))
     pacUrl=pac.Trim();
   }catch{}

   if(!string.IsNullOrWhiteSpace(proxyServer)) {
    var m=Regex.Match(proxyServer,@":(\d{2,5})\b");
    if(m.Success&&int.TryParse(m.Groups[1].Value,out int port)&&port>0&&port<=65535) {
     try {
      var holders=LocalPort53.Find(port);
      var owner=holders.FirstOrDefault(h=>!string.IsNullOrWhiteSpace(h.Process));
      if(owner!=null)proxyOwner=owner.Process;
     }catch{}
    }
    string src=string.IsNullOrWhiteSpace(proxyOwner)?("System Proxy ("+proxyServer+")"):(proxyOwner+" ("+proxyServer+")");
    vpnSources.Add(src);
   }else if(!string.IsNullOrWhiteSpace(pacUrl)) {
    vpnSources.Add("System PAC ("+pacUrl+")");
   }

   try {
    var nics=NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up)
     .Select(n=>(n.Name,n.Description,n.NetworkInterfaceType==NetworkInterfaceType.Tunnel,true));
    foreach(string va in Doctor.VpnNames(nics)) {
     if(!vpnSources.Contains(va,StringComparer.OrdinalIgnoreCase))vpnSources.Add("VPN Adapter: "+va);
    }
   }catch{}

   foreach(var (proc,label,isConf) in KnownTools) {
    try {
     var running=Process.GetProcessesByName(proc);
     if(running.Length>0) {
      if(isConf){if(!conflictApps.Contains(label,StringComparer.OrdinalIgnoreCase))conflictApps.Add(label);}
      else if(vpnSources.Count==0||proc.Equals("ExitLag",StringComparison.OrdinalIgnoreCase)||proc.Equals("Vair",StringComparison.OrdinalIgnoreCase)) {
       if(!vpnSources.Any(v=>v.IndexOf(proc,StringComparison.OrdinalIgnoreCase)>=0))vpnSources.Add(label);
      }
     }
     foreach(var p in running)p.Dispose();
    }catch{}
   }

   if(!string.IsNullOrWhiteSpace(conflictServices)&&!conflictApps.Contains(conflictServices,StringComparer.OrdinalIgnoreCase))
    conflictApps.Add(conflictServices);

   report.VpnOrProxyActive=vpnSources.Count>0;
   report.VpnSource=string.Join(", ",vpnSources);
   report.ConflictingApps=conflictApps.ToArray();
   report.HasConflict=hasNrptConflict||conflictApps.Count>0;
   report.HasOverlap=bridgeActive&&report.VpnOrProxyActive;

   if(!string.IsNullOrWhiteSpace(proxyServer)||!string.IsNullOrWhiteSpace(pacUrl)) {
    report.WorkingViaVpn=L.En
     ?"Browsers (Brave/Chrome/Edge), Discord, Antigravity IDE, Electron apps (via OS System Proxy)"
     :"Браузеры (Brave/Chrome/Edge), Discord, Antigravity IDE, Electron (через системный прокси)";
   }else if(report.VpnOrProxyActive) {
    report.WorkingViaVpn=L.En
     ?"All internet traffic on active VPN tunnel (browsers, Discord, CLI, apps)"
     :"Весь трафик через активный VPN-туннель (браузеры, Discord, CLI, приложения)";
   }else {
    report.WorkingViaVpn=L.En?"None (direct ISP + AI DNS rules)":"Нет (обычная сеть + правила AI DNS)";
   }

   if(report.HasConflict) {
    string cList=string.Join(", ",report.ConflictingApps);
    report.BannerText=L.En
     ?("Conflict detected: "+cList+(report.VpnOrProxyActive?" · VPN: "+report.VpnSource:"")+" · Click to inspect")
     :("Конфликт: "+cList+(report.VpnOrProxyActive?" · VPN: "+report.VpnSource:"")+" · Нажмите для деталей");
   }else if(report.HasOverlap) {
    report.BannerText=L.En
     ?("VPN/Proxy + AI DNS overlap: "+report.VpnSource+" · Brave & Discord route via "+(!string.IsNullOrWhiteSpace(proxyOwner)?proxyOwner:"VPN/Proxy"))
     :("Совмещение VPN/прокси и AI DNS: "+report.VpnSource+" · Браузеры и Discord идут через "+(!string.IsNullOrWhiteSpace(proxyOwner)?proxyOwner:"VPN/прокси"));
   }else if(report.VpnOrProxyActive) {
    report.BannerText=L.En
     ?("VPN/Proxy active: "+report.VpnSource+" · Apps using it: Brave, Discord, IDE")
     :("Активен VPN/прокси: "+report.VpnSource+" · Через него работают: браузер, Discord, IDE");
   }else {
    report.BannerText=L.En
     ?"Network clear · No active VPN/Proxy or conflicting DNS tools"
     :"Сеть чиста · Конфликтующих VPN/DNS-программ не найдено";
   }

   var lines=new List<string>{
    (L.En?"VPN / Proxy source: ":"Источник VPN / прокси: ")+(report.VpnOrProxyActive?report.VpnSource:(L.En?"None detected":"Не обнаружен")),
    (L.En?"Working via VPN/Proxy: ":"Работает через VPN/прокси: ")+report.WorkingViaVpn,
    (L.En?"Overlapping VPN + AI DNS: ":"Пересечение VPN и AI DNS: ")+(report.HasOverlap?(L.En?"Yes — System Proxy / VPN handles browser & Discord traffic while AI DNS handles NRPT DNS lookups.":"Да — системный прокси/VPN ведёт трафик браузеров и Discord, а AI DNS меняет только DNS."):(L.En?"No":"Нет")),
    (L.En?"Conflicting apps / DNS tools: ":"Конфликтующие приложения / DNS: ")+(report.ConflictingApps.Length>0?string.Join(", ",report.ConflictingApps):(L.En?"None":"Нет"))
   };
   if(report.HasConflict) {
    lines.Add("");
    lines.Add(L.En
     ?"How to resolve: Close the conflicting app (or click 'Check conflict' on the Bridge page to safely remove foreign DNS rules)."
     :"Как исправить: закройте конфликтующую программу или нажмите «Проверить конфликт» на главной странице.");
   }
   report.DetailText=string.Join("\r\n",lines);
   return report;
  }
 }
}
