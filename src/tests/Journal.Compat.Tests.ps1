param([Parameter(Mandatory=$true)][string]$ScratchPath,[ValidateSet('Main','Produce','Consume')][string]$Mode='Main',[string]$AppPath='',[string]$LegacyPath='',[string]$SnapshotFile='')
# JC-1: every journal the current engine leaves on disk, at every commit and every crash checkpoint, must be readable AND restorable
# by the released 1.1.0 engine (fixtures\release-1.1.0). Produce runs the current src\app\Engine.ps1, Consume runs the 1.1.0 copy,
# each in its own Windows PowerShell process, both with the in-memory cmdlet mocks of Engine.Tests.ps1 (no Windows state is touched).
# Accepted restore outcomes for 1.1.0: RESTORED (no owned rule left, Phase Restored) or RETAINED_PENDING (DOH_OWNERSHIP_UNCERTAIN:
# a DoH registration in Pending stays by design). STATE_INVALID, OWNED_RULE_CHANGED or any other error is a JC-1 failure.
$ErrorActionPreference='Stop'
$here=$PSScriptRoot
if(!$AppPath){$AppPath=Join-Path $here '..\app'};$AppPath=(Resolve-Path $AppPath).Path
if(!$LegacyPath){$LegacyPath=Join-Path $here 'fixtures\release-1.1.0'};$LegacyPath=(Resolve-Path $LegacyPath).Path

# The mock declarations of Engine.Tests.ps1 (everything before its first test), with Engine.ps1 dot-sourced from $engineDir.
function Get-MockHarness([string]$engineDir){
 $text=Get-Content -LiteralPath (Join-Path $AppPath 'Engine.Tests.ps1') -Raw -Encoding UTF8
 $first=[regex]::Match($text,'(?m)^Reset-Mocks\r?$');if(!$first.Success){throw 'Engine.Tests.ps1 mock boundary missing'}
 $script:HarnessEngineDir=$engineDir
 return [scriptblock]::Create($text.Substring(0,$first.Index).Replace('$PSScriptRoot','$script:HarnessEngineDir'))
}

# run_engine_ps_tests.ps1 hands its tripwire to the child processes: an unmocked mutation throws there too.
if($Mode -ne 'Main' -and $env:AGDNS_ENGINE_TRIPWIRE){. $env:AGDNS_ENGINE_TRIPWIRE}

if($Mode -eq 'Produce'){
 . (Get-MockHarness $AppPath) -ScratchPath $ScratchPath
 $script:Snaps=New-Object Collections.ArrayList;$script:Scenario=''
 function Add-Snap([string]$Label){
  $journal=if(Test-Path -LiteralPath $script:StatePath){[IO.File]::ReadAllText($script:StatePath)}else{$null}
  [void]$script:Snaps.Add([pscustomobject]@{Scenario=$script:Scenario;Label=$Label;Journal=$journal;Rules=(ConvertTo-Json -InputObject @($script:FakeRules) -Depth 6 -Compress);Doh=(ConvertTo-Json -InputObject @($script:FakeDoh) -Depth 6 -Compress)})
 }
 function Invoke-EngineCheckpoint([string]$Phase){Add-Snap ('checkpoint:'+$Phase)}
 $script:OriginalSave=${function:Save-State}
 function Save-State($State){& $script:OriginalSave $State;Add-Snap ('commit:'+$State.Phase)}
 $defaultServers=$script:Servers;$defaultTemplate=$script:Template
 # Journals as the program writes them: with the fields 1.2 adds (Generation, WriterVersion), which 1.1.0 must tolerate.
 if(Test-Path function:Test-NewerWriter){$script:WriterVersion='1.2.0'}
 function Use-Default {$script:Servers=$defaultServers;$script:Template=$defaultTemplate;$script:ProfileName=''}
 function Run([string]$Name,[scriptblock]$Body){$script:Scenario=$Name;Use-Default;try{& $Body}catch{Add-Snap ('error:'+$_.Exception.Message.Split(':')[0])}}
 Run 'fresh-enable-then-restore' {Reset-Mocks;Enable-State $true $false | Out-Null;Restore-State (Read-State) | Out-Null}
 Run 'crash-after-rule-rollback' {Reset-Mocks;$script:FailAfterRule=$true;Enable-State $true $false | Out-Null}
 Run 'second-doh-fails-rollback' {Reset-Mocks;$script:FailDohAt=2;Enable-State $true $false | Out-Null}
 Run 'profile-switch' {
  Reset-Mocks;Enable-State $true $false | Out-Null
  $script:Servers=@('195.133.25.16','212.109.195.93');$script:Template='https://dns.comss.one/dns-query';$script:ProfileName='dns.comss.one'
  Enable-State $true $false | Out-Null;Restore-State (Read-State) | Out-Null
 }
 Run 'shared-doh' {
  Reset-Mocks;$script:FakeDoh=@([pscustomobject]@{ServerAddress=$script:Servers[0];DohTemplate=$script:Template;AllowFallbackToUdp=$false;AutoUpgrade=$true})
  Enable-State $true $false | Out-Null;Restore-State (Read-State) | Out-Null
 }
 Run 'legacy-schema1-restore' {
  Reset-Mocks;Enable-State $true $false | Out-Null
  $s=Get-Content -LiteralPath $script:StatePath -Raw -Encoding UTF8 | ConvertFrom-Json
  foreach($n in 'LeaseVersion','LeaseManaged','Leases'){$s.PSObject.Properties.Remove($n)};$s.Schema=1
  [IO.File]::WriteAllText($script:StatePath,($s | ConvertTo-Json -Depth 10),[Text.UTF8Encoding]::new($false));Add-Snap 'fixture:schema1-active'
  Restore-State (Read-State) | Out-Null
 }
 # v1.2.0 S02-T08: a restore that could remove only some owned rules leaves Restoring + RestoreFailures; 1.1.0 must finish it.
 $script:FailRemoveName=$null;$script:MockRemoveRule=${function:Remove-DnsClientNrptRule}
 function Remove-DnsClientNrptRule {param($Name,[switch]$Force,$ErrorAction);if($script:FailRemoveName -and $Name -eq $script:FailRemoveName){throw 'SIMULATED_REMOVE_FAILURE'};& $script:MockRemoveRule -Name $Name -Force:$Force -ErrorAction $ErrorAction}
 Run 'restore-one-rule-fails' {
  Reset-Mocks;Enable-State $true $false | Out-Null
  $script:FailRemoveName=$script:FakeRules[0].Name
  try{Restore-State (Read-State) | Out-Null}catch{Add-Snap ('error:'+$_.Exception.Message.Split(':')[0])}finally{$script:FailRemoveName=$null}
  Restore-State (Read-State) | Out-Null
 }
 ConvertTo-Json -InputObject @($script:Snaps) -Depth 6 | Set-Content -LiteralPath $SnapshotFile -Encoding UTF8
 'PRODUCED '+$script:Snaps.Count
 return
}

if($Mode -eq 'Consume'){
 . (Get-MockHarness $LegacyPath) -ScratchPath $ScratchPath
 function Invoke-EngineCheckpoint([string]$Phase){}
 # Windows PowerShell 5.1 emits a parsed JSON array as ONE pipeline object; assigning first and enumerating the variable unrolls it.
 function From-JsonArray([string]$Text){$v=ConvertFrom-Json -InputObject $Text;return @($v | ForEach-Object {$_})}
 $snaps=From-JsonArray (Get-Content -LiteralPath $SnapshotFile -Raw -Encoding UTF8)
 $script:Tests=0;$fails=0;$retained=0;$checked=0
 foreach($snap in $snaps){
  if($null -eq $snap.Journal){continue}
  $checked++;$id=$snap.Scenario+' / '+$snap.Label
  Reset-Mocks;[IO.Directory]::CreateDirectory($script:Root) | Out-Null
  [IO.File]::WriteAllText($script:StatePath,$snap.Journal,[Text.UTF8Encoding]::new($false))
  $script:FakeRules=From-JsonArray $snap.Rules;$script:FakeDoh=From-JsonArray $snap.Doh
  try{$s=Read-State}catch{Write-Output ('FAIL JC-1(a) 1.1.0 Read-State rejects '+$id+' :: '+$_.Exception.Message);$fails++;continue}
  if($s.Phase -eq 'Restored'){Write-Output ('PASS '+$id+' :: readable, Restored');$script:Tests++;continue}
  $owner='AgDns:'+$s.Owner
  try{
   Restore-State $s | Out-Null
   $left=@($script:FakeRules | Where-Object {$_.Comment -eq $owner}).Count
   if((Read-State).Phase -ne 'Restored' -or $left -ne 0){Write-Output ('FAIL JC-1(b) '+$id+' :: restore ended in '+(Read-State).Phase+' with '+$left+' owned rule(s)');$fails++;continue}
   Write-Output ('PASS '+$id+' :: readable, restored by 1.1.0');$script:Tests++
  }catch{
   $m=$_.Exception.Message
   if($m -like 'DOH_OWNERSHIP_UNCERTAIN*'){Write-Output ('PASS '+$id+' :: readable, 1.1.0 retains Pending DoH by design');$retained++;$script:Tests++}
   else{Write-Output ('FAIL JC-1(b) 1.1.0 cannot restore '+$id+' :: '+$m);$fails++}
  }
 }
 Write-Output ('CONSUMED '+$checked+' FAILS '+$fails+' RETAINED '+$retained)
 if($fails -ne 0){exit 1}
 return
}

# Main: Produce with the current engine, Consume with 1.1.0, one process each.
. (Join-Path $here '..\tools\BoundedProcess.ps1')
$scratchFull=[IO.Path]::GetFullPath($ScratchPath)
if(Test-Path -LiteralPath $scratchFull){throw 'SCRATCH_EXISTS: give a fresh -ScratchPath'}
New-Item -ItemType Directory -Path $scratchFull | Out-Null
$snapFile=Join-Path $scratchFull 'snapshots.json'
$self=$PSCommandPath
function Step([string]$mode,[string]$sub){
 $argl='-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "'+$self+'" -Mode '+$mode+' -ScratchPath "'+(Join-Path $scratchFull $sub)+'" -AppPath "'+$AppPath+'" -LegacyPath "'+$LegacyPath+'" -SnapshotFile "'+$snapFile+'"'
 $r=Invoke-BoundedProcess -FilePath (Get-WindowsPowerShellPath) -Arguments $argl -WorkingDirectory $scratchFull -TimeoutMilliseconds 240000 -WindowsPowerShell
 return [pscustomobject]@{Exit=$r.ExitCode;Text=([string]$r.Stdout+[string]$r.Stderr+[string]$r.Error)}
}
$p=Step 'Produce' 'produce';$p.Text
if($p.Exit -ne 0 -or $p.Text -notmatch 'PRODUCED (\d+)'){'FAIL producer did not finish';exit 1}
$c=Step 'Consume' 'consume';$c.Text
$m=[regex]::Match($c.Text,'CONSUMED (\d+) FAILS (\d+)')
$passed=@([regex]::Matches($c.Text,'(?m)^PASS ')).Count
if($c.Exit -ne 0 -or !$m.Success -or [int]$m.Groups[2].Value -ne 0 -or [int]$m.Groups[1].Value -lt 1){'FAIL JC-1';exit 1}
'JOURNAL_COMPAT_PASS '+$passed
