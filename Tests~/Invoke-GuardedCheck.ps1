#requires -Version 7.2
# Local Windows / NVIDIA runner. The default operation only reports headroom.
[CmdletBinding()]
param(
    [ValidateSet('Budget', 'Graph', 'Geometry', 'MasterStack', 'GeometryPrimitives', 'PassSwitch', 'PassSwitchScene', 'CustomPasses', 'CustomPassUI','ShaderSettings','Panels','ImportUI','BranchChoices', 'PassPreview','PassBranches','PassAuto','GraphImport','Fullscreen','LitImport','KeywordImport', 'Outline', 'Expansion', 'Reroute', 'Wires', 'Scheduler', 'NodeSettings','StageSettings','NodeOptions', 'Colors', 'Lighting', 'Light', 'History')][string]$Check = 'Budget',
    [ValidateSet(100, 300, 500)][int]$Nodes,
    [ValidatePattern('^[a-fA-F0-9]{32}$')][string]$Resume,
    [switch]$CompareReconnect
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'MemoryBudget.ps1')
if (($Check -eq 'History') -ne $PSBoundParameters.ContainsKey('Nodes')) {
    throw 'Only an explicit History check takes a graph size. Both -Check History and -Nodes are required.'
}
if ($Resume -and $Check -notin 'Light','History') { throw 'Only Light and History support checkpoints.' }
if ($CompareReconnect -and $Check -ne 'Light') { throw 'Reconnect comparison requires Light.' }
$project = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$monitorOnly = Test-Path -LiteralPath (Join-Path $project 'UserSettings/WhimShader.MemoryMonitorOnly') -PathType Leaf
$limits = Get-WhimShaderMemoryLimits $Check -MonitorOnly:$monitorOnly
if ($monitorOnly) { Write-Warning 'WhimShader memory monitoring only. Reserve and growth limits are disabled in this project.' }
$initial = Get-WhimShaderMemoryBudget -Limits $limits
if ($Check -eq 'Budget') {
    return $initial | Select-Object AvailableRamMiB, FreeCommitMiB, FreeGpuMiB
}

# Graph and Expansion only use the model. Lighting renders a single offscreen sphere.
if (!(Test-Path -LiteralPath (Join-Path $project 'ProjectSettings/ProjectVersion.txt') -PathType Leaf)) {
    throw 'Expected a WhimShader checkout directly inside a Unity project.'
}
$unityCli = (Get-Command unity -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
# A domain reload can interrupt discovery. Only repeat the read-only status
# query, never run_script. Start the sampling window anew after a long wait.
$state = $null
foreach ($delay in 0, 1, 2, 4) {
    if ($delay) { Start-Sleep -Seconds $delay }
    $status = & $unityCli command editor_status --project-path $project --timeout 6 --format json
    if ($LASTEXITCODE -ne 0) {
        $state = $null
        if ("$status" -match 'blocked_by_dialog') { break }
        continue
    }
    $state = ($status | ConvertFrom-Json).data.result
    if (!$state.projectPath -or [IO.Path]::GetFullPath($state.projectPath) -ne $project -or
        $state.status -eq 'blocked_by_dialog' -or $state.playMode -ne 'stopped') { break }
    if (!$state.compiling -and !$state.domainReloadInProgress) { break }
}
if (!$state) { throw 'Cannot verify Unity connection. Check cancelled.' }
if (!$state.projectPath -or [IO.Path]::GetFullPath($state.projectPath) -ne $project -or $state.status -ne 'ready' -or
    $state.compiling -ne $false -or $state.domainReloadInProgress -ne $false -or $state.playMode -ne 'stopped') {
    throw 'Project mismatch or Editor unavailable. Check cancelled.'
}
if ($delay) { $initial = Get-WhimShaderMemoryBudget -Limits $limits }
$adapter = Join-Path $PSScriptRoot 'Run.cs'
$folder = [IO.Directory]::CreateDirectory((Join-Path $project 'Temp/WhimShader'))
$id = [Guid]::NewGuid().ToString('N')
$pulse = Join-Path $folder.FullName "memory-$id.live"
$info = [Diagnostics.ProcessStartInfo]::new($unityCli)
$info.UseShellExecute = $false
$info.CreateNoWindow = $true
$info.RedirectStandardOutput = $true
$info.RedirectStandardError = $true

# Keep the caller responsive while the single CLI command waits for Unity.
# Each side stops if the other side disappears. Never terminate the Editor.
$lock = [IO.FileStream]::new((Join-Path $folder.FullName 'memory-runner.lock'), [IO.FileMode]::CreateNew,
    [IO.FileAccess]::ReadWrite, [IO.FileShare]::None, 1, [IO.FileOptions]::DeleteOnClose)
$cli = $null
$created = $false
try {
    $window = [Collections.Generic.List[object]]::new()
    $window.Add($initial)
    # Establish a real baseline before issuing the single run_script command.
    # A failed measurement aborts immediately, including during warm-up.
    for ($i = 0; $i -lt 6; $i++) {
        if ($i -gt 0) { Start-Sleep -Milliseconds 750 }
        $stamp = [DateTime]::UtcNow
        $snapshot = Get-WhimShaderMemoryBudget -Limits $limits
        if ($monitorOnly) {
            $window[0] = $snapshot
            break
        }
        Test-WhimShaderMemoryTrend $window $snapshot $limits
        if (([DateTime]::UtcNow - $stamp).TotalSeconds -ge 5) { throw 'Stale memory sample. Check cancelled.' }
        if ($window.Count -ge 4 -and $snapshot.RamTime - $window[0].RamTime -ge 3 -and
                $snapshot.GpuTime - $window[0].GpuTime -ge 3) { break }
    }
    if ($i -ge 6) { throw 'Insufficient recent memory samples. Check cancelled.' }
    if ($Check -in 'Light','History') {
        $values = @($id, $snapshot.AvailableRamMiB, $snapshot.FreeCommitMiB, $snapshot.FreeGpuMiB)
        if ($Check -eq 'History') {
            $entry = 'WhimShaderChecks.History'
            $values = @($Nodes) + $values
            $seconds = 180
        } else {
            $entry = 'WhimShaderChecks.Light'
            $seconds = 90
        }
        if ($Resume -or $CompareReconnect) { $values += [string]$Resume }
        if ($CompareReconnect) { $values += $true }
        Write-Information "Checkpoint ID $id (available after the first completed stage)." -InformationAction Continue
    } else {
        $entry = if ($Check -eq 'Graph') { 'WhimShaderChecks.CheckedGraph' } else { "WhimShaderChecks.$Check" }
        $values = @($id)
        $seconds = if ($Check -in 'GraphImport','Fullscreen') { 90 } else { 30 }
    }
    foreach ($argument in @('command', 'run_script', '--project-path', $project, '--file', $adapter,
        '--entry', $entry, '--args', (ConvertTo-Json -InputObject $values -Compress),
        '--timeout_ms', ($seconds * 1000), '--timeout', ($seconds + 20), '--format', 'json')) {
        $info.ArgumentList.Add([string]$argument)
    }
    [IO.File]::Open($pulse, [IO.FileMode]::CreateNew).Dispose()
    $created = $true
    [IO.File]::SetLastWriteTimeUtc($pulse, $stamp)
    $cli = [Diagnostics.Process]::Start($info)
    $stdout = $cli.StandardOutput.ReadToEndAsync()
    $stderr = $cli.StandardError.ReadToEndAsync()
    Watch-WhimShaderMemoryBudget -Path $pulse -Window $window -Limits $limits -WaitForExit { param($ms) $cli.WaitForExit($ms) }
    $result = $stdout.GetAwaiter().GetResult()
    if ($cli.ExitCode -ne 0) { throw "$Check failed. $($stderr.GetAwaiter().GetResult()) $result" }
    $response = $result | ConvertFrom-Json
    if (!$response.success -or !$response.data.result.success) { throw "$Check failed. $result" }
    if ($Check -in 'Geometry', 'MasterStack', 'GeometryPrimitives', 'PassSwitch','PassSwitchScene','CustomPasses','CustomPassUI','ShaderSettings','Panels','ImportUI','BranchChoices','PassPreview','PassBranches','PassAuto','GraphImport','Fullscreen','LitImport','KeywordImport','Outline','Expansion','Reroute','Wires','Scheduler','NodeSettings','StageSettings','NodeOptions','Colors','Lighting' -and !$response.data.result.result.passed) { throw "$Check failed. $result" }
    $response.data.result.result
} finally {
    try {
        if ($created) { [IO.File]::Delete($pulse) }
    } finally {
        if ($null -ne $cli) { $cli.Dispose() }
        $lock.Dispose()
    }
}
