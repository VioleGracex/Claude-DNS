[CmdletBinding()]
param(
 [ValidateSet('status','diagnose','prepare','enable','restore','resolve-conflicts','rollback-conflicts','lease-acquire','lease-release','lease-recover','lease-status','killswitch-on','killswitch-off','killswitch-lock','killswitch-refresh','killswitch-unlock','killswitch-shield','killswitch-vpnshield','killswitch-unshield')][string]$Action='status',
 [ValidateSet('status','enable','disable')][string]$Autostart,
 [ValidateSet('Registry','Task')][string]$AutostartMethod='Registry',
 [switch]$TrustProxy,[switch]$Plain,[switch]$LibraryOnly,[switch]$Repair,
 [switch]$ResolveStale,[switch]$ResolveNrpt,[switch]$ResolveHosts,[switch]$ResolveDoh,[switch]$ResolveFirewall,[switch]$AltHosts,[switch]$PermanentCleanup,
 [switch]$KillSwitch,[string]$KillSwitchPaths='',
 [string[]]$Servers,
 [string]$Template,
 [string]$ProfileName,
 [string]$ExePath,
 [string[]]$Targets,
 [string]$ExpectedRevision,
 [long]$ExpectedUntilMs,
 [string]$LeaseId,
 [string]$LeaseOwner,
 [long]$LeaseUntilMs,
 [string]$WriterVersion,
 [long]$NotAfterMs,
 [string]$ExpectedRouteContext,
 [string]$ExpectedRouteDestinations,
 [switch]$EngineService,
 [switch]$ReadOnlySession,[string]$ReadSessionId,
 [string]$ServerOverrides
)
Set-StrictMode -Version 2
$ErrorActionPreference='Stop'
# The engine runs elevated. PowerShell loads DnsClient, NetAdapter and the security cmdlets by name from every folder of PSModulePath, and the first folders there are the
# user's own (Documents\WindowsPowerShell\Modules): a module a user-level program put there would run with administrator rights. Only the system's folder is searched.
# Set before the first cmdlet and without one (Join-Path itself would be autoloaded from the inherited path), from the system directory, not from an environment variable.
$env:PSModulePath=[IO.Path]::Combine([Environment]::SystemDirectory,'WindowsPowerShell\v1.0\Modules')
# test seam: a folder of fake modules, honoured only by a run WITHOUT administrator rights (such a run gains nothing from it; an elevated one never reads it)
if($env:AGDNS_TEST_PSMODULEPATH -and !([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){$env:PSModulePath=$env:AGDNS_TEST_PSMODULEPATH+';'+$env:PSModulePath}
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
# The protected domains and the default profile are defined only in profiles.json. The exe passes them as parameters;
# without parameters (library/test use, EmergencyRestore.ps1) the copy staged or exported next to this script is read.
$script:Catalog=$null
$catalogFile=Join-Path $PSScriptRoot 'profiles.json'
if(Test-Path -LiteralPath $catalogFile){try{$script:Catalog=Get-Content -LiteralPath $catalogFile -Raw -Encoding UTF8 | ConvertFrom-Json}catch{$script:Catalog=$null}}
$defaultProfile=$null
if($script:Catalog){$defaultProfile=@($script:Catalog.profiles | Where-Object {$_.id -eq $script:Catalog.default})[0]}
$defaultServers=@(if($defaultProfile){$defaultProfile.servers})
$defaultTemplate=$(if($defaultProfile){[string]$defaultProfile.template}else{''})
$parsedTargets=@(if($PSBoundParameters.ContainsKey('Targets') -and $Targets){@((@($Targets) -join ',') -split '[,;\s]+' | Where-Object {$_})})
$script:Targets=@(if($parsedTargets.Count -gt 0){$parsedTargets}elseif($script:Catalog){$script:Catalog.targets})
# The catalog's two host sets: the core domains and the optional Gemini set. A journal written for either of them is a recognised scope (see Test-KnownScope).
$script:CoreHosts=@(if($script:Catalog){$script:Catalog.targets})
$script:GeminiHosts=@(if($script:Catalog -and $script:Catalog.PSObject.Properties['geminiTargets']){$script:Catalog.geminiTargets})
# "+ Браузер": suffix namespaces (".google.com" = every name under google.com). They become NRPT rules; every check (DoH, TLS, Windows answers) runs on the exact hosts.
$script:GoogleNamespaces=@(if($script:Catalog -and $script:Catalog.PSObject.Properties['googleTargets']){$script:Catalog.googleTargets})
# Per-service DNS (2.1.3): "ns|ns=ip,ip;..." gives some target namespaces their own name servers; the token BRIDGE stands for the bridge's validated servers
# (a bridge with a fallback). Only namespaces of the current target set, only IP literals, at most 6 per namespace. Hosts of an overridden namespace are
# not part of the bridge's answer check: their answers come from the user's own servers.
$script:OverrideSpec=@()
if($ServerOverrides){
 foreach($part in ($ServerOverrides -split ';')){
  if(!$part.Trim()){continue}
  $kv=$part -split '=',2;if($kv.Count -ne 2){throw 'SERVER_OVERRIDES_INVALID'}
  $srv=@(($kv[1] -split '[,\s]+') | Where-Object {$_})
  if($srv.Count -lt 1 -or $srv.Count -gt 6){throw 'SERVER_OVERRIDES_INVALID'}
  foreach($x in $srv){$ipo=$null;if($x -ne 'BRIDGE' -and ![Net.IPAddress]::TryParse($x,[ref]$ipo)){throw 'SERVER_OVERRIDES_INVALID'}}
  foreach($ns in @(($kv[0] -split '\|') | Where-Object {$_})){
   if($ns -notin @($script:Targets)){throw 'SERVER_OVERRIDES_INVALID'}
   $script:OverrideSpec+=[pscustomobject]@{Namespace=$ns;Servers=@($srv)}
  }
 }
}
function Expand-Overrides([string[]]$Bridge) {
 return @(foreach($o in @($script:OverrideSpec)){[pscustomobject]@{Namespace=$o.Namespace;Servers=@(@(foreach($x in $o.Servers){if($x -eq 'BRIDGE'){@($Bridge)}else{$x}}) | Select-Object -Unique)}})
}
function Get-NsServers($State,[string]$Namespace) {
 if($State -and $State.PSObject.Properties['Overrides']){foreach($o in @($State.Overrides)){if($o -and [string]$o.Namespace -eq $Namespace){return @($o.Servers)}}}
 return @($State.Servers)
}
function Same-Overrides($Left,$Right) {
 $a=@(@($Left) | Where-Object {$_} | ForEach-Object {([string]$_.Namespace)+'='+((@($_.Servers) | Sort-Object -Unique) -join ',')} | Sort-Object)
 $b=@(@($Right) | Where-Object {$_} | ForEach-Object {([string]$_.Namespace)+'='+((@($_.Servers) | Sort-Object -Unique) -join ',')} | Sort-Object)
 return (($a -join ';') -eq ($b -join ';'))
}
function Get-OwnDnsOverrides($Overrides,[string[]]$Bridge) {
 # A service with a fallback still asks the bridge first (all bridge servers lead its list): it stays in the bridge's answer check. Own DNS (custom/system) does not.
 $out=@()
 foreach($o in @($Overrides)){if(!$o){continue};$srv=@($o.Servers);$all=(@($Bridge).Count -gt 0);foreach($bs in @($Bridge)){if($bs -notin $srv){$all=$false}};if(!$all){$out+=$o}}
 return @($out)
}
function Get-StateOverrides($State) { if($State -and $State.PSObject.Properties['Overrides']){return @($State.Overrides)};return @() }
function Test-HostOverridden($Overrides,[string]$HostName) {
 $h=Convert-NrptNamespace $HostName
 foreach($o in @($Overrides)){if(!$o){continue};$ns=Convert-NrptNamespace ([string]$o.Namespace);if($ns -eq $h -or ($ns.StartsWith('.') -and ($h -eq $ns.Substring(1) -or $h.EndsWith($ns)))){return $true}}
 return $false
}
function Get-Hosts($List) {
 $raw=@($List | Where-Object {$_})
 $hosts=@($raw | Where-Object {!([string]$_).StartsWith('.')})
 # a scope made of suffixes only (just the browser) has no exact name: it is checked on the catalog's own hosts, which all lie under those suffixes
 if($hosts.Count -eq 0 -and $raw.Count -gt 0){return @(@($script:CoreHosts)+@($script:GeminiHosts) | Where-Object {$_})}
 # When the Google Browser scope (.google.com + .googleapis.com + ...) is included without Gemini Desktop,
 # also probe Gemini web hosts so browser Gemini reachability is verified (matches Program.HasGoogle).
 if(@($script:GoogleNamespaces).Count -gt 0 -and @($script:GoogleNamespaces | Where-Object {$_ -notin $raw}).Count -eq 0){
  foreach($g in @($script:GeminiHosts)){if($g -and ($g -notin $hosts)){$hosts+=$g}}
 }
 return $hosts
}
$parsedServers=@(if($PSBoundParameters.ContainsKey('Servers') -and $Servers){
 @((@($Servers) -join ',') -split '[,;\s]+' | Where-Object {$_})
})
# A profile that names a template but no IPs (custom, name-only) must not borrow the default profile's servers.
$script:Servers=if(@($parsedServers).Length -gt 0){$parsedServers}elseif($PSBoundParameters.ContainsKey('Template') -and $Template){@()}else{$defaultServers}
$script:Template=if($PSBoundParameters.ContainsKey('Template') -and $Template){$Template}else{$defaultTemplate}
$script:ProfileName=if($PSBoundParameters.ContainsKey('ProfileName') -and $ProfileName){$ProfileName}else{''}
# -Repair (the tray repair button): an Active journal whose bridge no longer verifies is taken through the same refusals and the same compensated switch as a profile change.
$script:Repair=[bool]$Repair
# The version of the program that drives this engine (the exe passes it; EmergencyRestore.ps1 does not). It is stamped into the journal so that an
# older program can tell that a newer one wrote it. 1.1.0 ignores unknown journal fields, keeps them on restore and drops them on a fresh apply (JC-1).
$script:WriterVersion=if($WriterVersion -match '^\d{1,4}\.\d{1,4}\.\d{1,4}$'){$WriterVersion}else{''}
$script:NotAfterMs=[long]$NotAfterMs   # 0 = no limit (library use, EmergencyRestore.ps1)
# The route-relevant context the window prepared against (P2-A); computed by the program that starts this engine
# (the same EvidenceContext projection the window used), so both sides use one projection.
$script:ExpectedRouteContext=$ExpectedRouteContext
$script:PreparedRouteDestinations=@($ExpectedRouteDestinations -split ',' | Where-Object {$_})
# Compare-and-swap for state.json: the SHA-256 of the journal as this process last read or wrote it, and the highest Generation seen.
# Both belong to one journal path; a library user that points StatePath elsewhere starts without a reference.
$script:JournalExpected=$null;$script:JournalGeneration=0L;$script:JournalReferencePath=$null
# Test seam: S01 sets this to simulate an elevated run of Open-OperationLock without requiring elevation.
# Production leaves it $false, so a non-admin test run keeps its scratch lock accessible (see Open-OperationLock).
$script:ForceProtectOperationLock=$false
function Use-JournalReference {if($script:JournalReferencePath -ne $script:StatePath){$script:JournalExpected=$null;$script:JournalGeneration=0L;$script:JournalReferencePath=$script:StatePath}}
$script:Root=Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'ClaudeDnsBridge'   # compatibility name, shared with older builds (docs/COMPATIBILITY-IDENTIFIERS.md); the known folder, as the exe does (an environment variable can be set by the user)
$script:StatePath=Join-Path $script:Root 'state.json'
# The exe passes its own (or, when elevated, its hash-verified protected copy's) path; the sibling lookup remains for library/test use.
$script:Exe=if($PSBoundParameters.ContainsKey('ExePath') -and $ExePath){$ExePath}else{Join-Path $PSScriptRoot 'AiDns.exe'}
$script:RunPath='HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

function Test-Admin {
 return ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}
function Test-NrptCmdletsAvailable {
 foreach($cmd in @('Get-DnsClientNrptRule','Get-DnsClientNrptPolicy','Add-DnsClientNrptRule','Remove-DnsClientNrptRule')){if(!(Get-Command $cmd -ErrorAction SilentlyContinue)){return $false}}
 return $true
}
function Test-DohCmdletsAvailable {
 foreach($cmd in @('Get-DnsClientDohServerAddress','Add-DnsClientDohServerAddress','Set-DnsClientDohServerAddress','Remove-DnsClientDohServerAddress')){if(!(Get-Command $cmd -ErrorAction SilentlyContinue)){return $false}}
 return $true
}
function Test-DnsClientServiceRunning {
 try {
  $svc=Get-Service -Name 'Dnscache' -ErrorAction Stop
  return ([string]$svc.Status -eq 'Running')
 }catch{return $false}
}
function Get-GpoNrptRules {
 $policyKey='Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows NT\DNSClient\DnsPolicyConfig'
 if(!(Test-Path -LiteralPath $policyKey)){return @()}
 $out=@()
 try {
  foreach($sub in @(Get-ChildItem -LiteralPath $policyKey -ErrorAction SilentlyContinue)){
   try{
    $p=Get-ItemProperty -LiteralPath $sub.PSPath -ErrorAction Stop
    $ns=@()
    if($p.PSObject.Properties['Name'] -and $p.Name){
     $ns=@($p.Name | Where-Object {![string]::IsNullOrWhiteSpace([string]$_)})
    }
    if($ns.Count -eq 0){continue}
    $srvs=@()
    if($p.PSObject.Properties['GenericDNSServers'] -and $p.GenericDNSServers){
     $srvs=@(Split-Servers ([string]$p.GenericDNSServers))
    }
    $out+=[pscustomobject]@{Name=[string]$sub.PSChildName;Namespace=$ns;NameServers=$srvs}
   }catch{}
  }
 }catch{}
 return @($out)
}
function Get-Rules { return @(Get-DnsClientNrptRule -ErrorAction Stop | Select-Object Name,Namespace,NameServers,Comment,DisplayName,DirectAccessDnsServers,DirectAccessEnabled,DirectAccessProxyName,DirectAccessProxyType,DirectAccessQueryIPsecEncryption,DirectAccessQueryIPsecRequired,DnsSecEnabled,DnsSecQueryIPsecEncryption,DnsSecQueryIPsecRequired,DnsSecValidationRequired,IPsecCARestriction,NameEncoding) }
function Get-Effective { return @(Get-DnsClientNrptPolicy -Effective -ErrorAction Stop | Select-Object Namespace,NameServers) }
function Get-Doh { return @(Get-DnsClientDohServerAddress -ErrorAction Stop | Select-Object ServerAddress,DohTemplate,AutoUpgrade,AllowFallbackToUdp) }
# These run thousands of times per status read (every rule against every rule): plain loops and a shortcut for single values. Pipelines here cost seconds on a busy PC.
function Split-Servers($Value) { return @(foreach($x in ((@($Value) -join ',') -split '[,;\s]+')){if($x){$x}}) }
function Same-Set($Left,$Right) { $l=@($Left);$r=@($Right);if($l.Count -eq 1 -and $r.Count -eq 1){return ([string]$l[0] -eq [string]$r[0])};return ((@($Left | Sort-Object -Unique) -join ',') -eq (@($Right | Sort-Object -Unique) -join ',')) }
function Same-NamespaceSet($Left,$Right) {
 $a=@($Left);$b=@($Right)
 if($a.Count -eq 1 -and $b.Count -eq 1){
  $x=[string]$a[0];$y=[string]$b[0]
  if($x.Length -gt 1 -and $x.EndsWith('.')){$x=$x.Substring(0,$x.Length-1)}
  if($y.Length -gt 1 -and $y.EndsWith('.')){$y=$y.Substring(0,$y.Length-1)}
  return ($x -eq $y)
 }
 $l=@(@($Left) | Where-Object {$_} | ForEach-Object {Convert-NrptNamespace ([string]$_)} | Sort-Object -Unique) -join ','
 $r=@(@($Right) | Where-Object {$_} | ForEach-Object {Convert-NrptNamespace ([string]$_)} | Sort-Object -Unique) -join ','
 return $l -eq $r
}
function Test-KnownScope($Targets) {
 # The host sets of one bridge this engine recognises: a non-empty union of whole catalog groups (core domains, Gemini set, Google suffixes). A part of a group (an old single-domain journal) or a foreign name is an old or foreign scope.
 if(@($script:CoreHosts).Count -lt 1){return $false}
 $list=@($Targets)
 if($list.Count -eq 0 -or @($list | Select-Object -Unique).Count -ne $list.Count){return $false}
 $all=@()
 foreach($group in @(@($script:CoreHosts),@($script:GeminiHosts),@($script:GoogleNamespaces))){
  if(@($group).Count -eq 0){continue}
  $present=@($group | Where-Object {$_ -in $list}).Count
  # The Google suffix group grew in 2.0.8 (OpenAI suffixes): a journal holding exactly the older complete set is a known, upgradable scope.
  $legacyGoogle=@($script:GoogleNamespaces | Where-Object {$_ -notin @('.openai.com','.chatgpt.com','.oaistatic.com','.oaiusercontent.com')})
  $isLegacyGoogle=(@($group) -join '|') -eq (@($script:GoogleNamespaces) -join '|') -and @($legacyGoogle | Where-Object {$_ -in $list}).Count -eq $legacyGoogle.Count -and $present -eq $legacyGoogle.Count
  if($present -ne 0 -and $present -ne @($group).Count -and !$isLegacyGoogle){return $false}
  $all+=@($group)
 }
 return (@($list | Where-Object {$_ -notin $all}).Count -eq 0)
}
function Get-GeminiArgs([string[]]$Hosts) {
 # The flags that name the target group composition of these hosts for the program that answers the preflight:
 # --gemini for the Gemini set, --browser for the Google suffixes, --no-core when no core host is present.
 $a=@()
 if(@($script:GeminiHosts).Count -gt 0 -and @($Hosts | Where-Object {$_ -in @($script:GeminiHosts)}).Count -gt 0){$a+='--gemini'}
 if(@($script:GoogleNamespaces).Count -gt 0 -and @($Hosts | Where-Object {$_ -in @($script:GoogleNamespaces)}).Count -gt 0){$a+='--browser'}
 if(@($Hosts | Where-Object {$_ -in @($script:CoreHosts)}).Count -eq 0 -and @($a).Count -gt 0){$a+='--no-core'}
 return $a
}
function Convert-NrptNamespace([string]$Namespace) {
 if($Namespace.Length -gt 1 -and $Namespace.EndsWith('.')){$Namespace=$Namespace.Substring(0,$Namespace.Length-1)}
 return $Namespace.ToLowerInvariant()
}
function Test-Overlap([string]$Namespace,[string]$Domain) {
 $ns=Convert-NrptNamespace $Namespace;$domain=Convert-NrptNamespace $Domain
 # a suffix of ours (".google.com") overlaps every foreign rule for a name under it, and the bare name itself
 if($domain.StartsWith('.') -and ($ns.TrimStart('.') -eq $domain.Substring(1) -or ('.'+$ns.TrimStart('.')).EndsWith($domain))){return $true}
 return ($ns -eq '.' -or $ns -eq $domain -or ($ns.StartsWith('.') -and ($domain -eq $ns.Substring(1) -or $domain.EndsWith($ns))) -or $ns.StartsWith('*') -or $ns.Contains('/'))
}
function Get-Conflicts($Rules,$Owner,$Scope=$null) {
 $hosts=@(if($Scope){$Scope}else{$script:Targets})
 return @($Rules | Where-Object {
  $rule=$_; if($null -eq $rule){return $false}; $owned=($Owner -and $rule.PSObject.Properties['Comment'] -and $rule.Comment -eq ('ClaudeDns:'+ $Owner) -and $rule.DisplayName -eq ('ClaudeDns '+$Owner))
  !$owned -and @($hosts | Where-Object { $t=$_; @($rule.Namespace | Where-Object {Test-Overlap $_ $t}).Count -gt 0 }).Count -gt 0
 })
}
function Test-IsAgDnsRuleSignature($Rule) {
 if($null -eq $Rule){return $false}
 $c=if($Rule.PSObject.Properties['Comment']){[string]$Rule.Comment}else{''}
 $d=if($Rule.PSObject.Properties['DisplayName']){[string]$Rule.DisplayName}else{''}
 if($c -match '^ClaudeDns:([A-Za-z0-9_-]{3,64})$'){return $d -ceq ('ClaudeDns '+$Matches[1])}
 return $false
}
function Get-NamespaceRelation([string]$ForeignNs,[string]$Target) {
 if(!(Test-Overlap $ForeignNs $Target)){return 'Disjoint'}
 $ns=Convert-NrptNamespace $ForeignNs;$t=Convert-NrptNamespace $Target
 if($ns -eq $t){return 'ExactSame'}
 if($ns.Contains('*') -or $ns.Contains('/')){return 'ForeignWildcardOrCidr'}
 if($ns -eq '.' -and $t -ne '.'){return 'ForeignBroader'}
 if($ns.StartsWith('.')){
  $bare=$ns.Substring(1)
  if(!$t.StartsWith('.') -and ($t -eq $bare -or $t.EndsWith($ns))){return 'ForeignBroader'}
  if($t.StartsWith('.') -and $t.Length -gt $ns.Length -and $t.EndsWith($ns)){return 'ForeignBroader'}
 }
 return 'ForeignNarrower'
}
function Test-ForeignRuleCompatible($Rule,[string[]]$AllowedServers,$DohList,[bool]$CheckDoh,[string]$ExpectedTemplate) {
 if($null -eq $Rule -or !$Rule.PSObject.Properties['Name'] -or [string]::IsNullOrWhiteSpace([string]$Rule.Name)){return $false}
 if(Test-IsAgDnsRuleSignature $Rule){return $false}
 $allowed=@($AllowedServers | Where-Object {![string]::IsNullOrWhiteSpace([string]$_)})
 if($allowed.Count -eq 0){return $false}
 $rs=@(Split-Servers $Rule.NameServers)
 if($rs.Count -eq 0 -or @($rs | Where-Object {$_ -notin $allowed}).Count -gt 0){return $false}
 $ne=if($Rule.PSObject.Properties['NameEncoding']){[string]$Rule.NameEncoding}else{''}
 if($ne -and $ne -notin @('Disable','disable')){return $false}
 if($Rule.PSObject.Properties['DirectAccessEnabled'] -and [bool]$Rule.DirectAccessEnabled){return $false}
 if($Rule.PSObject.Properties['DirectAccessDnsServers'] -and @(Split-Servers $Rule.DirectAccessDnsServers).Count -gt 0){return $false}
 if($Rule.PSObject.Properties['DirectAccessProxyName'] -and ![string]::IsNullOrWhiteSpace([string]$Rule.DirectAccessProxyName)){return $false}
 if($Rule.PSObject.Properties['DirectAccessProxyType'] -and ![string]::IsNullOrWhiteSpace([string]$Rule.DirectAccessProxyType)){return $false}
 if($Rule.PSObject.Properties['DirectAccessQueryIPsecEncryption'] -and ![string]::IsNullOrWhiteSpace([string]$Rule.DirectAccessQueryIPsecEncryption)){return $false}
 if($Rule.PSObject.Properties['DirectAccessQueryIPsecRequired'] -and [bool]$Rule.DirectAccessQueryIPsecRequired){return $false}
 if($Rule.PSObject.Properties['DnsSecEnabled'] -and [bool]$Rule.DnsSecEnabled){return $false}
 if($Rule.PSObject.Properties['DnsSecQueryIPsecEncryption'] -and ![string]::IsNullOrWhiteSpace([string]$Rule.DnsSecQueryIPsecEncryption)){return $false}
 if($Rule.PSObject.Properties['DnsSecQueryIPsecRequired'] -and [bool]$Rule.DnsSecQueryIPsecRequired){return $false}
 if($Rule.PSObject.Properties['DnsSecValidationRequired'] -and [bool]$Rule.DnsSecValidationRequired){return $false}
 if($Rule.PSObject.Properties['IPsecCARestriction'] -and ![string]::IsNullOrWhiteSpace([string]$Rule.IPsecCARestriction)){return $false}
 if($CheckDoh -and $ExpectedTemplate){
  foreach($ip in $rs){
   $existing=@($DohList | Where-Object {$_.ServerAddress -eq $ip})
   if($existing.Count -gt 0 -and ($existing.Count -ne 1 -or $existing[0].DohTemplate -ne $ExpectedTemplate -or !$existing[0].AutoUpgrade -or $existing[0].AllowFallbackToUdp)){return $false}
  }
 }
 return $true
}
function Read-State {
 Use-JournalReference
 if(!(Test-Path -LiteralPath $script:StatePath)){$script:JournalExpected='absent';return $null}
 try {
  # The bytes are read once: the same bytes are parsed and become the compare-and-swap reference of Save-State.
  $s=$null;$raw=$null;for($try=0;$try -lt 3 -and !$s;$try++){try{$raw=[IO.File]::ReadAllBytes($script:StatePath);$s=[Text.Encoding]::UTF8.GetString($raw).TrimStart([char]0xFEFF) | ConvertFrom-Json}catch{if($try -ge 2){throw};Start-Sleep -Milliseconds 150}}
  if($s.Schema -notin @(1,2)){throw 'STATE_VERSION_UNSUPPORTED'}
  if($s.Schema -eq 1){$s | Add-Member -NotePropertyName LeaseVersion -NotePropertyValue 1 -Force;$s | Add-Member -NotePropertyName LeaseManaged -NotePropertyValue $false -Force;$s | Add-Member -NotePropertyName Leases -NotePropertyValue @() -Force}
  if($s.LeaseVersion -ne 1 -or $s.LeaseManaged -isnot [bool] -or !$s.PSObject.Properties['Leases'] -or @($s.Leases).Count -gt 128){throw 'lease schema'}
  $ids=@();foreach($lease in @($s.Leases)){
   if($lease.Id -notmatch '^[a-f0-9]{32}$' -or $lease.Owner -notmatch '^[A-Za-z0-9:._-]{1,192}$' -or $lease.ExpiresUtcMs -isnot [long] -and $lease.ExpiresUtcMs -isnot [int] -or $lease.ExpiresUtcMs -le 0 -or $lease.Policy -ne 'RestoreWhenUnreferenced' -or $lease.Id -in $ids){throw 'lease'}
   $ids+= $lease.Id
  }
  if(!$s.LeaseManaged -and @($s.Leases).Count -gt 0){throw 'unmanaged leases'}
  if($s.Schema -notin @(1,2) -or $s.Owner -notmatch '^[a-f0-9]{32}$' -or $s.Phase -notin @('Applying','Active','Restoring','Restored','Failed') -or $s.Protocol -notin @('DoH','Plain DNS')){throw 'schema'}
  # the scope of the journal (which hosts) is judged by the callers that need it (RESTORE_BEFORE_SCOPE_UPGRADE): a restore must work for any scope the journal itself describes consistently
  if(@($s.Servers).Count -lt 1 -or @($s.Targets).Count -lt 1){throw 'scope'}
  foreach($srv in @($s.Servers)){
   $ipTest=$null;if(![System.Net.IPAddress]::TryParse([string]$srv,[ref]$ipTest)){throw 'scope'}
  }
  if(@($s.Rules).Count -ne @($s.Targets).Count -or !(Same-Set @($s.Rules | ForEach-Object {$_.Namespace}) $s.Targets)){throw 'rules scope'}
  if($s.PSObject.Properties['Overrides']){foreach($o in @($s.Overrides)){if(!$o){continue};if([string]$o.Namespace -notin @($s.Targets) -or @($o.Servers).Count -lt 1 -or @($o.Servers).Count -gt 12){throw 'overrides'};foreach($x in @($o.Servers)){$ipo=$null;if(![System.Net.IPAddress]::TryParse([string]$x,[ref]$ipo)){throw 'overrides'}}}}
  if(($s.Protocol -eq 'DoH' -and !(Same-Set @($s.Doh | ForEach-Object {$_.Server}) $s.Servers)) -or ($s.Protocol -eq 'Plain DNS' -and @($s.Doh).Count -ne 0)){throw 'doh scope'}
  foreach($r in @($s.Rules)) {
   if($r.Namespace -notin @($s.Targets) -or ($r.Name -and $r.Name -notmatch '^\{?[a-fA-F0-9-]{36}\}?$') -or ($r.Fingerprint -and ($r.Fingerprint -isnot [string] -or $r.Fingerprint.Length -gt 8192))){throw 'rules'}
  }
  $dohArr=@($s.Doh)
  $expectedTmpl = if($s.PSObject.Properties['Template'] -and $s.Template){$s.Template}elseif($dohArr.Count -gt 0 -and $dohArr[0].PSObject.Properties['Template'] -and $dohArr[0].Template){[string]$dohArr[0].Template}else{$script:Template}
  foreach($d in @($s.Doh)) {
   if($d.Server -notin $s.Servers -or $d.Template -ne $expectedTmpl -or $d.Created -isnot [bool] -or $d.Ownership -notin @('Planned','Pending','Owned','Shared','Relinquished')){throw 'doh'}
  }
  # Generation/WriterVersion are optional (journals of 1.0/1.1 have neither); a malformed value counts as absent.
  $script:JournalExpected=Get-BytesHash $raw
  if($s.PSObject.Properties['Generation']){try{$g=[long]$s.Generation;if($g -gt $script:JournalGeneration){$script:JournalGeneration=$g}}catch{}}
  return $s
 }catch {throw ('STATE_INVALID: journal unreadable ('+$_.Exception.Message+'); no system settings changed. Preserve state.json for recovery.')}
}
# SYSTEM and Administrators: full control; Users: read and execute; nothing inherited from the parent.
function New-ProtectedDirectoryAcl {
 $acl=New-Object Security.AccessControl.DirectorySecurity
 $acl.SetAccessRuleProtection($true,$false)
 foreach($sid in @('S-1-5-18','S-1-5-32-544')) {
  $rule=New-Object Security.AccessControl.FileSystemAccessRule ([Security.Principal.SecurityIdentifier]::new($sid),'FullControl','ContainerInherit,ObjectInherit','None','Allow'); $acl.AddAccessRule($rule)
 }
 $acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule ([Security.Principal.SecurityIdentifier]::new('S-1-5-32-545'),'ReadAndExecute','ContainerInherit,ObjectInherit','None','Allow')))
 return $acl
}
# Created with those rules in the same call: the directory never exists with the parent's (user-writable) inherited rights.
function New-ProtectedDirectory([string]$Path) { [IO.Directory]::CreateDirectory($Path,(New-ProtectedDirectoryAcl)) | Out-Null }
function Initialize-StateDirectory {
 if(!(Test-Path -LiteralPath $script:Root)){New-ProtectedDirectory $script:Root}
 $item=Get-Item -LiteralPath $script:Root
 if($item.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'STATE_PATH_REPARSE_POINT'}
 $ownerSid=(Get-Acl -LiteralPath $script:Root).GetOwner([Security.Principal.SecurityIdentifier]).Value
 if($ownerSid -notin @('S-1-5-18','S-1-5-32-544')){throw 'STATE_DIR_UNTRUSTED: directory owner is not SYSTEM/Administrators; remove it manually'}
 $acl=New-ProtectedDirectoryAcl
 $acl.SetOwner([Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'));Set-Acl -LiteralPath $script:Root -AclObject $acl
}
# No external input enables fault injection. Tests redefine this function inside their own library process.
function Invoke-EngineCheckpoint([string]$Phase) {}
function Write-JournalBytes([string]$Path,[byte[]]$Bytes) {
 $stream=[IO.FileStream]::new($Path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None,4096,[IO.FileOptions]::WriteThrough)
 try{$stream.Write($Bytes,0,$Bytes.Length);$stream.Flush($true)}finally{$stream.Dispose()}
}
function Save-State($State) {
 $State.UpdatedUtc=[DateTime]::UtcNow.ToString('o')
 $temp=Join-Path $script:Root ('state-'+[guid]::NewGuid().ToString('N')+'.tmp')
 try {
  # Only complete, flushed bytes can replace the last recovery authority. Any write/flush failure leaves state.json intact.
 if($State.Schema -eq 1){
  $State | Add-Member -NotePropertyName LeaseVersion -NotePropertyValue 1 -Force
  $State | Add-Member -NotePropertyName LeaseManaged -NotePropertyValue $false -Force
  $State | Add-Member -NotePropertyName Leases -NotePropertyValue @() -Force
  $State.Schema=2
 }
 # Generation only grows, also across a fresh Apply object (which starts without the field); WriterVersion names the program of this write.
 Use-JournalReference
 $g=$script:JournalGeneration;if($State.PSObject.Properties['Generation']){try{$g=[Math]::Max($g,[long]$State.Generation)}catch{}}
 $State | Add-Member -NotePropertyName Generation -NotePropertyValue ($g+1) -Force
 $keepNewerWriter=($State.Phase -eq 'Restoring' -and (Test-NewerWriter $State))
 if(!$keepNewerWriter){
  if($script:WriterVersion){$State | Add-Member -NotePropertyName WriterVersion -NotePropertyValue $script:WriterVersion -Force}elseif($State.PSObject.Properties['WriterVersion']){$State.PSObject.Properties.Remove('WriterVersion')}
 }
 $bytes=[Text.UTF8Encoding]::new($false).GetBytes(($State | ConvertTo-Json -Depth 10))
 Write-JournalBytes $temp $bytes
 Invoke-EngineCheckpoint 'JournalDurableBeforeReplace'
 # Compare-and-swap: state.json must still be the journal this process last read or wrote under operation.lock. Anything else
 # (a manual edit, an engine of another copy that did not honour the lock) is not overwritten.
 $current=if(Test-Path -LiteralPath $script:StatePath){Get-BytesHash ([IO.File]::ReadAllBytes($script:StatePath))}else{'absent'}
 if($null -ne $script:JournalExpected -and $current -ne $script:JournalExpected){Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue;throw 'STATE_CHANGED_CONCURRENTLY: state.json changed outside this operation; nothing was overwritten'}
 # A reader that opened state.json without delete sharing makes Replace fail with a sharing violation. A short wait covers a passing reader;
 # a process that keeps the file open gets a named refusal instead of an unexplained error.
 for($try=0;;$try++){
  try{if($current -ne 'absent'){[IO.File]::Replace($temp,$script:StatePath,(Join-Path $script:Root 'state.previous.json'),$true)}else{[IO.File]::Move($temp,$script:StatePath)};break}
  catch [IO.IOException]{
   $hr=$_.Exception.HResult
   $retryable=($hr -eq -2147024864 -or $hr -eq -2147023721 -or $hr -eq -2147023720)
   if(!$retryable -or $try -ge 4){Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue;if($retryable){throw 'STATE_LOCKED_BY_OTHER_PROCESS: another program keeps state.json open; close it or sign out and retry'};throw}
   Start-Sleep -Milliseconds 200
  }
 }
 $script:JournalExpected=Get-BytesHash $bytes;$script:JournalGeneration=$g+1
 } finally {
  if(Test-Path -LiteralPath $temp){Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue}
 }
}
function Test-NewerWriter($State) {
 if(!$script:WriterVersion -or !$State.PSObject.Properties['WriterVersion'] -or [string]$State.WriterVersion -notmatch '^\d{1,4}\.\d{1,4}\.\d{1,4}$'){return $false}
 return ([version][string]$State.WriterVersion) -gt ([version]$script:WriterVersion)
}
function Get-BytesHash([byte[]]$Bytes) {
 $sha=[Security.Cryptography.SHA256]::Create();try{return [BitConverter]::ToString($sha.ComputeHash($Bytes)).Replace('-','')}finally{$sha.Dispose()}
}
# The program that starts this engine answers its read-only network questions over the two pipes it already owns (S2):
# a request is one JSON line on stderr, the answer one JSON line on stdin. Nothing is cached between requests, the
# answers come from the same code the command line uses, and no second copy of the exe is started. stdout stays the
# result channel (the program passes the engine's own error text through to the caller).
# $script:EngineServiceTransport is a test seam; production writes to stderr and reads the answer from stdin.
$script:EngineService=[bool]$EngineService
$script:EngineServiceId=0
$script:EngineServiceTransport=$null
function Send-EngineServiceLine([string]$Line) {
 if($script:EngineServiceTransport){return (& $script:EngineServiceTransport $Line)}
 [Console]::Error.WriteLine($Line)
 [Console]::Error.Flush()
 return [Console]::In.ReadLine()
}
function Invoke-EngineService([string]$Operation,$Payload) {
 if(!$script:EngineService){throw 'NETWORK_PROBE_FAILED: the program that started the engine did not open the network service'}
 $script:EngineServiceId++
 $request=[ordered]@{Svc=1;Id=$script:EngineServiceId;Op=$Operation}
 if($Payload){foreach($key in @($Payload.Keys)){$request[$key]=$Payload[$key]}}
 $replyText=Send-EngineServiceLine ($request | ConvertTo-Json -Depth 6 -Compress)
 if([string]::IsNullOrWhiteSpace($replyText)){throw 'NETWORK_PROBE_FAILED: the engine service closed the connection'}
 try{$reply=$replyText | ConvertFrom-Json}catch{throw 'NETWORK_PROBE_FAILED: the engine service answer is not readable'}
 if($null -eq $reply){throw 'NETWORK_PROBE_FAILED: the engine service answer is empty'}
 $id=-1;if($reply.PSObject.Properties['Id']){$id=[int]$reply.Id}
 $ok=$false;if($reply.PSObject.Properties['Ok']){$ok=[bool]$reply.Ok}
 if($id -ne $script:EngineServiceId -or !$ok){
  $detail='the engine service refused the request';if($reply.PSObject.Properties['Error'] -and $reply.Error){$detail=[string]$reply.Error}
  throw ('NETWORK_PROBE_FAILED: '+$detail)
 }
 if(!$reply.PSObject.Properties['Result']){return $null}
 return $reply.Result
}
function Get-Network([bool]$IncludePlain=$false) {
 if(@($script:Servers).Count -lt 1){throw 'NO_ADDRESSES_FOR_PROFILE: no server IPs are known for this profile; the exe finds them by bootstrap before connecting'}
 # The scope flags travel with the request: the program runs the preflight for exactly the host group this engine
 # works on (a failed profile switch puts back a previous bridge that can be wider than the current selection).
 $net=Invoke-EngineService 'network' ([ordered]@{Servers=@($script:Servers);Template=[string]$script:Template;Flags=@(Get-GeminiArgs $script:Targets);IncludePlain=$IncludePlain})
 if($null -eq $net -or !$net.PSObject.Properties['Candidates']){throw 'NETWORK_PROBE_FAILED: the provider preflight returned no candidates'}
 return $net
}
# Answers of the Windows resolver, fetched for every host of the current check in one request (the program queries the
# hosts in parallel). The cache lives for one check only: callers reset it before a loop, and every entry is used once, so
# a later re-check always asks Windows again.
$script:SystemAnswerCache=@{};$script:SystemAnswerTypes=@('A');$script:SystemAnswerExtra=@()
function Reset-SystemAnswers([string[]]$Types=@('A'),[string[]]$Extra=@()) { $script:SystemAnswerCache=@{};$script:SystemAnswerTypes=@($Types);$script:SystemAnswerExtra=@($Extra) }
function Get-SystemAnswers([string]$Domain,[string]$Type='A') {
 $key=$Domain+'|'+$Type
 if(!$script:SystemAnswerCache.ContainsKey($key)){
  try {
   $hosts=@(@(Get-Hosts $script:Targets)+@($script:SystemAnswerExtra)+@($Domain) | Where-Object {$_} | Select-Object -Unique)
   $types=@(@($script:SystemAnswerTypes)+@($Type) | Select-Object -Unique)
   $rows=@(Invoke-EngineService 'system-batch' ([ordered]@{Hosts=@($hosts);Types=@(foreach($t in $types){if($t -eq 'AAAA'){28}else{1}});Flags=@(Get-GeminiArgs $script:Targets)}))
   foreach($r in $rows){if($null -ne $r){$script:SystemAnswerCache[([string]$r.Host+'|'+$(if([int]$r.Type -eq 28){'AAAA'}else{'A'}))]=@($r.Addresses)}}
  }catch{}
 }
 if($script:SystemAnswerCache.ContainsKey($key)){$v=@($script:SystemAnswerCache[$key]);[void]$script:SystemAnswerCache.Remove($key);return $v}
 try { $single=Invoke-EngineService 'system' ([ordered]@{Host=$Domain;Type=$(if($Type -eq 'AAAA'){28}else{1});Flags=@(Get-GeminiArgs $script:Targets)});if($null -eq $single){return @()};return @($single.Addresses) }catch{return @()}
}
function Get-HostsFilePath {
 if((Test-Path variable:script:TestHostsPath) -and $script:TestHostsPath){return [string]$script:TestHostsPath}
 return (Join-Path ([Environment]::SystemDirectory) 'drivers\etc\hosts')
}
function Get-PairedBlockRanges([string[]]$Lines,[string]$BeginMarker,[string]$EndMarker,[switch]$PrefixMatch) {
 $ranges=@();$openIdx=-1
 for($i=0;$i -lt @($Lines).Count;$i++){
  $trim=$(if($null -eq $Lines[$i]){''}else{[string]$Lines[$i]}).Trim()
  $isBegin=if($PrefixMatch){$trim.StartsWith($BeginMarker)}else{$trim -eq $BeginMarker}
  $isEnd=if($PrefixMatch){$trim.StartsWith($EndMarker)}else{$trim -eq $EndMarker}
  if($openIdx -lt 0 -and $isBegin){$openIdx=$i}
  elseif($openIdx -ge 0 -and $isEnd){$ranges+=[pscustomobject]@{Start=$openIdx;End=$i};$openIdx=-1}
 }
 return @($ranges)
}
function Test-IndexInRanges([int]$Index,$Ranges) {
 foreach($rg in @($Ranges)){if($Index -ge $rg.Start -and $Index -le $rg.End){return $true}}
 return $false
}
function Get-HostsConflicts($Scope=$null,[string]$HostsFile='') {
 if(!$HostsFile){$HostsFile=Get-HostsFilePath}
 if(!(Test-Path -LiteralPath $HostsFile)){return @()}   # some cleaners delete it: nothing to conflict with
 $hits=@()
 $lines=@(Get-Content -LiteralPath $HostsFile -ErrorAction Stop)
 $altRanges=@(Get-PairedBlockRanges $lines '# CLAUDEDNS_ALT_HOSTS_BEGIN' '# CLAUDEDNS_ALT_HOSTS_END')
 for($li=0;$li -lt $lines.Count;$li++) {
  if(Test-IndexInRanges $li $altRanges){continue}
  $line=[string]$lines[$li]
  $clean=($line -split '#')[0].Trim();if(!$clean){continue}
  $tokens=@($clean -split '\s+');if($tokens.Count -lt 2){continue}
  $addr=$tokens[0];$names=@($tokens | Select-Object -Skip 1)
  foreach($t in @(if($Scope){$Scope}else{$script:Targets})){
   $tl=Convert-NrptNamespace ([string]$t)
   foreach($n in $names){
    if(!$n){continue};$nl=Convert-NrptNamespace ([string]$n)
    $matched=($nl -eq $tl) -or ($tl.StartsWith('.') -and ($nl -eq $tl.Substring(1) -or $nl.EndsWith($tl)))
    if($matched){$hits+=[pscustomobject]@{Target=$t;Host=$n;Address=$addr};break}
   }
  }
 }
 return @($hits)
}
function Test-HostsConflict($Scope=$null,[string]$HostsFile='') {
 if(!$HostsFile){$HostsFile=Get-HostsFilePath}
 return (@(Get-HostsConflicts $Scope $HostsFile).Count -gt 0)
}
function Get-UnshadowedProbeHosts([string[]]$AppliedTargets,[string[]]$SkippedTargets,[string[]]$NarrowerNamespaces) {
 $base=@(Get-Hosts $AppliedTargets)
 $exactApplied=@(@($AppliedTargets) | Where-Object {![string]::IsNullOrWhiteSpace([string]$_) -and !([string]$_).StartsWith('.')} | ForEach-Object {Convert-NrptNamespace ([string]$_)})
 $shadow=@(@($SkippedTargets)+@($NarrowerNamespaces) | Where-Object {![string]::IsNullOrWhiteSpace([string]$_)} | ForEach-Object {Convert-NrptNamespace ([string]$_)})
 if($shadow.Count -eq 0){return @($base)}
 return @($base | Where-Object {
  $h=Convert-NrptNamespace ([string]$_)
  $isExactApplied=($h -in $exactApplied)
  $isShadowed=$false
  foreach($s in $shadow){
   # Windows NRPT uses longest-match: an explicitly applied exact FQDN rule takes precedence over a skipped broader suffix rule.
   if($s -eq $h){$isShadowed=$true;break}
   if(!$isExactApplied -and ($s -eq '.' -or ($s.StartsWith('.') -and ($h -eq $s.Substring(1) -or $h.EndsWith($s))))){$isShadowed=$true;break}
  }
  !$isShadowed
 })
}
function Get-ForeignTargetHealth([string[]]$CandidateHosts) {
 $known=@(@($script:CoreHosts)+@($script:GeminiHosts) | Where-Object {![string]::IsNullOrWhiteSpace([string]$_)} | Select-Object -Unique)
 $probe=@($CandidateHosts | Where-Object {$_ -and $_ -in $known} | Select-Object -Unique)
 if($probe.Count -eq 0){return @()}
 $savedTargets=$script:Targets
 $out=@()
 try {
  foreach($h in $probe){
   $ans=@();$status='Empty'
   try{
    if($h -in @($script:GeminiHosts) -and $h -notin @($script:Targets)){$script:Targets=@(@($script:Targets)+@($script:GeminiHosts) | Select-Object -Unique)}
    $ans=@(Get-SystemAnswers $h 'A')
    if($ans.Count -eq 0){$status='Empty'}
    elseif(@($ans | Where-Object {Test-BogusIp ([string]$_)}).Count -gt 0){$status='BogusOrLoopback'}
    else{$status='Public'}
   }catch{$status='Error'}
   $out+=[pscustomobject]@{Host=$h;Status=$status;Answers=@($ans)}
  }
 }finally{$script:Targets=$savedTargets}
 return @($out)
}
function Analyze-DnsRules($Rules,$Effective,$State,$Scope=$null,[string[]]$AllowedServers=@(),$Doh=@(),[bool]$CheckDoh=$false,[string]$Template='') {
 $targets=@(@(if($Scope){$Scope}else{$script:Targets}) | Where-Object {$_})
 $owner=if($State){[string]$State.Owner}else{''}
 $conflicts=@();$coexisting=@();$compatible=@();$stale=@();$narrower=@();$ownedDriftedCount=0
 $blockedSet=New-Object System.Collections.Generic.HashSet[string] ([StringComparer]::OrdinalIgnoreCase)
 $adoptedMap=@{}
 if($State -and $State.Phase -ne 'Restored'){
  foreach($intent in @($State.Rules)){if($intent.PSObject.Properties['AdoptedForeign'] -and $intent.AdoptedForeign){$adoptedMap[[string]$intent.Namespace]=[string]$intent.AdoptedForeign}}
 }
 foreach($rule in @($Rules)){
  if($null -eq $rule){continue}
  $matchesOwner=($owner -and $rule.PSObject.Properties['Comment'] -and $rule.Comment -eq ('ClaudeDns:'+$owner) -and $rule.DisplayName -eq ('ClaudeDns '+$owner))
  $matchesIntent=$false
  $ownedValid=$false
  if($State -and $State.Phase -ne 'Restored'){
   $intent=@(foreach($i in @($State.Rules)){if(($i.Name -and $i.Name -eq $rule.Name) -or ($matchesOwner -and (Same-NamespaceSet $rule.Namespace @($i.Namespace)))){$i}})
   if($intent.Count -eq 1){
    $matchesIntent=$true
    if($matchesOwner){try{Assert-OwnedRule $rule $State $intent[0].Namespace;$ownedValid=$true}catch{}}
   }elseif($matchesOwner -and $State.Phase -in @('Applying','Restoring','Failed')){
    $ownedValid=$true
   }
  }
  if($ownedValid){continue}
  $ruleSrvs=@(Split-Servers $rule.NameServers)
  if($matchesOwner -or $matchesIntent){
   $ruleNs=@($rule.Namespace | Where-Object {$_})
   $ownedDriftedCount++
   $conflicts+=[pscustomobject]@{Rule=$rule;Namespace=$ruleNs;NameServers=$ruleSrvs;Kind='OwnedRuleDrifted'}
   continue
  }
  $ruleNs=@($rule.Namespace | Where-Object {$_})
  if(Test-IsAgDnsRuleSignature $rule){$stale+=$rule;continue}
  $anyOverlap=@($targets | Where-Object {$t=$_;@($ruleNs | Where-Object {Test-Overlap $_ $t}).Count -gt 0}).Count -gt 0
  if(!$anyOverlap){$coexisting+=[pscustomobject]@{Rule=$rule;Namespace=$ruleNs;NameServers=$ruleSrvs;Relation='Disjoint'};continue}
  $exactTargets=@();$blockedTargets=@();$narrowerTargets=@();$blockingReason=''
  foreach($ns in $ruleNs){
   foreach($t in $targets){
    $rel=Get-NamespaceRelation $ns $t
    if($rel -eq 'Disjoint'){continue}
    if($rel -eq 'ExactSame'){$exactTargets+=$t}
    elseif($rel -eq 'ForeignBroader'){continue}
    elseif($rel -eq 'ForeignNarrower' -and $t.StartsWith('.')){
     $narrowerTargets+=$t
     $narrower+=[pscustomobject]@{Target=$t;Namespace=$ns;NameServers=$ruleSrvs;Rule=$rule;Source=(Get-ConflictSource ([pscustomobject]@{Kind='ForeignNarrower';Rule=$rule}))}
     if(!$blockingReason){$blockingReason='ForeignNarrower'}
    }else{
     $blockedTargets+=$t
     [void]$blockedSet.Add($t)
     if(!$blockingReason -or $rel -eq 'ForeignWildcardOrCidr'){$blockingReason=$rel}
    }
   }
  }
  if($exactTargets.Count -gt 0){
   $compatServers=if($AllowedServers.Count -gt 0){$AllowedServers}elseif($State -and $State.Phase -ne 'Restored'){@($State.Servers)}else{@()}
   $isCompat=($ruleNs.Count -eq 1 -and (Same-NamespaceSet $ruleNs $exactTargets) -and (Test-ForeignRuleCompatible $rule $compatServers $Doh $CheckDoh $Template))
   if($isCompat){
    $compatible+=[pscustomobject]@{Target=$exactTargets[0];Rule=$rule;NameServers=$ruleSrvs}
   }else{
    $blockedTargets+=$exactTargets
    foreach($et in $exactTargets){[void]$blockedSet.Add($et)}
    $blockingReason='SameNamespace'
   }
  }
  if($blockingReason){
   $allHitTargets=@(@($blockedTargets)+@($narrowerTargets) | Sort-Object -Unique)
   $conflicts+=[pscustomobject]@{Rule=$rule;Namespace=$ruleNs;NameServers=$ruleSrvs;Kind=$blockingReason;Targets=$allHitTargets}
  }elseif($exactTargets.Count -eq 0){
   $coexisting+=[pscustomobject]@{Rule=$rule;Namespace=$ruleNs;NameServers=$ruleSrvs;Relation='ForeignBroader'}
  }
 }
 $local=@(foreach($r in @($Rules)){if($r){[pscustomobject]@{Ns=@(foreach($n in @($r.Namespace)){if($n){Convert-NrptNamespace ([string]$n)}});Servers=@(Split-Servers $r.NameServers)}}})
 foreach($e in @($Effective)){
  if($null -eq $e){continue}
  $eNs=@(foreach($n in @($e.Namespace)){if($n){$n}})
  $eSrv=@(Split-Servers $e.NameServers)
  # Made by a rule of this PC (nearly every one is): nothing to report, whatever it covers. Asked first, it is the cheap question.
  $eNsNorm=@(foreach($n in $eNs){Convert-NrptNamespace ([string]$n)});$fromLocal=$false
  foreach($r in $local){
   $all=$true;foreach($n in $eNsNorm){if($r.Ns -notcontains $n){$all=$false;break}}
   if($all -and (Same-Set $r.Servers $eSrv)){$fromLocal=$true;break}
  }
  if($fromLocal){continue}
  $matchedTargets=@($targets | Where-Object {$t=$_;@($eNs | Where-Object {Test-Overlap $_ $t}).Count -gt 0})
  if($matchedTargets.Count -eq 0){continue}
  # Effective policy present in Windows without a matching local rule indicates Windows GPO/admin NRPT policy, which overrides local rules regardless of specificity.
  foreach($mt in $matchedTargets){[void]$blockedSet.Add($mt)}
  $conflicts+=[pscustomobject]@{Rule=$e;Namespace=$eNs;NameServers=$eSrv;Kind='GpoPolicy';Targets=$matchedTargets}
 }
 # Also inspect the Group Policy NRPT registry store directly so overlapping GPO rules are detected
 # even when their servers happen to match a local rule or suppress local policy evaluation.
 $gpoRules=@(try{Get-GpoNrptRules}catch{@()})
 foreach($gr in $gpoRules){
  if($null -eq $gr){continue}
  $gNs=@($gr.Namespace | Where-Object {$_})
  if($gNs.Count -eq 0){continue}
  $gSrv=@(Split-Servers $gr.NameServers)
  $matchedTargets=@($targets | Where-Object {$t=$_;@($gNs | Where-Object {Test-Overlap $_ $t}).Count -gt 0})
  if($matchedTargets.Count -eq 0){continue}
  $alreadyRecorded=@($conflicts | Where-Object {$_.Kind -eq 'GpoPolicy' -and (Same-NamespaceSet $_.Namespace $gNs)}).Count -gt 0
  if($alreadyRecorded){continue}
  foreach($mt in $matchedTargets){[void]$blockedSet.Add($mt)}
  $conflicts+=[pscustomobject]@{Rule=$gr;Namespace=$gNs;NameServers=$gSrv;Kind='GpoPolicy';Targets=$matchedTargets}
 }
 $hostsDetected=[bool](Test-HostsConflict $targets)
 $hostsHits=@(if($hostsDetected){$h=@(try{Get-HostsConflicts $targets}catch{@()});if(@($h).Count -gt 0){$h}else{@([pscustomobject]@{Target=($targets -join ',');Host='hosts';Address='hosts'})}}else{@()})
 foreach($hh in $hostsHits){
  if($hh.PSObject.Properties['Target'] -and $hh.Target){
   foreach($ht in ($hh.Target -split ',')){
    $htTrim=$ht.Trim()
    if($htTrim -in $targets){[void]$blockedSet.Add($htTrim)}
   }
  }
 }
 $kind='None';$code=''
 if(@($hostsHits).Count -gt 0){$kind='Hosts';$code='HOSTS_CONFLICT'}
 elseif(@($conflicts | Where-Object {$_.Kind -eq 'GpoPolicy'}).Count -gt 0){$kind='GpoPolicy';$code='NRPT_GPO_CONFLICT'}
 elseif(@($conflicts | Where-Object {$_.Kind -ne 'OwnedRuleDrifted'}).Count -gt 0){
  $nonDriftConflicts=@($conflicts | Where-Object {$_.Kind -ne 'OwnedRuleDrifted'})
  $kind=$nonDriftConflicts[0].Kind
  if(@($nonDriftConflicts | Where-Object {$_.Kind -eq 'SameNamespace'}).Count -gt 0){$kind='SameNamespace'}
  $code='NRPT_CONFLICT'
 }
 elseif($ownedDriftedCount -gt 0){$kind='OwnedRuleDrifted';$code='OWNED_RULE_CHANGED'}
 $applicableTargets=@($targets | Where-Object {!$blockedSet.Contains($_)})
 $skippedTargets=@($targets | Where-Object {$blockedSet.Contains($_)})
 $conflictTargets=@($blockedSet | Sort-Object -Unique)
 $canPartial=($applicableTargets.Count -ge 1) -and ($ownedDriftedCount -eq 0) -and (($skippedTargets.Count -gt 0) -or (@($narrower).Count -gt 0))
 $hasBlocking=($applicableTargets.Count -eq 0) -or ($ownedDriftedCount -gt 0)
 $hasAny=($skippedTargets.Count -gt 0) -or (@($narrower).Count -gt 0) -or ($ownedDriftedCount -gt 0) -or (@($hostsHits).Count -gt 0)
 [pscustomobject]@{Conflicts=@($conflicts);HostsConflicts=@($hostsHits);CoexistingRules=@($coexisting);CompatibleForeign=@($compatible);StaleAgdns=@($stale);NarrowerForeign=@($narrower);ApplicableTargets=@($applicableTargets);SkippedTargets=@($skippedTargets);OwnedDriftedCount=$ownedDriftedCount;ConflictKind=$kind;ConflictCode=$code;ConflictTargets=$conflictTargets;CanPartialActivate=$canPartial;HasBlockingConflict=$hasBlocking;HasAnyConflict=$hasAny}
}
function Get-ConflictSource($Conflict) {
 if($Conflict.Kind -eq 'GpoPolicy'){return 'GroupPolicy'}
 if($Conflict.Kind -ne 'OwnedRuleDrifted' -and $Conflict.Rule.PSObject.Properties['Comment']){
  $c=[string]$Conflict.Rule.Comment
  if($c -ceq 'AG_UNLOCKER_NRPT_V2' -or $c -ceq 'AG_UNLOCKER_NRPT'){return 'AgUnlockerMarker'}
  if($c -ceq 'NOVA_DNS_UNBLOCK'){return 'NovaDnsMarker'}
 }
}
function Get-Observation {
 # One read of the three CIM/DnsClient observations (state, rules, effective policy). Each of them costs seconds on a
 # slow resolver, so a caller that needs the status *and* the raw rows (diagnose) must not pay for them twice (S3-A).
 [pscustomobject]@{State=(Read-State);Rules=@(Get-Rules);Effective=@(Get-Effective)}
}
function Get-Status {
 # Standalone status always observes fresh state. Callers below that already hold an observation project from it;
 # nothing is cached between engine runs.
 $o=Get-Observation
 Get-StatusFromObservation $o.State $o.Rules $o.Effective
}
function Get-ActiveVpnAdapters {
 try { return @(Get-NetAdapter -ErrorAction SilentlyContinue | Where-Object {$_.Status -eq 'Up' -and (($_.Name+' '+$_.InterfaceDescription) -match 'VPN|Tunnel|WireGuard|Amnezia|Wintun|Tailscale|sing-box|sing-tun|tun2proxy|Mihomo|Clash|Karing|Hiddify|Nekoray|Nekobox|Happ|CloudflareWARP|WARP|Outline|ZeroTier|OpenVPN|\b(?:tun|tap)\d*\b') -and (($_.Name+' '+$_.InterfaceDescription) -notmatch 'Teredo')} | Select-Object -ExpandProperty InterfaceDescription) } catch { return @() }
}
function Test-BogusIp([string]$Ip) {
 return ([string]$Ip -match '^(0\.|10\.|127\.|169\.254\.|172\.(1[6-9]|2\d|3[01])\.|192\.168\.|100\.(6[4-9]|[7-9]\d|1[01]\d|12[0-7])\.|198\.1[89]\.|(?:22[4-9]|2[34]\d|25[0-5])\.|::$|::1$|::ffff:|64:ff9b:|fc|fd|fe80|ff)')
}
function Test-VpnDnsInterception($Answers,$VpnAdapters) {
 if(@($VpnAdapters).Count -eq 0){return $false}
 foreach($entry in @($Answers)){
  $vals=@($entry.A)
  foreach($ip in $vals){
   if(Test-BogusIp ([string]$ip)){return $true}
  }
 }
 return $false
}
function Get-FailedSystemHosts($Answers,$Net,$ServerSet,[bool]$Unencrypted=$false) {
 $calc={
  param($curNet)
  $bad=@()
  foreach($entry in @($Answers)){
   $t=$entry.Host
   $expected=@($curNet.Candidates | Where-Object {$_.Server -in $ServerSet} | ForEach-Object {if($_.PSObject.Properties['TargetAnswers'] -and $_.TargetAnswers){$tp=$_.TargetAnswers.PSObject.Properties[$t];if($tp){$tp.Value}}})
   $vals=@($entry.A)
   if($vals.Count -lt 1 -or @($vals | Where-Object {$_ -notin $expected}).Count -gt 0){$bad+=$entry}
  }
  return @($bad)
 }
 $failed=@(& $calc $Net)
 if($failed.Count -eq 0){return @()}
 $hasEmptyOrBogus=@($failed | Where-Object {@($_.A).Count -lt 1 -or @($_.A | Where-Object {Test-BogusIp ([string]$_)}).Count -gt 0}).Count -gt 0
 if($hasEmptyOrBogus){return @($failed)}
 # A provider's SNI proxy can rotate between preflight and the Windows resolver check; re-query the provider once before rejecting public IPs.
 try{
  $freshNet=Get-Network $Unencrypted
  if($freshNet){return @(& $calc $freshNet)}
 }catch{}
 return @($failed)
}
function Remove-StaleAgdnsRules($StaleRules) {
 $removed=@()
 foreach($r in @($StaleRules)){
  if($null -eq $r -or !(Test-IsAgDnsRuleSignature $r)){continue}
  Remove-DnsClientNrptRule -Name $r.Name -Force -ErrorAction Stop | Out-Null
  $removed+=[string]$r.Name
 }
 if($removed.Count -gt 0){[void](Clear-DnsResolverCache)}
 return @($removed)
}
function Get-StatusFromObservation($s,$rules,$effective,$doh,$DohObserved=$false,$PreAnalysis=$null) {
 # Conflicts are looked for over the hosts of the bridge that exists, not of the scope this run asks for (a pending change of scope is checked by Enable-State).
 $scopeHosts=@(if($s -and $s.Phase -ne 'Restored'){$s.Targets}else{$script:Targets})
 $dohSupported=Test-DohCmdletsAvailable;$nrptSupported=Test-NrptCmdletsAvailable
 $dohNow=$doh;$dohErr=$null
 if(!$DohObserved -and $s -and $s.Phase -eq 'Active' -and $s.Protocol -eq 'DoH'){if($dohSupported){try{$dohNow=@(Get-Doh);$DohObserved=$true}catch{$dohErr=$_.Exception.Message}}else{$dohErr='DOH_UNSUPPORTED_BY_OS'}}
 $compatServers=@(if($s -and $s.Phase -ne 'Restored'){$s.Servers}else{$script:Servers})
 $dohTmplCheck=if($s -and $s.PSObject.Properties['Template'] -and $s.Template){[string]$s.Template}else{[string]$script:Template}
 $analysis=if($PreAnalysis){$PreAnalysis}else{Analyze-DnsRules $rules $effective $s $scopeHosts $compatServers $dohNow $DohObserved $dohTmplCheck}
 $active=$false;$state='Not configured';$code='NOT_CONFIGURED'
 $adoptedTargets=@();$appliedTargets=@();$skippedTargets=@();$upgradeableTargets=@();$narrowerForeignTargets=@();$partial=$false
 if($s -and $s.Phase -ne 'Restored'){
  $owned=@($rules | Where-Object {$_.Comment -eq ('ClaudeDns:'+$s.Owner)})
  $rulesOk=$true
  foreach($intent in @($s.Rules)){
   $isSkipped=($intent.PSObject.Properties['SkippedConflict'] -and $intent.SkippedConflict)
   if($isSkipped){
    $nsStr=[string]$intent.Namespace
    $skippedTargets+=$nsStr
    if($nsStr -notin @($analysis.SkippedTargets)){$upgradeableTargets+=$nsStr}
    continue
   }
   $isAdopted=($intent.PSObject.Properties['AdoptedForeign'] -and $intent.AdoptedForeign)
   if($isAdopted){
    $fMatch=@($rules | Where-Object {$_.Name -eq $intent.AdoptedForeign -and (Same-NamespaceSet $_.Namespace @($intent.Namespace))})
    if($fMatch.Count -eq 1 -and (Test-ForeignRuleCompatible $fMatch[0] $s.Servers $dohNow $DohObserved $dohTmplCheck)){
     $adoptedTargets+=[string]$intent.Namespace
     $appliedTargets+=[string]$intent.Namespace
    }else{$rulesOk=$false}
   }else{
    $oMatch=@(foreach($o in $owned){if(Same-NamespaceSet $o.Namespace @($intent.Namespace)){$o}})
    if($oMatch.Count -eq 1){$appliedTargets+=[string]$intent.Namespace}
    else{$rulesOk=$false}
   }
  }
  if($appliedTargets.Count -eq 0){$rulesOk=$false}
  $active=($s.Phase -eq 'Active' -and $rulesOk)
  $state='Failed (restorable)';$code='RECOVERY_REQUIRED'
  if($active -and $s.Phase -eq 'Active'){
   try {
    if(!(Same-NamespaceSet $s.Targets $script:Targets) -and !(Test-KnownScope $s.Targets)){throw 'RESTORE_BEFORE_SCOPE_UPGRADE'}
    foreach($intent in $s.Rules){
     if(($intent.PSObject.Properties['AdoptedForeign'] -and $intent.AdoptedForeign) -or ($intent.PSObject.Properties['SkippedConflict'] -and $intent.SkippedConflict)){continue}
     $r=@($owned | Where-Object {$_.Name -eq $intent.Name});if($r.Count -ne 1){throw 'RECOVERY_REQUIRED'};Assert-OwnedRule $r[0] $s $intent.Namespace
    }
    if($dohErr){throw $dohErr}
    if($s.Protocol -eq 'DoH'){foreach($d in $s.Doh){$registration=@($dohNow | Where-Object {$_.ServerAddress -eq $d.Server});if($registration.Count -ne 1 -or $registration[0].DohTemplate -ne $dohTmplCheck -or !$registration[0].AutoUpgrade -or $registration[0].AllowFallbackToUdp){throw 'DOH_REGISTRATION_CONFLICT'}}}
    foreach($t in $appliedTargets){
     $policy=@(@(foreach($e in @($effective)){if(Same-NamespaceSet $e.Namespace @($t)){$e}}) | Where-Object {
      $es=@(Split-Servers $_.NameServers)
      (Same-Set $es (Get-NsServers $s $t)) -or ($t -in $adoptedTargets -and $es.Count -ge 1 -and @($es | Where-Object {$_ -notin $s.Servers}).Count -eq 0)
     })
     if($policy.Count -ne 1){throw 'NRPT_NOT_EFFECTIVE'}
    }
    $narrowerForeignTargets=@($analysis.NarrowerForeign | Where-Object {$_.Target -in $appliedTargets} | ForEach-Object {[string]$_.Namespace} | Sort-Object -Unique)
    if($skippedTargets.Count -gt 0 -or $narrowerForeignTargets.Count -gt 0 -or $upgradeableTargets.Count -gt 0){
     $partial=$true;$state='Partial active';$code='PARTIAL_BRIDGE_ACTIVE'
    }else{
     $state='DNS active';$code='DNS_CONFIGURED_APPLICATION_NOT_TESTED'
    }
   }catch{$active=$false;$code=$_.Exception.Message}
  }
 }
 $nonDriftConflicts=@($analysis.Conflicts | Where-Object {$_.Kind -ne 'OwnedRuleDrifted'})
 if($s -and $s.Phase -ne 'Restored' -and $active){
  $newlyBlocked=@($appliedTargets | Where-Object {$_ -in @($analysis.SkippedTargets)})
  if($newlyBlocked.Count -gt 0){
   if($newlyBlocked.Count -ge $appliedTargets.Count){$active=$false;$state='Conflict';$code=$analysis.ConflictCode;$partial=$false;$appliedTargets=@()}
   else{$partial=$true;$state='Partial active';$code='PARTIAL_BRIDGE_ACTIVE';$appliedTargets=@($appliedTargets | Where-Object {$_ -notin $newlyBlocked});foreach($nb in $newlyBlocked){if($nb -notin $skippedTargets){$skippedTargets+=$nb}}}
  }
 }elseif(($analysis.HasBlockingConflict -or $analysis.HasAnyConflict) -and ($nonDriftConflicts.Count -gt 0 -or @($analysis.HostsConflicts).Count -gt 0)){
  $active=$false;$state='Conflict';$code=$analysis.ConflictCode
 }
 $resolver=''
 if($s -and $s.Phase -ne 'Restored'){
  if($s.PSObject.Properties['ProfileName'] -and $s.ProfileName){$resolver=$s.ProfileName}
  elseif($s.PSObject.Properties['Template'] -and $s.Template){$resolver=$s.Template}
 }
 $cb=$null;try{$cb=Read-ConflictBackup}catch{}
 $hasConflictBackup=($null -ne $cb) -and (Test-ConflictBackupHasEntries $cb)
 $altHostsActive=($null -ne $cb -and $cb.PSObject.Properties['AltHosts'] -and $null -ne $cb.AltHosts -and [bool]$cb.AltHosts.Active)
 if($altHostsActive){
  $hfCheck=Get-HostsFilePath
  if(Test-Path -LiteralPath $hfCheck){
   $hlCheck=@(try{[IO.File]::ReadAllLines($hfCheck,[Text.UTF8Encoding]::new($false))}catch{@()})
   if(@($hlCheck | Where-Object {$_.Trim() -eq '# CLAUDEDNS_ALT_HOSTS_BEGIN'}).Count -eq 0){$altHostsActive=$false}
  }else{$altHostsActive=$false}
 }
 $altHostsTargets=@(if($altHostsActive -and $cb.AltHosts.PSObject.Properties['Applied']){@($cb.AltHosts.Applied | ForEach-Object {$_.Host})})
 $altHostsServers=@(if($altHostsActive -and $cb.AltHosts.PSObject.Properties['Servers']){@($cb.AltHosts.Servers)})
 if(!$active -and $altHostsActive -and (!$s -or $s.Phase -eq 'Restored')){
  $state='Alternative active';$code='ALT_HOSTS_ACTIVE'
  if($cb.AltHosts.PSObject.Properties['ProfileName'] -and $cb.AltHosts.ProfileName){$resolver=[string]$cb.AltHosts.ProfileName}
  elseif($cb.AltHosts.PSObject.Properties['Template'] -and $cb.AltHosts.Template){$resolver=[string]$cb.AltHosts.Template}
 }
 $partialTargetsList=@(@($skippedTargets)+@($narrowerForeignTargets)+@($upgradeableTargets) | Where-Object {$_} | Sort-Object -Unique)
 $ksActive=(@(Get-ClaudeKillSwitchRules | Where-Object {$_.Active}).Count -gt 0)
 $lsActive=(@(Get-ClaudeLeakShieldRules | Where-Object {$_.Active}).Count -gt 0)
 [pscustomobject]@{State=$state;Code=$code;Resolver=$resolver;ProfileName=$(if($s -and $s.PSObject.Properties['ProfileName']){$s.ProfileName}elseif($altHostsActive -and $cb.AltHosts.PSObject.Properties['ProfileName']){[string]$cb.AltHosts.ProfileName}else{''});Template=$(if($s -and $s.PSObject.Properties['Template']){$s.Template}elseif($altHostsActive -and $cb.AltHosts.PSObject.Properties['Template']){[string]$cb.AltHosts.Template}else{$script:Template});Protocol=$(if($s -and $s.Phase -ne 'Restored'){$s.Protocol}elseif($altHostsActive){'Alternative hosts'}else{'Not configured'});Targets=@(if($s -and $s.Phase -ne 'Restored'){$s.Targets}else{$script:Targets});Servers=@(if($s -and $s.Phase -ne 'Restored'){$s.Servers}elseif($altHostsActive){$altHostsServers});Rules=@(if($s){$s.Rules});JournalPhase=$(if($s){$s.Phase}else{'Absent'});Conflicts=@($analysis.Conflicts | Select-Object Namespace,NameServers,Kind,@{Name='Source';Expression={Get-ConflictSource $_}},@{Name='Name';Expression={if($_.Rule.PSObject.Properties['Name']){[string]$_.Rule.Name}else{''}}},@{Name='DisplayName';Expression={if($_.Rule.PSObject.Properties['DisplayName']){[string]$_.Rule.DisplayName}else{''}}},@{Name='Comment';Expression={if($_.Rule.PSObject.Properties['Comment']){[string]$_.Rule.Comment}else{''}}});HostsConflicts=@($analysis.HostsConflicts);CoexistingRules=@($analysis.CoexistingRules | Select-Object Namespace,NameServers,Relation);CompatibleRules=@($analysis.CompatibleForeign | ForEach-Object {[pscustomobject]@{Target=$_.Target;Name=$_.Rule.Name;NameServers=$_.NameServers}});StaleAgdnsRules=@($analysis.StaleAgdns | Select-Object Name,Namespace,Comment);AdoptedTargets=@($adoptedTargets);AppliedTargets=@($appliedTargets);SkippedTargets=@($skippedTargets);NarrowerForeignTargets=@($narrowerForeignTargets);UpgradeAvailable=($upgradeableTargets.Count -gt 0);UpgradeableTargets=@($upgradeableTargets);CanPartialActivate=([bool]$analysis.CanPartialActivate);ConflictKind=$analysis.ConflictKind;ConflictTargets=@($analysis.ConflictTargets);HasConflictBackup=$hasConflictBackup;AltHostsActive=$altHostsActive;AltHostsTargets=$altHostsTargets;Partial=$partial;PartialTargets=$partialTargetsList;DohSupported=$dohSupported;NrptSupported=$nrptSupported;KillSwitchActive=$ksActive;LeakShieldActive=$lsActive;TransportProof='Not verified on wire';Application='AUTH_REQUIRED_FOR_E2E_TEST';Active=$active}
}
function Diagnose {
 # One observation for the status and for the answer check below: the second Read-State/Get-Effective pair used to run
 # after the network probe and only re-read what the status had already measured (S3-A).
 $observation=Get-Observation
 $status=Get-StatusFromObservation $observation.State $observation.Rules $observation.Effective
 if($status.Servers -and $status.Servers.Count -gt 0){$script:Servers=@($status.Servers)}
 if($status.Template){$script:Template=$status.Template}
 if(@($status.Targets).Count -gt 0){$script:Targets=@($status.Targets)}
 $diagPlain=($observation.State -and $observation.State.Phase -ne 'Restored' -and $observation.State.Protocol -eq 'Plain DNS')
 $network=Get-Network ([bool]$diagPlain);$effective=@($observation.Effective);$s=$observation.State
 Reset-SystemAnswers @('A','AAAA') @('www.microsoft.com')
 $probeTargets=@(if($status.Active -and @($status.AppliedTargets).Count -gt 0){Get-UnshadowedProbeHosts $status.AppliedTargets $status.SkippedTargets $status.NarrowerForeignTargets}else{Get-Hosts $script:Targets})
 $diagOverrides=@(Get-OwnDnsOverrides (Get-StateOverrides $observation.State) @(if($observation.State){$observation.State.Servers}));$probeTargets=@($probeTargets | Where-Object {!(Test-HostOverridden $diagOverrides $_)})
 $answers=@(foreach($t in $probeTargets){[pscustomobject]@{Host=$t;A=@(Get-SystemAnswers $t 'A');AAAA=@(Get-SystemAnswers $t 'AAAA')}})
 $foreignHealth=@(Get-ForeignTargetHealth (@($status.SkippedTargets)+@($status.NarrowerForeignTargets)))
 $vpn=@(Get-ActiveVpnAdapters)
 $nrpt='Not configured'
 if($status.Active){
  $adoptedSet=@($status.AdoptedTargets)
  $appliedSet=@(if(@($status.AppliedTargets).Count -gt 0){$status.AppliedTargets}else{$script:Targets})
  $policyOk=(@($appliedSet | Where-Object {$t=$_;@($effective | Where-Object {Same-NamespaceSet $_.Namespace @($t)} | Where-Object {$es=@(Split-Servers $_.NameServers);(Same-Set $es (Get-NsServers $s $t)) -or ($t -in $adoptedSet -and $es.Count -ge 1 -and @($es | Where-Object {$_ -notin $s.Servers}).Count -eq 0)}).Count -eq 1}).Count -eq $appliedSet.Count)
  $failedAnswerEntries=@(Get-FailedSystemHosts $answers $network $s.Servers ($s.Protocol -eq 'Plain DNS'))
  $failedHosts=@($failedAnswerEntries | ForEach-Object {$_.Host})
  $passedHosts=@($answers | Where-Object {$_.Host -notin $failedHosts} | ForEach-Object {$_.Host})
  $answerOk=($answers.Count -gt 0 -and $failedHosts.Count -eq 0)
  if($policyOk -and $answerOk){
   $nrpt='Policy + Windows resolver answers match (wire destination unverified)'
  }else{
   $nrpt=if(Test-VpnDnsInterception $failedAnswerEntries $vpn){'VPN_DNS_BLOCKED'}else{'NRPT_NOT_EFFECTIVE'}
   $status.Active=$false;$status.State='Failed (restorable)';$status.Code=$nrpt
   if($policyOk -and $passedHosts.Count -gt 0){$status.Partial=$true;$status.PartialTargets=@($failedHosts)}
  }
 }
 [pscustomobject]@{State=$status.State;Code=$status.Code;Status=$status;Network=$network;SystemResolver=$answers;ForeignHealth=$foreignHealth;NrptEffective=$nrpt;DoHEncrypted='Direct probe: see Network; Windows resolver wire encryption: NOT VERIFIED';ControlAnswers=@(Get-SystemAnswers 'www.microsoft.com');VpnPresent=$vpn;Application='AUTH_REQUIRED_FOR_E2E_TEST';Note='Provider uses DNS + third-party SNI proxy. TLS verification stays enabled. DNS answers do not prove account eligibility or model response.'}
}
function Assert-Capabilities([bool]$Encrypted) {
 if(!(Test-NrptCmdletsAvailable)){throw 'NRPT_UNSUPPORTED_BY_OS'}
 if($Encrypted -and !(Test-DohCmdletsAvailable)){throw 'DOH_UNSUPPORTED_BY_OS'}
 if(!(Test-DnsClientServiceRunning)){throw 'DNS_SERVICE_STOPPED: Windows DNS Client (Dnscache) service is not running'}
}
function Assert-OwnedRule($Rule,$State,$Namespace) {
 if($Rule.Comment -ne ('ClaudeDns:'+$State.Owner) -or $Rule.DisplayName -ne ('ClaudeDns '+$State.Owner) -or !(Same-NamespaceSet $Rule.Namespace @($Namespace)) -or !(Same-Set (Split-Servers $Rule.NameServers) (Get-NsServers $State $Namespace))){throw 'OWNED_RULE_CHANGED: retained, no automatic overwrite'}
 $intent=$null;foreach($i in @($State.Rules)){if(Same-NamespaceSet @($i.Namespace) @($Namespace)){$intent=$i;break}}
 $expected=$intent.Fingerprint
 if(!$expected){$expected=Rule-Fingerprint ([pscustomobject]@{Comment=('ClaudeDns:'+$State.Owner);DisplayName=('ClaudeDns '+$State.Owner);Namespace=@($Namespace);NameServers=(Get-NsServers $State $Namespace);NameEncoding='Disable'})}
 if((Rule-Fingerprint $Rule) -ne $expected){throw 'OWNED_RULE_CHANGED: security/encoding/auxiliary policy edited; retained'}
}
function Rule-Fingerprint($Rule) {
 $data=[ordered]@{}
 foreach($name in @('Comment','DisplayName','Namespace','NameServers','DirectAccessDnsServers','DirectAccessEnabled','DirectAccessProxyName','DirectAccessProxyType','DirectAccessQueryIPsecEncryption','DirectAccessQueryIPsecRequired','DnsSecEnabled','DnsSecQueryIPsecEncryption','DnsSecQueryIPsecRequired','DnsSecValidationRequired','IPsecCARestriction','NameEncoding')){
  $value=$null;if($Rule.PSObject.Properties[$name]){$value=$Rule.$name}
  if($name -in @('Namespace','NameServers','DirectAccessDnsServers')){$v=@(foreach($x in @(Split-Servers $value)){$x.ToLowerInvariant()});if($v.Count -gt 1){$v=@($v | Sort-Object -Unique)};$data[$name]=$v}
  elseif($name -in @('DirectAccessEnabled','DirectAccessQueryIPsecRequired','DnsSecEnabled','DnsSecQueryIPsecRequired','DnsSecValidationRequired')){$data[$name]=[bool]$value}
  elseif($name -in @('Comment','DisplayName')){$data[$name]=[string]$value}
  else{$data[$name]=([string]$value).ToLowerInvariant()}
 }
 return ($data | ConvertTo-Json -Depth 4 -Compress)
}
function Assisted-Hash([string]$Text) {
 $hash=[Security.Cryptography.SHA256]::Create()
 try{return ([BitConverter]::ToString($hash.ComputeHash([Text.Encoding]::UTF8.GetBytes($Text)))).Replace('-','')}finally{$hash.Dispose()}
}
# Read-only finite preimage. ExpectedRevision is checked under the existing mutation lock,
# again after provider preflight and immediately before the first native journal/write phase.
function Get-AssistedContext {
 $dohSupported=Test-DohCmdletsAvailable;$nrptSupported=Test-NrptCmdletsAvailable
 $state=Read-State;$rules=@(Get-Rules);$effective=@(Get-Effective);$doh=@(if($dohSupported){Get-Doh}else{@()})
 if($rules.Count -gt 256 -or $effective.Count -gt 256 -or $doh.Count -gt 256){throw 'ASSISTED_SNAPSHOT_LIMIT'}
 $adoptedNames=@()
 if($state -and $state.Phase -ne 'Restored'){foreach($intent in @($state.Rules)){if($intent.PSObject.Properties['AdoptedForeign'] -and $intent.AdoptedForeign){$adoptedNames+=[string]$intent.AdoptedForeign}}}
 $rows=@(foreach($r in $rules){
  $owned=$false;$expected='';$adopted=([string]$r.Name -in $adoptedNames)
  if($state -and $state.Phase -ne 'Restored'){
   $intent=@($state.Rules | Where-Object {$_.Name -eq $r.Name})
   if($intent.Count -eq 1){try{Assert-OwnedRule $r $state $intent[0].Namespace;$owned=$true;$expected=[string]$intent[0].Fingerprint;if(!$expected){$expected=Rule-Fingerprint $r}}catch{}}
  }
  [pscustomobject]@{Name=[string]$r.Name;Namespaces=@($r.Namespace | Sort-Object);Servers=@((Split-Servers $r.NameServers) | Sort-Object);Owned=$owned;Adopted=$adopted;Fingerprint=(Rule-Fingerprint $r);ExpectedFingerprint=$expected}
 }) | Sort-Object Name
 $rows=@($rows)
 $eff=@($effective | ForEach-Object {[pscustomobject]@{Namespaces=@($_.Namespace | Sort-Object);Servers=@((Split-Servers $_.NameServers) | Sort-Object)}} | Sort-Object {($_.Namespaces -join ',')+':'+($_.Servers -join ',')})
 $registrations=@($doh | ForEach-Object {[pscustomobject]@{Server=[string]$_.ServerAddress;Template=[string]$_.DohTemplate;Auto=[bool]$_.AutoUpgrade;Fallback=[bool]$_.AllowFallbackToUdp}} | Sort-Object Server)
 # P2-A (v1.2.0): no adapter list here. Every adapter (a blinking second Wi-Fi, Teredo, IPv6 temporary addresses) moved this revision, and a
 # stale preview was refused for a change that does not touch the bridge. The network side is the window's filtered route context,
 # checked again by Assert-AssistedRoute with the same projection the window used; this revision is the system state the write depends on.
 $journal=if(Test-Path -LiteralPath $script:StatePath){Get-Content -LiteralPath $script:StatePath -Raw -Encoding UTF8}else{'absent'}
 $analysis=Analyze-DnsRules $rules $effective $state $script:Targets @($script:Servers) $doh $dohSupported ([string]$script:Template)
 $conflict=$analysis.HasBlockingConflict
 $data=[ordered]@{Journal=(Assisted-Hash $journal);Rules=$rows;Effective=$eff;Doh=$registrations;ForeignConflict=$conflict}
 $text=$data | ConvertTo-Json -Depth 12 -Compress;if($text.Length -gt 262144){throw 'ASSISTED_SNAPSHOT_LIMIT'}
 $semantic=@(foreach($r in $rows){$fp=$r.Fingerprint | ConvertFrom-Json;if($r.Owned){$fp.Comment='';$fp.DisplayName=''};[pscustomobject]@{Name=$(if($r.Owned){''}else{$r.Name});Policy=$fp}}) | Sort-Object {($_.Policy.Namespace -join ',')+':'+$_.Name}
 $semantic=@($semantic)
 $phase=if($state){$state.Phase}else{'Absent'}
 $configuration=if($state -and $state.Phase -ne 'Restored'){[ordered]@{Targets=@($state.Targets | Sort-Object);Servers=@($state.Servers | Sort-Object);Template=[string]$state.Template;Protocol=[string]$state.Protocol}}else{'off'}
 $baseline=Assisted-Hash (([ordered]@{Configuration=$configuration;Rules=$semantic;Effective=$eff;Doh=$registrations} | ConvertTo-Json -Depth 12 -Compress))
 $statusScopeSame=(!$state -or $state.Phase -eq 'Restored' -or ((Same-NamespaceSet $state.Targets $script:Targets) -and (Same-Set $state.Servers $script:Servers) -and ([string]$state.Template -eq [string]$script:Template)))
 $status=Get-StatusFromObservation $state $rules $effective $doh $dohSupported $(if($statusScopeSame){$analysis}else{$null})
 $sources=@($analysis.Conflicts | ForEach-Object {Get-ConflictSource $_} | Sort-Object -Unique)
 [pscustomobject]@{Revision=(Assisted-Hash $text);Baseline=$baseline;Phase=$phase;ForeignConflict=$conflict;PartialCandidate=([bool]$analysis.CanPartialActivate);ApplicableTargets=@($analysis.ApplicableTargets);SkippedTargets=@($analysis.SkippedTargets);UpgradeAvailable=([bool]$status.UpgradeAvailable);ConflictKind=$analysis.ConflictKind;ConflictCode=$analysis.ConflictCode;ConflictTargets=@($analysis.ConflictTargets);ConflictSources=$sources;StaleAgdnsCount=@($analysis.StaleAgdns).Count;DohSupported=$dohSupported;NrptSupported=$nrptSupported;OsBuild=[Environment]::OSVersion.Version.Build;Status=$status;Journal=$state;Rules=$rows}
}
# The route-relevant context as the program that started this engine computes it for the addresses this engine will
# register (EvidenceContext.RouteContext — the same projection the window prepared against). $null when it cannot be read.
function Get-PreparedRouteAddresses($network) {
 $addresses=@($script:Servers)
 foreach($pin in @($script:Servers)) {
  $candidate=@($network.Candidates | Where-Object {$_.Server -eq $pin -and ($_.DohValidated -or ($script:Plain -and $_.PlainValidated))} | Select-Object -Last 1)
  if($candidate.Count -ne 1 -or !$candidate[0].PSObject.Properties['TargetAnswers'] -or !$candidate[0].TargetAnswers){return $null}
  $answers=@($candidate[0].TargetAnswers.PSObject.Properties)
  if($answers.Count -eq 0){return $null}
  foreach($answer in $answers){if(@($answer.Value).Count -eq 0){return $null};$addresses+=@($answer.Value)}
  if($candidate[0].PSObject.Properties['DohTlsV6'] -and [string]$candidate[0].DohTlsV6 -like 'TLS_OK*') {
   $v6=@()
   if($candidate[0].PSObject.Properties['TargetAAAA'] -and @($candidate[0].TargetAAAA).Count -gt 0){$v6+=@($candidate[0].TargetAAAA)[0]}
   elseif($candidate[0].PSObject.Properties['TargetAnswersV6'] -and $candidate[0].TargetAnswersV6){
    foreach($ap in @($candidate[0].TargetAnswersV6.PSObject.Properties)){
     $av=@($ap.Value | Where-Object {$_})
     if($av.Count -gt 0){$v6+=$av[0];break}
    }
   }
   if($v6.Count -eq 0){return $null}
   $addresses+=$v6
  }
 }
 return @($addresses | Sort-Object -Unique)
}
function Get-RouteContext($network,$destinations=$null) {
 # @() outside the if: statement output enumerates, so a one-address profile would arrive as a plain string and .Count below
 # would throw under Set-StrictMode -Version 2 (ENGINE_S2_PASS catches it; the route guard must fail with a named refusal).
 $addresses=@(if($null -ne $destinations){$destinations}elseif($network){Get-PreparedRouteAddresses $network}else{$script:Servers})
 if($addresses.Count -eq 0 -or @($addresses | Where-Object {![string]::IsNullOrWhiteSpace([string]$_)}).Count -ne $addresses.Count){return $null}
 try{$reply=Invoke-EngineService 'route' ([ordered]@{Servers=@($addresses)})}catch{return $null}
 if($null -eq $reply -or !$reply.PSObject.Properties['RouteContext']){return $null}
 $hash=[string]$reply.RouteContext
 if($hash -notmatch '^[A-F0-9]{64}$'){return $null}
 return $hash
}
# Under the lock, after the provider preflight: the window prepared against this route context. A route to the provider that moved
# (a VPN that came up, another primary adapter) makes the preview stale; it is never written through.
function Assert-AssistedRoute($network=$null) {
 if(!$script:ExpectedRevision -or !$script:ExpectedRouteContext){return}
 if($script:ExpectedRouteContext -notmatch '^[A-F0-9]{64}$'){throw 'ASSISTED_PREVIEW_INVALID'}
 $original=$script:PreparedRouteDestinations
 if($original.Count -gt 0){
  if($original.Count -gt 128 -or @($script:Servers | Where-Object {$_ -notin $original}).Count -gt 0){throw 'ASSISTED_PREVIEW_INVALID'}
  $now=Get-RouteContext $null $original
 }else{$now=Get-RouteContext $network}
 if(!$now -or $now -cne $script:ExpectedRouteContext){throw 'ASSISTED_PREVIEW_STALE: the route to the provider changed; no native operation started'}
 # DoH answers can rotate. Recheck the exact original destinations for route
 # drift, then require a usable route for every address in the fresh probe.
 if($original.Count -gt 0 -and (!(Get-RouteContext $network))){throw 'ASSISTED_PREVIEW_STALE: no usable route for fresh target addresses'}
}
function Assert-AssistedRevision($Context) {
 if(!$script:ExpectedRevision){return}
 if($script:ExpectedRevision -notmatch '^[A-F0-9]{64}$'){throw 'ASSISTED_PREVIEW_INVALID'}
 $now=[DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
 if($script:ExpectedUntilMs -le $now -or $script:ExpectedUntilMs -gt ($now+300000)){throw 'ASSISTED_PREVIEW_EXPIRED'}
 if($Context.Revision -cne $script:ExpectedRevision){throw 'ASSISTED_PREVIEW_STALE: system context changed; no native operation started'}
}
# The snapshot a prepared action may act on, checked against the window it was prepared with. $null when the caller
# prepared nothing, so a caller that also needs the status reads the three observations once (S3-A).
function Get-AssistedActionContext {
 if(!$script:ExpectedRevision){return $null}
 $context=Get-AssistedContext
 Assert-AssistedRevision $context
 return $context
}
function Assert-AssistedContext { $null=Get-AssistedActionContext }
function Restore-State($s,[switch]$InvalidateRollbackCache) {
 if(!$s -or $s.Phase -eq 'Restored'){return [pscustomobject]@{State='Not configured';Code='ROLLED_BACK';Result='No-op'}}
 # Refuse independent edits before removing any other owned policy. This also applies to direct recovery, not just profile switching.
 $s.Phase='Restoring';Save-State $s;Invoke-EngineCheckpoint 'RestoringJournal'
 Assert-RestorableJournal $s
 $failures=@();$removedRule=$false
 $rulesSnapshot=@(Get-Rules)
 foreach($intent in @($s.Rules)) {
  if(($intent.PSObject.Properties['AdoptedForeign'] -and $intent.AdoptedForeign) -or ($intent.PSObject.Properties['SkippedConflict'] -and $intent.SkippedConflict)){continue}
  $candidates=@($rulesSnapshot | Where-Object {($intent.Name -and $_.Name -eq $intent.Name) -or (!$intent.Name -and $_.Comment -eq ('ClaudeDns:'+$s.Owner) -and (Same-NamespaceSet $_.Namespace @($intent.Namespace)))})
  # One rule that cannot be removed (changed meanwhile, a failing cmdlet) does not keep the other owned rules in place: each is checked
  # and removed on its own, the failures are journaled and reported afterwards. DoH work below still needs every owned rule gone.
  foreach($r in $candidates){
   try{Assert-OwnedRule $r $s $intent.Namespace}catch{$failures+=[pscustomobject]@{Namespace=$intent.Namespace;Code=$_.Exception.Message.Split(':')[0];Message=$_.Exception.Message;Utc=[DateTime]::UtcNow.ToString('o')};continue}
   Invoke-EngineCheckpoint 'BeforeRemoveRule'
   try{Remove-DnsClientNrptRule -Name $r.Name -Force -ErrorAction Stop | Out-Null;$removedRule=$true}catch{$failures+=[pscustomobject]@{Namespace=$intent.Namespace;Code='OWNED_RULES_REMAIN';Message=$_.Exception.Message;Utc=[DateTime]::UtcNow.ToString('o')};continue}
   Invoke-EngineCheckpoint 'AfterRemoveRule'
  }
 }
 if($failures.Count -gt 0){
  $s | Add-Member -NotePropertyName RestoreFailures -NotePropertyValue @($failures | Select-Object Namespace,Code,Utc) -Force;Save-State $s
  $f=$failures[0];$text=if($f.Message.StartsWith($f.Code)){$f.Message}else{$f.Code+': '+$f.Message}
  throw ($text+' ('+$failures.Count+' owned rule(s) not removed; the others were removed; DoH registrations untouched)')
 }
 $postRules=@(Get-Rules)
 if(@($postRules | Where-Object {$_.Comment -eq ('ClaudeDns:'+$s.Owner)}).Count -gt 0){throw 'OWNED_RULES_REMAIN'}
 $retained=@();$ambiguous=@()
 $createdDoh=@($s.Doh | Where-Object {$_.Created})
 if($createdDoh.Count -gt 0){
  $dohSnapshot=@(Get-Doh)
  $postEffective=@(Get-Effective)
  $adapterDns=@(Get-DnsClientServerAddress)
  foreach($d in $createdDoh) {
   $current=@($dohSnapshot | Where-Object {$_.ServerAddress -eq $d.Server})
   if($current.Count -eq 0){continue}
   if($d.Ownership -in @('Planned','Shared','Relinquished')){continue}
   if($d.Ownership -eq 'Pending'){$ambiguous+= $d.Server;continue}
   if($current.Count -ne 1 -or $current[0].DohTemplate -ne $d.Template -or !$current[0].AutoUpgrade -or $current[0].AllowFallbackToUdp){throw 'DOH_CHANGED_INDEPENDENTLY: registration retained'}
   $refs=@($postRules | Where-Object {$d.Server -in (Split-Servers $_.NameServers)})+@($postEffective | Where-Object {$d.Server -in (Split-Servers $_.NameServers)})+@($adapterDns | Where-Object {$d.Server -in $_.ServerAddresses})
   if($refs.Count -gt 0){$retained+= $d.Server;$d.Ownership='Relinquished';Save-State $s;continue}
   Invoke-EngineCheckpoint 'BeforeRemoveDoh'
   Remove-DnsClientDohServerAddress -ServerAddress $d.Server -ErrorAction Stop | Out-Null
   Invoke-EngineCheckpoint 'AfterRemoveDoh'
   if(@(Get-Doh | Where-Object {$_.ServerAddress -eq $d.Server}).Count -gt 0){throw 'DOH_RESTORE_FAILED'}
  }
 }
 if($ambiguous.Count -gt 0){throw ('DOH_OWNERSHIP_UNCERTAIN: pending registration retained for administrator review: '+($ambiguous -join ','))}
 # Managed completion includes cache invalidation before the durable Restored commit.
 if($s.LeaseManaged -and !(Clear-DnsResolverCache)){throw 'DNS_CACHE_FLUSH_UNCONFIRMED: native policy removed; journal retained for recovery retry'}
 if($s.PSObject.Properties['RestoreFailures']){$s.PSObject.Properties.Remove('RestoreFailures')}
 $s.Phase='Restored';$s.Leases=@();Save-State $s;Invoke-EngineCheckpoint 'RestoredJournal'
 $result=[pscustomobject]@{State='Not configured';Code=$(if($retained.Count -gt 0){'ROLLED_BACK_SHARED_DOH_RETAINED'}else{'ROLLED_BACK'});Result='Owned policies removed; adapters/hosts/proxy unchanged';RetainedSharedDoh=$retained}
 if($s.LeaseManaged){$result | Add-Member -NotePropertyName DnsCacheFlushed -NotePropertyValue $true}
 elseif($InvalidateRollbackCache -and $removedRule){$result | Add-Member -NotePropertyName DnsCacheFlushed -NotePropertyValue (Clear-DnsResolverCache)}
 return $result
}
function Assert-DohTemplate([string]$Value) {
 $u=$null;$ip=$null
 if(![uri]::TryCreate($Value,[UriKind]::Absolute,[ref]$u) -or $u.Scheme -ne 'https' -or $u.Port -lt 1 -or $u.Port -gt 65535 -or [Net.IPAddress]::TryParse($u.IdnHost,[ref]$ip)){throw 'DOH_TEMPLATE_INVALID: absolute https:// URL with a host name required (explicit port such as :8443 is passed through unchanged)'}
}
function Get-BlockingConflictCode($State,$AllowedServers=@(),$Doh=@(),[bool]$CheckDoh=$false,[string]$Template='') {
 $scope=@((@($script:Targets)+@(if($State){$State.Targets})) | Where-Object {$_} | Select-Object -Unique)
 $rules=@(Get-Rules);$effective=@(Get-Effective)
 $a=Analyze-DnsRules $rules $effective $State $scope $AllowedServers $Doh $CheckDoh $Template
 if(!$a.HasBlockingConflict){return ''}
 if($a.ConflictCode){return $a.ConflictCode}
 if(@($a.HostsConflicts).Count -gt 0){return 'HOSTS_CONFLICT'}
 $nonDrift=@($a.Conflicts | Where-Object {$_.Kind -ne 'OwnedRuleDrifted'})
 if(@($nonDrift | Where-Object {$_.Kind -eq 'GpoPolicy'}).Count -gt 0){return 'NRPT_GPO_CONFLICT'}
 if(@($nonDrift).Count -gt 0){return 'NRPT_CONFLICT'}
 return ''
}
function Test-ForeignConflict($State,$AllowedServers=@(),$Doh=@(),[bool]$CheckDoh=$false,[string]$Template='',[ref]$OutCode=$null) {
 # Foreign NRPT rules / effective policies / hosts entries that block the protected domains. Broader local rules, compatible identical rules, and stale AGDNS leftovers do not count as blocking conflicts.
 $c=Get-BlockingConflictCode $State $AllowedServers $Doh $CheckDoh $Template
 if($null -ne $OutCode){$OutCode.Value=$c}
 return [bool]$c
}
function Test-DohRegistrationConflict($Servers,$IgnoreServers) {
 # A registration that exists for a selected IP with another template / fallback settings cannot be adopted. Registrations the old journal owns will be removed first.
 $doh=@(Get-Doh)
 foreach($ip in $Servers){
  if($ip -in @($IgnoreServers)){continue}
  $old=@($doh | Where-Object {$_.ServerAddress -eq $ip})
  if($old.Count -gt 0 -and ($old.Count -ne 1 -or $old[0].DohTemplate -ne $script:Template -or !$old[0].AutoUpgrade -or $old[0].AllowFallbackToUdp)){return $true}
 }
 return $false
}
function Assert-RestorableJournal($State) {
 # Dry run of the refusals Restore-State can raise (an owned rule or DoH registration edited by someone else), so a profile switch learns about them
 # while the working bridge is still whole. Without it a refusal on the second rule came after the first one was already removed.
 $rulesSnapshot=@(Get-Rules)
 foreach($intent in @($State.Rules)) {
  if(($intent.PSObject.Properties['AdoptedForeign'] -and $intent.AdoptedForeign) -or ($intent.PSObject.Properties['SkippedConflict'] -and $intent.SkippedConflict)){continue}
  $candidates=@($rulesSnapshot | Where-Object {($intent.Name -and $_.Name -eq $intent.Name) -or (!$intent.Name -and $_.Comment -eq ('ClaudeDns:'+$State.Owner) -and (Same-NamespaceSet $_.Namespace @($intent.Namespace)))})
  foreach($r in $candidates){Assert-OwnedRule $r $State $intent.Namespace}
 }
 $ownedDoh=@($State.Doh | Where-Object {$_.Created -and $_.Ownership -eq 'Owned'})
 if($ownedDoh.Count -gt 0){
  $dohSnapshot=@(Get-Doh)
  foreach($d in $ownedDoh) {
   $current=@($dohSnapshot | Where-Object {$_.ServerAddress -eq $d.Server})
   if($current.Count -gt 0 -and ($current.Count -ne 1 -or $current[0].DohTemplate -ne $d.Template -or !$current[0].AutoUpgrade -or $current[0].AllowFallbackToUdp)){throw 'DOH_CHANGED_INDEPENDENTLY: registration retained'}
  }
 }
}
# ipconfig.exe, not the DnsClient cmdlets: a plain exe is bounded and does not depend on the CIM/WMI layer. A failed flush is reported, never fatal.
function Clear-DnsResolverCache {
 try { & (Join-Path ([Environment]::SystemDirectory) 'ipconfig.exe') /flushdns | Out-Null; return ($LASTEXITCODE -eq 0) } catch { return $false }
}
$script:ConflictBackupPath=Join-Path $script:Root 'conflict-backup.json'
function New-EmptyConflictBackup {
 return [pscustomobject]@{Schema=1;UpdatedUtc='';NrptRules=@();HostsEntries=@();DohEntries=@();FirewallAllowRules=@();FirewallDisabledBlockRules=@();AltHosts=[pscustomobject]@{Active=$false;ProfileName='';Template='';UpdatedUtc='';Applied=@();Skipped=@()}}
}
function Test-ConflictBackupHasEntries($Backup) {
 if($null -eq $Backup){return $false}
 if(@($Backup.NrptRules).Count -gt 0 -or @($Backup.HostsEntries).Count -gt 0 -or @($Backup.DohEntries).Count -gt 0 -or @($Backup.FirewallAllowRules).Count -gt 0 -or @($Backup.FirewallDisabledBlockRules).Count -gt 0){return $true}
 if($Backup.PSObject.Properties['AltHosts'] -and $null -ne $Backup.AltHosts -and [bool]$Backup.AltHosts.Active){return $true}
 return $false
}
function Read-ConflictBackup {
 if(!(Test-Path -LiteralPath $script:ConflictBackupPath)){return $null}
 $item=Get-Item -LiteralPath $script:ConflictBackupPath -ErrorAction Stop
 if($item.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'CONFLICT_BACKUP_REPARSE_POINT'}
 $raw=[IO.File]::ReadAllBytes($script:ConflictBackupPath)
 $b=[Text.Encoding]::UTF8.GetString($raw).TrimStart([char]0xFEFF) | ConvertFrom-Json
 if($null -eq $b){return $null}
 foreach($k in @('NrptRules','HostsEntries','DohEntries','FirewallAllowRules','FirewallDisabledBlockRules')){
  if(!$b.PSObject.Properties[$k] -or $null -eq $b.$k){$b | Add-Member -NotePropertyName $k -NotePropertyValue @() -Force}
  else{$b | Add-Member -NotePropertyName $k -NotePropertyValue @($b.$k) -Force}
 }
 if(!$b.PSObject.Properties['AltHosts'] -or $null -eq $b.AltHosts){$b | Add-Member -NotePropertyName AltHosts -NotePropertyValue ([pscustomobject]@{Active=$false;ProfileName='';Template='';UpdatedUtc='';Applied=@();Skipped=@()}) -Force}
 return $b
}
function Save-ConflictBackup($Backup) {
 Initialize-StateDirectory
 if(!(Test-ConflictBackupHasEntries $Backup)){
  if(Test-Path -LiteralPath $script:ConflictBackupPath){
   for($delTry=0;;$delTry++){
    try{Remove-Item -LiteralPath $script:ConflictBackupPath -Force -ErrorAction Stop;break}
    catch{if($delTry -ge 4){throw};Start-Sleep -Milliseconds 150}
   }
  }
  return
 }
 $Backup.UpdatedUtc=[DateTime]::UtcNow.ToString('o')
 $temp=Join-Path $script:Root ('conflict-backup-'+[guid]::NewGuid().ToString('N')+'.tmp')
 $prevPath=Join-Path $script:Root 'conflict-backup.previous.json'
 try{
  $bytes=[Text.UTF8Encoding]::new($false).GetBytes(($Backup | ConvertTo-Json -Depth 10))
  Write-JournalBytes $temp $bytes
  for($try=0;;$try++){
   try{
    if(Test-Path -LiteralPath $script:ConflictBackupPath){
     [IO.File]::Replace($temp,$script:ConflictBackupPath,$prevPath,$true)
    }else{
     [IO.File]::Move($temp,$script:ConflictBackupPath)
    }
    break
   }catch [IO.IOException]{
    $hr=$_.Exception.HResult
    $retryable=($hr -eq -2147024864 -or $hr -eq -2147023721 -or $hr -eq -2147023720)
    if(!$retryable -or $try -ge 4){throw}
    Start-Sleep -Milliseconds 200
   }
  }
  Protect-ConflictBackupFile $script:ConflictBackupPath
 }finally{if(Test-Path -LiteralPath $temp){Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue}}
}
function Protect-ConflictBackupFile([string]$Path) {
 $acl=New-Object Security.AccessControl.FileSecurity
 $acl.SetAccessRuleProtection($true,$false)
 foreach($sid in @('S-1-5-18','S-1-5-32-544')){$acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule ([Security.Principal.SecurityIdentifier]::new($sid),'FullControl','Allow')))}
 $acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule ([Security.Principal.SecurityIdentifier]::new('S-1-5-32-545'),'ReadAndExecute','Allow')))
 $acl.SetOwner([Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'))
 [IO.File]::SetAccessControl($Path,$acl)
}
function Write-HostsLinesAtomic([string]$HostsFile,[string[]]$Lines) {
 $dir=Split-Path -Parent $HostsFile
 if($dir -and !(Test-Path -LiteralPath $dir)){New-Item -ItemType Directory -Path $dir -Force | Out-Null}
 $item=if(Test-Path -LiteralPath $HostsFile){Get-Item -LiteralPath $HostsFile -ErrorAction Stop}else{$null}
 if($item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'HOSTS_REPARSE_POINT'}
 $wasReadOnly=($null -ne $item) -and (($item.Attributes -band [IO.FileAttributes]::ReadOnly) -ne 0)
 $content=if(@($Lines).Count -gt 0){(@($Lines) -join "`r`n")+"`r`n"}else{''}
 $bytes=[Text.UTF8Encoding]::new($false).GetBytes($content)
 $tmp=Join-Path $dir ('hosts.'+[guid]::NewGuid().ToString('N')+'.tmp')
 $bak=Join-Path $dir ('hosts.'+[guid]::NewGuid().ToString('N')+'.bak')
 try{
  Write-JournalBytes $tmp $bytes
  if($wasReadOnly){[IO.File]::SetAttributes($HostsFile,($item.Attributes -band (-bnot [IO.FileAttributes]::ReadOnly)))}
  $replaced=$false
  $lastErr=$null
  for($attempt=0;$attempt -lt 8;$attempt++){
   try{
    if(Test-Path -LiteralPath $HostsFile){[IO.File]::Replace($tmp,$HostsFile,$bak,$true)}
    else{[IO.File]::Move($tmp,$HostsFile)}
    $replaced=$true
    return
   }catch{
    $lastErr=$_
    if($attempt -lt 7){Start-Sleep -Milliseconds 100}
   }
  }
  # Antivirus/filter drivers often hold hosts open with FILE_SHARE_READ, blocking atomic rename/replace.
  # Fall back to a synced in-place write (with a durable pre-write backup for automatic rollback on write error).
  if(!$replaced -and (Test-Path -LiteralPath $HostsFile)){
   $postItem=Get-Item -LiteralPath $HostsFile -ErrorAction Stop
   if($postItem.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'HOSTS_REPARSE_POINT'}
   $origBytes=[IO.File]::ReadAllBytes($HostsFile)
   Write-JournalBytes $bak $origBytes
   $inPlaceStream=$null
   try{
    $inPlaceStream=[IO.FileStream]::new($HostsFile,[IO.FileMode]::Open,[IO.FileAccess]::Write,[IO.FileShare]::Read,4096,[IO.FileOptions]::WriteThrough)
    $inPlaceStream.SetLength(0)
    $inPlaceStream.Write($bytes,0,$bytes.Length)
    $inPlaceStream.Flush($true)
    return
   }catch{
    if($null -ne $inPlaceStream){
     try{
      $inPlaceStream.SetLength(0)
      $inPlaceStream.Seek(0,[IO.SeekOrigin]::Begin) | Out-Null
      $inPlaceStream.Write($origBytes,0,$origBytes.Length)
      $inPlaceStream.Flush($true)
     }catch{}
    }
    throw
   }finally{
    if($null -ne $inPlaceStream){$inPlaceStream.Dispose()}
   }
  }
  if($null -ne $lastErr){throw $lastErr}
 }finally{
  if($wasReadOnly -and (Test-Path -LiteralPath $HostsFile)){try{$curAttr=[IO.File]::GetAttributes($HostsFile);[IO.File]::SetAttributes($HostsFile,($curAttr -bor [IO.FileAttributes]::ReadOnly))}catch{}}
  if(Test-Path -LiteralPath $tmp){Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue}
  if(Test-Path -LiteralPath $bak){Remove-Item -LiteralPath $bak -Force -ErrorAction SilentlyContinue}
 }
}
function Test-HostLineMatchesScope([string]$Line,[string[]]$Scope) {
 $clean=($Line -split '#')[0].Trim()
 if(!$clean){return $null}
 $tokens=@($clean -split '\s+')
 if($tokens.Count -lt 2){return $null}
 $names=@($tokens | Select-Object -Skip 1)
 foreach($t in @($Scope)){
  $tl=Convert-NrptNamespace ([string]$t)
  foreach($n in $names){
   if(!$n){continue};$nl=Convert-NrptNamespace ([string]$n)
   if(($nl -eq $tl) -or ($tl.StartsWith('.') -and ($nl -eq $tl.Substring(1) -or $nl.EndsWith($tl)))){return $t}
  }
 }
 return $null
}
function Strip-AgdnsAltHostsLines([string[]]$Lines) {
 $arr=@($Lines)
 $ranges=@(Get-PairedBlockRanges $arr '# CLAUDEDNS_ALT_HOSTS_BEGIN' '# CLAUDEDNS_ALT_HOSTS_END')
 $out=New-Object System.Collections.Generic.List[string]
 for($i=0;$i -lt $arr.Count;$i++){
  if(Test-IndexInRanges $i $ranges){continue}
  $t=if($null -eq $arr[$i]){''}else{[string]$arr[$i]}
  $out.Add($t)
 }
 return $out.ToArray()
}
function Clear-AgdnsAltHostsBlock([string]$HostsFile='') {
 if(!$HostsFile){$HostsFile=Get-HostsFilePath}
 $changed=$false
 if(Test-Path -LiteralPath $HostsFile){
  $orig=@([IO.File]::ReadAllLines($HostsFile,[Text.UTF8Encoding]::new($false)))
  $stripped=@(Strip-AgdnsAltHostsLines $orig)
  if($stripped.Count -ne $orig.Count){Write-HostsLinesAtomic $HostsFile $stripped;$changed=$true}
 }
 $cb=Read-ConflictBackup
 if($cb -and $cb.PSObject.Properties['AltHosts'] -and $cb.AltHosts -and [bool]$cb.AltHosts.Active){
  $cb.AltHosts=[pscustomobject]@{Active=$false;ProfileName='';Template='';UpdatedUtc='';Applied=@();Skipped=@()}
  Save-ConflictBackup $cb
  $changed=$true
 }
 if($changed){[void](Clear-DnsResolverCache)}
 return $changed
}
function Get-FwProfiles {
 try{return @(Get-NetFirewallProfile -ErrorAction Stop | Select-Object Name,Enabled,DefaultInboundAction,DefaultOutboundAction)}catch{return @()}
}
function Test-FwPortMatches([string]$Spec,[int]$TargetPort) {
 if([string]::IsNullOrWhiteSpace($Spec) -or $Spec -eq 'Any' -or $Spec -eq '*'){return $true}
 foreach($part in ($Spec -split ',')){
  $p=$part.Trim()
  if(!$p){continue}
  $n=0
  if([int]::TryParse($p,[ref]$n) -and $n -eq $TargetPort){return $true}
  if($p -match '^(\d+)-(\d+)$'){
   $lo=[int]$Matches[1];$hi=[int]$Matches[2]
   if($TargetPort -ge $lo -and $TargetPort -le $hi){return $true}
  }
 }
 return $false
}
function Test-FwRemoteAddressMatches([string]$Spec,[string[]]$Servers) {
 if([string]::IsNullOrWhiteSpace($Spec) -or $Spec -eq 'Any' -or $Spec -eq '*'){return $true}
 $parts=@($Spec -split ',' | ForEach-Object {$_.Trim()} | Where-Object {$_})
 if($parts.Count -eq 0){return $true}
 foreach($p in $parts){
  if($p -in @('Any','*','0.0.0.0/0','0.0.0.0/0.0.0.0','::/0','Internet')){return $true}
  foreach($s in @($Servers)){
   if($p -ieq $s -or $p.StartsWith($s+'/',[StringComparison]::OrdinalIgnoreCase)){return $true}
   $ipObj=$null
   if(![Net.IPAddress]::TryParse($s,[ref]$ipObj)){continue}
   if($p -match '^([^/]+)/(\d{1,3})$'){
    $netObj=$null
    if([Net.IPAddress]::TryParse($Matches[1],[ref]$netObj) -and $ipObj.AddressFamily -eq $netObj.AddressFamily){
     $bits=[int]$Matches[2];$maxBits=if($ipObj.AddressFamily -eq [Net.Sockets.AddressFamily]::InterNetwork){32}else{128}
     if($bits -ge 0 -and $bits -le $maxBits){
      $ib=$ipObj.GetAddressBytes();$nb=$netObj.GetAddressBytes()
      $match=$true;$full=[int][Math]::Floor($bits/8);$rem=$bits%8
      for($k=0;$k -lt $full;$k++){if($ib[$k] -ne $nb[$k]){$match=$false;break}}
      if($match -and $rem -gt 0){$mask=(0xFF -shl (8-$rem)) -band 0xFF;if(($ib[$full] -band $mask) -ne ($nb[$full] -band $mask)){$match=$false}}
      if($match){return $true}
     }
    }
   }elseif($p -match '^(\d+\.\d+\.\d+\.\d+)/(\d+\.\d+\.\d+\.\d+)$'){
    $netObj=$null;$maskObj=$null
    if($ipObj.AddressFamily -eq [Net.Sockets.AddressFamily]::InterNetwork -and [Net.IPAddress]::TryParse($Matches[1],[ref]$netObj) -and [Net.IPAddress]::TryParse($Matches[2],[ref]$maskObj)){
     $ib=$ipObj.GetAddressBytes();$nb=$netObj.GetAddressBytes();$mb=$maskObj.GetAddressBytes()
     $match=$true;for($k=0;$k -lt 4;$k++){if(($ib[$k] -band $mb[$k]) -ne ($nb[$k] -band $mb[$k])){$match=$false;break}}
     if($match){return $true}
    }
   }elseif($p -match '^([^-]+)-([^-]+)$'){
    $loObj=$null;$hiObj=$null
    if([Net.IPAddress]::TryParse($Matches[1].Trim(),[ref]$loObj) -and [Net.IPAddress]::TryParse($Matches[2].Trim(),[ref]$hiObj) -and $ipObj.AddressFamily -eq $loObj.AddressFamily -and $ipObj.AddressFamily -eq $hiObj.AddressFamily){
     $ib=$ipObj.GetAddressBytes();$lb=$loObj.GetAddressBytes();$hb=$hiObj.GetAddressBytes()
     $geLo=$true;$leHi=$true
     for($k=0;$k -lt $ib.Length;$k++){if($ib[$k] -lt $lb[$k]){$geLo=$false;break};if($ib[$k] -gt $lb[$k]){break}}
     for($k=0;$k -lt $ib.Length;$k++){if($ib[$k] -gt $hb[$k]){$leHi=$false;break};if($ib[$k] -lt $hb[$k]){break}}
     if($geLo -and $leHi){return $true}
    }
   }
  }
 }
 return $false
}
function Test-FwLoopbackOnlyAddress([string]$RemoteAddress) {
 if([string]::IsNullOrWhiteSpace($RemoteAddress)){return $false}
 $parts=@($RemoteAddress -split ',' | ForEach-Object {$_.Trim()} | Where-Object {$_})
 if($parts.Count -eq 0){return $false}
 foreach($p in $parts){
  if($p -match '^(?:127(?:\.\d{1,3}){3}(?:/\d{1,2})?|127\.0\.0\.0/8|127\.\d{1,3}\.\d{1,3}\.\d{1,3}-127\.\d{1,3}\.\d{1,3}\.\d{1,3}|::1(?:/128)?)$'){continue}
  return $false
 }
 return $true
}
function Get-FwOutboundBlockRules {
 try{
  $rules=@(Get-NetFirewallRule -Direction Outbound -Enabled True -Action Block -ErrorAction Stop)
  $hasSecFilter=$null -ne (Get-Command Get-NetFirewallSecurityFilter -ErrorAction SilentlyContinue)
  $curSid='';try{$curSid=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value}catch{}
  $out=@()
  foreach($r in $rules){
   if($r.PSObject.Properties['PackageFamilyName'] -and $r.PackageFamilyName){continue}
   $prog='';$proto='';$rport='';$pkg='';$svc='';$raddr='';$prof='';$localUser=''
   if($r.PSObject.Properties['Profile'] -and $r.Profile){$prof=[string]$r.Profile}
   if($r.PSObject.Properties['LocalUser'] -and $r.LocalUser){$localUser=[string]$r.LocalUser}
   elseif($hasSecFilter){try{$secf=Get-NetFirewallSecurityFilter -AssociatedNetFirewallRule $r -ErrorAction SilentlyContinue | Select-Object -First 1;if($secf -and $secf.PSObject.Properties['LocalUser']){$localUser=[string]$secf.LocalUser}}catch{}}
   if($localUser -and $localUser -ne 'Any' -and $localUser -ne '*'){
    # Rules scoped to a specific sandbox/local-user SID (e.g. O:LSD:(A;;CC;;;S-1-5-21-...)) only apply to that SID.
    if($curSid -and ($localUser -notmatch [regex]::Escape($curSid)) -and ($localUser -notmatch ';;;(WD|AU|BA|SY|BU)\b')){continue}
   }
   try{$af=Get-NetFirewallApplicationFilter -AssociatedNetFirewallRule $r -ErrorAction SilentlyContinue | Select-Object -First 1;if($af){$prog=[string]$af.Program;if($af.PSObject.Properties['Package']){$pkg=[string]$af.Package}}}catch{}
   if($pkg){continue}
   try{$pf=Get-NetFirewallPortFilter -AssociatedNetFirewallRule $r -ErrorAction SilentlyContinue | Select-Object -First 1;if($pf){$proto=[string]$pf.Protocol;$rport=(@($pf.RemotePort) -join ',')}}catch{}
   if($r.PSObject.Properties['Service'] -and $r.Service){$svc=[string]$r.Service}
   else{try{$sf=Get-NetFirewallServiceFilter -AssociatedNetFirewallRule $r -ErrorAction SilentlyContinue | Select-Object -First 1;if($sf -and $sf.PSObject.Properties['Service']){$svc=[string]$sf.Service}}catch{}}
   if($r.PSObject.Properties['RemoteAddress'] -and $r.RemoteAddress){$raddr=(@($r.RemoteAddress) -join ',')}
   else{try{$adf=Get-NetFirewallAddressFilter -AssociatedNetFirewallRule $r -ErrorAction SilentlyContinue | Select-Object -First 1;if($adf -and $adf.PSObject.Properties['RemoteAddress']){$raddr=(@($adf.RemoteAddress) -join ',')}}catch{}}
   if(Test-FwLoopbackOnlyAddress $raddr){continue}
   $out+=[pscustomobject]@{Name=[string]$r.Name;DisplayName=[string]$r.DisplayName;Group=[string]$r.Group;Program=$prog;Protocol=$proto;RemotePort=$rport;Service=$svc;RemoteAddress=$raddr;Profile=$prof}
  }
  return @($out)
 }catch{return @()}
}
function Get-FwAllAgdnsCompatRules {
 return @(Get-OwnFirewallRules 'CLAUDEDNS-Compat-')
}
$script:ClaudeExeCache=$null
# AI DNS also makes these rules through Windows' firewall interface, which gives them an id of its own: same names for both (FirewallNative.cs NameOf).
function Get-OwnRuleName([string]$Id,[string]$Text) {
 if($Id -like 'CLAUDEDNS-*'){return $Id}
 if($Text -notlike '*|EmbedCtxt=Claude DNS|*' -or $Text -notlike '*|Action=Block|*' -or $Text -notlike '*|Dir=Out|*'){return ''}
 $d=[regex]::Match($Text,'\|Name=([^|]*)').Groups[1].Value
 if($d -eq 'Claude DNS Leak-Shield (Direct Anthropic IPv4 Block)'){return 'CLAUDEDNS-LeakShield-DirectIPv4'}
 if($d -eq 'Claude DNS Leak-Shield (Direct Anthropic IPv6 Block)'){return 'CLAUDEDNS-LeakShield-DirectIPv6'}
 $kind=''
 if($d.StartsWith('Claude DNS Kill-Switch (')){$kind='CLAUDEDNS-KillSwitch-'}
 if($d.StartsWith('Claude DNS Leak-Shield QUIC UDP/443 (')){$kind='CLAUDEDNS-LeakShield-QUIC-'}
 if(!$kind){return ''}
 $app=[regex]::Match($Text,'\|App=([^|]*)').Groups[1].Value
 $sha=[Security.Cryptography.SHA256]::Create()
 try{return $kind+([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($app.ToLowerInvariant()))) -replace '-','').Substring(0,12)}finally{$sha.Dispose()}
}
function Get-OwnRuleId($Rule) {if($Rule.PSObject.Properties['Id']){return [string]$Rule.Id};return [string]$Rule.Name}
# This program's active firewall rules, read from the firewall's own store: milliseconds instead of seconds per Get-NetFirewallRule call.
function Get-OwnFirewallRules([string]$Prefix) {
 try{
  $key=[Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules')
  if(!$key){throw 'FIREWALL_STORE'}
  try{return @(foreach($id in $key.GetValueNames()){$v=[string]$key.GetValue($id);if(!$id.StartsWith('CLAUDEDNS-',[StringComparison]::OrdinalIgnoreCase) -and $v.IndexOf('|EmbedCtxt=Claude DNS|',[StringComparison]::OrdinalIgnoreCase) -lt 0){continue};$n=Get-OwnRuleName $id $v;if($n -like ($Prefix+'*')){[pscustomobject]@{Name=$n;Id=$id;DisplayName='';Active=($v -match '\|Active=TRUE\|');Text=$v}}})}finally{$key.Dispose()}
 }catch{
  try{return @(Get-NetFirewallRule -Group 'Claude DNS' -ErrorAction SilentlyContinue | Where-Object {$_.Name -like ($Prefix+'*')} | ForEach-Object {[pscustomobject]@{Name=$_.Name;DisplayName=$_.DisplayName;Active=($_.Enabled -eq 'True');Text=''}})}catch{return @()}
 }
}
# Block rules through Windows' own firewall interface: milliseconds each, while New-/Remove-NetFirewallRule take a second or more on a busy PC (switching the
# bridge ran out of time on them). The firewall's store must show the result; whatever it does not show goes through the commands as before.
# Only in a run the program itself started: a library or test run never reaches the real firewall this way.
$script:FwDirect=([bool]$EngineService -and !$LibraryOnly)
function Get-FwInterface {if(!$script:FwDirect){return $null};try{return ,(New-Object -ComObject 'HNetCfg.FwPolicy2').Rules}catch{return $null}}
function Add-OwnBlockRules($Specs) {
 # returns the refused ones: Name, Message
 $todo=@($Specs | Where-Object {$_});if($todo.Count -eq 0){return}
 foreach($old in @(Get-OwnFirewallRules 'CLAUDEDNS-')){if($old.Name -in @($todo | ForEach-Object {$_.Name})){try{Remove-NetFirewallRule -Name (Get-OwnRuleId $old) -ErrorAction SilentlyContinue}catch{}}}
 $rules=Get-FwInterface
 if($null -ne $rules){
  foreach($w in $todo){
   try{
    $r=New-Object -ComObject 'HNetCfg.FWRule'
    $r.Name=$w.Display;$r.Grouping='Claude DNS';$r.Direction=2;$r.Action=0;$r.Profiles=0x7FFFFFFF;$r.Protocol=$(if($w.Udp443){17}else{256})
    if($w.Program){$r.ApplicationName=$w.Program}
    if($w.Udp443){$r.RemotePorts='443'}
    if(@($w.Addresses).Count -gt 0){$r.RemoteAddresses=(@($w.Addresses) -join ',')}
    $r.Enabled=$true;$rules.Add($r)
   }catch{}
  }
  for($try=0;$try -lt 10;$try++){
   $on=@(Get-OwnFirewallRules 'CLAUDEDNS-' | Where-Object {$_.Active} | ForEach-Object {$_.Name})
   $todo=@($todo | Where-Object {$_.Name -notin $on});if($todo.Count -eq 0){return}
   Start-Sleep -Milliseconds 100
  }
 }
 foreach($w in $todo){
  $p=@{Name=$w.Name;DisplayName=$w.Display;Group='Claude DNS';Direction='Outbound';Action='Block';Enabled='True';Profile='Any';Protocol=$(if($w.Udp443){'UDP'}else{'Any'})}
  if($w.Program){$p.Program=$w.Program}
  if($w.Udp443){$p.RemotePort=443}
  if(@($w.Addresses).Count -gt 0){$p.RemoteAddress=@($w.Addresses)}
  try{New-NetFirewallRule @p -ErrorAction Stop | Out-Null}catch{[pscustomobject]@{Name=$w.Name;Message=$_.Exception.Message}}
 }
}
# Takes away every rule whose name starts with $Prefix; returns how many went.
function Remove-OwnBlockRules([string]$Prefix) {
 $left=@(Get-OwnFirewallRules $Prefix);$before=$left.Count;if($before -eq 0){return 0}
 $rules=Get-FwInterface
 if($null -ne $rules){
  for($round=0;$round -lt 3 -and $left.Count -gt 0;$round++){
   foreach($r in $left){$d=[regex]::Match([string]$r.Text,'\|Name=([^|]*)').Groups[1].Value;if($d.StartsWith('Claude DNS ')){try{$rules.Remove($d)}catch{}}}
   for($try=0;$try -lt 5;$try++){$left=@(Get-OwnFirewallRules $Prefix);if($left.Count -eq 0){break};Start-Sleep -Milliseconds 100}
  }
 }
 $kept=0
 foreach($r in $left){try{Remove-NetFirewallRule -Name (Get-OwnRuleId $r) -ErrorAction Stop}catch{$kept++}}
 return ($before-$kept)
}
function Get-ClaudeKillSwitchRules {
 return @(Get-OwnFirewallRules 'CLAUDEDNS-KillSwitch-')
}
function Remove-ClaudeKillSwitchRules {
 return (Remove-OwnBlockRules 'CLAUDEDNS-KillSwitch-')
}
function Get-ClaudeLeakShieldRules {
 return @(Get-OwnFirewallRules 'CLAUDEDNS-LeakShield-')
}
function Remove-ClaudeLeakShieldRules {
 return (Remove-OwnBlockRules 'CLAUDEDNS-LeakShield-')
}
function Discover-AdminClaudeExecutables([string[]]$HintPaths=@()) {
 if($script:ClaudeExeCache){return @($script:ClaudeExeCache)}   # one engine run asks for the lock and the leak-shield
 $set=New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
 foreach($p in @($HintPaths)){
  if(![string]::IsNullOrWhiteSpace($p) -and (Test-Path -LiteralPath $p)){try{[void]$set.Add([IO.Path]::GetFullPath($p))}catch{}}
 }
 # Elevated scan of MSIX / WindowsApps Claude Desktop packages
 try{
  $wa=Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'WindowsApps'
  if(Test-Path -LiteralPath $wa){
   foreach($dir in @(Get-ChildItem -LiteralPath $wa -Directory -Filter 'Claude_*' -ErrorAction SilentlyContinue)){
    foreach($cand in @((Join-Path $dir.FullName 'app\Claude.exe'),(Join-Path $dir.FullName 'Claude.exe'))){
     if(Test-Path -LiteralPath $cand){[void]$set.Add([IO.Path]::GetFullPath($cand))}
    }
   }
  }
 }catch{}
 # Every installed Claude binary of every user profile, running or not: Squirrel Desktop, bundled claude-code (all versions),
 # the CLI installs. A binary that is not running at lock time must still be blocked when it starts later.
 try{
  $profileRoots=@([Environment]::GetFolderPath('LocalApplicationData'))
  $usersDir=Join-Path $env:SystemDrive 'Users'
  if(Test-Path -LiteralPath $usersDir){foreach($u in @(Get-ChildItem -LiteralPath $usersDir -Directory -ErrorAction SilentlyContinue)){$profileRoots+=(Join-Path $u.FullName 'AppData\Local')}}
  foreach($la in @($profileRoots | Select-Object -Unique)){
   if(!(Test-Path -LiteralPath $la)){continue}
   $uhome=Split-Path (Split-Path $la -Parent) -Parent
   $cands=@((Join-Path $la 'AnthropicClaude\claude.exe'),(Join-Path $la 'Programs\claude-desktop\Claude.exe'),(Join-Path $la 'Programs\Claude\Claude.exe'),(Join-Path $la 'Programs\claude\claude.exe'),(Join-Path $uhome '.local\bin\claude.exe'),(Join-Path $uhome 'AppData\Roaming\npm\claude.exe'))
   foreach($c in $cands){if(Test-Path -LiteralPath $c){[void]$set.Add([IO.Path]::GetFullPath($c))}}
   foreach($root in @((Join-Path $la 'AnthropicClaude'),(Join-Path $la 'Claude-Data'))){
    if(!(Test-Path -LiteralPath $root)){continue}
    foreach($f in @(Get-ChildItem -LiteralPath $root -Recurse -Filter 'claude.exe' -File -ErrorAction SilentlyContinue | Select-Object -First 200)){[void]$set.Add($f.FullName)}
   }
  }
 }catch{}
 # Running Claude processes (catches MSIX, Squirrel, and bundled claude-code CLI)
 try{
  foreach($p in @(Get-Process -ErrorAction SilentlyContinue | Where-Object {$_.ProcessName -like '*claude*' -and $_.ProcessName -ne 'ClaudeDns'})){
   $pth='';try{$pth=[string]$p.Path}catch{}
   if(![string]::IsNullOrWhiteSpace($pth) -and (Test-Path -LiteralPath $pth)){[void]$set.Add([IO.Path]::GetFullPath($pth))}
  }
 }catch{}
 $script:ClaudeExeCache=@($set | Sort-Object)
 return @($script:ClaudeExeCache)
}
$script:AnthropicV4=@('160.79.104.0/23','35.190.46.17','34.54.194.141')
$script:AnthropicV6=@('2607:6bc0::/48','2600:1901:0:b25e::')
function Install-ClaudeLeakShieldRules([string[]]$Paths=@()) {
 # Always-on failsafe: blocks direct outbound traffic to Anthropic's real BYOIP/CDN ranges (IPv4 & IPv6, TCP & UDP)
 # so even if NRPT/DoH times out, falls back, or a browser/app caches a direct IP, zero packets can reach Anthropic from the real IP.
 # Also blocks UDP:443 (HTTP/3 QUIC) for all Claude executables since SNI proxies only forward TCP:443.
 $added=@()
 $v4Ranges=$script:AnthropicV4;$v6Ranges=$script:AnthropicV6
 # A correct rule that is already active stays: replacing it costs seconds and leaves a gap.
 $have=@{};foreach($r in @(Get-ClaudeLeakShieldRules)){if($r.Active){$have[$r.Name]=$r.Text}}
 $keep4=$have['CLAUDEDNS-LeakShield-DirectIPv4'];$keep6=$have['CLAUDEDNS-LeakShield-DirectIPv6']
 $ok4=$keep4 -and $keep4.Contains('160.79.104.0') -and $keep4.Contains('35.190.46.17') -and $keep4.Contains('34.54.194.141')
 $ok6=$keep6 -and $keep6.Contains('2607:6bc0:') -and $keep6.Contains('2600:1901:0:b25e:')
 $want=@()
 if(!$ok4){$want+=[pscustomobject]@{Name='CLAUDEDNS-LeakShield-DirectIPv4';Display='Claude DNS Leak-Shield (Direct Anthropic IPv4 Block)';Program='';Udp443=$false;Addresses=$v4Ranges}}
 if(!$ok6){$want+=[pscustomobject]@{Name='CLAUDEDNS-LeakShield-DirectIPv6';Display='Claude DNS Leak-Shield (Direct Anthropic IPv6 Block)';Program='';Udp443=$false;Addresses=$v6Ranges}}
 $refused=@(Add-OwnBlockRules $want | ForEach-Object {$_.Name})
 foreach($n in 'CLAUDEDNS-LeakShield-DirectIPv4','CLAUDEDNS-LeakShield-DirectIPv6'){if($n -notin $refused){$added+=$n}}
 # Closed on every adapter now: the narrower VPN rules are no longer needed.
 if((Test-ClaudeLeakShieldFull)){foreach($r in @(Get-ClaudeLeakShieldRules)){if($r.Name -like 'CLAUDEDNS-LeakShield-Vpn*'){Remove-NetFirewallRule -Name (Get-OwnRuleId $r) -ErrorAction SilentlyContinue}}}
 $resolved=@(Discover-AdminClaudeExecutables $Paths);$quic=@()
 $sha=[Security.Cryptography.SHA256]::Create()
 try{
  foreach($exe in $resolved){
   $hashBytes=$sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($exe.ToLowerInvariant()))
   $tag=([BitConverter]::ToString($hashBytes) -replace '-','').Substring(0,12)
   $ruleName='CLAUDEDNS-LeakShield-QUIC-'+$tag
   if($have.ContainsKey($ruleName)){$added+=$ruleName;continue}
   $quic+=[pscustomobject]@{Name=$ruleName;Display=('Claude DNS Leak-Shield QUIC UDP/443 ('+[IO.Path]::GetFileName($exe)+')');Program=$exe;Udp443=$true;Addresses=@()}
  }
  $refused=@(Add-OwnBlockRules $quic | ForEach-Object {$_.Name})
  foreach($q in $quic){if($q.Name -notin $refused){$added+=$q.Name}}
 }finally{$sha.Dispose()}
 return [pscustomobject]@{Rules=$added}
}
function Sync-ClaudeLeakShieldForActiveBridge {
 if($KillSwitch){
  $ksPaths=@($KillSwitchPaths -split '\|' | Where-Object {![string]::IsNullOrWhiteSpace($_)})
  [void](Install-ClaudeLeakShieldRules $ksPaths)
 }else{
  [void](Remove-ClaudeLeakShieldRules)
 }
}
# Direct traffic to Anthropic is closed on every adapter (both address families)?
function Test-ClaudeLeakShieldFull {
 $on=@(Get-ClaudeLeakShieldRules | Where-Object {$_.Active} | ForEach-Object {[string]$_.Name})
 return (($on -contains 'CLAUDEDNS-LeakShield-DirectIPv4') -and ($on -contains 'CLAUDEDNS-LeakShield-DirectIPv6'))
}
# The bridge works: the lock on Claude's programs may go, but only once direct traffic is really closed. If Windows refused that
# rule, the lock stays (the guard retries). Guard switched off: both go.
function Open-ClaudeBehindShield {
 Sync-ClaudeLeakShieldForActiveBridge
 if(!$KillSwitch -or (Test-ClaudeLeakShieldFull)){[void](Remove-ClaudeKillSwitchRules)}
}
# With a VPN from an allowed country: direct traffic stays closed on every adapter except the one Anthropic's traffic uses now,
# so a VPN that drops leaves nothing open. New rules go in before the old ones leave, so there is no open moment in between.
function Get-ClaudeVpnBlockAdapters {
 $via=@(Find-NetRoute -RemoteIPAddress '160.79.104.10' -ErrorAction Stop | Where-Object {$_.PSObject.Properties['InterfaceIndex']} | ForEach-Object {[int]$_.InterfaceIndex})[0]   # asks Windows only, sends nothing
 if(!$via){throw 'VPN_ROUTE_UNKNOWN'}
 $all=@(Get-NetAdapter -ErrorAction Stop)
 if(@($all | Where-Object {$_.ifIndex -eq $via -and $_.HardwareInterface}).Count -gt 0){throw 'VPN_NOT_IN_USE: direct traffic would leave through this PC''s own network adapter'}
 $rest=@($all | Where-Object {$_.ifIndex -ne $via} | ForEach-Object {[string]$_.Name} | Sort-Object)
 if($rest.Count -eq 0){throw 'NO_ADAPTERS'}
 return $rest
}
function Install-ClaudeVpnShieldRules {
 $rest=$null
 try{$rest=@(Get-ClaudeVpnBlockAdapters)}catch{$why=$_.Exception.Message;[void](Install-ClaudeLeakShieldRules @());throw $why}
 $sha=[Security.Cryptography.SHA256]::Create()
 try{$tag=([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($rest -join '|')))) -replace '-','').Substring(0,12)}finally{$sha.Dispose()}
 $alias=@($rest | ForEach-Object {[Management.Automation.WildcardPattern]::Escape($_)})
 $have=@(Get-ClaudeLeakShieldRules);$names=@()
 foreach($f in @(@('Vpn4',$script:AnthropicV4),@('Vpn6',$script:AnthropicV6))){
  $n='CLAUDEDNS-LeakShield-'+$f[0]+'-'+$tag;$names+=$n
  if(@($have | Where-Object {$_.Name -eq $n -and $_.Active}).Count -gt 0){continue}
  if(@($have | Where-Object {$_.Name -eq $n}).Count -gt 0){Remove-NetFirewallRule -Name $n -ErrorAction SilentlyContinue}
  New-NetFirewallRule -Name $n -DisplayName 'Claude DNS Leak-Shield (Anthropic only through the VPN)' -Group 'Claude DNS' -Direction Outbound -Action Block -Enabled True -Profile Any -Protocol Any -RemoteAddress $f[1] -InterfaceAlias $alias -ErrorAction Stop | Out-Null
 }
 foreach($r in $have){if($names -notcontains $r.Name -and $r.Name -notlike 'CLAUDEDNS-LeakShield-QUIC-*'){Remove-NetFirewallRule -Name (Get-OwnRuleId $r) -ErrorAction Stop}}
 return [pscustomobject]@{Rules=$names;Adapters=$rest}
}
function Get-ClaudeProcessIds {
 $ids=@()
 try{
  foreach($p in @(Get-Process -ErrorAction SilentlyContinue | Where-Object {$_.ProcessName -like '*claude*' -and $_.ProcessName -ne 'ClaudeDns'})){
   $pth='';try{$pth=[string]$p.Path}catch{}
   if(($p.ProcessName -ieq 'claude') -or ($pth -and ($pth -like '*\AnthropicClaude\*' -or $pth -like '*\claude-desktop\*' -or $pth -like '*\WindowsApps\Claude_*' -or ([IO.Path]::GetFileName($pth) -ieq 'claude.exe')))){$ids+=$p.Id}
  }
 }catch{}
 return @($ids)
}
# Claude keeps running; only its already-open connections are cut (new ones are stopped by the firewall rules).
# SetTcpEntry(DELETE_TCB) resets IPv4 TCP; IPv6 and UDP have no reset API, the rules stop their next packets.
function Reset-ClaudeConnections {
 try{
  $ids=@(Get-ClaudeProcessIds);if($ids.Count -eq 0){return 0}
  if(-not ('AgdnsTcpReset' -as [type])){
   Add-Type -TypeDefinition @'
using System;using System.Runtime.InteropServices;
public static class AgdnsTcpReset{
 [StructLayout(LayoutKind.Sequential)] public struct Row{public uint State;public uint LocalAddr;public uint LocalPort;public uint RemoteAddr;public uint RemotePort;}
 [DllImport("iphlpapi.dll")] static extern int SetTcpEntry(ref Row row);
 [DllImport("iphlpapi.dll")] static extern uint GetExtendedTcpTable(IntPtr table,ref int size,bool sort,int af,int cls,uint reserved);
 // Open IPv4 connections of these processes, this PC's own (127.*) left alone. Get-NetTCPConnection takes seconds for the same list.
 public static int Reset(int[] pids,bool count){
  int n=0,size=0;GetExtendedTcpTable(IntPtr.Zero,ref size,false,2,5,0);size+=4096;
  IntPtr mem=Marshal.AllocHGlobal(size);
  try{
   if(GetExtendedTcpTable(mem,ref size,false,2,5,0)!=0)return 0;
   int rows=Marshal.ReadInt32(mem);
   for(int i=0;i<rows;i++){
    IntPtr at=new IntPtr(mem.ToInt64()+4+i*24L);
    var r=(Row)Marshal.PtrToStructure(at,typeof(Row));
    if(r.State!=5||(r.RemoteAddr&0xFF)==127||Array.IndexOf(pids,Marshal.ReadInt32(at,20))<0)continue;
    if(count){n++;continue;}
    r.State=12;if(SetTcpEntry(ref r)==0)n++;
   }
  }finally{Marshal.FreeHGlobal(mem);}
  return n;
 }
}
'@ -ErrorAction Stop
  }
  return [AgdnsTcpReset]::Reset([int[]]$ids,$false)
 }catch{return 0}
}
function Install-ClaudeKillSwitchRules([string[]]$Paths=@()) {
 $resolved=@(Discover-AdminClaudeExecutables $Paths)
 $sha=[Security.Cryptography.SHA256]::Create()
 $added=@();$failed=@();$want=@();$have=@(Get-ClaudeKillSwitchRules | Where-Object {$_.Active} | ForEach-Object {[string]$_.Name})
 try{
  foreach($exe in $resolved){
   $hashBytes=$sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($exe.ToLowerInvariant()))
   $tag=([BitConverter]::ToString($hashBytes) -replace '-','').Substring(0,12)
   $ruleName='CLAUDEDNS-KillSwitch-'+$tag
   if($have -contains $ruleName){$added+=$ruleName;continue}
   $want+=[pscustomobject]@{Name=$ruleName;Display=('Claude DNS Kill-Switch ('+[IO.Path]::GetFileName($exe)+')');Program=$exe;Udp443=$false;Addresses=@()}
  }
  # One program Windows refuses must not leave the others open: try all, report afterwards.
  $refused=@(Add-OwnBlockRules $want)
  foreach($w in $want){$bad=@($refused | Where-Object {$_.Name -eq $w.Name});if($bad.Count){$failed+=([IO.Path]::GetFileName($w.Program)+': '+$bad[0].Message)}else{$added+=$w.Name}}
 }finally{$sha.Dispose()}
 $resetCount=Reset-ClaudeConnections
 if($failed.Count -gt 0){throw ('FIREWALL_RULE_REFUSED: '+($failed -join '; '))}
 return [pscustomobject]@{Closed=@();ConnectionsReset=$resetCount;Rules=$added}
}
# While Claude is locked, cover Claude executables installed or updated since (a new claude-code version) without touching existing rules.
# Not locked: nothing to do. Open connections are reset only when a rule was added.
function Update-ClaudeKillSwitchRules {
 $existing=@(Get-ClaudeKillSwitchRules | Where-Object {$_.Active} | ForEach-Object {[string]$_.Name})
 if($existing.Count -eq 0){return [pscustomobject]@{Locked=$false;Added=@();ConnectionsReset=0}}
 $sha=[Security.Cryptography.SHA256]::Create();$added=@()
 try{
  foreach($exe in @(Discover-AdminClaudeExecutables @())){
   $tag=([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($exe.ToLowerInvariant()))) -replace '-','').Substring(0,12)
   $ruleName='CLAUDEDNS-KillSwitch-'+$tag
   if($existing -contains $ruleName){continue}
   try{Remove-NetFirewallRule -Name $ruleName -ErrorAction SilentlyContinue}catch{}
   New-NetFirewallRule -Name $ruleName -DisplayName ('Claude DNS Kill-Switch ('+[IO.Path]::GetFileName($exe)+')') -Group 'Claude DNS' -Direction Outbound -Action Block -Enabled True -Profile Any -Program $exe -Protocol Any -ErrorAction Stop | Out-Null
   $added+=$ruleName
  }
 }finally{$sha.Dispose()}
 $reset=0;if($added.Count -gt 0){$reset=Reset-ClaudeConnections}
 return [pscustomobject]@{Locked=$true;Added=$added;ConnectionsReset=$reset}
}
function New-FwAllowRule([string]$Name,[string]$DisplayName,[string]$Program,[string]$Protocol='Any',[string[]]$RemoteAddress=@(),[string]$RemotePort='',[string]$Service='') {
 $params=@{Name=$Name;DisplayName=$DisplayName;Group='Claude DNS';Direction='Outbound';Action='Allow';Enabled='True';Profile='Any';Protocol=$Protocol;ErrorAction='Stop'}
 if($Program){$params['Program']=$Program}
 if($Service){$params['Service']=$Service}
 if(@($RemoteAddress).Count -gt 0){$params['RemoteAddress']=@($RemoteAddress)}
 if($RemotePort){$params['RemotePort']=$RemotePort}
 New-NetFirewallRule @params | Out-Null
}
function Enable-FwBlockRule([string]$Name) { Enable-NetFirewallRule -Name $Name -ErrorAction SilentlyContinue | Out-Null }
function Remove-FwCompatRule([string]$Name) { Remove-NetFirewallRule -Name $Name -ErrorAction SilentlyContinue | Out-Null }
function Apply-State($selected,$net,[bool]$Unencrypted,$InitialLease=$null) {
 $doh=@(if(!$Unencrypted){Get-Doh})
 $preRules=@(Get-Rules);$preEffective=@(Get-Effective)
 $analysis=Analyze-DnsRules $preRules $preEffective $null $script:Targets $selected $doh (!$Unencrypted) $script:Template
 if($analysis.HasBlockingConflict){throw $(if($analysis.ConflictCode){$analysis.ConflictCode}else{'OWNED_RULE_CHANGED'})}
 $narrowerNs=@($analysis.NarrowerForeign | ForEach-Object {[string]$_.Namespace} | Sort-Object -Unique)
 $verifyHosts=@(Get-UnshadowedProbeHosts $analysis.ApplicableTargets $analysis.SkippedTargets $narrowerNs)
 $applyOverrides=@(Expand-Overrides $selected)
 $ownDns=@(Get-OwnDnsOverrides $applyOverrides $selected)
 $verifyHosts=@($verifyHosts | Where-Object {!(Test-HostOverridden $ownDns $_)})
 if($verifyHosts.Count -eq 0 -and $applyOverrides.Count -gt 0){$verifyHosts=@()}elseif($verifyHosts.Count -eq 0){throw $(if($analysis.ConflictCode){$analysis.ConflictCode}else{'NRPT_CONFLICT'})}
 if(!$Unencrypted -and (Test-DohRegistrationConflict $selected @())){throw 'DOH_REGISTRATION_CONFLICT'}
 $preCb=Read-ConflictBackup
 $hadAltHosts=($preCb -and $preCb.PSObject.Properties['AltHosts'] -and $preCb.AltHosts -and [bool]$preCb.AltHosts.Active)
 $cleanedStale=@(Remove-StaleAgdnsRules $analysis.StaleAgdns)
 Initialize-StateDirectory
 $owner=[guid]::NewGuid().ToString('N')
 $s=[pscustomobject]@{Schema=2;LeaseVersion=1;LeaseManaged=($null -ne $InitialLease);Leases=@(if($InitialLease){$InitialLease});Owner=$owner;Phase='Applying';ProfileName=$script:ProfileName;Template=$script:Template;Protocol=$(if($Unencrypted){'Plain DNS'}else{'DoH'});Targets=$script:Targets;Servers=$selected;Overrides=@($applyOverrides);Rules=@(foreach($t in $script:Targets){[pscustomobject]@{Namespace=$t;Name=$null;Fingerprint=$null}});Doh=@(if(!$Unencrypted){foreach($ip in $selected){$new=(@($doh | Where-Object {$_.ServerAddress -eq $ip}).Count -eq 0);[pscustomobject]@{Server=$ip;Template=$script:Template;Created=$new;Ownership=$(if($new){'Planned'}else{'Shared'})}}});UpdatedUtc=''}
 Save-State $s
 try {
  Invoke-EngineCheckpoint 'ApplyingJournal'
  foreach($d in @($s.Doh | Where-Object {$_.Created})) {
   $d.Ownership='Pending';Save-State $s;Invoke-EngineCheckpoint 'PendingDohJournal'
   Add-DnsClientDohServerAddress -ServerAddress $d.Server -DohTemplate $d.Template -AllowFallbackToUdp $false -AutoUpgrade $true -ErrorAction Stop | Out-Null
   Invoke-EngineCheckpoint 'AfterAddDoh'
   $check=@(Get-Doh | Where-Object {$_.ServerAddress -eq $d.Server});if($check.Count -ne 1 -or $check[0].DohTemplate -ne $d.Template -or !$check[0].AutoUpgrade -or $check[0].AllowFallbackToUdp){throw 'DOH_ADD_VERIFICATION_FAILED'}
   $d.Ownership='Owned';Save-State $s;Invoke-EngineCheckpoint 'OwnedDohJournal'
  }
  $adoptedServers=@{};$appliedTargets=@()
  foreach($intent in $s.Rules) {
   if($intent.Namespace -in @($analysis.SkippedTargets)){
    $cHit=@($analysis.Conflicts | Where-Object {$_.PSObject.Properties['Targets'] -and $intent.Namespace -in @($_.Targets)} | Select-Object -First 1)
    $hHit=@($analysis.HostsConflicts | Where-Object {$_.PSObject.Properties['Target'] -and $intent.Namespace -in ($_.Target -split ',')} | Select-Object -First 1)
    $cKind=if($cHit.Count -eq 1 -and $cHit[0].Kind){[string]$cHit[0].Kind}elseif($hHit.Count -eq 1){'Hosts'}else{'SameNamespace'}
    $intent | Add-Member -NotePropertyName SkippedConflict -NotePropertyValue $cKind -Force
    Save-State $s;Invoke-EngineCheckpoint 'OwnedRuleJournal'
    continue
   }
   $compat=@($analysis.CompatibleForeign | Where-Object {$_.Target -eq $intent.Namespace} | Select-Object -First 1)
   if($compat.Count -eq 1){
    $intent | Add-Member -NotePropertyName AdoptedForeign -NotePropertyValue ([string]$compat[0].Rule.Name) -Force
    $adoptedServers[[string]$intent.Namespace]=@($compat[0].NameServers)
    $appliedTargets+=[string]$intent.Namespace
    Save-State $s;Invoke-EngineCheckpoint 'OwnedRuleJournal'
    continue
   }
   Invoke-EngineCheckpoint 'BeforeAddRule'
   $r=Add-DnsClientNrptRule -Namespace $intent.Namespace -NameServers (Get-NsServers $s ([string]$intent.Namespace)) -NameEncoding Disable -DAProxyType '' -DAIPsecEncryptionType '' -DnsSecIPsecEncryptionType '' -DAEnable:$false -DAIPsecRequired:$false -DnsSecEnable:$false -DnsSecValidationRequired:$false -DnsSecIPsecRequired:$false -DisplayName ('ClaudeDns '+$owner) -Comment ('ClaudeDns:'+$owner) -PassThru -ErrorAction Stop
   Invoke-EngineCheckpoint 'AfterAddRule'
   $intent.Name=[string]$r.Name;$intent.Fingerprint=Rule-Fingerprint $r
   $nf=@($analysis.NarrowerForeign | Where-Object {$_.Target -eq $intent.Namespace} | ForEach-Object {[string]$_.Namespace} | Sort-Object -Unique)
   if($nf.Count -gt 0){$intent | Add-Member -NotePropertyName NarrowerForeign -NotePropertyValue @($nf) -Force}
   $appliedTargets+=[string]$intent.Namespace
   Save-State $s;Invoke-EngineCheckpoint 'OwnedRuleJournal'
   Assert-OwnedRule $r $s $intent.Namespace
  }
  Invoke-EngineCheckpoint 'BeforeEffectiveVerification'
  $effective=@(Get-Effective)
  foreach($t in $appliedTargets){
   $allowedSet=if($adoptedServers.ContainsKey($t)){@($adoptedServers[$t])}else{@($s.Servers)}
   $match=@($effective | Where-Object {Same-NamespaceSet $_.Namespace @($t)} | Where-Object {
    $es=@(Split-Servers $_.NameServers)
    (Same-Set $es (Get-NsServers $s $t)) -or ($adoptedServers.ContainsKey($t) -and $es.Count -ge 1 -and @($es | Where-Object {$_ -notin $s.Servers}).Count -eq 0)
   })
   if($match.Count -ne 1){throw 'NRPT_NOT_EFFECTIVE'}
  }
  # Answers cached before the new policy would make the check below test the old resolver path: flush once, right after the policy is in place.
  $cacheFlushed=Clear-DnsResolverCache
  # Resolve through Windows APIs, never an explicit -Server query as NRPT proof.
  Reset-SystemAnswers
  $answerEntries=@(foreach($t in $verifyHosts){[pscustomobject]@{Host=$t;A=@(Get-SystemAnswers $t)}})
  $failedEntries=@(Get-FailedSystemHosts $answerEntries $net $s.Servers $Unencrypted)
  if($failedEntries.Count -gt 0){
   $vpn=@(Get-ActiveVpnAdapters)
   $failedHostList=(@($failedEntries | ForEach-Object {$_.Host})) -join ', '
   if(Test-VpnDnsInterception $failedEntries $vpn){throw ('VPN_DNS_BLOCKED: unexpected private DNS answers with an active VPN for '+$failedHostList)}
   throw ('NRPT_NOT_EFFECTIVE: Windows answers missing or differ for '+$failedHostList)
  }
  $foreignHealth=@(Get-ForeignTargetHealth (@($analysis.SkippedTargets)+@($narrowerNs)))
  # Clear any prior Alternative Hosts block only after NRPT + Windows resolver verification has passed,
  # so a failed NRPT apply rollback never destroys a previously working AltHosts fallback.
  if($hadAltHosts){$null=Clear-AgdnsAltHostsBlock}
  $s.Phase='Active';Save-State $s;Invoke-EngineCheckpoint 'ActiveJournal'
  # One snapshot answers the readback and the revision the caller compares (S3-A): Get-Status followed by a second
  # Get-AssistedContext read the same three CIM/DnsClient observations twice, which is where the seconds went.
  $status=$null;$context=$null
  try{$assisted=Get-AssistedContext;$status=$assisted.Status;$context=$assisted.Revision}catch{}
  # The revision stays best effort: an unreadable context only makes the caller run its full diagnose, never a rollback.
  if(!$status){$status=Get-Status}
  if(!$status.Active -or $status.State -notin @('DNS active','Partial active')){throw 'APPLY_READBACK_FAILED: effective configuration changed before completion'}
  Open-ClaudeBehindShield
  $status | Add-Member -NotePropertyName KillSwitchActive -NotePropertyValue (@(Get-ClaudeKillSwitchRules | Where-Object {$_.Active}).Count -gt 0) -Force
  $status | Add-Member -NotePropertyName LeakShieldActive -NotePropertyValue (@(Get-ClaudeLeakShieldRules).Count -gt 0) -Force
  $status | Add-Member -NotePropertyName DnsCacheFlushed -NotePropertyValue $cacheFlushed -Force
  $status | Add-Member -NotePropertyName ContextRevision -NotePropertyValue $context -Force
  $status | Add-Member -NotePropertyName StaleRulesCleaned -NotePropertyValue @($cleanedStale) -Force
  $status | Add-Member -NotePropertyName ForeignHealth -NotePropertyValue @($foreignHealth) -Force
  return $status
 }catch {
  $failure=$_.Exception.Message
  try {$rollback=Restore-State $s -InvalidateRollbackCache}catch{$s.Phase='Failed';try{Save-State $s}catch{};throw ('FAILED_RESTORABLE: '+$failure+'; restore: '+$_.Exception.Message)}
  if($rollback.PSObject.Properties['DnsCacheFlushed'] -and !$rollback.DnsCacheFlushed){$failure+='; DNS cache invalidation could not be confirmed'}
  throw ('APPLY_FAILED_ROLLED_BACK: '+$failure)
 }
}
function Restore-PreviousProfile($Prev,[string]$NewFailure) {
 # Compensation, not an atomic transaction: the old bridge was removed and the new one did not come up, so put the old profile back from the journal copy.
 $prevName=$(if($Prev.ProfileName){$Prev.ProfileName}else{$Prev.Template})
 $left=Read-State
 if($left -and $left.Phase -notin @('Restored')){throw ('RECOVERY_REQUIRED: switching to the new profile failed ('+$NewFailure+') and its cleanup is incomplete, so the previous profile '+$prevName+' was not re-applied. Run Restore.')}
 $saved=[pscustomobject]@{Servers=$script:Servers;Template=$script:Template;ProfileName=$script:ProfileName;Targets=@($script:Targets)}
 if($Prev.PSObject.Properties['Targets'] -and @($Prev.Targets).Count -gt 0){$script:Targets=@($Prev.Targets)}
 $plain=($Prev.Protocol -eq 'Plain DNS')
 $script:Servers=@($Prev.Servers);$script:Template=$(if($Prev.Template){$Prev.Template}elseif(!$plain){$defaultTemplate}else{''});$script:ProfileName=$Prev.ProfileName
 try {
  $prevNet=Get-Network $plain
  $prevSelected=@($prevNet.Candidates | Where-Object {if($plain){$_.PlainValidated}else{$_.DohValidated}} | Select-Object -ExpandProperty Server)
  if($prevSelected.Count -lt 1){throw 'DOH_NO_VALIDATED_ENDPOINT: the previous provider no longer passes preflight'}
  Apply-State $prevSelected $prevNet $plain | Out-Null
 }catch{
  $script:Servers=$saved.Servers;$script:Template=$saved.Template;$script:ProfileName=$saved.ProfileName;$script:Targets=$saved.Targets
  try{Clear-DnsClientCache -ErrorAction SilentlyContinue}catch{}
  throw ('RECOVERY_REQUIRED: the new profile was not applied ('+$NewFailure+') and the previous profile '+$prevName+' could not be restored ('+$_.Exception.Message+'). The bridge is not active.')
 }
 $script:Servers=$saved.Servers;$script:Template=$saved.Template;$script:ProfileName=$saved.ProfileName;$script:Targets=$saved.Targets
 throw ('PROFILE_SWITCH_FAILED_PREVIOUS_RESTORED: the new profile was not applied ('+$NewFailure+'); the previous profile '+$prevName+' is active again.')
}
function Test-TargetTlsOnlyFailure($Net) {
 if($null -eq $Net){return $false}
 $cands=@($Net.Candidates)
 if($cands.Count -eq 0){return $false}
 $anyTlsFail=$false
 foreach($c in $cands){
  if($null -eq $c){continue}
  $dohOk=$false
  if($c -is [System.Collections.IDictionary]){if($c.Contains('DohValidated')){$dohOk=[bool]$c['DohValidated']}}
  elseif($null -ne $c.PSObject.Properties['DohValidated']){$dohOk=[bool]$c.DohValidated}
  if($dohOk){return $false}
  if($c -is [System.Collections.IDictionary]){
   if($c.Contains('TargetTlsFailed') -and [bool]$c['TargetTlsFailed']){$anyTlsFail=$true;continue}
   if($c.Contains('TargetTls') -and $c['TargetTls'] -is [System.Collections.IDictionary]){
    $vals=@($c['TargetTls'].Values)
    if($vals.Count -gt 0 -and @($vals | Where-Object {$_ -notlike 'TLS_OK*' -and $_ -notlike 'Not tested:*' -and $_ -notlike 'DNS_*'}).Count -gt 0 -and @($vals | Where-Object {$_ -like 'Not tested:*' -or $_ -like 'DNS_*'}).Count -eq 0){$anyTlsFail=$true}
   }
  }else{
   if($null -ne $c.PSObject.Properties['TargetTlsFailed'] -and [bool]$c.TargetTlsFailed){$anyTlsFail=$true;continue}
   if($null -ne $c.PSObject.Properties['TargetTls'] -and $c.TargetTls){
    $vals=@($c.TargetTls.PSObject.Properties | ForEach-Object {$_.Value})
    if($vals.Count -gt 0 -and @($vals | Where-Object {$_ -notlike 'TLS_OK*' -and $_ -notlike 'Not tested:*' -and $_ -notlike 'DNS_*'}).Count -gt 0 -and @($vals | Where-Object {$_ -like 'Not tested:*' -or $_ -like 'DNS_*'}).Count -eq 0){$anyTlsFail=$true}
   }
  }
 }
 return $anyTlsFail
}
function Enable-State([bool]$Trust,[bool]$Unencrypted) {
 if(!$Trust){throw 'TRUST_DECISION_REQUIRED: the selected DNS provider can send HTTPS through a third-party SNI proxy'}
 if(!$Unencrypted){Assert-DohTemplate $script:Template}
 Assert-Capabilities (!$Unencrypted)
 $s=Read-State
 if($s -and $s.LeaseManaged -and $s.Phase -ne 'Restored'){throw 'LEASE_CONFIGURATION_CONFLICT: release or recover durable leases before Native Assisted mutation'}
 # A bridge that a newer program wrote is only restored here, never changed: this engine may not know what that version recorded.
 if($s -and $s.Phase -ne 'Restored' -and (Test-NewerWriter $s)){throw ('JOURNAL_FROM_NEWER_VERSION: the bridge was written by version '+$s.WriterVersion+'; disconnect it there or restore it here')}
 if($s -and $s.Phase -notin @('Active','Restored')){throw 'RECOVERY_REQUIRED: Restore unfinished journal first'}
 if($s -and $s.Phase -eq 'Active' -and !(Same-NamespaceSet $s.Targets $script:Targets) -and !(Test-KnownScope $s.Targets)){throw 'RESTORE_BEFORE_SCOPE_UPGRADE'}
 # An identical request is a configuration read-back, not another network measurement. Explicit Repair still revalidates the provider.
 if($s -and $s.Phase -eq 'Active' -and !$script:Repair -and (Same-Set $s.Servers $script:Servers) -and (Same-Overrides (Get-StateOverrides $s) (Expand-Overrides $script:Servers)) -and (Same-NamespaceSet $s.Targets $script:Targets) -and $s.Template -eq $script:Template -and $s.Protocol -eq $(if($Unencrypted){'Plain DNS'}else{'DoH'})){
  # One snapshot serves the revision check and the readback (S3-A): the same three observations answered both, and
  # paying for them twice is where the seconds of a repeated "connect" went.
  $assisted=Get-AssistedActionContext
  $status=if($assisted){$assisted.Status}else{Get-Status}
  if($status.Active -and ($status.State -eq 'DNS active' -or ($status.State -eq 'Partial active' -and !$status.UpgradeAvailable))){Open-ClaudeBehindShield;$status | Add-Member -NotePropertyName LeakShieldActive -NotePropertyValue (@(Get-ClaudeLeakShieldRules).Count -gt 0) -Force;return $status}
  if(!$status.UpgradeAvailable){throw $status.Code}
 }
 $net=Get-Network $Unencrypted
 $selected=@($net.Candidates | Where-Object {if($Unencrypted){$_.PlainValidated}else{$_.DohValidated}} | Select-Object -ExpandProperty Server)
 if($selected.Count -lt 1){
  if($Unencrypted){throw 'DNS_TIMEOUT_OR_UNREACHABLE_OR_TLS_FAILURE'}
  if(Test-TargetTlsOnlyFailure $net){throw 'TARGET_TLS_FAILURE: DoH resolved the target domains, but port 443 TLS validation failed'}
  throw 'DOH_NO_VALIDATED_ENDPOINT: plaintext fallback disabled'
 }
 if($script:ExpectedRevision -and !(Same-Set $selected $script:Servers)){throw 'ASSISTED_PROVIDER_CHANGED: reprepare the exact validated address set'}
 Assert-AssistedContext;Assert-AssistedRoute $net
 $prev=$null
 if($s -and $s.Phase -eq 'Active'){
  $protoReq = if($Unencrypted){'Plain DNS'}else{'DoH'}
  $stateTmpl = if($s.PSObject.Properties['Template']){$s.Template}else{''}
  $sameServers = Same-Set $s.Servers $selected
  $sameTmpl = (!$stateTmpl -or $stateTmpl -eq $script:Template)
  $sameProto = ($s.Protocol -eq $protoReq)
  $sameScope = (Same-NamespaceSet $s.Targets $script:Targets)
  $sameOverrides = (Same-Overrides (Get-StateOverrides $s) (Expand-Overrides $selected))
  if($sameServers -and $sameTmpl -and $sameProto -and $sameScope -and $sameOverrides){
   $upgradeNeeded=$false
   try {
    $adoptedInActive=@()
    $skippedInActive=@()
    $activeRules=@(Get-Rules)
    $activeDoh=@(if($s.Protocol -eq 'DoH'){Get-Doh}else{@()})
    $activeEffective=@(Get-Effective)
    foreach($intent in $s.Rules){
     if($intent.PSObject.Properties['SkippedConflict'] -and $intent.SkippedConflict){
      $skippedInActive+=[string]$intent.Namespace
      continue
     }
     if($intent.PSObject.Properties['AdoptedForeign'] -and $intent.AdoptedForeign){
      $fMatch=@($activeRules | Where-Object {$_.Name -eq $intent.AdoptedForeign -and (Same-NamespaceSet $_.Namespace @($intent.Namespace))})
      if($fMatch.Count -ne 1 -or !(Test-ForeignRuleCompatible $fMatch[0] $s.Servers $activeDoh ($s.Protocol -eq 'DoH') $s.Template)){throw 'NRPT_CONFLICT'}
      $adoptedInActive+=[string]$intent.Namespace
      continue
     }
     $r=@($activeRules | Where-Object {$_.Name -eq $intent.Name});if($r.Count -ne 1){throw 'RECOVERY_REQUIRED'};Assert-OwnedRule $r[0] $s $intent.Namespace
    }
    if($s.Protocol -eq 'DoH'){foreach($d in $s.Doh){$current=@($activeDoh | Where-Object {$_.ServerAddress -eq $d.Server});if($current.Count -ne 1 -or $current[0].DohTemplate -ne $d.Template -or !$current[0].AutoUpgrade -or $current[0].AllowFallbackToUdp){throw 'DOH_REGISTRATION_CONFLICT'}}}
    $appliedInActive=@($s.Targets | Where-Object {$_ -notin $skippedInActive})
    foreach($t in $appliedInActive){$p=@($activeEffective | Where-Object {Same-NamespaceSet $_.Namespace @($t)} | Where-Object {$es=@(Split-Servers $_.NameServers);(Same-Set $es (Get-NsServers $s $t)) -or ($t -in $adoptedInActive -and $es.Count -ge 1 -and @($es | Where-Object {$_ -notin $s.Servers}).Count -eq 0)});if($p.Count -ne 1){throw 'NRPT_NOT_EFFECTIVE'}}
    $status=Get-StatusFromObservation $s $activeRules $activeEffective $activeDoh ($s.Protocol -eq 'DoH')
    if($status.Active -and ($status.State -eq 'DNS active' -or ($status.State -eq 'Partial active' -and !$status.UpgradeAvailable))){Open-ClaudeBehindShield;$status | Add-Member -NotePropertyName LeakShieldActive -NotePropertyValue (@(Get-ClaudeLeakShieldRules).Count -gt 0) -Force;return $status}
    if($status.UpgradeAvailable){$upgradeNeeded=$true}else{throw $status.Code}
   }catch{
    # Without -Repair a bridge that no longer verifies is reported as it is. With it, fall through to the compensated switch below (same refusals, same fallback to the previous profile).
    if(!$script:Repair -and !$upgradeNeeded){throw}
   }
  }
  # Switching profiles: everything that can be refused is checked while the working bridge is still in place.
  Assert-RestorableJournal $s
  $switchDoh=@(if(!$Unencrypted){Get-Doh});$conflictCode=''
  if(Test-ForeignConflict $s $selected $switchDoh (!$Unencrypted) $script:Template ([ref]$conflictCode)){throw $conflictCode}
  $newTargetAnalysis=Analyze-DnsRules @(Get-Rules) @(Get-Effective) $s $script:Targets $selected $switchDoh (!$Unencrypted) $script:Template
  if($newTargetAnalysis.HasBlockingConflict){throw $(if($newTargetAnalysis.ConflictCode){$newTargetAnalysis.ConflictCode}else{'NRPT_CONFLICT'})}
  if(!$Unencrypted -and (Test-DohRegistrationConflict $selected @($s.Doh | Where-Object {$_.Created -and $_.Ownership -eq 'Owned'} | ForEach-Object {$_.Server}))){throw 'DOH_REGISTRATION_CONFLICT'}
  $prev=[pscustomobject]@{Targets=@($s.Targets);Servers=@($s.Servers);Template=$stateTmpl;ProfileName=$(if($s.PSObject.Properties['ProfileName']){$s.ProfileName}else{''});Protocol=$s.Protocol}
  # Ensure direct-IP Leak-Shield is armed BEFORE tearing down the old NRPT rules so switching profiles has zero leak window.
  if($KillSwitch){Sync-ClaudeLeakShieldForActiveBridge}
  Restore-State $s | Out-Null
  $s=Read-State
 }
 if($s -and $s.Phase -ne 'Restored'){throw 'RECOVERY_REQUIRED: Restore unfinished journal first'}
 if(!$prev){return (Apply-State $selected $net $Unencrypted)}
 try{return (Apply-State $selected $net $Unencrypted)}catch{Restore-PreviousProfile $prev $_.Exception.Message}
}
function Invoke-ResolveConflicts {
 Assert-AssistedContext
 Initialize-StateDirectory
 $hostsFile=Get-HostsFilePath
 $cb=Read-ConflictBackup
 if($null -eq $cb){$cb=New-EmptyConflictBackup}
 $policy=if($PermanentCleanup){'PermanentCleanup'}else{'RestoreOnDisconnect'}
 $anyExplicit=$ResolveStale -or $ResolveNrpt -or $ResolveHosts -or $ResolveDoh -or $ResolveFirewall -or $AltHosts
 $doStale=$ResolveStale -or !$anyExplicit
 $s=Read-State
 $selectedServers=@($script:Servers)
 if($s -and $s.Phase -eq 'Active' -and @($s.Servers).Count -gt 0){$selectedServers=@($s.Servers)}
 $dohSupported=Test-DohCmdletsAvailable
 $dohNow=@(if($dohSupported){try{Get-Doh}catch{@()}}else{@()})
 $preRules=@(Get-Rules);$preEffective=@(Get-Effective)
 $analysis=Analyze-DnsRules $preRules $preEffective $s $script:Targets $selectedServers $dohNow $dohSupported $script:Template

 $resolvedStale=@();$resolvedNrpt=@();$resolvedHosts=0;$resolvedDoh=@();$resolvedFwAllow=@();$disabledFwBlock=@();$gpoRemaining=$false;$altApplied=@();$altSkipped=@()

 if($ResolveFirewall){
  $dohPort=443
  $uPort=$null
  if($script:Template -and [uri]::TryCreate($script:Template,[UriKind]::Absolute,[ref]$uPort) -and $uPort.Port -gt 0){$dohPort=$uPort.Port}
  $profiles=@(Get-FwProfiles)
  $enabledProfileNames=@($profiles | Where-Object {$_.Enabled} | ForEach-Object {[string]$_.Name})
  $needCompatAllow=@($profiles | Where-Object {$_.Enabled -and $_.DefaultOutboundAction -eq 'Block'}).Count -gt 0
  $blockRules=@(Get-FwOutboundBlockRules)
  $exeLow=([string]$script:Exe).ToLowerInvariant()
  $dnscachePath=(Join-Path ([Environment]::SystemDirectory) 'svchost.exe').ToLowerInvariant()
  foreach($br in $blockRules){
   $brProf=if($br.PSObject.Properties['Profile'] -and $br.Profile){[string]$br.Profile}else{''}
   if($brProf -and $brProf -ne 'Any' -and $brProf -ne '*' -and $enabledProfileNames.Count -gt 0){
    $brProfParts=@($brProf -split ',' | ForEach-Object {$_.Trim()} | Where-Object {$_})
    if($brProfParts.Count -gt 0 -and @($brProfParts | Where-Object {$_ -in $enabledProfileNames}).Count -eq 0){continue}
   }
   $rawProg=if($br.Program){[string]$br.Program}else{''}
   $expProg=if($rawProg -and $rawProg -ne 'Any'){try{[Environment]::ExpandEnvironmentVariables($rawProg)}catch{$rawProg}}else{$rawProg}
   $pLow=$expProg.ToLowerInvariant()
   $rp=if($br.RemotePort){[string]$br.RemotePort}else{''}
   $proto=if($br.PSObject.Properties['Protocol'] -and $br.Protocol){[string]$br.Protocol}else{'Any'}
   $tcpProto=(!$proto -or $proto -ieq 'Any' -or $proto -ieq 'TCP' -or $proto -eq '6')
   $dns53Proto=(!$proto -or $proto -ieq 'Any' -or $proto -ieq 'UDP' -or $proto -ieq 'TCP' -or $proto -eq '17' -or $proto -eq '6')
   $svc=if($br.PSObject.Properties['Service'] -and $br.Service){[string]$br.Service}else{''}
   $raddr=if($br.PSObject.Properties['RemoteAddress'] -and $br.RemoteAddress){[string]$br.RemoteAddress}else{''}
   $addrMatches=Test-FwRemoteAddressMatches $raddr $selectedServers
   $httpsPortMatches=$tcpProto -and ((Test-FwPortMatches $rp $dohPort) -or ($dohPort -ne 443 -and (Test-FwPortMatches $rp 443)))
   $plainPortMatches=$Plain -and $dns53Proto -and (Test-FwPortMatches $rp 53)
   $portMatches=$httpsPortMatches -or $plainPortMatches
   $svcIsDnscache=(!$svc -or $svc -eq 'Any' -or $svc -eq '*' -or $svc -ieq 'Dnscache')
   $matchDnscache=($pLow -eq $dnscachePath -or $pLow -like '*\svchost.exe') -and $svcIsDnscache -and $portMatches -and $addrMatches
   $matchExe=(($pLow -eq $exeLow) -or ($pLow -like '*claude*')) -and $portMatches -and $addrMatches
   $matchGlobalPort=(!$pLow -or $pLow -eq 'any') -and $portMatches -and $addrMatches
   if($matchExe -or $matchDnscache -or $matchGlobalPort){
    throw 'FIREWALL_BLOCKED: an explicit outbound block is enforced by Windows Firewall'
   }
  }
 }

 if($doStale -and @($analysis.StaleAgdns).Count -gt 0){
  $resolvedStale=@(Remove-StaleAgdnsRules $analysis.StaleAgdns)
 }

 if($ResolveNrpt){
  foreach($c in @($analysis.Conflicts)){
   if($c.Kind -eq 'GpoPolicy'){$gpoRemaining=$true;continue}
   if($c.Kind -eq 'OwnedRuleDrifted'){continue}
   $r=$c.Rule
   if($null -eq $r -or !$r.PSObject.Properties['Name'] -or ![string]$r.Name){continue}
   $allNs=@($r.Namespace | Where-Object {$_})
   # PartialStrip keeps disjoint AND non-blocking ForeignBroader namespaces intact.
   $remaining=@($allNs | Where-Object {$ns=$_;@($script:Targets | Where-Object {(Get-NamespaceRelation $ns $_) -notin @('Disjoint','ForeignBroader')}).Count -eq 0})
   $snap=[pscustomobject]@{
    RestorePolicy=$policy;Name=[string]$r.Name;Namespace=@($allNs);NameServers=@(Split-Servers $r.NameServers);
    DisplayName=$(if($r.PSObject.Properties['DisplayName']){[string]$r.DisplayName}else{''});
    Comment=$(if($r.PSObject.Properties['Comment']){[string]$r.Comment}else{''});
    NameEncoding=$(if($r.PSObject.Properties['NameEncoding'] -and $r.NameEncoding){[string]$r.NameEncoding}else{'Disable'});
    DirectAccessEnabled=$(if($r.PSObject.Properties['DirectAccessEnabled']){[bool]$r.DirectAccessEnabled}else{$false});
    DirectAccessDnsServers=$(if($r.PSObject.Properties['DirectAccessDnsServers']){@(Split-Servers $r.DirectAccessDnsServers)}else{@()});
    DirectAccessProxyName=$(if($r.PSObject.Properties['DirectAccessProxyName']){[string]$r.DirectAccessProxyName}else{''});
    DirectAccessProxyType=$(if($r.PSObject.Properties['DirectAccessProxyType']){[string]$r.DirectAccessProxyType}else{''});
    DirectAccessQueryIPsecEncryption=$(if($r.PSObject.Properties['DirectAccessQueryIPsecEncryption']){[string]$r.DirectAccessQueryIPsecEncryption}else{''});
    DirectAccessQueryIPsecRequired=$(if($r.PSObject.Properties['DirectAccessQueryIPsecRequired']){[bool]$r.DirectAccessQueryIPsecRequired}else{$false});
    DnsSecEnabled=$(if($r.PSObject.Properties['DnsSecEnabled']){[bool]$r.DnsSecEnabled}else{$false});
    DnsSecQueryIPsecEncryption=$(if($r.PSObject.Properties['DnsSecQueryIPsecEncryption']){[string]$r.DnsSecQueryIPsecEncryption}else{''});
    DnsSecQueryIPsecRequired=$(if($r.PSObject.Properties['DnsSecQueryIPsecRequired']){[bool]$r.DnsSecQueryIPsecRequired}else{$false});
    DnsSecValidationRequired=$(if($r.PSObject.Properties['DnsSecValidationRequired']){[bool]$r.DnsSecValidationRequired}else{$false});
    IPsecCARestriction=$(if($r.PSObject.Properties['IPsecCARestriction']){[string]$r.IPsecCARestriction}else{''});
    Action=$(if($remaining.Count -gt 0){'PartialStrip'}else{'Removed'});RemainingNamespaces=@($remaining);
    Source=(Get-ConflictSource $c)
   }
   # INV-02: Journal foreign snapshot BEFORE mutating NRPT so mid-operation failure never loses backups.
   $existingIdx=-1
   for($idx=0;$idx -lt @($cb.NrptRules).Count;$idx++){if($cb.NrptRules[$idx].Name -eq $snap.Name){$existingIdx=$idx;break}}
   if($existingIdx -ge 0){
    $origNs=@($cb.NrptRules[$existingIdx].Namespace)
    $snap.Namespace=$origNs
    if($cb.NrptRules[$existingIdx].RestorePolicy -eq 'RestoreOnDisconnect'){$snap.RestorePolicy='RestoreOnDisconnect'}
    $cb.NrptRules=@(@($cb.NrptRules | Where-Object {$_.Name -ne $snap.Name})+$snap)
   }else{
    $cb.NrptRules=@(@($cb.NrptRules)+$snap)
   }
   Save-ConflictBackup $cb
   if($remaining.Count -gt 0){
    Set-DnsClientNrptRule -Name $r.Name -Namespace $remaining -ErrorAction Stop | Out-Null
   }else{
    Remove-DnsClientNrptRule -Name $r.Name -Force -ErrorAction Stop | Out-Null
   }
   $resolvedNrpt+=[string]$r.Name
  }
 }

 if($ResolveHosts -and (Test-Path -LiteralPath $hostsFile)){
  $origLines=@([IO.File]::ReadAllLines($hostsFile,[Text.UTF8Encoding]::new($false)))
  $altRanges=@(Get-PairedBlockRanges $origLines '# CLAUDEDNS_ALT_HOSTS_BEGIN' '# CLAUDEDNS_ALT_HOSTS_END')
  $agUnlockerRanges=@(Get-PairedBlockRanges $origLines '# AG_UNLOCKER_HOSTS_BEGIN' '# AG_UNLOCKER_HOSTS_END' -PrefixMatch)
  $kept=New-Object System.Collections.Generic.List[string]
  $newHostsBackup=@()
  for($i=0;$i -lt $origLines.Count;$i++){
   $ln=[string]$origLines[$i]
   # Never back up AGDNS's own AltHosts lines into foreign HostsEntries.
   if(Test-IndexInRanges $i $altRanges){continue}
   if(Test-IndexInRanges $i $agUnlockerRanges){
    $newHostsBackup+=[pscustomobject]@{RestorePolicy=$policy;Line=$ln;Target='#AG_UNLOCKER'}
    $resolvedHosts++
    continue
   }
   $matchedTarget=Test-HostLineMatchesScope $ln $script:Targets
   if($matchedTarget){
    $newHostsBackup+=[pscustomobject]@{RestorePolicy=$policy;Line=$ln;Target=$matchedTarget}
    $resolvedHosts++
    continue
   }
   $kept.Add($ln)
  }
  if($resolvedHosts -gt 0){
   $cb.HostsEntries=@(@($cb.HostsEntries)+$newHostsBackup)
   if($cb.AltHosts -and [bool]$cb.AltHosts.Active){$cb.AltHosts=[pscustomobject]@{Active=$false;ProfileName='';Template='';UpdatedUtc='';Applied=@();Skipped=@()}}
   Save-ConflictBackup $cb
   Write-HostsLinesAtomic $hostsFile (Strip-AgdnsAltHostsLines $kept.ToArray())
  }
 }

 if($ResolveDoh){
  Assert-Capabilities $true
  $resolveTemplate=if($s -and $s.Phase -eq 'Active' -and $s.PSObject.Properties['Template'] -and $s.Template){[string]$s.Template}else{[string]$script:Template}
  Assert-DohTemplate $resolveTemplate
  foreach($ip in @($selectedServers)){
   $cur=@($dohNow | Where-Object {$_.ServerAddress -eq $ip})
   # Only touch already-existing conflicting DoH entries; absent IPs are created as Owned by Apply-State.
   if($cur.Count -lt 1){continue}
   $needsFix=($cur.Count -ne 1) -or ($cur[0].DohTemplate -ine $resolveTemplate) -or (!$cur[0].AutoUpgrade) -or ([bool]$cur[0].AllowFallbackToUdp)
   if(!$needsFix){continue}
   if($cur.Count -ne 1){throw 'DOH_CHANGED_INDEPENDENTLY: conflicting registration retained'}
   $prevDohList=@($cb.DohEntries)
   $existingDoh=@($prevDohList | Where-Object {$_.Server -eq $ip})
   if($existingDoh.Count -gt 0){
    $e=$existingDoh[0]
    $ownedNow=$e.PSObject.Properties['AppliedTemplate'] -and $e.AppliedTemplate -and ($cur[0].DohTemplate -ieq $e.AppliedTemplate) -and [bool]$cur[0].AutoUpgrade -and !([bool]$cur[0].AllowFallbackToUdp)
    if(!$ownedNow){throw 'DOH_CHANGED_INDEPENDENTLY: conflicting registration retained'}
    $nextPolicy=if($e.RestorePolicy -eq 'RestoreOnDisconnect' -or $policy -eq 'RestoreOnDisconnect'){'RestoreOnDisconnect'}else{$policy}
    $updatedEntry=[pscustomobject]@{RestorePolicy=$nextPolicy;Server=$ip;Existed=[bool]$e.Existed;DohTemplate=[string]$e.DohTemplate;AutoUpgrade=[bool]$e.AutoUpgrade;AllowFallbackToUdp=[bool]$e.AllowFallbackToUdp;AppliedTemplate=$resolveTemplate}
    $cb.DohEntries=@(@($prevDohList | Where-Object {$_.Server -ne $ip})+$updatedEntry)
   }else{
    $prevEntry=[pscustomobject]@{RestorePolicy=$policy;Server=$ip;Existed=$true;DohTemplate=[string]$cur[0].DohTemplate;AutoUpgrade=[bool]$cur[0].AutoUpgrade;AllowFallbackToUdp=[bool]$cur[0].AllowFallbackToUdp;AppliedTemplate=$resolveTemplate}
    $cb.DohEntries=@($prevDohList+$prevEntry)
   }
   Save-ConflictBackup $cb
   try{
    Set-DnsClientDohServerAddress -ServerAddress $ip -DohTemplate $resolveTemplate -AllowFallbackToUdp $false -AutoUpgrade $true -ErrorAction Stop | Out-Null
   }catch{
    $cb.DohEntries=$prevDohList
    try{Save-ConflictBackup $cb}catch{}
    throw
   }
   $resolvedDoh+=$ip
  }
 }

 if($ResolveFirewall){
  if($needCompatAllow){
   $allowTargets=@(
    [pscustomobject]@{Name='CLAUDEDNS-Compat-App-HTTPS';Display='Claude DNS DoH Outbound Allow';Program=$script:Exe;Proto='TCP';Addrs=@($selectedServers);Port=[string]$dohPort;Svc=''},
    [pscustomobject]@{Name='CLAUDEDNS-Compat-Dnscache-HTTPS';Display='Claude DNS Dnscache DoH Outbound Allow';Program=(Join-Path ([Environment]::SystemDirectory) 'svchost.exe');Proto='TCP';Addrs=@($selectedServers);Port=[string]$dohPort;Svc='Dnscache'}
   )
   if($Plain){
    $allowTargets+=@(
     [pscustomobject]@{Name='CLAUDEDNS-Compat-Dnscache-DNS-UDP';Display='Claude DNS Dnscache Plain DNS UDP Allow';Program=(Join-Path ([Environment]::SystemDirectory) 'svchost.exe');Proto='UDP';Addrs=@($selectedServers);Port='53';Svc='Dnscache'},
     [pscustomobject]@{Name='CLAUDEDNS-Compat-Dnscache-DNS-TCP';Display='Claude DNS Dnscache Plain DNS TCP Allow';Program=(Join-Path ([Environment]::SystemDirectory) 'svchost.exe');Proto='TCP';Addrs=@($selectedServers);Port='53';Svc='Dnscache'}
    )
   }
   foreach($at in $allowTargets){
    $cb.FirewallAllowRules=@(@($cb.FirewallAllowRules | Where-Object {$_.Name -ne $at.Name})+[pscustomobject]@{RestorePolicy=$policy;Name=$at.Name})
    Save-ConflictBackup $cb
    Remove-FwCompatRule $at.Name
    New-FwAllowRule $at.Name $at.Display $at.Program $at.Proto $at.Addrs $at.Port $at.Svc
    $resolvedFwAllow+=$at.Name
   }
  }
 }

 if($AltHosts){
  if($s -and $s.Phase -ne 'Restored'){throw 'ALT_HOSTS_REQUIRES_DISCONNECTED_NRPT: disable or restore standard NRPT bridge before enabling alternative hosts mode'}
  $exactHosts=@($script:Targets | Where-Object {!$_.StartsWith('.')})
  $altSkipped=@($script:Targets | Where-Object {$_.StartsWith('.')})
  if($exactHosts.Count -lt 1){throw 'ALT_HOSTS_NO_EXACT_TARGETS'}
  if(!$ResolveHosts -and (Test-HostsConflict $exactHosts $hostsFile)){throw 'HOSTS_CONFLICT: earlier non-AGDNS hosts entries would shadow alternative hosts mode'}
  $net=Get-Network $false
  $candidates=@($net.Candidates | Where-Object {$_.DohValidated})
  if($candidates.Count -lt 1){throw 'DOH_NO_VALIDATED_ENDPOINT: alternative hosts mode requires validated DoH+TLS answers'}
  $preferred=@($candidates | Where-Object {$_.Server -in $selectedServers})
  if($preferred.Count -eq 0){$preferred=$candidates}
  $newLines=New-Object System.Collections.Generic.List[string]
  $newLines.Add('# CLAUDEDNS_ALT_HOSTS_BEGIN')
  foreach($h in $exactHosts){
   $picked=''
   foreach($cand in $preferred){
    if($cand.PSObject.Properties['TargetValidatedA'] -and $cand.TargetValidatedA -and $cand.TargetValidatedA.PSObject.Properties[$h]){
     $tv=[string]$cand.TargetValidatedA.$h
     if($tv -and !(Test-BogusIp $tv)){$picked=$tv;break}
    }
    if($cand.PSObject.Properties['TargetAnswers'] -and $cand.TargetAnswers -and $cand.TargetAnswers.PSObject.Properties[$h]){
     $vals=@($cand.TargetAnswers.$h)
     foreach($v in $vals){if($v -and !(Test-BogusIp ([string]$v))){$picked=[string]$v;break}}
     if($picked){break}
    }
   }
   if($picked){
    $newLines.Add($picked+' '+$h+' # CLAUDEDNS_ALT')
    $altApplied+=[pscustomobject]@{Host=$h;Address=$picked}
   }else{
    $altSkipped+=$h
   }
  }
  $newLines.Add('# CLAUDEDNS_ALT_HOSTS_END')
  if($altApplied.Count -lt 1){throw 'ALT_HOSTS_NO_VALIDATED_ANSWERS'}
  $orig=if(Test-Path -LiteralPath $hostsFile){@([IO.File]::ReadAllLines($hostsFile,[Text.UTF8Encoding]::new($false)))}else{@()}
  $stripped=New-Object System.Collections.Generic.List[string]
  foreach($l in (Strip-AgdnsAltHostsLines $orig)){$stripped.Add([string]$l)}
  foreach($nl in $newLines){$stripped.Add($nl)}
  $prevAltHosts=$cb.AltHosts
  $cb.AltHosts=[pscustomobject]@{Active=$true;ProfileName=$script:ProfileName;Template=$script:Template;UpdatedUtc=[DateTime]::UtcNow.ToString('o');Servers=@($preferred | Select-Object -ExpandProperty Server);Applied=@($altApplied);Skipped=@($altSkipped)}
  Save-ConflictBackup $cb
  try{
   Write-HostsLinesAtomic $hostsFile $stripped.ToArray()
  }catch{
   $cb.AltHosts=$prevAltHosts
   try{Save-ConflictBackup $cb}catch{}
   throw
  }
 }

 Save-ConflictBackup $cb
 $flushed=(($resolvedStale.Count -gt 0) -or ($resolvedNrpt.Count -gt 0) -or ($resolvedHosts -gt 0) -or ($resolvedDoh.Count -gt 0) -or ($AltHosts)) -and (Clear-DnsResolverCache)
 $status=Get-Status
 $code=if($AltHosts){'ALT_HOSTS_ACTIVE'}elseif($gpoRemaining -and $ResolveNrpt){'NRPT_GPO_CONFLICT'}else{'CONFLICT_RESOLVED'}
 return [pscustomobject]@{
  State=$status.State;Code=$code;ResolvedStale=@($resolvedStale);ResolvedNrpt=@($resolvedNrpt);ResolvedHosts=$resolvedHosts;ResolvedDoh=@($resolvedDoh);
  ResolvedFirewallAllow=@($resolvedFwAllow);DisabledFirewallBlock=@($disabledFwBlock);GpoRemaining=$gpoRemaining;
  AltHostsActive=([bool]$cb.AltHosts.Active);AltHostsApplied=@($altApplied);AltHostsSkipped=@($altSkipped);
  HasConflictBackup=(Test-ConflictBackupHasEntries $cb);DnsCacheFlushed=$flushed;Status=$status
 }
}
function Invoke-RollbackConflicts([switch]$OnlyRestoreOnDisconnect,[switch]$SkipContextCheck) {
 if(!$SkipContextCheck){Assert-AssistedContext}
 $cb=Read-ConflictBackup
 if($null -eq $cb -or !(Test-ConflictBackupHasEntries $cb)){
  $st=$null;try{$st=Get-Status}catch{}
  return [pscustomobject]@{State=$(if($st){$st.State}else{'Not configured'});Code='CONFLICT_ROLLBACK_DONE';Result='No-op';RestoredNrpt=0;RestoredHosts=0;RestoredDoh=0;RestoredFirewall=0;RemovedAltHosts=$false;DnsCacheFlushed=$false;Status=$st}
 }
 $hostsFile=Get-HostsFilePath
 $restoredNrpt=0;$restoredHosts=0;$restoredDoh=0;$restoredFw=0;$removedAltHosts=$false
 $keepNrpt=@();$keepHosts=@();$keepDoh=@();$keepFwAllow=@();$keepFwBlock=@()

 $remainingNrpt=@($cb.NrptRules)
 $allRules=@(if($remainingNrpt.Count -gt 0){Get-Rules})
 for($ni=0;$ni -lt $remainingNrpt.Count;$ni++){
  $entry=$remainingNrpt[$ni]
  $shouldRestore=(!$OnlyRestoreOnDisconnect) -or ($entry.RestorePolicy -eq 'RestoreOnDisconnect')
  if(!$shouldRestore){$keepNrpt+=$entry;continue}
  $existing=@($allRules | Where-Object {$_.Name -eq $entry.Name})
  if($entry.Action -eq 'PartialStrip'){
   if($existing.Count -ne 1){throw 'NRPT_CONFLICT: partially stripped rule changed independently; backup retained'}
   if(!(Same-NamespaceSet $existing[0].Namespace @($entry.Namespace))){
    if(!$entry.PSObject.Properties['RemainingNamespaces'] -or !(Same-NamespaceSet $existing[0].Namespace @($entry.RemainingNamespaces))){throw 'NRPT_CONFLICT: namespace changed independently; backup retained'}
    Set-DnsClientNrptRule -Name $entry.Name -Namespace @($entry.Namespace) -ErrorAction Stop | Out-Null
    $existing[0].Namespace=@($entry.Namespace)
   }
   $restoredNrpt++
  }elseif($existing.Count -eq 0){
   # Avoid duplicate NRPT rules on partial retry (Add-DnsClientNrptRule assigns a fresh GUID).
   $dup=@($allRules | Where-Object {
    (Same-NamespaceSet $_.Namespace @($entry.Namespace)) -and
    (Same-Set (Split-Servers $_.NameServers) @($entry.NameServers)) -and
    ($(if($_.PSObject.Properties['Comment']){[string]$_.Comment}else{''}) -ceq $(if($entry.PSObject.Properties['Comment']){[string]$entry.Comment}else{''}))
   })
   if($dup.Count -eq 0){
    $addParams=@{Namespace=@($entry.Namespace);ErrorAction='Stop'}
    if(@($entry.NameServers).Count -gt 0){$addParams['NameServers']=@($entry.NameServers)}
    if($entry.PSObject.Properties['DisplayName'] -and $entry.DisplayName){$addParams['DisplayName']=[string]$entry.DisplayName}
    if($entry.PSObject.Properties['Comment'] -and $entry.Comment){$addParams['Comment']=[string]$entry.Comment}
    if($entry.PSObject.Properties['NameEncoding'] -and $entry.NameEncoding){$addParams['NameEncoding']=[string]$entry.NameEncoding}
    if($entry.PSObject.Properties['DirectAccessEnabled'] -and [bool]$entry.DirectAccessEnabled){$addParams['DAEnable']=$true}
    if($entry.PSObject.Properties['DirectAccessDnsServers']){
     $daServers=@($entry.DirectAccessDnsServers | Where-Object {$_ -is [string] -and ![string]::IsNullOrWhiteSpace($_)})
     if($daServers.Count -gt 0){$addParams['DANameServers']=$daServers}
    }
    if($entry.PSObject.Properties['DirectAccessProxyName'] -and $entry.DirectAccessProxyName){$addParams['DAProxyServerName']=[string]$entry.DirectAccessProxyName}
    if($entry.PSObject.Properties['DirectAccessProxyType'] -and $entry.DirectAccessProxyType){$addParams['DAProxyType']=[string]$entry.DirectAccessProxyType}
    if($entry.PSObject.Properties['DirectAccessQueryIPsecEncryption'] -and $entry.DirectAccessQueryIPsecEncryption){$addParams['DAIPsecEncryptionType']=[string]$entry.DirectAccessQueryIPsecEncryption}
    if($entry.PSObject.Properties['DirectAccessQueryIPsecRequired'] -and [bool]$entry.DirectAccessQueryIPsecRequired){$addParams['DAIPsecRequired']=$true}
    if($entry.PSObject.Properties['DnsSecEnabled'] -and [bool]$entry.DnsSecEnabled){$addParams['DnsSecEnable']=$true}
    if($entry.PSObject.Properties['DnsSecQueryIPsecEncryption'] -and $entry.DnsSecQueryIPsecEncryption){$addParams['DnsSecIPsecEncryptionType']=[string]$entry.DnsSecQueryIPsecEncryption}
    if($entry.PSObject.Properties['DnsSecQueryIPsecRequired'] -and [bool]$entry.DnsSecQueryIPsecRequired){$addParams['DnsSecIPsecRequired']=$true}
    if($entry.PSObject.Properties['DnsSecValidationRequired'] -and [bool]$entry.DnsSecValidationRequired){$addParams['DnsSecValidationRequired']=$true}
    if($entry.PSObject.Properties['IPsecCARestriction'] -and $entry.IPsecCARestriction){$addParams['IPsecTrustAuthority']=[string]$entry.IPsecCARestriction}
    Add-DnsClientNrptRule @addParams | Out-Null
    $allRules+=[pscustomobject]@{Name=[string]$entry.Name;Namespace=@($entry.Namespace);NameServers=@($entry.NameServers);Comment=$(if($entry.PSObject.Properties['Comment']){[string]$entry.Comment}else{''})}
   }
   $restoredNrpt++
  }
  # Checkpoint progress so a later failure never replays this entry.
  $cb.NrptRules=@(@($keepNrpt)+@($remainingNrpt | Select-Object -Skip ($ni+1)))
  Save-ConflictBackup $cb
 }

 $hostsNeedRestore=@()
 foreach($he in @($cb.HostsEntries)){
  $shouldRestore=(!$OnlyRestoreOnDisconnect) -or ($he.RestorePolicy -eq 'RestoreOnDisconnect')
  if($shouldRestore){$hostsNeedRestore+=$he}else{$keepHosts+=$he}
 }
 $needAltRemove=($cb.AltHosts -and [bool]$cb.AltHosts.Active)
 if(($hostsNeedRestore.Count -gt 0 -or $needAltRemove) -and (Test-Path -LiteralPath $hostsFile)){
  $origLines=@([IO.File]::ReadAllLines($hostsFile,[Text.UTF8Encoding]::new($false)))
  $afterStrip=@(Strip-AgdnsAltHostsLines $origLines)
  if($afterStrip.Count -ne $origLines.Count){$removedAltHosts=$true}
  $out=New-Object System.Collections.Generic.List[string]
  foreach($l in $afterStrip){$out.Add([string]$l)}
  foreach($he in $hostsNeedRestore){
   $ln=[string]$he.Line
   if(!$out.Contains($ln)){$out.Add($ln)}
   $restoredHosts++
  }
  Write-HostsLinesAtomic $hostsFile $out.ToArray()
 }elseif($needAltRemove){$removedAltHosts=$true}
 $cb.HostsEntries=@($keepHosts)
 $cb.AltHosts=[pscustomobject]@{Active=$false;ProfileName='';Template='';UpdatedUtc='';Applied=@();Skipped=@()}
 Save-ConflictBackup $cb

 $remainingDoh=@($cb.DohEntries)
 for($di=0;$di -lt $remainingDoh.Count;$di++){
  $de=$remainingDoh[$di]
  $shouldRestore=(!$OnlyRestoreOnDisconnect) -or ($de.RestorePolicy -eq 'RestoreOnDisconnect')
  if(!$shouldRestore){$keepDoh+=$de;continue}
  $current=@(Get-Doh | Where-Object {$_.ServerAddress -eq $de.Server})
  if($current.Count -ne 1 -or ![bool]$de.Existed){throw 'DOH_CHANGED_INDEPENDENTLY: registration absent or ambiguous; backup retained'}
  $registration=$current[0]
  $alreadyRestored=($registration.DohTemplate -ieq $de.DohTemplate) -and ([bool]$registration.AutoUpgrade -eq [bool]$de.AutoUpgrade) -and ([bool]$registration.AllowFallbackToUdp -eq [bool]$de.AllowFallbackToUdp)
  if(!$alreadyRestored){
   # Older backups lack an applied value. Never infer it from the currently selected profile.
   if(!$de.PSObject.Properties['AppliedTemplate'] -or !$de.AppliedTemplate -or ($registration.DohTemplate -ine $de.AppliedTemplate) -or !$registration.AutoUpgrade -or $registration.AllowFallbackToUdp){throw 'DOH_CHANGED_INDEPENDENTLY: registration retained for administrator review'}
   Set-DnsClientDohServerAddress -ServerAddress $de.Server -DohTemplate $de.DohTemplate -AllowFallbackToUdp ([bool]$de.AllowFallbackToUdp) -AutoUpgrade ([bool]$de.AutoUpgrade) -ErrorAction Stop | Out-Null
  }
  $restoredDoh++
  $cb.DohEntries=@(@($keepDoh)+@($remainingDoh | Select-Object -Skip ($di+1)))
  Save-ConflictBackup $cb
 }

 foreach($fa in @($cb.FirewallAllowRules)){
  $shouldRestore=(!$OnlyRestoreOnDisconnect) -or ($fa.RestorePolicy -eq 'RestoreOnDisconnect')
  if(!$shouldRestore){$keepFwAllow+=$fa;continue}
  try{Remove-FwCompatRule $fa.Name;$restoredFw++}catch{$keepFwAllow+=$fa}
 }
 foreach($fb in @($cb.FirewallDisabledBlockRules)){
  $shouldRestore=(!$OnlyRestoreOnDisconnect) -or ($fb.RestorePolicy -eq 'RestoreOnDisconnect')
  if(!$shouldRestore){$keepFwBlock+=$fb;continue}
  try{Enable-FwBlockRule $fb.Name;$restoredFw++}catch{$keepFwBlock+=$fb}
 }

 $cb.NrptRules=@($keepNrpt);$cb.HostsEntries=@($keepHosts);$cb.DohEntries=@($keepDoh)
 $cb.FirewallAllowRules=@($keepFwAllow);$cb.FirewallDisabledBlockRules=@($keepFwBlock)
 $cb.AltHosts=[pscustomobject]@{Active=$false;ProfileName='';Template='';UpdatedUtc='';Applied=@();Skipped=@()}
 Save-ConflictBackup $cb
 $flushed=(($restoredNrpt -gt 0) -or ($restoredHosts -gt 0) -or ($restoredDoh -gt 0) -or $removedAltHosts) -and (Clear-DnsResolverCache)
 $st=$null;try{$st=Get-Status}catch{}
 return [pscustomobject]@{State=$(if($st){$st.State}else{'Not configured'});Code='CONFLICT_ROLLBACK_DONE';Result='Conflict changes rolled back';RestoredNrpt=$restoredNrpt;RestoredHosts=$restoredHosts;RestoredDoh=$restoredDoh;RestoredFirewall=$restoredFw;RemovedAltHosts=$removedAltHosts;DnsCacheFlushed=$flushed;Status=$st}
}
# A restore answers with the status after it (Status field), so the window needs no second engine start. A status that cannot be read is simply left out.
function Invoke-Restore {
 Assert-AssistedContext
 if($KillSwitch){
  $ksPaths=@($KillSwitchPaths -split '\|' | Where-Object {![string]::IsNullOrWhiteSpace($_)})
  [void](Install-ClaudeLeakShieldRules $ksPaths)
  [void](Install-ClaudeKillSwitchRules $ksPaths)
 }else{
  [void](Remove-ClaudeLeakShieldRules)
 }
 $r=Restore-State (Read-State)
 $cb=$null;$cbErr=$null
 try{$cb=Read-ConflictBackup}catch{$cbErr=$_.Exception.Message}
 $conflictRollback=$null
 if($cb -and (Test-ConflictBackupHasEntries $cb)){
  # Context was already verified on entry under operation.lock before Restore-State mutated state.json/NRPT/DoH.
  $conflictRollback=Invoke-RollbackConflicts -OnlyRestoreOnDisconnect -SkipContextCheck
  $r | Add-Member -NotePropertyName ConflictRollback -NotePropertyValue $conflictRollback -Force
 }else{
  # Even if conflict-backup.json is missing/corrupt, clean any orphaned AGDNS_ALT_HOSTS_BEGIN..END block in hosts.
  $hostsFile=Get-HostsFilePath
  if(Test-Path -LiteralPath $hostsFile){
   try{
    $orig=@([IO.File]::ReadAllLines($hostsFile,[Text.UTF8Encoding]::new($false)))
    $stripped=@(Strip-AgdnsAltHostsLines $orig)
    if($stripped.Count -ne $orig.Count){Write-HostsLinesAtomic $hostsFile $stripped;[void](Clear-DnsResolverCache)}
   }catch{}
  }
 }
 # Sweep any remaining orphaned AGDNS-signed NRPT rules (strictly Test-IsAgDnsRuleSignature) left behind after a crash or out-of-scope switch.
 $staleCleaned=@()
 try{
  $postRules=@(Get-Rules)
  $orphanAgdns=@($postRules | Where-Object {Test-IsAgDnsRuleSignature $_})
  if($orphanAgdns.Count -gt 0){$staleCleaned=@(Remove-StaleAgdnsRules $orphanAgdns)}
 }catch{}
 if($staleCleaned.Count -gt 0){$r | Add-Member -NotePropertyName StaleRulesCleaned -NotePropertyValue @($staleCleaned) -Force}
 # Clean any orphaned CLAUDEDNS-Compat-* firewall rules not retained by PermanentCleanup in conflict-backup.json.
 try{
  $retainedFw=@()
  $cbAfter=$null;try{$cbAfter=Read-ConflictBackup}catch{}
  if($cbAfter -and $cbAfter.PSObject.Properties['FirewallAllowRules']){$retainedFw=@($cbAfter.FirewallAllowRules | ForEach-Object {[string]$_.Name})}
  foreach($fwRule in @(Get-FwAllAgdnsCompatRules)){
   if($fwRule -and $fwRule.Name -like 'CLAUDEDNS-Compat-*' -and ($fwRule.Name -notin $retainedFw)){
    Remove-FwCompatRule $fwRule.Name
   }
  }
 }catch{}
 if($cbErr){$r | Add-Member -NotePropertyName ConflictBackupError -NotePropertyValue $cbErr -Force}
 # The bridge answers are still in the Windows cache: flush once the policy is gone. A failed flush is reported in DnsCacheFlushed, never an error.
 if(!$r.PSObject.Properties['DnsCacheFlushed']){
  $flushed=(($r.Result -ne 'No-op') -or ($staleCleaned.Count -gt 0) -or ($null -ne $conflictRollback -and [bool]$conflictRollback.DnsCacheFlushed)) -and (Clear-DnsResolverCache)
  $r | Add-Member -NotePropertyName DnsCacheFlushed -NotePropertyValue $flushed
 }
 $after=$null;try{$after=Get-Status}catch{}
 if($after){$r | Add-Member -NotePropertyName Status -NotePropertyValue $after -Force}
 return $r
}
function Get-ActiveProfileName {
 try{$st=Read-State;if($st -and $st.Phase -eq 'Active'){$n=[string]$st.ProfileName;if(!$n){$n=[string]$st.Template};return $n}}catch{}
 return ''
}
function Invoke-ScheduledTaskTool([string[]]$Arguments) {
 & (Join-Path ([Environment]::SystemDirectory) 'schtasks.exe') @Arguments 2>&1 | Out-Null
 return $LASTEXITCODE
}
function Get-LegacyAutostartTask {
 # COM distinguishes a missing task from access/query failures without depending on CIM/WMI.
 $service=New-Object -ComObject 'Schedule.Service';$service.Connect();$folder=$service.GetFolder('\')
 try{return [string]$folder.GetTask('ClaudeDnsBridgeLogon').Xml}catch{
  $errorCode=$_.Exception.HResult;if($_.Exception.InnerException){$errorCode=$_.Exception.InnerException.HResult}
  if($errorCode -eq -2147024894){return $null} # HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND)
  throw 'AUTOSTART_TASK_QUERY_FAILED: existing task ownership is unknown'
 }
}
function Test-LegacyAutostartTask([string]$Xml) {
 try {
  $document=New-Object Xml.XmlDocument;$document.XmlResolver=$null
  $settings=New-Object Xml.XmlReaderSettings;$settings.DtdProcessing=[Xml.DtdProcessing]::Prohibit;$settings.XmlResolver=$null
  $reader=[Xml.XmlReader]::Create([IO.StringReader]::new($Xml),$settings)
  try{$document.Load($reader)}finally{$reader.Dispose()}
  $principals=@($document.SelectNodes('/*[local-name()="Task"]/*[local-name()="Principals"]/*'))
  $actions=@($document.SelectNodes('/*[local-name()="Task"]/*[local-name()="Actions"]/*'))
  if($principals.Count -ne 1 -or $actions.Count -ne 1 -or $actions[0].LocalName -ne 'Exec'){return $false}
  $principal=$principals[0];$action=$actions[0]
  if([string]$principal.RunLevel -ne 'LeastPrivilege' -or [string]$principal.LogonType -ne 'InteractiveToken'){return $false}
  $user=[string]$principal.UserId;$current=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
  if($user -notmatch '^S-1-'){$user=([Security.Principal.NTAccount]::new($user)).Translate([Security.Principal.SecurityIdentifier]).Value}
  $arguments=$action.SelectSingleNode('*[local-name()="Arguments"]');$argumentText=if($arguments){$arguments.InnerText}else{''}
  if($user -ne $current -or $argumentText -notin @('','--minimized')){return $false}
  return [IO.Path]::GetFullPath(([string]$action.Command).Trim('"')) -ieq [IO.Path]::GetFullPath($script:Exe)
 }catch{return $false}
}
function Get-AutostartStatus {
 $runPath=$script:RunPath
 $entryName='ClaudeDnsBridge'
 $regVal=$null;$enabled=$false;$method='None'
 if(Test-Path -LiteralPath $runPath){
  $props=Get-ItemProperty -LiteralPath $runPath -ErrorAction SilentlyContinue
  if($props -and $props.PSObject.Properties[$entryName]){
   $regVal=[string]$props.$entryName
   $target=$script:Exe
   $regPath=$regVal.Trim();if($regPath.StartsWith('"')){$regPath=($regPath -split '"')[1]}else{$regPath=($regPath -split '\s+--')[0]}
   if($regVal -and $regPath -ieq $target){
    $enabled=$true;$method='Registry'
   }
  }
 }
 $taskName='ClaudeDnsBridgeLogon'
 $taskExists=$false;$taskOwned=$false;$taskQueryFailed=$false
 try {
  $taskXml=Get-LegacyAutostartTask
  if($null -ne $taskXml){
   $taskExists=$true;$taskOwned=Test-LegacyAutostartTask $taskXml
   if($taskOwned -and !$enabled){$enabled=$true;$method='Task'}
  }
 }catch{$taskQueryFailed=$true}
 return [pscustomobject]@{Enabled=$enabled;Method=$method;NonElevated=$true;EntryName=$entryName;Target=$script:Exe;RegistryValue=$regVal;TaskExists=$taskExists;TaskOwned=$taskOwned;TaskQueryFailed=$taskQueryFailed}
}
function Set-Autostart([bool]$Enable,[string]$Method='Registry') {
 $runPath=$script:RunPath
 $entryName='ClaudeDnsBridge'
 $taskName='ClaudeDnsBridgeLogon'
 if($Enable){
  if($Method -eq 'Registry'){
   if(!(Test-Path -LiteralPath $runPath)){New-Item -Path $runPath -Force | Out-Null}
   $quotedExe='"' + $script:Exe + '" --minimized'
   Set-ItemProperty -LiteralPath $runPath -Name $entryName -Value $quotedExe -Type String -ErrorAction Stop
  }elseif($Method -eq 'Task'){
   $taskXml=Get-LegacyAutostartTask
   if($null -ne $taskXml){if(!(Test-LegacyAutostartTask $taskXml)){throw 'AUTOSTART_TASK_NOT_OWNED: existing task retained'};return Get-AutostartStatus}
   $act=New-ScheduledTaskAction -Execute $script:Exe
   $taskUser=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
   $trig=New-ScheduledTaskTrigger -AtLogOn -User $taskUser
   $princ=New-ScheduledTaskPrincipal -UserId $taskUser -LogonType Interactive -RunLevel LeastPrivilege
   $sett=New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Hours 0)
   Register-ScheduledTask -TaskName $taskName -Action $act -Trigger $trig -Principal $princ -Settings $sett -ErrorAction Stop | Out-Null
  }
 }else{
  $taskXml=Get-LegacyAutostartTask
  if($null -ne $taskXml -and !(Test-LegacyAutostartTask $taskXml)){throw 'AUTOSTART_TASK_NOT_OWNED: existing task retained'}
  if(Test-Path -LiteralPath $runPath){
   Remove-ItemProperty -LiteralPath $runPath -Name $entryName -ErrorAction SilentlyContinue
  }
  if($null -ne $taskXml -and (Invoke-ScheduledTaskTool @('/Delete','/TN',$taskName,'/F')) -ne 0){throw 'AUTOSTART_TASK_DELETE_FAILED'}
 }
 return Get-AutostartStatus
}
# A lease references the one finite native resource bundle. Incompatible bundles cannot share it.
# Expiry is processed only by explicit recovery/startup; it never authorizes autonomous route selection.
function Assert-LeaseIdentity {
 if($LeaseId -notmatch '^[a-f0-9]{32}$' -or $LeaseOwner -notmatch '^[A-Za-z0-9:._-]{1,192}$'){throw 'LEASE_IDENTITY_INVALID'}
}
function Get-NativeLeaseStatus {
 $s=Read-State
 [pscustomobject]@{Code='LEASE_STATUS';LeaseVersion=1;Managed=([bool]($s -and $s.LeaseManaged));Phase=$(if($s){$s.Phase}else{'Absent'});Leases=@(if($s){$s.Leases})}
}
function Acquire-NativeLease {
 Assert-LeaseIdentity
 if(!$TrustProxy){throw 'TRUST_DECISION_REQUIRED'}
 $now=[DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
 if($LeaseUntilMs -le $now -or $LeaseUntilMs -gt ($now+86400000)){throw 'LEASE_EXPIRY_INVALID'}
 if(!$Plain){Assert-DohTemplate $script:Template}
 Assert-Capabilities (!$Plain)
 $s=Read-State
 $lease=[pscustomobject]@{Id=$LeaseId;Owner=$LeaseOwner;ExpiresUtcMs=$LeaseUntilMs;Policy='RestoreWhenUnreferenced'}
 if($s -and $s.Phase -ne 'Restored'){
  if($s.Phase -ne 'Active'){throw 'RECOVERY_REQUIRED'}
  $protocol=if($Plain){'Plain DNS'}else{'DoH'}
  if(!$s.LeaseManaged -or !(Same-Set $s.Targets $script:Targets) -or !(Same-Set $s.Servers $script:Servers) -or $s.Template -ne $script:Template -or $s.Protocol -ne $protocol){throw 'LEASE_CONFIGURATION_CONFLICT'}
  $old=@($s.Leases | Where-Object {$_.Id -eq $LeaseId})
  if($old.Count -gt 0){
   if($old[0].Owner -cne $LeaseOwner -or $old[0].ExpiresUtcMs -ne $LeaseUntilMs){throw 'LEASE_ID_REUSED'}
   return Get-NativeLeaseStatus
  }
  if(@($s.Leases).Count -ge 128){throw 'LEASE_LIMIT'}
  # A new reference cannot legitimize a changed or broken existing native bundle.
  Assert-RestorableJournal $s
  $status=Get-Status;if(!$status.Active){throw 'RECOVERY_REQUIRED'}
  $s.Leases=@($s.Leases)+@($lease);Save-State $s;Invoke-EngineCheckpoint 'LeaseAcquiredJournal'
 }else{
  $net=Get-Network ([bool]$Plain)
  $selected=@($net.Candidates | Where-Object {if($Plain){$_.PlainValidated}else{$_.DohValidated}} | Select-Object -ExpandProperty Server)
  if($selected.Count -lt 1){
   if(!$Plain -and (Test-TargetTlsOnlyFailure $net)){throw 'TARGET_TLS_FAILURE'}
   throw 'DOH_NO_VALIDATED_ENDPOINT'
  }
  if(!(Same-Set $selected $script:Servers)){throw 'LEASE_PROVIDER_CHANGED'}
  Assert-AssistedContext;Assert-AssistedRoute $net
  Apply-State $selected $net ([bool]$Plain) $lease | Out-Null
 }
 Get-NativeLeaseStatus
}
function Release-NativeLease {
 Assert-LeaseIdentity
 $s=Read-State
 if(!$s -or !$s.LeaseManaged -or $s.Phase -eq 'Restored'){return Get-NativeLeaseStatus}
 $old=@($s.Leases | Where-Object {$_.Id -eq $LeaseId})
 if($old.Count -gt 0 -and $old[0].Owner -cne $LeaseOwner){throw 'LEASE_OWNER_MISMATCH'}
 if($old.Count -eq 0 -and @($s.Leases).Count -gt 0){return Get-NativeLeaseStatus}
 $s.Leases=@($s.Leases | Where-Object {$_.Id -ne $LeaseId});Save-State $s;Invoke-EngineCheckpoint 'LeaseReleasedJournal'
 if(@($s.Leases).Count -eq 0){
  $restored=Restore-State $s
  $flushed=$restored.DnsCacheFlushed
  $result=Get-NativeLeaseStatus;$result | Add-Member -NotePropertyName DnsCacheFlushed -NotePropertyValue $flushed
  return $result
 }
 Get-NativeLeaseStatus
}
function Recover-NativeLeases {
 $s=Read-State
 if(!$s -or !$s.LeaseManaged -or $s.Phase -eq 'Restored'){return Get-NativeLeaseStatus}
 $now=[DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
 $remaining=@($s.Leases | Where-Object {$_.ExpiresUtcMs -gt $now})
 # A backward clock cannot prolong a finite lease: conservatively restore the owned bundle.
 $lastWrite=[DateTimeOffset]::MinValue
 if(![DateTimeOffset]::TryParse([string]$s.UpdatedUtc,[ref]$lastWrite) -or $now -lt $lastWrite.ToUnixTimeMilliseconds()){$remaining=@()}
 # An interrupted native apply/restore must be recovered even when its requester lease has time remaining.
 if($s.Phase -ne 'Active'){$remaining=@()}
 if($remaining.Count -ne @($s.Leases).Count){$s.Leases=$remaining;Save-State $s;Invoke-EngineCheckpoint 'LeaseExpiredJournal'}
 if($remaining.Count -eq 0){
  $restored=Restore-State $s
  $flushed=$restored.DnsCacheFlushed
  $result=Get-NativeLeaseStatus;$result | Add-Member -NotePropertyName DnsCacheFlushed -NotePropertyValue $flushed
  return $result
 }
 Get-NativeLeaseStatus
}
# One mutation at a time. The lock is a file in the protected state directory held open with no sharing (a named global mutex can be created by anybody,
# and then no connect or restore could ever start). It is released when the process ends.
# The directory lets Users read, and the lock file inherited that: any user-level process could open it for reading and keep the handle, and every later
# exclusive open, Restore included, failed as OPERATION_IN_PROGRESS (1.1.0, confirmed by test). Once held, the file therefore gets its own ACL without Users.
# A handle opened before that stays valid until its process ends; it can no longer be reopened.
# Once held, the file therefore gets its own ACL without Users. If that ACL cannot be applied the operation refuses
# (OPERATION_LOCK_ACL_FAILED, original ACL error preserved) and returns no lock: a mutation never proceeds under an unsecured lock.
function Open-OperationLock {
 [IO.Directory]::CreateDirectory($script:Root) | Out-Null   # exists and is protected already; only a test scratch directory is created here
 $path=Join-Path $script:Root 'operation.lock'
 try{$lock=[IO.File]::Open($path,[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)}
 catch [IO.DirectoryNotFoundException]{throw}
 catch [IO.IOException]{throw 'OPERATION_IN_PROGRESS'}
 catch [UnauthorizedAccessException]{throw 'OPERATION_IN_PROGRESS'}
 # Only an elevated engine owns the real lock; a test run without rights keeps its scratch file accessible.
 if((([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) -or $script:ForceProtectOperationLock){try{Protect-OperationLock $path}catch{$aclFailure=$_.Exception.Message;try{$lock.Dispose()}catch{};throw ('OPERATION_LOCK_ACL_FAILED: operation.lock could not be secured: '+$aclFailure)}}
 return $lock
}
# SYSTEM and Administrators only, not inherited. Changing a DACL needs no data access, so it works while the lock is held with no sharing.
function Protect-OperationLock([string]$Path) {
 $acl=New-Object Security.AccessControl.FileSecurity
 $acl.SetAccessRuleProtection($true,$false)
 foreach($sid in @('S-1-5-18','S-1-5-32-544')){$acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule ([Security.Principal.SecurityIdentifier]::new($sid),'FullControl','Allow')))}
 [IO.File]::SetAccessControl($Path,$acl)
}
function Invoke-Engine {
 if($Autostart){
  switch($Autostart){
   'status'{return (Get-AutostartStatus)}
   'enable'{return (Set-Autostart -Enable $true -Method $AutostartMethod)}
   'disable'{return (Set-Autostart -Enable $false)}
  }
 }
 if(@($script:Targets).Count -lt 1 -and $Action -notin @('restore','rollback-conflicts','lease-release','lease-recover','lease-status','killswitch-on','killswitch-off','killswitch-lock','killswitch-refresh','killswitch-unlock','killswitch-shield','killswitch-vpnshield','killswitch-unshield')){throw 'ENGINE_TARGETS_MISSING: profiles.json not found next to Engine.ps1 and no -Targets given'}
 if($Action -in @('enable','restore','resolve-conflicts','rollback-conflicts','lease-acquire','lease-release','lease-recover','killswitch-on','killswitch-off','killswitch-lock','killswitch-refresh','killswitch-unlock','killswitch-shield','killswitch-vpnshield','killswitch-unshield') -and !(Test-Admin)){throw 'ADMIN_REQUIRED: approve Windows UAC for this operation'}
 $lock=$null
 try {
  if($Action -in @('enable','restore','resolve-conflicts','rollback-conflicts','lease-acquire','lease-release','lease-recover','killswitch-on','killswitch-off','killswitch-lock','killswitch-refresh','killswitch-unlock','killswitch-shield','killswitch-vpnshield','killswitch-unshield')){
   Initialize-StateDirectory;$lock=Open-OperationLock
   # The program that asked for this elevation stopped waiting at NotAfterMs (a UAC prompt approved too late): change nothing.
   if($script:NotAfterMs -gt 0 -and [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds() -gt $script:NotAfterMs){throw 'ELEVATION_EXPIRED: approved after the requesting program stopped waiting; nothing was changed'}
  }
  switch($Action){'status'{Get-Status};'diagnose'{Diagnose};'prepare'{Get-AssistedContext};'restore'{Invoke-Restore};'enable'{Enable-State ([bool]$TrustProxy) ([bool]$Plain)};'resolve-conflicts'{Invoke-ResolveConflicts};'rollback-conflicts'{Invoke-RollbackConflicts};'lease-acquire'{Acquire-NativeLease};'lease-release'{Release-NativeLease};'lease-recover'{Recover-NativeLeases};'lease-status'{Get-NativeLeaseStatus};'killswitch-on'{$ksPaths=@($KillSwitchPaths -split '\|' | Where-Object {![string]::IsNullOrWhiteSpace($_)});$lsRes=Install-ClaudeLeakShieldRules $ksPaths;$curSt=Get-Status;if($curSt.Active -and (Test-ClaudeLeakShieldFull)){[void](Remove-ClaudeKillSwitchRules);[pscustomobject]@{State='Leak-shield active';Code='KILLSWITCH_ON';KillSwitchActive=$false;LeakShieldActive=$true;Rules=$lsRes.Rules;Closed=@();Status=(Get-Status)}}else{$ksRes=Install-ClaudeKillSwitchRules $ksPaths;[pscustomobject]@{State='Kill-switch active';Code='KILLSWITCH_ON';KillSwitchActive=$true;LeakShieldActive=$true;Rules=@($lsRes.Rules)+@($ksRes.Rules);Closed=$ksRes.Closed;Status=(Get-Status)}}};'killswitch-refresh'{$u=Update-ClaudeKillSwitchRules;[pscustomobject]@{State=$(if($u.Locked){'Kill-switch locked'}else{'Kill-switch not locked'});Code=$(if($u.Locked){'KILLSWITCH_ON'}else{'KILLSWITCH_OFF'});KillSwitchActive=$u.Locked;Rules=@($u.Added);ConnectionsReset=$u.ConnectionsReset}};'killswitch-lock'{$ksPaths=@($KillSwitchPaths -split '\|' | Where-Object {![string]::IsNullOrWhiteSpace($_)});$ksRes=$null;$ksErr='';try{$ksRes=Install-ClaudeKillSwitchRules $ksPaths}catch{$ksErr=$_.Exception.Message};$lsRes=Install-ClaudeLeakShieldRules $ksPaths;if($ksErr){throw $ksErr};if(!(Test-ClaudeLeakShieldFull)){throw 'LEAKSHIELD_REFUSED: Windows did not accept the rule for direct traffic'};[pscustomobject]@{State='Kill-switch locked';Code='KILLSWITCH_ON';KillSwitchActive=$true;LeakShieldActive=$true;Rules=@($lsRes.Rules)+@($ksRes.Rules);ConnectionsReset=$ksRes.ConnectionsReset;Closed=$ksRes.Closed}};'killswitch-shield'{$ksPaths=@($KillSwitchPaths -split '\|' | Where-Object {![string]::IsNullOrWhiteSpace($_)});$lsRes=Install-ClaudeLeakShieldRules $ksPaths;if(!(Test-ClaudeLeakShieldFull)){throw 'LEAKSHIELD_REFUSED: Windows did not accept the rule for direct traffic'};[pscustomobject]@{State='Leak-shield active';Code='LEAKSHIELD_ON';LeakShieldActive=$true;Rules=@($lsRes.Rules)}};'killswitch-vpnshield'{$vs=Install-ClaudeVpnShieldRules;[pscustomobject]@{State='Leak-shield active except through the VPN';Code='LEAKSHIELD_VPN';LeakShieldActive=$true;Rules=@($vs.Rules);Adapters=@($vs.Adapters)}};'killswitch-unlock'{$removed=Remove-ClaudeKillSwitchRules;[pscustomobject]@{State='Kill-switch unlocked';Code='KILLSWITCH_UNLOCKED';KillSwitchActive=$false;Removed=$removed}};'killswitch-unshield'{$removed=Remove-ClaudeLeakShieldRules;[pscustomobject]@{State='Leak-shield off';Code='LEAKSHIELD_OFF';LeakShieldActive=$false;Removed=$removed}};'killswitch-off'{$removed=(Remove-ClaudeKillSwitchRules)+(Remove-ClaudeLeakShieldRules);[pscustomobject]@{State='Kill-switch off';Code='KILLSWITCH_OFF';KillSwitchActive=$false;LeakShieldActive=$false;Removed=$removed;Status=(Get-Status)}}}
 }finally{if($lock){$lock.Dispose()}}
}
if($ReadOnlySession) {
 # No generic dispatcher or script input: this non-admin reader can only take
 # a fresh prepare observation. The sole native writer remains Invoke-Engine.
 if($LibraryOnly -or (Test-Admin) -or $Action -ne 'prepare' -or $Autostart -or $ReadSessionId -notmatch '^[a-f0-9]{32}$'){throw 'READ_SESSION_REFUSED'}
 [Console]::InputEncoding=[Text.UTF8Encoding]::new($false)
 [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
 $sequence=0L
 while($true) {
  # Bound requests before allocation: nonce + colon + Int64 decimal + LF.
  $inputLine=[Text.StringBuilder]::new()
  while($true){$ch=[Console]::In.Read();if($ch -lt 0){if($inputLine.Length -eq 0){exit 0}else{throw 'READ_SESSION_TRUNCATED'}};if($ch -eq 10){break};if($inputLine.Length -ge 64){throw 'READ_SESSION_INPUT_LIMIT'};[void]$inputLine.Append([char]$ch)}
  $sequence++
  if($inputLine.ToString() -cne ($ReadSessionId+':'+$sequence.ToString([Globalization.CultureInfo]::InvariantCulture))){throw 'READ_SESSION_IDENTITY_CHANGED'}
  # One-shot reader semantics: no journal reference/generation survives a request.
  $script:JournalExpected=$null;$script:JournalGeneration=0L;$script:JournalReferencePath=$null
  $snapshot=Get-AssistedContext
  $reply=[ordered]@{Session=$ReadSessionId;Sequence=$sequence;Snapshot=$snapshot}|ConvertTo-Json -Depth 16 -Compress
  if([Text.Encoding]::UTF8.GetByteCount($reply) -gt 262144){throw 'READ_SESSION_OUTPUT_LIMIT'}
  [Console]::Out.WriteLine($reply);[Console]::Out.Flush()
 }
}
if(!$LibraryOnly){
 try {Invoke-Engine | ConvertTo-Json -Depth 12;exit 0}catch{[pscustomobject]@{State='Failed (restorable)';Code=$_.Exception.Message;ActiveProfile=(Get-ActiveProfileName);SystemChanges='Use --restore if an ownership journal is present'} | ConvertTo-Json -Depth 3;exit 1}
}
