param([ValidateSet('ru','en')][string]$Language=$(if([Globalization.CultureInfo]::CurrentUICulture.TwoLetterISOLanguageName -eq 'ru'){'ru'}else{'en'}))
$English=$Language -eq 'en'
$ErrorActionPreference='Stop'
# This script elevates itself: only the system's module folder is searched, set before the first cmdlet (Add-Type would be autoloaded from the user's folders).
$env:PSModulePath=[IO.Path]::Combine([Environment]::SystemDirectory,'WindowsPowerShell\v1.0\Modules')
Add-Type -AssemblyName System.Windows.Forms
$admin=([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if(!$admin){
 try {$argsText='-NoProfile -ExecutionPolicy Bypass -File "'+$PSCommandPath+'" -Language '+$Language;$p=Start-Process -FilePath (Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell\v1.0\powershell.exe') -ArgumentList $argsText -Verb RunAs -WindowStyle Hidden -PassThru;$p.WaitForExit();exit $p.ExitCode}catch{$message=if($English){'UAC was not approved. Network settings were not changed.'}else{'UAC не подтверждён. Сетевые настройки не изменены.'};[Windows.Forms.MessageBox]::Show($message,'Restore Claude DNS') | Out-Null;exit 1}
}
try {
 . ([IO.Path]::Combine($PSScriptRoot,'Engine.ps1')) -LibraryOnly
 $Action='restore'
 $result=Invoke-Engine
 [Windows.Forms.MessageBox]::Show(($result | ConvertTo-Json -Depth 10),'Restore Claude DNS') | Out-Null
 exit 0
}catch{$title=if($English){'Restore Claude DNS — review required'}else{'Restore Claude DNS — требуется проверка'};[Windows.Forms.MessageBox]::Show($_.Exception.Message,$title) | Out-Null;exit 1}
