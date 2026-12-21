# Editor reliability and preview measurements

## Memory checks for local runs

On Windows with NVIDIA graphics, `./WhimShader~/Tests~/Invoke-GuardedCheck.ps1` without arguments reports headroom without starting Unity. By default the launcher chooses the reserves below by test name. Use `-Verbose` to see each measurement in MiB.

| Minimum free | Graph and Expansion | Budget, Wires, Switcher, Scheduler, Colors, Lighting and Light | History |
| --- | ---: | ---: | ---: |
| Available system RAM | 3 GiB | 3 GiB | 5 GiB |
| Windows commit headroom | 3 GiB | 3 GiB | 6 GiB |
| VRAM on each reported NVIDIA GPU | 1 GiB | 1.5 GiB | 3 GiB |

**Local monitoring only.** When `UserSettings/WhimShader.MemoryMonitorOnly` exists in the Unity project root, the runner skips the reserve checks and growth forecast, including during execution. It still samples memory, requires a live monitor and stops on a Unity out-of-memory error. Low memory can cause a run to fail before Unity reports an error. Keep this file local and remove it to restore the default limits.

With limits enabled, the runner collects at least four readings covering three to five seconds before launch. It keeps that history while monitoring independently of the Unity main thread, waiting 100 ms before the first in-run measurement and 750 ms between subsequent queries. The counters cover all applications on the machine. Each reading must meet all hard limits.

The runner calculates rates using the actual sample intervals for system memory and each GPU. While headroom is falling, it forecasts three seconds ahead using the higher of the lower median rate over the window and the rate sustained across both latest intervals. This filters isolated small drops while catching two consecutive fast drops. A single loss of at least 1 GiB of RAM or commit headroom, or 512 MiB of VRAM, immediately triggers the three-second forecast using that interval alone. History always uses the latest interval. A forecast that reaches the reserve stops the run.

Only a successful sample renews the run's unique signal under `Temp/WhimShader`. A breached limit, missing counter, change in GPU count or failed query revokes it. Unity also cancels if the signal is missing or five seconds old, or if it detects an out-of-memory diagnostic. The runner allows one guarded command at a time.

Cancellation is cooperative. The test stops at a checkpoint, abandons new preview work and releases its temporary windows and assets. A native operation or shader submission already in progress can finish. The guard cannot enforce a hard memory cap or prevent spikes between samples. After a refusal the launcher waits up to 15 seconds for the command to exit. If cleanup is unconfirmed, inspect the Editor before any further work. There is no automatic retry or forced Editor shutdown.

For a lightweight check, `-Check Graph` validates the graph model and generates ShaderLab source without opening GraphView or rendering previews. Use `Tests~/MemoryBudget.Tests.ps1` for synthetic counter tests without Unity or driver queries.

### Custom Function expansion

Use `./Tests~/Invoke-GuardedCheck.ps1 -Check Expansion -Verbose` for a model-only check. It reads the package's two ShaderLab wrappers and six HLSL includes, then exercises typed Body values, refused edits, native connections, stage checks, grouping, layout, generated ShaderLab and the Shader Graph history restore action on temporary in-memory graphs. It does not modify the user's Undo stack or allocate preview targets.

The CPU checks follow native graph edges and input defaults independently of the HLSL parser. They compare the expanded graphs with reference formulas for rim lighting and conditional vector updates. Matrix checks cover row order, dimensions and operand connections. The texture check serializes the graph, reopens it in memory and inspects the generated sample calls for raw UV, explicit tiling/offset and LOD.

The hybrid fixtures check a two-output loop, a guarded division, integer locals, intrinsics and nested functions with return, out and inout values. Undo restores the original Body. Redo restores the loop, its three inputs and both outputs. The File fixture uses the package's existing `HdrColor.cginc` and `HueGradient.cginc` to verify that native color math and a file-backed function can coexist. No test asset is created.

The reverse conversion fixture extracts Add, Multiply and Saturate with one shared input and three outgoing connections across two results. It checks the group, default values, both shader stages and history restoration, then expands the function and compares five inputs with `saturate((x + 0.25) * x)`. Separate cases cover a cycle, a generated Source helper and a fragment-only texture sample with implicit UVs.

Before hybrid expansion the Test6.6 run passed all 44 checks. Maximum absolute error was zero on four rim-light inputs before and after Redo and `1.192e-7` on eight conditional inputs. The lowest sampled free RAM, Windows commit headroom and VRAM were 4909, 5297 and 2645 MiB respectively. These are system-wide readings. The check covers neither rendered pixel equivalence nor the editor's global Undo cursor.

The first hybrid run passed 55 checks, including restoration of the five loop connections. Minimum sampled headroom was 4390 MiB RAM, 3945 MiB commit and 2355 MiB VRAM. After adding the `sincos`, conditional declaration and ambiguous overload cases, the monitor cancelled a run at 3711 MiB available commit. The sampled decline of 317.7 MiB/s would have crossed the reserve within three seconds. The runner exited and released its lock.

With the rolling memory check, a single Test6.6 Expansion run passed all 70 checks. The lowest sampled free RAM, commit headroom and VRAM were 5313, 3978 and 1847 MiB respectively. Undo restored the original seven wires and all node identities. Redo restored the function code, group and external connections. The CPU comparison after extraction and re-expansion had a maximum absolute error of `7.451e-9` on five inputs.

The Unlit import cases use the same guarded Expansion check. They import a textured URP wave shader, reopen the serialized graph in memory and inspect properties, render states, custom interpolators, native nodes and generated ShaderLab. A CG variant keeps a loop in editable HLSL. Rejection cases cover multiple passes, a property-driven Cull state, a keyword variant and a missing object-to-clip transform. The check does not save project assets, open the import window or render pixels.

After a stop at 2987 MiB free RAM, the approved retry started with RAM and commit headroom above 4096 MiB. Test6.6 passed the original 83 checks, including in-memory import and reopening. The extended importer passed 98 checks, then 101 with extra coverage for vertex and instance IDs, front face, recursive includes and unclosed macro invocations. The last run recorded minimum available RAM of 4176 MiB, free commit of 4688 MiB and free VRAM of 2273 MiB.

Both the original Waves fixture and its multi-pass version with nested headers were checked against an independent CPU formula. For each graph the evaluator followed the reopened connections for 18 vertex inputs and 6 fragments. It used supplied perspective-correct weights, analytical texture samples, simulated Gamma and Linear decoding, and binary16 rounding for half nodes. Maximum vector errors were `5.96e-8` in position and zero in UV and RGBA. Additional checks compared alpha below, at and above the discard threshold. Include files were supplied in memory. These results do not measure GPU driver precision, actual texture filtering or render-pass blending.

The parser report lists raw HLSL diagnostics separately from the Body conversion assertions. In a standalone syntax probe using UnityShaderParser 0.10.0, both ShaderLab wrappers parsed with embedded code disabled. Without preprocessing, `WhimMetaPass`, `WhimLightingContext` and `WhimContextFromVaryings` parsed cleanly. `WhimForwardPass`, `WhimLighting` and `WhimVaryings` contain directives or URP macros that interrupt syntax. Selecting a forward variant and preprocessing conditionals without includes cleared the first two. These probes cover syntax only. Body expansion never evaluates directives or loads includes.

### Preview scheduler

Run `./Tests~/Invoke-GuardedCheck.ps1 -Check Scheduler -Verbose` for an isolated, memory-monitored GraphView check. It uses real UI Toolkit layout and graph dependencies with a controlled clock. It signals completed draws in memory so it can check scheduling without compiling preview shaders or allocating preview targets. Its counters describe queue operations. Use a separately authorized Light run for GPU timings or pixel comparisons.

Each visible node can have one pending request. A change in priority, a new request, the end of the recent-edit reservation or an aging deadline can change the order. Finishing a request normally just removes it. The final preview retains its separate first turn. Only visible nodes with a time dependency join the animation queue, which sleeps until the next frame is due.

Pan, zoom, viewport bounds, pixel density and history restoration invalidate the visibility cache. Individual layout and expansion changes affect their own entries. Hidden entries retain the previous two bounded caches for brief and longer visits. The scheduler also checks one visible texture pair per tick for lost GPU targets, which have no layout event.

On Unity 6000.7.0a6, all 21 checks passed. Across 40 ticks with unchanged pending requests and 40 idle ticks, the scheduler performed zero additional node visibility checks, priority passes or animation scans. A burst of 30 edits to one node produced one pending request for that node. The run also covered local movement, collapse and expansion, panning, zoom, focus changes, reconnecting Time and deleting a queued node.

### Light

`-Check Light -Verbose` runs a fixed 32-node graph in one temporary window. It does not accept `-Nodes`. Use it only when a preview check has been requested. Save work first and leave Unity's Undo history and the test window alone during the run.

1. The UI phase measures pan/zoom, branch hover, tab drag, tab switching and search with preview submission suspended. It checks that the preview service made no builds or draws. These two-sample timings are smoke checks. They omit the large allocation recorder used in Workspace.
2. The render phase keeps both connected Gradient Noise branches. It schedules one preview shader at a time, checks the final image and five expanded visible nodes, and verifies that an expanded node outside the viewport acquired no shader or render target. It uses the usual preview resolution and formats.
3. A value change, move, rewire and deletion each run through native Undo and Redo. Each step verifies dependencies and hashes the raw and displayed pixels. Deletion leaves four visible node previews. A single readback buffer is reused within a batch and released before the next action. The check discards each verified cycle's temporary Undo records and verifies tracked preview resources are released on close.

For the move, Undo and Redo, the same static previews stay visible. The check sends the move through GraphView's normal change callback and compares model and view positions. It requires zero new shader generations, shader builds, raw renders, display renders, parameter panel rebuilds, binding refreshes and dependency rebuilds across each of those steps.

Rewiring goes through the window's port connection handler. Light deletes the selected Sine node and connects the bypass in one Undo group. After the original 13 samples it alternates the input of `weight0.A` between `abs0` and `noise0` four times. Both visits to each configuration must reproduce the same raw and displayed pixels. The `alternating` array is measured separately and ends at the deletion checkpoint.

Light then imports an isolated HLSL library in the fixture directory. It checks marked functions, hidden helpers, duplicate menu paths, inferred ports, warm search and creation from a wire. The new output drives a visible branch outside the final output. Undo must restore the original pixels and Redo must reproduce the changed branch. Discovery timings and this cycle are recorded separately under `hlsl`.

The `imports` sequence creates an unrelated file, includes it from the library, edits the relative include and repeats the edit while the consuming branch is disconnected. Reconnecting must reproduce the updated branch. The final preview stays identical throughout. Comparisons use 152 shared hashes, 182 with the HLSL cycle, 222 with alternating wires as well and 282 with the import sequence. A resumed run repeats the probes in the new temporary directory.

Changing a numeric default, undoing and redoing it must keep the original Inspector field and shader bindings. The affected previews update their pixels. Finally, with rendering suspended, a single Undo group combines a value change, node move and parameter group creation. Light verifies the three changes after both Undo and Redo, repeats a deletion and checks the identity of an unaffected neighbor before recording `mixedHistory`.

#### Generated HLSL and diagnostics

After `mixedHistory`, Light keeps preview draws suspended and opens **Generated HLSL** on the same graph. It searches the real shader text, collapses and reopens the panel, and checks the selection and viewport. It injects duplicate errors through Shader Graph's message manager and a separate warning through the diagnostics list. Removing the errors must preserve the warning. The final probe navigates to a node and to a line of the generated shader in importer format. These probes use controlled messages so they do not require importing a broken shader.

The `generatedCode` section records the selected pass, line, saved scroll position and preview build count. On Unity 6000.7.0a6 the first successful run restored a 64-point scroll offset and selected line 413 in Whim Forward with zero additional preview builds. All 282 shared image hashes matched the previous Light report. The pass and line can vary with the graph and Unity version.

#### Restoring topology and compiled previews

WhimShader keeps the endpoint IDs of the graph's wires and serializes only the deleted nodes into the local Undo record. It reconciles the restored connections by node ID and slot ID. Local deletion covers ungrouped CodeFunction nodes, Multiply, Split, Swizzle, UV, Gradient Noise, Simple Noise and Voronoi. Other selections, including groups and Sub Graphs, keep the native restore path.

Each preview service owns at most six idle shaders. The combined UTF-16 source size and Unity's reported native shader size at insertion are limited to 2 MiB. This estimate excludes driver allocations. The external RAM, commit and VRAM monitor remains necessary. The shader cache retains no materials or render targets. It protects the most recent final shader when evicting node variants and clears on disposal. A hit requires identical generated code and an already compiled pass on a fresh material. Source generation, parameter binding and rendering still run. Light reports cumulative `memory.hits`, the idle `cachedPrograms` and `cachedBytes`, and tracks shader destruction on close.

The importer queues changed paths for each open window. Before the next preview update, the window checks the generated text of each resident and idle shader. It follows literal `#include` and `#include_with_pragmas` directives, resolving relative paths from the parent header. Shared headers are read once per batch. The traversal treats stock Unity libraries as independent of project files. Unreadable or oversized headers invalidate their consumers conservatively.

Light exercises interactive correctness at a small scale. Keep the existing 100, 300 and 500 node benchmarks for scaling and the full History run for isolation between documents.

#### Light measurements for HLSL imports

The baseline used the six-program cache with global invalidation. The second run used selective invalidation in `9ca16f9`. Both ran on Unity 6000.7.0a6, RTX 5060, 32 nodes and one pixel per UI point with the memory guard active. All 282 raw and display hashes matched, including the reconnected branch. Both runs passed the mixed Undo checks and released all tracked preview resources. The second run also passed `CompareStructure.ps1 -CheckImportWork`.

Times are before → after, one completed run per version. The first connection starts after importing the test library. The four file operations include synchronous Unity import. Only one visible node uses the library and the final output is independent of it.

| Operation | All visible previews (ms) | Shader builds | Raw draws |
| --- | ---: | ---: | ---: |
| Connect the imported function | 752.71 → 394.80 | 5 → 1 | 5 → 1 |
| Undo connection | 574.38 → 323.50 | 1 → 1 | 5 → 5 |
| Redo connection | 469.63 → 490.66 | 0 → 0 | 5 → 5 |
| Import an unrelated header | 969.72 → 451.88 | 5 → 0 | 5 → 0 |
| Edit the directly referenced library | 542.49 → 377.83 | 5 → 1 | 5 → 1 |
| Edit its relative include | 627.05 → 350.13 | 5 → 1 | 5 → 1 |
| Disconnect the library | 99.93 → 185.67 | 1 → 1 | 1 → 1 |
| Edit the include while disconnected | 572.69 → 109.09 | 5 → 0 | 5 → 0 |
| Reconnect the library | 58.37 → 277.82 | 1 → 1 | 1 → 1 |

Across the four imports, builds and raw draws each fell from 20 to 2. Elapsed time fell from 2711.94 to 1288.93 ms. The unrelated file took 419.19 ms to write and import in the second run, followed by 32.69 ms to settle with zero preview generations or draws. Editing the disconnected include evicted one of six idle programs. Disconnect and reconnect were slower despite identical build and draw counts. One pair of runs is insufficient to establish whether that timing difference repeats. Across all nine rows elapsed time fell from 4666.96 to 2961.38 ms.

The peak tracked preview size was 3,223,848 bytes in both runs. The idle cache peaked at six shaders and 1,123,220 bytes. Minimum free RAM / commit / VRAM in MiB was 6807 / 10697 / 4215 before and 7793 / 11591 / 4464 after.

#### Where the reconnect time went

The earlier 58.37 → 277.82 ms comparison timed the first successful poll. The test immediately reconnected the branch after importing an include while the branch was disconnected. Global invalidation had already waited for five preview rebuilds. Selective invalidation evicted one idle shader and returned before the next Editor update. The two measurements therefore started at different points in the Editor's processing of the import.

Use `./Tests~/Invoke-GuardedCheck.ps1 -Check Light -CompareReconnect -Verbose` for this diagnostic. The regular Light run keeps its original workload. The optional probe uses the same window, memory guard and single outstanding preview build. It emulates global invalidation only in the test window. It alternates the included constant between 0.25 and 0.375 and uses global, selective, selective and global invalidation in that order. Each policy sees both changes. A final control reconnects without editing the file.

Light records `renderedMs` at the end of the window update that last drew a preview. This Editor CPU timestamp excludes GPU completion and screen presentation. `readyMs` retains the historical polling definition. `CompareStructure.ps1` reports the difference as `pollLagMs` when a draw occurred. The timing after a change includes asynchronous work and Editor scheduling. The probes cannot determine exactly when the compiler finished between checks.

Two guarded runs used Unity 6000.7.0a6 and an RTX 5060. The first reconnected immediately. The second kept the immediate `imports.restore` case and allowed two Editor updates before each paired reconnect, logging the interval as `handoffMs`. The table shows the two observations per policy in milliseconds. The final column sums the idle import measurement, handoff and reconnect to the last draw. Pixel verification and test bookkeeping are outside the measured steps.

| Input timing | Policy | Idle import | Handoff | Reconnect to draw | Delay to next poll | Sum to draw |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Immediate | Global | 434 / 536 | 0 / 0 | 41 / 34 | 17 / 16 | 474 / 570 |
| Immediate | Selective | 70 / 66 | 0 / 0 | 157 / 181 | 119 / 119 | 227 / 246 |
| After two updates | Global | 533 / 522 | 102 / 100 | 54 / 36 | 118 / 18 | 688 / 658 |
| After two updates | Selective | 70 / 66 | 215 / 229 | 40 / 55 | 16 / 119 | 325 / 350 |

Immediate reconnect alone took longer with selective invalidation. The extra time included gaps of 100–127 ms between Editor callbacks and about 119 ms after drawing. With separate Editor turns the draw times overlapped. Import plus reconnect needed one shader build with selective invalidation and six with global invalidation. Both unchanged-header controls reused the shader with zero builds and drew in 9–11 ms. There is no added wait in the editor or the ordinary Light test.

All 422 shared raw and display hashes matched. The mixed Undo checks passed and neither run retained preview resources. Tracked preview storage peaked at 3,223,848 bytes in each run. The minimum free RAM / commit / VRAM readings in MiB were 7293 / 10991 / 4248 and 6873 / 10298 / 4086 respectively.

#### Light measurements for topology history and shader reuse

One guarded run per version on Unity 6000.7.0a6, GeForce RTX 5060, 32 nodes. The baseline used the editor from `e326c75` with the extended Light fixture. Both runs started from scratch and completed with zero tracked preview resources after closing. All 222 raw and display hashes matched. The final run also checked two successive restorations of a deleted node and the identity of a neighboring view.

| Operation | Final preview (ms) | All visible previews (ms) | Shader builds |
| --- | ---: | ---: | ---: |
| Rewire | 239.67 → 238.11 | 475.68 → 494.30 | 3 → 3 |
| Undo rewire | 406.82 → 176.68 | 631.51 → 333.31 | 3 → 3 |
| Redo rewire | 392.59 → 62.27 | 617.58 → 62.29 | 3 → 0 |
| Delete and bypass | 271.38 → 261.04 | 516.17 → 516.76 | 3 → 3 |
| Undo deletion | 488.27 → 34.94 | 652.32 → 223.76 | 4 → 2 |
| Redo deletion | 419.30 → 34.72 | 627.83 → 34.74 | 3 → 0 |
| Four alternating rewires, total | 588.69 → 298.96 | 1030.33 → 770.32 | 12 → 3 |
| First edit after HLSL library import | 77.12 → 373.13 | 336.60 → 631.86 | 1 → 5 |

Rewire Undo and Redo each refreshed 3 views and 3 dependency sets, down from 39 and 31. The first alternating rewire submitted all three builds. The last three reused all nine programs and reached the final image in 15.55–16.97 ms each. The source import invalidated active shaders as well as idle cache entries, adding four builds in the HLSL probe.

The largest sampled idle cache held six shaders and 1,123,220 bytes including source. Render target storage matched at every step and peaked at 1,754,184 bytes. Unity's reported preview resource peak rose from 2.29 to 3.07 MiB. Editor-wide allocated memory started at different levels (1306.6 and 1553.9 MiB) and rose by 9.1 and 16.3 MiB respectively to the sampled peaks. Minimum free RAM / commit / VRAM in MiB was 8216 / 11217 / 4041 before and 7895 / 11011 / 4412 after.

#### Light measurements for local Undo and the function catalog

Unity 6000.7.0a6, 32 nodes. Each cell shows the saved baseline at `27820aa` and one final guarded run, in milliseconds until the previews were ready (`readyMs`). The move uses the same displacement in both runs. The baseline changed the model directly and the new check goes through GraphView. These are individual observations.

| Change | Edit | Undo | Redo |
| --- | ---: | ---: | ---: |
| Numeric default | 17.29 → 10.15 | 557.30 → 28.25 | 406.49 → 14.15 |
| Move | 11.03 → 7.96 | 369.57 → 17.75 | 336.50 → 17.54 |
| Rewire | 535.89 → 498.14 | 623.13 → 620.58 | 668.24 → 596.57 |
| Delete | 495.51 → 574.63 | 595.16 → 624.60 | 611.64 → 486.46 |

All 152 shared pixel hashes matched. Value and move Undo/Redo each dropped from 39 view rebindings and one parameter panel rebuild to zero of both. Moving required no shader builds or renders. Structural history still rebinds 38–39 views. Deleting and undoing deletion took longer in this sample.

The separate library probe indexed three marked functions in 10.91 ms. Menu construction took 24.75 ms and connected search took 30.54 ms with no repeated file reads. Both extended runs matched on all 182 pixel hashes. The final run also passed the mixed Undo group check. Minimum free headroom observed during the final run was 9,754 MiB physical RAM, 12,481 MiB Windows commit and 4,568 MiB VRAM.

### Checkpoints

Light and History write a JSON report under `Temp/WhimShader/Benchmarks` after each completed phase and verified edit/Undo/Redo cycle. A report is marked complete only after cleanup. `Tests~/CompareStructure.ps1` rejects incomplete reports and comparisons between Light and other fixtures.

Use `Tests~/CompareStructure.ps1 -Before $before -After $after -CheckImportWork` to check the Light import work budget on the new result. An unrelated import or a change confined to idle programs must generate, build and draw zero previews. The first HLSL connection, direct edit, nested edit, disconnect and reconnect may each update at most one preview.

After an explicit decision to continue a stopped run, add `-Resume <checkpoint-id>` to the same guarded command. The 32-character ID is printed at launch and appears in the report file name. A preflight refusal creates no checkpoint. The launcher always checks memory again. The Editor requires the same profile, graph size, assembly, Unity version, graphics device and display density. It rebuilds the fixture, reapplies completed edits without drawing, and checks the last saved pixels before measuring new work. A new report preserves the previous checkpoint. Use fresh runs for timing comparisons because resumed reports combine samples from different sessions. Unity may remove Temp on restart.

The `History` adapter requires a live monitor from the guarded runner. An explicit `-Check History -Nodes 100` requests one run. It checks a value edit, node movement, rewiring, deletion and an edit to a second document, with Undo and Redo on each. Both windows share the same monitor. Reports include model restoration, GraphView, panel and preview times. `Tests~/CompareStructure.ps1` accepts a matched pair of History reports. Save reports outside Unity's Temp directory before restarting the Editor.

History and Light both delete the selected node through GraphView and reconnect the neighboring ports through the editor. They check that the neighboring model and view survive Undo and Redo. Earlier History runs recorded a complete graph snapshot directly, so their deletion timings measure a different operation.

The corrected 100-node History check on Unity 6000.7.0a6 matched all 598 raw and displayed image hashes against the earlier fixture. Undo and Redo of deletion refreshed 3 and 2 views respectively, compared with 107 and 106 in the snapshot fixture. These numbers describe test coverage. The editor code was unchanged. The corrected check tracked 247 preview resources across both windows and found zero remaining after cleanup. Earlier History reports lacked resource tracking and cannot establish whether cleanup succeeded.

The older direct Pipeline entries below do not enforce these thresholds. Treat them as manual benchmarks. Stop a series on any memory error, including a failed auxiliary shader pass.

Run in an idle URP project using the pinned Unity and Shader Graph versions. Each check opens a temporary editor window and owns a unique subfolder under `Assets/WhimShaderValidation`. Cleanup closes the test window and removes that subfolder. Reliability exercises real Editor Undo and Redo. Run with saved work and no pending Redo history. Leave the temporary window and Undo stack alone until the run ends.

## Run

For a local checkout at `WhimShader~` under the Unity project, invoke one command at a time from the project root. Adjust the script path for other checkouts.

```powershell
$project = (Get-Location).Path
unity command run_script --file WhimShader~/Tests~/Run.cs --entry WhimShaderChecks.Reliability --project-path $project --timeout_ms 180000 --timeout 200 --format json
unity command run_script --file WhimShader~/Tests~/Run.cs --entry WhimShaderChecks.Connections --project-path $project --timeout_ms 180000 --timeout 200 --format json
unity command run_script --file WhimShader~/Tests~/Run.cs --entry WhimShaderChecks.Interaction --project-path $project --timeout_ms 180000 --timeout 200 --format json
unity command run_script --file WhimShader~/Tests~/Run.cs --entry WhimShaderChecks.Editing --project-path $project --timeout_ms 180000 --timeout 200 --format json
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

`WhimShaderChecks.Editing` uses two isolated graphs with a conflicting parameter name. It checks single-input reset, color label bindings, signed HDR hue rotation, cancellation, parameter duplication and switching, sticky note hue, selected preview outputs and display settings. The test calls the graph view's clipboard delegates directly and leaves the system clipboard untouched. It exercises Undo and Redo synchronously, saves and reopens the destination, then checks the imported layout and preview pixels.

`WhimShaderChecks.Interaction` opens the replacement menu on a temporary graph and exercises the retained drag overlay, cancellation, placement, alignment of a selection, replacement and Undo/Redo. It calls the Editor logic directly, without OS input. It checks the graph revision and shader build counter during drag, then verifies aliases, fan-out, scalar and Vector4 values, group membership, preview settings and the final render. The test replaces Multiply with Add and back within a single Editor update, undoes each change and compares the original and restored pixel hashes.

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
| ownedBuilds | WhimShader shader submissions, including the forward pass and ordinary node shaders |
| nativeDraws / nativeFinal / nativeHidden | Completed Shader Graph PreviewManager draw callbacks, the master subset and the subset with no visible node surface |
| nativeBuilds | Changes of preview material identity, observed once per window update. SG 17.7 creates a new material for each BeginCompile |
| generateMs / submitMs | Total WhimShader CPU time generating source and submitting shaders, excluding asynchronous completion and work inside PreviewManager |
| rawMs / displayMs | Total CPU time in the WhimShader material renderer and display conversion |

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

## Rapid edits and animation

Run the following entries in sequence from the project root. The burst fixture uses the graph from the regular benchmark with one extra dependency per secondary branch. The last noise drives the other frequency multipliers, so the directly edited preview is late in the original traversal order. Each repetition contains two gestures.

- **burst** changes Scale 30 times. Each edit changes all but the independent noise sources and UV.
- **burstWire** reconnects one weight input 30 times, ending on a different source from the starting one.

```powershell
$project = (Get-Location).Path
unity command run_script --file WhimShader~/Tests~/Run.cs --entry WhimShaderChecks.Burst --args '[20,4]' --project-path $project --timeout_ms 300000 --timeout 330 --format json
unity command run_script --file WhimShader~/Tests~/Run.cs --entry WhimShaderChecks.Burst --args '[5,8]' --project-path $project --timeout_ms 300000 --timeout 330 --format json
unity command run_script --file WhimShader~/Tests~/Run.cs --entry WhimShaderChecks.Animation --project-path $project --timeout_ms 300000 --timeout 330 --format json
unity command run_script --file WhimShader~/Tests~/Run.cs --entry WhimShaderChecks.Scheduling --project-path $project --timeout_ms 300000 --timeout 330 --format json
```

The driver sends one change per `EditorApplication.update` callback without waiting for a preview. `inputMs` spans the first 29 changes and the initial wait for the first callback. The edited, final and all-ready clocks start immediately before change 30. `editedTick` counts measured window updates from that last change to the directly edited preview. `maxGapMs` is the largest interval between consecutive Editor callbacks through the settling period, including idle time. `maxUpdateMs` measures the longest WhimShader Update. These metrics exclude texture readback. The input rate varies with Editor load.

Compare matched burst reports with `CompareBenchmarks.ps1`. It also verifies the raw pixels of every visible node in request order after each burst. The directly edited node is included in both the dedicated check and the full set. Compare animation using revision counts over approximately three seconds, since different runs have different wall-clock phases. Scheduling checks recovery from an unavailable output and consecutive output switches on Combine while preserving unrelated final pixels.

### Scheduling policy

The first input wakes the window. While edits continue, value updates are spaced by 16 ms and wire changes by 150 ms after a pass. The first quiet tick bypasses these intervals. During a gesture the window keeps the latest graph state and flushes it on the first quiet tick or at a bounded interval. Pure value changes can update the preview material property block while native view work is batched. Structural changes still use Shader Graph validation and generation. The final preview goes first. The directly edited nodes and wire endpoints take priority over other visible nodes, ordered by distance from the edit in graph coordinates. A waiting preview gains priority after 150 ms. Each visible entry has a single pending state. A new output or topology invalidates older shader results and their errors.

WhimShader targets a 4 ms processing budget and up to eight draws during value edits, always giving the final and one ready node a turn. Remaining work resumes on the next tick. Once input stops the time budget alone controls the number of draws. The existing limit of two WhimShader shader submissions per update still applies. One Unity call can overrun the budget. The single-renderer change below brings all preview submissions under this limit. Secondary animation uses the current preview clock at up to 10 Hz in a focused window and 5 Hz in the background. The final and recently edited previews use the existing 20 Hz target. Edits bypass the animation throttle. Runtime shader time is unchanged.

### Rapid edit measurements, 19 December 2026

Matched Unity 6000.7.0a6 runs in Test6.6 on a GeForce RTX 5060, D3D12, 1280 × 760, 1 pixel per point. Baseline dc0bf77 plus the burst and animation instrumentation. Caches were left intact. Each gesture contains 30 edits. There were 20 repetitions per gesture on a 28-node graph with 24 visible node previews and 5 on a 56-node graph with 48 visible node previews. Every pair shows before → after. Timing values are milliseconds.

| Visible nodes / operation | First 29 inputs, median | Final after last edit, median | Edited node, median | All visible, median | All visible, p95 | Raw draws in series |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 24 / Scale | 727 → 566 | 24.5 → 20.2 | 24.5 → 20.2 | 24.5 → 25.7 | 27.2 → 27.4 | 12600 → 3607 |
| 48 / Scale | 1711 → 1240 | 58.4 → 41.3 | 58.4 → 41.3 | 58.4 → 54.5 | 62.7 → 57.1 | 6150 → 1330 |
| 24 / Rewire | 2133 → 221 | 107.9 → 176.4 | 380.5 → 223.5 | 380.5 → 223.5 | 399.2 → 273.2 | 100 → 100 |
| 48 / Rewire | 2480 → 728 | 163.6 → 196.0 | 582.6 → 322.7 | 582.6 → 322.7 | 794.2 → 745.0 | 45 → 45 |

The edited Scale preview was ready on the first processed window update after the last input for all 25 bursts. All 1540 raw pixel hash comparisons matched. Wire edits still wait for native compilation. Median time from the start of the rewire gesture to the final preview decreased from 2257 to 417 ms with 24 visible previews and from 2644 to 1038 ms with 48. The final image took longer from the last input on both graphs.

| Visible nodes / operation | Median Update | p95 Update | Maximum Update | Longest Editor callback gap |
| --- | ---: | ---: | ---: | ---: |
| 24 / Scale | 12.1 → 3.7 | 15.3 → 12.5 | 20.6 → 19.9 | 117 → 111 |
| 48 / Scale | 21.4 → 3.9 | 26.2 → 19.6 | 29.8 → 33.8 | 114 → 178 |
| 24 / Rewire | 45.9 → 8.0 | 74.9 → 73.6 | 100.6 → 135.3 | 174 → 209 |
| 48 / Rewire | 54.4 → 17.6 | 85.4 → 143.1 | 171.7 → 269.2 | 187 → 497 |

The largest measured gap occurred during the fourth rewire series with 48 visible previews. Callback intervals include work outside the window and idle time, so the difference cannot be attributed to a single rendering operation. With five samples the p95 of a gesture is the maximum.

A separate five-repetition run of the same 56-node graph had a maximum callback gap of 193 ms and a maximum window Update of 169 ms for rewiring. Its final and all-ready medians after rewiring were 189 and 308 ms. All 500 hashes matched. The earlier 497 ms spike remains in the main results. Two interrupted validation runs were discarded because the number of visible nodes changed. The benchmark rejects such runs instead of reporting less work as an improvement.

The original `CustomBenchmark(20,4,1337)` control was compared with the earlier dc0bf77 report. For single rewires the final median changed from 99.6 to 89.6 ms, and all-ready from 257.2 to 134.3 ms. The two runs both made 78 raw draws across the 20 rewires. All 160 control hashes matched. Single Scale changes went from 15.0 to 13.3 ms for the final and 15.0 to 15.1 ms for all previews.

The animation probe recorded 500 raw draws in 3.01 s before and 294 in 3.04 s after. The final preview refreshed 25 → 28 times, each of 19 animated nodes refreshed 25 → 14 times, and the five static previews did not redraw. This measures WhimShader's own renderer. It does not measure total GPU time or the native manager's draw count.

## Single preview renderer

Run the checks one at a time in an idle Editor. The additional fixture pans all expanded previews off the canvas, changes one noise Scale, returns to the graph and checks linear RGBA, Height, the alpha mask, 3D and a second Combine output. The offscreen edit must render exactly one raw texture. In the optimized window any observed native preview draw or shader submission fails this fixture.

```powershell
unity command run_script --file WhimShader~/Tests~/Run.cs --entry WhimShaderChecks.RenderPaths --project-path $project --timeout_ms 300000 --timeout 330 --format json
```

The WhimShader window keeps the Shader Graph editor, Generator and URP material setup. It disables the hidden PreviewManager render loop through the pinned 17.7 GraphEditorView constructor. The window owns one linear RGBA render per requested preview and a separate display conversion. The existing visibility test gates shader generation as well as drawing. The final forward pass goes first. Depth variants are submitted asynchronously to avoid an expensive first camera draw on renderers that use them. Only the displayed pass gates presentation.

For a repeated connection the service compares the complete generated source before reusing an in-flight pass. A different source replaces the old submission. During editing the soft work budget remains 4 ms. Once the final settles, a quiet update can start a second node shader if less than 12 ms have elapsed. No update starts more than two shader builds. Individual Unity calls can exceed either limit.

### Matched measurements

Unity 6000.7.0a6, Test6.6, RTX 5060, D3D12, 1280 × 760, 1 pixel per point. The shader cache was left intact. The reference was 108f5e2 plus measurement hooks and the same wire notification fix as the optimized build. An earlier trial exposed a double disconnect in GraphEditorView. The window now coalesces duplicate disconnect notifications by endpoint before passing the list to Shader Graph. The burst fixture checks that every graph edge has exactly one connected view after each series.

Each cell gives the median in milliseconds before → after, measured from the last edit. The 24-preview tests used 20 repetitions and the 48-preview tests used five. For five repetitions p95 is the maximum.

| Visible node previews / operation | Final | Final p95 | Edited | All visible | All visible p95 |
| --- | ---: | ---: | ---: | ---: | ---: |
| 24 / 30 rewires | 92.2 → 22.2 | 189.4 → 48.9 | 141.9 → 61.5 | 141.9 → 80.5 | 210.0 → 126.7 |
| 48 / 30 rewires | 102.9 → 72.7 | 434.4 → 153.3 | 241.3 → 109.4 | 241.3 → 210.3 | 753.8 → 521.0 |
| 24 / 30 Scale edits | 14.9 → 14.9 | 16.0 → 18.3 | 14.9 → 14.9 | 19.7 → 19.1 | 25.8 → 23.3 |
| 48 / 30 Scale edits | 40.4 → 40.3 | 42.9 → 55.4 | 40.4 → 40.3 | 53.3 → 51.5 | 56.9 → 66.9 |
| 24 / single rewire | 86.2 → 81.2 | 287.2 → 271.9 | 121.0 → 92.0 | 121.0 → 115.4 | 362.3 → 304.0 |
| 24 / single Scale edit | 12.9 → 10.3 | 15.8 → 12.0 | 12.9 → 10.3 | 15.9 → 11.9 | 19.4 → 16.2 |

The full gesture median, from the first rewire to the last result, fell from 262 to 186 ms with 24 previews and from 488 to 391 ms with 48. The input stream uses Editor updates, so the time between inputs changes with Editor load. In the 24-preview rewire scenario, median CPU time inside a processed window update rose from 4.4 to 8.9 ms as more work ran in each update. The p95 fell from 72.7 to 39.6 ms and the longest Editor callback gap fell from 136 to 102 ms.

| Operation across all repetitions | WhimShader raw draws | Hidden PreviewManager draws | Total shader builds |
| --- | ---: | ---: | ---: |
| 24 / 30 rewires | 100 → 100 | 100 → 0 | 144 → 102 |
| 48 / 30 rewires | 45 → 47 | 45 → 0 | 67 → 51 |
| 24 / 30 Scale edits | 2752 → 2743 | 1680 → 0 | 0 → 0 |
| 48 / 30 Scale edits | 1306 → 1300 | 1845 → 0 | 0 → 0 |
| 24 / single rewire | 78 → 78 | 78 → 0 | 78 → 78 |
| 24 / single Scale edit | 158 → 158 | 158 → 0 | 0 → 0 |
| All nodes outside the viewport / Scale edit | 1 → 1 | 7 → 0 | 0 → 0 |

Two intermediate images appeared while the 48-preview rewires were still arriving. The 45 visible renders after the last inputs stayed the same. In the offscreen test the seven hidden renders were six node renders and a second master render. The final image still changed and the nodes caught up when the canvas returned. Shader builds count one per material submission, regardless of how many passes it contains.

All 1,721 deterministic pixel hash comparisons matched (1,040 + 500 rapid edits, 160 isolated actions and 21 offscreen/mode/output checks). A direct float readback also verified RGBA (-0.5, 0.25, 2, 0.375). Idle and layout-only updates needed no raw render. The live animation test uses elapsed time and checks updates rather than comparing hashes at different timestamps. Over 3.08 → 3.09 s the final refreshed 27 → 29 times and the five static nodes stayed unchanged. Combined draws dropped from 381 to 299. WhimShader CPU update p95 was 7.4 → 4.2 ms.

The first animated graph opening took 1.51 → 2.20 s to finish all previews, with 731 → 758 ms to the first final. A repeat of the optimized build took 1.37 s and 711 ms. The repeat on 48 previews gave a Scale final median/p95 of 39.8/43.8 ms and a rewire final of 31.6/72.6 ms. All 500 hashes matched again. The main table retains the slower first measurements. These timings cover readiness in the Editor with caches intact. Synchronizing pixel readback happens outside the measured intervals.

## Workspace memory and UI

Run `WhimShaderChecks.Workspace` with `--args '[500,16]'` (also 100 or 300 nodes) through the same Pipeline adapter, with a 300000 ms script timeout. Use `Tests~/CompareWorkspace.ps1 -Before <baseline.json> -After <candidate.json>` to check the hashes before comparing timings. The baseline included the single-renderer and connection fixes in this working tree.

The 1280×760 window starts with two connected Gradient Noise branches and two parameter nodes. The remaining expanded Sine nodes have different inputs. The benchmark pans across the entire graph in pages of 20, at fixed zoom. The first page has 18 previews, other pages have 20. Each visit reads back both linear and displayed pixels of every expected preview and the final result. It repeats the starting page, then revisits a transit page as an extra self-check. GPU readback and memory enumeration are outside the readiness timer. The timer includes polling and a fixed settle delay on the starting page. Closing the fixture checks the lifetime of sampled render textures, materials and shaders. No assets from an existing graph are used.

The UI loop runs 16 actions per scenario on the first page. It drives GraphView transform changes, a node view position, connected input highlight enter/leave, 20 tab drag positions followed by cancellation, tab selection, alternating Nodes searches and unconstrained Create Node tree preparation. Moving the view excludes the final Undo commit. These are synchronous Editor API actions. Window Update time is sampled separately. The elapsed time through the next Editor turn (`turns`) includes Editor pacing and other work. A separate main-thread GC.Alloc probe counts events over two actions. `WhimShaderChecks.CreateMenu` additionally opens the real dropdown, checks navigation, closes it, and compares fresh and reused item trees in pairs.

### Measurements in Unity 6000.7.0a6

GeForce RTX 5060, D3D12, 1× density. The table shows sampled render target backing (MiB, color + depth), retained source text (MiB, UTF-16 payload), and the summed Unity Profiler runtime size of unique preview materials, shaders and render textures (MiB). The latter includes texture memory, so do not add these columns together. Target sizes exclude driver padding, shared resources, transient allocations between samples and allocator pools. These estimates describe preview backing. The benchmark does not sample physical VRAM.

| Nodes | Peak sampled targets | Targets on return | Retained text | Profiler resources on return | Reused pairs | Live after close |
|---:|---:|---:|---:|---:|---:|---:|
| 100 | 43.14 → 12.36 | 43.14 → 10.11 | 1.47 → 0.71 | 49.21 → 12.93 | 16 | 1 → 0 |
| 300 | 126.42 → 12.36 | 126.42 → 10.11 | 4.15 → 0.71 | 144.17 → 13.04 | 96 | 1 → 0 |
| 500 | 209.70 → 12.36 | 209.70 → 10.11 | 6.84 → 0.71 | 239.13 → 13.15 | 176 | 1 → 0 |

The return sample includes 18 visible previews, the final result, 24 recently hidden previews and eight spare pairs. Previously every visited node retained two textures, with a separate SG placeholder per node. The old master placeholder was still live after closing each window. The final run found no surviving tracked resources.

| Nodes | Unity allocated, MiB | Mono used, MiB | Open, ms | Next page p50, ms | Return, ms |
|---:|---:|---:|---:|---:|---:|
| 100 | 1166.1 → 1215.7 | 155.0 → 229.8 | 2251 → 3057 | 554 → 804 | 305 → 312 |
| 300 | 1209.7 → 1232.9 | 225.4 → 293.2 | 3639 → 3843 | 655 → 601 | 311 → 319 |
| 500 | 1268.8 → 1257.7 | 311.2 → 299.2 | 5078 → 5555 | 669 → 586 | 313 → 322 |

Unity allocated and Mono used are whole-Editor snapshots on return. They include unrelated windows, import state, test allocations and garbage awaiting collection. No forced collection was used. These values do not establish a change in total process RAM. Opening and first-page return are single measurements per run. The hot/cold separation avoids flushing a working viewport during a long pan. Revisiting evicted entries still requires regeneration.

Median wall time for each action and for a separate WhimShaderWindow.Update while that action repeats, in milliseconds on the 500-node graph. GC.Alloc shows events per action.

| Scenario | Action | Update | Next turn including Editor pacing | GC.Alloc events |
|---|---:|---:|---:|---:|
| Pan and zoom | 4.170 → 5.000 | 4.021 → 1.698 | 113.811 → 111.936 | 0 → 0 |
| Move node view | 0.033 → 0.038 | 3.595 → 0.881 | 114.605 → 114.816 | 0 → 0 |
| Highlight a branch | 0.090 → 0.115 | 3.675 → 0.895 | 116.896 → 115.736 | 0 → 0 |
| Drag, 20 positions | 0.190 → 0.184 | 3.742 → 0.943 | 108.760 → 106.448 | 47 → 0 |
| Switch tabs | 0.029 → 0.032 | 3.637 → 0.893 | 118.141 → 118.981 | 0 → 0 |
| Nodes search | 1.159 → 1.253 | 3.638 → 0.940 | 116.138 → 114.625 | 148 → 14 |
| Create Node item tree | 1.064 → 0.008 | 3.622 → 0.938 | 104.714 → 100.928 | 4083 → 2 |

Neither variant rebuilt the parameter panel or node bindings, generated shader code or rendered extra frames in these UI actions. The per-window update became cheaper on the two larger graphs. The native GraphView pan/zoom action itself and some small UI actions were slower in the first sample. On the 100-node run, pan/zoom rose from 0.83 to 3.25 ms and its Update from 0.72 to 1.23 ms. This run also had longer opening and page times. Do not infer an improvement to every gesture or the Editor frame rate.

Create Node has separate model and window costs. In ten paired openings of the real popup on the final build, forcing a fresh tree took 14.27 ms median versus 12.48 ms when reusing the tree. This measures the synchronous Show call including search setup and focus. The cached tree is restricted to ordinary canvas requests. Dragging from a port and opening in a specific context still request a compatible catalog. Search and navigation state belong to the popup.

All 1,992 raw and display hash comparisons matched across the three sizes. Against the prior single-renderer reference, another 21 hashes matched for Flat, Height, 3D, secondary outputs and offscreen edits, plus 500 hashes for five pairs of 30 rapid edits on 48 visible nodes. The latter is a cross-session correctness reference. Median final time in that series was 47.6 ms for Scale and 81.4 ms for rewires, up from 40.4 and 72.7 ms in the archived run. Median all-ready time went from 51.5 to 72.2 ms and 210.3 to 268.8 ms respectively. A repeat gave 44.1 and 77.7 ms to final and 55.6 and 211.5 ms to all-ready, with all 500 hashes matching again. This series did not show a speedup for rapid edits. Connection/Undo, scheduling, error recovery and uniform checks passed.

Across all seven UI actions the median WhimShaderWindow.Update time went from 0.69 to 0.59 ms at 100 nodes, 2.17 to 0.73 ms at 300 and 3.67 to 0.94 ms at 500. Repeat runs at 100 and 500 gave 0.36 and 0.88 ms with identical targets, pixels and zero retained resources after closing. At 100 nodes the repeat opened in 1,767 ms and the pan/zoom action took 1.09 ms, with Update taking 0.45 ms. At 500 the repeat opened in 4,943 ms and pan/zoom took 4.60 ms with Update at 1.51 ms. The median elapsed Editor turn over all actions at 500 was 114.8 → 114.0 ms. Whole-Editor Mono usage reached 491.5 MiB in the repeat. The test verifies disposal of the tracked Unity resources only.

An intermediate single-queue cache held 8.61 MiB at return but required 414 ms to return to the working page on the 500-node graph. Separating brief and longer visits brought that to 322 ms (320 ms on repeat) with 10.11 MiB at return. The original unbounded cache took 313 ms.

## Structural edits and Undo/Redo

Use one Editor at a time. The first argument selects 100, 300 or 500 nodes. The second selects 1–10 fresh documents per size. Run the same sizes on both builds and compare reports from the same Unity version, GPU and UI scale.

```powershell
$project = (Get-Location).Path
unity command run_script --file WhimShader~/Tests~/Run.cs --entry WhimShaderChecks.Structure --args '[500,3]' --project-path $project --timeout_ms 480000 --timeout 505 --format json
# Repeat for [100,3] and [300,3]. Use the matching JSON report paths for each size.
./WhimShader~/Tests~/CompareStructure.ps1 -Before $before -After $after
```

The fixture uses the Workspace graph and a 1280 × 760 window. Two procedural branches feed the output. Extra pages of nodes stay offscreen. Each run starts with 18 expanded node previews and the final preview. It adds an isolated Sine, inserts One Minus in a live branch, removes it and restores the wire, replaces a connected node, undoes and redoes the replacement, duplicates a 20-node group and pastes a three-node fragment from another graph with its own parameter.

The test checks that the inserted and replacement nodes change the output, deletion restores it and Undo/Redo restore both states. It checks retained pixels after duplicate and paste. A separate walk of the fixture's wires checks the cached dependencies and time flags for every preview, including offscreen entries. The test also validates subscriptions and port bindings and limits ordinary edits to at most 20 binding refreshes and 20 dependency traversals in this fixture. The comparison script checks the edit order, wire and property counts and two hashes per preview, one for raw pixels and one for display pixels.

WhimShader follows WhimTex's approach of keeping existing node views by identity. It reads Unity's lists of changed nodes and wires, locates added views in one pass per batch and combines repeated requests to rebuild the same preview's dependencies. A changed wire affects its consumer and downstream nodes. The final preview updates when the edit reaches an output. Custom interpolators and changes to global inputs that may affect custom code or subgraphs keep broader invalidation.

Unity's graph restoration can recreate model objects with their original IDs. Undo and Redo reattach views and rebuild dependencies. A restored node can reuse a finished shader and material only for the same ID and type, after validating the regenerated source and shader. Restored previews are rendered again.

### Measurements

The baseline used the original editor with measurement counters and the same edit sequence. The optimized build adds the dependency and work-limit assertions. The tables give medians of three repetitions per size on Unity 6000.7.0a6, RTX 5060, Windows, 1 pixel per UI point. Times are in milliseconds, before → after. This is an interactive Editor workload with existing shader caches.

- **Sync** includes the command and the first forced editor update. Undo and Redo also synchronize the native graph inside the command.
- **Update** sums time inside WhimShader window updates through completion. It overlaps Sync.
- **Final** measures elapsed time until the current final preview is observed ready. Unrelated edits can reuse the displayed result at the first poll.
- **All** includes Final and waits for all expected visible node previews. These elapsed times include scheduling between Editor updates. Pixel readback, dependency verification and report writing take place after timing.
- **Views** counts binding refreshes, including block and metadata views. **Deps** counts dependency traversals. **Builds** counts shader submissions. **Raw** counts preview renders. The starting row measures settling after setup, excluding document import and view construction.

#### 100 nodes

| Edit | Sync | Update | Final | All | Views | Deps | Builds | Raw |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Settle | 8.9 → 9.4 | 249.7 → 270 | 272.2 → 288.8 | 686.4 → 850.1 | 0 → 0 | 0 → 0 | 18 → 18 | 19 → 19 |
| Add | 83.1 → 38.6 | 69 → 26.8 | 83.2 → 38.7 | 387.9 → 333 | 108 → 1 | 100 → 1 | 1 → 1 | 2 → 1 |
| Insert | 141.6 → 108.4 | 291.2 → 238.1 | 423.5 → 386.4 | 550.6 → 488.5 | 109 → 3 | 101 → 4 | 4 → 4 | 4 → 4 |
| Delete and reconnect | 167.3 → 194 | 108.9 → 149 | 260.2 → 284.2 | 260.4 → 284.4 | 108 → 2 | 100 → 3 | 3 → 3 | 3 → 3 |
| Replace | 124.7 → 118.6 | 227.5 → 234 | 369.2 → 391.8 | 550.4 → 516.4 | 108 → 3 | 100 → 6 | 6 → 6 | 6 → 6 |
| Undo | 627.6 → 672.1 | 787.1 → 802.4 | 1107.2 → 1257 | 1650.3 → 1659.3 | 108 → 108 | 100 → 100 | 20 → 6 | 20 → 20 |
| Redo | 724.5 → 782.7 | 871.2 → 995.4 | 1249.7 → 1302.1 | 1660.9 → 1786.5 | 108 → 108 | 100 → 100 | 20 → 6 | 20 → 20 |
| Duplicate 20 | 272.8 → 296.7 | 386.4 → 428.1 | 272.9 → 296.9 | 942.5 → 1187.7 | 128 → 20 | 120 → 20 | 20 → 20 | 21 → 20 |
| Paste with parameter | 230.5 → 228.1 | 733.3 → 212 | 514.6 → 228.3 | 1603.4 → 496.4 | 132 → 4 | 122 → 2 | 42 → 2 | 42 → 2 |

#### 300 nodes

| Edit | Sync | Update | Final | All | Views | Deps | Builds | Raw |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Settle | 9.6 → 9.1 | 270.5 → 277.9 | 271.6 → 284.3 | 812.3 → 779.1 | 0 → 0 | 0 → 0 | 18 → 18 | 19 → 19 |
| Add | 227.7 → 106.7 | 170.1 → 53.1 | 227.8 → 106.8 | 578.5 → 323.4 | 308 → 1 | 300 → 1 | 1 → 1 | 2 → 1 |
| Insert | 252.3 → 182.2 | 300.1 → 237.8 | 530.5 → 456.3 | 742.7 → 588.5 | 309 → 3 | 301 → 4 | 4 → 4 | 4 → 4 |
| Delete and reconnect | 247.4 → 117.4 | 199.4 → 89.6 | 372.4 → 265.3 | 491.4 → 265.5 | 308 → 2 | 300 → 3 | 3 → 3 | 3 → 3 |
| Replace | 310.9 → 161.7 | 342.9 → 196.6 | 583.5 → 373.3 | 722 → 504.9 | 308 → 3 | 300 → 6 | 6 → 6 | 6 → 6 |
| Undo | 1664.1 → 1280.1 | 1836.3 → 1349.1 | 2975.2 → 2209.6 | 3733.6 → 2491.2 | 308 → 308 | 300 → 300 | 20 → 6 | 20 → 20 |
| Redo | 1608.5 → 1327.5 | 1803.6 → 1392.4 | 3164.7 → 2108 | 3874.7 → 2371.8 | 308 → 308 | 300 → 300 | 20 → 6 | 20 → 20 |
| Duplicate 20 | 676.4 → 394 | 689.1 → 427.9 | 676.6 → 394.1 | 1485.2 → 942.2 | 328 → 20 | 320 → 20 | 20 → 20 | 21 → 20 |
| Paste with parameter | 595.4 → 209.9 | 821.2 → 130.7 | 883.6 → 210 | 1947.8 → 387.3 | 332 → 4 | 322 → 2 | 42 → 2 | 42 → 2 |

#### 500 nodes

| Edit | Sync | Update | Final | All | Views | Deps | Builds | Raw |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Settle | 10 → 10.9 | 271.3 → 274.9 | 288.9 → 276.4 | 866.2 → 918.3 | 0 → 0 | 0 → 0 | 18 → 18 | 19 → 19 |
| Add | 403.3 → 183.1 | 295.1 → 78.3 | 403.4 → 183.2 | 602 → 444.5 | 508 → 1 | 500 → 1 | 1 → 1 | 2 → 1 |
| Insert | 600.9 → 261.2 | 389.1 → 264.9 | 872.3 → 552.1 | 1017.2 → 658.4 | 509 → 3 | 501 → 4 | 4 → 4 | 4 → 4 |
| Delete and reconnect | 425.2 → 230.2 | 333.8 → 127.5 | 557.3 → 320.1 | 650.7 → 461.2 | 508 → 2 | 500 → 3 | 3 → 3 | 3 → 3 |
| Replace | 474.1 → 336.5 | 416.2 → 291.9 | 754.3 → 638.8 | 1020.4 → 743.3 | 508 → 3 | 500 → 6 | 6 → 6 | 6 → 6 |
| Undo | 2386 → 2840.6 | 2532.4 → 2931.8 | 4669.4 → 4919 | 5350.5 → 5321.8 | 508 → 508 | 500 → 500 | 20 → 6 | 20 → 20 |
| Redo | 2295.6 → 2590 | 2494 → 2834.4 | 4571.1 → 4786.7 | 5258.5 → 5358.7 | 508 → 508 | 500 → 500 | 20 → 6 | 20 → 20 |
| Duplicate 20 | 1013.5 → 858.5 | 900.2 → 743.6 | 1013.7 → 858.7 | 1856.3 → 1812.8 | 528 → 20 | 520 → 20 | 20 → 20 | 21 → 20 |
| Paste with parameter | 602 → 441.1 | 860.9 → 229.2 | 921.5 → 441.3 | 2251.4 → 753.6 | 532 → 4 | 522 → 2 | 42 → 2 | 42 → 2 |

The three comparisons matched all 3,996 raw and display hashes across 81 sample pairs. Separate Graph, Connections, Interaction, Editing, Scheduling, RenderPaths, Uniforms and Reliability checks passed in the same Editor. At every size, a replacement refreshed three bindings and traversed six dependency sets. Cross-document paste submitted two shaders instead of 42 and kept the existing final image. At 500 nodes the median time to all visible previews fell by 67% for this paste, 35% for inserting a node and 27% for replacing one.

Undo and Redo still refreshed the full set of bindings and rendered 20 previews each. Shader submissions dropped from 20 to 6. At 300 nodes both operations finished sooner. At 500 nodes the synchronous part became slower and total time stayed near 5.3 seconds. At 100 nodes, deletion, Undo, Redo and group duplication took longer to finish. The smaller dependency counts are consistent across sizes. Three trials with Editor pacing do not establish a general speedup for history operations.
