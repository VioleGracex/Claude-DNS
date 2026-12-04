using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AntigravityGeminiDns {
 // What must never leave the computer inside a support report. Values come from the machine (live) or from a test.
 public sealed class RedactionContext {
  public string UserName,MachineName,DomainName,ProfileDir;
  public string[] ExtraPaths=new string[0];     // other personal folders (redirected Documents, Desktop, temp ...)
  public string[] Ssids=new string[0];

  public static RedactionContext Live(Func<string[]> ssids=null) {
   string F(Environment.SpecialFolder f){try{return Environment.GetFolderPath(f);}catch{return null;}}
   string profile=Environment.GetEnvironmentVariable("USERPROFILE")??F(Environment.SpecialFolder.UserProfile);
   var extra=new[]{F(Environment.SpecialFolder.LocalApplicationData),F(Environment.SpecialFolder.ApplicationData),F(Environment.SpecialFolder.MyDocuments),F(Environment.SpecialFolder.DesktopDirectory),F(Environment.SpecialFolder.MyPictures),F(Environment.SpecialFolder.MyMusic),F(Environment.SpecialFolder.MyVideos),Path.GetTempPath(),Environment.GetEnvironmentVariable("TEMP"),Environment.GetEnvironmentVariable("TMP"),Environment.GetEnvironmentVariable("OneDrive")}
    .Where(x=>!string.IsNullOrWhiteSpace(x)).Select(x=>x.TrimEnd('\\','/')).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
   string[] names;try{names=(ssids??SupportReport.ReadSsids)()??new string[0];}catch{names=new string[0];}
   return new RedactionContext{UserName=Environment.UserName,MachineName=Environment.MachineName,DomainName=Environment.UserDomainName,ProfileDir=profile,ExtraPaths=extra,Ssids=names};
  }
 }

 public sealed class OperationEntry {
  public string Utc,Action,Code,Profile;public bool Ok;
 }

 public sealed class ReportInput {
  public DateTime GeneratedUtc;public string ExeVersion,CatalogVersion,CatalogUpdated,Os;
  public string JournalPhase,Profile;public string JournalJson;public string HealthKind,HealthCode,HealthUtc;
  public OperationEntry[] Operations=new OperationEntry[0];
  public bool CustomProfile;       // a profile the user entered: its name, host and addresses stay out of the report
  public bool MaskSensitive=true;  // mask IPs, local paths, VPN adapter names and Port 53 processes by default
  public string SelectedServices;
  public string[] EffectiveRules=Array.Empty<string>();
  public PatchTargetStatus[] PatchStatuses=Array.Empty<PatchTargetStatus>();
  public string[] RecentLogs=Array.Empty<string>();
  public string DiagnosisJson;     // the engine's `diagnose` output, or null when it was not run / failed
  public string DiagnosisCode;
  public string DoctorText;        // Doctor.ToText() of this run, or null when Doctor was not run
 }

 // Bounded local history of operations (code only, never output text): %LocalAppData%\AntigravityDnsUnlocker\operations.json, the last MaxEntries entries.
 public sealed class OperationHistory {
  public const int MaxEntries=50;
  readonly string path;readonly object gate=new object();
  static readonly JsonSerializerOptions Json=new JsonSerializerOptions{WriteIndented=true,IncludeFields=true};
  public OperationHistory(string path=null){this.path=path??DefaultPath;}
  public static string DefaultPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),AppIdentity.StorageName,"operations.json");
  static string Clip(string s,int n)=>s==null?"":(s.Length>n?s.Substring(0,n):s);

  public OperationEntry[] Load() {
   lock(gate) {
    try{if(!File.Exists(path))return new OperationEntry[0];var list=JsonSerializer.Deserialize<List<OperationEntry>>(File.ReadAllText(path,Encoding.UTF8),Json);return (list??new List<OperationEntry>()).Where(e=>e!=null).ToArray();}catch{return new OperationEntry[0];}
   }
  }
  public void Append(string action,string code,bool ok,string profile,DateTime? utc=null) {
   lock(gate) {
    try {
     var list=Load().ToList();
     list.Add(new OperationEntry{Utc=(utc??DateTime.UtcNow).ToString("o"),Action=Clip(action,24),Code=Clip(code,64),Ok=ok,Profile=Clip(profile,64)});
     if(list.Count>MaxEntries)list=list.Skip(list.Count-MaxEntries).ToList();
     Directory.CreateDirectory(Path.GetDirectoryName(path));
     string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
     try{
      File.WriteAllText(tmp,JsonSerializer.Serialize(list,Json),new UTF8Encoding(false));
      if(File.Exists(path))File.Replace(tmp,path,null,ignoreMetadataErrors:true);else File.Move(tmp,path);
     }finally{try{if(File.Exists(tmp))File.Delete(tmp);}catch{}}
    }catch{}   // history is a convenience; it must never break an operation
   }
  }
 }

  public static class SupportReport {
  public const int ReportOperations=20;
  public const string UserTag="<user>",ComputerTag="<computer>",SsidTag="<ssid>",ProfileTag="<profile>",PathTag="<personal-path>",IpTag="<ip>",LocalPathTag="<local-path>",UncPathTag="<unc-path>",VpnTag="<vpn-adapter>",ProcessTag="<local-process>",RedactedTag="[REDACTED]",JwtTag="<jwt>";
  static readonly string[] Tags={UserTag,ComputerTag,SsidTag,ProfileTag,PathTag,IpTag,LocalPathTag,UncPathTag,VpnTag,ProcessTag,RedactedTag,JwtTag};
  const string TokenL=@"(?<![\p{L}\p{N}_])",TokenR=@"(?![\p{L}\p{N}_])";
  static readonly Regex BearerRx=new Regex(@"(?i)\b(Bearer|Basic)\s+[A-Za-z0-9\-._~+/]+=*",RegexOptions.Compiled);
  static readonly Regex UrlBasicAuthRx=new Regex(@"(?i)(https?://)([^/\s@:""'<>]+:[^/\s@""'<>]+)@",RegexOptions.Compiled);
  static readonly Regex AuthHeaderRx=new Regex(@"(?im)^(Authorization|Proxy-Authorization|X-Api-Key|Cookie|Set-Cookie)\s*:\s*[^\r\n]+",RegexOptions.Compiled);
  static readonly Regex SecretParamRx=new Regex(@"(?i)\b(access_token|refresh_token|id_token|api[_-]?key|apikey|client_secret|session[_-]?token|cookie|password|passwd|secret|oauth_token)\s*([:=])\s*([^\s&""'\r\n,;]+)",RegexOptions.Compiled);
  static readonly Regex JwtRx=new Regex(@"\beyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\b",RegexOptions.Compiled);
  static readonly Regex Ipv4Rx=new Regex(@"(?<![\d.])(?:(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.){3}(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)(?![\d.])",RegexOptions.Compiled);
  static readonly Regex Ipv6Rx=new Regex(@"(?i)(?<![0-9a-z:])(?=[0-9a-f:.]{0,45}:[0-9a-f:.]{0,45}:)[0-9a-f:][0-9a-f:.]{1,45}(?:%[0-9a-z_-]{1,64})?(?![0-9a-z:])",RegexOptions.Compiled);
  static readonly Regex LocalWinPathRx=new Regex(@"(?<![A-Za-z0-9_])[A-Za-z]:(?:\\{1,2}|/)(?!Users(?:\\{1,2}|/))[^\r\n""'<>|\t\uE000\uE001]+",RegexOptions.Compiled);
  static readonly Regex UncPathRx=new Regex(@"(?<![:\\/])\\\\[A-Za-z0-9._-]+\\[^\r\n""'<>|\t\s\uE000\uE001]+",RegexOptions.Compiled);
  static readonly Regex Port53HolderRx=new Regex(@"(?im)(Порт 53 занят:\s*|Port 53(?: is)? in use:\s*)([^\r\n]+)",RegexOptions.Compiled);
  static readonly Regex VpnDetailRx=new Regex(@"(?im)^(\s*\[[^\]]+\]\s*vpn:\s*[^\r\n]+\r?\n\s{6})([^\r\n]+)",RegexOptions.Compiled);

  // A literal path whose separators match "\", "\\" (JSON-escaped) or "/" in the text.
  static string PathPattern(string path) {
   var sb=new StringBuilder();
   foreach(char c in path.TrimEnd('\\','/')) sb.Append(c=='\\'||c=='/'?@"(?:\\{1,2}|/)":Regex.Escape(c.ToString()));
   return sb.ToString();
  }

  public static string Sanitize(string text,RedactionContext ctx)=>Sanitize(text,ctx,true);

  // Pure and idempotent: Sanitize(Sanitize(x))==Sanitize(x). Placeholders already in the text are set aside first so that a name such as "user" cannot eat "<user>".
  public static string Sanitize(string text,RedactionContext ctx,bool maskNetworkAndPaths) {
   if(string.IsNullOrEmpty(text))return "";
   ctx??=new RedactionContext();
   string Mask(string t){for(int i=0;i<Tags.Length;i++)t=t.Replace(Tags[i],"\uE000"+i+"\uE001");return t;}
   string Unmask(string t)=>Regex.Replace(t,"\uE000(\\d+)\uE001",m=>int.TryParse(m.Groups[1].Value,out int idx)&&idx>=0&&idx<Tags.Length?Tags[idx]:m.Value);
   string Sent(string tag)=>"\uE000"+Array.IndexOf(Tags,tag)+"\uE001";
   string result=Mask(text);

   // 0. Always scrub credentials, auth headers, URL basic-auth, cookies, JWTs and secret parameters regardless of maskNetworkAndPaths.
   result=AuthHeaderRx.Replace(result,"$1: "+Sent(RedactedTag));
   result=BearerRx.Replace(result,"$1 "+Sent(RedactedTag));
   result=UrlBasicAuthRx.Replace(result,"$1"+Sent(RedactedTag)+"@");
   result=JwtRx.Replace(result,Sent(JwtTag));
   result=SecretParamRx.Replace(result,"$1$2"+Sent(RedactedTag));

   // 1. Whole folders first, longest first: the profile folder, redirected personal folders. Whatever follows the folder stays (the file name is useful, the user is not).
   var folders=new List<(string Value,string Tag)>();
   if(!string.IsNullOrWhiteSpace(ctx.ProfileDir))folders.Add((ctx.ProfileDir,ProfileTag));
   foreach(string p in ctx.ExtraPaths??new string[0])if(!string.IsNullOrWhiteSpace(p))folders.Add((p,PathTag));
   foreach(var f in folders.OrderByDescending(x=>x.Value.Length)) {
    result=Regex.Replace(result,"(?<![\\p{L}\\p{N}_])"+PathPattern(f.Value)+"(?![\\p{L}\\p{N}_])",Sent(f.Tag),RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
   }
   // 2. Any other account folder under \Users\ (another profile name inside a log line); the placeholder and the shared folders stay.
   result=Regex.Replace(result,@"(?i)(?<=[A-Za-z]:(?:\\{1,2}|/)Users(?:\\{1,2}|/))(?!(?:Public|Default|Default User|All Users)(?![^\\/""'\s<>|:*?]))[^\\/:*?""<>|\s\uE000\uE001]+",Sent(UserTag));
   // 3. Names as whole tokens (so "ab" is not cut out of "table"), in one pass, longest first; the first kind wins when two names are equal.
   var names=new List<(string Value,string Tag)>();
   void Add(string v,string tag){if(!string.IsNullOrWhiteSpace(v)&&v.Trim().Length>=2)names.Add((v.Trim(),tag));}
   Add(ctx.UserName,UserTag);Add(ctx.MachineName,ComputerTag);Add(ctx.DomainName,ComputerTag);
   foreach(string s in ctx.Ssids??new string[0])Add(s,SsidTag);
   names=names.GroupBy(n=>n.Value,StringComparer.OrdinalIgnoreCase).Select(g=>g.First()).OrderByDescending(n=>n.Value.Length).ToList();
   if(names.Count>0) {
    var map=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);foreach(var n in names)map[n.Value]=n.Tag;
    string alt=string.Join("|",names.Select(n=>Regex.Escape(n.Value)));
    result=Regex.Replace(result,TokenL+"(?:"+alt+")"+TokenR,m=>map.TryGetValue(m.Value,out var tag)?Sent(tag):m.Value,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
   }
   if(maskNetworkAndPaths) {
    result=VpnDetailRx.Replace(result,m=>m.Groups[1].Value+(m.Groups[2].Value.Trim()=="—"?"—":Sent(VpnTag)));
    result=Port53HolderRx.Replace(result,m=>m.Groups[1].Value+Sent(ProcessTag));
    result=UncPathRx.Replace(result,Sent(UncPathTag));
    result=LocalWinPathRx.Replace(result,m=>{
     string val=m.Value;
     int sep=Math.Max(val.LastIndexOf('\\'),val.LastIndexOf('/'));
     string leaf=sep>=0&&sep+1<val.Length?val.Substring(sep):"";
     return Sent(LocalPathTag)+leaf;
    });
    result=Ipv6Rx.Replace(result,m=>{
     string token=m.Value.TrimEnd('.');
     string address=token.Split('%',2)[0];
     return System.Net.IPAddress.TryParse(address,out var ip)&&ip.GetAddressBytes().Length==16
      ?Sent(IpTag)+m.Value.Substring(token.Length):m.Value;
    });
    result=Ipv4Rx.Replace(result,Sent(IpTag));
   }
   return Unmask(result);
  }

  public static string[] ReadSsids() {
   try {
    var psi=new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"netsh.exe"),"wlan show interfaces"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
    using(var p=Process.Start(psi)) {
     var outText=p.StandardOutput.ReadToEndAsync();p.StandardError.ReadToEndAsync();
     if(!p.WaitForExit(5000)){try{p.Kill();}catch{}return new string[0];}
     return ParseSsids(outText.Result);
    }
   }catch{return new string[0];}
  }
  // "    SSID                   : Name" (not BSSID); the label is "SSID" in every Windows language.
  public static string[] ParseSsids(string netshOutput) {
   var list=new List<string>();
   foreach(string line in (netshOutput??"").Split('\n')) {
    var m=Regex.Match(line,@"^\s*SSID\s*:\s*(.+?)\s*$");
    if(m.Success&&m.Groups[1].Value.Length>0)list.Add(m.Groups[1].Value);
   }
   return list.Distinct().ToArray();
  }

  static string Row(string label,string value)=>label.PadRight(26)+(string.IsNullOrWhiteSpace(value)?"—":value);

  // The report text before redaction. Codes and versions only; the diagnosis is summarised, not pasted.
  public static string Build(ReportInput r) {
   var sb=new StringBuilder();
   sb.AppendLine(L.T("Отчёт для поддержки — Claude DNS"));
   sb.AppendLine(L.T("Создан локально; никуда не отправляется. Имя пользователя, имя компьютера, личные папки и имена сетей вырезаны."));
   sb.AppendLine(L.T("При поиске адресов bootstrap может запрашивать имя провайдера у системного DNS, Cloudflare, Google, Quad9, AdGuard (default/unfiltered), DNS.SB и резолверов текущего каталога. Эти стороны могут видеть запрос; он не подтверждает оператора, доступ аккаунта или модели."));
   sb.AppendLine();
   sb.AppendLine(L.T("== Программа =="));
   sb.AppendLine(Row(L.T("Версия EXE:"),r.ExeVersion));
   sb.AppendLine(Row(L.T("Версия каталога:"),r.CatalogVersion+(string.IsNullOrWhiteSpace(r.CatalogUpdated)?"":L.T(" (от ")+r.CatalogUpdated+")")));
   sb.AppendLine(Row("Windows:",r.Os));
   sb.AppendLine(Row(L.T("Создан (UTC):"),r.GeneratedUtc.ToString("yyyy-MM-dd HH:mm")));
   sb.AppendLine();
   sb.AppendLine(L.T("== Состояние =="));
   sb.AppendLine(Row(L.T("Журнал:"),r.JournalPhase));
   string retention=Recovery.RetentionSummary(r.JournalJson);if(retention!=null)sb.AppendLine(retention);
   sb.AppendLine(Row(L.T("Профиль:"),r.Profile));
   if(!string.IsNullOrWhiteSpace(r.SelectedServices))sb.AppendLine(Row(L.T("Сервисы:"),r.SelectedServices));
   sb.AppendLine(Row(L.T("Проверка моста:"),string.IsNullOrWhiteSpace(r.HealthKind)?null:r.HealthKind+(string.IsNullOrWhiteSpace(r.HealthCode)?"":" / "+r.HealthCode)+(string.IsNullOrWhiteSpace(r.HealthUtc)?"":" ("+r.HealthUtc+")")));
   if(r.EffectiveRules!=null&&r.EffectiveRules.Length>0)sb.AppendLine(Row(L.T("Правила NRPT:"),string.Join(", ",r.EffectiveRules)));
   sb.AppendLine();
   sb.AppendLine(L.T("== Последние операции (не больше ")+ReportOperations+L.T(", новые внизу) =="));
   var ops=(r.Operations??new OperationEntry[0]).Skip(Math.Max(0,(r.Operations??new OperationEntry[0]).Length-ReportOperations)).ToArray();
   if(ops.Length==0)sb.AppendLine(L.T("  (нет записей)"));
   foreach(var o in ops)sb.AppendLine("  "+(o.Utc??"?")+"  "+(o.Action??"?").PadRight(16)+"  "+(o.Ok?"ok  ":"FAIL")+"  "+(o.Code??"")+(string.IsNullOrWhiteSpace(o.Profile)?"":"  ["+o.Profile+"]"));
   sb.AppendLine();
   sb.AppendLine(L.T("== Диагностика =="));
   AppendDiagnosis(sb,r);
   // Doctor layers (Doctor.ToText): the first failed layer is where the problem is; Prepare() redacts this text like the rest
   sb.AppendLine();
   sb.AppendLine(L.T("== Самодиагностика по слоям =="));
   sb.AppendLine(string.IsNullOrWhiteSpace(r.DoctorText)?L.T("  не выполнена"):r.DoctorText.TrimEnd());
   if(r.PatchStatuses!=null&&r.PatchStatuses.Length>0) {
    sb.AppendLine();
    sb.AppendLine(L.T("== Состояние патчера =="));
    foreach(var ps in r.PatchStatuses)if(ps!=null)sb.AppendLine("  "+ps.DisplayName+": "+ps.State+" ["+ps.ReasonCode+"] | v="+(ps.Version??"?")+" | backup="+(ps.HasVaultBackup?"yes":"no")+" | sig="+ps.SignatureState+(string.IsNullOrWhiteSpace(ps.TargetPath)?"":" | "+ps.TargetPath));
   }
   if(r.RecentLogs!=null&&r.RecentLogs.Length>0) {
    sb.AppendLine();
    sb.AppendLine(L.T("== Последние предупреждения и ошибки =="));
    foreach(string line in r.RecentLogs)if(!string.IsNullOrWhiteSpace(line))sb.AppendLine("  "+line);
   }
   return sb.ToString();
  }

  static bool IncompleteCandidate(JsonElement c) {
   if(c.TryGetProperty("Probes",out var probes)&&probes.ValueKind==JsonValueKind.Array&&probes.EnumerateArray().Any(p=>p.ValueKind==JsonValueKind.Object&&p.TryGetProperty("Code",out var code)&&code.ValueKind==JsonValueKind.String&&code.GetString()=="NETWORK_ADMISSION_TIMEOUT"))return true;
   return c.TryGetProperty("TargetTls",out var tls)&&tls.ValueKind==JsonValueKind.Object&&tls.EnumerateObject().Any(p=>p.Value.ValueKind==JsonValueKind.String&&p.Value.GetString().Contains("NETWORK_ADMISSION_TIMEOUT",StringComparison.Ordinal));
  }

  static string ClassifyAddressTag(string addr) {
   if(!System.Net.IPAddress.TryParse(addr,out var ip))return "invalid";
   var kind=AddressPolicy.Classify(ip);
   return kind switch{
    AddressKind.GlobalUnicast=>"public",
    AddressKind.As112=>"public",
    AddressKind.Loopback=>"loopback",
    AddressKind.Benchmark=>"fake-ip-198.18",
    AddressKind.Private=>"rfc1918",
    AddressKind.Shared=>"cgnat",
    AddressKind.LinkLocal=>"link-local",
    AddressKind.Unspecified=>"unspecified",
    _=>"special-"+kind.ToString().ToLowerInvariant()
   };
  }
  static string FormatAddressListWithClasses(IEnumerable<string> addrs) {
   var list=(addrs??Array.Empty<string>()).Where(s=>!string.IsNullOrWhiteSpace(s)).ToArray();
   if(list.Length==0)return "";
   var classes=list.Select(ClassifyAddressTag).Distinct(StringComparer.Ordinal).ToArray();
   return string.Join(", ",list)+" ["+string.Join(",",classes)+"]";
  }

  static void AppendDiagnosis(StringBuilder sb,ReportInput r) {
   if(string.IsNullOrWhiteSpace(r.DiagnosisJson)){sb.AppendLine(L.T("  Диагностика не выполнена")+(string.IsNullOrWhiteSpace(r.DiagnosisCode)?"":L.T(" (код: ")+r.DiagnosisCode+")")+".");return;}
   try {
    using(var doc=JsonDocument.Parse(r.DiagnosisJson)) {
     var root=doc.RootElement;
     string S(JsonElement e,string n)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(n,out var v)?(v.ValueKind==JsonValueKind.String?v.GetString():v.ToString()):null;
     // A custom profile is recognised by the journal too: its "resolver" is the user's own DoH URL, whatever the profile list shows now.
     bool custom=r.CustomProfile||(root.TryGetProperty("Status",out var st0)&&(S(st0,"Resolver")??"").Contains("/"));
     sb.AppendLine("  "+Row(L.T("Итог:"),S(root,"State")+" / "+S(root,"Code")));
     if(root.TryGetProperty("Status",out var st)&&st.ValueKind==JsonValueKind.Object) {
      sb.AppendLine("  "+Row(L.T("Профиль:"),custom?L.T("свой профиль"):S(st,"Resolver")));
      sb.AppendLine("  "+Row(L.T("Протокол:"),S(st,"Protocol")));
      sb.AppendLine("  "+Row(L.T("Журнал:"),S(st,"JournalPhase")));
      if(st.TryGetProperty("Servers",out var sv)&&sv.ValueKind==JsonValueKind.Array)sb.AppendLine("  "+Row(L.T("Адреса провайдера:"),custom?sv.GetArrayLength()+L.T(" шт. (скрыты: свой профиль)"):string.Join(", ",sv.EnumerateArray().Select(x=>x.GetString()))));
      if(st.TryGetProperty("Conflicts",out var cf)&&cf.ValueKind==JsonValueKind.Array&&cf.GetArrayLength()>0) {
       var srcs=cf.EnumerateArray().Select(x=>S(x,"Source")??S(x,"Kind")??"unknown").Distinct(StringComparer.Ordinal).ToArray();
       sb.AppendLine("  "+Row(L.T("Конфликты NRPT:"),cf.GetArrayLength()+" ("+string.Join(", ",srcs)+")"));
      }
      if(st.TryGetProperty("HostsConflicts",out var hc)&&hc.ValueKind==JsonValueKind.Array&&hc.GetArrayLength()>0) {
       sb.AppendLine("  "+Row(L.T("Конфликты hosts:"),hc.GetArrayLength().ToString()));
      }
     }
     sb.AppendLine("  "+Row(L.T("NRPT и ответы Windows:"),S(root,"NrptEffective")));
     if(root.TryGetProperty("SystemResolver",out var sr)&&sr.ValueKind==JsonValueKind.Array)
      foreach(var h in sr.EnumerateArray()) {
       var aArr=h.TryGetProperty("A",out var av)&&av.ValueKind==JsonValueKind.Array?av.EnumerateArray().Select(x=>x.GetString()).Where(s=>!string.IsNullOrEmpty(s)).ToArray():Array.Empty<string>();
       var aaaaArr=h.TryGetProperty("AAAA",out var a4v)&&a4v.ValueKind==JsonValueKind.Array?a4v.EnumerateArray().Select(x=>x.GetString()).Where(s=>!string.IsNullOrEmpty(s)).ToArray():Array.Empty<string>();
       string aText=custom?(aArr.Length==0?"":L.T("адреса скрыты: свой профиль")+" ["+string.Join(",",aArr.Select(ClassifyAddressTag).Distinct())+"]"):FormatAddressListWithClasses(aArr);
       string aaaaText=aaaaArr.Length==0?"":("; AAAA="+(custom?L.T("скрыты")+" ["+string.Join(",",aaaaArr.Select(ClassifyAddressTag).Distinct())+"]":FormatAddressListWithClasses(aaaaArr)));
       sb.AppendLine("  "+Row("Windows → "+S(h,"Host"),aText+aaaaText));
      }
     if(root.TryGetProperty("Network",out var net)&&net.ValueKind==JsonValueKind.Object&&net.TryGetProperty("Candidates",out var cs)&&cs.ValueKind==JsonValueKind.Array)
      foreach(var c in cs.EnumerateArray()) {
       string targetTls="";
       if(c.TryGetProperty("TargetTls",out var tt)&&tt.ValueKind==JsonValueKind.Object) {
        var pairs=tt.EnumerateObject().Select(p=>p.Name+"="+(p.Value.GetString()??"?")).ToArray();
        if(pairs.Length>0)targetTls="; TargetTLS: "+string.Join(", ",pairs);
       }
       sb.AppendLine("  "+Row(L.T("Провайдер ")+(custom?L.T("(свой профиль)"):S(c,"Server"))+":","DoH "+(!IncompleteCandidate(c)&&c.TryGetProperty("DohValidated",out var dv)&&(dv.ValueKind==JsonValueKind.True||dv.ValueKind==JsonValueKind.False)?(dv.ValueKind==JsonValueKind.True?"ok":L.T("нет")):"UNKNOWN")+"; TLS "+S(c,"DohTls")+targetTls));
      }
     if(root.TryGetProperty("VpnPresent",out var vp)&&vp.ValueKind==JsonValueKind.Array)sb.AppendLine("  "+Row(L.T("VPN-адаптеры:"),vp.GetArrayLength().ToString()));
    }
   }catch{sb.AppendLine(L.T("  Ответ диагностики не удалось разобрать."));}
  }

  // The text the user sees and saves: built, then redacted. Applying the redaction a second time changes nothing.
  public static string Prepare(ReportInput input,RedactionContext ctx)=>Sanitize(Build(input),ctx,input?.MaskSensitive??true);
 }
}
