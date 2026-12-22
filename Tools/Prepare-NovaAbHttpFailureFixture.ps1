[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$AndroidBundleRoot,
    [Parameter(Mandatory)][string]$SourceBundleName,
    [Parameter(Mandatory)][string]$AssetKey,
    [string]$FixtureRoot = "$(Split-Path -Parent $PSScriptRoot)\Builds\Validation\NovaABHttpFailureFixture_$((Get-Date).ToUniversalTime().ToString('yyyyMMdd_HHmmss'))",
    [string]$Version = ("nova_http_404_" + (Get-Date).ToUniversalTime().ToString('yyyyMMdd_HHmmss'))
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if (Test-Path -LiteralPath $FixtureRoot) {
    throw "Fixture output already exists. Choose a fresh FixtureRoot: $FixtureRoot"
}

if ($SourceBundleName -notmatch '^[a-zA-Z0-9_.-]+(/[a-zA-Z0-9_.-]+)*'validation/http-failure-missing.bundle'
$sourceBundlePath = Join-Path $AndroidBundleRoot ($sourceBundleName.Replace('/', [IO.Path]::DirectorySeparatorChar))
$sourceManifestPath = Join-Path $AndroidBundleRoot 'bundle-manifest.json'
if (!(Test-Path -LiteralPath $sourceManifestPath -PathType Leaf)) {
    throw "Android source manifest missing: $sourceManifestPath"
}
if (!(Test-Path -LiteralPath $sourceBundlePath -PathType Leaf)) {
    throw "Android source Bundle missing: $sourceBundlePath"
}

$sourceManifest = Get-Content -LiteralPath $sourceManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$sourceEntry = @($sourceManifest.bundles | Where-Object { $_.name -ceq $sourceBundleName })
if ($sourceEntry.Count -ne 1) { throw "Expected one source manifest entry for $sourceBundleName" }
if ($sourceEntry[0].assets -cnotcontains $AssetKey -or @($sourceEntry[0].deps).Count -gt 0) { throw 'Choose an asset from a bundle with no dependencies.' }
$sourceBundleInfo = Get-Item -LiteralPath $sourceBundlePath
if ($sourceBundleInfo.Length -ne [long]$sourceEntry[0].size) {
    throw 'Source Bundle size differs from its Android manifest.'
}
$sourceSha256 = (Get-FileHash -LiteralPath $sourceBundlePath -Algorithm SHA256).Hash.ToLowerInvariant()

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
            size = [long]$sourceEntry[0].size
            crc = [uint32]$sourceEntry[0].crc
            sha256 = $sourceSha256
            deps = @()
            assets = @($assetKey)
            inFirstBundle = $false
        }
    )
}

New-Item -ItemType Directory -Path $FixtureRoot | Out-Null
$manifestPath = Join-Path $FixtureRoot 'bundle-manifest.json'
$manifestJson = $manifest | ConvertTo-Json -Depth 8
[IO.File]::WriteAllText($manifestPath, $manifestJson + [Environment]::NewLine, [Text.UTF8Encoding]::new($false))

$missingBundlePath = Join-Path $FixtureRoot ($remoteBundleName.Replace('/', [IO.Path]::DirectorySeparatorChar))
if (Test-Path -LiteralPath $missingBundlePath) {
    throw "Failure fixture unexpectedly contains the Bundle expected to return HTTP 404: $missingBundlePath"
}

[ordered]@{
    root = (Resolve-Path -LiteralPath $FixtureRoot).Path
    manifest = $manifestPath
    version = $Version
    missingBundleName = $remoteBundleName
    expectedBundlePath = $missingBundlePath
    expectedBundleHttpStatus = 404
    expectedBundleSizeBytes = [long]$sourceEntry[0].size
    expectedBundleSha256 = $sourceSha256
} | ConvertTo-Json -Depth 4
 -or $SourceBundleName -match '(^|/)[.]{1,2}(/|$)') { throw 'Expected a relative bundle name.' }
$remoteBundleName = 'validation/http-failure-missing.bundle'
$sourceBundlePath = Join-Path $AndroidBundleRoot ($sourceBundleName.Replace('/', [IO.Path]::DirectorySeparatorChar))
$sourceManifestPath = Join-Path $AndroidBundleRoot 'bundle-manifest.json'
if (!(Test-Path -LiteralPath $sourceManifestPath -PathType Leaf)) {
    throw "Android source manifest missing: $sourceManifestPath"
}
if (!(Test-Path -LiteralPath $sourceBundlePath -PathType Leaf)) {
    throw "Android source Bundle missing: $sourceBundlePath"
}

$sourceManifest = Get-Content -LiteralPath $sourceManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$sourceEntry = @($sourceManifest.bundles | Where-Object { $_.name -ceq $sourceBundleName })
if ($sourceEntry.Count -ne 1) { throw "Expected one source manifest entry for $sourceBundleName" }
$sourceBundleInfo = Get-Item -LiteralPath $sourceBundlePath
if ($sourceBundleInfo.Length -ne [long]$sourceEntry[0].size) {
    throw 'Source Bundle size differs from its Android manifest.'
}
$sourceSha256 = (Get-FileHash -LiteralPath $sourceBundlePath -Algorithm SHA256).Hash.ToLowerInvariant()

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
            size = [long]$sourceEntry[0].size
            crc = [uint32]$sourceEntry[0].crc
            sha256 = $sourceSha256
            deps = @()
            assets = @($assetKey)
            inFirstBundle = $false
        }
    )
}

New-Item -ItemType Directory -Path $FixtureRoot | Out-Null
$manifestPath = Join-Path $FixtureRoot 'bundle-manifest.json'
$manifestJson = $manifest | ConvertTo-Json -Depth 8
[IO.File]::WriteAllText($manifestPath, $manifestJson + [Environment]::NewLine, [Text.UTF8Encoding]::new($false))

$missingBundlePath = Join-Path $FixtureRoot ($remoteBundleName.Replace('/', [IO.Path]::DirectorySeparatorChar))
if (Test-Path -LiteralPath $missingBundlePath) {
    throw "Failure fixture unexpectedly contains the Bundle expected to return HTTP 404: $missingBundlePath"
}

[ordered]@{
    root = (Resolve-Path -LiteralPath $FixtureRoot).Path
    manifest = $manifestPath
    version = $Version
    missingBundleName = $remoteBundleName
    expectedBundlePath = $missingBundlePath
    expectedBundleHttpStatus = 404
    expectedBundleSizeBytes = [long]$sourceEntry[0].size
    expectedBundleSha256 = $sourceSha256
} | ConvertTo-Json -Depth 4
