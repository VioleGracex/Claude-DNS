# Admission guard, not an OS sandbox. Use an isolated profile AND desktop/session.
function Assert-DisposableGate {
 param([string]$DisposableProfileSid,[string]$OwnerProfileSid)
 $identity=[Security.Principal.WindowsIdentity]::GetCurrent()
 if(([Security.Principal.WindowsPrincipal]::new($identity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'ELEVATED_GATE_FORBIDDEN'}
 if(-not $DisposableProfileSid -or -not $OwnerProfileSid -or $DisposableProfileSid -eq $OwnerProfileSid -or $identity.User.Value -ne $DisposableProfileSid){
  throw 'DISPOSABLE_PROFILE_REQUIRED: specify distinct disposable/owner SIDs and run in the disposable profile on its isolated desktop/session'
 }
 $null=[Security.Principal.SecurityIdentifier]::new($DisposableProfileSid)
 $null=[Security.Principal.SecurityIdentifier]::new($OwnerProfileSid)
 # A runas process on the owner's interactive desktop still shares its clipboard.
 # Require the shell in this session to belong to the disposable identity.
 $session=[Diagnostics.Process]::GetCurrentProcess().SessionId
 $shells=@(Get-CimInstance Win32_Process -Filter "Name='explorer.exe' AND SessionId=$session" -ErrorAction Stop)
 if($shells.Count -eq 0){throw 'ISOLATED_INTERACTIVE_SESSION_REQUIRED: no Explorer shell in this session'}
 foreach($shell in $shells){
  $owner=Invoke-CimMethod -InputObject $shell -MethodName GetOwnerSid -ErrorAction Stop
  if($owner.ReturnValue -ne 0 -or $owner.Sid -ne $DisposableProfileSid){throw 'OWNER_DESKTOP_FORBIDDEN: run in a separate disposable interactive session'}
 }
 if(Test-Path -LiteralPath 'HKCU:\Software\AgDnsTest'){throw 'PREEXISTING_TEST_REGISTRY: preserve HKCU\Software\AgDnsTest before verification'}
}
function Invoke-WithTestStaging {
 param([Alias('Root')][string]$TestStagingRoot,[scriptblock]$Action)
 if(-not [IO.Path]::IsPathRooted($TestStagingRoot)){throw 'TEST_ROOT_MUST_BE_ABSOLUTE'}
 $before=[Environment]::GetEnvironmentVariable('AGDNS_TEST_STAGING_ROOT','Process')
 try {
  [Environment]::SetEnvironmentVariable('AGDNS_TEST_STAGING_ROOT',$TestStagingRoot,'Process')
  & $Action
 }finally{[Environment]::SetEnvironmentVariable('AGDNS_TEST_STAGING_ROOT',$before,'Process')}
}
