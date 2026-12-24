param([string]$UnityEditor = $env:NOVA_UNITY_EDITOR)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$installer = Join-Path $root 'Tools/Install-Nova.ps1'
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('NovaCleanProject-' + [Guid]::NewGuid().ToString('N'))
$assets = Join-Path $fixture 'Assets'
$packages = Join-Path $fixture 'Packages'
$projectSettings = Join-Path $fixture 'ProjectSettings'
$manifest = Join-Path $packages 'manifest.json'
$versionFile = Join-Path $projectSettings 'ProjectVersion.txt'
$passed = $false
$unityVersion = (Get-Content -LiteralPath (Join-Path $root 'ProjectSettings/ProjectVersion.txt') -TotalCount 1) -replace '^m_EditorVersion:\s*', ''
$hostExe = if ($PSHOME -match 'WindowsPowerShell') { Join-Path $PSHOME 'powershell.exe' } else { Join-Path $PSHOME 'pwsh.exe' }

function Invoke-NovaInstall([switch]$Apply) {
    $arguments = @('-NoLogo', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $installer,
        '-ProjectPath', $fixture)
    if ($Apply) { $arguments += '-Apply' }
    $output = & $hostExe @arguments 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "Install-Nova.ps1 exited with $LASTEXITCODE`n$($output -join [Environment]::NewLine)"
    }
    return ($output -join [Environment]::NewLine)
}

try {
    [void][IO.Directory]::CreateDirectory($assets)
    [void][IO.Directory]::CreateDirectory($packages)
    [void][IO.Directory]::CreateDirectory($projectSettings)
    [IO.File]::WriteAllText($versionFile, "m_EditorVersion: $unityVersion`nm_EditorVersionWithRevision: $unityVersion (CI fixture)`n")
    $baselineManifest = Get-Content -Raw -LiteralPath (Join-Path $root 'Packages/manifest.json') | ConvertFrom-Json
    $baselineDependencies = [ordered]@{ 'com.unity.ugui' = '1.0.0' }
    foreach ($dependency in $baselineManifest.dependencies.PSObject.Properties) {
        if ($dependency.Name.StartsWith('com.unity.modules.', [StringComparison]::Ordinal)) {
            $baselineDependencies[$dependency.Name] = $dependency.Value
        }
    }
    $cleanProjectManifest = [ordered]@{ dependencies = $baselineDependencies }
    [IO.File]::WriteAllText($manifest, ($cleanProjectManifest | ConvertTo-Json -Depth 10) + [Environment]::NewLine)
    $settingsHashBefore = (Get-FileHash -LiteralPath $versionFile -Algorithm SHA256).Hash

    $dryRun = Invoke-NovaInstall
    if ($dryRun -notmatch 'Preflight completed' -or (Test-Path -LiteralPath (Join-Path $assets 'Nova'))) {
        throw 'Installer dry-run either failed to report preflight or wrote Nova files.'
    }
    if ((Get-FileHash -LiteralPath $versionFile -Algorithm SHA256).Hash -ne $settingsHashBefore) {
        throw 'Installer dry-run changed ProjectSettings/ProjectVersion.txt.'
    }

    $apply = Invoke-NovaInstall -Apply
    foreach ($relative in @(
        'Assets/Nova/Runtime/Framework/Services/GameBootstrap.cs',
        'Assets/Nova/Skills/SKILL_INDEX.md',
        'Assets/Resources/Nova/ConfigTables',
        'Tools/Install-Nova.ps1',
        'ThirdParty'
    )) {
        if (!(Test-Path -LiteralPath (Join-Path $fixture $relative))) {
            throw "Installer omitted expected path: $relative"
        }
    }
    $installedManifest = Get-Content -Raw -LiteralPath $manifest | ConvertFrom-Json
    foreach ($dependency in @(
        'com.cysharp.unitask', 'com.unity.ugui', 'com.unity.textmeshpro',
        'com.unity.nuget.newtonsoft-json', 'com.unity.test-framework'
    )) {
        if (!$installedManifest.dependencies.PSObject.Properties[$dependency]) {
            throw "Installer did not add required package: $dependency"
        }
    }
    if ((Get-FileHash -LiteralPath $versionFile -Algorithm SHA256).Hash -ne $settingsHashBefore) {
        throw 'Installer changed ProjectSettings/ProjectVersion.txt.'
    }

    $repeat = Invoke-NovaInstall -Apply
    if ($repeat -notmatch 'Keeping existing package com.cysharp.unitask') {
        throw 'Repeated installation did not preserve the existing local package dependency.'
    }

    if ($UnityEditor) {
        if (!(Test-Path -LiteralPath $UnityEditor -PathType Leaf)) {
            throw "Unity Editor not found: $UnityEditor"
        }
        $unityLog = Join-Path $fixture 'NovaCleanProject-UnityImport.log'
        $arguments = '-batchmode -nographics -projectPath "{0}" -logFile "{1}" -quit' -f $fixture, $unityLog
        $unity = Start-Process -WindowStyle Hidden -FilePath $UnityEditor -ArgumentList $arguments -Wait -PassThru
        if ($unity.ExitCode -ne 0) {
            throw "Unity clean-project import exited with $($unity.ExitCode). See $unityLog"
        }
        if (!(Test-Path -LiteralPath $unityLog -PathType Leaf)) {
            throw 'Unity clean-project import did not produce an Editor log.'
        }
        $compilationErrors = Select-String -LiteralPath $unityLog -Pattern 'error CS\d+:|Script compilation failed|Assembly .* will not be loaded due to errors' -AllMatches
        if ($compilationErrors) {
            throw "Unity clean-project import reported compilation errors:`n$($compilationErrors.Line -join [Environment]::NewLine)"
        }
        'PASS clean Unity project import and C# compilation.'

        $skillCount = @(Get-ChildItem -LiteralPath "$fixture/Assets/Nova/Skills" -Directory -Filter 'nova-*').Count
        if (!$skillCount) { throw 'No Nova Skills installed.' }
        $editorChecks = @(
            [pscustomobject]@{
                Name = 'layer-dependency'
                Method = 'Nova.Editor.Analyzers.NovaLayerDependencyValidator.ValidateBatch'
                Expected = '\[NovaLayerDependencyValidator\] PASS'
            },
            [pscustomobject]@{
                Name = 'skill-contract'
                Method = 'Nova.Editor.Build.SkillContractValidator.ValidateMenu'
                Expected = "\[NovaSkillContract\].*\b$skillCount skills, 0 errors, 0 warnings"
            }
        )
        foreach ($check in $editorChecks) {
            $checkLog = Join-Path $fixture ("NovaCleanProject-{0}.log" -f $check.Name)
            $checkArguments = '-batchmode -nographics -projectPath "{0}" -executeMethod {1} -logFile "{2}" -quit' -f $fixture, $check.Method, $checkLog
            $checkProcess = Start-Process -WindowStyle Hidden -FilePath $UnityEditor -ArgumentList $checkArguments -Wait -PassThru
            if ($checkProcess.ExitCode -ne 0) {
                throw "Unity $($check.Name) check exited with $($checkProcess.ExitCode). See $checkLog"
            }
            if (!(Test-Path -LiteralPath $checkLog -PathType Leaf) -or
                !(Select-String -LiteralPath $checkLog -Pattern $check.Expected -Quiet)) {
                throw "Unity $($check.Name) check did not report the expected success. See $checkLog"
            }
            "PASS clean Unity project $($check.Name) check."
        }
    }

    $passed = $true
    'PASS clean-project preflight, apply, package manifest, ProjectSettings preservation, and repeat install.'
} finally {
    if (!$passed) { Write-Warning "Preserved failing fixture at $fixture" }
    if ($passed -and (Test-Path -LiteralPath $fixture)) {
        $resolvedFixture = [IO.Path]::GetFullPath($fixture)
        $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
        if (!$resolvedFixture.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Refusing to remove a fixture outside the temporary directory: $resolvedFixture"
        }
        [IO.Directory]::Delete($resolvedFixture, $true)
    }
}
