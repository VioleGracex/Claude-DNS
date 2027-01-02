# The block steps exactly as the engine runs them (StrictMode, ErrorAction Stop), with every firewall, adapter and route command
# replaced in this process only: nothing on this PC changes and nothing is sent. Regression: v2.3.3 failed every block with
# "ClaudeExeCache is not set". Exit code = number of failures.
param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'))
$fail=0;$pass=0
function Check($ok,$name){if($ok){$script:pass++;"PASS $name"}else{$script:fail++;"FAIL $name"}}
$enginePath=Join-Path $AppPath 'Engine.ps1'
. $enginePath -LibraryOnly
Set-StrictMode -Version 2;$ErrorActionPreference='Stop'
$text=[IO.File]::ReadAllText($enginePath)

# ---- the script itself
$perr=$null;$ast=[Management.Automation.Language.Parser]::ParseFile($enginePath,[ref]$null,[ref]$perr)
Check (@($perr).Count -eq 0) 'engine: no syntax errors'
# StrictMode throws on a script variable that is read before it is set. Every one must be set when the file is loaded, outside functions.
$vars=$ast.FindAll({param($n) $n -is [Management.Automation.Language.VariableExpressionAst] -and $n.VariablePath.IsScript},$true)
function InFunction($n){$p=$n.Parent;while($p){if($p -is [Management.Automation.Language.FunctionDefinitionAst]){return $true};$p=$p.Parent};return $false}
$setAtLoad=@{}
foreach($a in $ast.FindAll({param($n) $n -is [Management.Automation.Language.AssignmentStatementAst]},$true)){if(!(InFunction $a)){foreach($v in $a.Left.FindAll({param($n) $n -is [Management.Automation.Language.VariableExpressionAst]},$true)){$setAtLoad[($v.VariablePath.UserPath -replace '^script:','').ToLowerInvariant()]=1}}}
foreach($p in $ast.ParamBlock.Parameters){$setAtLoad[$p.Name.VariablePath.UserPath.ToLowerInvariant()]=1}
$never=@($vars | ForEach-Object {($_.VariablePath.UserPath -replace '^script:','').ToLowerInvariant()} | Sort-Object -Unique | Where-Object {!$setAtLoad.ContainsKey($_) -and $text -notmatch ('Test-Path variable:script:'+$_)})
Check ($never.Count -eq 0) ('engine: every script variable is set at load'+$(if($never.Count){' - missing: '+($never -join ', ')}))
$body=[regex]::Match($text,'(?m)^\s*switch\(\$Action\)\{.*$').Value
Check ($body.Length -gt 0) 'the engine dispatcher was found'
$valid=[regex]::Match($text,"ValidateSet\(('status'[^)]*)\)\]\[string\]\`$Action").Groups[1].Value
$steps=@([regex]::Matches($valid,"'(killswitch-[a-z]+)'") | ForEach-Object {$_.Groups[1].Value})
Check ($steps.Count -ge 6) ('engine: firewall steps '+($steps -join ', '))
foreach($s in $steps){Check ([regex]::Matches($text,"'"+$s+"'").Count -ge 5) "${s}: accepted, run, needs admin and takes the lock file"}
$programPath=Join-Path $AppPath 'Program.cs';$program=if(Test-Path -LiteralPath $programPath){[IO.File]::ReadAllText($programPath)}else{''}
$listed=[regex]::Match($program,'KillSwitchActions=\{([^}]*)\}').Groups[1].Value
if($listed){Check ((@($steps | Sort-Object) -join ',') -eq (@([regex]::Matches($listed,'killswitch-[a-z]+') | ForEach-Object {$_.Value} | Sort-Object) -join ',')) 'the program and the engine know the same steps'}

# ---- a stand-in firewall
$script:fw=@{};$script:refuse='';$script:minDirect=99;$script:resets=0
function New-NetFirewallRule {[CmdletBinding()]param($Name,$DisplayName,$Group,$Direction,$Action,$Enabled,$Profile,$Protocol,$RemoteAddress,$Program,$RemotePort,$InterfaceAlias)
 if($script:refuse -and $Name -like $script:refuse){throw "Access denied: $Name"}
 if($Action -ne 'Block' -or $Direction -ne 'Outbound' -or $Profile -ne 'Any' -or [string]$Enabled -ne 'True'){throw "weak rule $Name"}
 if($script:fw.ContainsKey($Name)){throw "exists: $Name"}
 $script:fw[$Name]=@{On=$true;Text="|Active=TRUE|"+(@($RemoteAddress) -join '|')+"|$Program|IF="+(@($InterfaceAlias) -join ',')+'|';If=@($InterfaceAlias)}}
function Remove-NetFirewallRule {[CmdletBinding()]param($Name) $script:fw.Remove($Name);Watch}
function Get-OwnFirewallRules([string]$Prefix){@(foreach($n in @($script:fw.Keys)){if($n -like ($Prefix+'*')){[pscustomobject]@{Name=$n;DisplayName='';Active=$script:fw[$n].On;Text=$script:fw[$n].Text}}})}
function Reset-ClaudeConnections {$script:resets++;0}
function Get-Status {[pscustomobject]@{Active=$script:bridge;State='x'}}
$script:route=20
function Find-NetRoute {[CmdletBinding()]param($RemoteIPAddress) if(!$script:route){throw 'no route'};[pscustomobject]@{InterfaceIndex=$script:route}}
function Get-NetAdapter {[CmdletBinding()]param() @([pscustomobject]@{Name='Wi-Fi';ifIndex=8;HardwareInterface=$true},[pscustomobject]@{Name='Ethernet [2]';ifIndex=17;HardwareInterface=$true},[pscustomobject]@{Name='MyVPN';ifIndex=20;HardwareInterface=$false})}
$script:watch=$false;$script:gap=$false
function OwnLineClosed {foreach($f in '4','6'){if(!(@(Get-OwnFirewallRules "CLAUDEDNS-LeakShield-DirectIPv$f" | Where-Object Active).Count) -and !(@(Get-OwnFirewallRules "CLAUDEDNS-LeakShield-Vpn$f-" | Where-Object Active).Count)){return $false}};$true}
function Watch {if($script:watch -and !(OwnLineClosed)){$script:gap=$true}}
$dummy=@((Join-Path $env:SystemRoot 'System32\curl.exe'),(Join-Path $env:SystemRoot 'System32\where.exe'))
# Only the two stand-in programs: the tests do not depend on what is installed here.
function Discover-AdminClaudeExecutables([string[]]$HintPaths=@()){$script:ClaudeExeCache=$dummy;@($script:ClaudeExeCache)}
$realDiscover=[regex]::Match($text,'(?ms)^function Discover-AdminClaudeExecutables.*?^\}').Value
$KillSwitchPaths=$dummy -join '|';$script:bridge=$false
function Locks {@(Get-OwnFirewallRules 'CLAUDEDNS-KillSwitch-' | Where-Object Active).Count}
function Full {@(Get-OwnFirewallRules 'CLAUDEDNS-LeakShield-DirectIPv' | Where-Object Active).Count -eq 2}
function Vpn {@(Get-OwnFirewallRules 'CLAUDEDNS-LeakShield-Vpn' | Where-Object Active)}
function Step($a){$Action=$a;$part=[regex]::Match($body,"'"+$a+"'(\{(?>[^{}]+|(?<o>\{)|(?<-o>\}))*(?(o)(?!))\})").Groups[1].Value;if(!$part){throw "no step $a"};& ([scriptblock]::Create($part.Substring(1,$part.Length-2)))}
function Try-Step($a){try{$r=Step $a;[pscustomobject]@{Ok=$true;R=$r;Error=''}}catch{[pscustomobject]@{Ok=$false;R=$null;Error=$_.Exception.Message}}}
function Put($state){
 $script:fw=@{};$script:refuse='';$script:route=20
 if($state -match 'lock'){[void](Install-ClaudeKillSwitchRules $dummy)}
 if($state -match 'full'){[void](Install-ClaudeLeakShieldRules $dummy)}
 if($state -match 'vpn'){[void](Install-ClaudeVpnShieldRules)}
 if($state -match 'off'){foreach($n in @($script:fw.Keys)){$script:fw[$n].On=$false;$script:fw[$n].Text=$script:fw[$n].Text -replace 'Active=TRUE','Active=FALSE'}}
}
# The finder of Claude programs runs for real once: this is where v2.3.3 failed.
& {Invoke-Expression ($realDiscover -replace 'function Discover-AdminClaudeExecutables','function Real-Discover');$script:RealOk=$false;try{$script:RealFound=@(Real-Discover $dummy);$script:RealOk=$script:RealFound.Count -ge 2}catch{$script:RealErr=$_.Exception.Message}}
Check $script:RealOk ('finding Claude programs works under StrictMode'+$(if(!$script:RealOk){' - '+$script:RealErr}))

# ---- rules AI DNS made through Windows' own interface carry an id of Windows; the engine must know, count and remove them
$tail='|EmbedCtxt=Claude DNS|';$head='v2.33|Action=Block|Active=TRUE|Dir=Out|'
$sha=[Security.Cryptography.SHA256]::Create();$tag=([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes('c:\a\claude.exe'))) -replace '-','').Substring(0,12)
Check ((Get-OwnRuleName '{1}' ($head+'App=C:\A\Claude.exe|Name=Claude DNS Kill-Switch (Claude.exe)'+$tail)) -eq ('CLAUDEDNS-KillSwitch-'+$tag)) 'rule by id: lock recognised, same name as the engine gives'
Check ((Get-OwnRuleName '{1}' ($head+'Protocol=17|RPort=443|App=C:\A\claude.exe|Name=Claude DNS Leak-Shield QUIC UDP/443 (claude.exe)'+$tail)) -eq ('CLAUDEDNS-LeakShield-QUIC-'+$tag)) 'rule by id: QUIC recognised'
foreach($v in '4','6'){Check ((Get-OwnRuleName '{1}' ($head+"Name=Claude DNS Leak-Shield (Direct Anthropic IPv$v Block)"+$tail)) -eq "CLAUDEDNS-LeakShield-DirectIPv$v") "rule by id: direct IPv$v recognised"}
Check (!(Get-OwnRuleName '{1}' ($head+'Name=Claude DNS Kill-Switch (x)|')) -and !(Get-OwnRuleName '{1}' ('v2.33|Action=Allow|Active=TRUE|Dir=Out|Name=Claude DNS Kill-Switch (x)'+$tail))) 'rule by id: a rule of somebody else is never taken for ours'
Check ((Get-OwnRuleId ([pscustomobject]@{Name='CLAUDEDNS-KillSwitch-X';Id='{1}'})) -eq '{1}' -and [regex]::Matches($text,'Remove-NetFirewallRule -Name \$r\.Name').Count -eq 0) 'rule by id: removed by its real id'
# ---- every step from every starting point
$canVpn=$steps -contains 'killswitch-vpnshield'
$states=@('empty','lock','full','lock+full','lock+full off')+$(if($canVpn){'vpn','lock+vpn','vpn off'})
foreach($st in $states){
 foreach($s in $steps){
  foreach($br in $false,$true){
   $script:bridge=$br;$e='';try{Put $st}catch{$e=$_.Exception.Message}
   $locksBefore=Locks;$closedBefore=OwnLineClosed;$script:gap=$false;$script:watch=$closedBefore -and $s -notin 'killswitch-off','killswitch-unshield'
   if($e){Check $false "$s from ${st}: could not start - $e";continue}
   $t=Try-Step $s;$script:watch=$false;$ok=$t.Ok;$why=$t.Error
   if($ok){switch($s){
    'killswitch-lock'{$ok=(Locks) -eq 2 -and (Full) -and $t.R.KillSwitchActive}
    'killswitch-on'{$ok=(Full) -and $(if($br){(Locks) -eq 0}else{(Locks) -eq 2})}
    'killswitch-off'{$ok=$script:fw.Count -eq 0}
    'killswitch-shield'{$ok=(Full) -and (Locks) -eq $locksBefore -and @(Vpn).Count -eq 0}
    'killswitch-vpnshield'{$ok=!(Full) -and @(Vpn).Count -eq 2 -and (Locks) -eq $locksBefore -and @($script:fw[(Vpn)[0].Name].If) -contains 'Wi-Fi' -and @($script:fw[(Vpn)[0].Name].If) -notcontains 'MyVPN'}
    'killswitch-unshield'{$ok=@(Get-OwnFirewallRules 'CLAUDEDNS-LeakShield-').Count -eq 0 -and (Locks) -eq $locksBefore}
    'killswitch-unlock'{$ok=(Locks) -eq 0 -and (OwnLineClosed) -eq $closedBefore}
    'killswitch-refresh'{$ok=(Locks) -eq $locksBefore}
   }}
   if($script:gap){$ok=$false;$why='direct traffic was open for a moment'}
   Check $ok ("$s from $st"+$(if($br){', bridge on'})+$(if(!$ok){" - $why locks=$(Locks) full=$(Full)"}))
  }
 }
}
if($canVpn){
 # ---- when Windows refuses a rule
 $script:bridge=$false
 $curl='CLAUDEDNS-KillSwitch-*';Put 'empty';$script:refuse=$curl;$t=Try-Step 'killswitch-lock'
 Check (!$t.Ok -and (Full)) 'lock refused for the programs: direct traffic is still closed, and the step says it failed'
 Put 'lock';$first=@($script:fw.Keys)[0];Put 'empty';$script:refuse=$first;$t=Try-Step 'killswitch-lock'
 Check (!$t.Ok -and (Locks) -eq 1 -and (Full)) 'one program refused: the other one is blocked, and the step says it failed'
 foreach($f in 'DirectIPv4','DirectIPv6'){
  Put 'lock';$script:refuse="CLAUDEDNS-LeakShield-$f"
  foreach($s in 'killswitch-lock','killswitch-shield'){$t=Try-Step $s;Check (!$t.Ok -and (Locks) -eq 2) "$s with $f refused: says it failed, the lock stays"}
  $script:bridge=$true;$t=Try-Step 'killswitch-on';Check ((Locks) -eq 2) "bridge on with $f refused: the lock stays";$script:bridge=$false
  $KillSwitch=$true;Open-ClaudeBehindShield;Check ((Locks) -eq 2) "bridge enabled with $f refused: the lock stays"
 }
 $KillSwitch=$true;Put 'lock';Open-ClaudeBehindShield;Check ((Locks) -eq 0 -and (Full)) 'bridge enabled: the lock goes once direct traffic is closed'
 Put 'full';$script:refuse='CLAUDEDNS-LeakShield-Vpn*';$t=Try-Step 'killswitch-vpnshield';Check (!$t.Ok -and (Full)) 'VPN rule refused: everything stays closed'
 # ---- when there is no VPN after all
 foreach($r in 8,0){Put 'vpn';$script:route=$r;$t=Try-Step 'killswitch-vpnshield';Check (!$t.Ok -and (Full)) "VPN rule asked for without a VPN (route $r): closes everything instead"}
 # ---- nothing may drop the lock before the shield is known to be there
 Check ($text -notmatch 'Sync-ClaudeLeakShieldForActiveBridge;?\s*\[void\]\(Remove-ClaudeKillSwitchRules\)') 'engine: no path removes the lock without checking the shield'
 # ---- AI DNS's own connections: each place that opens one is known. A new one must be looked at and go through AnthropicRoute.
 $known=@{'AnthropicRoute.cs'=1;'AppProbe.cs'=1;'Benchmark.cs'=1;'Broker.cs'=1;'ClaudeLocationGuard.cs'=1;'ConflictResolver.cs'=1;'ElevatedStartup.cs'=1;'LiveCatalog.cs'=1;'MainForm.AppDetail.cs'=1;'NetRepair.cs'=1;'Network.cs'=1;'Probing.cs'=1;'Program.cs'=1;'PublicNodes.cs'=1;'ScenarioProbes.cs'=1;'SiteDoctor.cs'=1;'SubFetch.cs'=1;'TgProxyManager.cs'=1;'TgRoutes.cs'=1;'UpdateChecker.cs'=1;'Zapret.cs'=1}
 $opens='ConnectAsync\(|\.Connect\(|new HttpClient|SocketsHttpHandler|HttpClientHandler|ClientWebSocket|QuicConnection|WebRequest'
 $new=@(Get-ChildItem -LiteralPath $AppPath -Filter '*.cs' | Where-Object {$_.Name -notmatch '^(OfflineTests|SyntheticScenarios|UiSurfaceCheck|BrokerTests)' -and !$known[$_.Name] -and [IO.File]::ReadAllText($_.FullName) -match $opens} | ForEach-Object {$_.Name})
 Check ($new.Count -eq 0) ('no unreviewed place that opens connections'+$(if($new.Count){': '+($new -join ', ')}))
 foreach($f in 'ClaudeLocationGuard.cs','SiteDoctor.cs','Zapret.cs','Probing.cs','ScenarioProbes.cs','Program.cs'){Check ([IO.File]::ReadAllText((Join-Path $AppPath $f)) -match 'AnthropicRoute\.(Connect|MayConnectAsync)\(') "${f}: asks AnthropicRoute before it connects"}
 $g=[IO.File]::ReadAllText((Join-Path $AppPath 'ClaudeLocationGuard.cs'))
 Check ([regex]::Matches($g,'new SocketsHttpHandler').Count -eq [regex]::Matches($g,'ConnectCallback=AnthropicRoute\.Connect\(').Count -and $g -notmatch 'HttpClientHandler') 'location check: every web client goes through AnthropicRoute'
}
"ENGINE_BLOCK pass=$pass fail=$fail"
exit $fail
