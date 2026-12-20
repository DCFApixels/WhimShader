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
function Assert-InvalidLightReport([scriptblock]$Edit, [string]$Expected) {
    $record = Get-Content -LiteralPath $source -Raw | ConvertFrom-Json
    & $Edit $record
    [IO.File]::WriteAllText($target, ($record | ConvertTo-Json -Depth 8 -Compress))
    try { $null = & $compare -Before $source -After $target }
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
    'Passed 7 offline Light report checks.'
} finally {
    [IO.File]::Delete($source)
    [IO.File]::Delete($target)
}
