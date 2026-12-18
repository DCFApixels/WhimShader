# Editor reliability and preview measurements

Run in an idle URP project using the pinned Unity and Shader Graph versions. Each check opens a temporary editor window and owns a unique subfolder under `Assets/WhimShaderValidation`. Cleanup closes the test window and removes that subfolder. Reliability exercises real Editor Undo and Redo. Run with saved work and no pending Redo history. Leave the temporary window and Undo stack alone until the run ends.

## Run

For a local checkout at `WhimShader~` under the Unity project, invoke one command at a time from the project root. Adjust the script path for other checkouts.

```powershell
$project = (Get-Location).Path
unity command run_script --file WhimShader~/Tests~/Run.cs --entry WhimShaderChecks.Reliability --project-path $project --timeout_ms 180000 --timeout 200 --format json
unity command run_script --file WhimShader~/Tests~/Run.cs --entry WhimShaderChecks.Connections --project-path $project --timeout_ms 180000 --timeout 200 --format json
unity command run_script --file WhimShader~/Tests~/Run.cs --entry WhimShaderChecks.Benchmark --project-path $project --timeout_ms 180000 --timeout 200 --format json
```

Check `data.result.success` inside the Pipeline response. The benchmark returns an absolute report path under `Temp/WhimShader/Benchmarks`. Copy reports out of Temp before closing Unity. For longer runs use `WhimShaderChecks.CustomBenchmark` with `--args '[20,4,1337]'` and increase both timeouts. The three arguments set repetition count (1–100), noise branches (2–12) and seed. The same public async entry points are available from Editor C# as `WhimShaderReliabilityValidation.Run()` and `WhimShaderPerformance.Run(repeats, branches, seed)` in `DCFApixels.WhimShader`.

## Scenarios

The default graph uses four Gradient Noise branches, four exposed weights, 28 nodes and 31 wires. Each branch passes through Multiply, Sine and Absolute before weighting. The graph combines the branches at the fragment color. The report contains the complete compact create request. To reuse it manually, choose a new destination path.

- **Open** measures window creation through preview readiness. Graph creation and import are timed separately. The shader cache is left intact.
- **Idle** observes twelve settled window updates.
- **Value** changes a seeded branch's noise scale. **Rewire** switches its weight input between the sine and absolute outputs. These use editor graph mutations with Undo. A pixel hash of both raw render targets must change. Synchronous readbacks run outside timed intervals.
- **Channel** switches the final display between red and RGBA. **Mode** alternates Flat and Height.
- **Tab** switches Parameters and Inspector using the actual TabView. **Source** opens Generated HLSL, checks its contents and closes it.

Every measured rewire checks the display revision of each node against the expected weight and downstream sums. `WhimShaderChecks.Connections` also exercises a disconnected branch sharing an upstream node with the final output, edge removal, a simultaneous swap of two inputs and a subsequent change to the moved source. The off-path tests require both identical final pixels and an unchanged final display revision.

## Reading the report

All times are milliseconds. The summary includes medians and nearest-rank p95. Five repetitions give a quick smoke baseline. Use more repetitions before interpreting tails. Keep Unity version, graphics API, window geometry, DPI, graph, seed and cache conditions the same for comparisons.

| Field | Measurement |
| --- | --- |
| action | Synchronous cost of the command, including an Undo snapshot when taken |
| update | CPU wall time inside the normal WhimShader window update, excluding the benchmark observer. Separate UI Toolkit layout, repaint and GPU work are outside this scope |
| edited / final | Elapsed time from the start of the action to the first fresh display render with no pending compilation or dirty flags |
| all | Time to the first settled update for the final preview and every eligible node. Two further quiet updates confirm stability and are excluded from the latency |
| raw / display | Total raw draws and display conversions recorded by the WhimShader preview service |
| ownedBuilds | WhimShader preview shader builds. Native Shader Graph compiler submissions are a separate path |

The window runs with its usual update throttle. Frame All may run again after layout to counter a restored GraphView transform. Missing previews, errors, unchanged pixels after graph edits and timeouts fail the run. Display readiness tracks submitted renders. GPU completion, monitor presentation and a fully cold shader-cache run require separate measurement.

## Initial baseline

Test6.6 ran Unity 6000.7.0a6 on Direct3D 12 with an NVIDIA GeForce RTX 5060, 1280 × 760 window, 1 pixel per point, four branches, seed 1337 and 20 repetitions following a five-repetition warmup. All 24 node previews and the final preview were visible. Each pair in the table gives the median and p95 in milliseconds.

| Edit | Edited node | Final | All settled | Raw draws per edit |
| --- | ---: | ---: | ---: | ---: |
| Scale | 40 / 61 | 74 / 78 | 74 / 78 | 7–9 |
| Rewire | 1029 / 1175 | 94 / 319 | 1288 / 1392 | 25 |
| Channel | — | 64 / 67 | 64 / 67 | 1 |
| Flat / Height | — | 64 / 73 | 64 / 73 | 1 |

The first open in this warmed run reached the final preview in 836 ms and all previews in 1868 ms. Median idle update was 1.37 ms. Tab switches and source inspection triggered no preview draws. The synchronous source action took 24 ms median and 57 ms p95. Every rewire redrew all previews, including unchanged branches.

## Local preview updates after wire edits

The comparison used a fresh baseline and a second run after the change on the same Editor, hardware and window geometry described above. Both used `CustomBenchmark(20, 4, 1337)` with the cache left intact. Each pair gives median / p95 in milliseconds. For all 20 rewires and 20 scale changes the target and final raw pixel hashes matched the baseline (80 comparisons).

| Rewire latency | Before | After |
| --- | ---: | ---: |
| Edited node | 1025 / 1269 | 198 / 422 |
| Final preview | 122 / 351 | 107 / 374 |
| All settled | 1346 / 1427 | 198 / 422 |

The preview service recorded 500 raw draws before and 78 after. Each edit needed the changed weight, one to three downstream sums, and the final preview. Every unrelated node retained its display revision. Native Shader Graph schedules its own compilations. The final preview still waits for those results and its p95 rose by 23 ms in this pair of runs.

WhimShader takes the destinations of both added and removed edges and uses Shader Graph's propagation helpers to find downstream nodes, including implicit custom interpolator links. It rebuilds the affected dependency sets for future value and time changes. Global input changes, Undo and graph replacement keep their existing full refresh path.

## Inspector, layout and presentation benchmark

Run `PanelBenchmark` on the same Editor and GPU, one command at a time. Use 28, 48, 100 or 300 as the second argument. These fixtures have 4, 20, 20 and 100 Float parameters, respectively. The larger graphs pad the original four branches with disconnected Sine nodes whose previews start collapsed. The benchmark frames the active branches and requires all 24 node previews plus the final image to stay visible. This isolates editing cost from the cost of rendering hundreds of images.

```powershell
$project = (Get-Location).Path
unity command run_script --file WhimShader~/Tests~/Run.cs --entry WhimShaderChecks.PanelBenchmark --args '[20,28]' --project-path $project --timeout_ms 300000 --timeout 330 --format json
# Once the second run finishes, compare its JSON with the baseline in PowerShell 7.
./WhimShader~/Tests~/CompareBenchmarks.ps1 -Before $beforeReport -After $afterReport | Format-Table
```

The **parameter** test changes a real Inspector Float field. The test verifies each changed preview revision against the exact downstream set. **Layout** adds an empty group through the panel's regular transaction. **Channel** and **mode** switch final presentation. A static channel or Flat/Height edit must produce one display update and zero new material renders. Layout must produce neither. For those presentation and layout samples, `finalHash` and `editedHash` identify the raw and displayed final image. For edits to the shader they identify the raw final and edited node images.

`canvasMs` and `panelMs` count time inside instrumented node and parameter refresh callbacks. These can overlap Update and do not cover all native UI Toolkit work. `durationMs` includes settling ticks. `editAllocEvents` counts main-thread GC.Alloc events in one additional synchronous Float edit outside the timing series, when available. It measures the number of events, not bytes. A missing or saturated recorder yields null.

The comparison script checks graph requests without the temporary path, environment, visible preview counts, scenario order, details and pixel hashes. The baseline must contain the same measurement hooks. For measuring another implementation, keep pixel and visibility checks and adjust only the expected refresh policy if the reference deliberately redraws unrelated nodes.

The **Connections** suite also covers an Inspector edit outside the final path, a validated live patch to that branch, Height geometry reuse, a real 3D refresh, parameter movement and combined value/layout Undo and Redo.

The **WorkloadBenchmark** entry takes `[repeats,nodes,branches,chain]`. For example, use `[5,100,8,32]` for 48 visible previews and a 32-node chain, or `[5,48,4,20]` to exercise that chain on the first Inspector edit. Node counts are 28, 48, 100 or 300. Each branch occupies seven nodes and has six visible previews. The chain consumes otherwise spare nodes, connecting collapsed One Minus nodes between Amount0 and the first weight. Inspect the parameter detail in each sample to see which branch changed.

**Uniforms** uses Color, Gradient LUT, Curve LUT and two bundled textures with different dimensions. It reads the texture alpha output and checks that changing and restoring each field restores the original final pixels, leaves unrelated revisions alone and builds no new WhimShader preview shaders. These correctness checks are independent of the matched timing runs.

### Matched Unity runs, 19 December 2026

Unity 6000.7.0a6, Windows Direct3D 12, RTX 5060, 1280 × 760, 1 pixel per point. The baseline used WhimShader 28d956d plus the benchmark instrumentation. Both runs left caches intact and used seed 1337. Each pair gives before → after in milliseconds. There were 20 repetitions on the 28-node graph and 5 each on the larger graphs. The five-sample p95 is the maximum.

| Nodes / Float fields | Synchronous Inspector edit | Final median | All visible median | All visible p95 | Idle Update median |
| --- | ---: | ---: | ---: | ---: | ---: |
| 28 / 4 | 90.05 → 3.59 | 197.72 → 9.93 | 1823.20 → 9.93 | 1994.06 → 13.42 | 1.35 → 0.46 |
| 100 / 20 | 354.69 → 11.65 | 515.89 → 18.18 | 1558.55 → 18.18 | 2185.73 → 27.70 | 3.27 → 1.00 |
| 300 / 100 | 2688.06 → 32.57 | 2910.05 → 45.51 | 4760.09 → 45.51 | 6237.41 → 46.58 | 19.97 → 2.11 |

Across 30 Inspector edits, WhimShader recorded 750 → 120 raw draws. The separate allocation probes counted 21680 → 467, 34158 → 473 and 69286 → 485 events. The static channel and Flat/Height tests each went from 30 raw draws to zero, retaining all 30 display conversions. On the 300-node fixture the channel median fell from 190.21 to 20.69 ms and mode from 174.01 to 23.07 ms. Adding groups went from 750 raw draws to zero. On that largest graph, the synchronous group command fell from 3499.41 to 10.17 ms. The new deferred panel callback averaged another 32.20 ms per addition. These times exclude later native layout and repaint.

The original four-branch control ran for 20 iterations on each version. Median Scale readiness rose from 11.63 to 14.95 ms. Rewire final went from 78.89 to 99.57 ms (p95 339.07 → 310.62), and all settled from 255.04 to 257.24 ms (p95 382.96 → 397.59), with 78 raw draws on both versions. Compilation scheduling is still owned by Shader Graph. On the 300-node graph the single open reached the final later (3473 → 3686 ms) and all previews sooner (5303 → 4705 ms). The main gain is in property edits and presentation. All four pairs matched the 400 captured pixel hashes. The displayed timings measure submission of a fresh preview with no pending compilation, excluding GPU completion and physical screen refresh.
