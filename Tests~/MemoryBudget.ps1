# Windows / NVIDIA counters for local editor checks. No Unity calls.
function Get-WhimShaderMemoryLimits {
    param([ValidateSet('Graph', 'Geometry', 'MasterStack', 'GeometryPrimitives', 'PassSwitch', 'PassSwitchScene', 'CustomPasses', 'CustomPassUI','ShaderSettings','Panels','ImportUI','BranchChoices', 'PassPreview','PassBranches','PassAuto','GraphImport','Fullscreen','LitImport','KeywordImport', 'Outline', 'Expansion', 'Reroute', 'Wires', 'Scheduler', 'NodeSettings','StageSettings','NodeOptions', 'Colors', 'Lighting', 'Light', 'History', 'Budget')][Parameter(Mandatory)][string]$Check,
        [switch]$MonitorOnly)
    if ($MonitorOnly) { return @{ MonitorOnly = $true } }
    if ($Check -eq 'History') { return @{ Ram = 5120; Commit = 6144; Gpu = 3072; Strict = $true } }
    # Only these fixtures run entirely on the model without preview windows.
    if ($Check -in 'Graph','Expansion') { return @{ Ram = 3072; Commit = 3072; Gpu = 1024 } }
    return @{ Ram = 3072; Commit = 3072; Gpu = 1536 }
}

function Test-WhimShaderSystemBudget {
    [CmdletBinding()]
    param([Parameter(Mandatory)] $Memory, [Parameter(Mandatory)] $Limits)
    $available = [long]$Memory.AvailableMBytes
    $limit = [long]$Memory.CommitLimit
    $used = [long]$Memory.CommittedBytes
    if ($available -le 0 -or $limit -le 0 -or $used -le 0 -or $used -gt $limit) {
        throw 'Missing or invalid Windows memory counters. Check cancelled.'
    }
    $commit = [long][Math]::Floor(($limit - $used) / 1MB)
    if (!$Limits.MonitorOnly -and ($available -lt $Limits.Ram -or $commit -lt $Limits.Commit)) {
        throw "Low system memory. Available RAM $available MiB (need $($Limits.Ram)), commit headroom $commit MiB (need $($Limits.Commit)). Check cancelled."
    }

    [pscustomobject]@{ AvailableRamMiB = $available; FreeCommitMiB = $commit }
}

function Test-WhimShaderGpuBudget {
    [CmdletBinding()]
    param([AllowEmptyCollection()][Parameter(Mandatory)][string[]] $GpuRows, [Parameter(Mandatory)] $Limits)
    # Check every reported device because the Editor may use any one of them.
    if ($GpuRows.Count -eq 0) { throw 'GPU memory unavailable. Check cancelled.' }
    $devices = [long[]]::new($GpuRows.Count)
    $index = 0
    foreach ($row in $GpuRows) {
        if ($row -notmatch '^\s*(\d+)\s*,\s*(\d+)\s*$') { throw 'Unreadable GPU memory. Check cancelled.' }
        $free = [long]$Matches[1]
        $total = [long]$Matches[2]
        if ($total -le 0 -or $free -gt $total) { throw 'Invalid GPU capacity. Check cancelled.' }
        if (!$Limits.MonitorOnly -and $free -lt $Limits.Gpu) { throw "Low GPU memory. GPU $index free $free MiB (need $($Limits.Gpu)). Check cancelled." }
        $devices[$index++] = $free
    }
    return ,$devices
}

function Get-WhimShaderMemoryBudget {
    [CmdletBinding()]
    param([Parameter(Mandatory)] $Limits)
    $memory = Get-CimInstance -ClassName Win32_PerfFormattedData_PerfOS_Memory -OperationTimeoutSec 2 -ErrorAction Stop
    $ramTime = [Diagnostics.Stopwatch]::GetTimestamp() / [double][Diagnostics.Stopwatch]::Frequency
    $system = Test-WhimShaderSystemBudget -Memory $memory -Limits $Limits
    $smi = Join-Path ([Environment]::SystemDirectory) 'nvidia-smi.exe'
    if (!(Test-Path -LiteralPath $smi -PathType Leaf)) {
        $smi = Join-Path $env:ProgramFiles 'NVIDIA Corporation\NVSMI\nvidia-smi.exe'
    }
    if (!(Test-Path -LiteralPath $smi -PathType Leaf)) { throw 'No NVIDIA memory telemetry. Check cancelled.' }
    $info = [Diagnostics.ProcessStartInfo]::new($smi, '--query-gpu=memory.free,memory.total --format=csv,noheader,nounits')
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $query = [Diagnostics.Process]::Start($info)
    try {
        $output = $query.StandardOutput.ReadToEndAsync()
        if (!$query.WaitForExit(2000)) {
            # Only this invocation of nvidia-smi belongs to the sampler.
            $query.Kill()
            throw 'GPU memory query timed out. Check cancelled.'
        }
        if ($query.ExitCode -ne 0) { throw 'GPU memory query failed. Check cancelled.' }
        $rows = @($output.GetAwaiter().GetResult().Trim() -split '\r?\n')
    } finally {
        $query.Dispose()
    }
    $gpuTime = [Diagnostics.Stopwatch]::GetTimestamp() / [double][Diagnostics.Stopwatch]::Frequency
    $devices = Test-WhimShaderGpuBudget -GpuRows $rows -Limits $Limits
    $gpu = ($devices | Measure-Object -Minimum).Minimum
    Write-Verbose "Headroom (MiB) RAM=$($system.AvailableRamMiB) Commit=$($system.FreeCommitMiB) VRAM=$($devices -join ',')"
    [pscustomobject]@{
        AvailableRamMiB = $system.AvailableRamMiB
        FreeCommitMiB = $system.FreeCommitMiB
        FreeGpuMiB = [long]$gpu
        Devices = $devices
        RamTime = $ramTime
        GpuTime = $gpuTime
    }
}

# Every reading already passed the hard limits. Keep the same window across
# preflight and execution, including the short first in-run interval.
function Test-WhimShaderMemoryTrend {
    param(
        [Parameter(Mandatory)][Collections.Generic.List[object]] $Window,
        [Parameter(Mandatory)] $Current,
        [Parameter(Mandatory)] $Limits
    )
    $previous = $Window[-1]
    if (!$Current.Devices.Count -or $Current.Devices.Count -ne $previous.Devices.Count) {
        throw 'GPU inventory changed. Check cancelled.'
    }
    foreach ($clock in 'RamTime','GpuTime') {
        $elapsed = $Current.$clock - $previous.$clock
        if (![double]::IsFinite($elapsed) -or $elapsed -le 0) { throw 'Invalid memory sample interval. Check cancelled.' }
        if ($elapsed -ge 5) { throw 'Memory monitor stalled. Check cancelled.' }
    }
    while ($Window.Count -gt 1 -and ($Current.RamTime - $Window[0].RamTime -gt 5 -or
            $Current.GpuTime - $Window[0].GpuTime -gt 5)) {
        $Window.RemoveAt(0)
    }
    $Window.Add($Current)
    if ($Limits.MonitorOnly) { return }

    function Test-WhimShaderReserve($Name, $Field, $Floor, $Device = -1) {
        $clock = if ($Device -lt 0) { 'RamTime' } else { 'GpuTime' }
        $rates = [double[]]::new($Window.Count - 1)
        for ($i = 0; $i -lt $rates.Length; $i++) {
            $a = $Window[$i]
            $b = $Window[$i+1]
            $before = $a.$Field
            $free = $b.$Field
            if ($Device -ge 0) { $before = $before[$Device]; $free = $free[$Device] }
            $loss = $before - $free
            $rates[$i] = $loss / ($b.$clock - $a.$clock)
        }
        # Keep immediate forecasts for History and large single losses.
        # Otherwise a short spike (e.g. while asking for editor_status) cannot
        # establish a trend by itself. Two fast consecutive drops still count.
        $largeDrop = if ($Device -lt 0) { 1024 } else { 512 }
        $rate = $rates[-1]
        if (!$Limits.Strict -and $loss -lt $largeDrop) {
            if ($rates.Length -lt 2 -or $rate -le 0) { return }
            $rate = [Math]::Min($rate, $rates[-2])
            if ($rates.Length -ge 3 -and $Current.$clock - $Window[0].$clock -ge 3) {
                [Array]::Sort($rates)
                # Lower median requires a majority of declining intervals.
                $median = $rates[($rates.Length - 1) -shr 1]
                $rate = [Math]::Max($rate, $median)
            }
        }
        if ($rate -gt 0 -and $Free - 3 * $rate -le $Floor) {
            throw "Rapid memory growth. $Name consumption +$([Math]::Round($rate, 1)) MiB/s, $Free MiB free. Reserve $Floor MiB within 3 s. Check cancelled."
        }
    }
    Test-WhimShaderReserve 'RAM' 'AvailableRamMiB' $Limits.Ram
    Test-WhimShaderReserve 'Commit' 'FreeCommitMiB' $Limits.Commit
    for ($i = 0; $i -lt $Current.Devices.Count; $i++) {
        Test-WhimShaderReserve "GPU $i" 'Devices' $Limits.Gpu $i
    }
}

# The heartbeat belongs to exactly one invocation. Its timestamp is the start
# of the last healthy measurement. A stalled sampler must never renew a stale lease.
function Watch-WhimShaderMemoryBudget {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][scriptblock]$WaitForExit,
        [Parameter(Mandatory)][Collections.Generic.List[object]]$Window,
        [Parameter(Mandatory)]$Limits,
        [scriptblock]$Measure = { Get-WhimShaderMemoryBudget -Limits $Limits }
    )
    $ErrorActionPreference = 'Stop'
    if ([IO.Path]::GetFileName($Path) -cnotmatch '^memory-[a-f0-9]{32}\.live$' -or ![IO.File]::Exists($Path)) {
        throw 'Invalid memory monitor signal. Check cancelled.'
    }
    $reason = $null
    try {
        # Even a light Graph check can complete within one normal interval.
        $waitMs = 100
        while (!(& $WaitForExit $waitMs)) {
            $sampled = [DateTime]::UtcNow
            $reading = & $Measure
            if ($null -eq $reading.AvailableRamMiB -or $null -eq $reading.FreeCommitMiB -or $null -eq $reading.FreeGpuMiB) {
                throw 'Memory telemetry missing. Check cancelled.'
            }
            $last = [IO.File]::GetLastWriteTimeUtc($Path)
            if ($last -gt $sampled -or ([DateTime]::UtcNow - $last).TotalSeconds -ge 5) {
                throw 'Memory monitor stalled. Check cancelled.'
            }
            Test-WhimShaderMemoryTrend $Window $reading $Limits
            [IO.File]::SetLastWriteTimeUtc($Path, $sampled)
            $waitMs = 750
        }
    } catch {
        $reason = $_.Exception.Message
    } finally {
        # Revoke before waiting. The test may be inside a native Editor call.
        [IO.File]::Delete($Path)
    }
    if ($null -ne $reason) {
        Write-Warning "$reason Waiting for the test to release its fixtures."
        if (!(& $WaitForExit 15000)) {
            throw "$reason Stop requested. Unity cleanup has not been confirmed. Do not retry."
        }
        throw "$reason No further checks will run."
    }
}
