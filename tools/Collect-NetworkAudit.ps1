#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ExePath,
    [Parameter(Mandatory)][ValidatePattern('^[0-9A-Fa-f]{64}$')][string]$ExpectedSha256,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(Mandatory)][ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9-]{0,39}$')][string]$Stage,
    [Parameter(Mandatory)][ValidateSet('Antigravity','IDE','CLI','GeminiDesktop','Browser')][string[]]$Services,
    [ValidateSet('not-tested','passed','failed','blocked')][string]$ApplicationResult = 'not-tested',
    [ipaddress[]]$ProviderAddress = @()
)

$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false)
$exe = Get-Item -LiteralPath $ExePath
if ($exe -isnot [IO.FileInfo] -or $exe.Extension -ine '.exe') { throw 'ExePath must be an executable file.' }
$directory = Get-Item -LiteralPath $OutputDirectory
if ($directory -isnot [IO.DirectoryInfo]) { throw 'OutputDirectory must be an existing directory.' }

function ConvertTo-Code($Value) {
    $code = ([string]$Value -split ':', 2)[0]
    if ($code -cmatch '^[A-Z0-9_]{1,64}$') { $code }
}

function Invoke-AgDns([string]$Arguments, [scriptblock]$Project) {
    $result = [ordered]@{ ExitCode = $null; Outcome = 'read-error'; Data = $null }
    $p = [Diagnostics.Process]::new()
    try {
        $p.StartInfo.FileName = $exe.FullName
        $p.StartInfo.Arguments = $Arguments
        $p.StartInfo.UseShellExecute = $false
        $p.StartInfo.CreateNoWindow = $true
        $p.StartInfo.RedirectStandardOutput = $true
        $p.StartInfo.RedirectStandardError = $true
        $p.StartInfo.StandardOutputEncoding = $utf8
        if (!$p.Start()) { return [pscustomobject]$result }
        $stdout = $p.StandardOutput.ReadToEndAsync()
        $stderr = $p.StandardError.ReadToEndAsync()
        if (!$p.WaitForExit(50000)) {
            $result.Outcome = 'timeout'
            try { $p.Kill() } catch [InvalidOperationException] { }
            return [pscustomobject]$result
        }
        $result.ExitCode = $p.ExitCode
        if (!$stdout.Wait(2000) -or !$stderr.Wait(2000)) { return [pscustomobject]$result }
        $raw = $stdout.Result
        if ([string]::IsNullOrWhiteSpace($raw)) { return [pscustomobject]$result }
        $decoded = ConvertFrom-Json -InputObject $raw
        $result.Data = & $Project $decoded
        $result.Outcome = 'collected'
    } catch {
        # Paths and arbitrary child output can contain personal data.
    } finally { $p.Dispose() }
    [pscustomobject]$result
}

function Get-Snapshot([scriptblock]$Read) {
    try {
        $rows = @(& $Read)
        $canonical = [string[]]@($rows | ForEach-Object { ConvertTo-Json -InputObject $_ -Depth 5 -Compress })
        [Array]::Sort($canonical, [StringComparer]::Ordinal)
        $algorithm = [Security.Cryptography.SHA256]::Create()
        try { $hash = [BitConverter]::ToString($algorithm.ComputeHash($utf8.GetBytes($canonical -join "`n"))).Replace('-', '') }
        finally { $algorithm.Dispose() }
        [pscustomobject]@{ Outcome = 'collected'; Count = $rows.Count; Sha256 = $hash }
    } catch { [pscustomobject]@{ Outcome = 'read-error'; Count = $null; Sha256 = $null } }
}

function Get-NativeDnsSnapshot {
    [ordered]@{
        LocalNrpt = Get-Snapshot { Get-DnsClientNrptRule -ErrorAction Stop | Select-Object Name,Namespace,NameServers,Comment,DisplayName,DirectAccessDnsServers,DirectAccessEnabled,DirectAccessProxyName,DirectAccessProxyType,DirectAccessQueryIPsecEncryption,DirectAccessQueryIPsecRequired,DnsSecEnabled,DnsSecQueryIPsecEncryption,DnsSecQueryIPsecRequired,DnsSecValidationRequired,IPsecCARestriction,NameEncoding }
        EffectiveNrpt = Get-Snapshot { Get-DnsClientNrptPolicy -Effective -ErrorAction Stop | Select-Object Namespace,NameServers }
        Doh = Get-Snapshot { Get-DnsClientDohServerAddress -ErrorAction Stop | Select-Object ServerAddress,DohTemplate,AutoUpgrade,AllowFallbackToUdp }
        InterfaceDns = Get-Snapshot { Get-DnsClientServerAddress -ErrorAction Stop | Select-Object InterfaceIndex,AddressFamily,ServerAddresses }
    }
}

function Get-ProviderRoutes {
    $number = 0
    foreach ($ip in $ProviderAddress) {
        $number++
        try {
            # Find-NetRoute emits both the chosen source address and route. Keep only the route.
            $route = Find-NetRoute -RemoteIPAddress $ip.IPAddressToString -ErrorAction Stop |
                Where-Object { $_.PSObject.Properties['DestinationPrefix'] } | Select-Object -First 1
            if (!$route) { throw 'No selected route.' }
            $class = switch -Regex ($route.InterfaceAlias) {
                'Amnezia' { 'Amnezia'; break }
                'VPN|WireGuard|Wintun|TAP|TUN|Tailscale|sing-box|sing-tun|Mihomo|Clash|Karing|Hiddify|Nekoray|Nekobox|Happ|WARP|OpenVPN|Mullvad|Proton' { 'VPN-like'; break }
                default { 'other' }
            }
            $nextHopClass = if ([string]::IsNullOrWhiteSpace($route.NextHop) -or $route.NextHop -eq '0.0.0.0' -or $route.NextHop -eq '::') { 'on-link' }
                elseif ($route.NextHop -match '^(10\.|172\.(1[6-9]|2[0-9]|3[01])\.|192\.168\.|100\.(6[4-9]|[7-9]\d|1[01]\d|12[0-7])\.|198\.1[89]\.|169\.254\.|fc|fd|fe80:)') { 'private-or-tun' }
                else { 'public' }
            [pscustomobject]@{ Pin = $number; Family = [string]$ip.AddressFamily; Outcome = 'collected'; InterfaceIndex = $route.InterfaceIndex; InterfaceHint = $class; RouteMetric = $route.RouteMetric; NextHopClass = $nextHopClass }
        } catch { [pscustomobject]@{ Pin = $number; Family = [string]$ip.AddressFamily; Outcome = 'read-error' } }
    }
}

function Get-ToolIndicators {
    $processNames = 'winws','winws2','AmneziaVPN','ag_dns','sing-box','xray','mihomo','clash','karing','hiddify','nekobox','nekoray','v2rayN','warp-svc'
    $servicePattern = '^(zapret|WinDivert(?:14)?|AmneziaVPN-service|AmneziaWGTunnel\$AmneziaVPN|AmneziaVPNSplitTunnel|AmneziaWG|CloudflareWARP|Tailscale|WireGuardTunnel.*)$'
    $proxyNames = 'HTTP_PROXY','HTTPS_PROXY','ALL_PROXY','NO_PROXY','AG_LS_PROXY','CLOUD_CODE_URL'
    try {
        $observedServices = @(Get-Service -ErrorAction Stop | Where-Object { $_.Name -match $servicePattern } | Select-Object Name,@{n='Status';e={ [string]$_.Status }})
        $serviceRead = 'collected'
    } catch { $observedServices = @(); $serviceRead = 'read-error' }
    [ordered]@{
        KnownProcesses = @(Get-Process -Name $processNames -ErrorAction SilentlyContinue | Select-Object -ExpandProperty ProcessName -Unique)
        ServiceRead = $serviceRead
        KnownServices = $observedServices
        ConfiguredEnvironmentVariables = @($proxyNames | Where-Object { ![string]::IsNullOrWhiteSpace([Environment]::GetEnvironmentVariable($_)) })
    }
}

function Get-AddressClass([string]$Addr) {
    if ([string]::IsNullOrWhiteSpace($Addr)) { return 'empty' }
    if ($Addr -match '^(127\.|::1$)') { return 'loopback' }
    if ($Addr -match '^198\.1[89]\.') { return 'fake-ip-198.18' }
    if ($Addr -match '^(10\.|172\.(1[6-9]|2[0-9]|3[01])\.|192\.168\.)') { return 'rfc1918' }
    if ($Addr -match '^100\.(6[4-9]|[7-9]\d|1[01]\d|12[0-7])\.') { return 'cgnat' }
    if ($Addr -match '^(169\.254\.|fe80:)') { return 'link-local' }
    if ($Addr -match '^(0\.0\.0\.0|::)$') { return 'unspecified' }
    return 'public'
}

function Get-DiagnosticBundleV1 {
    $allowedNs = '^\.?([a-z0-9-]+\.)*(googleapis\.com|google\.com|gstatic\.com|googleusercontent\.com|googleapis\.cn|google)$'
    $nrptSummary = try {
        @(Get-DnsClientNrptPolicy -Effective -ErrorAction Stop | ForEach-Object {
            $ns = [string]$_.Namespace
            [pscustomobject]@{
                Namespace = $(if ($ns -match $allowedNs -or $ns -eq '.') { $ns } else { '<other-domain>' })
                ServerClasses = @($_.NameServers | ForEach-Object { Get-AddressClass $_ } | Sort-Object -Unique)
            }
        })
    } catch { @() }
    $dohSummary = try {
        @(Get-DnsClientDohServerAddress -ErrorAction Stop | ForEach-Object {
            [pscustomobject]@{
                ServerClass = Get-AddressClass $_.ServerAddress
                TemplateHost = $(try { ([uri]$_.DohTemplate).Host } catch { '<invalid>' })
                AutoUpgrade = [bool]$_.AutoUpgrade
                AllowFallbackToUdp = [bool]$_.AllowFallbackToUdp
            }
        })
    } catch { @() }
    $adapters = try {
        @(Get-NetIPInterface -ErrorAction SilentlyContinue | Where-Object { $_.ConnectionState -eq 'Connected' } | ForEach-Object {
            $cls = if ($_.InterfaceAlias -match 'Amnezia') { 'Amnezia' }
                   elseif ($_.InterfaceAlias -match 'VPN|WireGuard|Wintun|TAP|TUN|Tailscale|sing-box|sing-tun|Mihomo|Clash|Karing|Hiddify|Nekoray|Nekobox|Happ|WARP|OpenVPN|Mullvad|Proton') { 'VPN-like' }
                   else { 'physical-or-other' }
            [pscustomobject]@{ InterfaceIndex = $_.InterfaceIndex; Family = [string]$_.AddressFamily; Class = $cls; Metric = $_.InterfaceMetric }
        })
    } catch { @() }
    $winHttp = try {
        $raw = & "$env:SystemRoot\System32\netsh.exe" winhttp show proxy 2>$null | Out-String
        if ($raw -match 'Direct access|Прямой доступ') { 'direct' } elseif ($raw -match 'Proxy Server') { 'configured' } else { 'unknown' }
    } catch { 'read-error' }
    $dns1014Count = try {
        @(Get-WinEvent -FilterHashtable @{ LogName = 'System'; Id = 1014; StartTime = (Get-Date).AddHours(-24) } -MaxEvents 50 -ErrorAction Stop).Count
    } catch { $null }
    [ordered]@{
        EffectiveNrptSummary = $nrptSummary
        DohSummary = $dohSummary
        ConnectedInterfaces = $adapters
        WinHttpProxy = $winHttp
        DnsEvent1014Last24h = $dns1014Count
    }
}

# Keep the bytes at this path fixed while all three child processes open it by name.
$candidate = [IO.File]::Open($exe.FullName, 'Open', 'Read', 'Read')
try {
    $sha = (Get-FileHash -InputStream $candidate -Algorithm SHA256).Hash
    if ($sha -ine $ExpectedSha256) { throw 'AGDNS executable SHA-256 does not match the expected candidate.' }
    $started = [DateTimeOffset]::UtcNow
    $flags = @{ Antigravity = '--antigravity'; IDE = '--ide'; CLI = '--cli'; GeminiDesktop = '--gemini-desktop'; Browser = '--browser' }
    $scope = '--no-core ' + (($Services | ForEach-Object { $flags[$_] } | Sort-Object -Unique) -join ' ')
    $nativeDns = Get-NativeDnsSnapshot
    $routes = @(Get-ProviderRoutes)
    $status = Invoke-AgDns "--status $scope" {
        param($json)
        [pscustomobject]@{
            Code = ConvertTo-Code $json.Code
            Active = $json.Active
            JournalPhase = $json.JournalPhase
            ConflictKind = $json.ConflictKind
            ConflictTargets = @($json.ConflictTargets | Where-Object { $_ -match '^\.?([a-z0-9-]+\.)*(googleapis\.com|google\.com|gstatic\.com|googleusercontent\.com|googleapis\.cn)$' })
            ConflictSources = @($json.Conflicts | ForEach-Object { $_.Source } | Where-Object { $_ -in @('AgUnlockerMarker','GroupPolicy') } | Sort-Object -Unique)
            Application = ConvertTo-Code $json.Application
        }
    }
    $doctor = Invoke-AgDns "--doctor $scope" {
        param($json)
        [pscustomobject]@{
            FirstFailedId = $json.FirstFailedId
            Readiness = $json.Readiness | Select-Object State,Completeness,Required,Confirmed,Missing,@{n='Reason';e={ ConvertTo-Code $_.Reason }}
            Layers = @($json.Layers | Select-Object Id,Level)
            Observations = @($json.Observations | Select-Object Id,Layer,Outcome,@{n='Reason';e={ ConvertTo-Code $_.Reason }},Critical)
        }
    }
    $port53 = Invoke-AgDns '--port53' {
        param($json)
        ,@($json | Where-Object { $_ } | ForEach-Object {
            $ip = $null
            [pscustomobject]@{
                Protocol = $_.Protocol
                Loopback = [ipaddress]::TryParse($_.Address, [ref]$ip) -and [ipaddress]::IsLoopback($ip)
                ProcessHint = if ($_.Process -match '^ag_dns(?:\.exe)?$') { 'ag_dns' } else { 'other-or-unavailable' }
            }
        })
    }
    $history = try {
        $path = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'AntigravityDnsUnlocker\operations.json'
        $entries = Get-Content -Raw -LiteralPath $path | ConvertFrom-Json
        [pscustomobject]@{ Outcome = 'collected'; Entries = @($entries | Where-Object { $_.Action -in @('enable','repair','restore','conflict-check') } | Select-Object -Last 8 Utc,Action,@{n='Code';e={ ConvertTo-Code $_.Code }},Ok) }
    } catch { [pscustomobject]@{ Outcome = 'missing-or-unreadable'; Entries = @() } }
    $windowsBuild = try {
        $version = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
        '{0}.{1}' -f [int]$version.CurrentBuild, [int]$version.UBR
    } catch { $null }
    $tools = Get-ToolIndicators
    $bundleV1 = Get-DiagnosticBundleV1

    $snapshot = [ordered]@{
        Schema = 1
        Stage = $Stage
        StartedUtc = $started.ToString('o')
        FinishedUtc = [DateTimeOffset]::UtcNow.ToString('o')
        ExeSha256 = $sha
        WindowsBuild = $windowsBuild
        Services = @($Services | Sort-Object -Unique)
        ApplicationResult = $ApplicationResult
        Cli = [ordered]@{ Status = $status; Doctor = $doctor; Port53 = $port53 }
        History = $history
        NativeDns = $nativeDns
        ProviderRoutes = $routes
        ToolIndicators = $tools
        DiagnosticsV1 = $bundleV1
    }
    $output = Join-Path $directory.FullName ('network-audit-{0}-{1}-{2}.json' -f $started.ToString('yyyyMMddTHHmmssZ'), $Stage, ([guid]::NewGuid().ToString('N').Substring(0,8)))
    $bytes = $utf8.GetBytes((ConvertTo-Json -InputObject $snapshot -Depth 12) + "`n")
    $file = [IO.File]::Open($output, 'CreateNew', 'Write', 'None')
    try { $file.Write($bytes, 0, $bytes.Length) } finally { $file.Dispose() }
    Get-Item -LiteralPath $output
} finally { $candidate.Dispose() }
