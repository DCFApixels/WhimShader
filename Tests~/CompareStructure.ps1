# PowerShell 7. Compare matched runs of WhimShaderChecks.Structure.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Before,
    [Parameter(Mandatory)][string]$After
)
$ErrorActionPreference = 'Stop'
$a = Get-Content -LiteralPath $Before -Raw | ConvertFrom-Json
$b = Get-Content -LiteralPath $After -Raw | ConvertFrom-Json
foreach ($key in 'unity','gpu','dpi','nodes','repeats') {
    if (!$a.$key -or $a.$key -cne $b.$key) { throw "Different fixture or environment ($key)." }
}
$scenarios = 'start','add','insert','delete','replace','undo','redo','duplicate20','paste'
if ($a.samples.Count -ne $a.repeats * $scenarios.Count -or $b.samples.Count -ne $a.samples.Count) {
    throw 'Missing or extra structural edits.'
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
foreach ($scenario in $scenarios) {
    $old = @($a.samples | Where-Object { $_.scenario -eq $scenario })
    $new = @($b.samples | Where-Object { $_.scenario -eq $scenario })
    $row = [ordered]@{Nodes = $a.nodes; Scenario = $scenario}
    foreach ($key in 'editMs','syncMs','updateMs','finalMs','readyMs','views','dependencies','builds','raw','display') {
        $row[$key + 'Before'] = Get-StructureMedian $old.$key
        $row[$key + 'After'] = Get-StructureMedian $new.$key
    }
    [pscustomobject]$row
}
