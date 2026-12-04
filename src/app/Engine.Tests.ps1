param([string]$ScratchPath)
$ErrorActionPreference='Stop'
if(!$ScratchPath){throw 'Provide -ScratchPath under a disposable work directory'}
. (Join-Path $PSScriptRoot 'Engine.ps1') -LibraryOnly
$script:RealHostsConflict=${function:Test-HostsConflict}
$script:Tests=0;$script:AllRoots=@();$script:FakeRules=@();$script:FakeDoh=@();$script:Writes=0;$script:FailAfterRule=$false;$script:FailDohAt=0;$script:DohAdds=0;$script:RuleReads=0;$script:EffectiveReads=0;$script:DohReads=0
function Check($Value,$Label){if(!$Value){throw ('FAIL '+$Label)};$script:Tests++;Write-Output ('PASS '+$Label)}
function Reject($Call,$Expected,$Label){$caught=$false;try{& $Call | Out-Null}catch{if($_.Exception.Message -notlike ('*'+$Expected+'*')){throw};$caught=$true};Check $caught $Label}
function Reset-Mocks {
 $script:Root=Join-Path $ScratchPath ([guid]::NewGuid().ToString('N'));$script:AllRoots+= $script:Root
 $script:StatePath=Join-Path $script:Root 'state.json';$script:FakeRules=@();$script:FakeDoh=@();$script:Writes=0;$script:FailAfterRule=$false;$script:FailDohAt=0;$script:DohAdds=0;$script:BadNetwork=$false;$script:NetworkCalls=0;$script:RuleReads=0;$script:EffectiveReads=0;$script:DohReads=0
 $script:CacheFlushRuleCounts=@()
}
# Never flush the real host resolver cache from an offline fixture.
function Clear-DnsResolverCache {$script:CacheFlushRuleCounts+=@($script:FakeRules).Count;return $true}
function Get-Rules {$script:RuleReads++;return $script:FakeRules}
function Get-Effective {$script:EffectiveReads++;return @($script:FakeRules | Select-Object Namespace,NameServers)}
function Get-Doh {$script:DohReads++;return $script:FakeDoh}
function Get-GpoNrptRules {return @()}
function Test-HostsConflict {return $false}
function Assert-Capabilities($Encrypted){}
function Initialize-StateDirectory {[IO.Directory]::CreateDirectory($script:Root) | Out-Null}
function Get-Network {
 $script:NetworkCalls++
 $answers=@{'daily-cloudcode-pa.googleapis.com'=@('179.254.166.174');'generativelanguage.googleapis.com'=@('179.254.166.175')}
 foreach($target in $script:GeminiHosts){if(!$answers.ContainsKey($target)){$answers[$target]=@('179.254.166.174')}}
 return [pscustomobject]@{Candidates=@(foreach($ip in $script:Servers){[pscustomobject]@{Server=$ip;DohValidated=(!$script:BadNetwork);PlainValidated=(!$script:BadNetwork);TargetA=@('179.254.166.174');TargetAnswers=[pscustomobject]$answers}})}
}
function Get-SystemAnswers($Domain) {if($Domain -eq 'generativelanguage.googleapis.com'){return @('179.254.166.175')};return @('179.254.166.174')}
function Get-DnsClientServerAddress {return @()}
function Add-DnsClientDohServerAddress {
 param($ServerAddress,$DohTemplate,$AllowFallbackToUdp,$AutoUpgrade,$ErrorAction)
 $script:Writes++;$script:DohAdds++
 if($script:FailDohAt -eq $script:DohAdds){throw 'SIMULATED_DOH_FAILURE'}
 $script:FakeDoh+= [pscustomobject]@{ServerAddress=$ServerAddress;DohTemplate=$DohTemplate;AllowFallbackToUdp=$AllowFallbackToUdp;AutoUpgrade=$AutoUpgrade}
 return $script:FakeDoh[-1]
}
function Remove-DnsClientDohServerAddress {param($ServerAddress,$ErrorAction);$script:Writes++;$script:FakeDoh=@($script:FakeDoh | Where-Object {$_.ServerAddress -ne $ServerAddress})}
function Add-DnsClientNrptRule {
 param($Namespace,$NameServers,$DisplayName,$Comment,$NameEncoding,$DAProxyType,$DAIPsecEncryptionType,$DnsSecIPsecEncryptionType,$DAEnable,$DAIPsecRequired,$DnsSecEnable,$DnsSecValidationRequired,$DnsSecIPsecRequired,[switch]$PassThru,$ErrorAction)
 $script:Writes++;$r=[pscustomobject]@{Name=('{'+[guid]::NewGuid().ToString()+'}');Namespace=@($Namespace);NameServers=$NameServers;DisplayName=$DisplayName;Comment=$Comment;NameEncoding=$NameEncoding;DnsSecValidationRequired=$false};$script:FakeRules+= $r
 if($script:FailAfterRule){throw 'SIMULATED_CRASH_AFTER_RULE'}
 return $r
}
function Remove-DnsClientNrptRule {param($Name,[switch]$Force,$ErrorAction);$script:Writes++;$script:FakeRules=@($script:FakeRules | Where-Object {$_.Name -ne $Name})}

Reset-Mocks
Reject {Enable-State $false $false} 'TRUST_DECISION_REQUIRED' 'trust gate before writes'
Check ($script:Writes -eq 0) 'trust refusal preserves system'
$firstResult=Enable-State $true $false
Check (@($firstResult).Count -eq 1 -and $firstResult.State -eq 'DNS active') 'CIM mutation output cannot leak into engine result'
Check ($script:FakeRules.Count -eq 2 -and $script:FakeDoh.Count -eq 2) 'Apply exact scope + two DoH registrations'
$writes=$script:Writes;Enable-State $true $false | Out-Null
Check ($script:Writes -eq $writes) 'Enable twice idempotent'
Check ($script:NetworkCalls -eq 1) 'identical active profile uses system readback without repeating provider preflight'
Check ((Read-State).Phase -eq 'Active') 'journal commit Active'
Restore-State (Read-State) | Out-Null
Check ($script:FakeRules.Count -eq 0 -and $script:FakeDoh.Count -eq 0 -and (Read-State).Phase -eq 'Restored') 'Restore removes owned changes'
$writes=$script:Writes;Restore-State (Read-State) | Out-Null
Check ($script:Writes -eq $writes) 'Restore twice no-op'

Reset-Mocks;$script:FakeRules=@([pscustomobject]@{Name='{00000000-0000-0000-0000-000000000001}';Namespace=@('daily-cloudcode-pa.googleapis.com');NameServers='9.9.9.9';DisplayName='Foreign';Comment='Foreign'})
$partialRes=Enable-State $true $false
Check ($partialRes.State -eq 'Partial active' -and $partialRes.Active -and $partialRes.Code -eq 'PARTIAL_BRIDGE_ACTIVE' -and (Same-Set $partialRes.AppliedTargets @('generativelanguage.googleapis.com')) -and (Same-Set $partialRes.SkippedTargets @('daily-cloudcode-pa.googleapis.com'))) 'single foreign identical-namespace NRPT activates partial bridge for unblocked targets'
Check ($script:FakeRules.Count -eq 2 -and @($script:FakeRules | Where-Object {$_.Comment -eq 'Foreign'}).Count -eq 1) 'foreign policy preserved during partial bridge'
# Removing the foreign conflict makes upgrade available and re-enabling upgrades to full DNS active
$script:FakeRules=@($script:FakeRules | Where-Object {$_.Comment -ne 'Foreign'})
$upStatus=Get-Status
Check ($upStatus.State -eq 'Partial active' -and $upStatus.UpgradeAvailable) 'clearing foreign conflict surfaces UpgradeAvailable'
$fullRes=Enable-State $true $false
Check ($fullRes.State -eq 'DNS active' -and $fullRes.Active -and !$fullRes.Partial -and $script:FakeRules.Count -eq 2) 're-enabling upgrades partial bridge to full DNS active'
Restore-State (Read-State) | Out-Null

Reset-Mocks;$script:FakeRules=@(
 [pscustomobject]@{Name='{00000000-0000-0000-0000-000000000001}';Namespace=@('daily-cloudcode-pa.googleapis.com');NameServers='9.9.9.9';DisplayName='Foreign';Comment='Foreign'},
 [pscustomobject]@{Name='{00000000-0000-0000-0000-00000000000f}';Namespace=@('generativelanguage.googleapis.com');NameServers='9.9.9.9';DisplayName='Foreign2';Comment='Foreign2'}
)
Reject {Enable-State $true $false} 'NRPT_CONFLICT' 'all targets blocked by foreign identical-namespace NRPT fails closed'
Check ($script:Writes -eq 0 -and $script:FakeRules.Count -eq 2) 'all-blocked foreign policies preserved'

# Field fixture: AG Unlocker overlaps daily-cloudcode-pa.googleapis.com while suffix (.googleapis.com) and generativelanguage.googleapis.com can coexist in partial mode.
Reset-Mocks
$savedTargets=@($script:Targets)
$script:FakeRules=@(foreach($hostName in 'cloudcode-pa.googleapis.com','daily-cloudcode-pa.googleapis.com','aicode.googleapis.com'){
 [pscustomobject]@{Name=('{'+[guid]::NewGuid().ToString()+'}');Namespace=@($hostName);NameServers=@('127.0.0.53','192.0.2.53','198.51.100.53');DisplayName='AG Unlocker';Comment='AG_UNLOCKER_NRPT_V2'}
})
$fieldRules=@($script:FakeRules | ForEach-Object {Rule-Fingerprint $_})
$script:Targets=@($script:GoogleNamespaces)+$savedTargets
$ctx=Get-AssistedContext
$exactHit=@($ctx.Status.Conflicts | Where-Object {'daily-cloudcode-pa.googleapis.com' -in $_.Namespace})
Check ($ctx.ConflictKind -eq 'SameNamespace' -and $exactHit.Count -eq 1 -and $exactHit[0].Kind -eq 'SameNamespace') 'exact AG Unlocker collision stays visible even with suffix target first'
Check ((Same-Set $ctx.ConflictTargets @('daily-cloudcode-pa.googleapis.com')) -and $ctx.Status.CanPartialActivate -and (Same-Set $exactHit[0].NameServers @('127.0.0.53','192.0.2.53','198.51.100.53'))) 'foreign conflict reports affected exact scope, CanPartialActivate, and canonical resolver strings'
Check ($exactHit[0].Source -eq 'AgUnlockerMarker') 'known comment projects a source marker through assisted status'
$fieldPartial=Enable-State $true $false
Check ($fieldPartial.State -eq 'Partial active' -and $fieldPartial.Active -and ('daily-cloudcode-pa.googleapis.com' -in $fieldPartial.SkippedTargets) -and ('.googleapis.com' -in $fieldPartial.AppliedTargets)) 'AG Unlocker field scope activates partial bridge while coexisting on suffix'
Check ((@($script:FakeRules | Where-Object {$_.Comment -eq 'AG_UNLOCKER_NRPT_V2'}).Count -eq 3)) 'AG Unlocker field rules preserved during partial bridge'
Restore-State (Read-State) | Out-Null
Check ((Same-Set $fieldRules @($script:FakeRules | ForEach-Object {Rule-Fingerprint $_}))) 'AG Unlocker field rules preserved intact after restore'
$script:Targets=$savedTargets
$coreCtx=Get-AssistedContext
Check (Same-Set $coreCtx.ConflictTargets @('daily-cloudcode-pa.googleapis.com')) 'core-only scope has one precise foreign collision'
Check (Same-Set (Get-Status).ConflictTargets $coreCtx.ConflictTargets) 'status refresh preserves the precisely affected namespace'
$script:Targets=@($script:GeminiHosts)
$geminiCtx=Get-AssistedContext
Check (!$geminiCtx.ForeignConflict -and $geminiCtx.ConflictTargets.Count -eq 0) 'Gemini Desktop scope can coexist with these AG Unlocker rules'
Enable-State $true $false | Out-Null
$script:Targets=$savedTargets
$pendingCore=Get-AssistedContext
Check ('AgUnlockerMarker' -in $pendingCore.ConflictSources -and !$pendingCore.Status.Conflicts.Count) 'requested Core scope reports its conflict source while current Gemini-only status is clear'
Restore-State (Read-State) | Out-Null
$script:Targets=$savedTargets
Reset-Mocks
$script:FakeRules=@([pscustomobject]@{Name='{00000000-0000-0000-0000-00000000000a}';Namespace=@('DAILY-CLOUDCODE-PA.GOOGLEAPIS.COM.');NameServers='9.9.9.9';Comment='unrelated marker';DisplayName='Foreign'})
$dottedStatus=Get-Status
Check ($dottedStatus.ConflictKind -eq 'SameNamespace' -and !$dottedStatus.Conflicts[0].Source -and (Same-Set $dottedStatus.ConflictTargets @('daily-cloudcode-pa.googleapis.com'))) 'rooted exact namespace reports conflict and an unknown comment is not attributed'
Check ((Get-NamespaceRelation '.googleapis.com.' 'daily-cloudcode-pa.googleapis.com') -eq 'ForeignBroader' -and (Get-NamespaceRelation '.' 'daily-cloudcode-pa.googleapis.com') -eq 'ForeignBroader') 'normalizing a final dot preserves rooted suffix and root precedence'
$script:FakeRules+=@([pscustomobject]@{Name='{00000000-0000-0000-0000-00000000000b}';Namespace=@('generativelanguage.googleapis.com');NameServers='9.9.9.9';Comment='unrelated marker';DisplayName='Foreign2'})
Reject {Enable-State $true $false} 'NRPT_CONFLICT' 'all targets blocked by rooted foreign namespaces refuses Apply'
Check ($script:Writes -eq 0) 'rooted foreign namespaces are preserved'
Reset-Mocks
$savedTemplate=$script:Template
$script:Template='https://profile.example.test/dns-query'
$off=Get-AssistedContext
Check ($off.Status.Code -eq 'NOT_CONFIGURED' -and $off.Status.Resolver -eq '' -and $off.Status.Template -eq $script:Template) 'unconfigured bridge does not attribute the candidate template to the default resolver'
$script:Template=$savedTemplate
# DNS Coexistence: broader local NRPT (.googleapis.com and .) safely coexist with specific AGDNS rules
Reset-Mocks;$script:FakeRules=@([pscustomobject]@{Name='{00000000-0000-0000-0000-0000000000b1}';Namespace=@('.googleapis.com');NameServers='9.9.9.9';DisplayName='Corp';Comment='Corp'},[pscustomobject]@{Name='{00000000-0000-0000-0000-0000000000b2}';Namespace=@('.');NameServers='9.9.9.9';DisplayName='VpnRoot';Comment='Vpn'})
$coexRes=Enable-State $true $false
Check ($coexRes.State -eq 'DNS active' -and $coexRes.Active -and $script:FakeRules.Count -eq 4) 'broader local NRPT (.googleapis.com and .) coexists cleanly with AGDNS rules'
Restore-State (Read-State) | Out-Null
Check ($script:FakeRules.Count -eq 2 -and @($script:FakeRules | Where-Object {$_.Comment -in @('Corp','Vpn')}).Count -eq 2) 'restore removes only AGDNS rules and preserves broader local rules'
Reset-Mocks;$script:FakeRules=@([pscustomobject]@{Name='{00000000-0000-0000-0000-000000000002}';Namespace=@('unrelated.example');NameServers='1.1.1.1';DisplayName='Foreign';Comment='Foreign'})
Enable-State $true $false | Out-Null;Restore-State (Read-State) | Out-Null
Check ($script:FakeRules.Count -eq 1 -and $script:FakeRules[0].Comment -eq 'Foreign') 'unrelated NRPT survives apply/restore'

Reset-Mocks;$script:FailDohAt=2
Reject {Enable-State $true $false} 'APPLY_FAILED_ROLLED_BACK' 'failure between DoH registrations rolled back'
Check ($script:FakeDoh.Count -eq 0 -and $script:FakeRules.Count -eq 0 -and (Read-State).Phase -eq 'Restored') 'partial DoH transaction recovered'
Check ($script:CacheFlushRuleCounts.Count -eq 0) 'apply compensation before the first NRPT rule leaves DNS cache alone'
Reset-Mocks;$script:FailAfterRule=$true
Reject {Enable-State $true $false} 'APPLY_FAILED_ROLLED_BACK' 'crash after policy creation before GUID journal'
Check ($script:FakeRules.Count -eq 0 -and $script:FakeDoh.Count -eq 0) 'pending owner marker recovers policy'
Check (($script:CacheFlushRuleCounts -join ',') -eq '0') 'apply compensation invalidates cache only after removing the owned rule'

Reset-Mocks
$script:FakeDoh=@([pscustomobject]@{ServerAddress=$script:Servers[0];DohTemplate=$script:Template;AutoUpgrade=$true;AllowFallbackToUdp=$false})
Enable-State $true $false | Out-Null;Restore-State (Read-State) | Out-Null
Check ($script:FakeDoh.Count -eq 1 -and $script:FakeDoh[0].ServerAddress -eq $script:Servers[0]) 'preexisting compatible DoH retained'
Reset-Mocks;Enable-State $true $false | Out-Null
$script:FakeRules[0].NameServers='8.8.8.8'
Reject {Restore-State (Read-State)} 'OWNED_RULE_CHANGED' 'independently modified NRPT retained'
Check ($script:FakeRules.Count -eq 2) 'modified NRPT not deleted'
Reset-Mocks;Enable-State $true $false | Out-Null
$script:FakeRules[-1].NameServers='8.8.8.8';$writes=$script:Writes
Reject {Restore-State (Read-State)} 'OWNED_RULE_CHANGED' 'direct restore preflights the last rule before removing the first'
Check ($script:Writes -eq $writes -and $script:FakeRules.Count -eq 2 -and (Read-State).Phase -eq 'Restoring') 'late foreign edit leaves the whole configuration intact with recovery intent'
Reset-Mocks;Enable-State $true $false | Out-Null
$script:FakeDoh[0].AllowFallbackToUdp=$true
Reject {Restore-State (Read-State)} 'DOH_CHANGED_INDEPENDENTLY' 'independently changed DoH retained'
Check ($script:FakeDoh.Count -eq 2) 'modified DoH not deleted'
Check ($script:FakeRules.Count -eq 2 -and (Read-State).Phase -eq 'Restoring') 'DoH edit preflight preserves owned rules and recovery journal'
Reset-Mocks;Enable-State $true $false | Out-Null
$script:FakeDoh[-1].AllowFallbackToUdp=$true;$writes=$script:Writes
Reject {Restore-State (Read-State)} 'DOH_CHANGED_INDEPENDENTLY' 'direct restore preflights the last DoH registration'
Check ($script:Writes -eq $writes -and $script:FakeRules.Count -eq 2 -and $script:FakeDoh.Count -eq 2) 'late DoH edit leaves all policies and registrations intact'
Reset-Mocks;Enable-State $true $false | Out-Null
$script:FakeRules+= [pscustomobject]@{Name='{00000000-0000-0000-0000-000000000003}';Namespace=@('shared.example');NameServers=$script:Servers[0];DisplayName='Foreign';Comment='Foreign'}
$sharedResult=Restore-State (Read-State)
Check ($sharedResult.Code -eq 'ROLLED_BACK_SHARED_DOH_RETAINED' -and (Read-State).Phase -eq 'Restored') 'shared DoH retained without blocking lifecycle'
Check ($script:FakeRules.Count -eq 1 -and $script:FakeDoh.Count -eq 1) 'shared policy and registration preserved'

Reset-Mocks;$script:BadNetwork=$true
Reject {Enable-State $true $false} 'DOH_NO_VALIDATED_ENDPOINT' 'unreachable network no fallback'
Check ($script:Writes -eq 0 -and !(Test-Path $script:StatePath)) 'offline failure makes no journal or system writes'
Reset-Mocks;Initialize-StateDirectory;[IO.File]::WriteAllText($script:StatePath,'{broken')
Reject {Read-State} 'STATE_INVALID' 'malformed state fails closed'
Check ($script:Writes -eq 0) 'malformed state never mutates'
Reset-Mocks;Enable-State $true $false | Out-Null
$s=Read-State;$s.Phase='Applying';$s.Rules[0].Name=$null;Save-State $s
Restore-State (Read-State) | Out-Null
Check ($script:FakeRules.Count -eq 0 -and $script:FakeDoh.Count -eq 0) 'reboot recovery from pending intent'
Reset-Mocks;Enable-State $true $true | Out-Null
Check ((Read-State).Protocol -eq 'Plain DNS' -and $script:FakeDoh.Count -eq 0) 'explicit plaintext never creates DoH settings'
Restore-State (Read-State) | Out-Null
Check ($script:FakeRules.Count -eq 0) 'plaintext restore exact ownership'
Reset-Mocks;Enable-State $true $false | Out-Null
$script:FakeDoh=@()
Check ((Get-Status).State -eq 'Failed (restorable)' -and !(Get-Status).Active) 'missing DoH cannot report DNS active'
Reset-Mocks;Enable-State $true $false | Out-Null
$script:FakeDoh[0].AllowFallbackToUdp=$true
Check ((Get-Status).Code -eq 'DOH_REGISTRATION_CONFLICT') 'UDP downgrade detected by status'
Reset-Mocks;Enable-State $true $false | Out-Null
$s=Read-State;$s.Phase='Applying';$s.Doh[0].Ownership='Pending';Save-State $s
Reject {Restore-State (Read-State)} 'DOH_OWNERSHIP_UNCERTAIN' 'ambiguous registration never claimed from intent'
Check ($script:FakeRules.Count -eq 0 -and $script:FakeDoh.Count -eq 1) 'ambiguous DoH retained; confirmed own settings removed'
Reset-Mocks;Enable-State $true $false | Out-Null
$s=Read-State;$s.Phase='Applying';$s.Doh[0].Ownership='Planned';Save-State $s
Restore-State (Read-State) | Out-Null
Check ($script:FakeDoh.Count -eq 1) 'unexecuted intent cannot delete later foreign registration'
Reset-Mocks;Enable-State $true $false | Out-Null
$script:FakeRules[0].DnsSecValidationRequired=$true
Reject {Restore-State (Read-State)} 'OWNED_RULE_CHANGED' 'independent DNSSEC policy edit retained'
Check ($script:FakeRules.Count -eq 2) 'complete policy fingerprint protects security changes'
Reset-Mocks
function Test-Admin {return $true}
$Action='restore';$noJournal=Invoke-Engine
Check ($noJournal.Code -eq 'ROLLED_BACK' -and $noJournal.Result -eq 'No-op' -and (Test-Path $script:Root)) 'first Restore initializes receipt directory without journal writes'
Reset-Mocks
$taskScope=$script:Targets;$script:Targets=@('daily-cloudcode-pa.googleapis.com')
Enable-State $true $false | Out-Null
$script:Targets=$taskScope
Check ((Get-Status).Code -eq 'RESTORE_BEFORE_SCOPE_UPGRADE' -and !(Get-Status).Active) 'legacy single-domain active journal cannot claim complete bridge'
Reject {Enable-State $true $false} 'RESTORE_BEFORE_SCOPE_UPGRADE' 'scope upgrade requires restoring owned legacy policy'
Restore-State (Read-State) | Out-Null
Check ($script:FakeRules.Count -eq 0 -and $script:FakeDoh.Count -eq 0) 'legacy journal ownership restores without migration writes'
Reset-Mocks
Enable-State $true $false | Out-Null
Check ((Diagnose).State -eq 'DNS active') 'distinct answers validated against their own API domain'
function Get-SystemAnswers($Domain) {return @('179.254.166.174')}
Check (!(Diagnose).Status.Active -and (Diagnose).Code -eq 'NRPT_NOT_EFFECTIVE') 'wrong second-domain answer clears active status'
function Get-SystemAnswers($Domain) {if($Domain -eq 'generativelanguage.googleapis.com'){return @('179.254.166.175')};return @('179.254.166.174')}
Reset-Mocks
Enable-State $true $false | Out-Null
foreach($phase in @('Applying','Restoring','Failed')){$s=Read-State;$s.Phase=$phase;Save-State $s;Check (!(Get-Status).Active -and (Get-Status).Code -eq 'RECOVERY_REQUIRED') ('uncommitted '+$phase+' never reports connected')}
Reset-Mocks
function Invoke-EngineCheckpoint([string]$Phase){if($Phase -eq 'ActiveJournal'){$script:FakeDoh=@()}}
Reject {Enable-State $true $false} 'APPLY_FAILED_ROLLED_BACK' 'final readback rejects DoH removed after effective verification'
Check ($script:FakeRules.Count -eq 0 -and (Read-State).Phase -eq 'Restored') 'final readback failure restores owned policies before reporting failure'
Reset-Mocks
function Invoke-EngineCheckpoint([string]$Phase){if($Phase -eq 'ActiveJournal'){$script:FakeDoh[-1].AllowFallbackToUdp=$true}}
Reject {Enable-State $true $false} 'FAILED_RESTORABLE' 'final readback rejects independently changed DoH without false apply success'
Check ((Read-State).Phase -eq 'Failed' -and $script:FakeRules.Count -eq 2 -and $script:FakeDoh[-1].AllowFallbackToUdp) 'partial restore error preserves foreign edit and durable recovery journal'
function Invoke-EngineCheckpoint([string]$Phase){}
# Boundary refusal, rollback retry, and late external adapter references.
Reset-Mocks
$Action='enable';function Test-Admin {return $false}
Reject {Invoke-Engine} 'ADMIN_REQUIRED' 'unavailable privilege boundary refuses before journal and native writes'
Check ($script:Writes -eq 0 -and !(Test-Path $script:StatePath)) 'elevation refusal leaves no recovery obligation'
function Test-Admin {return $true}
Reset-Mocks;Enable-State $true $false | Out-Null
$held=Open-OperationLock;$Action='restore';$writes=$script:Writes;$before=[IO.File]::ReadAllText($script:StatePath)
try {Reject {Invoke-Engine} 'OPERATION_IN_PROGRESS' 'concurrent restore respects the mutation lock'}finally{$held.Dispose()}
Check ($script:Writes -eq $writes -and [IO.File]::ReadAllText($script:StatePath) -ceq $before) 'lock refusal preserves complete active journal'
Reset-Mocks;Enable-State $true $false | Out-Null
$script:RemoveCalls=0;$script:FailRemove=$true
function Remove-DnsClientNrptRule {
 param($Name,[switch]$Force,$ErrorAction)
 $script:RemoveCalls++;if($script:FailRemove -and $script:RemoveCalls -eq 2){throw 'SIMULATED_REMOVE_FAILURE'}
 $script:Writes++;$script:FakeRules=@($script:FakeRules | Where-Object {$_.Name -ne $Name})
}
Reject {Restore-State (Read-State)} 'SIMULATED_REMOVE_FAILURE' 'partial rollback surfaces native removal failure'
Check ((Read-State).Phase -eq 'Restoring' -and $script:FakeRules.Count -eq 1 -and $script:FakeDoh.Count -eq 2) 'failed restore retains journal and needed registrations'
$script:FailRemove=$false;Restore-State (Read-State) | Out-Null
Check ((Read-State).Phase -eq 'Restored' -and $script:FakeRules.Count -eq 0 -and $script:FakeDoh.Count -eq 0) 'retry finishes partially completed restore without lost ownership'
Reset-Mocks;Enable-State $true $false | Out-Null
$script:AdapterReference=$script:Servers[0]
function Get-DnsClientServerAddress {return @([pscustomobject]@{InterfaceIndex=42;AddressFamily=2;ServerAddresses=@($script:AdapterReference)})}
Restore-State (Read-State) | Out-Null
Check ($script:FakeRules.Count -eq 0 -and $script:FakeDoh.Count -eq 1 -and $script:FakeDoh[0].ServerAddress -eq $script:AdapterReference) 'external adapter reference appearing after apply retains only referenced DoH'
function Get-DnsClientServerAddress {return @()}
Reset-Mocks
$savedServers=$script:Servers;$script:Servers=@('2001:db8::53','2001:db8::54')
try {
 Enable-State $true $false | Out-Null
 Check ((Get-Status).Active -and $script:FakeDoh.Count -eq 2) 'IPv6 bootstrap pins apply through same scoped ownership model'
 Restore-State (Read-State) | Out-Null
 Check ($script:FakeRules.Count -eq 0 -and $script:FakeDoh.Count -eq 0) 'IPv6 bootstrap registration restore removes only owned resources'
}finally{$script:Servers=$savedServers}
# Legacy task compatibility must never infer ownership from the task name alone.
# Task Scheduler/registry mutation is intercepted; no host task is queried or changed.
$script:RunPath='HKCU:\Software\AgDnsTaskOwnershipFixture-'+[guid]::NewGuid().ToString('N')
$script:TaskXml=$null;$script:TaskQueryFails=$false;$script:TaskRegistrations=0;$script:TaskDeletes=0
function Own-TaskXml {
 $sid=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
 $path=[Security.SecurityElement]::Escape($script:Exe)
 return ('<Task xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task"><Principals><Principal id="Author"><UserId>'+$sid+'</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals><Actions Context="Author"><Exec><Command>'+$path+'</Command></Exec></Actions></Task>')
}
function Get-LegacyAutostartTask {if($script:TaskQueryFails){throw 'AUTOSTART_TASK_QUERY_FAILED'};return $script:TaskXml}
function Invoke-ScheduledTaskTool([string[]]$Arguments){if(($Arguments -join ' ') -ne '/Delete /TN AntigravityDnsUnlockerLogon /F'){throw 'UNEXPECTED_TASK_OPERATION'};$script:TaskDeletes++;$script:TaskXml=$null;return 0}
function New-ScheduledTaskAction {param($Execute);return [pscustomobject]@{Execute=$Execute}}
function New-ScheduledTaskTrigger {param([switch]$AtLogOn,$User);return [pscustomobject]@{User=$User}}
function New-ScheduledTaskPrincipal {param($UserId,$LogonType,$RunLevel);return [pscustomobject]@{UserId=$UserId}}
function New-ScheduledTaskSettingsSet {param([switch]$AllowStartIfOnBatteries,[switch]$DontStopIfGoingOnBatteries,$ExecutionTimeLimit);return [pscustomobject]@{Offline=$true}}
function Register-ScheduledTask {param($TaskName,$Action,$Trigger,$Principal,$Settings,[switch]$Force,$ErrorAction);if($Force){throw 'FORCE_TASK_REPLACEMENT_FORBIDDEN'};$script:TaskRegistrations++;$script:TaskXml=Own-TaskXml}
$own=Own-TaskXml
Check (Test-LegacyAutostartTask $own) 'legacy task exact executable/current SID/least privilege recognized'
foreach($foreign in @($own.Replace('<Command>','<Command>C:\foreign\'),$own.Replace('LeastPrivilege','HighestAvailable'),$own.Replace('<UserId>','<UserId>foreign-'),$own.Replace('</Command>','</Command><Arguments>--enable</Arguments>'),$own.Replace('</Exec>','</Exec><Exec><Command>foreign.exe</Command></Exec>'))){
 $script:TaskXml=$foreign
 Check (!(Get-AutostartStatus).Enabled) 'foreign same-name task is not reported as application autostart'
 Reject {Set-Autostart $true 'Task'} 'AUTOSTART_TASK_NOT_OWNED' 'foreign same-name task cannot be replaced'
 Reject {Set-Autostart $false} 'AUTOSTART_TASK_NOT_OWNED' 'foreign same-name task cannot be deleted'
}
Check ($script:TaskDeletes -eq 0 -and $script:TaskRegistrations -eq 0) 'foreign task refusals perform zero scheduler mutations'
$script:TaskQueryFails=$true
Reject {Set-Autostart $true 'Task'} 'AUTOSTART_TASK_QUERY_FAILED' 'unknown scheduler query cannot authorize task creation'
Reject {Set-Autostart $false} 'AUTOSTART_TASK_QUERY_FAILED' 'unknown scheduler query cannot authorize task deletion'
Check ((Get-AutostartStatus).TaskQueryFailed) 'status exposes unknown task ownership'
$script:TaskQueryFails=$false;$script:TaskXml=$own
Set-Autostart $true 'Task' | Out-Null
Check ($script:TaskRegistrations -eq 0 -and (Get-AutostartStatus).Enabled) 'owned existing task enable is idempotent without replacement'
Set-Autostart $false | Out-Null
Check ($script:TaskDeletes -eq 1 -and !(Get-AutostartStatus).Enabled) 'owned task disable deletes exactly the validated task'
Set-Autostart $true 'Task' | Out-Null
Check ($script:TaskRegistrations -eq 1 -and (Get-AutostartStatus).Enabled) 'absent task creation uses current identity without Force'

# DNS Coexistence Matrix (Cases 1..10)
# Case 4: compatible identical-namespace foreign rule is reused and preserved across enable + restore
Reset-Mocks
$compatForeign=[pscustomobject]@{Name='{00000000-0000-0000-0000-0000000000c4}';Namespace=@('daily-cloudcode-pa.googleapis.com');NameServers=@($script:Servers[0]);NameEncoding='Disable';DirectAccessEnabled=$false;DnsSecValidationRequired=$false;DisplayName='ThirdParty';Comment='ThirdParty'}
$script:FakeRules=@($compatForeign)
$ctxCompat=Get-AssistedContext
Check (!$ctxCompat.ForeignConflict -and @($ctxCompat.Status.CompatibleRules).Count -eq 1) 'compatible foreign identical-namespace rule does not trigger ForeignConflict'
$stCompat=Enable-State $true $false
Check ($stCompat.Active -and $stCompat.State -eq 'DNS active' -and @($script:FakeRules | Where-Object {$_.Name -eq '{00000000-0000-0000-0000-0000000000c4}'}).Count -eq 1 -and $script:FakeRules.Count -eq 2) 'compatible foreign rule adopted and missing target rule created without duplicating'
Restore-State (Read-State) | Out-Null
Check ($script:FakeRules.Count -eq 1 -and $script:FakeRules[0].Name -eq '{00000000-0000-0000-0000-0000000000c4}') 'restore preserves adopted compatible foreign rule'

# Case 9: Windows GPO policy (effective policy unmatched by local Get-Rules) refuses even if broader (.)
Reset-Mocks
$origGetEff=${function:Get-Effective}
function Get-Effective { return @([pscustomobject]@{Namespace=@('.');NameServers='8.8.8.8'}) + @(& $origGetEff) }
$ctxGpo=Get-AssistedContext
Check ($ctxGpo.ForeignConflict -and $ctxGpo.ConflictCode -eq 'NRPT_GPO_CONFLICT' -and $ctxGpo.Status.Code -eq 'NRPT_GPO_CONFLICT') 'unmatched effective GPO root rule detected as NRPT_GPO_CONFLICT'
Reject {Enable-State $true $false} 'NRPT_GPO_CONFLICT' 'GPO policy fails closed before writes'
Check ($script:Writes -eq 0) 'GPO conflict performs zero writes'
function Get-Effective { & $origGetEff }

# Case 10: stale/orphaned AgDns:* rule cleaned automatically on Enable/Retry without touching foreign rules
Reset-Mocks
$staleOwner='deadbeef000011112222333344445555'
$staleRule=[pscustomobject]@{Name='{00000000-0000-0000-0000-0000000000d1}';Namespace=@('daily-cloudcode-pa.googleapis.com');NameServers='192.0.2.99';DisplayName=('AgDns '+$staleOwner);Comment=('AgDns:'+$staleOwner)}
$corpRule=[pscustomobject]@{Name='{00000000-0000-0000-0000-0000000000d2}';Namespace=@('.googleapis.com');NameServers='9.9.9.9';DisplayName='Corp';Comment='Corp'}
$script:FakeRules=@($staleRule,$corpRule)
$ctxStale=Get-AssistedContext
Check (!$ctxStale.ForeignConflict -and $ctxStale.StaleAgdnsCount -eq 1) 'stale AgDns rule does not block coordinator and is flagged as stale'
$stRecovered=Enable-State $true $false
Check ($stRecovered.Active -and @($script:FakeRules | Where-Object {$_.Name -eq '{00000000-0000-0000-0000-0000000000d1}'}).Count -eq 0 -and @($script:FakeRules | Where-Object {$_.Name -eq '{00000000-0000-0000-0000-0000000000d2}'}).Count -eq 1 -and $script:FakeRules.Count -eq 3) 'enable cleans only stale AgDns rule and preserves broader foreign rule'
$writesBeforeRetry=$script:Writes
$stRetry=Enable-State $true $false
Check ($stRetry.Active -and $script:Writes -eq $writesBeforeRetry -and $script:FakeRules.Count -eq 3) 'repeat connect/retry after cleanup is idempotent with zero extra writes'
Restore-State (Read-State) | Out-Null
Check ($script:FakeRules.Count -eq 1 -and $script:FakeRules[0].Comment -eq 'Corp') 'restore leaves broader foreign rule intact'

# Case 7: Active VPN adapter intercepting DNS answers surfaces VPN_DNS_BLOCKED and rolls back cleanly
Reset-Mocks
$origGetAns=${function:Get-SystemAnswers};$origVpn=${function:Get-ActiveVpnAdapters}
function Get-SystemAnswers([string]$Domain,[string]$Type='A') { return @('10.8.0.53') }
function Get-ActiveVpnAdapters { return @('AmneziaVPN Wintun Tunnel') }
Reject {Enable-State $true $false} 'VPN_DNS_BLOCKED' 'active VPN DNS interception reports VPN_DNS_BLOCKED and rolls back'
Check ($script:FakeRules.Count -eq 0 -and $script:FakeDoh.Count -eq 0 -and (Read-State).Phase -eq 'Restored') 'VPN DNS block triggers full rollback'
function Get-SystemAnswers([string]$Domain,[string]$Type='A') { & $origGetAns $Domain $Type }
function Get-ActiveVpnAdapters { & $origVpn }

# Case 6 & 5b: Hosts file conflict via real parser -> HOSTS_CONFLICT; narrower foreign rule under suffix scope -> NRPT_CONFLICT
Reset-Mocks
$tempHosts=Join-Path $ScratchPath 'test-hosts.txt'
[IO.File]::WriteAllText($tempHosts,"127.0.0.1 localhost`r`n10.0.0.5 daily-cloudcode-pa.googleapis.com # VPN block`r`n")
function Test-HostsConflict($Scope=$null) { & $script:RealHostsConflict $Scope $tempHosts }
$ctxHosts=Get-AssistedContext
Check ($ctxHosts.ForeignConflict -and $ctxHosts.ConflictCode -eq 'HOSTS_CONFLICT' -and $ctxHosts.Status.Code -eq 'HOSTS_CONFLICT') 'hosts override classifies cleanly as HOSTS_CONFLICT'
Reject {Enable-State $true $false} 'HOSTS_CONFLICT' 'hosts conflict fails closed before writes'
function Test-HostsConflict($Scope=$null) { return $false }

# An effective policy may use the same namespace as an owned rule and still override its servers.
Reset-Mocks
Enable-State $true $false | Out-Null
$state=Read-State
$rules=@(Get-Rules)
$effective=@(Get-Effective)
$normal=Analyze-DnsRules $rules $effective $state
Check (!$normal.HasBlockingConflict) 'matching effective owned rows are not conflicts'
$effective[0].NameServers=@('192.0.2.53')
$override=Analyze-DnsRules $rules $effective $state
Check ($override.HasAnyConflict -and $override.CanPartialActivate -and $override.ConflictCode -eq 'NRPT_GPO_CONFLICT') 'same namespace with overriding effective servers is foreign policy'
Check (!(Test-VpnDnsInterception @([pscustomobject]@{A=@()}) @('Wintun')) -and
 (Test-VpnDnsInterception @([pscustomobject]@{A=@('10.10.0.53')}) @('Wintun'))) 'empty DNS result does not establish VPN interception'

Write-Output ('ENGINE_OFFLINE_PASS '+$script:Tests)
