[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$AndroidBundleRoot,
    [Parameter(Mandatory)][string]$SourceBundleName,
    [Parameter(Mandatory)][string]$AssetKey,
    [string]$FixtureRoot = "$(Split-Path -Parent $PSScriptRoot)\Builds\Validation\NovaABHttpFailureFixture_$((Get-Date).ToUniversalTime().ToString('yyyyMMdd_HHmmss'))",
    [string]$Version = ("nova_http_404_" + (Get-Date).ToUniversalTime().ToString('yyyyMMdd_HHmmss'))
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'NovaAbHttpFixture.Common.ps1')

$source = Get-NovaAbFixtureSource -AndroidBundleRoot $AndroidBundleRoot -SourceBundleName $SourceBundleName -AssetKey $AssetKey
$fixture = New-NovaAbFixtureRoot -FixtureRoot $FixtureRoot -SourceRoot $source.Root
$remoteBundleName = 'validation/http-failure-missing.bundle'
$manifest = New-NovaAbFixtureManifest -Source $source -Version $Version -BundleName $remoteBundleName -AssetKey $AssetKey
$manifestPath = Write-NovaAbFixtureManifest -FixtureRoot $fixture -Manifest $manifest
$expectedBundlePath = Join-Path $fixture ($remoteBundleName.Replace('/', [IO.Path]::DirectorySeparatorChar))
if (Test-Path -LiteralPath $expectedBundlePath) {
    throw "Failure fixture unexpectedly contains the Bundle expected to return HTTP 404: $expectedBundlePath"
}

[ordered]@{
    root = $fixture
    manifest = $manifestPath
    version = $Version
    missingBundleName = $remoteBundleName
    expectedBundlePath = $expectedBundlePath
    expectedBundleHttpStatus = 404
    expectedBundleSizeBytes = $source.Size
    expectedBundleCrc32 = $source.Crc32
    expectedBundleSha256 = $source.Sha256
    sourceBundle = $source.BundlePath
    asset = $AssetKey
} | ConvertTo-Json -Depth 4
