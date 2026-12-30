# WhimShader validation on the Windows / NVIDIA workstation

Use `./Tests~/Invoke-GuardedCheck.ps1 -Check Fullscreen -Verbose` for isolated URP fullscreen rendering, preview, settings, serialization and shader import comparisons. Results go to `Temp/WhimShader/Fullscreen`. No project renderer, assets or scene changes are required.

Use `./Tests~/Invoke-GuardedCheck.ps1 -Check GraphImport -Verbose` for the four Test6.6 URP Shader Graph fixtures. It reloads converted graphs in memory, checks layout and links, then renders each pair sequentially at 288 × 288. The two text samples use the LiberationSans SDF atlas. Reports and image strips go to `Temp/WhimShader/GraphImport`.

Use `./Tests~/Invoke-GuardedCheck.ps1 -Check PassAuto -Verbose` for automatic and pinned Pass Switch previews. It renders only the final output and the color switch on an in-memory copy of Lumen Bloom. The comparison strips in `Temp/WhimShader/Previews` show Forward, Gold Rim and Combined from left to right.

Use `./Tests~/Invoke-GuardedCheck.ps1 -Check Panels -Verbose` for the workspace shortcut, tab and section folding, Shader Preview visibility, nested split sizing, anchors and workspace persistence. This opens an isolated test window with shader preview rendering suspended.

For a requested lightweight Custom Function expansion check, use `./Tests~/Invoke-GuardedCheck.ps1 -Check Expansion -Verbose`. It uses the Graph memory limits, reads the bundled ShaderLab and HLSL files, and exercises small in-memory graphs without preview rendering or asset writes. It checks history through the native graph restore action without moving the user's Undo cursor.

Use static checks first. The user reported two PC restarts during preview stress tests. Do not resume GPU or large-graph measurements without a new explicit request. Keep checks sequential and stop on the first out-of-memory error. Never automatically retry, increase the fixture size or chain multiple benchmarks after a failure.

Use `Invoke-GuardedCheck.ps1` in this directory. With no arguments it only checks system memory and GPU headroom. For a requested lightweight graph validation use `-Check Graph`. This exercises the graph model and ShaderLab source generation without opening a preview window. For an explicitly requested History benchmark, run a single size with `-Check History -Nodes <size>`. Recheck resources before starting any additional work. Do not supply synthetic measurements to Unity.

For an explicitly requested small preview check, use `-Check Light` without a node count. It opens a single 32-node fixture. Light requires 1.5 GiB of free VRAM per GPU. Only Graph and Expansion use the 1 GiB model-only reserve. History has higher minimums. A stopped Light or History run can be continued with `-Resume <checkpoint-id>` only after an explicit request and confirmed cleanup.

Keep the launcher running for the entire check. The default budget check uses the Light limits. Each guarded run checks its own limits and stops early if free space is projected to reach a reserve within three seconds. Use `-Verbose` to report real readings. Do not bypass the monitor through direct Pipeline calls. If a stop request times out, verify cleanup before considering any further work. Never retry automatically.

If measurements are missing or low, stick to offline checks. `MemoryBudget.Tests.ps1` uses synthetic readings and creates only temporary signal files. Never close applications, change page-file settings, change Unity project settings or terminate compiler processes to free memory.
