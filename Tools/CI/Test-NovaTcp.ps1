param(
    [string]$UnityEditor = $env:NOVA_UNITY_EDITOR,
    [string]$LogPath = (Join-Path ([IO.Path]::GetTempPath()) ("NovaTcp-" + [guid]::NewGuid() + ".log"))
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
if (!$UnityEditor -or !(Test-Path $UnityEditor -PathType Leaf)) { throw 'Pass -UnityEditor or set NOVA_UNITY_EDITOR.' }
$LogPath = [IO.Path]::GetFullPath($LogPath)
[void][IO.Directory]::CreateDirectory((Split-Path -Parent $LogPath))
$stdout = "$LogPath.server"
$server = Start-Process -FilePath (Get-Command node.exe).Source -WindowStyle Hidden -WorkingDirectory $root -ArgumentList 'Tools/NovaNetwork/server.mjs' -PassThru -RedirectStandardOutput $stdout -RedirectStandardError "$stdout.err"
try {
    $deadline = (Get-Date).AddSeconds(12)
    while (!(Select-String -Path $stdout -Pattern '127\.0\.0\.1:17777' -Quiet)) {
        if ($server.HasExited -or (Get-Date) -gt $deadline) { throw "Failed to start local fixture. See $stdout.err" }
        Start-Sleep -Milliseconds 100
    }
    $arguments = '-batchmode -nographics -projectPath "{0}" -executeMethod Nova.Editor.Build.NetworkFixtureProbe.RunBatch -logFile "{1}"' -f $root, $LogPath
    $process = Start-Process -WindowStyle Hidden -FilePath $UnityEditor -ArgumentList $arguments -Wait -PassThru
    if ($process.ExitCode -ne 0 -or $server.HasExited -or !(Select-String -Path $LogPath -Pattern '\[Nova TCP\] PASS' -Quiet)) {
        throw "Unity TCP fixture failed. See $LogPath"
    }
    (Select-String -Path $LogPath -Pattern '\[Nova TCP\] PASS').Line
} finally {
    if (!$server.HasExited) { Stop-Process -InputObject $server }
}
