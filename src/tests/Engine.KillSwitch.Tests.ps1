# The block steps exactly as the engine runs them (StrictMode, ErrorAction Stop), with the firewall commands replaced in this
# process only. Regression: v2.3.3 failed every block with "ClaudeExeCache is not set".
param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'))
$fail=0
function Check($ok,$name){if($ok){"PASS $name"}else{$script:fail++;"FAIL $name"}}
. (Join-Path $AppPath 'Engine.ps1') -LibraryOnly
Set-StrictMode -Version 2;$ErrorActionPreference='Stop'
$script:fw=@{}
function New-NetFirewallRule {param($Name,$DisplayName,$Group,$Direction,$Action,$Enabled,$Profile,$Protocol,$RemoteAddress,$Program,$RemotePort) $script:fw[$Name]="|Active=TRUE|"+(@($RemoteAddress) -join '|')+"|$Program|"}
function Remove-NetFirewallRule {[CmdletBinding()]param($Name) $script:fw.Remove($Name)}
function Get-OwnFirewallRules([string]$Prefix){@(foreach($n in @($script:fw.Keys)){if($n -like ($Prefix+'*')){[pscustomobject]@{Name=$n;DisplayName='';Active=$true;Text=$script:fw[$n]}}})}
function Reset-ClaudeConnections {0}
$dummy=Join-Path $env:SystemRoot 'System32\curl.exe'
function Count($p){@(Get-OwnFirewallRules $p).Count}
$body=[regex]::Match([IO.File]::ReadAllText((Join-Path $AppPath 'Engine.ps1')),'(?m)^\s*switch\(\$Action\)\{.*$').Value
Check ($body.Length -gt 0) 'the engine dispatcher was found'
$KillSwitchPaths=$dummy
function Step($a){$Action=$a;$part=[regex]::Match($body,"'"+$a+"'(\{(?>[^{}]+|(?<o>\{)|(?<-o>\}))*(?(o)(?!))\})").Groups[1].Value;if(!$part){throw "no step $a"};& ([scriptblock]::Create($part.Substring(1,$part.Length-2)))}
$r=Step 'killswitch-lock'
Check ($r.KillSwitchActive -and (Count 'CLAUDEDNS-KillSwitch-') -ge 1 -and (Count 'CLAUDEDNS-LeakShield-') -ge 3) 'lock: installs the block and the leak-shield'
$n=$script:fw.Count;$r=Step 'killswitch-lock';Check ($script:fw.Count -eq $n) 'lock again: nothing doubled'
$r=Step 'killswitch-refresh';Check ([bool]$r.KillSwitchActive) 'refresh: stays locked'
$r=Step 'killswitch-shield';Check ((Count 'CLAUDEDNS-KillSwitch-') -eq 0 -and (Count 'CLAUDEDNS-LeakShield-') -ge 3) 'shield: removes the block, keeps the direct route closed'
$r=Step 'killswitch-lock';$r=Step 'killswitch-unshield';Check ((Count 'CLAUDEDNS-KillSwitch-') -ge 1 -and (Count 'CLAUDEDNS-LeakShield-') -eq 0) 'unshield: keeps the block'
exit $fail
