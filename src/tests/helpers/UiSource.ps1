# Explicit decomposition of the former MainForm.cs. Existing specialized Browser/Assisted/Service
# partials remain separately inspected by their original callers; stand files are never source inputs.
function Get-MainFormCompositionSource([string]$SourceRoot) {
 $names=@('MainForm.cs','MainForm.Main.cs','MainForm.Settings.cs','MainForm.Logs.cs','MainForm.Info.cs',
  'MainForm.Lifetime.cs','MainForm.Benchmark.cs','MainForm.State.cs','MainForm.Health.cs','MainForm.Session.cs','MainForm.Patch.cs')
 ($names | ForEach-Object { Join-Path $SourceRoot $_ } | Where-Object { Test-Path -LiteralPath $_ } | ForEach-Object {Get-Content -LiteralPath $_ -Raw -Encoding UTF8}) -join "`n"
}

# Explicit component order keeps AppSettings and all live widget bodies in the former UiKit scope.
# Navigation stays last: existing NavBar source predicates intentionally inspect its final class region.
function Get-UiKitCompositionSource([string]$SourceRoot) {
 $names=@('AppSettings.cs','UiKit.cs','UiKit.Branding.cs','UiKit.Actions.cs','UiKit.ServicePicker.cs',
  'UiKit.Telemetry.cs','UiKit.ProfileSelect.cs','UiKit.Benchmark.cs','UiKit.Navigation.cs')
 ($names | ForEach-Object {Get-Content -LiteralPath (Join-Path $SourceRoot $_) -Raw -Encoding UTF8}) -join "`n"
}

# The product's UI members use two-space declarations/closing braces. Extract the named declaration,
# never a retired test accessor/comment delimiter. Missing, ambiguous or unsupported shapes fail closed.
function Get-CSharpUiMethodSource([string]$Text,[string]$Name) {
 if($Name -notmatch '^[A-Za-z_][A-Za-z0-9_]*$'){throw 'INVALID_UI_METHOD_NAME'}
 $pattern='(?m)^  (?:(?:internal|public|private|protected|static|async|sealed|override|virtual|partial|new|unsafe)[ \t]+)*[A-Za-z_][A-Za-z0-9_.<>?,\[\]]*[ \t]+'+[regex]::Escape($Name)+'[ \t]*\([^\r\n]*\)[ \t]*(?<tail>=>[^\r\n]*;|\{[^\r\n]*)\r?$'
 $matches=[regex]::Matches($Text,$pattern)
 if($matches.Count -ne 1){throw "UI_METHOD_NOT_UNIQUE: $Name ($($matches.Count))"}
 $declaration=$matches[0];$tail=$declaration.Groups['tail'].Value.TrimEnd()
 if($tail.StartsWith('=>') -or $tail.EndsWith('}')){return $declaration.Value}
 $after=$declaration.Index+$declaration.Length
 $close=[regex]::Match($Text.Substring($after),'(?m)^  \}\r?$')
 if(-not $close.Success){throw "UI_METHOD_CLOSE_MISSING: $Name"}
 return $Text.Substring($declaration.Index,$after+$close.Index+$close.Length-$declaration.Index)
}
function Get-MainFormHealthSource([string]$Text) {
 $names=@('InitHealth','StopHealth','InvalidateNetworkEvidence','NetworkEvidenceChanged','OnNetworkChanged',
  'NetworkMaybeChanged','OnPowerChanged','NetworkRevisionForEvidence','BenchmarkContext','HealthContext',
  'HealthTick','FailoverOfferAsync','ApplyHealth')
 ($names|ForEach-Object {Get-CSharpUiMethodSource $Text $_}) -join "`n"
}
