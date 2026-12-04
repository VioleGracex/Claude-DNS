param([Parameter(Mandatory=$true)][string]$ScratchPath,[string]$AppPath='')
# S01 (v1.2.0): journal compare-and-swap, Generation/WriterVersion, a held state.json, the newer-writer gate and the operation.lock ACL.
# Same mock boundary as Engine.Tests.ps1: every Windows cmdlet is in memory; journal file IO is real, in the scratch directory.
$ErrorActionPreference='Stop'
if(!$AppPath){$AppPath=Join-Path $PSScriptRoot '..\app'};$AppPath=(Resolve-Path $AppPath).Path
$harness=Get-Content -LiteralPath (Join-Path $AppPath 'Engine.Tests.ps1') -Raw -Encoding UTF8
$first=[regex]::Match($harness,'(?m)^Reset-Mocks\r?$');if(!$first.Success){throw 'Engine.Tests.ps1 mock boundary missing'}
$script:S01AppPath=$AppPath
. ([scriptblock]::Create($harness.Substring(0,$first.Index).Replace('$PSScriptRoot','$script:S01AppPath'))) -ScratchPath $ScratchPath
function Journal {return [IO.File]::ReadAllText($script:StatePath)}
function Temps {return @(Get-ChildItem -LiteralPath $script:Root -Filter 'state-*.tmp' -ErrorAction SilentlyContinue).Count}

# Generation grows on every commit, also across the fresh object of a new Apply; WriterVersion follows the program of each write.
$script:WriterVersion='1.2.0'
Reset-Mocks;Enable-State $true $false | Out-Null
$s=Read-State;$g1=[long]$s.Generation
Check ($g1 -ge 2 -and $s.WriterVersion -eq '1.2.0') 'apply commits carry Generation and WriterVersion'
Restore-State (Read-State) | Out-Null;$s=Read-State
Check ([long]$s.Generation -gt $g1 -and $s.Phase -eq 'Restored') 'restore continues the Generation'
$g2=[long]$s.Generation;Enable-State $true $false | Out-Null
Check ([long](Read-State).Generation -gt $g2) 'a fresh Apply object does not restart the Generation'
$script:WriterVersion='';Restore-State (Read-State) | Out-Null
Check (!(Read-State).PSObject.Properties['WriterVersion']) 'a write without a program version leaves no stale WriterVersion'
$script:WriterVersion='1.2.0'

# Compare-and-swap: a change between this process's read and its commit is never overwritten.
Reset-Mocks;Enable-State $true $false | Out-Null
$s=Read-State;$outside=(Journal).Replace('"Phase":  "Active"','"Phase":  "Active" ')
[IO.File]::WriteAllText($script:StatePath,$outside,[Text.UTF8Encoding]::new($false))
Reject {Save-State $s} 'STATE_CHANGED_CONCURRENTLY' 'an outside change between read and commit is refused'
Check ((Journal) -ceq $outside -and (Temps) -eq 0) 'the outside journal stays byte-exact and no temp file is left'
$s=Read-State;Save-State $s
Check ((Read-State).Phase -eq 'Active') 'after a fresh read the commit goes through'

# A process that keeps state.json open without delete sharing: a named refusal, the journal unchanged, no temp file.
$s=Read-State;$before=Journal
$held=[IO.File]::Open($script:StatePath,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
try{Reject {Save-State $s} 'STATE_LOCKED_BY_OTHER_PROCESS' 'a held journal gives STATE_LOCKED_BY_OTHER_PROCESS'}finally{$held.Dispose()}
Check ((Journal) -ceq $before -and (Temps) -eq 0) 'a held journal is not changed and no temp file is left'
$held=[IO.File]::Open($script:StatePath,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
try{Save-State (Read-State)}finally{$held.Dispose()}
Check ((Read-State).Phase -eq 'Active') 'a reader with delete sharing (Recovery, Doctor, ScenarioProbes) does not block a commit'

# A bridge written by a newer program is restored here, never changed.
Reset-Mocks;Enable-State $true $false | Out-Null
$j=(Journal) -replace '"WriterVersion":\s*"1\.2\.0"','"WriterVersion":  "9.9.9"';[IO.File]::WriteAllText($script:StatePath,$j,[Text.UTF8Encoding]::new($false))
$writes=$script:Writes;$script:Servers=@('203.0.113.53');$script:ProfileName='other'
Reject {Enable-State $true $false} 'JOURNAL_FROM_NEWER_VERSION' 'a newer bridge refuses a change'
Check ($script:Writes -eq $writes -and (Journal) -ceq $j) 'the refusal writes nothing'
$script:Servers=@(Read-State).Servers
Restore-State (Read-State) | Out-Null
Check ((Read-State).Phase -eq 'Restored' -and $script:FakeRules.Count -eq 0) 'a newer bridge can still be restored'
$j=(Journal) -replace '"WriterVersion":\s*"1\.2\.0"','"WriterVersion":  "9.9.9"';[IO.File]::WriteAllText($script:StatePath,$j,[Text.UTF8Encoding]::new($false))
Enable-State $true $false | Out-Null
Check ((Read-State).Phase -eq 'Active') 'a Restored journal of a newer version does not block a new connection'
foreach($v in @($null,'','1.1','garbage','1.1.0')){
 $st=[pscustomobject]@{Phase='Active'};if($null -ne $v){$st | Add-Member -NotePropertyName WriterVersion -NotePropertyValue $v}
 Check (!(Test-NewerWriter $st)) ('legacy or malformed WriterVersion is not newer: '+$(if($null -eq $v){'absent'}else{"'$v'"}))
}
$script:WriterVersion='';Check (!(Test-NewerWriter ([pscustomobject]@{WriterVersion='9.9.9'}))) 'a program without a version (EmergencyRestore) never refuses'
$script:WriterVersion='1.2.0'

# operation.lock gets SYSTEM + Administrators only, not inherited: a user-level process cannot open and hold it.
Reset-Mocks;[IO.Directory]::CreateDirectory($script:Root) | Out-Null
$lockPath=Join-Path $script:Root 'operation.lock';[IO.File]::WriteAllText($lockPath,'')
Protect-OperationLock $lockPath
$acl=Get-Acl -LiteralPath $lockPath
$sids=@($acl.Access | ForEach-Object {$_.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value} | Sort-Object -Unique)
Check ($acl.AreAccessRulesProtected -and !($sids -contains 'S-1-5-32-545') -and !($sids -contains 'S-1-1-0') -and !($sids -contains 'S-1-5-11') -and (@($sids | Where-Object {$_ -notin @('S-1-5-18','S-1-5-32-544')}).Count -eq 0)) 'operation.lock ACL: SYSTEM and Administrators only, protected'
$admin=([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if(!$admin){
 $denied=$false;try{[IO.File]::Open($lockPath,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::ReadWrite).Dispose()}catch{$denied=$true}
 Check $denied 'a process without administrator rights cannot open the protected lock'
}else{Write-Output 'NOTE elevated run: the user-level open check needs a process without administrator rights'}
# The scratch owner may still reset the DACL, so the scratch directory stays removable
$own=New-Object Security.AccessControl.FileSecurity;$own.SetAccessRuleProtection($false,$false);[IO.File]::SetAccessControl($lockPath,$own)

# F-08: if securing operation.lock fails, refuse before any write and return no lock (INV-05). The original ACL error is preserved.
Reset-Mocks;[IO.Directory]::CreateDirectory($script:Root) | Out-Null
function Test-Admin { return $true }
$script:ForceProtectOperationLock=$true
$script:OrigProtect=${function:Protect-OperationLock}
function Protect-OperationLock([string]$Path){ throw 'SIMULATED_ACL_FAILURE access denied' }
$lock=$null;$caught=''
try { $lock=Open-OperationLock } catch { $caught=$_.Exception.Message }
Check ($caught -like '*OPERATION_LOCK_ACL_FAILED*' -and $caught -like '*SIMULATED_ACL_FAILURE*') 'a failed operation.lock ACL is refused with the original ACL error preserved'
Check ($null -eq $lock) 'a failed protection returns no operation.lock handle'
Reset-Mocks;Enable-State $true $false | Out-Null
$before=Journal;$writes=$script:Writes;$script:Action='restore';$caught2=''
try { Invoke-Engine | Out-Null } catch { $caught2=$_.Exception.Message }
Check ($caught2 -like '*OPERATION_LOCK_ACL_FAILED*' -and $script:Writes -eq $writes -and ((Journal) -ceq $before)) 'Invoke-Engine under a failing lock ACL refuses before writes and leaves the journal byte-exact'
Set-Item function:Protect-OperationLock $script:OrigProtect
Reset-Mocks;[IO.Directory]::CreateDirectory($script:Root) | Out-Null
$lock=Open-OperationLock
$lp=Join-Path $script:Root 'operation.lock'
# While the handle is held the DACL is reset for the scratch (the held handle stays valid). Only then can the
# second open reach the sharing check; over the protected DACL a non-admin process is refused as access denied.
$own=New-Object Security.AccessControl.FileSecurity;$own.SetAccessRuleProtection($false,$false);[IO.File]::SetAccessControl($lp,$own)
try { Reject {Open-OperationLock} 'OPERATION_IN_PROGRESS' 'after recovery the held operation.lock still refuses a second holder' } finally { $lock.Dispose() }
$script:ForceProtectOperationLock=$false

# F-11: a failed journal write/flush leaves the previous durable journal and removes the operation's own temp file (INV-06, CAS preserved).
Reset-Mocks;Enable-State $true $false | Out-Null
$before=Journal;$writer=${function:Write-JournalBytes}
function Write-JournalBytes([string]$Path,[byte[]]$Bytes){ [IO.File]::WriteAllBytes($Path,[byte[]]@(123)); throw 'SIMULATED_DISK_FULL' }
Reject {Save-State (Read-State)} 'SIMULATED_DISK_FULL' 'a disk-full during the temp journal write surfaces the original failure'
Check (((Journal) -ceq $before) -and ((Temps) -eq 0) -and ((Read-State).Phase -eq 'Active')) 'a temp-write failure preserves the last complete journal byte-for-byte and leaves no temp file'
Set-Item function:Write-JournalBytes $writer
$s=Read-State;$checkpoint=${function:Invoke-EngineCheckpoint}
function Invoke-EngineCheckpoint([string]$Phase){ if($Phase -eq 'JournalDurableBeforeReplace'){ throw 'INJECTED_JournalDurableBeforeReplace' } }
Reject {Save-State $s} 'INJECTED_JournalDurableBeforeReplace' 'a failure after the temp journal is flushed surfaces the original failure'
Check (((Journal) -ceq $before) -and ((Temps) -eq 0)) 'a flushed temp candidate is removed and the previous journal stays byte-exact'
Set-Item function:Invoke-EngineCheckpoint $checkpoint
Save-State (Read-State)
Check (((Read-State).Phase -eq 'Active') -and ((Temps) -eq 0)) 'after fault recovery a fresh journal commit succeeds with no temp file left'

# Regression: Save-State retries transient ERROR_UNABLE_TO_REMOVE_REPLACED (1175 / -2147023721) and fails with STATE_LOCKED_BY_OTHER_PROCESS if persistent.
Reset-Mocks;Enable-State $true $false | Out-Null
$heldStream=[IO.File]::Open($script:StatePath,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::ReadWrite)
try{
 Reject {Save-State (Read-State)} 'STATE_LOCKED_BY_OTHER_PROCESS' 'held state.json without delete sharing fails as STATE_LOCKED_BY_OTHER_PROCESS after retries'
}finally{
 $heldStream.Dispose()
}

Write-Output ('ENGINE_S01_PASS '+$script:Tests)
