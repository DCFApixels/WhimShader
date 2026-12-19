# PowerShell 7. Compare Workspace reports, including the return visit.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Before,
    [Parameter(Mandatory)][string]$After
)
$ErrorActionPreference = 'Stop'
$a = Get-Content -LiteralPath $Before -Raw | ConvertFrom-Json
$b = Get-Content -LiteralPath $After -Raw | ConvertFrom-Json
foreach ($key in 'unity','gpu','dpi','nodes','repeats') {
    if ($a.$key -cne $b.$key) { throw "Different fixture or environment ($key)." }
}
if (!$a.nodes -or $a.pages.Count -ne ($a.nodes / 20 + 1) -or $a.pages.Count -ne $b.pages.Count -or $b.leaked -ne 0) {
    throw 'Missing pages or retained resources.'
}
$hashes = 0
for ($i = 0; $i -lt $a.pages.Count; $i++) {
    $x = $a.pages[$i]
    $y = $b.pages[$i]
    if ($x.page -ne $y.page -or $x.memory.visible -ne $y.memory.visible -or
        $x.pixels.Count -ne (1 + $x.memory.visible) -or $x.pixels.Count -ne $y.pixels.Count) {
        throw "Different viewport at visit $i."
    }
    for ($n = 0; $n -lt $x.pixels.Count; $n++) {
        if ($x.pixels[$n].Length -ne 64 -or $x.pixels[$n] -cne $y.pixels[$n]) {
            throw "Raw or display pixels differ at visit $i, preview $n."
        }
        $hashes += 2
    }
}
function Get-MedianSample($Samples) {
    if (!$Samples.Count) { return }
    $sorted = @($Samples | Sort-Object)
    $hi = [math]::Floor($sorted.Count / 2)
    $lo = [math]::Floor(($sorted.Count - 1) / 2)
    return ($sorted[$lo] + $sorted[$hi]) / 2
}
function Get-TargetMiB($Report) {
    $memory = $Report.pages[-1].memory
    return [Math]::Round(($memory.native + $memory.owned) / 1MB, 2)
}
Write-Information "$hashes matching pixel hashes. Last page RT MiB $(Get-TargetMiB $a) -> $(Get-TargetMiB $b)" -InformationAction Continue
foreach ($x in $a.timings) {
    $y = $b.timings | Where-Object { $_.name -eq $x.name }
    if ($x.cpu.Count -ne $a.repeats -or $y.cpu.Count -ne $b.repeats) { throw "Missing actions for $($x.name)." }
    [pscustomobject]@{
        Scenario = $x.name
        ActionBeforeMs = Get-MedianSample $x.cpu
        ActionAfterMs = Get-MedianSample $y.cpu
        UpdateBeforeMs = Get-MedianSample $x.updateMs
        UpdateAfterMs = Get-MedianSample $y.updateMs
        AllocEventsBefore = $x.allocEventsPerAction
        AllocEventsAfter = $y.allocEventsPerAction
    }
}
