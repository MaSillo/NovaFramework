[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$AndroidBundleRoot,
    [Parameter(Mandatory)][string]$SourceBundleName,
    [Parameter(Mandatory)][string]$AssetKey,
    [string]$FixtureRoot = "$(Split-Path -Parent $PSScriptRoot)\Builds\Validation\NovaABHttpUpdateFixture_$((Get-Date).ToUniversalTime().ToString('yyyyMMdd_HHmmss'))",
    [string]$Version = ("nova_http_update_" + (Get-Date).ToUniversalTime().ToString('yyyyMMdd_HHmmss'))
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'NovaAbHttpFixture.Common.ps1')

$source = Get-NovaAbFixtureSource -AndroidBundleRoot $AndroidBundleRoot -SourceBundleName $SourceBundleName -AssetKey $AssetKey
$fixture = New-NovaAbFixtureRoot -FixtureRoot $FixtureRoot -SourceRoot $source.Root
$remoteBundleName = 'validation/http-update.bundle'
$manifest = New-NovaAbFixtureManifest -Source $source -Version $Version -BundleName $remoteBundleName -AssetKey $AssetKey

$bundleDestination = Join-Path $fixture ($remoteBundleName.Replace('/', [IO.Path]::DirectorySeparatorChar))
New-Item -ItemType Directory -Path (Split-Path -Parent $bundleDestination) -Force | Out-Null
Copy-Item -LiteralPath $source.BundlePath -Destination $bundleDestination
$copied = Get-Item -LiteralPath $bundleDestination
$copiedSha256 = (Get-FileHash -LiteralPath $bundleDestination -Algorithm SHA256).Hash.ToLowerInvariant()
$copiedCrc = [NovaAbHttpFixtureCrc32]::ComputeFile($bundleDestination)
if ($copied.Length -ne $source.Size -or $copiedSha256 -cne $source.Sha256 -or $copiedCrc -ne $source.Crc32) {
    throw 'Copied fixture Bundle failed size, SHA-256, or CRC32 verification.'
}

$manifestPath = Write-NovaAbFixtureManifest -FixtureRoot $fixture -Manifest $manifest
[ordered]@{
    root = $fixture
    manifest = $manifestPath
    version = $Version
    bundle = $bundleDestination
    bundleName = $remoteBundleName
    logicalName = $manifest.bundles[0].logicalName
    bytes = $copied.Length
    crc32 = $copiedCrc
    sha256 = $copiedSha256
    sourceBundle = $source.BundlePath
    asset = $AssetKey
} | ConvertTo-Json -Depth 4
