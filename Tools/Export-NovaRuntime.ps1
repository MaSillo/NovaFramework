[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Destination,
    [ValidatePattern('^\d+\.\d+\.\d+(-[A-Za-z0-9.-]+)?$')][string]$Version = '0.1.1-preview.1'
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path -Parent $PSScriptRoot
$source = Join-Path $root 'Assets/Nova/Runtime'
$target = [IO.Path]::GetFullPath($Destination)
if (Test-Path -LiteralPath $target) { throw "Use a new output folder: $target" }
foreach ($path in 'Assets', 'Packages', 'Tools') {
    $prefix = [IO.Path]::GetFullPath((Join-Path $root $path)) + [IO.Path]::DirectorySeparatorChar
    if ($target.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { throw "Export outside $prefix" }
}
$runtime = Join-Path $target 'Runtime'
[void][IO.Directory]::CreateDirectory($runtime)
foreach ($module in 'Core', 'Components', 'Framework') {
    Copy-Item -LiteralPath (Join-Path $source $module) -Destination $runtime -Recurse
    Copy-Item -LiteralPath (Join-Path $source "$module.meta") -Destination $runtime
}
$plugin = Join-Path $root 'Assets/Plugins/WebGL/NovaPersistentData.jslib'
Copy-Item -LiteralPath $plugin, "$plugin.meta" -Destination $runtime
Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination (Join-Path $target 'LICENSE.md')
$manifest = [ordered]@{
    name = 'com.masillo.nova.runtime'
    version = $Version
    displayName = 'Nova Runtime (Preview)'
    description = 'Nova.Core, Nova.Components and Nova.Framework. Supply UniTask 2.5.10 in the host project.'
    unity = '2022.3'
    license = 'MIT'
    dependencies = [ordered]@{
        'com.cysharp.unitask' = '2.5.10'
        'com.unity.ugui' = '1.0.0'
        'com.unity.textmeshpro' = '3.0.7'
        'com.unity.modules.animation' = '1.0.0'
        'com.unity.modules.assetbundle' = '1.0.0'
        'com.unity.modules.audio' = '1.0.0'
        'com.unity.modules.imageconversion' = '1.0.0'
        'com.unity.modules.imgui' = '1.0.0'
        'com.unity.modules.jsonserialize' = '1.0.0'
        'com.unity.modules.particlesystem' = '1.0.0'
        'com.unity.modules.physics' = '1.0.0'
        'com.unity.modules.physics2d' = '1.0.0'
        'com.unity.modules.unitywebrequest' = '1.0.0'
        'com.unity.modules.unitywebrequestassetbundle' = '1.0.0'
    }
}
[IO.File]::WriteAllText((Join-Path $target 'package.json'), ($manifest | ConvertTo-Json -Depth 4) + [Environment]::NewLine)
"Runtime preview exported to $target"
