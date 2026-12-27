# WhimShader agent entry point

For graph authoring use the compact JSON API instead of editing native MultiJson or writing a C# graph builder. Start with [Documentation~/AgentAPI.md](Documentation~/AgentAPI.md); do not read the complete catalog up front.

- `whimshader_sessions`: discover open graphs, including unsaved state.
- `whimshader_inspect --path ...`: only nodes, wires and revision. Use `details:true` and `ids` through `whimshader_graph` for selected-node values/settings.
- `whimshader_catalog --query ...`: bounded discovery; `--node ...` describes one node.
- `whimshader_graph --requestPath ...`: create, patch or arrange. Use aliases and named ports; omit positions. Existing graphs require `expectedRevision` from inspection.
- `whimshader_preview --path ... --node ...`: on-demand PNG of a chosen node/output, including unsaved edits. Open returned `imagePath` with an image viewer. Optional `output`, `size`, `mode`, `channel`, `time`; no need to expand the node.

Target the intended Unity project explicitly. Pipeline is optional; the same public `DCFApixels.WhimShader.WhimShaderApi` methods work from Editor C# / eval. Compile through Unity, never standalone MSBuild/dotnet. Do not access private Unity APIs through reflection.

Live patches default to unsaved edits with Undo; use `save:true` when saving is authorized. Create never overwrites. After a timeout inspect before retrying. Preserve user positions unless full arrangement is requested. Keep native stage/type validation and Custom Function compile checks.

## Editor UI

- Find the existing component before adding a visual variant. Use the same view binding on the graph and in the palette drag preview. For compact readers extend `WhimShaderPill.Supports`. Keep the native GraphView Pill, port and selection hierarchy.
- Put shared colors, sizes, spacing and radii in `Editor/UI/WhimShaderTheme.uss`. Use the Editor theme and native control metrics. Record the source of any new fixed measurements.
- Keep each rule with its component. Window and workspace styles own layout. Node, port, pill, reroute and preview styles live under `Editor/UI/Nodes`. Avoid duplicate selectors and compensating overrides in the window stylesheet.
- Check the laid-out UI in Unity. Compare the actual background image, inner fills, text and connector positions, hover and selected states against the existing component. Use the guarded `StageSettings` check for reader and palette preview parity. Follow `Tests~/AGENTS.md` for validation.
