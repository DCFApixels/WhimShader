# PowerShell 7. Compare matched runs of Structure, Light or History.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Before,
    [Parameter(Mandatory)][string]$After
)
$ErrorActionPreference = 'Stop'
$a = Get-Content -LiteralPath $Before -Raw | ConvertFrom-Json
$b = Get-Content -LiteralPath $After -Raw | ConvertFrom-Json
if ($a.complete -eq $false -or $b.complete -eq $false) { throw 'Incomplete checkpoint. Finish the run before comparing.' }
if (($a.profile -eq 'Light') -ne ($b.profile -eq 'Light')) { throw 'Light requires a matching Light report.' }
if ($a.profile -eq 'Light') {
    $ui = 'panZoom','hover','tabDrag','switch','search'
    foreach ($record in $a,$b) {
        if ($record.complete -ne $true -or $record.nodes -ne 32 -or $record.repeats -ne 1 -or
            $record.ui.Count -ne $ui.Count -or $record.samples[1].scenario -cne 'value.edit') { throw 'Invalid Light report.' }
        for ($i = 0; $i -lt $ui.Count; $i++) {
            $item = $record.ui[$i]
            if ($item.name -cne $ui[$i] -or $item.cpu.Count -ne 2 -or $item.turns.Count -ne 2 -or
                $item.rawMs -ne 0 -or $item.displayMs -ne 0 -or $item.generateMs -ne 0) { throw "Invalid UI measurement $i." }
        }
        foreach ($sample in $record.samples) {
            $expected = if ($sample.scenario -in 'delete.edit','delete.redo') { 4 } else { 5 }
            if ($sample.memory.visible -ne $expected -or $sample.pixels.Count -ne $expected + 1) {
                throw "Wrong visible preview count for $($sample.scenario)."
            }
        }
        if ($null -ne $record.hlsl) {
            if ($record.mixedHistory -eq $false) { throw 'Incomplete mixed Undo verification.' }
            $probe = $record.hlsl.samples
            if ($record.hlsl.discovery.tagged -ne 3 -or $record.hlsl.discovery.repeatedReads -ne 0 -or
                $probe.Count -ne 3 -or ($probe.scenario -join ',') -cne 'hlsl.edit,hlsl.undo,hlsl.redo' -or
                ($probe[0].pixels -join '') -cne ($probe[2].pixels -join '') -or
                ($probe[1].pixels -join '') -cne ($record.samples[-1].pixels -join '') -or
                ($probe[0].pixels -join '') -ceq ($probe[1].pixels -join '') -or
                $probe[0].pixels[0] -cne $probe[1].pixels[0]) { throw 'Invalid HLSL history or catalog report.' }
            foreach ($sample in $probe) {
                if ($sample.memory.visible -ne 4 -or $sample.pixels.Count -ne 5 -or
                    @($sample.pixels -cnotmatch '^[0-9a-f]{64}$').Count) { throw 'Invalid HLSL preview sample.' }
            }
        }
    }
}
foreach ($key in 'unity','gpu','dpi','nodes','repeats') {
    if (!$a.$key -or $a.$key -cne $b.$key) { throw "Different fixture or environment ($key)." }
}
$scenarios = 'start','add','insert','delete','replace','undo','redo','duplicate20','paste'
$metrics = 'editMs','syncMs','updateMs','finalMs','readyMs','views','dependencies','builds','raw','display'
if ($a.samples[1].scenario -ceq 'value.edit') {
    $scenarios = @('start')
    $edits = @('value','move','wire','delete')
    if ($a.profile -ne 'Light') { $edits += 'other' }
    foreach ($edit in $edits) {
        foreach ($step in 'edit','undo','redo') { $scenarios += "$edit.$step" }
    }
    $metrics += 'modelMs','graphViewMs','panelsMs','previewsMs','rebuilds','generations'
}
if ($a.samples.Count -ne $a.repeats * $scenarios.Count -or $b.samples.Count -ne $a.samples.Count) {
    throw 'Missing or extra structural edits.'
}
# Earlier Light builds predate the HLSL probe. Keep the original 13 samples
# comparable and compare the additional cycle when both reports have it.
if ($a.profile -eq 'Light' -and $null -ne $a.hlsl -and $null -ne $b.hlsl) {
    $scenarios += 'hlsl.edit','hlsl.undo','hlsl.redo'
    $a.samples += $a.hlsl.samples
    $b.samples += $b.hlsl.samples
}
$hashes = 0
for ($i = 0; $i -lt $a.samples.Count; $i++) {
    $x = $a.samples[$i]
    $y = $b.samples[$i]
    if ($x.scenario -cne $scenarios[$i % $scenarios.Count] -or $x.run -ne [Math]::Floor($i / $scenarios.Count) -or
        $x.scenario -cne $y.scenario -or $x.run -ne $y.run -or $x.edges -ne $y.edges -or
        $x.properties -ne $y.properties -or !$x.pixels.Count -or $x.pixels.Count -ne $y.pixels.Count) {
        throw "Different graph or viewport at sample $i."
    }
    for ($n = 0; $n -lt $x.pixels.Count; $n++) {
        if ($x.pixels[$n] -cnotmatch '^[0-9a-f]{64}$' -or $x.pixels[$n] -cne $y.pixels[$n]) {
            throw "Raw or display pixels differ at sample $i ($($x.scenario)), preview $n."
        }
        $hashes += 2
    }
}

function Get-StructureMedian($Values) {
    $sorted = @($Values | Sort-Object)
    $hi = [math]::Floor($sorted.Count / 2)
    $lo = [math]::Floor(($sorted.Count - 1) / 2)
    return [math]::Round(($sorted[$lo] + $sorted[$hi]) / 2, 2)
}
Write-Information "$($a.nodes) nodes, $hashes matching pixel hashes." -InformationAction Continue
if ($a.profile -eq 'Light') {
    for ($i = 0; $i -lt $ui.Count; $i++) {
        [pscustomobject]@{
            Nodes = $a.nodes; Scenario = 'ui.' + $ui[$i]
            editMsBefore = Get-StructureMedian $a.ui[$i].cpu
            editMsAfter = Get-StructureMedian $b.ui[$i].cpu
            readyMsBefore = Get-StructureMedian $a.ui[$i].turns
            readyMsAfter = Get-StructureMedian $b.ui[$i].turns
        }
    }
}
foreach ($scenario in $scenarios) {
    $old = @($a.samples | Where-Object { $_.scenario -eq $scenario })
    $new = @($b.samples | Where-Object { $_.scenario -eq $scenario })
    $row = [ordered]@{Nodes = $a.nodes; Scenario = $scenario}
    foreach ($key in $metrics) {
        $row[$key + 'Before'] = Get-StructureMedian $old.$key
        $row[$key + 'After'] = Get-StructureMedian $new.$key
    }
    [pscustomobject]$row
}
