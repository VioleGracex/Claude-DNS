<#
 Read-only verification harness for AI DNS (Claude-DNS repo).

 NEVER closes, restarts, focuses or clicks the user's running AI DNS. It never starts the AI DNS
 window (a window launch kills every other AiDns* process: Program.cs single-instance block).
 Only allow-listed read-only CLI commands are run; mutating flags are refused.

 Usage (from the repo root, Windows PowerShell 5.1 or pwsh):
   powershell -NoProfile -ExecutionPolicy Bypass -File .claude\skills\verify-aidns\aidns-verify.ps1 <command> [options]

 Commands:
   doctor              Is this machine worth driving? exe/version, running instances, engine status, firewall, log.
   status              CLI --status (engine read-only status) -> status.json + summary.
   firewall            'Claude DNS' firewall group rules (KillSwitch / LeakShield) -> firewall.txt.
   settings            Guard-related settings only (no secrets) -> settings-guard.json.
   log [-Pattern re] [-Tail n]   Today's AI DNS log filtered -> log-<name>.txt.
   diag                CLI --doctor -> doctor.json.
   profiles            CLI --profiles-list -> profiles.json.
   shot                Read-only capture of the user's live AI DNS window (PrintWindow) -> window.png.
   journey <name>      Run a feature journey: bridge-status | claude-guard | location-guard | doctor | profiles | claude-block.
   all                 doctor + every journey.

 Options:
   -Exe <path>   CLI exe to use (default: newest src\.work\build\AiDns-v*.exe, else the running instance's exe).
   -Out <dir>    Evidence folder (default: .work\verify\<yyyyMMdd-HHmmss>). Survives cleanup.
#>
param(
 [Parameter(Position=0)][string]$Command='doctor',
 [Parameter(Position=1)][string]$Name='',
 [string]$Exe='',
 [string]$Out='',
 [string]$Pattern='Location guard|Claude guard|Защита|killswitch|Kill-Switch|ERROR',
 [int]$Tail=60
)
$ErrorActionPreference='Stop'
$Repo=(Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path
$Data=Join-Path $env:LOCALAPPDATA 'ClaudeDnsBridge'
$ReadOnlyArgs=@('--version','--status','--doctor','--profiles-list','--codes-list','--verify-scripts','--preflight')
if(!$Out){$Out=Join-Path $Repo ('.work\verify\'+(Get-Date -Format 'yyyyMMdd-HHmmss'))}
New-Item -ItemType Directory -Force -Path $Out | Out-Null
$Result=[ordered]@{Command=$Command;Name=$Name;Evidence=$Out;Checks=@()}

function Note([string]$check,[bool]$ok,[string]$detail){
 $Result.Checks+=[pscustomobject]@{Check=$check;Ok=$ok;Detail=$detail}
 $mark=if($ok){'PASS'}else{'FAIL'}
 Write-Host ("{0} {1}: {2}" -f $mark,$check,$detail)
}
function Get-UserInstances {
 @(Get-Process -ErrorAction SilentlyContinue | Where-Object {$_.ProcessName -eq 'AiDns' -or $_.ProcessName -like 'AiDns-v*'} |
   ForEach-Object {[pscustomobject]@{Id=$_.Id;Name=$_.ProcessName;Path=$(try{$_.Path}catch{''});Start=$(try{$_.StartTime}catch{$null});Window=[int64]$_.MainWindowHandle}})
}
$Protected=@(Get-UserInstances)
function Assert-UserInstancesAlive {
 foreach($p in $Protected){
  $now=Get-Process -Id $p.Id -ErrorAction SilentlyContinue
  $same=$now -and ($(try{$now.StartTime}catch{$null}) -eq $p.Start)
  Note 'user-instance-untouched' ([bool]$same) ("{0} PID {1} {2}" -f $p.Name,$p.Id,$(if($same){'still running'}else{'GONE — investigate before anything else'}))
 }
}
function Resolve-Exe {
 if($Exe){return (Resolve-Path $Exe).Path}
 $built=Get-ChildItem (Join-Path $Repo 'src\.work\build') -Filter 'AiDns-v*.exe' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
 if($built){return $built.FullName}
 $run=$Protected | Where-Object {$_.Path} | Select-Object -First 1
 if($run){return $run.Path}
 throw 'No AiDns exe: build one with src\app\Build.ps1 or pass -Exe.'
}
# Runs an allow-listed read-only CLI command with a timeout; kills only the PID it started.
# --status/--diagnose overwrite last-operation.json, so the user's copy is restored afterwards.
function Invoke-Cli([string]$arg,[int]$timeoutSec=150){
 if($ReadOnlyArgs -notcontains $arg){throw "Refused: $arg is not an allow-listed read-only command"}
 $exe=Resolve-Exe
 $receipt=Join-Path $Data 'last-operation.json';$backup=$null
 if(Test-Path -LiteralPath $receipt){$backup=[IO.File]::ReadAllBytes($receipt)}
 $psi=New-Object Diagnostics.ProcessStartInfo $exe,$arg
 $psi.UseShellExecute=$false;$psi.RedirectStandardOutput=$true;$psi.RedirectStandardError=$true;$psi.CreateNoWindow=$true
 $psi.StandardOutputEncoding=[Text.Encoding]::UTF8
 $p=[Diagnostics.Process]::Start($psi)
 $outTask=$p.StandardOutput.ReadToEndAsync();$errTask=$p.StandardError.ReadToEndAsync()
 $timedOut=-not $p.WaitForExit($timeoutSec*1000)
 if($timedOut){try{$p.Kill()}catch{}}
 $p.WaitForExit()
 try{
  if($null -ne $backup){[IO.File]::WriteAllBytes($receipt,$backup)}elseif(Test-Path -LiteralPath $receipt){Remove-Item -LiteralPath $receipt -Force}
 }catch{}
 [pscustomobject]@{Exe=$exe;Arg=$arg;Code=$(if($timedOut){-1}else{$p.ExitCode});TimedOut=$timedOut;Out=$outTask.Result;Err=$errTask.Result}
}
function Save([string]$file,[string]$text){$path=Join-Path $Out $file;[IO.File]::WriteAllText($path,$text,(New-Object Text.UTF8Encoding $false));return $path}

function Do-Status {
 $r=Invoke-Cli '--status'
 $f=Save 'status.json' $r.Out
 $s=$null;try{$s=$r.Out|ConvertFrom-Json}catch{}
 Note 'cli-status' ($r.Code -eq 0 -and $s -ne $null) ("exit={0} -> {1}" -f $r.Code,$f)
 if($s){Note 'bridge-state' $true ("State='{0}' Active={1} Profile='{2}' KillSwitchActive={3} LeakShieldActive={4}" -f $s.State,$s.Active,$s.ProfileName,$s.KillSwitchActive,$s.LeakShieldActive)}
 return $s
}
function Do-Firewall {
 $rules=@(Get-NetFirewallRule -Group 'Claude DNS' -ErrorAction SilentlyContinue | Select-Object Name,DisplayName,Enabled,Action)
 $f=Save 'firewall.txt' (($rules | Format-Table -AutoSize | Out-String -Width 300))
 $ks=@($rules | Where-Object {$_.Name -like 'CLAUDEDNS-KillSwitch-*'}).Count
 $ls=@($rules | Where-Object {$_.Name -like 'CLAUDEDNS-LeakShield-*'}).Count
 Note 'firewall-rules' $true ("KillSwitch={0} LeakShield={1} total={2} -> {3}" -f $ks,$ls,$rules.Count,$f)
 return [pscustomobject]@{KillSwitch=$ks;LeakShield=$ls;Rules=$rules}
}
function Do-Settings {
 $p=Join-Path $Data 'settings.json'
 if(!(Test-Path -LiteralPath $p)){Note 'settings' $false "missing $p";return $null}
 $s=[IO.File]::ReadAllText($p)|ConvertFrom-Json
 $g=[ordered]@{GuardClaude=$s.GuardClaude;GuardLocation=$s.GuardLocation;BlockedCountries=$s.BlockedCountries;Profile=$s.Profile;Language=$s.Language;UiLanguage=$s.UiLanguage}
 $f=Save 'settings-guard.json' ($g|ConvertTo-Json)
 Note 'settings' $true ("GuardClaude={0} GuardLocation={1} Blocked={2} -> {3}" -f $g.GuardClaude,$g.GuardLocation,@($g.BlockedCountries).Count,$f)
 return [pscustomobject]$g
}
function Do-Log([string]$pattern,[string]$label='log'){
 $log=Join-Path $Data ('logs\aidns-'+(Get-Date -Format 'yyyy-MM-dd')+'.log')
 if(!(Test-Path -LiteralPath $log)){Note $label $false "no log today: $log";return @()}
 $lines=@(Select-String -LiteralPath $log -Pattern $pattern -Encoding UTF8 | Select-Object -Last $Tail | ForEach-Object {$_.Line})
 $f=Save ("$label.txt") ($lines -join "`r`n")
 Note $label $true ("{0} matching lines -> {1}" -f $lines.Count,$f)
 return $lines
}
function Do-Shot {
 Add-Type -AssemblyName System.Drawing
 if(-not ('AidnsShot' -as [type])){
  Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;using System.Drawing;using System.Runtime.InteropServices;
public static class AidnsShot{
 [StructLayout(LayoutKind.Sequential)] public struct RECT{public int L,T,R,B;}
 [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h,out RECT r);
 [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h,IntPtr hdc,uint f);
 [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
 public static bool Capture(IntPtr h,string path){
  RECT r;if(!GetWindowRect(h,out r))return false;int w=r.R-r.L,ht=r.B-r.T;if(w<=0||ht<=0)return false;
  using(var b=new Bitmap(w,ht)){using(var g=Graphics.FromImage(b)){var dc=g.GetHdc();bool ok=PrintWindow(h,dc,2);g.ReleaseHdc(dc);if(!ok)return false;}b.Save(path,System.Drawing.Imaging.ImageFormat.Png);}
  return true;
 }
}
'@
 }
 $inst=$Protected | Where-Object {$_.Window -ne 0} | Select-Object -First 1
 if(!$inst){Note 'live-window' $false 'AI DNS window is hidden in the tray (or not running). Do NOT open it; ask the user to show it, then rerun shot.';return $null}
 $h=[IntPtr]$inst.Window
 if(-not [AidnsShot]::IsWindowVisible($h)){Note 'live-window' $false 'window handle exists but is not visible (tray). Ask the user to show it.';return $null}
 $f=Join-Path $Out 'window.png'
 $ok=[AidnsShot]::Capture($h,$f)
 Note 'live-window' $ok ("PrintWindow of PID {0} -> {1}" -f $inst.Id,$f)
 return $f
}
function Do-Doctor {
 Note 'repo' (Test-Path (Join-Path $Repo 'src\app\ClaudeDns.csproj')) $Repo
 $exe=Resolve-Exe
 $v=Invoke-Cli '--version' 30
 $proj=([xml](Get-Content (Join-Path $Repo 'src\app\ClaudeDns.csproj'))).Project.PropertyGroup.Version | Where-Object {$_} | Select-Object -First 1
 Note 'cli-exe' ($v.Code -eq 0) ("{0} reports {1} (source version {2})" -f $exe,$v.Out.Trim(),$proj)
 if($Protected.Count -eq 0){Note 'user-instance' $true 'no AI DNS running (status still works; shot/log-of-live-session will not)'}
 foreach($p in $Protected){Note 'user-instance' $true ("{0} PID {1} {2} window={3} (protected: never closed or clicked)" -f $p.Name,$p.Id,$p.Path,$(if($p.Window -ne 0){'visible-handle'}else{'hidden/tray'}))}
 $s=Do-Status
 $fw=Do-Firewall
 [void](Do-Settings)
 [void](Do-Log 'session start|Location guard|Claude guard' 'log-doctor')
 if($s){
  $guardOk=($s.KillSwitchActive -eq ($fw.KillSwitch -gt 0))
  Note 'status-matches-firewall' $guardOk ("engine KillSwitchActive={0}, firewall KillSwitch rules={1}" -f $s.KillSwitchActive,$fw.KillSwitch)
 }
}

function Journey([string]$j){
 switch($j){
  'bridge-status' {
   $s=Do-Status
   if($s){Note 'journey:bridge-status' ([bool]$s.State -and $s.Active -is [bool] -and ([bool]$s.Active -eq ($s.State -in @('DNS active','Partial active')))) ("State='{0}' Active={1} Code='{2}' Resolver='{3}'" -f $s.State,$s.Active,$s.Code,$s.Resolver)}
  }
  'claude-guard' {
   $set=Do-Settings;$s=Do-Status;$fw=Do-Firewall
   [void](Do-Log 'Claude guard|Защита Claude|killswitch' 'log-claude-guard')
   if($set -and $s){
    $bridgeOn=[bool]$s.Active
    if(-not $set.GuardClaude){Note 'journey:claude-guard' $true 'guard is OFF in settings: no blocking expected'}
    else{
     # Direct traffic closed (both address families), or closed except through a VPN, or Claude's programs locked.
     $on=@($fw.Rules | Where-Object {[string]$_.Enabled -eq 'True'} | ForEach-Object {$_.Name})
     $full=($on -contains 'CLAUDEDNS-LeakShield-DirectIPv4') -and ($on -contains 'CLAUDEDNS-LeakShield-DirectIPv6')
     $vpn=@($on -like 'CLAUDEDNS-LeakShield-Vpn4-*').Count -gt 0 -and @($on -like 'CLAUDEDNS-LeakShield-Vpn6-*').Count -gt 0
     $locked=@($on -like 'CLAUDEDNS-KillSwitch-*').Count -gt 0
     if($bridgeOn){Note 'journey:claude-guard' $full ("bridge active: direct traffic must be closed (closed={0}, Claude locked={1})" -f $full,$locked)}
     else{Note 'journey:claude-guard' ($full -or $vpn -or $locked) ("bridge off: closed={0}, only through VPN={1}, Claude locked={2}. None of them is right only when this PC's own address is in an allowed country" -f $full,$vpn,$locked)}
    }
   }
  }
  'location-guard' {
   $set=Do-Settings;$s=Do-Status
   $lines=@(Do-Log 'Location guard|Защита местоположения' 'log-location-guard')
   if(-not $set.GuardLocation){Note 'journey:location-guard' $true 'location guard OFF in settings'}
   else{
    $last=$lines | Select-Object -Last 1
    Note 'journey:location-guard' ([bool]$last) ("latest verdict line: {0}" -f $(if($last){$last}else{'none today — the running instance has not logged a verdict'}))
   }
  }
  'doctor' {
   $r=Invoke-Cli '--doctor'
   $f=Save 'doctor.json' $r.Out
   $d=$null;try{$d=$r.Out|ConvertFrom-Json}catch{}
   Note 'journey:doctor' ($d -ne $null) ("exit={0} readiness={1} verdict='{2}' -> {3}" -f $r.Code,$d.Readiness.State,$d.Verdict,$f)
  }
  'profiles' {
   $r=Invoke-Cli '--profiles-list' 60
   $f=Save 'profiles.json' $r.Out
   $p=$null;try{$p=$r.Out|ConvertFrom-Json}catch{}
   Note 'journey:profiles' ($p -ne $null -and @($p.Profiles).Count -gt 0) ("{0} profiles, {1} targets, catalog v{2} -> {3}" -f @($p.Profiles).Count,@($p.Targets).Count,$p.Version,$f)
  }
  'claude-block' {
   # Offline: nothing is sent to Anthropic, no rule on this PC changes.
   $o=& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $Repo 'src\tests\Test-ClaudeBlock.ps1') -OutputDirectory $Out;$code=$LASTEXITCODE
   $f=Save 'claude-block.txt' ($o -join "`r`n");$o | ForEach-Object {Write-Host "  $_"}
   Note 'journey:claude-block' ($code -eq 0 -and ($o -contains 'CLAUDE_BLOCK_GATE PASS')) ("exit={0} -> {1}, block-engine.txt, block-matrix.txt" -f $code,$f)
  }
  default {throw "Unknown journey '$j' (bridge-status | claude-guard | location-guard | doctor | profiles | claude-block)"}
 }
}

try{
 switch($Command){
  'doctor'   {Do-Doctor}
  'status'   {[void](Do-Status)}
  'firewall' {[void](Do-Firewall)}
  'settings' {[void](Do-Settings)}
  'log'      {[void](Do-Log $Pattern 'log')}
  'diag'     {Journey 'doctor'}
  'profiles' {Journey 'profiles'}
  'shot'     {[void](Do-Shot)}
  'journey'  {Journey $Name}
  'all'      {Do-Doctor;foreach($j in 'claude-block','bridge-status','claude-guard','location-guard','doctor','profiles'){Journey $j};[void](Do-Shot)}
  default    {throw "Unknown command '$Command'"}
 }
}finally{
 Assert-UserInstancesAlive
 $sum=Join-Path $Out ('summary-'+$Command+$(if($Name){'-'+$Name}else{''})+'.json')
 [IO.File]::WriteAllText($sum,($Result|ConvertTo-Json -Depth 5),(New-Object Text.UTF8Encoding $false))
 Write-Host ("Evidence: {0}" -f $Out)
 if(@($Result.Checks | Where-Object {-not $_.Ok}).Count -gt 0){$global:LASTEXITCODE=1;exit 1}
}
