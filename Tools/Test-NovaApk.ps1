# Usage: .\Tools\Test-NovaApk.ps1 [-Apk path] [-AndroidBundleDir path] [-UnityEditor path\Unity.exe]
# AndroidBundleDir must belong to this Android build, never to a WebGL copy.
[CmdletBinding()]
param(
    [string]$Apk = "$PSScriptRoot\..\Builds\Android\NovaStartup.apk",
    [string]$AndroidBundleDir,
    [string]$UnityEditor = $env:NOVA_UNITY
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root = Split-Path -Parent $PSScriptRoot
$Apk = (Get-Item -LiteralPath $Apk).FullName
if (!$UnityEditor) {
    $version = (Get-Content "$root\ProjectSettings\ProjectVersion.txt" -TotalCount 1).Split(' ')[-1]
    $UnityEditor = "$env:ProgramFiles\Unity\Hub\Editor\$version\Editor\Unity.exe"
}
$player = Join-Path (Split-Path -Parent $UnityEditor) 'Data\PlaybackEngines\AndroidPlayer'
$tools = Get-ChildItem "$player\SDK\build-tools" -Directory |
    Where-Object { $_.Name -match '^\d+\.\d+\.\d+$' } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (!$tools) { throw "Android build tools missing under $player" }

"APK $Apk"
"APK SHA256 $((Get-FileHash -LiteralPath $Apk -Algorithm SHA256).Hash)"
"Android Build Tools $($tools.Name)"
$signerJar = Join-Path $tools.FullName 'lib\apksigner.jar'
$signerBatch = Join-Path $tools.FullName 'apksigner.bat'
if (Test-Path -LiteralPath $signerJar) {
    & "$player\OpenJDK\bin\java.exe" -jar $signerJar verify --verbose --print-certs $Apk
} elseif (Test-Path -LiteralPath $signerBatch) {
    $previousJavaHome = $env:JAVA_HOME
    try {
        $env:JAVA_HOME = Join-Path $player 'OpenJDK'
        & $signerBatch verify --verbose --print-certs $Apk
    } finally {
        $env:JAVA_HOME = $previousJavaHome
    }
} else {
    throw "apksigner missing under $($tools.FullName)"
}
if ($LASTEXITCODE -ne 0) { throw "apksigner verification failed ($LASTEXITCODE)" }
$zipalign = Join-Path $tools.FullName 'zipalign.exe'
& $zipalign -c -p 4 $Apk
if ($LASTEXITCODE -ne 0) { throw "zipalign verification failed ($LASTEXITCODE)" }
'PASS zipalign -c -p 4'

function Get-PackageEntry([string]$Name) {
    $entry = $zip.GetEntry($Name)
    if (!$entry -or $entry.Length -eq 0) { throw "Missing or empty APK entry: $Name" }
    return $entry
}
function Read-PackageText([string]$Name) {
    $reader = [IO.StreamReader]::new((Get-PackageEntry $Name).Open())
    try { return $reader.ReadToEnd() } finally { $reader.Dispose() }
}
function Get-PackageHash([string]$Name) {
    $stream = (Get-PackageEntry $Name).Open()
    try { return (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash }
    finally { $stream.Dispose() }
}

$zip = [IO.Compression.ZipFile]::OpenRead($Apk)
try {
    if (!$zip.GetEntry('assets/AB/AssetBundleCatalog.json')) {
        if ($AndroidBundleDir -or @($zip.Entries | Where-Object FullName -like 'assets/AB/*.bundle').Count) { throw 'AssetBundleCatalog.json missing' }
        'PASS APK signature and alignment. No embedded bundles.'
        return
    }
    $catalog = Read-PackageText 'assets/AB/AssetBundleCatalog.json' | ConvertFrom-Json
    $manifest = Read-PackageText 'assets/AB/Android.manifest'
    $bundles = @{}
    foreach ($item in $catalog.bundles) {
        $name = $item.name
        if ($name -notmatch '^[a-zA-Z0-9_./-]+$' -or $name -match '(^/|(^|/)\.\.(/|$))') {
            throw "Unexpected bundle name: $name"
        }
        if ($bundles.ContainsKey($name)) { throw "Duplicate catalog bundle: $name" }
        $entry = Get-PackageEntry "assets/AB/$name"
        if ($entry.Length -ne $item.size) { throw "Catalog size mismatch: $name" }
        if ($manifest -cnotmatch ('(?m)^\s*Name: '+[regex]::Escape($name)+'\s*$')) {
            throw "Not in Android.manifest: $name"
        }
        # Catalog filenames include a content hash while Unity's native manifest
        # is keyed by the logical bundle name written into the AssetBundleManifest.
        # logicalName is optional in catalogs generated before the physical and
        # Unity-internal bundle names were separated. PowerShell strict mode makes
        # direct access to a missing JSON property an error, so inspect the property.
        $logicalNameProperty = $item.PSObject.Properties['logicalName']
        $manifestName = if ($logicalNameProperty -and ![string]::IsNullOrWhiteSpace([string]$logicalNameProperty.Value)) {
            [string]$logicalNameProperty.Value
        } else {
            $name
        }
        $data = Read-PackageText "assets/AB/$manifestName.manifest"
        # Unity Hash128 and SHA256 are different. Check Hash128 against the Unity manifest.
        if ($data -notmatch 'AssetFileHash:\s+serializedVersion: \d+\s+Hash: ([a-f0-9]{32})' -or
                $Matches[1] -ne $item.hash) { throw "Catalog hash mismatch: $name" }
        $bundles[$name] = $data -split '\r?\n'
    }
    foreach ($item in $catalog.bundles) {
        foreach ($dependency in $item.deps) {
            if (!$bundles.ContainsKey($dependency)) { throw "Unresolved dependency: $dependency" }
        }
    }
    $assets = @{}
    foreach ($asset in $catalog.assets) {
        if ($assets.ContainsKey($asset.key)) { throw "Duplicate asset: $($asset.key)" }
        if ($bundles[$asset.bundle] -cnotcontains "- $($asset.asset)") {
            throw "Manifest mismatch: $($asset.asset) -> $($asset.bundle)"
        }
        $assets[$asset.key] = $asset.bundle
    }
    "PASS Android catalog: $($bundles.Count) bundles, $($assets.Count) assets"
    if ($AndroidBundleDir) {
        $files = @('Android','Android.manifest','AssetBundleCatalog.json')
        foreach ($item in $catalog.bundles) {
            $logicalNameProperty = $item.PSObject.Properties['logicalName']
            $manifestName = if ($logicalNameProperty -and ![string]::IsNullOrWhiteSpace([string]$logicalNameProperty.Value)) {
                [string]$logicalNameProperty.Value
            } else {
                [string]$item.name
            }
            $files += @([string]$item.name, "$manifestName.manifest")
        }
        foreach ($file in $files) {
            $sourceHash = (Get-FileHash -LiteralPath (Join-Path $AndroidBundleDir $file) -Algorithm SHA256).Hash
            if ((Get-PackageHash "assets/AB/$file") -ne $sourceHash) { throw "SHA256 mismatch: $file" }
        }
        "PASS $($files.Count) AB files match SHA256 in $AndroidBundleDir"
    }
} finally { $zip.Dispose() }

$devices = @(& "$player\SDK\platform-tools\adb.exe" devices)
if ($LASTEXITCODE -ne 0) { throw "adb devices failed ($LASTEXITCODE)" }
$online = @($devices | Where-Object { $_ -match '^\S+\s+device\s*$' }).Count
"ADB online devices: $online. Installation and runtime checks not performed."
'PASS Nova APK static verification'
