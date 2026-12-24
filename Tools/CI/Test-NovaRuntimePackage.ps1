param([string]$UnityEditor = $env:NOVA_UNITY_EDITOR)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('NovaRuntime-' + [guid]::NewGuid().ToString('N'))
$package = Join-Path $fixture 'com.masillo.nova.runtime'
$project = Join-Path $fixture 'Client'
$log = Join-Path $fixture 'import.log'
& (Join-Path $root 'Tools/Export-NovaRuntime.ps1') -Destination $package
$definitions = @(Get-ChildItem -LiteralPath $package -Recurse -Filter *.asmdef | ForEach-Object BaseName | Sort-Object)
if (($definitions -join ',') -ne 'Nova.Components,Nova.Core,Nova.Framework') { throw "Unexpected assemblies $definitions" }
foreach ($dir in 'Assets/Editor','Packages','ProjectSettings') {
    [void][IO.Directory]::CreateDirectory((Join-Path $project $dir))
}
Copy-Item -LiteralPath (Join-Path $root 'ProjectSettings/ProjectVersion.txt') -Destination "$project/ProjectSettings"
Copy-Item -LiteralPath (Join-Path $root 'Packages/com.cysharp.unitask') -Destination "$project/Packages" -Recurse
[IO.File]::WriteAllText("$project/Packages/manifest.json", @'
{
  "dependencies": {
    "com.cysharp.unitask": "file:com.cysharp.unitask",
    "com.masillo.nova.runtime": "file:../../com.masillo.nova.runtime"
  }
}
'@)
[IO.File]::WriteAllText("$project/Assets/Editor/RuntimeConsumer.cs", @'
using Nova.Core.DI;
using Nova.Framework.Services;
using Nova.Framework.Assets;
public static class RuntimeConsumer
{
    public static void Verify()
    {
        using var services = new ServiceRegistry();
        var updater = new BundleUpdater();
        services.Register<BundleUpdater>(updater);
        if (services.Resolve<BundleUpdater>() != updater ||
            typeof(GameBootstrap).Assembly.GetName().Name != "Nova.Framework")
            throw new System.InvalidOperationException("Nova consumer failed");
        UnityEngine.Debug.Log("[Nova Runtime Consumer] PASS");
    }
}
'@)
if ($UnityEditor) {
    $arguments = '-batchmode -nographics -projectPath "{0}" -executeMethod RuntimeConsumer.Verify -logFile "{1}" -quit' -f $project, $log
    $process = Start-Process -WindowStyle Hidden -FilePath $UnityEditor -ArgumentList $arguments -Wait -PassThru
    if ($process.ExitCode -ne 0 -or !(Select-String -Path $log -SimpleMatch '[Nova Runtime Consumer] PASS' -Quiet)) {
        throw "Runtime consumer failed. See $log"
    }
    foreach ($assembly in $definitions) {
        if (!(Test-Path -LiteralPath "$project/Library/ScriptAssemblies/$assembly.dll")) { throw "Missing $assembly.dll" }
    }
    'PASS Unity local UPM resolution, three assemblies and consumer DI.'
}
$resolved = (Resolve-Path -LiteralPath $fixture).Path
$temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
if (!$resolved.StartsWith($temp, [StringComparison]::OrdinalIgnoreCase) -or $resolved -ne $fixture) {
    throw "Unexpected temporary directory $resolved"
}
Remove-Item -LiteralPath $resolved -Recurse -Force
'PASS runtime preview package structure.'
