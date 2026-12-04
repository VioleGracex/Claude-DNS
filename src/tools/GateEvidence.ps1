# Pure evidence helpers. They neither admit a gate nor run a product/native operation.
function Open-GateArtifactLease {
 param([Parameter(Mandatory=$true)][string]$Path)
 $full=(Resolve-Path -LiteralPath $Path -ErrorAction Stop).Path
 $stream=[IO.File]::Open($full,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
 try {
  $sha=[Security.Cryptography.SHA256]::Create()
  try{$hash=[BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','')}finally{$sha.Dispose()}
  $stream.Position=0
  return [pscustomobject]@{Path=$full;Bytes=$stream.Length;SHA256=$hash;Stream=$stream}
 }catch{$stream.Dispose();throw}
}
function Assert-GateArtifactStable {
 param([Parameter(Mandatory=$true)]$Lease)
 if((Get-Item -LiteralPath $Lease.Path -ErrorAction Stop).Length -ne $Lease.Bytes -or
    (Get-FileHash -LiteralPath $Lease.Path -Algorithm SHA256 -ErrorAction Stop).Hash -ne $Lease.SHA256){throw 'GATE_ARTIFACT_CHANGED'}
}
function Assert-GateSourceStable {
 param([Parameter(Mandatory=$true)][string]$Before,[Parameter(Mandatory=$true)][string]$After)
 if((Get-FileHash -LiteralPath $Before -Algorithm SHA256 -ErrorAction Stop).Hash -ne
    (Get-FileHash -LiteralPath $After -Algorithm SHA256 -ErrorAction Stop).Hash){throw 'GATE_SOURCE_CHANGED'}
}
function Write-GateResult {
 param([Parameter(Mandatory=$true)][string]$Path,[Parameter(Mandatory=$true)]$Result)
 # A receipt is immutable. Never truncate an older run, even when an unexpected caller reuses its path.
 $stream=[IO.File]::Open([IO.Path]::GetFullPath($Path),[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
 try {
  $bytes=[Text.Encoding]::UTF8.GetBytes(($Result|ConvertTo-Json -Depth 8))
  $stream.Write($bytes,0,$bytes.Length);$stream.Flush($true)
 }finally{$stream.Dispose()}
}
