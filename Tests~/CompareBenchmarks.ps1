# PowerShell 7. Both reports must come from the same fixture, seed and editor environment.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Before,
    [Parameter(Mandatory)][string]$After
)
$ErrorActionPreference = 'Stop'
function Read-BenchmarkReport([string]$Path) {
    $report = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json -AsHashtable -Depth 100
    # Only the destination of the temporary graph differs between otherwise identical requests.
    $report.graphRequest.Remove('path')
    return $report
}
$left = Read-BenchmarkReport $Before
$right = Read-BenchmarkReport $After
foreach ($key in 'unity','api','gpu','pixelsPerPoint','width','height','seed','repeats','branches','nodes','edges','parameters','eligiblePreviews') {
    if ($left.environment[$key] -cne $right.environment[$key]) { throw "Incompatible environment ($key)." }
}
if (($left.graphRequest | ConvertTo-Json -Compress -Depth 100) -cne ($right.graphRequest | ConvertTo-Json -Compress -Depth 100)) {
    throw 'Graph requests differ.'
}
if (!$left.samples.Count -or $left.samples.Count -ne $right.samples.Count) { throw 'Different sample counts or missing samples.' }
$hashes = 0
for ($i = 0; $i -lt $left.samples.Count; $i++) {
    $a = $left.samples[$i]
    $b = $right.samples[$i]
    foreach ($field in 'scenario','detail','visible','finalHash','editedHash') {
        if ($a[$field] -cne $b[$field]) { throw "Sample $i ($($a.scenario)) differs in $field." }
    }
    if ([int]$a.edits -ne [int]$b.edits) { throw "Sample $i uses different input counts." }
    if ($a.edits -and ($a.edits -ne 30 -or !$a.nodeHashes -or $a.nodeHashes.Count -ne $a.visible)) {
        throw "Incomplete burst $i."
    }
    if ($a.nodeHashes.Count -ne $b.nodeHashes.Count) { throw "Sample $i has different preview counts." }
    for ($n = 0; $n -lt $a.nodeHashes.Count; $n++) {
        if (!$a.nodeHashes[$n] -or $a.nodeHashes[$n] -cne $b.nodeHashes[$n]) {
            throw "Sample $i ($($a.scenario)) differs on node $n."
        }
        $hashes++
    }
    if ($a.finalHash) { $hashes++ }
    if ($a.editedHash) { $hashes++ }
}
if (!$hashes) { throw 'No pixels were checked.' }
Write-Information "$hashes matching pixel hashes" -InformationAction Continue
foreach ($a in $left.summary) {
    $b = $right.summary | Where-Object { $_.scenario -eq $a.scenario }
    [pscustomobject]@{
        Scenario = $a.scenario
        Runs = $a.runs
        ActionBefore = $a.action.p50
        ActionAfter = $b.action.p50
        UpdateBefore = $a.update.p50
        UpdateAfter = $b.update.p50
        FinalBefore = $a.final.p50
        FinalAfter = $b.final.p50
        FinalP95Before = $a.final.p95
        FinalP95After = $b.final.p95
        EditedBefore = $a.edited.p50
        EditedAfter = $b.edited.p50
        GapBefore = $a.maxGapMs
        GapAfter = $b.maxGapMs
        MaxUpdateBefore = $a.maxUpdateMs
        MaxUpdateAfter = $b.maxUpdateMs
        AllBefore = $a.all.p50
        AllAfter = $b.all.p50
        TailBefore = $a.all.p95
        TailAfter = $b.all.p95
        RawBefore = $a.raw
        RawAfter = $b.raw
        NativeBefore = $a.nativeDraws
        NativeAfter = $b.nativeDraws
        BuildsBefore = $a.nativeBuilds + $a.ownedBuilds
        BuildsAfter = $b.nativeBuilds + $b.ownedBuilds
    }
}
