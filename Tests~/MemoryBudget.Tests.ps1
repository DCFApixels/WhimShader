# Synthetic counters only. Does not query a driver, start Unity or allocate textures.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'MemoryBudget.ps1')
function Assert-WhimShaderRejected([scriptblock]$Read, [string]$Reason) {
    try { $null = & $Read }
    catch {
        if ($_.Exception.Message -notlike "$Reason*") { throw }
        return
    }
    throw "Expected refusal for $Reason"
}
$modes = 'Budget','Graph','Expansion','Switcher','Wires','Scheduler','Light','History'
foreach ($mode in $modes) {
    $limits = Get-WhimShaderMemoryLimits $mode
    $ram, $commit, $gpu = if ($mode -eq 'History') { 5120,6144,3072 } else { 3072,3072,1536 }
    $memory = @{ AvailableMBytes = $ram; CommittedBytes = 48GB - $commit * 1MB; CommitLimit = 48GB }
    $result = Test-WhimShaderSystemBudget $memory $limits
    if ($result.FreeCommitMiB -ne $commit -or $result.AvailableRamMiB -ne $ram) { throw "Wrong $mode memory conversion." }
    $memory.AvailableMBytes--
    Assert-WhimShaderRejected { Test-WhimShaderSystemBudget $memory $limits } 'Low system memory'
    $memory.AvailableMBytes++
    $memory.CommittedBytes++
    Assert-WhimShaderRejected { Test-WhimShaderSystemBudget $memory $limits } 'Low system memory'
    $values = Test-WhimShaderGpuBudget @(" $gpu, 8192 ", '7500,16384') $limits
    if ($values.Count -ne 2 -or $values[0] -ne $gpu -or $values[1] -ne 7500) { throw "Wrong $mode GPU headroom." }
    Assert-WhimShaderRejected { Test-WhimShaderGpuBudget @('6000,8192', "$($gpu-1),16384") $limits } 'Low GPU memory'
}
$light = Get-WhimShaderMemoryLimits Graph
Assert-WhimShaderRejected { Test-WhimShaderSystemBudget @{} $light } 'Missing or invalid'
Assert-WhimShaderRejected { Test-WhimShaderGpuBudget @('N/A,8192') $light } 'Unreadable GPU'
Assert-WhimShaderRejected { Test-WhimShaderGpuBudget @('8200,8192') $light } 'Invalid GPU'
Assert-WhimShaderRejected { Test-WhimShaderGpuBudget @() $light } 'GPU memory unavailable'

# The first reading is healthy. Exercise the monitor while a simulated test is
# still running. There is no sleep, process launch or hardware query here.
function Assert-WhimShaderMonitor([string]$Case, [string]$Reason = '') {
    $signal = Join-Path ([IO.Path]::GetTempPath()) "memory-$([Guid]::NewGuid().ToString('N')).live"
    $counts = @{ waits = 0; reads = 0; cleanup = 0 }
    $baseline = @{ AvailableRamMiB = 12000; FreeCommitMiB = 24576; Devices = @(2000,7500); RamTime = 0; GpuTime = 0 }
    $start = [DateTime]::UtcNow.AddSeconds(-1)
    $wait = {
        param($ms)
        if ($ms -eq 15000) {
            $counts.cleanup++
            if ([IO.File]::Exists($signal)) { throw 'Waiting for cleanup with a live signal.' }
            return $Case -ne 'blocked'
        }
        $expectedMs = if ($counts.waits -eq 0) { 100 } else { 750 }
        if ($ms -ne $expectedMs) { throw 'Unexpected sampling interval.' }
        $counts.waits++
        if ($counts.waits -eq 2 -and [IO.File]::GetLastWriteTimeUtc($signal) -le $start) {
            throw 'A healthy sample did not renew the signal.'
        }
        return $counts.waits -ge 3
    }
    $measure = {
        $counts.reads++
        $ram = @{ AvailableMBytes = 12000; CommittedBytes = 24GB; CommitLimit = 48GB }
        $gpuRows = @('2000,8192', '7500,16384')
        $time = $counts.reads
        if ($counts.reads -eq 2) {
            switch ($Case) {
                'ram' { $ram.AvailableMBytes = 3071 }
                'commit' { $ram.CommittedBytes = 45GB + 1 }
                'gpu' { $gpuRows[1] = '1535,16384' }
                'fastRam' { $ram.AvailableMBytes = 9000 }
                'fastCommit' { $ram.CommittedBytes = 30GB }
                'fastGpu' { $gpuRows[1] = '5500,16384' }
                'slowGpu' { $gpuRows[1] = '5500,16384'; $time = 3 }
                'recover' { $gpuRows[0] = '3800,8192' }
                'deviceLost' { $gpuRows = @('2000,8192') }
                'noTime' { $time = 1 }
                'driver' { $gpuRows[0] = 'N/A,8192' }
                'missing' { return $null }
                'blocked' { return $null }
                'timeout' { throw 'Sensor timed out.' }
                'stale' { [IO.File]::SetLastWriteTimeUtc($signal, [DateTime]::UtcNow.AddSeconds(-6)) }
                'future' { [IO.File]::SetLastWriteTimeUtc($signal, [DateTime]::UtcNow.AddMinutes(1)) }
                'lost' { [IO.File]::Delete($signal) }
            }
        }
        $sample = Test-WhimShaderSystemBudget $ram $light
        $devices = Test-WhimShaderGpuBudget $gpuRows $light
        $sample | Add-Member -NotePropertyMembers @{
            Devices = $devices; FreeGpuMiB = ($devices | Measure-Object -Minimum).Minimum
            RamTime = $time; GpuTime = $time
        } -PassThru
    }
    [IO.File]::Open($signal, [IO.FileMode]::CreateNew).Dispose()
    try {
        [IO.File]::SetLastWriteTimeUtc($signal, $start)
        $watch = { Watch-WhimShaderMemoryBudget -Path $signal -Previous $baseline -Limits $light -WaitForExit $wait -Measure $measure -WarningAction SilentlyContinue }
        if ($Reason) { Assert-WhimShaderRejected $watch $Reason } else { & $watch }
        if ([IO.File]::Exists($signal)) { throw "Live signal after $Case." }
        $expectedWaits = if ($Reason) { 2 } else { 3 }
        if ($counts.cleanup -ne [int][bool]$Reason) { throw "Unexpected cleanup wait after $Case." }
        if ($counts.reads -ne 2 -or $counts.waits -ne $expectedWaits) { throw "Unexpected polling after $Case." }
    } finally {
        [IO.File]::Delete($signal)
    }
}
Assert-WhimShaderMonitor 'completed'
Assert-WhimShaderMonitor 'ram' 'Low system memory'
Assert-WhimShaderMonitor 'commit' 'Low system memory'
Assert-WhimShaderMonitor 'gpu' 'Low GPU memory'
Assert-WhimShaderMonitor 'fastRam' 'Rapid memory growth. RAM'
Assert-WhimShaderMonitor 'fastCommit' 'Rapid memory growth. Commit'
Assert-WhimShaderMonitor 'fastGpu' 'Rapid memory growth. GPU 1'
Assert-WhimShaderMonitor 'slowGpu'
Assert-WhimShaderMonitor 'recover'
Assert-WhimShaderMonitor 'deviceLost' 'GPU inventory changed'
Assert-WhimShaderMonitor 'noTime' 'Invalid memory sample interval'
Assert-WhimShaderMonitor 'driver' 'Unreadable GPU'
Assert-WhimShaderMonitor 'missing' 'Memory telemetry missing'
Assert-WhimShaderMonitor 'timeout' 'Sensor timed out'
Assert-WhimShaderMonitor 'stale' 'Memory monitor stalled'
Assert-WhimShaderMonitor 'future' 'Memory monitor stalled'
Assert-WhimShaderMonitor 'lost' 'Memory monitor stalled'
Assert-WhimShaderMonitor 'blocked' 'Memory telemetry missing.*Unity cleanup has not been confirmed. Do not retry.'
"Passed $($modes.Length * 5 + 4) synthetic memory checks and 18 monitor scenarios."
