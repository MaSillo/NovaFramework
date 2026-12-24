$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$versionPath = Join-Path $root 'ProjectSettings/ProjectVersion.txt'
$skillRoot = Join-Path $root 'Assets/Nova/Skills'
$indexPath = Join-Path $skillRoot 'SKILL_INDEX.md'
$readmePath = Join-Path $root 'README.md'
$expectedUnity = '2022.3.62f3c1'

$version = (Get-Content -LiteralPath $versionPath -TotalCount 1) -replace '^m_EditorVersion:\s*', ''
if ($version -ne $expectedUnity) { throw "Expected Unity $expectedUnity, found $version." }

$skillDirectories = @(Get-ChildItem -LiteralPath $skillRoot -Directory | Where-Object Name -NotLike '.*')
$indexText = Get-Content -Raw -LiteralPath $indexPath
$indexedNames = @([regex]::Matches($indexText, '\[(?<name>nova-[^\]]+)\]\((?<path>[^)]+)\)') |
    ForEach-Object { $_.Groups['name'].Value } | Sort-Object -Unique)
$directoryNames = @($skillDirectories | ForEach-Object Name | Sort-Object -Unique)
if ($indexedNames.Count -ne $directoryNames.Count -or
    (Compare-Object -ReferenceObject $directoryNames -DifferenceObject $indexedNames)) {
    throw "Skill index mismatch. Directories=$($directoryNames.Count), index=$($indexedNames.Count)."
}
foreach ($skillDirectory in $skillDirectories) {
    $skillFile = Join-Path $skillDirectory.FullName 'SKILL.md'
    if (!(Test-Path -LiteralPath $skillFile -PathType Leaf)) {
        throw "Skill directory is missing SKILL.md: $($skillDirectory.Name)"
    }
}

$readme = Get-Content -Raw -LiteralPath $readmePath
if ($readme -notmatch '(?<count>\d+) 个 AI Skill' -or [int]$Matches['count'] -ne $skillDirectories.Count) {
    throw "README skill count does not match the $($skillDirectories.Count) skill directories."
}

$markdownFiles = @(
    Get-ChildItem -LiteralPath $root -File -Filter '*.md'
    Get-ChildItem -LiteralPath (Join-Path $root 'Assets/Nova/Docs') -File -Filter '*.md' -Recurse
    Get-ChildItem -LiteralPath $skillRoot -File -Filter '*.md' -Recurse
)
$missingLinks = [System.Collections.Generic.List[string]]::new()
foreach ($markdownFile in $markdownFiles) {
    $text = Get-Content -Raw -LiteralPath $markdownFile.FullName
    foreach ($match in [regex]::Matches($text, '\]\((?<target>[^)]+)\)')) {
        $target = $match.Groups['target'].Value.Trim()
        if ($target -match '^(?:[a-z][a-z0-9+.-]*:|//)' -or $target.StartsWith('#')) { continue }
        $target = ($target -split '[?#]', 2)[0]
        if (!$target.EndsWith('.md', [StringComparison]::OrdinalIgnoreCase)) { continue }
        $target = [Uri]::UnescapeDataString($target)
        $resolved = [IO.Path]::GetFullPath((Join-Path $markdownFile.DirectoryName $target))
        if (!(Test-Path -LiteralPath $resolved -PathType Leaf)) {
            $relativeFile = $markdownFile.FullName.Substring($root.Length).TrimStart('\', '/')
            $missingLinks.Add("$relativeFile -> $target")
        }
    }
}
if ($missingLinks.Count -gt 0) { throw "Missing local Markdown links:`n$($missingLinks -join [Environment]::NewLine)" }

"PASS repository structure. Unity $version, $($skillDirectories.Count) skills, $($markdownFiles.Count) Markdown files, local links resolved."
