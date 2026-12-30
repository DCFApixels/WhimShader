# Changelog

## Unreleased

- Preview fullscreen graphs against a built-in 3D studio, Scene View or a camera. Node and output previews share a snapshot of color, opaque color, depth and world normals.
- **Shader Settings → Renderer Requirements** lists the URP inputs used by connected fullscreen branches. **Node Settings → Extra Inputs** adds manual requirements for Custom Function code.

- Create URP **Fullscreen Shader Graphs** with a Fragment stack, **Blit Source**, **Blit UV**, fullscreen render settings and an image input for preview.
- Import URP Fullscreen Shader Graphs and single-pass ShaderLab blits. Compare original and converted fullscreen effects on a shared image. ShaderLab conversion also handles global numeric constants, simple early color returns and RGB fragment outputs.

- **Assets → Convert to WhimShader** now imports Unity Shader Graph assets and materials with a single URP Lit or Unlit target. Lit inputs feed **Unity PBR**. Unlit Base Color feeds **Fragment Color** directly. Review **Original / Converted / Difference** before saving a new graph.
- The import report lists isolated nodes skipped because the source target disallows them. Import stops if any such node has a connection.

- **Pass Switch** previews now follow Shader Preview by default. **Auto** shows the current pass and uses Forward for Combined. Pin a pass per switch in **Node Settings → Preview → Pass**. Downstream previews and input markers follow that choice without changing the final image or the generated shader.

- Press **Tab** on the graph canvas or choose **View → Hide Panels (Tab)** to temporarily hide and restore floating panels without changing the saved workspace.
- Double-click a panel header to collapse it in place. Stacked sections fold into tab rows and side-by-side sections into vertical strips. Click a folded tab to restore its section. The workspace remembers folded sections, split proportions and edge anchors.
- Shader Preview pauses rendering while hidden or collapsed. Double-click its header to collapse or expand it.

- **Node Settings** shows node-specific controls first. **Preview**, **Advanced** and **Information** start collapsed and remember their state per node while the window is open. Choose the Pass Switch preview under **Preview → Pass** and edit precision and sampling options under **Advanced**.
- The **⋮** shortcuts on height previews and the Geometry header open the relevant section in **Node Settings**. Right-click the **Source** port to access **Remove Geometry**.
- **Convert to WhimShader** shows graph counts and renders **Original**, **Converted** and **Difference** on demand. Warnings and the full report start collapsed on success. Errors expand the report, with a **Bake Variant** shortcut when the variant limit is exceeded. Shaders without user keywords hide **Mode** and show **Keep State Bindings** when applicable.
- Branch inputs share Reroute's selection marker. Hover over a port to see whether the marker indicates a manual choice, graph default, preview pass or predicate. Connected runtime predicates leave both alternatives unmarked.

- **Shader Settings** keeps surface, face, clipping and shadow controls visible. **Advanced** holds depth, material overrides and other URP options. **Import Settings** identifies which Forward and custom pass values come from ShaderLab and lets you restore manual controls without losing the imported bindings.

- Simplified the graph toolbar. The arrow beside **Save** opens Save As, Compile and Export ShaderLab. **View** groups framing, panel visibility and Reset Layout. Sub Graphs hide shader export and material creation.

- **Preserve Keywords** imports editable Boolean and Enum switches from ShaderLab. **Bake Variant** keeps the branch selected by a material or the shader defaults. Both modes support the import report's side-by-side comparison.
- Import from a material or shader and carry over the render queue and property-driven Blend, Cull, ZWrite, ZTest and AlphaToMask settings. **Use Imported States** lets the graph take over these settings later.

- **Convert to WhimShader** imports simple URP Lit passes into editable Unity PBR graphs. Metallic and Specular workflows, main light outputs, texture inputs, clipping and per-pass lighting variants survive conversion. **Match Source Lighting** switches between the imported variants and the full URP set.
- **Compare** renders Original, Converted and an 8× Difference in the import report for Lit and Unlit shaders. Preview the defaults or select a material and inspect raw RGB and alpha errors before saving.
- Fixed URP keyword merging so additional lights, soft shadows and other enum groups with an empty prefix remain separate.

- **Highlight Pass Branches** in the final preview’s pass menu dims only nodes and wires used exclusively by other passes. Newly placed nodes and unfinished branches stay at full opacity. Turn highlighting off independently of the selected pass.

- Expanded node previews sit flush against the bottom border. Collapsed previews keep the same button size and position.

- **Interpolator** and parameter nodes share Unity’s rounded pill on the canvas and while dragging from Nodes. The port background stays transparent, and both use the same hover and selection styling. Shared theme values and component styles now cover ports, previews and Reroute.

- **Vertex → Custom Interpolator** now pairs a named vertex output with compact Fragment readers. Drag the name onto the canvas, pick it from **Interpolators** or choose **Create Interpolator** on a wire. Node Settings, highlighting, navigation and the compact graph API share the same declaration. Existing **Vertex To Fragment** nodes migrate on load. **Lumen Bloom** demonstrates the new workflow with generated petals and the Gold Rim pass.

- **Node Settings** now controls the workflow, normal space, specular highlights, environment reflections and clear coat of each **Unity PBR** node. **Scene Lighting** can hide groups of unused outputs while keeping connected ports visible.
- **Custom Function → Signature** shares the node's draft, port ordering and compile checks. **Reroute Inputs** lets you name branches and switch the active input without moving wires.
- Clicking a parameter name on the canvas now selects the parameter node. Hovering or clicking its label no longer highlights or selects a connected branch.
- **Node Settings → Information** starts collapsed and shows the selected node's shader stages, passes, resolved precision, preview mode and output types. Hover over the stage or pass list to see which stages use the node in each pass. The analysis follows Pass Switch and Reroute selections, Geometry, custom passes and vertex interpolators.
- **Shader Settings** and **Node Settings** share the panel above the final preview, with **Shader Settings** open by default. The detachable **Node Settings** tab follows the selection and shows Shader Graph's own controls for Precision, Preview and node-specific settings. Material defaults stay in **Inspector** and native graph options are under **Shader Settings → Graph Settings**.
- Node previews inherit Image or 3D through collapsed branches, selected Reroute inputs and the selected preview pass on Pass Switch. The highlighted icon shows the resolved mode. Click a pinned icon again or choose **Inherit** in **Node Settings** to resume automatic selection. On-demand PNG previews use the same rule.
- **Node Settings** now supports assigning and grouping Pass Switch inputs, selecting a pass for node previews, and editing named vertex interpolators. Geometry settings show per-input topology, copies and the maximum emitted vertex count.
- **Node Settings** and the node toolbar share preview modes, output selection and channel masks. The final preview stays independent.

- Choose a **Mesh** in the final preview's **3D → ⋮** menu. The graph remembers the mesh for all 3D previews. Clearing the field restores the sphere. Switching meshes reuses compiled preview shaders.
- **Stage** in the same menu shows generated faces before deformation, vertex results with interpolated normals or the final shaded surface. Stage selection stays local to the window and works with Forward, individual custom passes and Combined.
- The final 3D preview leaves extra room around the default sphere when Geometry is enabled, so the outer petals of Lumen Bloom fit in the frame.
- The Unlit ShaderLab importer converts additional supported passes to **Custom Passes** and routes their vertex and fragment outputs through **Pass Switch**. It shares material parameters, keeps each pass's varyings separate and reports LightMode tags to request from URP.
- **Custom Passes** gained **Straight Alpha**, **Premultiplied Input** and **Add** blend modes to preserve the blend factors of imported shaders.
- Geometry passes declare the geometry shader requirement explicitly. Single-copy generation omits the redundant loop, removing the warnings from Lumen Bloom.

- Added the **Lumen Bloom** example graph showing generated petals, the PetalUV interpolator and a separate Gold Rim pass.
- Added an optional **Geometry** section to the Master Stack. Drop a geometry output on Vertex or choose **Vertex → + → Geometry**. Existing Geometry Stage graphs migrate on load, keeping Position expressions and pass assignments. Folding a section only changes its presentation.
- **Pass Switch** now routes geometry with per-input topology and copies. Empty overrides inherit Default. **Source Mesh** explicitly bypasses generation in a selected pass.
- The optional **Shader Stage** color mode marks geometry, vertex, fragment and shared branches.
- Added six primitive inputs, eight generators and strip controls, **Merge**, **Transform Geometry**, **Subdivide**, **Extrude**, **Geometry Branch** and **Iteration**. Each input primitive can emit up to 24 vertices including copies. Geometry requires hardware geometry shader support.

- New graphs start with **Position** in Vertex and **Color** and **Alpha** in Fragment. The **+** menus show only supported outputs that are still available. Enabling Alpha Clipping adds its threshold. Disabling it keeps connected or edited thresholds.
- Custom interpolators support Float through Vector4. Interpolation options include Linear, No Perspective and No Interpolation. Pass Switch can restrict interpolation to individual passes.

- Merged **Switcher** into **Utility → Reroute**. Dropping either end of a wire on empty canvas puts **Reroute** first in the menu. Existing standalone Switcher nodes have no migration.
- Drag a compatible wire near a Reroute to see a translucent row on that node. Drop above or below to extend the node in that direction while keeping the existing inputs in place. Drop between inputs to insert a branch. The output stays put until you release the wire.
- Click a dot to select a branch or drag it to move the node. Disconnecting the active input selects the nearest remaining branch. The selector disappears when only one input remains. **Keep Selected Input** removes the alternatives in one undoable edit.
- Reroute supports numeric, Boolean, matrix, texture, gradient and sampler connections. Only the selected input contributes to previews and generated shaders. Deleting a Reroute reconnects that source to its consumers.

- Removed the dangling line beside **Pass Switch** inputs and other sockets without an inline value field. The **Default** field keeps its line.
- Fixed **Pass Switch** node previews failing to compile after adding a pass or switching to a connected Forward input. Inactive inputs on both **Pass Switch** and **Reroute** now stay out of the output list during generation.
- **Custom Passes** now starts collapsed. Pick one of six editable presets, copy **Light Mode** for Render Objects and expand **Advanced** for depth, mask and stencil. **Insert Pass Switch → + New Custom Pass...** keeps the existing input on Default in one undoable edit.
- A new pass’s **Light Mode** tag follows its name until you edit or copy the tag or assign the pass to a **Pass Switch**. Later renames preserve the tag.
- The final preview offers **Forward**, an isolated custom pass or **Combined** when a graph has custom passes. The canvas highlights contributing Pass Switch inputs and dims inactive branches. Individual node previews still show Forward.
- Added [Custom Passes](README.md#custom-passes) to **Shader Settings**. Each pass has a ShaderLab name, Light Mode tag and independent face, blend, depth, color mask and stencil settings. Custom passes appear in **Pass Switch** and input port menus. Renaming preserves connections and deleting a pass keeps shared inputs intact.
- Added **CustomPasses**, **CustomPassUI**, **PassPreview** and **Outline** checks, including a URP Render Objects comparison on one mesh with the same material.

- Added **PassSwitch** to compile all eight standard URP passes and verify that vertex and alpha overrides stay independent through Undo and Redo. The **Graph** check covers the same branch selection without compiling a shader.
- Added **PassSwitchScene** to compare two clipped discs in a temporary URP scene. It checks that only the cast shadow changes when **Shadow Caster** inverts Alpha and saves a comparison image under `Temp/WhimShader/Previews`.

- **History** now measures the editor's delete and reconnect commands and tracks preview resources across both documents. **History** and **Light** verify that neighboring nodes keep their views through Undo and Redo, and report how many preview resources were tracked and how many remain after cleanup.
- The **Reroute** and **Wires** checks cover insertion direction, output stability, selection, type inference, catalog shortcuts and reconnection after deletion. **Graph** checks that Undo and Redo restore the position and wires together.

- Restored node color strips under the header. **Color Mode** now sits at the right end of the toolbar and remembers the WhimShader selection independently of Unity Shader Graph.

- Fixed backlit **Unity PBR** previews. Node, graph and agent previews now share a key light, and specular highlights follow the camera. **Scene Lighting** and **Main Light Direction** keep their opposite URP direction conventions.

- Added **Colors** to check toolbar placement and node colors, and **Lighting** to check diffuse light and specular highlights on a preview sphere. **Graph** also checks the generated lighting code without rendering.
- The Windows test runner now supports [monitoring memory without enforcing reserve or growth limits](Documentation~/Performance.md#memory-checks-for-local-runs). Limits remain enabled by default. Each Unity project can opt in locally.

- **Utility → Pass Switch** selects a numeric or color branch for each of eight standard URP passes during shader generation. In a main graph, right-click a compatible input port and choose **Insert Pass Switch** to keep the original source on **Default**. Multiple passes can share one input. Empty overrides inherit **Default** and node previews follow Forward.

- **Assets → Convert to WhimShader** identifies the main Unlit color pass and reports which passes were converted or skipped. Review active include snapshots, converted properties and nodes, retained HLSL and limitations before creating a separate graph. Existing shaders and materials stay untouched.
- Unlit import now follows nested helper calls, local HLSL and CG includes, simple macros and conditions. It preserves raw HDR uniforms, half return conversions, tangent XYZ, vertex and instance IDs, front-face tests and top-level alpha clipping or conditional discard.
- Changing the shader or an active include before saving prompts a fresh review. The importer reports ambiguous passes, recursive includes, excessive macro expansion and unclosed macro calls.

- **Convert to Custom Function** turns selected calculations into editable HLSL, infers typed input and output ports and preserves connections across the selection. Shared inputs and outputs keep their fan-out. Undo restores the original nodes.

- Right-click a compiled Custom Function in **Body**, **Source** or **File** mode and choose **Expand to Nodes** to turn its HLSL into editable nodes. The command preserves input values, shared calculations and outgoing connections, arranges only the new nodes and supports one-step Undo.
- Hybrid expansion follows nested helpers and preserves isolated loops, guarded expressions and integer calculations as editable Custom Functions connected to native nodes. Multiple outputs from the same block share one function.
- Body expansion supports component writes, scalar comparisons and logic, simple `if/else` and `?:` expressions, square matrix operations and raw Texture2D sampling with optional explicit LOD. Repeated channel reads share a Split node.
- WhimShader bundles UnityShaderParser for HLSL expansion. When the converter cannot safely isolate a block or resolve an entry, it leaves the original function intact and reports the reason.
- The guarded **Expansion** check covers bundled shaders, stage validation, graph Undo/Redo, serialization and ShaderLab generation without GPU previews. It also compares vertex positions, UVs and RGBA from reopened Unlit graphs with CPU reference formulas and checks the alpha discard boundary.
- Memory checks now distinguish short spikes from sustained growth across a rolling sample window. Model-only Graph and Expansion require 1 GiB of free VRAM per GPU. RAM, commit and preview test reserves are unchanged.

- The editor reuses the pending preview queue and only sorts it when the order changes. Moving or collapsing a node updates its visibility locally. Panning, zooming and resizing refresh the viewport. Animated previews wake on their own deadlines. The final preview and recent edits retain priority, and older requests still get a turn.
- Added a memory-monitored **Scheduler** check for preview priorities, visibility and animation timing without GPU preview renders.

- Added **Value** at the top of compatible input searches, **Create Parameter** on unconnected inputs and **Use in Graph** in Parameters. Value and parameter creation copy the current input value. Conversion commands now read **Convert to Parameter** and **Convert to Value**.
- Adapted WhimTex's wire bends for short connections. Double-click a wire or choose **Add Reroute** to insert and select a Reroute at the pointer. Deleting it reconnects downstream inputs.
- **Reroute** uses WhimTex’s rounded 48 px body and inset ports.
- **Generated HLSL** now has a resizable, read-only viewer with syntax highlighting, line numbers and Ctrl+F or Cmd+F search. It opens on demand, batches source updates and restores the selection and scroll position when reopened.
- Added a collapsible **Diagnostics** list for graph validation, Custom Function, preview and shader import messages. It groups messages by shader pass when available, links to nodes or generated lines and clears obsolete results independently for each source.

- Added eight dedicated thumbnails in **Nodes** and **Create Node** for **Floor**, **Ceiling**, **Round**, **Truncate**, **Flip**, **Negate**, **Fraction** and **Sawtooth Wave**.
- Added 13 distinct thumbnails in **Nodes** and **Create Node** for controls, identifiers, colors and gradients, including separate artwork for **Reroute**, **Dropdown** and **Keyword**.
- Added 17 distinct thumbnails in **Nodes** and **Create Node** for numeric inputs, vectors, matrices, textures, **Scene Color** and **Preview**.
- All six **Artistic / Normal** nodes now have distinct relief thumbnails in **Nodes** and **Create Node**. **Normal From Height** shows concentric ridges and **Normal From Texture** shows a mountain landscape.
- Added 16 dedicated thumbnails to **Nodes** and **Create Node** for parallax, angle conversion, rotation, math curves, **Invert Colors**, view vectors, texture sampling and texture assets. **Parallax Mapping** shows a blue iris and **Parallax Occlusion Mapping** shows raised paving stones. **View Direction** and **View Vector** now have distinct icons.
- **Sample Texture 3D** now shows an isometric RGB cube.
- Added 13 dedicated thumbnails to the atlas shared by **Nodes** and **Create Node**. The new artwork distinguishes lighting nodes, texture array, 3D and cubemap samples, and the three surface directions. **Position** shows a UV gradient on a sphere and **Screen Position** shows it on a monitor. Unity still hides the legacy **Reflection Probe** node from search.

- Added 32 thumbnail designs for **Nodes** and **Create Node**, including scene depth, material response, mesh deformation, shape masks, Sub Graphs and custom interpolators. Default Texture, Render Type Branch, Texcoords and Flipbook Blending now reuse WhimTex artwork. Named HLSL functions, keywords and dropdowns use their node type to select a thumbnail.
- Light now reports when the preview window finishes drawing and the delay until the next readiness poll. The optional [`-CompareReconnect` check](Documentation~/Performance.md#where-the-reconnect-time-went) compares global and selective cache invalidation after an HLSL edit and verifies that reconnecting an unchanged branch reuses its shader.

- Undo and Redo now update changed connections and restore supported ungrouped calculation nodes without replacing unrelated views. Complex selections still use native graph history.
- Each preview window can reuse up to six completed shaders after a rewire, deletion or history change. The cache checks the generated source and pass and retains no extra render textures.
- Importing an HLSL file now invalidates only the previews and cached shaders that depend on it. The check follows nested includes and handles moves and deletions.
- Light now compares four alternating wire edits, tracks cached shader memory and checks that restored ports and their neighbors survive repeated Undo. It also checks direct and nested HLSL changes, unrelated imports and reconnecting a branch after its include changed.

- Undo and Redo now restore ungrouped node positions and built-in numeric parameter defaults in place. Changes to groups and contexts keep Unity's full graph history. Restoring a graph can reuse parameter controls from native categories and defer updates to hidden panels.
- Added [tagged HLSL functions](README.md#hlsl-function-catalog) to **Nodes**, **Create Node**, wire searches, **Replace Node** and the authoring API. Use `// @whimshader-node Category/Name` above a function. The catalog reindexes changed libraries and each node retains its own file binding and ports.
- Extended the [guarded Light benchmark](Documentation~/Performance.md#light-measurements-for-local-undo-and-the-function-catalog) to check GraphView moves, unnecessary view rebuilds, mixed Undo groups and creating, undoing and redoing a node from an HLSL file.

- Moving nodes records their positions for saving and Undo without regenerating or recompiling the final preview shader.
- Undo and Redo now rebind compatible fields in Parameters and Inspector to the restored properties. The panels rebuild when the layout or field definitions require it.
- Undo and Redo can reuse completed shaders and static preview images when the restored dependencies, settings and values match. Numeric parameter changes can reuse the shader and redraw the affected previews. Other edits still check generated source before reusing a shader.
- Added a guarded 32-node Light benchmark with separate UI and visible preview measurements, pixel checks and native Undo/Redo. Light and History can resume from verified checkpoints. Workspace and structural checks reuse temporary readback textures within each batch.
- Added RAM, Windows commit and NVIDIA VRAM monitoring for Graph, Light and History, with higher reserves for History. The launcher requests a stop if a reserve is breached, the current rate of use would reach it within three seconds, or monitoring fails.

- Structural edits now refresh added nodes and affected ports and rebuild preview dependencies along the changed branches. Pasting a fragment with a new uniform can keep unrelated previews and the final image intact.
- Added `WhimShaderChecks.Structure` and `Tests~/CompareStructure.ps1` to measure structural edits at 100, 300 and 500 nodes, check offscreen dependencies and compare raw and displayed pixels across runs.

- Added **Reset** for individual unconnected node inputs and hue dragging on color labels. A single Undo restores the color before the drag.
- Added **Duplicate** to parameter headers and a **Parameter** submenu to change a single node's binding while keeping compatible wires.
- Added sticky note hue controls. Copy, paste and duplicate retain note colors, preview channels, output choices and display modes. Cross-document paste carries the referenced parameters and their nested layout without replacing existing values.
- Added `WhimShaderChecks.Editing` for editor commands, Undo/Redo, clipboard transfers, save/reopen and final preview comparisons.

- Added **Replace Node** to the node context menu. The catalog highlights the current node. Replacement preserves position, group, custom color, preview settings, and compatible values and wires. Unmatched wires disconnect. One Undo restores the original node and its connections.
- Adapted the translucent drag preview from WhimTex. Dragging from **Nodes** leaves the graph and preview queue untouched until drop.
- Connected ports now align vertically within four screen pixels when moving a node or selection. Native alignment takes priority. Hold Shift to skip snapping.
- Fixed a missing preview when replacing a node twice before the next Editor update. Both edits remain individually undoable.
- Added `WhimShaderChecks.Interaction` to verify replacement, drag cancellation, placement, snapping, Undo/Redo and restored preview pixels.

- Reduced offscreen preview memory. The graph keeps bounded caches for recently viewed nodes and longer visits, recycles up to eight texture pairs and releases unused Shader Graph targets. Closing the view now cleans up the master placeholder.
- Reused unrestricted Create Node item trees and search aliases. Nodes search filters the existing hierarchy. Tab drags only move adjacent headers when the insertion slot changes.
- Added [workspace benchmarks](Documentation~/Performance.md#workspace-memory-and-ui) for 100, 300 and 500 nodes. On the 500-node graph, estimated preview target memory after returning to the starting view fell from 209.7 to 10.1 MiB. Median window Update time across seven UI actions fell from 3.67 to 0.94 ms. The GraphView pan and zoom call itself took longer. All 1,992 raw and displayed preview hashes matched.

- WhimShader now renders each requested preview directly with Unity's Shader Graph generator. The hidden native preview loop stays off in WhimShader windows. The final image has priority and keeps linear HDR and alpha for channel, Height and 3D views.
- Fixed a GraphView exception when rapidly removing and reconnecting the same wire before the next window update.
- Added [render-path measurements](Documentation~/Performance.md#single-preview-renderer), offscreen and pixel checks. In the single-renderer comparison with 24 visible node previews, median final latency after 30 rapid rewires fell from 92 to 22 ms and all visible previews settled in 81 ms instead of 142 ms. With 48 visible previews the final fell from 103 to 73 ms. Later runs with the bounded cache measured 78–81 ms for the same 48-preview scenario.

- Preview scheduling prioritizes the final image, the last edit and nearby visible nodes. The queue batches rapid edits, gives waiting previews a turn and discards obsolete pass results and diagnostics after a wire or output change.
- WhimShader targets 4 ms of preview work per update and up to eight draws during value edits. Secondary animated previews refresh at up to 10 Hz in the focused window and 5 Hz in the background. Runtime shader generation and animation are unchanged.
- Added [rapid editing and animation benchmarks](Documentation~/Performance.md#rapid-edits-and-animation) with 30 edits per gesture, per-node pixel checks and output recovery tests.
- With 24 visible previews, the median time for all previews to settle after the last of 30 rewires fell from 380 to 224 ms. The final image alone took longer after that last edit (108 to 176 ms). For single rewires, the final image improved from 100 to 90 ms.

- Editing a uniform in Parameters or Inspector now updates its fields and dependent previews. Moving parameters between groups reuses compatible fields. Simple validated live patches can preserve existing node instances and Undo history.
- Static channel and Flat/Height changes reuse the rendered result. Idle graph windows skip unchanged node and parameter work, and the node palette reuses its catalog until the graph or project changes.
- Hovering a connected port label now highlights its branch using a cached index of incoming and outgoing wires.
- Added Inspector benchmarks for 28 to 300 nodes with adjustable branch count and chain length, pixel hash comparisons between runs, and regression coverage for color, textures, LUTs, layout, Height and Undo/Redo.
- In [matched Unity runs](Documentation~/Performance.md#matched-unity-runs-19-december-2026), 30 Inspector Float edits required 120 preview draws, down from 750. All 400 pixel hashes matched. Median final preview latency after rewiring rose from 79 to 100 ms.

- WhimShader preview updates now follow changed inputs through their dependent branches when connecting or disconnecting nodes. Independent previews stay cached, including the final image for edits outside the output path. Reusing a native preview material no longer consumes a shader build slot.

- Fixed shared vertex and fragment branches and kept derivative-dependent nodes, including Rounded Polygon, out of vertex paths. The authoring API now rejects undefined enum values and ambiguous unsaved creation requests.
- Graph windows follow asset renames by GUID. Save and API writes detect external changes, deletion and read-only files. Save As can preserve an unsaved copy.
- Refreshed Shader Settings after Undo, Redo and live graph replacement. Expanded Generated HLSL follows edits. Compile checks the imported shader or Sub Graph and detects the error-shader fallback.
- Preserved Sub Graph identity when upgrading or checking Custom Functions. Repeated ShaderLab exports reuse tracked default LUTs and unrelated Undo operations skip unchanged LUTs.
- Added isolated editor regression checks and a repeatable [UI and preview benchmark](Documentation~/Performance.md). On the 28-node test graph, 20 rewires required 78 preview draws, down from 500. All 80 pixel comparisons matched.
- Kept WhimShader's Custom Function node and inspector changes local to WhimShader. Unity Shader Graph retains its own Custom Function entry and editor.

- Allowed project-specific Whim Surface subtargets to customize pass setup while retaining the standard Shader Settings panel.
- Terminated Unity metadata files with newlines so their final YAML keys import correctly.

- Added compact agent authoring and optional Pipeline commands for node discovery, topology inspection, detailed queries and revision-checked batches, with persistent aliases, parameter defaults, native validation and live Undo/Redo.
- Adapted WhimTex's automatic arrangement to native graphs. Agent-created nodes no longer require coordinates; existing and explicit positions are preserved. Added Arrange All / Selected in the editor.
- Added on-demand node preview PNGs for agents, with output/channel selection, Image/Height/3D modes and explicit animation time. Requests use unsaved graph state and the existing preview renderer without altering graph data or presentation settings.

- Fixed stretched and blurred catalog thumbnails by preserving the atlas source dimensions and disabling texture compression and mipmaps, matching WhimTex's import settings.
- Reused existing atlas thumbnails for additional native texture, coordinate, matrix, normal, lighting and conversion nodes in both Nodes and Create Node. Parameter entries now choose thumbnails by their value/resource type; compact icons remain unchanged.
- Rebuilt Custom Function with a working default, an on-node WhimTex CodeArea, editable ports, resizable code, separate saved drafts and explicit compilation. Invalid drafts retain the last applied function.
- Added HLSL file/function selection, signature-derived ports including returns and inout, and conversion to embedded full source while retaining relative include paths. Existing native functions retain their code, slot IDs, defaults and connections when opened in the new editor.

## 0.1.0 — 2026-11-22

- Added a URP runtime shader editor with native Shader Graph node discovery, serialization, stage restrictions and ShaderLab generation.
- Added Unity PBR and Scene Lighting nodes with an unlit-style final output, shared vertex/fragment branches and native custom interpolators.
- Ported WhimTex's docking workspace, node presentation, catalog, category icons and thumbnail atlas. Added the Shader Settings panel and an original orange WhimShader icon.
- Ported connected port-label branch highlighting and selection, including downstream output branches, Ctrl/Command addition and cancellation when dragging nodes.
- Added parameter groups and material presentation, editable gradient/curve LUTs, SoftSign and Inverse SoftSign.
- Copied WhimTex's node preview hierarchy, collapse/expand controls, upward output menu, loading indicator, final-preview header and RGBA channel controls. Added 3D beside the existing Image and Height modes.
- Copied WhimTex's horizon-based Height renderer and its channel, scale, texture and range settings. GPU comparison covers 232 configurations with no pixel differences.
- Persisted node/final preview modes, output/channel selection and Height settings in the graph, including Undo/Redo and reopen validation.
- Added native Sub Graph authoring, material creation and ShaderLab/resource export.
- Added explicit Editor/GPU validation for serialization, stage diagnostics, lighting, clipping, LUT sampling and material resource lifecycle.
