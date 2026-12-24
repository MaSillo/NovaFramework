$ErrorActionPreference = 'Stop'
$toolRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$fixture = Join-Path $toolRoot 'Tests\Item.csv'
$temp = Join-Path $env:TEMP ('NovaDataToolTest-' + [Guid]::NewGuid().ToString('N'))
$scratch = Join-Path $temp 'NovaDataTool'
$build = Join-Path $scratch 'Build-NovaDataTool.bat'
$exe = Join-Path $scratch 'bin\NovaDataTool.exe'
$codeOut = Join-Path $temp 'Code'
$dataOut = Join-Path $temp 'Data'

function Assert-NovaGenerationFails([string[]]$Arguments, [string]$Diagnostic) {
    $ErrorActionPreference = 'Continue'
    $output = & $exe 打表 @Arguments 2>&1
    if ($LASTEXITCODE -eq 0 -or ($output -join ' ') -notmatch $Diagnostic) {
        throw "Expected generation to fail with '$Diagnostic'. Received $output"
    }
}


function Get-NovaOutputSnapshot([string[]]$Directories) {
    $files = Get-ChildItem -LiteralPath $Directories -File | Sort-Object FullName
    return ($files | ForEach-Object { $_.FullName + '=' + (Get-FileHash -LiteralPath $_.FullName).Hash }) -join '|'
}

function New-NovaWorkbookFixture([string]$Path) {
    # One hidden sheet, the client table, and a trailing sheet. The first index
    # repeats, so strict generation can only succeed when the final index row wins.
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    Add-Type -AssemblyName System.IO.Compression
    $main = 'http://schemas.openxmlformats.org/spreadsheetml/2006/main'
    $rels = 'http://schemas.openxmlformats.org/officeDocument/2006/relationships'
    $package = 'http://schemas.openxmlformats.org/package/2006/relationships'
    $unused = "<worksheet xmlns='$main'><sheetData/></worksheet>"
    $parts = @{
        '[Content_Types].xml' = @'
<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
  <Default Extension="xml" ContentType="application/xml"/>
  <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
  <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
  <Override PartName="/xl/worksheets/sheet2.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
  <Override PartName="/xl/worksheets/sheet3.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
</Types>
'@
        '_rels/.rels' = "<Relationships xmlns='$package'><Relationship Id='rId1' Type='$rels/officeDocument' Target='xl/workbook.xml'/></Relationships>"
        'xl/workbook.xml' = @"
<workbook xmlns="$main" xmlns:r="$rels"><sheets>
  <sheet name="Notes" sheetId="1" state="hidden" r:id="rId1"/>
  <sheet name="Client" sheetId="2" r:id="rId2"/>
  <sheet name="Other" sheetId="3" r:id="rId3"/>
</sheets></workbook>
"@
        'xl/_rels/workbook.xml.rels' = @"
<Relationships xmlns="$package">
  <Relationship Id="rId1" Type="$rels/worksheet" Target="worksheets/sheet1.xml"/>
  <Relationship Id="rId2" Type="$rels/worksheet" Target="worksheets/sheet2.xml"/>
  <Relationship Id="rId3" Type="$rels/worksheet" Target="worksheets/sheet3.xml"/>
</Relationships>
"@
        'xl/worksheets/sheet1.xml' = $unused
        'xl/worksheets/sheet3.xml' = $unused
        'xl/worksheets/sheet2.xml' = @"
<worksheet xmlns="$main"><dimension ref="A1:B8"/><sheetData>
  <row r="1"><c r="A1" t="inlineStr"><is><t>{name}bucket</t></is></c><c r="B1" t="inlineStr"><is><t>entryKey</t></is></c></row>
  <row r="2"><c r="A2" t="inlineStr"><is><t>{type}int32</t></is></c><c r="B2" t="inlineStr"><is><t>int32</t></is></c></row>
  <row r="3"><c r="A3" t="inlineStr"><is><t>{decs}Bucket label</t></is></c><c r="B3" t="inlineStr"><is><t>Entry key</t></is></c></row>
  <row r="4"><c r="A4" t="inlineStr"><is><t>{filter}c</t></is></c><c r="B4" t="inlineStr"><is><t>c</t></is></c></row>
  <row r="5"><c r="A5" t="inlineStr"><is><t>{index}1</t></is></c></row>
  <row r="6"><c r="A6" t="inlineStr"><is><t>{index}</t></is></c><c r="B6"><v>1</v></c></row>
  <row r="7"><c r="A7"><v>6</v></c><c r="B7"><v>21</v></c></row>
  <row r="8"><c r="A8"><v>6</v></c><c r="B8"><v>22</v></c></row>
</sheetData></worksheet>
"@
    }
    $archive = [IO.Compression.ZipFile]::Open($Path, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($part in $parts.GetEnumerator()) {
            $entry = $archive.CreateEntry($part.Key)
            $writer = [IO.StreamWriter]::new($entry.Open(), [Text.UTF8Encoding]::new($false))
            try { $writer.Write($part.Value) } finally { $writer.Dispose() }
        }
    } finally { $archive.Dispose() }
}

try {
    [void][IO.Directory]::CreateDirectory($scratch)
    foreach ($inputFile in 'Build-NovaDataTool.bat','打表.bat','Program.cs','WorkbookInput.cs','lib') {
        Copy-Item -LiteralPath (Join-Path $toolRoot $inputFile) -Destination $scratch -Recurse
    }
    & $build
    if ($LASTEXITCODE -ne 0) { throw "Tool build failed with exit code $LASTEXITCODE" }
    & $exe 打表 --input $fixture --code-out $codeOut --data-out $dataOut --namespace Nova.Tests.Generated.Config --filter c --encoding utf8 --unique-index
    if ($LASTEXITCODE -ne 0) { throw "Fixture generation failed with exit code $LASTEXITCODE" }

    $jsonPath = Join-Path $dataOut 'Item.json'
    $json = Get-Content -LiteralPath $jsonPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($json.rows.Count -ne 2) { throw "Expected two JSON rows, got $($json.rows.Count)" }
    if ($json.rows[0].id -ne 1001) { throw 'Integer JSON normalization failed.' }
    if ($json.rows[0].tags.Count -ne 3 -or $json.rows[0].tags[2] -ne 3) { throw 'Array conversion failed.' }
    if ($json.rows[0].name -notmatch ',') { throw 'Quoted CSV field was not preserved.' }
    if ([int][char]$json.rows[0].name[0] -lt 128) { throw 'UTF-8 text was not preserved.' }

    $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
    $generated = Join-Path $codeOut 'ItemConfigRow.g.cs'
    $compiled = Join-Path $temp 'GeneratedRows.dll'
    & $csc /nologo /target:library /out:$compiled $generated
    if ($LASTEXITCODE -ne 0) { throw 'Generated C# did not compile.' }

    $gameScheme = [IO.File]::ReadAllText((Join-Path $codeOut 'GameScheme.g.cs'))
    foreach ($apiPattern in @(
        'public interface Igamescheme',
        'public sealed class Cgamescheme : Igamescheme',
        'ItemConfigRow Item\(int iIndex\)',
        'int Item_nums\(\)',
        'ItemConfigRow Item_0\(int id\)',
        'new ConfigCompositeKey\(row\.id\)',
        'TryGetValue\(new ConfigCompositeKey\(id\)')) {
        if ($gameScheme -notmatch $apiPattern) { throw "Generated game-scheme API is missing '$apiPattern'." }
    }
    $configApiStub = Join-Path $temp 'ConfigApiStub.cs'
    @'
using System;
using System.Collections.Generic;
namespace UnityEngine {
    public sealed class TextAsset { public string text; }
    public static class Resources { public static T Load<T>(string path) where T : class { return null; } }
}
namespace Nova.Framework.Data {
    public sealed class ConfigCompositeKey { public ConfigCompositeKey(params object[] values) { } }
    public sealed class ConfigService {
        public bool TryGetRows<T>(string name, out IReadOnlyList<T> rows) where T : class { rows = null; return false; }
        public void RegisterJsonByKey<T>(string name, UnityEngine.TextAsset asset, Func<T, object> keySelector, bool uniqueIndex) where T : class { }
        public void RegisterCompositeJson<T>(string name, UnityEngine.TextAsset asset, Func<T, ConfigCompositeKey> keySelector, bool uniqueIndex) where T : class { }
    }
}
'@ | Set-Content -LiteralPath $configApiStub -Encoding UTF8
    $compiledFacade = Join-Path $temp 'GeneratedGameScheme.dll'
    & $csc /nologo /target:library /out:$compiledFacade $configApiStub $generated (Join-Path $codeOut 'GameScheme.g.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Generated game-scheme facade did not compile against the Nova config API shape.' }

    $indexCsv = Join-Path $temp 'IndexFixture.csv'
    @('{name}id,level,label',
      '{type}int32,int32,string',
      '{index}1,,',
      '{index}1,1,',
      '10,1,first',
      '10,2,second') | Set-Content -LiteralPath $indexCsv -Encoding UTF8
    $indexCodeOut = Join-Path $temp 'IndexCode'
    $indexDataOut = Join-Path $temp 'IndexData'
    & $exe 打表 --input $indexCsv --code-out $indexCodeOut --data-out $indexDataOut --namespace Nova.Generated.Config --encoding utf8
    if ($LASTEXITCODE -ne 0) { throw 'Multiple index rows did not generate.' }
    $indexScheme = [IO.File]::ReadAllText((Join-Path $indexCodeOut 'GameScheme.g.cs'))
    foreach ($indexPattern in @(
        'IndexFixtureConfigRow IndexFixture_0\(int id\)',
        'IndexFixtureConfigRow IndexFixture_1\(int id, int level\)',
        'new ConfigCompositeKey\(row\.id, row\.level\)',
        'new ConfigCompositeKey\(id, level\)')) {
        if ($indexScheme -notmatch $indexPattern) { throw "Multiple-index API is missing '$indexPattern'." }
    }
    $indexRow = Join-Path $indexCodeOut 'IndexFixtureConfigRow.g.cs'
    $compiledIndexFacade = Join-Path $temp 'GeneratedIndexGameScheme.dll'
    & $csc /nologo /target:library /out:$compiledIndexFacade $configApiStub $indexRow (Join-Path $indexCodeOut 'GameScheme.g.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Generated multi-index game-scheme facade did not compile.' }

    $collisionCsv = Join-Path $temp 'IndexLocalCollision.csv'
    @('{name}index,row,value',
      '{type}int32,int32,string',
      '{index}1,,',
      '{index},1,',
      '10,2,collision-check') | Set-Content -LiteralPath $collisionCsv -Encoding UTF8
    $collisionCode = Join-Path $temp 'CollisionCode'
    $collisionData = Join-Path $temp 'CollisionData'
    & $exe 打表 --input $collisionCsv --code-out $collisionCode --data-out $collisionData --namespace Nova.Generated.Config
    if ($LASTEXITCODE -ne 0) { throw 'Index columns named index and row did not generate.' }
    $collisionScheme = [IO.File]::ReadAllText((Join-Path $collisionCode 'GameScheme.g.cs'))
    if ($collisionScheme -notmatch 'IndexLocalCollisionConfigRow IndexLocalCollision_0\(int index\)' -or
        $collisionScheme -notmatch 'IndexLocalCollisionConfigRow IndexLocalCollision_1\(int row\)') {
        throw 'Generated query methods did not preserve reserved local-collision parameter names.'
    }
    $collisionFacade = Join-Path $temp 'GeneratedIndexLocalCollision.dll'
    & $csc /nologo /target:library /out:$collisionFacade $configApiStub (Join-Path $collisionCode 'IndexLocalCollisionConfigRow.g.cs') (Join-Path $collisionCode 'GameScheme.g.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Generated facade with index and row key parameters did not compile.' }

    $arrayCsv = Join-Path $temp 'ArrayMarkers.csv'
    @('{name}id,csValues,scValues,plainValue',
      '{type}int32,int32,int32,int32',
      '{array},cs,sc,c',
      '{arraytype},int32,int32,',
      '{index}1,,,',
      '1,2#3,4#5,6') | Set-Content -LiteralPath $arrayCsv -Encoding UTF8
    $arrayDataOut = Join-Path $temp 'ArrayData'
    & $exe 打表 --input $arrayCsv --code-out (Join-Path $temp 'ArrayCode') --data-out $arrayDataOut --namespace Nova.Generated.Config
    if ($LASTEXITCODE -ne 0) { throw 'Compatibility cs/sc array markers did not generate.' }
    $arrayRows = Get-Content -LiteralPath (Join-Path $arrayDataOut 'ArrayMarkers.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($arrayRows.rows[0].csValues.Count -ne 2 -or $arrayRows.rows[0].scValues[1] -ne 5 -or $arrayRows.rows[0].plainValue -ne 6) {
        throw 'Legacy cs/sc array markers or scalar fallback did not preserve values.'
    }

    $duplicateCsv = Join-Path $temp 'Duplicate.csv'
    @('{name}id,name','{type}int32,string','{index}1,','1,one','+001,two') | Set-Content -LiteralPath $duplicateCsv -Encoding UTF8
    $outputs = @('--code-out', $codeOut, '--data-out', $dataOut)
    Assert-NovaGenerationFails ($outputs + @('--input', $duplicateCsv, '--unique-index')) 'duplicate index value'
    Assert-NovaGenerationFails ($outputs + @('--input', $duplicateCsv, '--unique-index-tables', 'Duplicate')) 'duplicate index value'
    Assert-NovaGenerationFails ($outputs + @('--input', $fixture, '--unique-index-tables', 'MissingTable')) 'not part of the current input'

    $invalidIndexCsv = Join-Path $temp 'InvalidIndex.csv'
    @('{name}enabled','{type}bool','{index}1','true') | Set-Content -LiteralPath $invalidIndexCsv -Encoding UTF8
    Assert-NovaGenerationFails ($outputs + @('--input', $invalidIndexCsv)) 'index type must be string'
    $noIndexCsv = Join-Path $temp 'NoKey.csv'
    @('{name}label','{type}string','one','one') | Set-Content -LiteralPath $noIndexCsv -Encoding UTF8
    Assert-NovaGenerationFails ($outputs + @('--input', $noIndexCsv, '--unique-index')) 'no index'
    Assert-NovaGenerationFails ($outputs + @('--input', $noIndexCsv, '--unique-index-tables', 'NoKey')) 'no index'
    $sameDir = Join-Path $temp 'SameOutputs'
    Assert-NovaGenerationFails @('--input', $fixture, '--code-out', $sameDir, '--data-out', $sameDir) 'code-out|data-out|director'
    if ((Test-Path -LiteralPath $sameDir) -and (Get-ChildItem -LiteralPath $sameDir -File)) {
        throw 'Output path validation ran too late and left files behind.'
    }

    $listInput = Join-Path $temp 'ListInput'
    $listConfigDir = Join-Path $temp 'ListConfig'
    $listCodeOut = Join-Path $temp 'ListCode'
    $listDataOut = Join-Path $temp 'ListData'
    New-Item -ItemType Directory -Path $listInput, $listConfigDir | Out-Null
    $listItemCsv = Join-Path $listInput 'ListItem.csv'
    $staleCsv = Join-Path $listInput 'RemovedLater.csv'
    @('{name}id,name','{type}int32,string','{index}1,','7,before-refresh') | Set-Content -LiteralPath $listItemCsv -Encoding UTF8
    @('{name}id,name','{type}int32,string','{index}1,','8,remove-me') | Set-Content -LiteralPath $staleCsv -Encoding UTF8
    $listFile = Join-Path $listConfigDir 'tables.txt'
    @('..\ListInput\ListItem.csv','..\ListInput\RemovedLater.csv') | Set-Content -LiteralPath $listFile -Encoding UTF8
    $listArgs = @('--list-file', $listFile, '--code-out', $listCodeOut, '--data-out', $listDataOut,
                  '--namespace', 'Nova.Generated.Config', '--encoding', 'utf8')
    & $exe 打表 @listArgs
    if ($LASTEXITCODE -ne 0) { throw 'Relative table-list generation failed.' }
    if (-not (Test-Path -LiteralPath (Join-Path $listDataOut 'RemovedLater.json'))) { throw 'Table-list generation did not produce all listed tables.' }

    $manualCode = Join-Path $listCodeOut 'Manual.g.cs'
    $manualData = Join-Path $listDataOut 'Manual.json'
    [IO.File]::WriteAllText($manualCode, '// hand-written')
    [IO.File]::WriteAllText($manualData, '{"keep":true}')
    $lastGood = Get-NovaOutputSnapshot @($listCodeOut, $listDataOut)
    # A compatibility call must reproduce the same bytes as the Chinese command.
    & $exe generate @listArgs
    if ($LASTEXITCODE -ne 0 -or (Get-NovaOutputSnapshot @($listCodeOut, $listDataOut)) -cne $lastGood) {
        throw 'Rebuilding the same input changed output files or manifests.'
    }

    # Change the first table, then fail on a later table. No partial writes or stale cleanup.
    @('{name}id,name','{type}int32,string','{index}1,','7,after-refresh') | Set-Content -LiteralPath $listItemCsv -Encoding UTF8
    @('..\ListInput\ListItem.csv','..\Duplicate.csv') | Set-Content -LiteralPath $listFile -Encoding UTF8
    Assert-NovaGenerationFails ($listArgs + '--unique-index') 'duplicate index value'
    if ((Get-NovaOutputSnapshot @($listCodeOut, $listDataOut)) -cne $lastGood) {
        throw 'Failed refresh changed previously generated files or manifests.'
    }

    @('..\ListInput\ListItem.csv') | Set-Content -LiteralPath $listFile -Encoding UTF8
    & $exe 打表 @listArgs
    if ($LASTEXITCODE -ne 0) { throw 'Repeated table-list generation failed.' }
    $refreshed = Get-Content -LiteralPath (Join-Path $listDataOut 'ListItem.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($refreshed.rows.Count -ne 1 -or $refreshed.rows[0].name -ne 'after-refresh') { throw 'Repeated table-list generation did not overwrite the prior JSON.' }
    if (Test-Path -LiteralPath (Join-Path $listDataOut 'RemovedLater.json')) { throw 'Removed table JSON was not pruned using the generated manifest.' }
    if (Test-Path -LiteralPath (Join-Path $listCodeOut 'RemovedLaterConfigRow.g.cs')) { throw 'Removed table DTO was not pruned using the generated manifest.' }
    if ([IO.File]::ReadAllText($manualCode) -cne '// hand-written' -or [IO.File]::ReadAllText($manualData) -cne '{"keep":true}') {
        throw 'Generation changed files outside the previous manifests.'
    }

    $workbook = Join-Path $listInput 'VisibleTable.xlsx'
    New-NovaWorkbookFixture $workbook
    @('{name}id,name','{type}int32,string','{index}1,','9,stale') | Set-Content -LiteralPath (Join-Path $listInput 'VisibleTable.csv') -Encoding UTF8
    @('..\ListInput\VisibleTable.xlsx') | Set-Content -LiteralPath $listFile -Encoding UTF8
    & $exe 打表 @listArgs --unique-index --filter c
    if ($LASTEXITCODE -ne 0) { throw 'Failed to read the first visible XLSX sheet with the last index row.' }
    $sheet = Get-Content -LiteralPath (Join-Path $listDataOut 'VisibleTable.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($sheet.rows.Count -ne 2 -or $sheet.rows[0].bucket -ne 6 -or $sheet.rows[0].entryKey -ne 21 -or $sheet.rows[1].entryKey -ne 22) {
        throw 'Workbook data must take precedence over an existing sibling CSV.'
    }
    $sheetCode = [IO.File]::ReadAllText((Join-Path $listCodeOut 'VisibleTableConfigRow.g.cs'))
    if ($sheetCode -notmatch '<summary>Bucket label</summary>' -or
        [regex]::Matches($sheetCode, '<remarks>Index field').Count -ne 2 -or
        $sheetCode -notmatch '</remarks>\s+public int entryKey;') {
        throw 'Generated row type must preserve both {index} fields and the {decs} descriptions.'
    }

    # An XLS list entry may point to an exported CSV when the workbook is absent.
    $excelCsv = Join-Path $listInput 'ExcelExport.csv'
    @('{name}id,name','{type}int32,string','{index}1,','9,exported') | Set-Content -LiteralPath $excelCsv -Encoding UTF8
    @('..\ListInput\ExcelExport.xls') | Set-Content -LiteralPath $listFile -Encoding UTF8
    & $exe 打表 @listArgs
    if ($LASTEXITCODE -ne 0) { throw 'Table-list generation did not resolve a sibling CSV export for an .xls entry.' }
    if (-not (Test-Path -LiteralPath (Join-Path $listDataOut 'ExcelExport.json'))) { throw 'Sibling CSV export was not generated for the .xls list entry.' }

    @('..\ListInput\MissingExport.xls') | Set-Content -LiteralPath $listFile -Encoding UTF8
    Assert-NovaGenerationFails $listArgs 'no sibling CSV export was found'

    $duplicateListedCsv = Join-Path $listInput 'DuplicateListed.csv'
    @('{name}id,name','{type}int32,string','{index}1,','1,first','1,second') | Set-Content -LiteralPath $duplicateListedCsv -Encoding UTF8
    @('..\ListInput\ListItem.csv','..\ListInput\DuplicateListed.csv') | Set-Content -LiteralPath $listFile -Encoding UTF8
    & $exe 打表 @listArgs --unique-index-tables ListItem
    if ($LASTEXITCODE -ne 0) { throw 'Per-table unique validation rejected a duplicate in a table that was not selected for uniqueness.' }
    $duplicateRows = Get-Content -LiteralPath (Join-Path $listDataOut 'DuplicateListed.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($duplicateRows.rows.Count -ne 2 -or $duplicateRows.rows[0].name -cne 'first' -or $duplicateRows.rows[1].name -cne 'second') {
        throw 'A non-unique table must retain all matching rows in source order.'
    }

    $usage = & $exe --help
    if ($LASTEXITCODE -ne 0 -or $usage[0] -notmatch 'NovaDataTool\.exe 打表 ') {
        throw 'CLI help did not advertise the Chinese command.'
    }
    $launcher = Join-Path $scratch '打表.bat'
    & $launcher --input $fixture --code-out $codeOut --data-out $dataOut --validate-only
    if ($LASTEXITCODE -ne 0) { throw 'The Chinese batch entry failed.' }

    Write-Output 'PASS NovaDataTool 打表, compatibility generate, Unity fixture parity, JSON, arrays, C# compile, unique indexes, repeated and failed refresh, manifest cleanup, input list, XLSX priority and CSV fallback.'
}
finally {
    if (Test-Path -LiteralPath $temp) {
        $resolved = (Resolve-Path -LiteralPath $temp).Path
        if ((Split-Path $resolved -Parent) -ne (Resolve-Path $env:TEMP).Path) { throw "Unexpected test path: $resolved" }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
