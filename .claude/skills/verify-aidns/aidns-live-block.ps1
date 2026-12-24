# Real Windows Firewall, throwaway program (a renamed curl). Needs one admin prompt; start it only when the user agreed.
# Never touches Claude: every test rule is named AIDNSTEST-*, names only the throwaway program, and is removed at the end.
# Never addresses Anthropic: the target is https://example.com/.
param([string]$Out='',[string]$TestExe='',[switch]$Elevated)
$ErrorActionPreference='Stop'
if(!$Out){throw 'Give -Out <evidence folder>'}
New-Item -ItemType Directory -Force -Path $Out | Out-Null;$Out=(Resolve-Path $Out).Path;$log=Join-Path $Out 'live-block.txt'
if(!$Elevated){
 if($TestExe){& $TestExe --emergency-script (Join-Path $Out 'aidns-blocktest.exe') | Out-File (Join-Path $Out 'emergency.txt') -Encoding utf8}
 Remove-Item $log -ErrorAction SilentlyContinue
 $p=Start-Process powershell.exe -Verb RunAs -WindowStyle Hidden -PassThru -ArgumentList '-NoProfile','-ExecutionPolicy','Bypass','-File',('"'+$PSCommandPath+'"'),'-Out',('"'+$Out+'"'),'-Elevated'
 if(!$p.WaitForExit(150000)){Write-Output 'FAIL live-block: no answer in 150 s';exit 1}
 Get-Content -LiteralPath $log -Encoding utf8
 if((Select-String -LiteralPath $log -Pattern '^FAIL' -Quiet) -or !(Select-String -LiteralPath $log -Pattern '^DONE' -Quiet)){exit 1}
 exit 0
}
function Say($t){Add-Content -LiteralPath $log -Value $t -Encoding utf8}
function Check($ok,$t){Say ($(if($ok){'PASS '}else{'FAIL '})+$t)}
$dummy=Join-Path $Out 'aidns-blocktest.exe';Copy-Item "$env:SystemRoot\System32\curl.exe" $dummy -Force
function Net($exe){$ErrorActionPreference='Continue';$c=& $exe -4 -s -o NUL -m 8 -w '%{http_code}' https://example.com/ 2>$null;[string]$c -eq '200'}
function Clean {Get-NetFirewallRule -Name 'AIDNSTEST-*' -ErrorAction SilentlyContinue | Remove-NetFirewallRule}
$rule=@{Direction='Outbound';Action='Block';Enabled='True';Profile='Any';Protocol='Any';Program=$dummy;ErrorAction='Stop'}
try{
 Clean
 $via=@(Find-NetRoute -RemoteIPAddress '1.1.1.1')[0].InterfaceIndex;$here=Get-NetAdapter -InterfaceIndex $via;$rest=@(Get-NetAdapter | Where-Object {$_.ifIndex -ne $via} | ForEach-Object {[Management.Automation.WildcardPattern]::Escape($_.Name)})
 Check (Net $dummy) 'before: the throwaway program is online'
 New-NetFirewallRule -Name 'AIDNSTEST-1' -DisplayName 'AIDNSTEST' @rule | Out-Null
 Check (!(Net $dummy)) 'program rule: blocked';Check (Net "$env:SystemRoot\System32\curl.exe") 'program rule: other programs stay online';Clean
 New-NetFirewallRule -Name 'AIDNSTEST-2' -DisplayName 'AIDNSTEST' -InterfaceAlias $here.Name @rule | Out-Null
 $text=(Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules').'AIDNSTEST-2';Say "     $text"
 Check ($text -match [regex]::Escape($here.InterfaceGuid)) 'adapter rule: the registry names the adapter the way AI DNS reads it'
 Check (!(Net $dummy)) 'adapter rule on the adapter in use (what a dropped VPN falls back to): blocked';Clean
 if($rest.Count){New-NetFirewallRule -Name 'AIDNSTEST-3' -DisplayName 'AIDNSTEST' -InterfaceAlias $rest @rule | Out-Null;Check (Net $dummy) 'adapter rule on the other adapters only: still online';Clean}
 $em=Join-Path $Out 'emergency.txt'
 if(Test-Path $em){
  # The second way to block, as the app builds it, with test names and documentation addresses (RFC 5737/3849).
  $t=[IO.File]::ReadAllText($em).Trim([char]0xFEFF).Replace('CLAUDEDNS-','AIDNSTEST-').Replace("-Group 'Claude DNS'",'').Replace("'160.79.104.0/23','35.190.46.17','34.54.194.141'","'192.0.2.0/24'").Replace("'2607:6bc0::/48','2600:1901:0:b25e::'","'2001:db8::/32'")
  if($t -match '160\.79|2607:6bc0|CLAUDEDNS'){Check $false 'second way: could not be made harmless, not run'}else{
   Invoke-Expression $t;$n=@(Get-NetFirewallRule -Name 'AIDNSTEST-*').Count
   Check ($n -eq 3 -and !(Net $dummy)) "second way to block: $n rules, blocked";Get-NetFirewallRule -Name 'AIDNSTEST-KillSwitch-*' | Disable-NetFirewallRule
   Check (Net $dummy) 'second way: a rule switched off lets it out';Invoke-Expression $t;Check (!(Net $dummy)) 'second way again: switches the rule back on';Clean
  }}
 Check (Net $dummy) 'after: online again'
}catch{Say "FAIL $($_.Exception.Message)"}
finally{Clean;Remove-Item $dummy -Force -ErrorAction SilentlyContinue;Check (@(Get-NetFirewallRule -Name 'AIDNSTEST-*' -ErrorAction SilentlyContinue).Count -eq 0) 'no test rules left';Say 'DONE'}
