[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$AndroidBundleRoot,
    [Parameter(Mandatory)][string]$SourceBundleName,
    [Parameter(Mandatory)][string]$AssetKey,
    [string]$FixtureRoot = "$(Split-Path -Parent $PSScriptRoot)\Builds\Validation\NovaABHttpUpdateFixture",
    [string]$Version = ("nova_http_update_" + (Get-Date).ToUniversalTime().ToString('yyyyMMdd_HHmmss'))
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if ($SourceBundleName -notmatch '^[a-zA-Z0-9_.-]+(/[a-zA-Z0-9_.-]+)*'validation/http-update.bundle'
$sourceBundle = Join-Path $AndroidBundleRoot ($sourceBundleName.Replace('/', [IO.Path]::DirectorySeparatorChar))
$sourceManifestPath = Join-Path $AndroidBundleRoot 'bundle-manifest.json'
$sourceManifest = Get-Content -LiteralPath $sourceManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$sourceEntry = @($sourceManifest.bundles | Where-Object { $_.name -ceq $sourceBundleName })
if ($sourceEntry.Count -ne 1) { throw "Expected one source manifest entry for $sourceBundleName" }
if ($sourceEntry[0].assets -cnotcontains $AssetKey -or @($sourceEntry[0].deps).Count -gt 0) { throw 'Choose an asset from a bundle with no dependencies.' }
if (!(Test-Path -LiteralPath $sourceBundle -PathType Leaf)) { throw "Android source Bundle missing: $sourceBundle" }

$bundleDestination = Join-Path $FixtureRoot ($remoteBundleName.Replace('/', [IO.Path]::DirectorySeparatorChar))
$bundleParent = Split-Path -Parent $bundleDestination
New-Item -ItemType Directory -Path $bundleParent -Force | Out-Null
Copy-Item -LiteralPath $sourceBundle -Destination $bundleDestination -Force
$bundleInfo = Get-Item -LiteralPath $bundleDestination
$sha256 = (Get-FileHash -LiteralPath $bundleDestination -Algorithm SHA256).Hash.ToLowerInvariant()
if ($bundleInfo.Length -ne [long]$sourceEntry[0].size) { throw 'Copied Bundle size differs from its Android manifest.' }

$manifest = [ordered]@{
    schemaVersion = 1
    version = $Version
    platform = 'Android'
    generatedAt = (Get-Date).ToUniversalTime().ToString('o')
    minClientVersion = ''
    bundles = @(
        [ordered]@{
            name = $remoteBundleName
            hash = [string]$sourceEntry[0].hash
            size = [long]$bundleInfo.Length
            crc = [uint32]$sourceEntry[0].crc
            sha256 = $sha256
            deps = @()
            assets = @($assetKey)
            inFirstBundle = $false
        }
    )
}
$manifestPath = Join-Path $FixtureRoot 'bundle-manifest.json'
$manifestJson = $manifest | ConvertTo-Json -Depth 8
[IO.File]::WriteAllText($manifestPath, $manifestJson + [Environment]::NewLine, [Text.UTF8Encoding]::new($false))

$verification = [ordered]@{
    root = (Resolve-Path -LiteralPath $FixtureRoot).Path
    manifest = $manifestPath
    version = $Version
    bundle = $bundleDestination
    bundleName = $remoteBundleName
    bytes = $bundleInfo.Length
    crc32 = [uint32]$sourceEntry[0].crc
    sha256 = $sha256
    sourceBundle = $sourceBundle
}
$verification | ConvertTo-Json -Depth 4
 -or $SourceBundleName -match '(^|/)[.]{1,2}(/|$)') { throw 'Expected a relative bundle name.' }
$remoteBundleName = 'validation/http-update.bundle'
$sourceBundle = Join-Path $AndroidBundleRoot ($sourceBundleName.Replace('/', [IO.Path]::DirectorySeparatorChar))
$sourceManifestPath = Join-Path $AndroidBundleRoot 'bundle-manifest.json'
$sourceManifest = Get-Content -LiteralPath $sourceManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$sourceEntry = @($sourceManifest.bundles | Where-Object { $_.name -ceq $sourceBundleName })
if ($sourceEntry.Count -ne 1) { throw "Expected one source manifest entry for $sourceBundleName" }
if (!(Test-Path -LiteralPath $sourceBundle -PathType Leaf)) { throw "Android source Bundle missing: $sourceBundle" }

$bundleDestination = Join-Path $FixtureRoot ($remoteBundleName.Replace('/', [IO.Path]::DirectorySeparatorChar))
$bundleParent = Split-Path -Parent $bundleDestination
New-Item -ItemType Directory -Path $bundleParent -Force | Out-Null
Copy-Item -LiteralPath $sourceBundle -Destination $bundleDestination -Force
$bundleInfo = Get-Item -LiteralPath $bundleDestination
$sha256 = (Get-FileHash -LiteralPath $bundleDestination -Algorithm SHA256).Hash.ToLowerInvariant()
if ($bundleInfo.Length -ne [long]$sourceEntry[0].size) { throw 'Copied Bundle size differs from its Android manifest.' }

$manifest = [ordered]@{
    schemaVersion = 1
    version = $Version
    platform = 'Android'
    generatedAt = (Get-Date).ToUniversalTime().ToString('o')
    minClientVersion = ''
    bundles = @(
        [ordered]@{
            name = $remoteBundleName
            hash = [string]$sourceEntry[0].hash
            size = [long]$bundleInfo.Length
            crc = [uint32]$sourceEntry[0].crc
            sha256 = $sha256
            deps = @()
            assets = @($assetKey)
            inFirstBundle = $false
        }
    )
}
$manifestPath = Join-Path $FixtureRoot 'bundle-manifest.json'
$manifestJson = $manifest | ConvertTo-Json -Depth 8
[IO.File]::WriteAllText($manifestPath, $manifestJson + [Environment]::NewLine, [Text.UTF8Encoding]::new($false))

$verification = [ordered]@{
    root = (Resolve-Path -LiteralPath $FixtureRoot).Path
    manifest = $manifestPath
    version = $Version
    bundle = $bundleDestination
    bundleName = $remoteBundleName
    bytes = $bundleInfo.Length
    crc32 = [uint32]$sourceEntry[0].crc
    sha256 = $sha256
    sourceBundle = $sourceBundle
}
$verification | ConvertTo-Json -Depth 4
