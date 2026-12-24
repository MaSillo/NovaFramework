[CmdletBinding()]
param(
    [string]$UnityEditor = $env:NOVA_UNITY_EDITOR,
    [string]$ResultsPath = (Join-Path ([IO.Path]::GetTempPath()) ('nova-editmode-' + [Guid]::NewGuid().ToString('N') + '.xml')),
    [string]$LogPath = (Join-Path ([IO.Path]::GetTempPath()) ('nova-editmode-' + [Guid]::NewGuid().ToString('N') + '.log'))
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
if (!$UnityEditor) {
    $version = (Get-Content -LiteralPath (Join-Path $root 'ProjectSettings/ProjectVersion.txt') -TotalCount 1) -replace '^m_EditorVersion:\s*', ''
    $UnityEditor = Join-Path $env:ProgramFiles "Unity\Hub\Editor\$version\Editor\Unity.exe"
}
if (!(Test-Path -LiteralPath $UnityEditor -PathType Leaf)) {
    throw "Unity Editor not found. Pass -UnityEditor or set NOVA_UNITY_EDITOR. Checked $UnityEditor"
}
$resultsDirectory = Split-Path -Parent ([IO.Path]::GetFullPath($ResultsPath))
$logDirectory = Split-Path -Parent ([IO.Path]::GetFullPath($LogPath))
[void][IO.Directory]::CreateDirectory($resultsDirectory)
[void][IO.Directory]::CreateDirectory($logDirectory)

$argumentLine = '-batchmode -nographics -projectPath "{0}" -runTests -testPlatform EditMode -testResults "{1}" -logFile "{2}"' -f $root, $ResultsPath, $LogPath
if (Test-Path -LiteralPath $ResultsPath) { throw "Use a fresh EditMode results file: $ResultsPath" }
$process = Start-Process -WindowStyle Hidden -FilePath $UnityEditor -ArgumentList $argumentLine -Wait -PassThru
if ($process.ExitCode -ne 0) {
    throw "Unity EditMode runner exited with $($process.ExitCode). See $LogPath"
}
if (!(Test-Path -LiteralPath $ResultsPath -PathType Leaf)) {
    throw "Unity Editor exited without a test result XML. See $LogPath"
}

[xml]$xml = Get-Content -Raw -LiteralPath $ResultsPath
$run = $xml.SelectSingleNode('/test-run')
if (!$run) { throw "Unity test result has no test-run element: $ResultsPath" }
$result = $run.GetAttribute('result')
$total = [int]$run.GetAttribute('total')
$passed = [int]$run.GetAttribute('passed')
$failed = [int]$run.GetAttribute('failed')
if ($result -ne 'Passed' -or $total -le 0 -or $failed -gt 0) {
    throw "Unity EditMode failed. result=$result total=$total passed=$passed failed=$failed. See $ResultsPath and $LogPath"
}
"PASS Unity EditMode $passed/$total. Results: $ResultsPath"
