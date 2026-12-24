Set-StrictMode -Version Latest

if (-not ('NovaAbHttpFixtureCrc32' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.IO;

public static class NovaAbHttpFixtureCrc32
{
    public static uint ComputeFile(string path)
    {
        uint crc = 0xFFFFFFFFu;
        byte[] buffer = new byte[64 * 1024];
        using (FileStream stream = File.OpenRead(path))
        {
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                for (int i = 0; i < read; i++)
                {
                    crc ^= buffer[i];
                    for (int bit = 0; bit < 8; bit++)
                        crc = (crc >> 1) ^ (0xEDB88320u & (uint)-(int)(crc & 1));
                }
            }
        }
        return ~crc;
    }
}
'@
}

function Assert-NovaAbFixtureBundleName {
    param([Parameter(Mandatory)][string]$Name)
    if ([string]::IsNullOrWhiteSpace($Name) -or
        $Name -notmatch '^[a-zA-Z0-9_.-]+(/[a-zA-Z0-9_.-]+)*$' -or
        $Name -match '(^/|(^|/)\.{1,2}(/|$))') {
        throw "Expected a safe relative Bundle filename, received '$Name'."
    }
}

function Get-NovaAbFixtureSource {
    param(
        [Parameter(Mandatory)][string]$AndroidBundleRoot,
        [Parameter(Mandatory)][string]$SourceBundleName,
        [Parameter(Mandatory)][string]$AssetKey
    )

    Assert-NovaAbFixtureBundleName $SourceBundleName
    $rootItem = Get-Item -LiteralPath $AndroidBundleRoot -ErrorAction Stop
    if (!$rootItem.PSIsContainer) { throw "AndroidBundleRoot must be a directory: $AndroidBundleRoot" }
    $root = $rootItem.FullName.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
    $catalogPath = Join-Path $root 'AssetBundleCatalog.json'
    if (!(Test-Path -LiteralPath $catalogPath -PathType Leaf)) {
        throw "Android AssetBundleCatalog.json missing: $catalogPath"
    }

    $catalog = Get-Content -LiteralPath $catalogPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($catalog.platform -and $catalog.platform -ne 'Android') {
        throw "Catalog platform is '$($catalog.platform)', expected Android."
    }
    $bundleMatches = @($catalog.bundles | Where-Object { $_.name -ceq $SourceBundleName })
    if ($bundleMatches.Count -ne 1) {
        throw "Expected exactly one catalog Bundle named '$SourceBundleName', found $($bundleMatches.Count)."
    }
    $bundle = $bundleMatches[0]
    $assetMatches = @($catalog.assets | Where-Object {
        $_.bundle -ceq $SourceBundleName -and ($_.key -ceq $AssetKey -or $_.asset -ceq $AssetKey)
    })
    if ($assetMatches.Count -ne 1) {
        throw "Asset '$AssetKey' must map to '$SourceBundleName' exactly once."
    }
    if (@($bundle.deps).Count -gt 0) {
        throw "Bundle '$SourceBundleName' has dependencies. Choose a dependency-free Bundle for this single-file fixture."
    }
    if ([long]$bundle.size -le 0 -or [string]::IsNullOrWhiteSpace([string]$bundle.sha256) -or
        [string]$bundle.sha256 -notmatch '^[a-fA-F0-9]{64}$') {
        throw "Bundle '$SourceBundleName' lacks valid size or SHA-256 metadata."
    }

    $bundlePath = [IO.Path]::GetFullPath((Join-Path $root ($SourceBundleName.Replace('/', [IO.Path]::DirectorySeparatorChar))))
    $rootPrefix = $root + [IO.Path]::DirectorySeparatorChar
    if (!$bundlePath.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Bundle path escapes AndroidBundleRoot: $SourceBundleName"
    }
    if (!(Test-Path -LiteralPath $bundlePath -PathType Leaf)) { throw "Android source Bundle missing: $bundlePath" }

    $file = Get-Item -LiteralPath $bundlePath
    if ($file.Length -ne [long]$bundle.size) {
        throw "Source Bundle size mismatch for '$SourceBundleName'. Catalog=$($bundle.size), file=$($file.Length)."
    }
    $sha256 = (Get-FileHash -LiteralPath $bundlePath -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($sha256 -cne ([string]$bundle.sha256).ToLowerInvariant()) {
        throw "Source Bundle SHA-256 mismatch for '$SourceBundleName'."
    }
    $crc = [NovaAbHttpFixtureCrc32]::ComputeFile($bundlePath)
    if ([uint32]$bundle.crc -ne 0 -and $crc -ne [uint32]$bundle.crc) {
        throw "Source Bundle CRC32 mismatch for '$SourceBundleName'. Catalog=$($bundle.crc), file=$crc."
    }

    return [pscustomobject]@{
        Root = $root
        BundlePath = $bundlePath
        Bundle = $bundle
        Asset = $assetMatches[0]
        Size = [long]$file.Length
        Sha256 = $sha256
        Crc32 = $crc
    }
}

function New-NovaAbFixtureManifest {
    param(
        [Parameter(Mandatory)]$Source,
        [Parameter(Mandatory)][string]$Version,
        [Parameter(Mandatory)][string]$BundleName,
        [Parameter(Mandatory)][string]$AssetKey
    )
    Assert-NovaAbFixtureBundleName $BundleName
    $logicalName = if ($Source.Bundle.PSObject.Properties['logicalName'] -and $Source.Bundle.logicalName) {
        [string]$Source.Bundle.logicalName
    } else { [string]$Source.Bundle.name }
    return [ordered]@{
        schemaVersion = 1
        version = $Version
        platform = 'Android'
        generatedAt = (Get-Date).ToUniversalTime().ToString('o')
        minClientVersion = ''
        bundles = @(
            [ordered]@{
                name = $BundleName
                logicalName = $logicalName
                hash = [string]$Source.Bundle.hash
                size = [long]$Source.Size
                crc = [uint32]$Source.Crc32
                sha256 = [string]$Source.Sha256
                deps = @()
                assets = @([string]$Source.Asset.asset)
                inFirstBundle = $false
            }
        )
    }
}

function Write-NovaAbFixtureManifest {
    param([Parameter(Mandatory)][string]$FixtureRoot, [Parameter(Mandatory)]$Manifest)
    $manifestPath = Join-Path $FixtureRoot 'bundle-manifest.json'
    $json = $Manifest | ConvertTo-Json -Depth 8
    [IO.File]::WriteAllText($manifestPath, $json + [Environment]::NewLine, [Text.UTF8Encoding]::new($false))
    return $manifestPath
}

function New-NovaAbFixtureRoot {
    param([Parameter(Mandatory)][string]$FixtureRoot, [Parameter(Mandatory)][string]$SourceRoot)
    $fullPath = [IO.Path]::GetFullPath($FixtureRoot)
    $sourcePrefix = $SourceRoot.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    if ($fullPath.Equals($SourceRoot, [StringComparison]::OrdinalIgnoreCase) -or
        $fullPath.StartsWith($sourcePrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'FixtureRoot must be outside AndroidBundleRoot.'
    }
    if (Test-Path -LiteralPath $fullPath) { throw "Fixture output already exists. Choose a fresh FixtureRoot: $fullPath" }
    $parent = Split-Path -Parent $fullPath
    if ($parent) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
    New-Item -ItemType Directory -Path $fullPath | Out-Null
    return $fullPath
}
