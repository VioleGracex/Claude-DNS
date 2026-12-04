param(
 [Parameter(Mandatory=$true)][string]$DisposableProfileSid,
 [Parameter(Mandatory=$true)][string]$OwnerProfileSid,
 [Parameter(Mandatory=$true)][string]$ChecksDll,
 [Parameter(Mandatory=$true)][string]$EvidenceRoot,
 [string]$Dotnet='dotnet',
 [ValidateSet('All','Before','Run','After')][string]$Phase='All',
 [string]$ProfileSnapshotRoot='',
 [string]$ProfileSnapshotReceipt=''
)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'SafeGateEnvironment.ps1')
Assert-DisposableGate -DisposableProfileSid $DisposableProfileSid -OwnerProfileSid $OwnerProfileSid
if($ProfileSnapshotRoot -and $Phase -notin @('Before','After')){throw 'SNAPSHOT_REQUIRES_SEPARATE_BEFORE_AFTER_PHASES'}
if(-not [IO.Path]::IsPathRooted($EvidenceRoot)){throw 'ABSOLUTE_EVIDENCE_ROOT_REQUIRED'}
# Refuse evidence inside the profile: it would itself pollute the profile manifest.
$profileRoot=[Environment]::GetFolderPath('UserProfile').TrimEnd('\')+'\'
if([IO.Path]::GetFullPath($EvidenceRoot).StartsWith($profileRoot,[StringComparison]::OrdinalIgnoreCase)){throw 'EVIDENCE_MUST_BE_OUTSIDE_PROFILE'}
if($Phase -in @('All','Before')){
 if(Test-Path -LiteralPath $EvidenceRoot){throw 'FRESH_ABSOLUTE_EVIDENCE_ROOT_REQUIRED'}
 New-Item -ItemType Directory -Path $EvidenceRoot | Out-Null
}elseif(-not (Test-Path -LiteralPath (Join-Path $EvidenceRoot 'before.json'))){throw 'BEFORE_MANIFEST_REQUIRED'}
$profileScanRoot=if($ProfileSnapshotRoot){[IO.Path]::GetFullPath($ProfileSnapshotRoot).TrimEnd('\')}else{$profileRoot.TrimEnd('\')}
if(-not (Test-Path -LiteralPath $profileScanRoot -PathType Container)){throw 'PROFILE_SCAN_ROOT_UNAVAILABLE'}
$snapshotInfo=$null
if($ProfileSnapshotRoot){
 if(-not $ProfileSnapshotReceipt){throw 'SNAPSHOT_RECEIPT_REQUIRED'}
 $snapshot=Get-Content -LiteralPath $ProfileSnapshotReceipt -Raw | ConvertFrom-Json
 $snapshotId=[guid]$snapshot.shadow.ID
 if($snapshot.status -ne 'PASS' -or [IO.Path]::GetFullPath($snapshot.profilePath).TrimEnd('\') -ne $profileScanRoot -or -not $profileScanRoot.EndsWith($profileRoot.TrimEnd('\').Substring(2),[StringComparison]::OrdinalIgnoreCase) -or -not (Test-Path -LiteralPath (Join-Path $profileScanRoot 'NTUSER.DAT'))){throw 'SNAPSHOT_PROFILE_MAPPING_INVALID'}
 $snapshotTime=[DateTimeOffset]$snapshot.shadow.InstallDate
 $snapshotInfo=[ordered]@{id=$snapshotId.ToString();createdUtc=$snapshotTime.ToUniversalTime().ToString('o');receipt=$ProfileSnapshotReceipt}
}
$errorsList=[Collections.Generic.List[string]]::new()
function Get-TreeManifest([string]$Path) {
 $rows=[Collections.Generic.List[object]]::new()
 if(Test-Path -LiteralPath $Path){
  $pending=[Collections.Generic.Stack[string]]::new();$pending.Push($Path)
  while($pending.Count -gt 0){
   $dir=$pending.Pop()
   try{$entries=@(Get-ChildItem -LiteralPath $dir -Force -ErrorAction Stop)}catch{$errorsList.Add('ENUM '+$dir+': '+$_.Exception.Message);continue}
   foreach($item in $entries){
    $key=$item.FullName.Substring($Path.Length).TrimStart('\')
    if($item.Attributes -band [IO.FileAttributes]::ReparsePoint){$rows.Add([ordered]@{path=$key;kind='reparse';target=@($item.Target)});continue}
    if($item.PSIsContainer){$rows.Add([ordered]@{path=$key;kind='directory'});$pending.Push($item.FullName);continue}
    # Loaded registry hives cannot be opened as ordinary files. Their logical content is captured under HKCU.
    # Keep the backing/log filenames in the profile inventory; do not hide other locked/unreadable files.
    if($Path.TrimEnd('\') -eq $profileScanRoot -and ($key -match '^NTUSER\.DAT($|[.{])' -or $key -match '^AppData\\Local\\Microsoft\\Windows\\UsrClass\.dat($|[.{])')){
     $rows.Add([ordered]@{path=$key;kind='registry-hive-backing';coverage='logical HKCU snapshot; physical bytes/log churn not compared'});continue
    }
    try{$rows.Add([ordered]@{path=$key;kind='file';length=$item.Length;sha256=(Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256 -ErrorAction Stop).Hash})}
    catch{$errorsList.Add('HASH '+$item.FullName+': '+$_.Exception.Message)}
   }
  }
 }
 return ,@($rows | Sort-Object { $_.path })
}
function Get-HkcuManifest {
 $rows=[Collections.Generic.List[object]]::new()
 $pending=[Collections.Generic.Stack[string]]::new();$pending.Push('')
 while($pending.Count -gt 0){
  $path=$pending.Pop();$key=$null
  try{
   $key=[Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($path,$false)
   if($null -eq $key){throw 'key vanished'}
   $rows.Add([ordered]@{path=$path;kind='key'})
   foreach($name in $key.GetValueNames()){
    $value=$key.GetValue($name,$null,[Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
    $text=ConvertTo-Json -InputObject $value -Compress -Depth 8
    $hash=[Security.Cryptography.SHA256]::Create()
    try{$digest=[BitConverter]::ToString($hash.ComputeHash([Text.Encoding]::UTF8.GetBytes($text))).Replace('-','')}finally{$hash.Dispose()}
    $rows.Add([ordered]@{path=$path;kind='value';name=$name;type=$key.GetValueKind($name).ToString();sha256=$digest})
   }
   foreach($child in $key.GetSubKeyNames()){$pending.Push($(if($path){$path+'\'+$child}else{$child}))}
  }catch{$errorsList.Add('REG '+$path+': '+$_.Exception.Message)}finally{if($key){$key.Dispose()}}
 }
 return ,@($rows | Sort-Object { $_.path },{ $_.kind },{ $_.name })
}
function Save-Manifest([string]$Phase){
 $errorsList.Clear()
 $manifest=[ordered]@{
  identity=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
  profileRoot=$profileRoot
  hkcu=Get-HkcuManifest
  profile=Get-TreeManifest $profileScanRoot
  profileScanRoot=$profileScanRoot
  profileSnapshot=$snapshotInfo
  staging=Get-TreeManifest (Join-Path $EvidenceRoot 'staging')
  scope='Whole profile regular files and directory/reparse inventory; NTUSER/UsrClass hive backing/log bytes excluded in favor of full logical HKCU. Reparse targets not traversed. Any other read error blocks acceptance.'
  errors=@($errorsList)
 }
 $manifest | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $EvidenceRoot ($Phase+'.json')) -Encoding UTF8
 return $manifest
}
$before=if($Phase -in @('All','Before')){Save-Manifest 'before'}else{Get-Content -LiteralPath (Join-Path $EvidenceRoot 'before.json') -Raw | ConvertFrom-Json}
if($before.identity -ne [Security.Principal.WindowsIdentity]::GetCurrent().User.Value){throw 'MANIFEST_PROFILE_IDENTITY_MISMATCH'}
if($before.errors.Count -ne 0){throw 'BEFORE_MANIFEST_INCOMPLETE: preserve evidence; do not run surfaces'}
if($Phase -eq 'Before'){return}
$exitCode=1
if($Phase -in @('All','Run')){
 if(Test-Path -LiteralPath (Join-Path $EvidenceRoot 'native-exit.json')){throw 'NATIVE_RUN_ALREADY_RECORDED'}
 try{
  & $Dotnet $ChecksDll --native $DisposableProfileSid $OwnerProfileSid $EvidenceRoot *> (Join-Path $EvidenceRoot 'native-checks.txt')
  $exitCode=$LASTEXITCODE
 }finally{
  [ordered]@{identity=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value;exitCode=$exitCode;time=(Get-Date).ToString('o')} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $EvidenceRoot 'native-exit.json') -Encoding UTF8
  if($Phase -eq 'All'){$after=Save-Manifest 'after'}
 }
 if($Phase -eq 'Run'){if($exitCode -ne 0){exit $exitCode};return}
}else{
 $run=Get-Content -LiteralPath (Join-Path $EvidenceRoot 'native-exit.json') -Raw | ConvertFrom-Json
 if($run.identity -ne $before.identity){throw 'NATIVE_RUN_PROFILE_IDENTITY_MISMATCH'}
 $exitCode=$run.exitCode
 if($before.profileSnapshot){
  if(-not $snapshotInfo -or $snapshotInfo.id -eq $before.profileSnapshot.id -or [DateTimeOffset]$snapshotInfo.createdUtc -le [DateTimeOffset]$run.time){throw 'AFTER_SNAPSHOT_MUST_BE_DISTINCT_AND_NEWER_THAN_NATIVE_EXIT'}
 }elseif($snapshotInfo){throw 'BEFORE_AFTER_PROFILE_CAPTURE_METHOD_MISMATCH'}
 if(Test-Path -LiteralPath (Join-Path $EvidenceRoot 'after.json')){throw 'AFTER_MANIFEST_ALREADY_RECORDED'}
 $after=Save-Manifest 'after'
}
$hkcuDiff=@(Compare-Object @($before.hkcu | ConvertTo-Json -Compress -Depth 12) @($after.hkcu | ConvertTo-Json -Compress -Depth 12))
$profileDiff=@(Compare-Object @($before.profile | ConvertTo-Json -Compress -Depth 12) @($after.profile | ConvertTo-Json -Compress -Depth 12))
$result=[ordered]@{nativeExit=$exitCode;hkcuDiff=$hkcuDiff;profileDiff=$profileDiff;manifestErrors=$after.errors;status='FAIL';stagingReview='REQUIRED: compare after.staging to embedded resources and recorded test EXE; no unlisted files permitted'}
# Native success alone is not acceptance: staging delta must also be independently reconciled.
if($exitCode -eq 0 -and $hkcuDiff.Count -eq 0 -and $profileDiff.Count -eq 0 -and $after.errors.Count -eq 0){$result.status='NARROW_PASS_PENDING_STAGING_REVIEW'}
$result | ConvertTo-Json -Depth 14 | Set-Content -LiteralPath (Join-Path $EvidenceRoot 'result.json') -Encoding UTF8
$result | ConvertTo-Json -Depth 4
if($result.status -eq 'FAIL'){exit 1}
exit 2 # Deliberate: no automatic full-gate admission without final manifest review/receipt.
