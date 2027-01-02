using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AntigravityGeminiDns {
 // Doctor: answers «on which layer is the problem», not «here is a log». Evaluate is pure: it reads only DoctorInput, so every layer is testable with fixtures.
 public enum DoctorLevel { Ok, Warning, Fail, Skipped }

 public sealed class DoctorLayer {
  public string Id;public DoctorLevel Level;public string Summary;public string Detail;public Observation Observation;
 }

 public sealed class DoctorReport {
  public DoctorLayer[] Layers=new DoctorLayer[0];
  public string FirstFailedId;   // the first layer in order that failed, null when none did
  public string Verdict;         // The reducer's bounded conclusion; incomplete evidence never implies application readiness.
  public DateTime Utc;
  public string ContextRevision;public Observation[] Observations=Array.Empty<Observation>();
  public ReadinessResult Readiness=new ReadinessResult{State=ReadinessState.Unknown,Reason="MISSING_OBSERVATIONS"};
  public bool HasWarnings=>Layers.Any(l=>l.Level==DoctorLevel.Warning)||Observations.Any(o=>o.Layer=="http"&&Doctor.IsHttpRefusal(o.Reason));
  public int ExitCode=>Readiness.State==ReadinessState.Failed?1:Readiness.State==ReadinessState.Off||Readiness.State==ReadinessState.LikelyReady?0:2;
  public string ToJson()=>JsonSerializer.Serialize(new{Verdict,FirstFailedId,Utc,ContextRevision,
   Readiness=new{State=Readiness.State.ToString(),Completeness=Readiness.Completeness.ToString(),Readiness.Required,Readiness.Confirmed,Readiness.Missing,Readiness.Reason},
   Layers=Layers.Select(l=>new{l.Id,Level=l.Level.ToString(),l.Summary,l.Detail}).ToArray(),
   Observations=Observations.Select(o=>new{o.Id,o.Layer,o.Scope,o.ClientPath,o.Source,o.Method,o.ObservedUtc,o.ExpiresUtc,o.ContextRevision,Outcome=o.Outcome.ToString(),o.Reason,o.Critical}).ToArray()},Program.JsonOptions);

  // Plain text for the clipboard and the support report: one line per layer, level as a word so it reads without colour.
  public string ToText() {
   var sb=new StringBuilder();
   sb.AppendLine(Verdict);
   sb.AppendLine(Readiness.State+" | "+Readiness.Confirmed+"/"+Readiness.Required+" | "+Utc.ToString("u"));
   foreach(var l in Layers){
    sb.AppendLine("  ["+Doctor.Word(l.Level)+"] "+l.Id+": "+l.Summary);
    if(!string.IsNullOrWhiteSpace(l.Detail))sb.AppendLine("      "+l.Detail.Replace("\r\n","\n").Replace("\n","\n      "));
    if(l.Observation!=null){var o=l.Observation;sb.AppendLine("      "+o.Source+" | "+o.Method+" | "+o.ClientPath+" | "+o.ObservedUtc.ToString("u")+" .. "+o.ExpiresUtc.ToString("u"));}
   }
   foreach(var o in Observations.Where(o=>o.Layer=="http"))sb.AppendLine("  "+o.Id+": "+o.Reason+" | application semantics unknown");
   return sb.ToString();
  }
 }

 // Everything Evaluate reads. Filled from the live system by LiveDoctorProbe, or by hand in tests.
 public sealed class DoctorInput {
  public string ContextRevision;
  public bool ConfigurationKnown;
  public Dictionary<string,Observation> Observations=new Dictionary<string,Observation>(StringComparer.Ordinal);
  public bool? NetworkUp;                                   // null = not asked
  public string RetainedDoh;
  public string JournalPhase;                               // null = no journal (or a journal the program does not know)
  public CrashGuard.Kind Crash;                             // the Crash Guard decision for this start
  public bool BridgeOn;                                     // the bridge is configured: the journal says Active (or the engine reports it active)
  public bool RulesOk;                                      // the engine reports the bridge in effect (Active and «DNS active» or «Partial active»)
  public bool PartialBridge;
  public bool UpgradeAvailable;
  public string[] AppliedTargets=new string[0];
  public string[] SkippedTargets=new string[0];
  public string[] NarrowerForeignTargets=new string[0];
  public int StaleAgdnsCount;
  public string EngineCode;                                 // the engine's status Code, null when none was given
  public string EngineReason;                               // set when the engine did not answer (e.g. WMI_NOT_RESPONDING): rules, conflicts and answers are then Skipped
  public string[] ForeignConflicts=new string[0];           // NRPT policies for the protected hosts that are not ours
  public bool AgUnlockerMarker;
  public LocalPort53.Holder[] Port53=new LocalPort53.Holder[0];
  public string[] Servers=new string[0];                    // the bridge's addresses (from the engine status)
  public string Template;                                   // the bridge's DoH template
  public string[] Targets=new string[0];                    // the protected hosts
  public ProviderProbe Provider;                            // null = the provider was not probed
  public bool? SystemAnswersMatch;                          // IPv4 answers through Windows, compared with the provider
  public bool? TlsOk;                                       // null = no separate TLS result (the provider probe covers DoH and TLS together)
  public string[] VpnAdapters=new string[0];
  public string SystemProxy;
  public bool AltHostsActive;
  public bool PlainDns;
  public bool? DohSupported;
  public bool? DnsClientServiceRunning;
  public bool FirewallBlocked;
  public bool DeadLocalProxy;
  public bool ZapretUnexcluded;
  public bool AmneziaKillSwitch;
  public string[] NetworkSignals=Array.Empty<string>();
  public string[] ProviderRoutes=Array.Empty<string>();
  public string[] BrowsersWithSecureDns=new string[0];
 }

 public interface IDoctorProbe {
  Task<DoctorInput> CollectAsync(CancellationToken ct);
 }

 public static class Doctor {
  public const string IdNetwork="network",IdJournal="journal",IdRules="rules",IdConflicts="conflicts",IdPort53="port53",IdProvider="provider",IdAnswers="answers",IdTls="tls",IdVpn="vpn",IdBrowser="browser";

  public static string Word(DoctorLevel l)=>l==DoctorLevel.Ok?L.T("ОК"):l==DoctorLevel.Warning?L.T("Внимание"):l==DoctorLevel.Fail?L.T("Сбой"):L.T("Пропущено");

  static DoctorLayer Layer(string id,DoctorLevel level,string summary,string detail=null)=>new DoctorLayer{Id=id,Level=level,Summary=summary,Detail=detail};
  static DoctorLayer Skip(string id,string why,string detail=null)=>Layer(id,DoctorLevel.Skipped,why,detail);
  const string EngineSilent="Windows не ответил, проверка пропущена";
  const string BridgeOff="Мост выключен, проверка пропущена";
  internal static string AgUnlockerMarkerText=>L.En?"The rule is tagged AG_UNLOCKER_NRPT_V2 (associated with AG Unlocker).":"У правила есть метка AG_UNLOCKER_NRPT_V2 (связана с AG Unlocker).";

  // The ten layers in their fixed order. Pure: no clock, no system call.
  public static DoctorReport Evaluate(DoctorInput i,DateTime utc) {
   if(i==null)throw new ArgumentNullException(nameof(i));
   var layers=new List<DoctorLayer>();
   bool bridge=i.BridgeOn;
   bool engineSilent=!string.IsNullOrEmpty(i.EngineReason);
   string phase=i.JournalPhase;

   // network: without an adapter that is up nothing below means anything.
   layers.Add(i.NetworkUp==null?Skip(IdNetwork,L.T("Сеть не проверялась"))
     :i.NetworkUp.Value?Layer(IdNetwork,DoctorLevel.Ok,L.T("Сеть есть"))
     :Layer(IdNetwork,DoctorLevel.Fail,L.T("Сети нет: ни один адаптер не подключён")));

   // journal: an interrupted change (a crash in the middle of Apply or Restore) is a failure; the Restore button fixes it.
   bool interrupted=i.Crash==CrashGuard.Kind.InterruptedChange||phase=="Applying"||phase=="Restoring"||phase=="Failed";
   layers.Add(interrupted?Layer(IdJournal,DoctorLevel.Fail,L.T("Прерванное изменение: нажмите «Восстановить»"),L.T("Журнал: ")+(phase??L.T("нет"))+(i.Crash==CrashGuard.Kind.InterruptedChange?L.T(", предыдущий запуск не завершился"):""))
     :Layer(IdJournal,DoctorLevel.Ok,bridge?L.T("Мост активен, журнал в порядке"):L.T("Журнал в порядке")));

   // rules: our own NRPT policies are in place and in effect.
   string win10Note=i.DohSupported==false?L.T("Windows 10: встроенный DoH недоступен; используется совместимый режим NRPT/hosts"):null;
   string rulesDetail=string.IsNullOrEmpty(win10Note)?i.EngineCode:string.IsNullOrEmpty(i.EngineCode)?win10Note:i.EngineCode+" | "+win10Note;
   layers.Add(!bridge?Skip(IdRules,L.T(BridgeOff),win10Note)
     :engineSilent?Skip(IdRules,L.T(EngineSilent),win10Note)
     :i.AltHostsActive?Layer(IdRules,DoctorLevel.Warning,L.T("Активен запасной режим hosts (NRPT не используется)"),rulesDetail)
     :!i.RulesOk?Layer(IdRules,DoctorLevel.Fail,L.T("Свои правила NRPT отсутствуют или не действуют"),rulesDetail)
     :i.PartialBridge?Layer(IdRules,DoctorLevel.Warning,L.F("Мост активен частично ({0} из {1} целей)",i.AppliedTargets.Length,Math.Max(1,i.Targets.Length)),rulesDetail)
     :Layer(IdRules,DoctorLevel.Ok,L.T("Свои правила NRPT на месте"),win10Note));

   // conflicts: somebody else's policy for the same hosts takes the answer away from us.
   string staleText=i.StaleAgdnsCount>0?L.F("Устаревшие правила AGDNS: {0}",i.StaleAgdnsCount):null;
   bool dnsSvcStopped=i.DnsClientServiceRunning==false;
   string conflictDetail=string.Join(" | ",new[]{dnsSvcStopped?L.T("Служба DNS-клиента (Dnscache) остановлена"):null,string.Join(", ",i.ForeignConflicts),i.AgUnlockerMarker?AgUnlockerMarkerText:null,staleText,i.FirewallBlocked?L.T("Блокировка Windows Firewall"):null,i.DeadLocalProxy?L.T("Неработающий локальный прокси"):null,i.AmneziaKillSwitch?L.T("Активен строгий Kill Switch AmneziaVPN"):null,i.ZapretUnexcluded?L.T("Zapret без исключений DoH/HTTPS"):null}.Where(s=>!string.IsNullOrEmpty(s)));
   bool blockingConflict=dnsSvcStopped||i.EngineCode=="NRPT_CONFLICT"||i.EngineCode=="NRPT_GPO_CONFLICT"||i.EngineCode=="HOSTS_CONFLICT"||i.EngineCode=="NRPT_OR_HOSTS_CONFLICT"||i.EngineCode=="DNS_SERVICE_STOPPED"||i.FirewallBlocked||i.DeadLocalProxy||i.AmneziaKillSwitch;
   layers.Add(engineSilent&&!dnsSvcStopped?Skip(IdConflicts,L.T(EngineSilent))
     :blockingConflict?Layer(IdConflicts,DoctorLevel.Fail,CodeTable.Lookup(dnsSvcStopped?"DNS_SERVICE_STOPPED":i.AmneziaKillSwitch?"VPN_KILLSWITCH_BLOCKING":i.FirewallBlocked?"FIREWALL_BLOCKED":i.DeadLocalProxy?"DEAD_LOCAL_PROXY":i.EngineCode).Title,conflictDetail)
     :i.ForeignConflicts.Length>0||i.ZapretUnexcluded||i.StaleAgdnsCount>0?Layer(IdConflicts,DoctorLevel.Warning,i.ZapretUnexcluded?CodeTable.Lookup("ZAPRET_INTERFERENCE").Title:i.ForeignConflicts.Length>0?L.F("Чужие правила NRPT для тех же доменов: {0}",i.ForeignConflicts.Length):staleText,conflictDetail)
     :Layer(IdConflicts,DoctorLevel.Ok,L.T("Чужих правил нет")));

   // port53: a foreign listener never fails the check; the bridge does not use port 53, but the listener can still intercept queries.
   layers.Add(i.Port53.Length>0?Layer(IdPort53,DoctorLevel.Warning,L.F("Порт 53 занят: {0}",LocalPort53.Describe(i.Port53)))
     :Layer(IdPort53,DoctorLevel.Ok,L.T("Порт 53 свободен")));

   // provider: the bridge's addresses answer over DoH and TLS right now.
   ProviderProbe p=i.Provider;
   string probeSkip=!bridge?BridgeOff:p==null?"Провайдер не проверялся":null;
   layers.Add(probeSkip!=null?Skip(IdProvider,L.T(probeSkip))
     :p.Validated.Length==0?Layer(IdProvider,DoctorLevel.Fail,L.T("Ни один адрес провайдера не отвечает по DoH и TLS"))
     :p.Validated.Length<Math.Max(1,i.Servers.Length)?Layer(IdProvider,DoctorLevel.Warning,L.F("Отвечают {0} из {1} адресов провайдера",p.Validated.Length,Math.Max(1,i.Servers.Length)))
     :Layer(IdProvider,DoctorLevel.Ok,L.T("Провайдер отвечает по DoH и TLS")));

   // answers: the protected hosts get an answer from the bridge's addresses.
   // Suffix namespaces (e.g. .google.com) cannot be queried directly as hosts; they are noted separately instead of marking answers incomplete.
   var answerTargets=(i.PartialBridge&&i.AppliedTargets!=null&&i.AppliedTargets.Length>0)?i.AppliedTargets:i.Targets;
   var exactTargets=answerTargets.Where(t=>!ProfileCatalog.IsSuffix(t)).ToArray();
   var suffixTargets=answerTargets.Where(ProfileCatalog.IsSuffix).ToArray();
   var measured=p==null?new string[0]:exactTargets.Where(t=>p.Answers.ContainsKey(t)).ToArray();
   var unmeasured=p==null?new string[0]:exactTargets.Where(t=>!p.Answers.ContainsKey(t)).ToArray();
   bool answersMissing=measured.Any(t=>p.Answers[t]==null||p.Answers[t].Length==0);
   string suffixNote=suffixTargets.Length>0?L.T("Суффиксы NRPT (поимённо не проверяются): ")+string.Join(", ",suffixTargets):null;
   string notMeasured=unmeasured.Length>0?L.T("Не проверены: ")+string.Join(", ",unmeasured):suffixNote;
   bool suffixOnlyOk=exactTargets.Length==0&&suffixTargets.Length>0&&p!=null&&p.Answers.Count>0&&p.Answers.Values.All(v=>v!=null&&v.Length>0);
   layers.Add(probeSkip!=null||engineSilent?Skip(IdAnswers,L.T(probeSkip??EngineSilent))
     :i.SystemAnswersMatch==false?Layer(IdAnswers,DoctorLevel.Fail,L.T("Защищённые домены не получили ответа от адресов моста"),notMeasured)
     :i.SystemAnswersMatch==null?Skip(IdAnswers,L.T("Защищённые домены не проверялись"))
     :suffixOnlyOk?Layer(IdAnswers,DoctorLevel.Ok,L.T("Контрольные домены суффиксов получают ответ"),suffixNote)
     :measured.Length==0?Skip(IdAnswers,L.T("Защищённые домены не проверялись"))
     :answersMissing||i.EngineCode=="NRPT_NOT_EFFECTIVE"?Layer(IdAnswers,DoctorLevel.Fail,L.T("Защищённые домены не получили ответа от адресов моста"),notMeasured)
     :unmeasured.Length>0?Layer(IdAnswers,DoctorLevel.Skipped,L.T("Часть защищённых доменов не проверена"),notMeasured)
     :Layer(IdAnswers,DoctorLevel.Ok,L.T("Защищённые домены получают ответ"),notMeasured));

   // tls: only when the probe measured it separately; otherwise the provider layer already says whether TLS works.
   layers.Add(!bridge?Skip(IdTls,L.T(BridgeOff))
     :i.TlsOk==null?Skip(IdTls,L.T("TLS проверяется вместе с провайдером"))
     :i.TlsOk.Value?Layer(IdTls,DoctorLevel.Ok,L.T("TLS к целевым доменам в порядке"))
     :Layer(IdTls,DoctorLevel.Fail,L.T("TLS к целевым доменам не проходит")));

   // vpn, proxy and browser: they may bypass the system resolver. Warnings, never failures: the bridge itself may still be fine.
   var signals=i.NetworkSignals.Concat(string.IsNullOrWhiteSpace(i.SystemProxy)?Array.Empty<string>():new[]{"WinINET proxy/PAC"}).ToArray();
   bool possibleInterference=i.VpnAdapters.Length>0||signals.Length>0;
   string vpnSummary=possibleInterference
    ?(L.En?"VPN/TUN, proxy or network tools detected. Their effect on the bridge is unverified.":"Обнаружены VPN/TUN, прокси или сетевые инструменты. Их влияние на мост не проверено.")
    :(L.En?"No VPN/TUN, proxy or network tools detected by these checks.":"По этим проверкам VPN/TUN, прокси и сетевые инструменты не обнаружены.");
   string routeDetails=i.ProviderRoutes.Length==0
    ?(L.En?"No provider route was measured.":"Маршрут к провайдеру не проверен.")
    :(L.En?"Windows route selection (interface index) — ":"Выбор маршрута Windows (индекс интерфейса) — ")+string.Join(", ",i.ProviderRoutes);
   // The support report masks the first detail line that contains local adapter names.
   string vpnDetail=(i.VpnAdapters.Length>0?string.Join(", ",i.VpnAdapters):"—")+"\n"+string.Join(" | ",signals.Append(routeDetails));
   layers.Add(Layer(IdVpn,possibleInterference?DoctorLevel.Warning:DoctorLevel.Ok,vpnSummary,vpnDetail));
   string browserSkipDetail=(bridge&&(Program.HasGoogle(i.Targets)||Program.HasGemini(i.Targets)))
    ?L.T("Если Gemini в браузере открывается нестабильно: Chrome/Edge могут держать кэш DNS или HTTP/3 (QUIC UDP/443). Закройте все окна браузера или сбросьте chrome://net-internals/#dns и #sockets.")
    :null;
   string secureDnsDetail=i.BrowsersWithSecureDns.Length>0?string.Join(", ",i.BrowsersWithSecureDns)+(browserSkipDetail==null?"":"\n"+browserSkipDetail):null;
   layers.Add(i.BrowsersWithSecureDns.Length>0?Layer(IdBrowser,DoctorLevel.Warning,L.T("Secure DNS включён в браузере: браузер может обходить мост"),secureDnsDetail)
     :Skip(IdBrowser,L.T("Обход через Secure DNS не подтверждён; запрос браузера не проверен"),browserSkipDetail));

   if(!interrupted&&!string.IsNullOrEmpty(i.RetainedDoh))layers.Single(l=>l.Id==IdJournal).Detail=i.RetainedDoh;
   var arr=layers.ToArray();
   var observations=new List<Observation>();
   foreach(var layer in arr){
    i.Observations.TryGetValue(layer.Id,out var stamp);
    bool critical=layer.Id==IdNetwork||layer.Id==IdJournal||blockingConflict&&layer.Id==IdConflicts||(bridge||!i.ConfigurationKnown)&&(layer.Id==IdRules||layer.Id==IdConflicts||layer.Id==IdProvider||layer.Id==IdAnswers||layer.Id==IdTls&&i.TlsOk.HasValue);
    var o=new Observation{Id=layer.Id,Layer=layer.Id,Scope=(layer.Id==IdProvider||layer.Id==IdAnswers||layer.Id==IdTls)?i.Targets.ToArray():Array.Empty<string>(),
     ClientPath=stamp?.ClientPath,Source=stamp?.Source,Method=stamp?.Method,ObservedUtc=stamp?.ObservedUtc??default,
     ExpiresUtc=stamp?.ExpiresUtc??default,ContextRevision=stamp?.ContextRevision,Critical=critical,
     Outcome=layer.Level==DoctorLevel.Fail?ObservationOutcome.Failed:layer.Level==DoctorLevel.Skipped?ObservationOutcome.Skipped:ObservationOutcome.Passed,
     Reason=layer.Detail??layer.Summary};
    if(i.Provider?.Incomplete==true&&(layer.Id==IdProvider||layer.Id==IdAnswers||layer.Id==IdTls)){o.Outcome=ObservationOutcome.Unknown;o.Reason="NETWORK_ADMISSION_TIMEOUT";}
    if(stamp==null||stamp.Outcome==ObservationOutcome.Unknown){o.Outcome=ObservationOutcome.Unknown;o.Reason=stamp?.Reason??"MISSING_OBSERVATION";}
    if(!o.HasProvenance||!o.Fresh(utc,i.ContextRevision)||o.Outcome==ObservationOutcome.Unknown){
     layer.Level=DoctorLevel.Skipped;layer.Summary=L.T("Проверка неполна или устарела");layer.Detail=o.Reason;
    }
    layer.Observation=o;observations.Add(o);
   }
   if(i.Provider!=null)foreach(var item in i.Provider.TransportDetails){
    i.Observations.TryGetValue(IdProvider,out var stamp);
    observations.Add(new Observation{Id="http:"+item.Key,Layer="http",Scope=new[]{item.Key},ClientPath="direct-provider",Source="provider HEAD /",Method="TLS-validated HEAD; endpoint application semantics unknown",
     ObservedUtc=stamp?.ObservedUtc??default,ExpiresUtc=stamp?.ExpiresUtc??default,ContextRevision=stamp?.ContextRevision,Outcome=ObservationOutcome.Unknown,Reason=item.Value,Critical=false});
   }
   var readiness=EvidenceReducer.Reduce(observations,i.ContextRevision,utc,bridge,i.ConfigurationKnown,i.PartialBridge);
   var firstFail=arr.FirstOrDefault(l=>l.Level==DoctorLevel.Fail);
   var firstWarn=arr.FirstOrDefault(l=>l.Level==DoctorLevel.Warning);
   var refusedCodes=i.Provider==null?Array.Empty<int>():i.Provider.TransportDetails.Values.SelectMany(HttpStatusCodes).Where(c=>c==401||c==403||c==429||(c>=500&&c<=599)).Distinct().ToArray();
   string refusedVerdict=refusedCodes.Length==0?null
    :refusedCodes.Contains(403)?L.T("TLS доступен; HTTP 403 (сервер отказал в доступе). Причина не установлена")
    :refusedCodes.Contains(429)?L.T("TLS доступен; HTTP 429 (ограничение частоты или квоты). Причина не установлена")
    :refusedCodes.Any(c=>c>=500&&c<=599)?L.T("TLS доступен; HTTP 5xx (ошибка сервера или посредника). Причина не установлена")
    :refusedCodes.Contains(401)?L.T("TLS доступен; HTTP 401 (требуется авторизация). Причина не установлена")
    :L.T("TLS доступен; HTTP-запрос отклонён. Причина не установлена");
   string verdict=firstFail!=null?firstFail.Summary:readiness.State==ReadinessState.Off?L.T("Мост отключён"):
    readiness.State==ReadinessState.Degraded?L.T("Проверка устарела или сеть изменилась"):
    readiness.Completeness!=EvidenceCompleteness.Complete?L.T("Проверка неполна: работа моста не подтверждена"):
    refusedVerdict!=null?refusedVerdict:
    firstWarn!=null?firstWarn.Summary:L.T("Сетевые проверки пройдены; работа приложения не проверена");
   return new DoctorReport{Layers=arr,FirstFailedId=firstFail?.Id,Verdict=verdict,Utc=utc,ContextRevision=i.ContextRevision,Observations=observations.ToArray(),Readiness=readiness};
  }

  internal static int[] HttpStatusCodes(string detail) {
   if(string.IsNullOrEmpty(detail))return Array.Empty<int>();
   var list=new List<int>();
   foreach(string part in detail.Split(';',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)) {
    const string prefix="TLS_OK_HTTP_";
    int at=part.IndexOf(prefix,StringComparison.Ordinal);
    if(at<0)continue;
    string rest=part.Substring(at+prefix.Length);
    if(rest.Length>=3&&int.TryParse(rest.Substring(0,3),out int code))list.Add(code);
   }
   return list.ToArray();
  }
  internal static bool IsHttpRefusal(string detail)=>HttpStatusCodes(detail).Any(c=>c==401||c==403||c==429||(c>=500&&c<=599));

  // Five minutes is a diagnostic snapshot budget, invalidated sooner by network/policy/client-context changes.
  public static readonly TimeSpan Freshness=TimeSpan.FromMinutes(5);
  public static void Record(DoctorInput input,string id,string source,string method,string path,DateTime utc,ObservationOutcome outcome=ObservationOutcome.Passed,string reason=null){
   input.Observations[id]=new Observation{Id=id,Source=source,Method=method,ClientPath=path,ObservedUtc=utc,ExpiresUtc=utc+Freshness,ContextRevision=input.ContextRevision,Outcome=outcome,Reason=reason};
  }

  public static bool ApplyJournal(DoctorInput input,string json,bool present){
   input.RetainedDoh=Recovery.RetentionSummary(json);
   input.JournalPhase=present?Recovery.PhaseOfJournal(json):"Absent";
   input.ConfigurationKnown=!present||input.JournalPhase!=null;
   input.BridgeOn=input.JournalPhase=="Active";
   return input.ConfigurationKnown;
  }

  // Engine status (JSON from `--engine status`) into the input. Pure; a status that is not JSON or a timeout code marks the engine as silent.
  public static void ApplyStatus(DoctorInput i,string statusJson,int exitCode) {
   i.ConfigurationKnown=false;i.EngineReason=null;
   if(exitCode==1460||statusJson!=null&&statusJson.Contains("ENGINE_TIMEOUT")){i.EngineReason="WMI_NOT_RESPONDING";return;}
   JsonElement st;
   try{using(var doc=JsonDocument.Parse(statusJson??"")){st=doc.RootElement.Clone();}}
   catch{i.EngineReason="ENGINE_ERROR";return;}
   if(st.ValueKind!=JsonValueKind.Object){i.EngineReason="ENGINE_ERROR";return;}
   i.EngineCode=Str(st,"Code");
   if(exitCode!=0){
    i.EngineReason=i.EngineCode??"ENGINE_ERROR";
    if(i.EngineReason.StartsWith("STATE_",StringComparison.Ordinal)&&i.Observations.TryGetValue(IdJournal,out var journal)){journal.Outcome=ObservationOutcome.Unknown;journal.Reason=i.EngineReason;}
    return;
   }
   if(!st.TryGetProperty("Active",out var active)||(active.ValueKind!=JsonValueKind.True&&active.ValueKind!=JsonValueKind.False)||string.IsNullOrEmpty(Str(st,"State"))){i.EngineReason="ENGINE_STATUS_INCOMPLETE";return;}
   string phase=Str(st,"JournalPhase");
   if(phase!="Absent"&&phase!="Restored"&&phase!="Applying"&&phase!="Active"&&phase!="Restoring"&&phase!="Failed"){i.EngineReason="ENGINE_STATUS_INCOMPLETE";return;}
   i.ConfigurationKnown=true;
   i.AltHostsActive=Bool(st,"AltHostsActive")||i.EngineCode=="ALT_HOSTS_ACTIVE";
   i.PlainDns=string.Equals(Str(st,"Protocol"),"Plain DNS",StringComparison.OrdinalIgnoreCase);
   bool? nrptSupported=st.TryGetProperty("NrptSupported",out var nrptProp)&&(nrptProp.ValueKind==JsonValueKind.True||nrptProp.ValueKind==JsonValueKind.False)?nrptProp.ValueKind==JsonValueKind.True:(bool?)null;
   if(st.TryGetProperty("DohSupported",out var dohProp)&&(dohProp.ValueKind==JsonValueKind.True||dohProp.ValueKind==JsonValueKind.False)){
    i.DohSupported=dohProp.ValueKind==JsonValueKind.True;
    WindowsCapabilities.UpdateFromEngineSnapshot(i.DohSupported,nrptSupported);
   }else if(nrptSupported.HasValue){
    WindowsCapabilities.UpdateFromEngineSnapshot(null,nrptSupported);
   }
   i.PartialBridge=Bool(st,"Partial");
   i.UpgradeAvailable=Bool(st,"UpgradeAvailable");
   i.AppliedTargets=Strings(st,"AppliedTargets");
   i.SkippedTargets=Strings(st,"SkippedTargets");
   i.NarrowerForeignTargets=Strings(st,"NarrowerForeignTargets");
   i.StaleAgdnsCount=st.TryGetProperty("StaleAgdnsRules",out var sar)&&sar.ValueKind==JsonValueKind.Array?sar.GetArrayLength():0;
   i.BridgeOn=i.BridgeOn||Str(st,"JournalPhase")=="Active"||Bool(st,"Active")||i.AltHostsActive;
   i.RulesOk=Bool(st,"Active")&&(Str(st,"State")=="DNS active"||Str(st,"State")=="Partial active");
   i.Servers=Strings(st,"Servers");
   i.Targets=Strings(st,"Targets");
   i.Template=Str(st,"Template");
   i.ForeignConflicts=Conflicts(st);
   i.AgUnlockerMarker=HasAgUnlockerMarker(st);
  }

  static string Str(JsonElement e,string name)=>e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
  static bool Bool(JsonElement e,string name)=>e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.True;
  static string[] Strings(JsonElement e,string name)=>e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.Array?v.EnumerateArray().Where(x=>x.ValueKind==JsonValueKind.String).Select(x=>x.GetString()).ToArray():new string[0];
  internal static bool HasAgUnlockerMarker(string json) {
   if(string.IsNullOrWhiteSpace(json))return false;
   try {
    using var doc=JsonDocument.Parse(json);
    var status=doc.RootElement;
    if(status.ValueKind==JsonValueKind.Object){
     if(status.TryGetProperty("ConflictSources",out var sources))
      return sources.ValueKind==JsonValueKind.Array&&sources.EnumerateArray().Any(s=>s.ValueKind==JsonValueKind.String&&s.GetString()=="AgUnlockerMarker");
     if(status.TryGetProperty("Status",out var nested))status=nested;
    }
    return HasAgUnlockerMarker(status);
   }catch(JsonException){return false;}
  }
  internal static bool HasAgUnlockerMarker(JsonElement status)=>status.ValueKind==JsonValueKind.Object&&status.TryGetProperty("Conflicts",out var rows)&&rows.ValueKind==JsonValueKind.Array
   &&rows.EnumerateArray().Any(c=>c.ValueKind==JsonValueKind.Object&&Str(c,"Source")=="AgUnlockerMarker");
  // a conflict is named by its namespace (the protected host or suffix it covers)
  static string[] Conflicts(JsonElement e)=>!e.TryGetProperty("Conflicts",out var v)||v.ValueKind!=JsonValueKind.Array?new string[0]
   :v.EnumerateArray().Select(c=>c.TryGetProperty("Namespace",out var ns)?(ns.ValueKind==JsonValueKind.Array?string.Join(",",ns.EnumerateArray().Select(x=>x.GetString())):ns.GetString()):null).Where(x=>!string.IsNullOrEmpty(x)).ToArray();

  // Virtual adapters that can take DNS away from the bridge: a tunnel type or a name that says VPN/TUN (excluding passive Teredo). Pure over a plain list.
  static bool IsTeredoName(string name,string description)=>((name??"")+" "+(description??"")).IndexOf("teredo",StringComparison.OrdinalIgnoreCase)>=0;
  public static string[] VpnNames(IEnumerable<(string Name,string Description,bool Tunnel,bool Up)> adapters)=>adapters
   .Where(a=>a.Up&&!IsTeredoName(a.Name,a.Description)&&(a.Tunnel||System.Text.RegularExpressions.Regex.IsMatch((a.Name??"")+" "+(a.Description??""),@"vpn|tunnel|wireguard|amnezia|wintun|tailscale|sing-box|sing-tun|tun2proxy|mihomo|clash|karing|hiddify|nekoray|nekobox|happ|cloudflarewarp|\bwarp\b|outline|zerotier|openvpn|mullvad|proton|\b(?:tun|tap)\d*\b",System.Text.RegularExpressions.RegexOptions.IgnoreCase)))
   .Select(a=>a.Name).ToArray();
  internal static string ReadSystemProxy() {
   try {
    using var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings",false);
    if(key?.GetValue("ProxyEnable") is int en&&en==1&&key.GetValue("ProxyServer") is string srv&&!string.IsNullOrWhiteSpace(srv))return "proxy";
    if(key?.GetValue("AutoConfigURL") is string pac&&!string.IsNullOrWhiteSpace(pac))return "PAC";
   }catch{}
   return null;
  }

  public static async Task<DoctorReport> RunAsync(IDoctorProbe probe,CancellationToken ct) {
   var input=await probe.CollectAsync(ct);
   return Evaluate(input,DateTime.UtcNow);
  }
 }

 // The live data for Doctor. Read-only and unelevated: the engine's status (the same call Health uses), the provider probe of Health, port 53, adapters and browser settings.
 // A source that fails or does not answer leaves its layer Skipped; nothing here throws into the report.
 public sealed class LiveDoctorProbe:IDoctorProbe {
  static string Revision(){
   try{
    var network=EvidenceContext.NetworkRevision();if(network==null)return null;
    var env=new LiveBrowserEnv();
    var browser=string.Join("|",BrowserCatalog.Detect(env).Select(b=>b.Name+":"+BrowserCatalog.Evaluate(b,env).Status).OrderBy(x=>x,StringComparer.Ordinal));
    return EvidenceContext.Hash(network+"|"+Recovery.ReadJournal()+"|"+ProfileCatalog.BuiltIn.Version+"|"+browser+"|native-windows-resolver");
   }catch{return null;}
  }
  public async Task<DoctorInput> CollectAsync(CancellationToken ct) {
   // An address event only counts when the route-relevant network revision really changed (see EvidenceContext.NetworkRevision).
   int changed=0;string startNetwork=EvidenceContext.NetworkRevision();NetworkAddressChangedEventHandler handler=(_,__)=>{if(EvidenceContext.NetworkRevision()!=startNetwork)Interlocked.Increment(ref changed);};
   NetworkChange.NetworkAddressChanged+=handler;
   try{
    var i=new DoctorInput{ContextRevision=Revision()};
    void Record(string id,string source,string method,string path,ObservationOutcome outcome=ObservationOutcome.Passed,string reason=null)=>Doctor.Record(i,id,source,method,path,DateTime.UtcNow,outcome,reason);
    try{i.NetworkUp=NetworkInterface.GetIsNetworkAvailable();Record(Doctor.IdNetwork,"Windows NetworkInterface","GetIsNetworkAvailable","local-host");}
    catch(Exception e){Record(Doctor.IdNetwork,"Windows NetworkInterface","GetIsNetworkAvailable","local-host",ObservationOutcome.Unknown,e.GetType().Name);}
    string journal=null;
    // Opened with delete sharing: File.ReadAllText did not, and an elevated commit (File.Replace) running at that moment failed.
    try{using(var fs=new FileStream(Recovery.StatePath,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))using(var sr=new StreamReader(fs,System.Text.Encoding.UTF8))journal=sr.ReadToEnd();bool known=Doctor.ApplyJournal(i,journal,true);i.Crash=CrashGuard.Current?.Kind??CrashGuard.Kind.None;
     Record(Doctor.IdJournal,"ownership journal","read phase and crash marker","local-host",known?ObservationOutcome.Passed:ObservationOutcome.Unknown,known?null:"JOURNAL_INVALID");}
    catch(FileNotFoundException){Doctor.ApplyJournal(i,null,false);Record(Doctor.IdJournal,"ownership journal","confirmed absent file","local-host");}
    catch(DirectoryNotFoundException){Doctor.ApplyJournal(i,null,false);Record(Doctor.IdJournal,"ownership journal","confirmed absent directory","local-host");}
    catch(Exception e){Doctor.ApplyJournal(i,null,true);Record(Doctor.IdJournal,"ownership journal","read phase","local-host",ObservationOutcome.Unknown,e.GetType().Name);}
    string statusOutput=null;
    try{
     var (code,output)=await Program.Engine("status",false,false,null,null,null,ct,TimeSpan.FromSeconds(15));
     statusOutput=output;
     Doctor.ApplyStatus(i,output,code);
    }catch(OperationCanceledException){throw;}catch{Doctor.ApplyStatus(i,null,1);}
    foreach(string id in new[]{Doctor.IdRules,Doctor.IdConflicts})Record(id,"Windows NRPT engine status","bounded status/readback","windows-system-resolver",i.EngineReason==null?ObservationOutcome.Passed:ObservationOutcome.Unknown,i.EngineReason);
    if(i.BridgeOn&&i.Servers.Length>0&&(i.PlainDns||!string.IsNullOrEmpty(i.Template))){
     var live=new HealthMonitor.Live();
     try{
      var probeTargets=(i.PartialBridge&&i.AppliedTargets.Length>0)?i.AppliedTargets:i.Targets;
      i.Provider=await live.Provider(i.Servers,i.Template,probeTargets,i.PlainDns,ct);
      if((i.RulesOk||i.AltHostsActive)&&i.Provider.Validated.Length>0&&(Program.IsKnownScope(probeTargets)||(i.PartialBridge&&probeTargets.Length>0))){
       var hosts=HealthMonitor.UnshadowedProbeHosts(probeTargets,i.SkippedTargets,i.NarrowerForeignTargets);
       if(hosts.Length>0){
        using var netSess=NetworkLifetime.OpenSession();
        i.SystemAnswersMatch=await Program.InScopeAsync(Program.HasCore(probeTargets),Program.HasGemini(probeTargets),Program.HasGoogle(probeTargets),async()=>{
         ProviderProbe fresh=null;
         foreach(var host in hosts){
          var answers=i.AltHostsActive
           ?(await System.Net.Dns.GetHostAddressesAsync(host,ct)).Where(a=>a.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork).Select(a=>a.ToString()).ToArray()
           :await live.SystemAnswers(host,ct);
          if(!i.Provider.Answers.TryGetValue(host,out var expected)||expected.Length==0)return (bool?)null;
          if(answers.Length==0)return false;
          if(answers.Any(address=>!expected.Contains(address))){
           if(answers.Any(address=>!Program.PublicIp(address)))return false;
           fresh??=await live.Provider(i.Servers,i.Template,probeTargets,i.PlainDns,ct);
           if(!fresh.Answers.TryGetValue(host,out var freshExp)||freshExp.Length==0||answers.Any(address=>!freshExp.Contains(address)))return false;
          }
         }
         return true;
        });
       }
      }
     }
     catch(OperationCanceledException){throw;}catch{}
    }
    foreach(string id in new[]{Doctor.IdProvider,Doctor.IdTls})Record(id,"provider probe","DoH query + certificate-validated target TLS","direct-provider",i.Provider==null?ObservationOutcome.Unknown:ObservationOutcome.Passed,i.Provider==null?"PROVIDER_NOT_MEASURED":null);
    Record(Doctor.IdAnswers,"Windows system resolver and provider probe","IPv4 answer comparison for applied scope","windows-system-resolver",i.SystemAnswersMatch==true?ObservationOutcome.Passed:i.SystemAnswersMatch==false?ObservationOutcome.Failed:ObservationOutcome.Unknown,i.SystemAnswersMatch.HasValue?null:"SYSTEM_DNS_NOT_MEASURED");
    try{
     i.Port53=LocalPort53.Find(53,out bool complete);
     bool observed=complete||i.Port53.Length>0;
     Record(Doctor.IdPort53,"Windows sockets","local TCP/UDP ownership","local-host",observed?ObservationOutcome.Passed:ObservationOutcome.Unknown,observed?null:"SOCKET_TABLE_UNAVAILABLE");
    }
    catch(Exception e){Record(Doctor.IdPort53,"Windows sockets","local TCP/UDP ownership","local-host",ObservationOutcome.Unknown,e.GetType().Name);}
    try{
     int primary=EvidenceContext.GetPrimaryInterface();
     var nics=NetworkInterface.GetAllNetworkInterfaces().Where(n=>{
      if(n.NetworkInterfaceType!=NetworkInterfaceType.Tunnel)return true;
      try{
       var p=n.GetIPProperties();int idx=p.GetIPv4Properties()?.Index??-1;
       if(idx<0)try{idx=p.GetIPv6Properties()?.Index??-1;}catch{}
       var addrs=p.UnicastAddresses.Where(a=>!a.Address.IsIPv6LinkLocal).Select(a=>a.Address.ToString()).ToArray();
       bool passiveTeredo=idx!=primary&&addrs.Length>0&&addrs.All(a=>a.StartsWith("2001:0:",StringComparison.OrdinalIgnoreCase)||a.StartsWith("fe80:",StringComparison.OrdinalIgnoreCase)||a.StartsWith("fc",StringComparison.OrdinalIgnoreCase)||a.StartsWith("fd",StringComparison.OrdinalIgnoreCase));
       return !passiveTeredo;
      }catch{return true;}
     }).Select(n=>(n.Name,n.Description,n.NetworkInterfaceType==NetworkInterfaceType.Tunnel,n.OperationalStatus==OperationalStatus.Up));
     i.VpnAdapters=Doctor.VpnNames(nics);i.SystemProxy=Doctor.ReadSystemProxy();
     i.NetworkSignals=Interference.Observe();
     i.ProviderRoutes=Interference.Routes(i.Servers,EvidenceContext.BestInterfaceFor);
     try{
      i.DnsClientServiceRunning=ConflictResolver.IsDnsClientServiceRunning();
      var scan=await ConflictResolver.ScanLiveAsync(statusOutput,i.Servers.Length>0?i.Servers:Program.Servers,i.Template,i.Targets.Length>0?i.Targets:Program.Targets,i.PlainDns||!WindowsCapabilities.NativeDohSupported,ct);
      i.FirewallBlocked=scan.CanResolveFirewall;
      i.DeadLocalProxy=scan.Input.Proxy?.HasDeadLocalProxy??false;
      i.ZapretUnexcluded=scan.CanResolveZapret;
      i.AmneziaKillSwitch=scan.Input.Amnezia?.StrictKillSwitch??false;
     }catch(OperationCanceledException){throw;}catch{}
     Record(Doctor.IdVpn,"Windows network and settings","active adapters, tool/proxy signals, and OS route selection","local-host");
    }catch(Exception e){Record(Doctor.IdVpn,"Windows adapters","active tunnel/name/proxy observation","local-host",ObservationOutcome.Unknown,e.GetType().Name);}
    try{
     var env=new LiveBrowserEnv();i.BrowsersWithSecureDns=BrowserCatalog.Detect(env).Where(b=>BrowserCatalog.Evaluate(b,env).Status==BypassStatus.Bypasses).Select(b=>b.Name).ToArray();
     Record(Doctor.IdBrowser,"browser settings","installed-browser Secure DNS settings; no browser request proof","browser-settings");
    }catch(Exception e){Record(Doctor.IdBrowser,"browser settings","Secure DNS settings","browser-settings",ObservationOutcome.Unknown,e.GetType().Name);}
    ct.ThrowIfCancellationRequested();
    string after=Revision();if(Volatile.Read(ref changed)!=0||after!=i.ContextRevision)i.ContextRevision=null;
    return i;
   }finally{NetworkChange.NetworkAddressChanged-=handler;}
  }
 }
}
