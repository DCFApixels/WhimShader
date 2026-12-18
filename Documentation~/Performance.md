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
