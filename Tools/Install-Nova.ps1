[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [Parameter(Mandatory = $true)]
    [ValidateNotNullOrEmpty()]
    [string]$ProjectPath,
    [switch]$Apply,
    [switch]$IncludeMcp,
    [switch]$IncludeHybridClr,
    [switch]$Force,
    [switch]$NoPackages,
    [switch]$NoWebGL,
    [switch]$NoTools
)

$ErrorActionPreference = 'Stop'
$sourceRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$targetRoot = [IO.Path]::GetFullPath($ProjectPath)
$unityVersionFile = Join-Path $targetRoot 'ProjectSettings/ProjectVersion.txt'
$requiredUnity = '2022.3.62f3c1'

function Write-Note([string]$Text) { Write-Host "[Nova] $Text" }
function Get-RelativePath([string]$Base, [string]$Path) {
    $root = [IO.Path]::GetFullPath($Base).TrimEnd('\', '/')
    $full = [IO.Path]::GetFullPath($Path)
    $prefix = $root + [IO.Path]::DirectorySeparatorChar
    if (!$full.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Path is outside source directory: $Path"
    }
    return $full.Substring($prefix.Length)
}
function Get-ReleaseFiles([string]$Source) {
    if ($Source -eq (Join-Path $sourceRoot 'Assets/Nova')) {
        Get-ChildItem -LiteralPath $Source -Recurse -File | Where-Object {
            $relative = $_.FullName.Substring($Source.Length + 1).Replace('\', '/')
            $relative -notmatch '^Knowledge/(api/manifest\.(json|md)|graph/(calls|deps)\.(json|dot)|skills/skill-manifest\.json)(\.meta)?$'
        }
    } elseif ($Source -eq (Join-Path $sourceRoot 'Assets/Resources')) {
        foreach ($name in @('Nova', 'Nova.meta', 'NovaLang', 'NovaLang.meta')) {
            Get-ChildItem -LiteralPath (Join-Path $Source $name) -Recurse -File
        }
    } elseif ($Source -eq (Join-Path $sourceRoot 'Assets/Plugins/WebGL')) {
        Get-ChildItem -LiteralPath $Source -File -Filter 'NovaPersistentData.jslib*'
    } else {
        Get-ChildItem -LiteralPath $Source -Recurse -File
    }
}
function Copy-Tree([string]$Source, [string]$Destination, [string]$Label) {
    $items = Get-ReleaseFiles $Source
    foreach ($item in $items) {
        $relative = Get-RelativePath $Source $item.FullName
        $targetFile = Join-Path $Destination $relative
        if ($Apply) {
            [void][IO.Directory]::CreateDirectory((Split-Path $targetFile -Parent))
            if ($item.Name.EndsWith('.meta') -and (Test-Path -LiteralPath $item.FullName.Substring(0, $item.FullName.Length - 5) -PathType Container)) {
                [void][IO.Directory]::CreateDirectory($targetFile.Substring(0, $targetFile.Length - 5))
            }
            Copy-Item -LiteralPath $item.FullName -Destination $targetFile -Force
        }
        Write-Host ("  {0} {1}" -f ($(if ($Apply) {'copied'} else {'would copy'}), (Join-Path $Label $relative)))
    }
}
function Add-JsonDependency([string]$ManifestPath, [string]$Name, [string]$Version) {
    $manifest = Get-Content -Raw -Encoding UTF8 -LiteralPath $ManifestPath | ConvertFrom-Json
    $existing = @($manifest.dependencies.PSObject.Properties.Name)
    if ($existing -contains $Name) {
        Write-Note "Keeping existing package $Name ($($manifest.dependencies.$Name))"
        return
    }
    if (!$Apply) { Write-Host "  would add package $Name = $Version"; return }
    $ordered = [ordered]@{}
    foreach ($property in $manifest.dependencies.PSObject.Properties) { $ordered[$property.Name] = $property.Value }
    $ordered[$Name] = $Version
    $root = [ordered]@{}
    foreach ($property in $manifest.PSObject.Properties) {
        if ($property.Name -eq 'dependencies') { $root.dependencies = $ordered }
        else { $root[$property.Name] = $property.Value }
    }
    [IO.File]::WriteAllText($ManifestPath, ($root | ConvertTo-Json -Depth 20) + [Environment]::NewLine)
    Write-Host "  added package $Name = $Version"
}
function Install-LocalPackage([string]$Name) {
    $packagePath = Join-Path $targetRoot "Packages/$Name"
    $declared = $targetManifest.dependencies.PSObject.Properties[$Name]
    if ($declared) {
        Write-Note "Keeping existing package $Name"
        return
    }
    if (Test-Path -LiteralPath $packagePath) {
        throw "Target has an undeclared package directory: $packagePath. Add it to manifest or remove it before installing Nova."
    }
    Copy-Tree (Join-Path $sourceRoot "Packages/$Name") $packagePath "Packages/$Name"
    Add-JsonDependency $manifestPath $Name "file:$Name"
}
function Get-UnityVersion {
    $line = Get-Content -LiteralPath $unityVersionFile -ErrorAction SilentlyContinue |
        Where-Object { $_ -like 'm_EditorVersion:*' } | Select-Object -First 1
    if ($line) { return $line -replace '^m_EditorVersion:\s*', '' }
    return $null
}

if (!(Test-Path -LiteralPath $targetRoot -PathType Container)) { throw "Target project does not exist: $targetRoot" }
if ([StringComparer]::OrdinalIgnoreCase.Equals($targetRoot.TrimEnd('\', '/'), $sourceRoot.TrimEnd('\', '/'))) { throw 'Target cannot be the Nova release project itself.' }
if (!(Test-Path -LiteralPath (Join-Path $targetRoot 'Assets') -PathType Container)) { throw "Target is not a Unity project: missing Assets/" }
if (!(Test-Path -LiteralPath (Join-Path $targetRoot 'Packages/manifest.json') -PathType Leaf)) { throw "Target is not a Unity project: missing Packages/manifest.json" }
if (Test-Path -LiteralPath (Join-Path $targetRoot 'Temp/UnityLockfile')) { throw "Unity appears to be open. Close the target editor and retry." }

if (!$NoPackages) {
    $manifestPath = Join-Path $targetRoot 'Packages/manifest.json'
    $targetManifest = Get-Content -Raw -Encoding UTF8 -LiteralPath $manifestPath | ConvertFrom-Json
    if ($null -eq $targetManifest.dependencies) { throw 'Missing dependencies in target Packages/manifest.json.' }
}
if ($Apply -and !$PSCmdlet.ShouldProcess($targetRoot, 'Install Nova')) { return }
$targetVersion = Get-UnityVersion
if ($targetVersion -and $targetVersion -ne $requiredUnity) {
    Write-Warning "[Nova] Target Unity version is $targetVersion. Nova was verified on $requiredUnity."
}
Write-Note "Target $targetRoot"
Write-Note ($(if ($Apply) {'Apply mode: changes will be written.'} else {'Dry-run: no files will be written. Add -Apply to install.'}))
Write-Note 'ProjectSettings and existing package versions are preserved.'

$plan = @(
    [pscustomobject]@{ Source = Join-Path $sourceRoot 'Assets/Nova'; Destination = Join-Path $targetRoot 'Assets/Nova'; Label = 'Assets/Nova' },
    [pscustomobject]@{ Source = Join-Path $sourceRoot 'Assets/Resources'; Destination = Join-Path $targetRoot 'Assets/Resources'; Label = 'Assets/Resources' },
    [pscustomobject]@{ Source = Join-Path $sourceRoot 'ThirdParty'; Destination = Join-Path $targetRoot 'ThirdParty'; Label = 'ThirdParty' }
)
if (!$NoWebGL) {
    $plan += [pscustomobject]@{ Source = Join-Path $sourceRoot 'Assets/Plugins/WebGL'; Destination = Join-Path $targetRoot 'Assets/Plugins/WebGL'; Label = 'Assets/Plugins/WebGL' }
}
if (!$NoTools) {
    $plan += [pscustomobject]@{ Source = Join-Path $sourceRoot 'Tools'; Destination = Join-Path $targetRoot 'Tools'; Label = 'Tools' }
}

$conflicts = [System.Collections.Generic.List[string]]::new()
foreach ($entry in $plan) {
    if (!(Test-Path -LiteralPath $entry.Source)) { throw "Release item missing: $($entry.Source)" }
    if (!(Test-Path -LiteralPath $entry.Destination)) { continue }
    foreach ($file in (Get-ReleaseFiles $entry.Source)) {
        $relative = Get-RelativePath $entry.Source $file.FullName
        $targetFile = Join-Path $entry.Destination $relative
        if (Test-Path -LiteralPath $targetFile) {
            if (!(Test-Path -LiteralPath $targetFile -PathType Leaf)) {
                [void]$conflicts.Add("$($entry.Label)/$relative (target is not a file)")
                continue
            }
            if ((Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash -ne
                (Get-FileHash -LiteralPath $targetFile -Algorithm SHA256).Hash) {
                [void]$conflicts.Add("$($entry.Label)/$relative")
            }
        }
    }
}
if ($conflicts.Count -and !$Force) {
    Write-Warning "[Nova] Found $($conflicts.Count) existing files with different content. Stopping safely."
    $conflicts | ForEach-Object { Write-Host "  conflict $_" }
    throw 'Conflicts found. Use a backup and retry with -Force if intentional.'
}
if ($conflicts.Count) { Write-Warning '[Nova] -Force will overwrite listed conflicting release files.' }
foreach ($folder in @('Assets/Nova','Assets/Resources','Assets/Plugins','Assets/Plugins/WebGL')) {
    if ($NoWebGL -and $folder.StartsWith('Assets/Plugins')) { continue }
    $metaPath = Join-Path $targetRoot "$folder.meta"
    if (!(Test-Path -LiteralPath $metaPath)) {
        if ($Apply) {
            [void][IO.Directory]::CreateDirectory((Split-Path $metaPath -Parent))
            Copy-Item -LiteralPath (Join-Path $sourceRoot "$folder.meta") -Destination $metaPath
        }
        Write-Host "  folder meta $folder.meta"
    }
}
foreach ($entry in $plan) { Copy-Tree $entry.Source $entry.Destination $entry.Label }

if (!$NoPackages) {
    Install-LocalPackage 'com.cysharp.unitask'
    Add-JsonDependency $manifestPath 'com.unity.ugui' '1.0.0'
    Add-JsonDependency $manifestPath 'com.unity.textmeshpro' '3.0.7'
    Add-JsonDependency $manifestPath 'com.unity.nuget.newtonsoft-json' '3.2.1'
    Add-JsonDependency $manifestPath 'com.unity.test-framework' '1.1.33'
    if ($IncludeMcp) { Install-LocalPackage 'com.coplaydev.unity-mcp' }
    if ($IncludeHybridClr) { Install-LocalPackage 'com.code-philosophy.hybridclr' }
}
Write-Note ($(if ($Apply) {'Installation completed. Add NovaStartup to Build Settings manually.'} else {'Preflight completed. No changes were made.'}))

