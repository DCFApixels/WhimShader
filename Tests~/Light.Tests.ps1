# Offline report checks. Never invokes the launcher, Unity or any GPU counters.
$ErrorActionPreference = 'Stop'
$compare = Join-Path $PSScriptRoot 'CompareStructure.ps1'
$rows = @('start')
foreach ($edit in 'value','move','wire','delete') {
    foreach ($step in 'edit','undo','redo') { $rows += "$edit.$step" }
}
$fixture = @{
    profile = 'Light'; complete = $true; unity = 'fixture'; gpu = 'fixture'; dpi = 1; nodes = 32; repeats = 1
    ui = @(foreach ($name in 'panZoom','hover','tabDrag','switch','search') {
        @{ name = $name; cpu = @(1,3); turns = @(2,4); rawMs = 0; displayMs = 0; generateMs = 0 }
    })
    samples = @(foreach ($name in $rows) {
        $visible = if ($name -in 'delete.edit','delete.redo') { 4 } else { 5 }
        @{
            scenario = $name; run = 0; edges = 10; properties = 2
            pixels = @('a' * 64) * ($visible + 1); memory = @{ visible = $visible }
            editMs = 1; syncMs = 2; updateMs = 1; finalMs = 3; readyMs = 4; views = 1; dependencies = 0
            builds = 1; raw = 1; display = 1; modelMs = 0; graphViewMs = 0; panelsMs = 0; previewsMs = 0
            rebuilds = 0; generations = 1
        }
    })
}
$source = [IO.Path]::GetTempFileName()
$target = [IO.Path]::GetTempFileName()
function Assert-InvalidLightReport([scriptblock]$Edit, [string]$Expected, [switch]$CheckImportWork) {
    $record = Get-Content -LiteralPath $source -Raw | ConvertFrom-Json
    & $Edit $record
    [IO.File]::WriteAllText($target, ($record | ConvertTo-Json -Depth 8 -Compress))
    try { $null = & $compare -Before $source -After $target -CheckImportWork:$CheckImportWork }
    catch {
        if ($_.Exception.Message -notlike "$Expected*") { throw }
        return
    }
    throw "Accepted invalid report ($Expected)."
}
try {
    [IO.File]::WriteAllText($source, ($fixture | ConvertTo-Json -Depth 8 -Compress))
    $result = @(& $compare -Before $source -After $source)
    if ($result.Count -ne 18 -or $result[0].editMsBefore -ne 2 -or $result[-1].Scenario -ne 'delete.redo') {
        throw 'Missing UI or edit samples.'
    }
    Assert-InvalidLightReport { param($r) $r.complete = $false } 'Incomplete checkpoint'
    Assert-InvalidLightReport { param($r) $r.profile = 'History' } 'Light requires'
    Assert-InvalidLightReport { param($r) $r.ui[1].rawMs = 1 } 'Invalid UI'
    Assert-InvalidLightReport { param($r) $r.samples[-1].memory.visible++ } 'Wrong visible'
    Assert-InvalidLightReport { param($r) $r.samples[3].pixels[0] = 'b' * 64 } 'Raw or display'
    Assert-InvalidLightReport { param($r) $r.samples[2].scenario = 'value.redo' } 'Different graph'
    $fixture.hlsl = @{
        discovery = @{ tagged = 3; repeatedReads = 0 }
        samples = @(foreach ($step in 'edit','undo','redo') {
            $sample = $fixture.samples[-1].Clone()
            $sample.scenario = "hlsl.$step"
            $sample.pixels = $sample.pixels.Clone()
            if ($step -ne 'undo') { $sample.pixels[1] = 'b' * 64 }
            $sample
        })
    }
    [IO.File]::WriteAllText($target, ($fixture | ConvertTo-Json -Depth 8 -Compress))
    if (@(& $compare -Before $source -After $target).Count -ne 18) { throw 'Old Light baseline rejected.' }
    [IO.File]::Copy($target, $source, $true)
    if (@(& $compare -Before $source -After $target).Count -ne 21) { throw 'Missing HLSL samples.' }
    Assert-InvalidLightReport { param($r) $r.hlsl.discovery.repeatedReads++ } 'Invalid HLSL'
    Assert-InvalidLightReport { param($r) $r.hlsl.samples[-1].pixels[1] = 'c' * 64 } 'Invalid HLSL'
    Assert-InvalidLightReport { param($r) $r | Add-Member -NotePropertyName mixedHistory -NotePropertyValue $false } 'Incomplete mixed'
    $fixture.alternating = @(foreach ($i in 0..3) {
        $sample = $fixture.samples[-1].Clone()
        $sample.scenario = "alternate.$i"
        $sample.pixels = $sample.pixels.Clone()
        if ($i % 2 -eq 0) { $sample.pixels[0] = 'c' * 64 }
        $sample
    })
    [IO.File]::WriteAllText($target, ($fixture | ConvertTo-Json -Depth 8 -Compress))
    if (@(& $compare -Before $source -After $target).Count -ne 21) { throw 'Earlier HLSL report rejected.' }
    [IO.File]::Copy($target, $source, $true)
    if (@(& $compare -Before $source -After $target).Count -ne 25) { throw 'Missing alternating samples.' }
    Assert-InvalidLightReport { param($r) $r.alternating = @() } 'Invalid alternating wire sequence'
    Assert-InvalidLightReport { param($r) $r.alternating[2].pixels[1] = 'd' * 64 } 'Invalid alternating wire sample'
    Assert-InvalidLightReport { param($r) $r.alternating[3].pixels[0] = 'c' * 64 } 'Invalid alternating wire sample'
    $fixture.imports = @(foreach ($step in 'unrelated','direct','nested','detach','idle','restore') {
        $sample = $fixture.hlsl.samples[-1].Clone()
        $sample.scenario = "imports.$step"
        $sample.pixels = $sample.pixels.Clone()
        if ($step -in 'unrelated','idle') { $sample.generations = $sample.builds = $sample.raw = $sample.display = 0 }
        if ($step -in 'direct','restore') { $sample.pixels[1] = 'c' * 64 }
        if ($step -in 'detach','idle') { $sample.pixels[1] = 'a' * 64 }
        $sample
    })
    [IO.File]::WriteAllText($target, ($fixture | ConvertTo-Json -Depth 8 -Compress))
    if (@(& $compare -Before $source -After $target).Count -ne 25) { throw 'Earlier alternating report rejected.' }
    [IO.File]::Copy($target, $source, $true)
    if (@(& $compare -Before $source -After $target -CheckImportWork).Count -ne 31) { throw 'Missing include samples.' }
    Assert-InvalidLightReport { param($r) $r.imports = $r.imports[0..4] } 'Invalid include sequence'
    Assert-InvalidLightReport { param($r) $r.imports[1].pixels[0] = 'd' * 64 } 'Invalid include preview'
    Assert-InvalidLightReport { param($r) $r.imports[2].pixels[1] = 'c' * 64 } 'Incorrect pixels'
    Assert-InvalidLightReport { param($r) $r.imports[4].pixels[1] = 'd' * 64 } 'Incorrect pixels'
    Assert-InvalidLightReport { param($r) $r.imports[-1].pixels[1] = 'b' * 64 } 'Incorrect pixels'
    Assert-InvalidLightReport { param($r) $r.imports[0].builds = 1 } 'Unexpected preview work' -CheckImportWork
    Assert-InvalidLightReport { param($r) $r.imports[1].raw = 5 } 'Unexpected preview work' -CheckImportWork
    Assert-InvalidLightReport { param($r) $r.imports[4].generations = 1 } 'Unexpected preview work' -CheckImportWork
    $fixture.reconnect = @(foreach ($pair in '0.global','1.selective','2.selective','3.global','warm') {
        foreach ($step in 'detach','idle','restore') {
            if ($pair -eq 'warm' -and $step -eq 'idle') { continue }
            $index = if ($step -ne 'restore') { 3 } elseif ($pair -match '^[02]') { 2 } else { 1 }
            $sample = $fixture.imports[$index].Clone()
            $sample.scenario = "reconnect.$pair.$step"
            $sample.renderedMs = 3
            $sample.stages = @{ handoffMs = 2 }
            if ($step -eq 'idle') { $sample.builds = if ($pair -like '*.global') { 5 } else { 0 } }
            if ($pair -eq 'warm') { $sample.builds = 0 }
            $sample
        }
    })
    [IO.File]::WriteAllText($target, ($fixture | ConvertTo-Json -Depth 8 -Compress))
    if (@(& $compare -Before $source -After $target).Count -ne 31) { throw 'Earlier import report rejected.' }
    [IO.File]::Copy($target, $source, $true)
    $rows = @(& $compare -Before $source -After $target -CheckImportWork)
    if ($rows.Count -ne 45 -or $rows[-1].renderedMsAfter -ne 3 -or $rows[-1].pollLagMsAfter -ne 1 -or
        $rows[-1].handoffMsAfter -ne 2) { throw 'Invalid reconnect result.' }
    Assert-InvalidLightReport { param($r) $r.reconnect = $r.reconnect[0..12] } 'Invalid reconnect sequence'
    Assert-InvalidLightReport { param($r) $r.reconnect[5].pixels[1] = 'b' * 64 } 'Incorrect reconnect pixels'
    Assert-InvalidLightReport { param($r) $r.reconnect[4].builds = 1 } 'Unexpected reconnect builds' -CheckImportWork
    Assert-InvalidLightReport { param($r) $r.reconnect[-1].builds = 1 } 'Unexpected reconnect builds' -CheckImportWork
    Assert-InvalidLightReport { param($r) $r.reconnect[2].renderedMs = 6 } 'Invalid reconnect timing'
    'Passed 34 offline Light report checks.'
} finally {
    [IO.File]::Delete($source)
    [IO.File]::Delete($target)
}
