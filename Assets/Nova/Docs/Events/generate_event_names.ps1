[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$ProjectPath,
    [Parameter(Mandatory=$true)][string]$SourcePath,
    [string]$OutputPath = 'Assets/Nova/Docs/Events/generated_event_names.json'
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $ProjectPath).Path
$source = (Resolve-Path -LiteralPath $SourcePath).Path
$out = Join-Path $root $OutputPath
if (!(Test-Path -LiteralPath $root -PathType Container)) { throw "ProjectPath not found: $root" }
if (!(Test-Path -LiteralPath $source -PathType Leaf)) { throw "SourcePath not found: $source" }
New-Item -ItemType Directory -Path (Split-Path -Parent $out) -Force | Out-Null
$text = Get-Content -LiteralPath $source -Raw -Encoding UTF8
$items = [regex]::Matches($text, '(?m)^\s*(?:public\s+)?const\s+string\s+([A-Za-z_][A-Za-z0-9_]*)\s*=\s*"([^"]+)"') |
    ForEach-Object { [ordered]@{ name=$_.Groups[1].Value; value=$_.Groups[2].Value } } |
    Sort-Object name
$items | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $out -Encoding utf8
Write-Output "Generated $out ($($items.Count) constants)"
