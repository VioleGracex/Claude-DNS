param([Parameter(Mandatory=$true)][string]$ScratchPath,[string]$AppPath='')
# S2 (v1.2.0): the engine asks the program that started it for its read-only network work (preflight,
# Windows resolver answers, route context) instead of starting a second copy of the exe. The acceptance of
# S2 is a property of the shipped script ("no reverse shell-out") plus the request/answer contract of that
# channel, and neither is visible in a build. Everything here runs in-process against a stub transport: no
# exe, no socket, no Windows cmdlet, no journal.
$ErrorActionPreference='Stop'
if(!$AppPath){$AppPath=Join-Path $PSScriptRoot '..\app'};$AppPath=(Resolve-Path $AppPath).Path
$engineFile=Join-Path $AppPath 'Engine.ps1'
$engineText=Get-Content -LiteralPath $engineFile -Raw -Encoding UTF8
# The engine's own network functions, before the shared mock boundary of Engine.Tests.ps1 replaces them.
. $engineFile -LibraryOnly
$script:RealGetNetwork=${function:Get-Network}
$script:RealGetSystemAnswers=${function:Get-SystemAnswers}
$script:RealGetRouteContext=${function:Get-RouteContext}
$harness=Get-Content -LiteralPath (Join-Path $AppPath 'Engine.Tests.ps1') -Raw -Encoding UTF8
$boundary=[regex]::Match($harness,'(?m)^Reset-Mocks\r?$');if(!$boundary.Success){throw 'Engine.Tests.ps1 mock boundary missing'}
$script:S2AppPath=$AppPath
. ([scriptblock]::Create($harness.Substring(0,$boundary.Index).Replace('$PSScriptRoot','$script:S2AppPath'))) -ScratchPath $ScratchPath

$script:Requests=New-Object 'System.Collections.Generic.List[string]'
$script:Servers=@('192.0.2.10');$script:Template='https://example.invalid/dns-query'
$script:Targets=@('one.example.test','two.example.test')
$script:EngineService=$false;$script:EngineServiceTransport=$null

# ==============================================================================
# R01: the shipped engine has no path back into the exe
# ==============================================================================
foreach($needle in @('& $script:Exe',"'--network'","'--system-dns'","'--system-dns-batch'","'--route-context'")){
 Check (-not $engineText.Contains($needle)) ('engine: the script holds no reverse call (' + $needle + ')')
}
foreach($needle in @('Start-Process','ProcessStartInfo','Diagnostics.Process','Invoke-Expression')){
 Check (-not $engineText.Contains($needle)) ('engine: no other process launch primitive (' + $needle + ')')
}
# The three functions that used to call the exe answer through the channel and nothing else.
foreach($fn in @('Get-Network','Get-SystemAnswers','Get-RouteContext')){
 $body=[regex]::Match($engineText,'(?ms)^function '+[regex]::Escape($fn)+'\b.*?^\}').Value
 Check ($body.Length -gt 0 -and $body -match 'Invoke-EngineService') ('engine: ' + $fn + ' is answered by the engine service')
}

# ==============================================================================
# R02: without the channel the engine refuses instead of starting something
# ==============================================================================
$script:ServiceCalls=0
$script:EngineServiceTransport={param($Line)$script:ServiceCalls++;return ''}
Reject {& $script:RealGetNetwork} 'NETWORK_PROBE_FAILED' 'engine: without the service the preflight refuses'
Check ($script:ServiceCalls -eq 0) 'engine: the refusal happens before any request is sent'

# ==============================================================================
# R03: a well-formed request, and the program's answer is the engine's answer
# ==============================================================================
$script:EngineService=$true
$script:EngineServiceTransport={param($Line)
 $script:Requests.Add($Line)
 $req=$Line | ConvertFrom-Json
 $reply=[ordered]@{Id=$req.Id;Ok=$true;Svc=1}
 if($req.Op -eq 'network'){
  $reply['Result']=[ordered]@{Candidates=@(foreach($s in @($req.Servers)){[ordered]@{Server=$s;DohValidated=$true}})}
 }elseif($req.Op -eq 'system-batch'){
  $rows=@(for($i=0;$i -lt @($req.Hosts).Count;$i++){foreach($t in @($req.Types)){[ordered]@{Host=@($req.Hosts)[$i];Type=$t;Code='DNS_OK';Addresses=@('192.0.2.'+($i+1))}}})
  $reply['Result']=@($rows)
 }elseif($req.Op -eq 'system'){
  $reply['Result']=[ordered]@{Host=$req.Host;Type=$req.Type;Code='DNS_OK';Addresses=@('192.0.2.99')}
 }elseif($req.Op -eq 'route'){
  $reply['Result']=[ordered]@{RouteContext=('C'*64)}
 }else{$reply['Ok']=$false;$reply['Error']='unknown operation'}
 return ($reply | ConvertTo-Json -Depth 8 -Compress)
}
$script:Requests.Clear()
$net=& $script:RealGetNetwork
$request=@($script:Requests)[0] | ConvertFrom-Json
Check (@($net.Candidates).Count -eq 1 -and @($net.Candidates)[0].Server -eq '192.0.2.10') 'engine: the preflight result is the answer of the program'
Check ($request.Svc -eq 1 -and $request.Op -eq 'network' -and $request.Id -eq 1 -and (@($request.Servers) -contains '192.0.2.10') -and $request.Template -eq $script:Template) 'engine: the request names the operation, its id, the servers and the template'
Check (@($request.Flags | Where-Object {$_}).Count -eq 0) 'engine: a core-only scope asks for the core group without flags'

# ==============================================================================
# R04: one batch per check, each answer used once, a refused batch still asks singly
# ==============================================================================
$script:Requests.Clear();Reset-SystemAnswers
$a1=@(& $script:RealGetSystemAnswers 'one.example.test');$a2=@(& $script:RealGetSystemAnswers 'two.example.test')
$ops=@(foreach($line in @($script:Requests)){($line | ConvertFrom-Json).Op})
Check ($ops.Count -eq 1 -and $ops[0] -eq 'system-batch') 'engine: every host of one check is answered by one batch request'
Check ($a1.Count -eq 1 -and $a2.Count -eq 1 -and $a1[0] -eq '192.0.2.1' -and $a2[0] -eq '192.0.2.2') 'engine: each host keeps its own answer from the batch'
$script:Requests.Clear()
$again=@(& $script:RealGetSystemAnswers 'one.example.test')
Check (@($script:Requests).Count -eq 1 -and $again[0] -eq '192.0.2.1') 'engine: an answer is used once; a later re-check asks again'
$script:EngineServiceTransport={param($Line)
 $script:Requests.Add($Line)
 $req=$Line | ConvertFrom-Json
 if($req.Op -eq 'system-batch'){return ('{"Svc":1,"Id":'+$req.Id+',"Ok":false,"Error":"refused"}')}
 return ('{"Svc":1,"Id":'+$req.Id+',"Ok":true,"Result":{"Host":"'+$req.Host+'","Type":1,"Code":"DNS_OK","Addresses":["192.0.2.99"]}}')
}
$script:Requests.Clear();Reset-SystemAnswers
$fallback=@(& $script:RealGetSystemAnswers 'one.example.test')
$ops=@(foreach($line in @($script:Requests)){($line | ConvertFrom-Json).Op})
Check ($ops.Count -eq 2 -and $ops[0] -eq 'system-batch' -and $ops[1] -eq 'system' -and $fallback[0] -eq '192.0.2.99') 'engine: a refused batch falls back to the single question (nothing is lost, only speed)'

# ==============================================================================
# R05: the route answer is exactly a canonical hash, anything else is unknown
# ==============================================================================
$script:EngineServiceTransport={param($Line)
 $script:Requests.Add($Line)
 $req=$Line | ConvertFrom-Json
 return ('{"Svc":1,"Id":'+$req.Id+',"Ok":true,"Result":{"RouteContext":"'+('C'*64)+'"}}')
}
$script:Requests.Clear()
$route=& $script:RealGetRouteContext
$routeRequest=@($script:Requests)[0] | ConvertFrom-Json
Check ($route -eq ('C'*64) -and $routeRequest.Op -eq 'route' -and (@($routeRequest.Servers) -contains '192.0.2.10')) 'engine: the route answer is the program projection for the addresses the engine will register'
$script:EngineServiceTransport={param($Line)
 $req=$Line | ConvertFrom-Json
 return ('{"Svc":1,"Id":'+$req.Id+',"Ok":true,"Result":{"RouteContext":"not-a-hash"}}')
}
Check ($null -eq (& $script:RealGetRouteContext)) 'engine: a non-canonical route answer stays unknown, never a pass'
$script:EngineServiceTransport={param($Line)
 $req=$Line | ConvertFrom-Json
 return ('{"Svc":1,"Id":'+$req.Id+',"Ok":false,"Error":"unreadable"}')
}
Check ($null -eq (& $script:RealGetRouteContext)) 'engine: a refused route answer stays unknown'

# ==============================================================================
# R06: a wrong id, an unreadable answer and a closed channel are refusals
# ==============================================================================
$script:EngineServiceTransport={param($Line)
 $req=$Line | ConvertFrom-Json
 return ('{"Svc":1,"Id":'+(1+[int]$req.Id)+',"Ok":true,"Result":{"Candidates":[]}}')
}
Reject {& $script:RealGetNetwork} 'NETWORK_PROBE_FAILED' 'engine: an answer for another request id is refused'
$script:EngineServiceTransport={param($Line)return 'not json'}
Reject {& $script:RealGetNetwork} 'NETWORK_PROBE_FAILED' 'engine: an unreadable answer is refused'
$script:EngineServiceTransport={param($Line)return ''}
Reject {& $script:RealGetNetwork} 'NETWORK_PROBE_FAILED' 'engine: a closed channel is refused'

# ==============================================================================
# R07: a profile without addresses refuses before the channel
# ==============================================================================
$script:Requests.Clear()
$savedServers=$script:Servers;$script:Servers=@()
try{Reject {& $script:RealGetNetwork} 'NO_ADDRESSES_FOR_PROFILE' 'engine: a profile without addresses refuses before the channel'}
finally{$script:Servers=$savedServers}
Check (@($script:Requests).Count -eq 0) 'engine: that refusal sends no request'

$script:EngineServiceTransport=$null;$script:EngineService=$false
Write-Output ('ENGINE_S2_PASS '+$script:Tests)
