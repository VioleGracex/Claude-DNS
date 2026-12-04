param([Parameter(Mandatory=$true)][string]$ScratchPath,[string]$AppPath='')
# S02 (v1.2.0): restore continues over owned rules and keeps DoH untouched until none is left; an elevation approved too late changes
# nothing; the apply receipt carries the engine's own context revision (P2-B fast path). Mock boundary of Engine.Tests.ps1, real journal IO.
$ErrorActionPreference='Stop'
if(!$AppPath){$AppPath=Join-Path $PSScriptRoot '..\app'};$AppPath=(Resolve-Path $AppPath).Path
$harness=Get-Content -LiteralPath (Join-Path $AppPath 'Engine.Tests.ps1') -Raw -Encoding UTF8
$first=[regex]::Match($harness,'(?m)^Reset-Mocks\r?$');if(!$first.Success){throw 'Engine.Tests.ps1 mock boundary missing'}
$script:S02AppPath=$AppPath
. ([scriptblock]::Create($harness.Substring(0,$first.Index).Replace('$PSScriptRoot','$script:S02AppPath'))) -ScratchPath $ScratchPath
function Test-Admin {return $true}   # Invoke-Engine requires an elevated run; here every mutation is mocked
# One rule removal fails while $script:FailRemoveName names it.
$script:FailRemoveName=$null;$script:MockRemoveRule=${function:Remove-DnsClientNrptRule}
function Remove-DnsClientNrptRule {param($Name,[switch]$Force,$ErrorAction);if($script:FailRemoveName -and $Name -eq $script:FailRemoveName){throw 'SIMULATED_REMOVE_FAILURE'};& $script:MockRemoveRule -Name $Name -Force:$Force -ErrorAction $ErrorAction}

# S02-T08: a rule that cannot be removed does not keep the other owned rule in place, and no DoH registration is touched.
Reset-Mocks;Enable-State $true $false | Out-Null
$owner='AgDns:'+(Read-State).Owner;$doh=@($script:FakeDoh).Count
$script:FailRemoveName=$script:FakeRules[0].Name;$kept=$script:FailRemoveName
$message='';try{Restore-State (Read-State) | Out-Null}catch{$message=$_.Exception.Message}
$s=Read-State
Check ($message -like 'OWNED_RULES_REMAIN*') 'a failed rule removal still reports OWNED_RULES_REMAIN'
Check (@($script:FakeRules | Where-Object {$_.Comment -eq $owner}).Count -eq 1 -and $script:FakeRules[0].Name -eq $kept) 'the other owned rule was removed; only the failing one is left'
Check (@($script:FakeDoh).Count -eq $doh -and @($s.Doh | Where-Object {$_.Ownership -ne 'Owned'}).Count -eq 0) 'DoH registrations stay untouched and Owned while an owned rule remains (no Relinquished leak)'
Check ($s.Phase -eq 'Restoring' -and @($s.RestoreFailures).Count -eq 1 -and $s.RestoreFailures[0].Code -eq 'OWNED_RULES_REMAIN') 'the journal stays Restoring and lists the failure'
$script:FailRemoveName=$null;Restore-State (Read-State) | Out-Null;$s=Read-State
Check ($s.Phase -eq 'Restored' -and $script:FakeRules.Count -eq 0 -and $script:FakeDoh.Count -eq 0 -and !$s.PSObject.Properties['RestoreFailures']) 'a later restore removes the rest and clears RestoreFailures'

# S02-T05: the requesting window stopped waiting; a late approval changes nothing.
Reset-Mocks;$script:TrustProxy=$true;$script:Plain=$false;$script:ExpectedRevision='';$script:Action='enable'
$script:NotAfterMs=[DateTimeOffset]::UtcNow.AddSeconds(-1).ToUnixTimeMilliseconds()
Reject {Invoke-Engine} 'ELEVATION_EXPIRED' 'an elevation approved after not-after is refused'
Check ($script:Writes -eq 0 -and !(Test-Path -LiteralPath $script:StatePath)) 'the refusal writes nothing'
$script:NotAfterMs=[DateTimeOffset]::UtcNow.AddMinutes(2).ToUnixTimeMilliseconds()
Invoke-Engine | Out-Null
Check ((Read-State).Phase -eq 'Active') 'within not-after the same request applies'
$script:Action='restore';$script:NotAfterMs=[DateTimeOffset]::UtcNow.AddSeconds(-1).ToUnixTimeMilliseconds();$writes=$script:Writes
Reject {Invoke-Engine} 'ELEVATION_EXPIRED' 'a late restore approval is refused as well'
Check ($script:Writes -eq $writes -and (Read-State).Phase -eq 'Active') 'the late restore changes nothing'
$script:NotAfterMs=0;Invoke-Engine | Out-Null
Check ((Read-State).Phase -eq 'Restored') 'without not-after (EmergencyRestore) restore runs'

# S02-T03: the receipt of a fresh apply carries the engine's own context revision right after the apply.
Reset-Mocks;$r=Enable-State $true $false
Check ($r.ContextRevision -and $r.ContextRevision -ceq (Get-AssistedContext).Revision) 'apply receipt ContextRevision equals the assisted context after the apply'
$writes=$script:Writes;$again=Enable-State $true $false
Check (!$again.PSObject.Properties['ContextRevision'] -and $script:Writes -eq $writes) 'an identical-request read-back has no ContextRevision (no fast path without a fresh verified apply)'

# S02-T01 (P2-A): the revision no longer carries the adapter list; the route to the provider is checked through the exe's own projection.
Reset-Mocks;$ctx=Get-AssistedContext
Check (!$ctx.PSObject.Properties['Network']) 'the assisted context no longer reports a raw adapter list'
$script:RouteNow='A'*64;function Get-RouteContext {return $script:RouteNow}
$script:ExpectedRevision=$ctx.Revision;$script:ExpectedUntilMs=[DateTimeOffset]::UtcNow.AddMinutes(2).ToUnixTimeMilliseconds()
$script:ExpectedRouteContext='A'*64;Assert-AssistedRoute;Check $true 'an unchanged route context passes'
$script:RouteNow='B'*64;Reject {Assert-AssistedRoute} 'ASSISTED_PREVIEW_STALE' 'a moved route to the provider is a stale preview'
$script:RouteNow=$null;Reject {Assert-AssistedRoute} 'ASSISTED_PREVIEW_STALE' 'an unreadable route context is a stale preview, never a pass'
$script:ExpectedRouteContext='not-a-hash';Reject {Assert-AssistedRoute} 'ASSISTED_PREVIEW_INVALID' 'a malformed expected route context is refused'
$script:ExpectedRouteContext='';$script:RouteNow=$null;Assert-AssistedRoute;Check $true 'without an expected route (legacy CLI) the route is not checked'
$script:RouteNow='B'*64;$script:ExpectedRouteContext='A'*64;$writes=$script:Writes
Reject {Enable-State $true $false} 'ASSISTED_PREVIEW_STALE' 'enable refuses a moved route after the provider preflight'
Check ($script:Writes -eq $writes -and !(Test-Path -LiteralPath $script:StatePath)) 'the route refusal writes nothing'
$script:ExpectedRevision='';$script:ExpectedRouteContext=''

# A changed DNS pool on the same route must not be compared to the old address-set hash.
$script:ExpectedRevision='D'*64;$script:ExpectedRouteContext='A'*64
$script:PreparedRouteDestinations=(($script:Servers -join ',')+',8.8.4.4') -split ','
function Get-RouteContext($Network,$Destinations=$null) {
 if($null -ne $Destinations){if($Script:MovedOriginal){return 'B'*64}else{return 'A'*64}}
 if(!$Network.MissingRoute){return 'C'*64}
}
$script:MovedOriginal=$false
Assert-AssistedRoute @{MissingRoute=$false}
Check $true 'a new DNS address set is allowed when original routes still match and fresh routes are known'
Reject {Assert-AssistedRoute @{MissingRoute=$true}} 'ASSISTED_PREVIEW_STALE' 'a fresh destination without usable route is rejected'
$script:MovedOriginal=$true
Reject {Assert-AssistedRoute @{MissingRoute=$false}} 'ASSISTED_PREVIEW_STALE' 'a route change to the original destination is still rejected'
$script:PreparedRouteDestinations=@();$script:ExpectedRevision='';$script:ExpectedRouteContext=''
function Get-RouteContext {return $script:RouteNow}

# B2-03: repeated admission of an unchanged mocked route hash (changed NIC snapshots are tested in C#).
Reset-Mocks;$ctx=Get-AssistedContext
$script:ExpectedRevision=$ctx.Revision;$script:ExpectedUntilMs=[DateTimeOffset]::UtcNow.AddMinutes(2).ToUnixTimeMilliseconds()
$script:ExpectedRouteContext='A'*64;$script:RouteNow='A'*64
$churnFailures=0
for($i=1;$i -le 20;$i++){
 try{Assert-AssistedRoute}catch{$churnFailures++}
}
Check ($churnFailures -eq 0) '20 repeated unchanged route context checks produce 0 false stales'

# B2-03: relevant route change under lock halts mutation with 0 writes and no journal persistence
$script:RouteNow='C'*64;$script:ExpectedRouteContext='A'*64
$writes=$script:Writes
Reject {Enable-State $true $false} 'ASSISTED_PREVIEW_STALE' 'enable halts under lock on relevant route change'
Check ($script:Writes -eq $writes -and !(Test-Path -LiteralPath $script:StatePath)) 'enable route refusal produces 0 writes and no journal persistence'

$script:LeaseId='a'*32;$script:LeaseOwner='AgDnsTest';$script:LeaseUntilMs=[DateTimeOffset]::UtcNow.AddMinutes(5).ToUnixTimeMilliseconds()
$script:TrustProxy=$true;$script:Plain=$false
$writes=$script:Writes
Reject {Acquire-NativeLease} 'ASSISTED_PREVIEW_STALE' 'lease acquisition halts under lock on relevant route change'
Check ($script:Writes -eq $writes -and !(Test-Path -LiteralPath $script:StatePath)) 'lease route refusal produces 0 writes and no journal persistence'

# B2-03: route refusal through the actual production entrypoint, proving its lock is
# still held when the last route observation occurs. Open-OperationLock only touches
# the harness scratch path; all Windows mutation boundaries remain mocked.
$script:S02RouteReader=${function:Get-RouteContext}
function Get-RouteContext($network) {
 $script:S02RouteCalls++
 if(!$network -or @($network.Candidates).Count -eq 0){throw 'ROUTE_OBSERVATION_MISSING_FRESH_NETWORK'}
 $destinations=@(Get-PreparedRouteAddresses $network)
 if($destinations.Count -le @($script:Servers).Count){throw 'ROUTE_OBSERVATION_MISSING_VALIDATED_TARGETS'}
 $script:S02RouteTargetsObserved=$true
 $nested=$null
 try{$nested=Open-OperationLock;throw 'ROUTE_OBSERVED_WITHOUT_OPERATION_LOCK'}
 catch {if($_.Exception.Message -notlike '*OPERATION_IN_PROGRESS*'){throw};$script:S02RouteLockObserved=$true}
 finally{if($nested){$nested.Dispose()}}
 return $script:RouteNow
}
try {
 foreach($entryAction in @('enable','lease-acquire')) {
  foreach($routeCase in @('changed','unknown')) {
   Reset-Mocks
   $script:Action=$entryAction;$script:TrustProxy=$true;$script:Plain=$false;$script:NotAfterMs=0
   $script:LeaseId='a'*32;$script:LeaseOwner='AgDnsTest';$script:LeaseUntilMs=[DateTimeOffset]::UtcNow.AddMinutes(5).ToUnixTimeMilliseconds()
   $script:ExpectedRevision=(Get-AssistedContext).Revision;$script:ExpectedUntilMs=[DateTimeOffset]::UtcNow.AddMinutes(2).ToUnixTimeMilliseconds()
   $script:ExpectedRouteContext='A'*64;$script:RouteNow=if($routeCase -eq 'changed'){'B'*64}else{$null}
   $script:S02RouteCalls=0;$script:S02RouteLockObserved=$false;$script:S02RouteTargetsObserved=$false
   Reject {Invoke-Engine} 'ASSISTED_PREVIEW_STALE' ("production $entryAction refuses $routeCase route before native mutation")
   Check ($script:S02RouteCalls -eq 1 -and $script:S02RouteLockObserved -and $script:S02RouteTargetsObserved) ("production $entryAction observes $routeCase route with validated target destinations while holding its exact operation lock")
   Check ($script:Writes -eq 0 -and !(Test-Path -LiteralPath $script:StatePath) -and $script:FakeRules.Count -eq 0 -and $script:FakeDoh.Count -eq 0) ("production $entryAction $routeCase route refusal preserves absent journal and native baseline")
   # The refusal's finally must release the same lock; no grace period is needed.
   $released=Open-OperationLock;$released.Dispose()
   Check $true ("production $entryAction $routeCase refusal releases operation lock at return")
  }
 }
}finally{Set-Item Function:Get-RouteContext -Value $script:S02RouteReader;$script:ExpectedRevision='';$script:ExpectedRouteContext='';$script:Action='status'}

# Exercise the production selector without any route API or network traffic.
$script:S02SelectorServers=@($script:Servers)
try {
 $script:Servers=@('8.8.8.8','1.1.1.1')
 function New-S02RouteCandidate($server,$first,$second) {
  return [pscustomobject]@{Server=$server;DohValidated=$true;TargetAnswers=[pscustomobject]@{'first.example'=@($first);'second.example'=@($second)};DohTlsV6='HTTPS_CONNECTIVITY_FAILURE';TargetAAAA=@('2001:4860:4860::8888','2606:4700:4700::1111')}
 }
 $first=New-S02RouteCandidate '8.8.8.8' '9.9.9.9' '149.112.112.112'
 $second=New-S02RouteCandidate '1.1.1.1' '9.9.9.9' '208.67.222.222'
 $unrelated=New-S02RouteCandidate '4.2.2.2' '4.2.2.3' '4.2.2.4'
 $rejected=New-S02RouteCandidate '8.8.8.8' '4.2.2.5' '4.2.2.6';$rejected.DohValidated=$false
 $network=[pscustomobject]@{Candidates=@($first,$second,$unrelated,$rejected)}
 $selected=@(Get-PreparedRouteAddresses $network)
 Check (Same-Set $selected @('8.8.8.8','1.1.1.1','9.9.9.9','149.112.112.112','208.67.222.222')) 'route destination selector unions every selected validated pin target and excludes unrelated or rejected candidates'
 Check (@($selected | Where-Object {$_ -like '*:*'}).Count -eq 0) 'route destination selector excludes unvalidated optional IPv6 answers'
 $first.DohTlsV6='TLS_OK_HTTP_200';$selectedV6=@(Get-PreparedRouteAddresses $network)
 Check ('2001:4860:4860::8888' -in $selectedV6 -and '2606:4700:4700::1111' -notin $selectedV6 -and $selectedV6.Count -eq ($selected.Count+1)) 'route destination selector includes only the actually validated first IPv6 target'
 $second.TargetAnswers.'second.example'=@('208.67.220.220');$changed=@(Get-PreparedRouteAddresses $network)
 Check ('208.67.220.220' -in $changed -and '208.67.222.222' -notin $changed -and !(Same-Set $selectedV6 $changed)) 'route destination selector changes the exact guarded set when fresh selected target answers change'
 $first.TargetAAAA=@();Check ($null -eq (Get-PreparedRouteAddresses $network)) 'route destination selector refuses claimed IPv6 proof without its target metadata'
 $first.DohTlsV6='HTTPS_CONNECTIVITY_FAILURE';$second.PSObject.Properties.Remove('TargetAnswers')
 Check ($null -eq (Get-PreparedRouteAddresses $network)) 'route destination selector refuses a selected pin with missing target metadata'
 $second | Add-Member NoteProperty TargetAnswers ([pscustomobject]@{'first.example'=@()})
 Check ($null -eq (Get-PreparedRouteAddresses $network)) 'route destination selector refuses an empty required target answer set'
 $network.Candidates=@($first,$rejected)
 Check ($null -eq (Get-PreparedRouteAddresses $network)) 'route destination selector refuses when any selected pin lacks a validated candidate'
}finally{$script:Servers=$script:S02SelectorServers}

# B2-03: provider-independent restore under missing or corrupted route context
$script:ExpectedRevision='';$script:ExpectedRouteContext=''
Reset-Mocks;Enable-State $true $false | Out-Null
Check ((Read-State).Phase -eq 'Active') 'bridge active prior to restore'
$script:RouteNow=$null;$script:ExpectedRouteContext='CORRUPTED_OR_NULL'
$restored=Restore-State (Read-State)
$s=Read-State
Check ($s.Phase -eq 'Restored' -and $restored.Code -eq 'ROLLED_BACK' -and $script:FakeRules.Count -eq 0 -and $script:FakeDoh.Count -eq 0) 'restore succeeds provider-independently with missing or corrupted route context'
$script:ExpectedRevision='';$script:ExpectedRouteContext=''

# Exercise that recovery guarantee through Invoke-Engine as well: neither provider
# preflight nor route lookup is permitted to run on this restore path.
Reset-Mocks;Enable-State $true $false | Out-Null
$script:S02NetworkReader=${function:Get-Network};$script:S02RestoreRouteReader=${function:Get-RouteContext}
function Get-Network {throw 'RESTORE_MUST_NOT_PROBE_PROVIDER'}
function Get-RouteContext {throw 'RESTORE_MUST_NOT_REQUIRE_ROUTE'}
try {
 $script:ExpectedRevision='';$script:ExpectedRouteContext='CORRUPTED_OR_NULL';$script:RouteNow=$null;$script:Action='restore';$script:NotAfterMs=0
 $restored=Invoke-Engine;$s=Read-State
 Check ($s.Phase -eq 'Restored' -and $restored.Code -eq 'ROLLED_BACK' -and $script:FakeRules.Count -eq 0 -and $script:FakeDoh.Count -eq 0) 'production restore removes only owned resources without provider preflight or readable route'
 $released=Open-OperationLock;$released.Dispose();Check $true 'production provider-independent restore releases operation lock at return'
}finally{Set-Item Function:Get-Network -Value $script:S02NetworkReader;Set-Item Function:Get-RouteContext -Value $script:S02RestoreRouteReader;$script:ExpectedRevision='';$script:ExpectedRouteContext='';$script:Action='status'}

# B4-01B: observation reuse is confined to one prepare, never a cache across
# calls or a reason to omit standalone status/fresh privileged context reads.
Reset-Mocks;Enable-State $true $false | Out-Null
$script:B4ReadState=${function:Read-State};$script:B4ReadRules=${function:Get-Rules}
$script:B4ReadEffective=${function:Get-Effective};$script:B4ReadDoh=${function:Get-Doh}
$script:B4Reads=@{State=0;Rules=0;Effective=0;Doh=0};$script:B4FailDoh=$false
function Read-State {$script:B4Reads.State++;& $script:B4ReadState}
function Get-Rules {$script:B4Reads.Rules++;& $script:B4ReadRules}
function Get-Effective {$script:B4Reads.Effective++;& $script:B4ReadEffective}
function Get-Doh {$script:B4Reads.Doh++;if($script:B4FailDoh){throw 'B4_SIMULATED_DOH_READ_FAILURE'};& $script:B4ReadDoh}
try {
 $first=Get-AssistedContext
 Check ($script:B4Reads.State -eq 1 -and $script:B4Reads.Rules -eq 1 -and $script:B4Reads.Effective -eq 1 -and $script:B4Reads.Doh -eq 1) 'prepare reads state/rules/effective/DoH exactly once including nested status'
 Check ($first.Status.Active -and $first.Status.JournalPhase -eq $first.Phase -and (Same-Set $first.Status.Servers $first.Journal.Servers)) 'prepare status and revision describe the same observed active journal'
 $standalone=Get-Status
 Check ($script:B4Reads.State -eq 2 -and $script:B4Reads.Rules -eq 2 -and $script:B4Reads.Effective -eq 2 -and $script:B4Reads.Doh -eq 2) 'standalone status performs fresh reads after prepare'
 Check (($standalone | ConvertTo-Json -Depth 12 -Compress) -ceq ($first.Status | ConvertTo-Json -Depth 12 -Compress)) 'same observations preserve full standalone and nested status output'
 $script:FakeDoh[0].AllowFallbackToUdp=$true
 $second=Get-AssistedContext
 Check ($script:B4Reads.State -eq 3 -and $script:B4Reads.Rules -eq 3 -and $script:B4Reads.Effective -eq 3 -and $script:B4Reads.Doh -eq 3) 'next prepare independently refreshes every observation'
 Check ($second.Revision -cne $first.Revision -and !$second.Status.Active -and $second.Status.Code -eq 'DOH_REGISTRATION_CONFLICT' -and $first.Status.Active) 'next prepare observes external DoH drift without rewriting the earlier status'
 $script:FakeDoh[0].AllowFallbackToUdp=$false
 $fresh=Get-Status
 Check ($fresh.Active -and $script:B4Reads.State -eq 4 -and $script:B4Reads.Doh -eq 4) 'standalone status observes a later recovery instead of reusing failed prepare state'
 # Directly exercise projection with supplied observation, including an empty
 # DoH set: neither absence nor emptiness may silently trigger another read.
 $observedState=& $script:B4ReadState
 $observedRules=@(& $script:B4ReadRules);$observedEffective=@(& $script:B4ReadEffective)
 $beforeReads=($script:B4Reads | ConvertTo-Json -Compress)
 $projected=Get-StatusFromObservation $observedState $observedRules $observedEffective @() $true
 Check (!$projected.Active -and $projected.Code -eq 'DOH_REGISTRATION_CONFLICT') 'explicitly observed empty DoH set refuses active status'
 Check (($script:B4Reads | ConvertTo-Json -Compress) -ceq $beforeReads) 'status projection does not acquire state/rules/effective/DoH observations'
 $script:B4FailDoh=$true
 $failed=Get-Status
 Check (!$failed.Active -and $failed.Code -eq 'B4_SIMULATED_DOH_READ_FAILURE' -and $failed.State -eq 'Failed (restorable)') 'standalone DoH read failure remains a truthful restorable status'
 Reject {Get-AssistedContext} 'B4_SIMULATED_DOH_READ_FAILURE' 'prepare acquisition failure cannot reuse an earlier valid observation'
 $script:B4FailDoh=$false
 $script:FakeRules[0].DnsSecValidationRequired=$true
 $drifted=Get-AssistedContext
 Check (!$drifted.Status.Active -and $drifted.Status.Code -like 'OWNED_RULE_CHANGED*' -and $drifted.ForeignConflict) 'fresh fingerprint drift is retained and invalidates prepare status without a second read'
}finally{
 Set-Item Function:Read-State -Value $script:B4ReadState;Set-Item Function:Get-Rules -Value $script:B4ReadRules
 Set-Item Function:Get-Effective -Value $script:B4ReadEffective;Set-Item Function:Get-Doh -Value $script:B4ReadDoh
}

Write-Output ('ENGINE_S02_PASS '+$script:Tests)
