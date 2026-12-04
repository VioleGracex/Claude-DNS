param([Parameter(Mandatory=$true)][string]$ScratchPath,[string]$AppPath='')
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot '..\tools\BoundedProcess.ps1')
$srcRoot=if($AppPath){$AppPath}else{(Resolve-Path (Join-Path $PSScriptRoot '..\app')).Path}
$engine=Join-Path $srcRoot 'Engine.ps1'

New-Item -ItemType Directory -Path $ScratchPath -Force | Out-Null
$script:Root=Join-Path $ScratchPath 'state'
$script:HostsFixture=Join-Path $ScratchPath 'hosts'
[IO.File]::WriteAllText($script:HostsFixture,"127.0.0.1 localhost`r`n::1 localhost`r`n",[Text.UTF8Encoding]::new($false))

. $engine -LibraryOnly -Servers @('94.140.14.14','94.140.15.15') -Template 'https://dns.adguard-dns.com/dns-query' -ProfileName 'AdGuard'
$script:Root=Join-Path $ScratchPath 'state'
$script:StatePath=Join-Path $script:Root 'state.json'
$script:ConflictBackupPath=Join-Path $script:Root 'conflict-backup.json'
$script:TestHostsPath=$script:HostsFixture

$script:FakeRules=@()
$script:FakeEffective=@()
$script:FakeDoh=@()
$script:FakeFwProfiles=@()
$script:FakeFwRules=@()
$script:FakeNet=$null
$script:SysAnswers=@{}
$script:NetCalls=0
$script:CacheFlushes=0
$script:NextGuid=1

function Test-Admin { return $true }
function Initialize-StateDirectory { [IO.Directory]::CreateDirectory($script:Root) | Out-Null }
function Protect-ConflictBackupFile([string]$Path) {}
function Assert-Capabilities($Encrypted) {}
function Get-Rules { return @($script:FakeRules) }
function Get-Doh { return @($script:FakeDoh) }
function Get-DnsClientNrptRule { [CmdletBinding()] param() return @($script:FakeRules) }
function Get-DnsClientNrptPolicy { [CmdletBinding()] param([switch]$Effective) return @($script:FakeEffective) }
function Get-DnsClientDohServerAddress { [CmdletBinding()] param() return @($script:FakeDoh) }
function Get-DnsClientServerAddress { [CmdletBinding()] param() return @() }
function Add-DnsClientNrptRule {
 [CmdletBinding()] param($Namespace,$NameServers,$DisplayName,$Comment,$NameEncoding,$DAProxyType,$DAIPsecEncryptionType,$DnsSecIPsecEncryptionType,$DAEnable,$DAIPsecRequired,$DnsSecEnable,$DnsSecValidationRequired,$DnsSecIPsecRequired,[switch]$PassThru,[Parameter(ValueFromRemainingArguments=$true)]$Rest)
 $id=('{00000000-0000-0000-0000-'+'{0:d12}' -f $script:NextGuid)+'}'
 $script:NextGuid++
 $r=[pscustomobject]@{Name=$id;Namespace=@($Namespace);NameServers=@($NameServers);DisplayName=$DisplayName;Comment=$Comment;DirectAccessEnabled=$false;DirectAccessProxyType='';DnsSecEnabled=$false;DnsSecValidationRequired=$false;NameEncoding=if($NameEncoding){$NameEncoding}else{'Disable'}}
 $script:FakeRules+= $r
 return $r
}
function Set-DnsClientNrptRule {
 [CmdletBinding()] param($Name,$Namespace,$NameServers,$DisplayName,$Comment)
 foreach($r in @($script:FakeRules)){
  if($r.Name -eq $Name){
   if($PSBoundParameters.ContainsKey('Namespace')){$r.Namespace=@($Namespace)}
   if($PSBoundParameters.ContainsKey('NameServers')){$r.NameServers=@($NameServers)}
  }
 }
}
function Remove-DnsClientNrptRule {
 [CmdletBinding()] param($Name,[switch]$Force)
 $script:FakeRules=@($script:FakeRules | Where-Object {$_.Name -ne $Name})
}
function Add-DnsClientDohServerAddress {
 [CmdletBinding()] param($ServerAddress,$DohTemplate,[bool]$AllowFallbackToUdp,[bool]$AutoUpgrade)
 $script:FakeDoh=@($script:FakeDoh | Where-Object {$_.ServerAddress -ne $ServerAddress})
 $script:FakeDoh+= [pscustomobject]@{ServerAddress=$ServerAddress;DohTemplate=$DohTemplate;AllowFallbackToUdp=$AllowFallbackToUdp;AutoUpgrade=$AutoUpgrade}
}
function Set-DnsClientDohServerAddress {
 [CmdletBinding()] param($ServerAddress,$DohTemplate,[bool]$AllowFallbackToUdp,[bool]$AutoUpgrade)
 $found=$false
 foreach($d in @($script:FakeDoh)){
  if($d.ServerAddress -eq $ServerAddress){
   if($PSBoundParameters.ContainsKey('DohTemplate')){$d.DohTemplate=$DohTemplate}
   if($PSBoundParameters.ContainsKey('AllowFallbackToUdp')){$d.AllowFallbackToUdp=$AllowFallbackToUdp}
   if($PSBoundParameters.ContainsKey('AutoUpgrade')){$d.AutoUpgrade=$AutoUpgrade}
   $found=$true
  }
 }
 if(!$found){throw ('DoH server not found: '+$ServerAddress)}
}
function Remove-DnsClientDohServerAddress {
 [CmdletBinding()] param($ServerAddress)
 $script:FakeDoh=@($script:FakeDoh | Where-Object {$_.ServerAddress -ne $ServerAddress})
}
function Clear-DnsResolverCache { $script:CacheFlushes++; return $true }
function Get-Effective {
 $eff=@()
 foreach($r in @($script:FakeRules)){$eff+=[pscustomobject]@{Namespace=$r.Namespace;NameServers=$r.NameServers}}
 foreach($e in @($script:FakeEffective)){$eff+=$e}
 return @($eff)
}
function Get-NetFirewallProfile { [CmdletBinding()] param() return @($script:FakeFwProfiles) }
function Get-NetFirewallRule {
 [CmdletBinding()] param($Direction,$Enabled,$Action,$Group)
 return @($script:FakeFwRules | Where-Object {
  (!$Direction -or $_.Direction -eq $Direction) -and
  (!$Enabled -or [string]$_.Enabled -eq [string]$Enabled) -and
  (!$Action -or $_.Action -eq $Action) -and
  (!$Group -or $_.Group -eq $Group)
 })
}
function Get-NetFirewallApplicationFilter { [CmdletBinding()] param($AssociatedNetFirewallRule) return [pscustomobject]@{Program=$AssociatedNetFirewallRule.Program} }
function Get-NetFirewallPortFilter { [CmdletBinding()] param($AssociatedNetFirewallRule) return [pscustomobject]@{Protocol=$AssociatedNetFirewallRule.Protocol;RemotePort=$AssociatedNetFirewallRule.RemotePort} }
function New-NetFirewallRule {
 [CmdletBinding()] param($Name,$DisplayName,$Group,$Direction,$Action,$Enabled,$Profile,$Protocol,$Program,$RemoteAddress,$RemotePort,$Service)
 $script:FakeFwRules=@($script:FakeFwRules | Where-Object {$_.Name -ne $Name})
 $script:FakeFwRules+= [pscustomobject]@{Name=$Name;DisplayName=$DisplayName;Group=$Group;Direction=$Direction;Action=$Action;Enabled=$Enabled;Program=$Program;Protocol=$Protocol;RemotePort=$RemotePort;Service=$Service}
}
function Disable-NetFirewallRule { [CmdletBinding()] param($Name) foreach($r in @($script:FakeFwRules)){if($r.Name -eq $Name){$r.Enabled='False'}} }
function Enable-NetFirewallRule { [CmdletBinding()] param($Name) foreach($r in @($script:FakeFwRules)){if($r.Name -eq $Name){$r.Enabled='True'}} }
function Remove-NetFirewallRule { [CmdletBinding()] param($Name) $script:FakeFwRules=@($script:FakeFwRules | Where-Object {$_.Name -ne $Name}) }
function Get-Network([bool]$IncludePlain=$false) {
 $script:NetCalls++
 if($script:FakeNet -is [scriptblock]){return (& $script:FakeNet $script:NetCalls $IncludePlain)}
 return $script:FakeNet
}
function Get-SystemAnswers([string]$Domain,[string]$Type='A') {
 if($script:SysAnswers.ContainsKey($Domain)){return @($script:SysAnswers[$Domain])}
 return @()
}

$script:Pass=0
function Check([bool]$Cond,[string]$Msg){if(!$Cond){throw ('FAIL '+$Msg)};$script:Pass++;Write-Output ('PASS '+$Msg)}

function Reset-All {
 if(Test-Path -LiteralPath $script:Root){Remove-Item -LiteralPath $script:Root -Recurse -Force}
 [IO.File]::WriteAllText($script:HostsFixture,"127.0.0.1 localhost`r`n::1 localhost`r`n",[Text.UTF8Encoding]::new($false))
 $script:FakeRules=@();$script:FakeEffective=@();$script:FakeDoh=@()
 $script:FakeFwProfiles=@();$script:FakeFwRules=@()
 $script:NetCalls=0;$script:CacheFlushes=0;$script:SysAnswers=@{}
 $script:Targets=@('daily-cloudcode-pa.googleapis.com','cloudcode-pa.googleapis.com')
 $script:Servers=@('94.140.14.14','94.140.15.15')
 $script:Template='https://dns.adguard-dns.com/dns-query'
 $script:FakeNet=[pscustomobject]@{
  Candidates=@(
   [pscustomobject]@{Server='94.140.14.14';DohValidated=$true;PlainValidated=$false;Validated=$true;TargetAnswers=[pscustomobject]@{'daily-cloudcode-pa.googleapis.com'=@('142.250.1.10');'cloudcode-pa.googleapis.com'=@('142.250.1.11')}},
   [pscustomobject]@{Server='94.140.15.15';DohValidated=$true;PlainValidated=$false;Validated=$true;TargetAnswers=[pscustomobject]@{'daily-cloudcode-pa.googleapis.com'=@('142.250.1.10');'cloudcode-pa.googleapis.com'=@('142.250.1.11')}}
  )
 }
 $script:SysAnswers=@{'daily-cloudcode-pa.googleapis.com'=@('142.250.1.10');'cloudcode-pa.googleapis.com'=@('142.250.1.11')}
}

# 1. False-positive fix: Same-NamespaceSet handles trailing dot + case
Reset-All
Check (Same-NamespaceSet @('DAILY-CLOUDCODE-PA.GOOGLEAPIS.COM.') @('daily-cloudcode-pa.googleapis.com')) 'Same-NamespaceSet ignores case and trailing dot'

# 2. False-positive fix: DoH SNI IP rotation succeeds on re-query while bogus 127.0.0.53 refuses
Reset-All
$rotatedCalls=0
$script:FakeNet={
 param($n,$p)
 $ip=if($n -eq 1){'142.250.1.10'}else{'172.217.5.10'}
 [pscustomobject]@{Candidates=@([pscustomobject]@{Server='94.140.14.14';DohValidated=$true;Validated=$true;TargetAnswers=[pscustomobject]@{'daily-cloudcode-pa.googleapis.com'=@($ip);'cloudcode-pa.googleapis.com'=@($ip)}})}
}
$firstNet=Get-Network $false
$rotAnswers=@([pscustomobject]@{Host='daily-cloudcode-pa.googleapis.com';A=@('172.217.5.10')})
$badRot=Get-FailedSystemHosts $rotAnswers $firstNet @('94.140.14.14') $false
Check (@($badRot).Count -eq 0 -and $script:NetCalls -eq 2) 'DoH IP rotation between preflight and Windows check passes after one provider re-query'

$bogusAnswers=@([pscustomobject]@{Host='daily-cloudcode-pa.googleapis.com';A=@('127.0.0.53')})
$badBogus=Get-FailedSystemHosts $bogusAnswers $firstNet @('94.140.14.14') $false
Check (@($badBogus).Count -eq 1 -and $script:NetCalls -eq 2) 'Bogus loopback answer fails without bypass re-query'

# 3. AG Unlocker multi-namespace NRPT strip & single-namespace backup + automatic disconnect rollback
Reset-All
$script:FakeRules=@(
 [pscustomobject]@{Name='{aaaaaaaa-0000-0000-0000-000000000001}';Namespace=@('daily-cloudcode-pa.googleapis.com','keep-unrelated.example.com');NameServers='127.0.0.53,83.220.169.155';DisplayName='AG Unlocker Multi';Comment='AG_UNLOCKER_NRPT_V2'},
 [pscustomobject]@{Name='{aaaaaaaa-0000-0000-0000-000000000002}';Namespace=@('cloudcode-pa.googleapis.com');NameServers='127.0.0.53';DisplayName='AG Unlocker Single';Comment='AG_UNLOCKER_NRPT_V2'}
)
$st0=Get-Status
Check ($st0.State -eq 'Conflict' -and $st0.Conflicts[0].Source -eq 'AgUnlockerMarker') 'AG_UNLOCKER_NRPT_V2 detected with AgUnlockerMarker source'
$script:ResolveNrpt=$true;$script:ResolveStale=$true;$script:ResolveHosts=$false;$script:ResolveDoh=$false;$script:ResolveFirewall=$false;$script:AltHosts=$false;$script:PermanentCleanup=$false
$res=Invoke-ResolveConflicts
$script:ResolveNrpt=$false
Check ($res.Code -eq 'CONFLICT_RESOLVED' -and $res.ResolvedNrpt.Count -eq 2 -and $res.HasConflictBackup) 'AG Unlocker rules resolved with backup saved'
$kept=@($script:FakeRules | Where-Object {$_.Name -eq '{aaaaaaaa-0000-0000-0000-000000000001}'})
Check ($kept.Count -eq 1 -and (@($kept[0].Namespace) -join ',') -eq 'keep-unrelated.example.com') 'multi-namespace foreign rule stripped only overlapping namespace'
Check ((@($script:FakeRules | Where-Object {$_.Name -eq '{aaaaaaaa-0000-0000-0000-000000000002}'})).Count -eq 0) 'single-namespace foreign rule removed cleanly'
$enRes=Enable-State $true $false
Check ($enRes.Active -and $enRes.State -eq 'DNS active') 'bridge connects cleanly after NRPT conflict resolution'
$restRes=Invoke-Restore
Check ($restRes.Code -eq 'ROLLED_BACK' -and ($restRes.ConflictRollback.RestoredNrpt -eq 2)) 'disconnect restores AGDNS bridge AND automatically rolls back foreign NRPT rules'
$restoredMulti=@($script:FakeRules | Where-Object {$_.Name -eq '{aaaaaaaa-0000-0000-0000-000000000001}'})
Check ($restoredMulti.Count -eq 1 -and 'daily-cloudcode-pa.googleapis.com' -in @($restoredMulti[0].Namespace) -and 'keep-unrelated.example.com' -in @($restoredMulti[0].Namespace)) 'multi-namespace foreign rule restored verbatim'
Check ((@($script:FakeRules | Where-Object {$_.Comment -eq 'AG_UNLOCKER_NRPT_V2'})).Count -eq 2 -and !(Test-Path -LiteralPath $script:ConflictBackupPath)) 'all foreign rules back and conflict-backup.json cleaned'

# 4. PermanentCleanup keeps leftover deleted on Disconnect AND retains backup for explicit rollback (AG-P0-03)
Reset-All
$script:FakeRules=@([pscustomobject]@{Name='{bbbbbbbb-0000-0000-0000-000000000001}';Namespace=@('daily-cloudcode-pa.googleapis.com');NameServers='127.0.0.53';DisplayName='Leftover';Comment='AG_UNLOCKER_NRPT'})
$script:ResolveNrpt=$true;$script:PermanentCleanup=$true
$permRes=Invoke-ResolveConflicts
$script:ResolveNrpt=$false;$script:PermanentCleanup=$false
Enable-State $true $false | Out-Null
$permRest=Invoke-Restore
$permCb=Read-ConflictBackup
Check ($script:FakeRules.Count -eq 0 -and (Test-Path -LiteralPath $script:ConflictBackupPath) -and @($permCb.NrptRules).Count -eq 1) 'PermanentCleanup keeps leftover deleted on Disconnect and retains backup for explicit rollback'
$permExplicit=Invoke-RollbackConflicts
Check ($permExplicit.RestoredNrpt -eq 1 -and !(Test-Path -LiteralPath $script:ConflictBackupPath)) 'Explicit rollback still restores PermanentCleanup entry and cleans backup'

# 5. Hosts conflict cleaning & exact rollback preserving unrelated entries
Reset-All
[IO.File]::WriteAllText($script:HostsFixture,"127.0.0.1 localhost`r`n# AG_UNLOCKER_HOSTS_BEGIN`r`n83.220.169.155 cloudcode-pa.googleapis.com`r`n# AG_UNLOCKER_HOSTS_END`r`n127.0.0.1 keep-me.local`r`n",[Text.UTF8Encoding]::new($false))
Check ((Get-Status).Code -eq 'HOSTS_CONFLICT') 'AG Unlocker hosts block triggers HOSTS_CONFLICT'
$script:ResolveHosts=$true
$hRes=Invoke-ResolveConflicts
$script:ResolveHosts=$false
$hContent=[IO.File]::ReadAllText($script:HostsFixture,[Text.UTF8Encoding]::new($false))
Check ($hContent -notmatch 'AG_UNLOCKER_HOSTS' -and $hContent -match 'keep-me\.local') 'hosts cleanup removes marker block and preserves unrelated hosts'
$rbHosts=Invoke-RollbackConflicts
$hRestored=[IO.File]::ReadAllText($script:HostsFixture,[Text.UTF8Encoding]::new($false))
Check ($rbHosts.RestoredHosts -eq 3 -and $hRestored -match '83\.220\.169\.155 cloudcode-pa\.googleapis\.com' -and $hRestored -match 'keep-me\.local') 'rollback restores backed-up hosts lines verbatim'

# 6. DoH conflict replacement, third-party drift protection & rollback
Reset-All
$script:FakeDoh=@([pscustomobject]@{ServerAddress='94.140.14.14';DohTemplate='https://other.invalid/dns-query';AllowFallbackToUdp=$true;AutoUpgrade=$false})
$script:ResolveDoh=$true
$dohRes=Invoke-ResolveConflicts
$script:ResolveDoh=$false
$curDoh=@($script:FakeDoh | Where-Object {$_.ServerAddress -eq '94.140.14.14'})[0]
Check ($curDoh.DohTemplate -eq 'https://dns.adguard-dns.com/dns-query' -and $curDoh.AutoUpgrade -and !$curDoh.AllowFallbackToUdp) 'ResolveDoh upgrades conflicting DoH template securely'
$null=Invoke-RollbackConflicts
$oldDoh=@($script:FakeDoh | Where-Object {$_.ServerAddress -eq '94.140.14.14'})[0]
Check ($oldDoh.DohTemplate -eq 'https://other.invalid/dns-query' -and $oldDoh.AllowFallbackToUdp -and !$oldDoh.AutoUpgrade) 'Rollback restores exact prior DoH registration'

# 6b. DoH rollback refuses to overwrite independent third-party edit and retains backup
Reset-All
$script:FakeDoh=@([pscustomobject]@{ServerAddress='94.140.14.14';DohTemplate='https://other.invalid/dns-query';AllowFallbackToUdp=$true;AutoUpgrade=$false})
$script:ResolveDoh=$true;$null=Invoke-ResolveConflicts;$script:ResolveDoh=$false
$script:FakeDoh[0].DohTemplate='https://third-party.example/dns-query'
$dohDriftErr=''
try{ $null=Invoke-RollbackConflicts }catch{ $dohDriftErr=$_.Exception.Message }
Check ($dohDriftErr -match 'DOH_CHANGED_INDEPENDENTLY' -and $script:FakeDoh[0].DohTemplate -eq 'https://third-party.example/dns-query' -and (Test-Path -LiteralPath $script:ConflictBackupPath)) 'Rollback refuses to overwrite independently edited DoH registration and keeps backup'

# 6c. Re-resolving owned DoH (e.g. shared-IP profile switch) updates AppliedTemplate while keeping original backup
Reset-All
$script:FakeDoh=@([pscustomobject]@{ServerAddress='94.140.14.14';DohTemplate='https://other.invalid/dns-query';AllowFallbackToUdp=$true;AutoUpgrade=$false})
$script:ResolveDoh=$true;$null=Invoke-ResolveConflicts
$script:Template='https://family.adguard-dns.com/dns-query'
$null=Invoke-ResolveConflicts;$script:ResolveDoh=$false
Check ($script:FakeDoh[0].DohTemplate -eq 'https://family.adguard-dns.com/dns-query') 'Re-resolving owned DoH updates template without losing original backup'
$null=Invoke-RollbackConflicts
Check ($script:FakeDoh[0].DohTemplate -eq 'https://other.invalid/dns-query' -and $script:FakeDoh[0].AllowFallbackToUdp -and !$script:FakeDoh[0].AutoUpgrade -and !(Test-Path -LiteralPath $script:ConflictBackupPath)) 'Rollback after DoH re-resolve restores original third-party registration'

# 6d. PartialStrip NRPT rollback refuses when stripped rule was edited independently
Reset-All
$script:FakeRules=@([pscustomobject]@{Name='{aaaaaaaa-0000-0000-0000-000000000009}';Namespace=@('daily-cloudcode-pa.googleapis.com','keep-unrelated.example.com');NameServers='127.0.0.53';DisplayName='Multi';Comment='AG_UNLOCKER_NRPT_V2'})
$script:ResolveNrpt=$true;$null=Invoke-ResolveConflicts;$script:ResolveNrpt=$false
$script:FakeRules[0].Namespace=@('edited-by-admin.example.com')
$nrptDriftErr=''
try{ $null=Invoke-RollbackConflicts }catch{ $nrptDriftErr=$_.Exception.Message }
Check ($nrptDriftErr -match 'NRPT_CONFLICT' -and (@($script:FakeRules[0].Namespace) -join ',') -eq 'edited-by-admin.example.com' -and (Test-Path -LiteralPath $script:ConflictBackupPath)) 'PartialStrip rollback refuses to overwrite independently edited foreign NRPT rule'

# 7. Firewall default-outbound-block adds scoped Allow + rollback; explicit Outbound Block rules are NEVER disabled
Reset-All
$script:FakeFwProfiles=@([pscustomobject]@{Name='Private';Enabled=$true;DefaultInboundAction='Block';DefaultOutboundAction='Block'})
$script:FakeFwRules=@()
$script:ResolveFirewall=$true
$fwRes=Invoke-ResolveConflicts
$script:ResolveFirewall=$false
$allows=@($script:FakeFwRules | Where-Object {$_.Group -eq 'Antigravity-Gemini DNS'})
Check ($allows.Count -eq 2 -and $script:FakeFwProfiles[0].DefaultOutboundAction -eq 'Block') 'Firewall default-outbound-block adds scoped Allow rules and preserves DefaultOutboundAction'
$null=Invoke-RollbackConflicts
Check ((@($script:FakeFwRules | Where-Object {$_.Group -eq 'Antigravity-Gemini DNS'})).Count -eq 0) 'Firewall rollback removes AGDNS scoped Allow rules cleanly'

Reset-All
$script:FakeFwProfiles=@([pscustomobject]@{Name='Private';Enabled=$true;DefaultInboundAction='Block';DefaultOutboundAction='Block'})
$script:FakeFwRules=@([pscustomobject]@{Name='Block-443';DisplayName='Custom Block 443';Group='ThirdParty';Direction='Outbound';Action='Block';Enabled='True';Program='Any';Protocol='TCP';RemotePort='443';Profile='Private'})
$script:ResolveFirewall=$true
$fwBlockErr=''
try{ $null=Invoke-ResolveConflicts }catch{ $fwBlockErr=$_.Exception.Message }
$script:ResolveFirewall=$false
$blk=@($script:FakeFwRules | Where-Object {$_.Name -eq 'Block-443'})[0]
Check ($fwBlockErr -match 'FIREWALL_BLOCKED' -and $blk.Enabled -eq 'True' -and (@($script:FakeFwRules | Where-Object {$_.Group -eq 'Antigravity-Gemini DNS'})).Count -eq 0) 'Explicit outbound Block rule refuses with FIREWALL_BLOCKED and is never disabled'

# 7b. Firewall Plain DNS mode adds scoped UDP/TCP 53 Allow rules for Dnscache under DefaultOutboundAction=Block
Reset-All
$script:FakeFwProfiles=@([pscustomobject]@{Name='Private';Enabled=$true;DefaultInboundAction='Block';DefaultOutboundAction='Block'})
$script:FakeFwRules=@([pscustomobject]@{Name='Block-Domain-Only';DisplayName='Domain Only Block';Group='Corp';Direction='Outbound';Action='Block';Enabled='True';Program='Any';Protocol='TCP';RemotePort='443';Profile='Domain'})
$script:Plain=$true;$script:ResolveFirewall=$true
$null=Invoke-ResolveConflicts
$script:Plain=$false;$script:ResolveFirewall=$false
$plainAllows=@($script:FakeFwRules | Where-Object {$_.Group -eq 'Antigravity-Gemini DNS'})
Check ($plainAllows.Count -eq 4 -and (@($plainAllows | Where-Object {$_.RemotePort -eq '53'}).Count -eq 2)) 'Plain DNS firewall resolution ignores inactive Domain block and adds scoped port 53 Allow rules'
$null=Invoke-RollbackConflicts

# 8. Scoped Alternative hosts Mode for GPO conflict + JC-1 preserved + Disconnect cleanup + NRPT switch cleanup
Reset-All
$script:Targets=@('daily-cloudcode-pa.googleapis.com','cloudcode-pa.googleapis.com','.google.com')
$script:FakeEffective=@([pscustomobject]@{Namespace=@('daily-cloudcode-pa.googleapis.com');NameServers='10.0.0.1'})
$gpoSt=Get-Status
Check ($gpoSt.Code -eq 'NRPT_GPO_CONFLICT') 'Effective GPO policy detected as NRPT_GPO_CONFLICT'
$script:AltHosts=$true;$script:ResolveNrpt=$true
$altRes=Invoke-ResolveConflicts
$script:AltHosts=$false;$script:ResolveNrpt=$false
$altHostsText=[IO.File]::ReadAllText($script:HostsFixture,[Text.UTF8Encoding]::new($false))
Check ($altRes.Code -eq 'ALT_HOSTS_ACTIVE' -and $altRes.AltHostsActive -and $altHostsText -match '# AGDNS_ALT_HOSTS_BEGIN' -and $altHostsText -match '142\.250\.1\.10 daily-cloudcode-pa\.googleapis\.com' -and !($altHostsText -match '\.google\.com') -and !(Test-Path -LiteralPath $script:StatePath)) 'AltHosts writes validated IPs for exact hosts only, skips suffix targets, keeps state.json clean (JC-1)'
$altRest=Invoke-Restore
$afterAltHostsText=[IO.File]::ReadAllText($script:HostsFixture,[Text.UTF8Encoding]::new($false))
Check ($altRest.ConflictRollback.RemovedAltHosts -and !($afterAltHostsText -match 'AGDNS_ALT_HOSTS') -and !(Test-Path -LiteralPath $script:ConflictBackupPath)) 'Invoke-Restore cleans AltHosts even when state.json is Absent'

# 9. AG-P0-01: Assisted Invoke-Restore with ExpectedRevision + conflict-backup.json succeeds and rolls back
Reset-All
$script:FakeRules=@([pscustomobject]@{Name='{cccccccc-0000-0000-0000-000000000001}';Namespace=@('daily-cloudcode-pa.googleapis.com');NameServers='127.0.0.53';DisplayName='AG';Comment='AG_UNLOCKER_NRPT_V2'})
$script:ResolveNrpt=$true;$null=Invoke-ResolveConflicts;$script:ResolveNrpt=$false
Enable-State $true $false | Out-Null
$assistedCtx=Get-AssistedContext
$script:ExpectedRevision=$assistedCtx.Revision
$script:ExpectedUntilMs=[DateTimeOffset]::UtcNow.AddMinutes(5).ToUnixTimeMilliseconds()
$assistedRest=Invoke-Restore
$script:ExpectedRevision=$null;$script:ExpectedUntilMs=0
Check ($assistedRest.Code -eq 'ROLLED_BACK' -and $assistedRest.ConflictRollback.RestoredNrpt -eq 1 -and !(Test-Path -LiteralPath $script:ConflictBackupPath)) 'AG-P0-01: Assisted Invoke-Restore with ExpectedRevision succeeds and rolls back conflict-backup'

# 10. AG-P0-02: Sequential Save-ConflictBackup overwrites cleanly on PS 5.1 (no File.Replace $null crash)
Reset-All
$script:FakeRules=@([pscustomobject]@{Name='{dddddddd-0000-0000-0000-000000000001}';Namespace=@('daily-cloudcode-pa.googleapis.com');NameServers='127.0.0.53';DisplayName='AG';Comment='AG_UNLOCKER_NRPT_V2'})
[IO.File]::WriteAllText($script:HostsFixture,"127.0.0.1 localhost`r`n127.0.0.1 cloudcode-pa.googleapis.com`r`n",[Text.UTF8Encoding]::new($false))
$script:ResolveNrpt=$true;$null=Invoke-ResolveConflicts;$script:ResolveNrpt=$false
$script:ResolveHosts=$true;$null=Invoke-ResolveConflicts;$script:ResolveHosts=$false
$seqCb=Read-ConflictBackup
Check (@($seqCb.NrptRules).Count -eq 1 -and @($seqCb.HostsEntries).Count -eq 1) 'AG-P0-02: Second resolve-conflicts updates conflict-backup.json without PS5.1 File.Replace crash'

# 11. AG-P1-06: Multi-namespace local NRPT rule is NOT misclassified as GPO
Reset-All
$script:FakeRules=@([pscustomobject]@{Name='{eeeeeeee-0000-0000-0000-000000000001}';Namespace=@('daily-cloudcode-pa.googleapis.com','unrelated.example.com');NameServers='127.0.0.53';DisplayName='LocalMulti';Comment='LOCAL_MULTI'})
$multiAna=Analyze-DnsRules (Get-Rules) (Get-Effective) $null $script:Targets $script:Servers @() $false $script:Template
Check ($multiAna.ConflictCode -eq 'NRPT_CONFLICT' -and @($multiAna.Conflicts | Where-Object {$_.Kind -eq 'GpoPolicy'}).Count -eq 0) 'AG-P1-06: Multi-namespace local NRPT rule classified as local NRPT_CONFLICT, not GpoPolicy'

# 12. AG-P1-05: AltHosts status stays ALT_HOSTS_ACTIVE even when GPO/NRPT conflict is present
Reset-All
$script:FakeEffective=@([pscustomobject]@{Namespace=@('daily-cloudcode-pa.googleapis.com');NameServers='10.0.0.1'})
$script:AltHosts=$true;$null=Invoke-ResolveConflicts;$script:AltHosts=$false
$altSt=Get-Status
Check ($altSt.AltHostsActive -and $altSt.State -eq 'Alternative active' -and $altSt.Code -eq 'ALT_HOSTS_ACTIVE') 'AG-P1-05: Get-Status reports ALT_HOSTS_ACTIVE even over GPO conflict'

# 13. AG-P1-04: Test-BogusIp catches 198.18.0.0/15 fake-IP TUN range and ::
Check ((Test-BogusIp '198.18.0.1') -and (Test-BogusIp '198.19.255.254') -and (Test-BogusIp '::') -and !(Test-BogusIp '142.250.1.10')) 'AG-P1-04: Test-BogusIp catches 198.18.0.0/15 fake-IP and ::'

# 14. ResolveFirewall matches unexpanded %SystemRoot%\system32\svchost.exe (refusing FIREWALL_BLOCKED without disabling) while ignoring unrelated DiagTrack and IP-scoped 443 rules
Reset-All
$script:FakeFwRules=@(
 [pscustomobject]@{Name='Block-Dnscache-Unexp';DisplayName='Block Dnscache';Group='ThirdParty';Direction='Outbound';Action='Block';Enabled='True';Program='%SystemRoot%\system32\svchost.exe';Protocol='TCP';RemotePort='80-443';Service='Dnscache';RemoteAddress='Any'},
 [pscustomobject]@{Name='Block-DiagTrack';DisplayName='Block DiagTrack';Group='Privacy';Direction='Outbound';Action='Block';Enabled='True';Program='%SystemRoot%\system32\svchost.exe';Protocol='TCP';RemotePort='443';Service='DiagTrack';RemoteAddress='Any'},
 [pscustomobject]@{Name='Block-Malicious-IP';DisplayName='Block Bad IP';Group='Security';Direction='Outbound';Action='Block';Enabled='True';Program='Any';Protocol='TCP';RemotePort='443';Service='Any';RemoteAddress='203.0.113.99'}
)
$script:ResolveFirewall=$true;$unexpErr=''
try{ $null=Invoke-ResolveConflicts }catch{ $unexpErr=$_.Exception.Message }
$script:ResolveFirewall=$false
$rDns=@($script:FakeFwRules | Where-Object {$_.Name -eq 'Block-Dnscache-Unexp'})[0]
$rDiag=@($script:FakeFwRules | Where-Object {$_.Name -eq 'Block-DiagTrack'})[0]
$rBad=@($script:FakeFwRules | Where-Object {$_.Name -eq 'Block-Malicious-IP'})[0]
Check ($unexpErr -match 'FIREWALL_BLOCKED' -and $rDns.Enabled -eq 'True' -and $rDiag.Enabled -eq 'True' -and $rBad.Enabled -eq 'True') 'ResolveFirewall refuses %SystemRoot% Dnscache block without disabling any firewall rule'
$script:FakeFwRules=@($rDiag,$rBad)
$script:ResolveFirewall=$true;$nonBlockingOk=$true
try{ $null=Invoke-ResolveConflicts }catch{ $nonBlockingOk=$false }
$script:ResolveFirewall=$false
Check ($nonBlockingOk) 'ResolveFirewall ignores unrelated DiagTrack and non-overlapping IP-scoped 443 rules'

# 15. AG-P2-04: Unclosed BEGIN marker does not eat rest of hosts, and ResolveHosts skips AGDNS_ALT block
Reset-All
[IO.File]::WriteAllText($script:HostsFixture,"127.0.0.1 localhost`r`n# AGDNS_ALT_HOSTS_BEGIN`r`n127.0.0.1 keep-after-unclosed.local`r`n",[Text.UTF8Encoding]::new($false))
$unclosedStripped=@(Strip-AgdnsAltHostsLines ([IO.File]::ReadAllLines($script:HostsFixture)))
Check (($unclosedStripped -join "`n") -match 'keep-after-unclosed\.local') 'AG-P2-04: Unclosed AGDNS_ALT_HOSTS_BEGIN does not delete remainder of hosts file'

# 16. AG-P1-11: Get-UnshadowedProbeHosts keeps explicitly applied exact host when broader suffix is skipped
$unsh=@(Get-UnshadowedProbeHosts @('daily-cloudcode-pa.googleapis.com') @('.googleapis.com') @())
Check ($unsh.Count -eq 1 -and $unsh[0] -eq 'daily-cloudcode-pa.googleapis.com') 'AG-P1-11: Applied exact FQDN is not shadowed by skipped broader suffix'

# 17. Final Hardening: Out-of-scope stale AgDns:* rules are cleaned by Invoke-Restore while foreign rules remain untouched
Reset-All
$script:FakeRules=@(
 [pscustomobject]@{Name='{stale-out-of-scope}';Namespace=@('orphan.example.test');NameServers=@('193.233.112.67');DisplayName='AgDns deadbeef01';Comment='AgDns:deadbeef01'},
 [pscustomobject]@{Name='{foreign-keep}';Namespace=@('vpn.internal.corp');NameServers=@('10.0.0.53');DisplayName='Corp VPN';Comment='CorpVpn'}
)
$restOut=Invoke-Restore
Check ((@($script:FakeRules | Where-Object {$_.Name -eq '{stale-out-of-scope}'}).Count -eq 0) -and (@($script:FakeRules | Where-Object {$_.Name -eq '{foreign-keep}'}).Count -eq 1)) 'Hardening FH-17: Invoke-Restore sweeps out-of-scope stale AgDns:* rule without touching foreign rules'

# 18. Final Hardening: Get-FwOutboundBlockRules skips loopback-only RemoteAddress and foreign LocalUser sandbox rules
Reset-All
$script:FakeFwRules=@(
 [pscustomobject]@{Name='codex_sandbox_offline_block_outbound';DisplayName='codex_sandbox_offline_block_outbound';Group='';Direction='Outbound';Action='Block';Enabled='True';Program='Any';Protocol='Any';RemotePort='Any';Service='Any';RemoteAddress='Any';LocalUser='O:LSD:(A;;CC;;;S-1-5-21-999-888-777-1003)'},
 [pscustomobject]@{Name='loopback_only_block';DisplayName='loopback_only_block';Group='';Direction='Outbound';Action='Block';Enabled='True';Program='Any';Protocol='TCP';RemotePort='443';Service='Any';RemoteAddress='127.0.0.1'},
 [pscustomobject]@{Name='real_443_block';DisplayName='real_443_block';Group='';Direction='Outbound';Action='Block';Enabled='True';Program='Any';Protocol='TCP';RemotePort='443';Service='Any';RemoteAddress='Any'}
)
$fwBlocks=@(Get-FwOutboundBlockRules)
Check (($fwBlocks.Count -eq 1) -and ($fwBlocks[0].Name -eq 'real_443_block')) 'Hardening FH-18: Get-FwOutboundBlockRules skips foreign LocalUser sandbox rule and loopback-only block'

# 19. Final Hardening: Restore-PreviousProfile does not crash under StrictMode on $plain variable order
Reset-All
$prevMock=[pscustomobject]@{Targets=@('antigravity-pa.googleapis.com');Servers=@('193.233.112.67');Template='';ProfileName='TestPrev';Protocol='DoH'}
$strictMsg=''
try{ Restore-PreviousProfile $prevMock 'SIMULATED_SWITCH_FAIL' }catch{ $strictMsg=$_.Exception.Message }
Check ($strictMsg -notmatch 'cannot be retrieved because it has not been set' -and ($strictMsg -match 'PROFILE_SWITCH_FAILED_PREVIOUS_RESTORED|RECOVERY_REQUIRED')) 'Hardening FH-19: Restore-PreviousProfile executes cleanly under StrictMode without undefined $plain crash'

# 20. RC1 Win10 Compatibility: Engine works cleanly when DoH cmdlets are absent (Windows 10)
Reset-All
$origDohAvail=(Get-Item function:Test-DohCmdletsAvailable).ScriptBlock
$origAssertCap=(Get-Item function:Assert-Capabilities).ScriptBlock
try {
 Set-Item -Path function:Test-DohCmdletsAvailable -Value { return $false }
 Set-Item -Path function:Assert-Capabilities -Value { param([bool]$Encrypted=$true); if(!(Test-NrptCmdletsAvailable)){throw 'NRPT_UNSUPPORTED_BY_OS'}; if($Encrypted -and !(Test-DohCmdletsAvailable)){throw 'DOH_UNSUPPORTED_BY_OS'} }
 $w10Ctx=Get-AssistedContext
 Check ($w10Ctx.DohSupported -eq $false -and $w10Ctx.NrptSupported -eq $true -and $w10Ctx.OsBuild -gt 0) 'RC1-W10: Get-AssistedContext succeeds on Windows 10 without DoH cmdlets and reports DohSupported=false'
 $w10St=Get-Status
 Check ($w10St.DohSupported -eq $false -and $w10St.State -eq 'Not configured') 'RC1-W10: Get-Status succeeds on Windows 10 without DoH cmdlets'
 $script:AltHosts=$true
 $w10Alt=Invoke-ResolveConflicts
 $script:AltHosts=$false
 Check ($w10Alt.Code -eq 'ALT_HOSTS_ACTIVE' -and $w10Alt.AltHostsActive) 'RC1-W10: AltHosts fallback works on Windows 10 without DoH cmdlets'
 $null=Invoke-Restore
 $dohErr=''
 $script:ResolveDoh=$true
 try { $null=Invoke-ResolveConflicts } catch { $dohErr=$_.Exception.Message }
 $script:ResolveDoh=$false
 Check ($dohErr -match 'DOH_UNSUPPORTED_BY_OS') 'RC1-W10: -ResolveDoh cleanly refuses with DOH_UNSUPPORTED_BY_OS when DoH cmdlets are absent'
} finally {
 Set-Item -Path function:Test-DohCmdletsAvailable -Value $origDohAvail
 Set-Item -Path function:Assert-Capabilities -Value $origAssertCap
}

# 21. RC1 Fixes: ReadOnly hosts atomic write + Browser-only Get-Hosts includes Gemini hosts + IPsecTrustAuthority NRPT rollback
Reset-All
[IO.File]::WriteAllText($script:HostsFixture,"127.0.0.1 localhost`r`n",[Text.UTF8Encoding]::new($false))
[IO.File]::SetAttributes($script:HostsFixture, ([IO.File]::GetAttributes($script:HostsFixture) -bor [IO.FileAttributes]::ReadOnly))
try {
 Write-HostsLinesAtomic $script:HostsFixture @('127.0.0.1 localhost','142.250.74.78 daily-cloudcode-pa.googleapis.com')
 $roAttr=([IO.File]::GetAttributes($script:HostsFixture) -band [IO.FileAttributes]::ReadOnly) -ne 0
 $roText=[IO.File]::ReadAllText($script:HostsFixture,[Text.UTF8Encoding]::new($false))
 Check ($roAttr -and $roText -match 'daily-cloudcode-pa\.googleapis\.com') 'RC1-RO: Write-HostsLinesAtomic updates ReadOnly hosts file and preserves ReadOnly attribute'
} finally {
 [IO.File]::SetAttributes($script:HostsFixture, ([IO.File]::GetAttributes($script:HostsFixture) -band (-bnot [IO.FileAttributes]::ReadOnly)))
}
$browserHosts=@(Get-Hosts @('.google.com','.googleapis.com'))
Check (('gemini.google.com' -in $browserHosts) -and ('geminiweb-pa.clients6.google.com' -in $browserHosts)) 'RC1-SCOPE: Get-Hosts for Browser-only scope includes gemini.google.com and geminiweb-pa.clients6.google.com'

# 22. Convergence Hardening: Dnscache stopped guard + direct GPO NRPT registry detection + AV-locked hosts fallback + single-snapshot Restore-State
Reset-All
$origSvcRunning=(Get-Item function:Test-DnsClientServiceRunning).ScriptBlock
$origAssertCap2=(Get-Item function:Assert-Capabilities).ScriptBlock
try {
 Set-Item -Path function:Test-DnsClientServiceRunning -Value { return $false }
 Set-Item -Path function:Assert-Capabilities -Value { param([bool]$Encrypted=$true); if(!(Test-NrptCmdletsAvailable)){throw 'NRPT_UNSUPPORTED_BY_OS'}; if($Encrypted -and !(Test-DohCmdletsAvailable)){throw 'DOH_UNSUPPORTED_BY_OS'}; if(!(Test-DnsClientServiceRunning)){throw 'DNS_SERVICE_STOPPED: Windows DNS Client (Dnscache) service is not running'} }
 $svcErr=''
 $writesBeforeSvc=$script:FakeRules.Count
 try { $null=Enable-State $true $false } catch { $svcErr=$_.Exception.Message }
 Check ($svcErr -match 'DNS_SERVICE_STOPPED' -and $script:FakeRules.Count -eq $writesBeforeSvc) 'Convergence-Dnscache: stopped Dnscache service refuses Apply before any mutation'
} finally {
 Set-Item -Path function:Test-DnsClientServiceRunning -Value $origSvcRunning
 Set-Item -Path function:Assert-Capabilities -Value $origAssertCap2
}

Reset-All
$origGpoFn=(Get-Item function:Get-GpoNrptRules).ScriptBlock
try {
 Set-Item -Path function:Get-GpoNrptRules -Value { return @([pscustomobject]@{Name='{gpo-0001}';Namespace=@('.googleapis.com');NameServers=@('192.0.2.53')}) }
 $gpoAnalysis=Analyze-DnsRules @() @() $null $script:Targets @($script:Servers) @() $true $script:Template
 Check ($gpoAnalysis.HasBlockingConflict -and $gpoAnalysis.ConflictCode -eq 'NRPT_GPO_CONFLICT') 'Convergence-GPO: direct GPO NRPT store overlap triggers NRPT_GPO_CONFLICT'
} finally {
 Set-Item -Path function:Get-GpoNrptRules -Value $origGpoFn
}

Reset-All
[IO.File]::WriteAllText($script:HostsFixture,"127.0.0.1 localhost`r`n",[Text.UTF8Encoding]::new($false))
# Hold hosts open with ReadWrite sharing (simulates AV/filter driver blocking File.Replace while allowing in-place write)
$avHold=[IO.FileStream]::new($script:HostsFixture,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::ReadWrite)
try {
 Write-HostsLinesAtomic $script:HostsFixture @('127.0.0.1 localhost','203.0.113.10 daily-cloudcode-pa.googleapis.com')
} finally {
 $avHold.Dispose()
}
$avAfter=[IO.File]::ReadAllText($script:HostsFixture,[Text.UTF8Encoding]::new($false))
Check ($avAfter -match '203\.0\.113\.10 daily-cloudcode-pa\.googleapis\.com') 'Convergence-HostsAV: Write-HostsLinesAtomic succeeds via in-place fallback when replace is blocked by share-read holder'

Write-Output ('CONFLICT_RESOLUTION_PASS '+$script:Pass)
