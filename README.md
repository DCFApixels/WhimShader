# WhimShader

URP shader authoring with the WhimTex workspace and Unity Shader Graph's graph model, node implementations, stage validation and ShaderLab generator.

## Requirements and installation

The first version targets **Unity 6000.7 and URP / Shader Graph 17.7.0**. It has been exercised in Unity 6000.7.0a6 on Direct3D 12. Other package versions are rejected explicitly rather than silently generating incompatible shaders.

Install this repository with Package Manager → Add package from Git URL:

```
https://github.com/DCFApixels/WhimShader.git
```

WhimTex is not a dependency. Its MIT-licensed workspace, visual controls, icons and catalog thumbnail atlas are included here.

## Authoring

Use **Assets → Create → WhimShader → Shader Graph**. A `.whimshader` file imports as a usable Shader asset. Open it, edit the graph, save, and create a material with **Create Material**. **Export ShaderLab** writes a readable `.shader` and its parameter resources; exported shaders still reference the installed URP, Shader Graph and WhimShader HLSL includes.

- Drag from a free input and release over empty space. **Value** at the top of **Create Node** creates a compatible Unity node with the input's current value. Right-click the input or its field and choose **Create Parameter** to expose the same value and connect it. Inputs with implicit geometry bindings such as mesh UVs keep their regular search.
- Right-click a parameter and choose **Use in Graph** to place another reference in the center of the view. Use **Convert to Parameter** on a supported constant or **Convert to Value** on a compatible parameter node to change how its value is stored.
- Double-click a wire or right-click it and choose **Add Reroute**. The new Reroute is selected. Deleting it reconnects the source to each destination.
- **Parameters** defines graph inputs and Group, Foldout, Tabs and Tab organization.
- **Inspector** edits parameter defaults and selected-node settings.
- **Utility → Switcher** compares numeric or color branches while editing. Connect the first source, then drag another compatible output. A temporary **+** appears below the inputs. Drop on **+** to append, between rows to insert, or directly on an occupied connector to replace its source. Release a click on a dot to select the branch that determines the output type and generated shader. Dragging a dot moves the node and preserves the selection. Other wires stay connected and dimmed. Removing the selected wire activates the nearest remaining input. A single socket remains when empty.
- Right-click a numeric wire for **Insert Switcher**, or a Reroute for **Convert to Switcher**. Converting back to a Reroute keeps only the selected input and all outgoing wires. Use **Undo** to recover the alternatives.
- Open **Generated HLSL** at the bottom of the graph or drag its grip upward. The read-only viewer uses the same syntax highlighting, line numbers and **Ctrl+F** (**Cmd+F** on macOS) search as Custom Function. **Enter** and **Shift+Enter** move between matches. Collapse and reopen the panel to return to your selection and scroll position. Edits are batched while the panel is open.
- Expand **Diagnostics** to inspect graph validation, shader import, Custom Function and preview messages. Click a linked row to frame its node or select a generated line. The viewer uses the importer's line numbering for local compiler messages. Include files and preview programs have their own line numbers. Pass names appear when Unity supplies them or the source identifies the pass.
- **Nodes** and **Create Node** share category colors, compact icons and 32×32 thumbnails. The bundled WhimTex atlas and the additional [WhimShader artwork](Tools~/BakeThumbnails.cjs) are baked offline. Browsing the catalog does not render shaders.
- Drag from **Nodes** to position a translucent node by its title. Release over the canvas to create it or press Esc to cancel. The drag preview does not compile a shader.
- Right-click a node and choose **Replace Node**. The catalog opens at the current entry. The replacement keeps its position, group, preview settings and matching connections and inline values. Ports must have a unique matching name, direction and resolved type and pass stage checks. Unmatched wires disconnect. Undo restores the original node and its wires in one step.
- Right-click an unconnected input and choose **Reset** to restore just that input's initial value. Drag a color label horizontally to shift hue in **Parameters**, **Inspector** or a node input. Press Esc to restore the starting color.
- In **Parameters**, right-click a parameter header and choose **Duplicate** for an independent copy next to it. Right-click a parameter node and use **Parameter** to switch that one node to another parameter of the same type.
- Copy, cut and duplicate retain each selected node's output, channels, Height and 3D preview settings. Pasting into the same graph reuses its parameters. Pasting into another WhimShader graph imports the referenced parameters with their parent groups and tabs. Existing parameters with matching names are left intact.
- Right-click a sticky note and choose **Hue…** to shift the colors of its current theme. **Reset Hue** restores the theme colors.
- Connected ports align vertically within four screen pixels while moving a node or a selection. GraphView's alignment takes precedence. Hold Shift to move freely.
- **Shader Settings** controls surface type, blending, clipping, render faces, depth, shadows and material overrides.
- Panels can be detached, snapped, combined as tabs, or split horizontally/vertically. The layout persists per user.
- The orange graph icon distinguishes WhimShader assets and windows from Unity Shader Graph.

The node catalog comes from the installed Unity packages, including dynamic parameter, keyword, custom-interpolator and Sub Graph entries. Nodes unavailable for this URP target remain unavailable. Native node algorithms and names are preserved. Extensions include **SoftSign**, **Inverse SoftSign**, **Unity PBR**, **Scene Lighting**, **Sample Gradient LUT** and **Sample Curve LUT**.

## HLSL function catalog

Put a line comment directly above a supported function definition in a project `.hlsl` file. The path is relative to **HLSL** in **Nodes** and **Create Node**.

```hlsl
// @whimshader-node Lighting/Rim Light
float WhimRim(float3 normalWS, float3 viewWS, float exponent)
{
    return pow(1.0 - saturate(dot(normalize(normalWS), normalize(viewWS))), max(0.001, exponent));
}
```

Search for **Rim Light** or **WhimRim**, drag the entry onto the canvas or release a wire to choose a compatible port. Inputs, outputs, return values and `inout` arguments follow the Custom Function file rules. **Replace Node** and the authoring API use the same catalog. Functions with the same menu path are distinguished by signature and file.

The index covers imported `.hlsl` files up to 8 MiB in Assets and non-Unity packages. Discovery reads declarations without compiling code, expanding macros or resolving conditional branches. Use distinct, unambiguous signatures. Unmarked helpers stay out of the catalog. Changes to a library refresh its entries after import. Each created node stores a file GUID and its own ports and draft. Use the node's **Refresh** or **Compile** after changing a signature. **Convert to Code** makes an editable embedded copy.

## Lighting and stages

The Fragment output accepts **Color, Alpha and Alpha Clip Threshold**. Connect **Unity PBR** to Color for URP lighting, or supply a color directly for an unlit result. Lighting is an ordinary node, so additional color/math operations can follow it.

**Scene Lighting** exposes main-light direction/color/attenuation, additional-light diffuse contribution, baked GI, vertex lighting, shadow mask and ambient-occlusion terms. Availability still depends on the URP renderer and its enabled features. Unity PBR follows URP's light loops and BRDF.

Vertex Position, Normal and Tangent use the same graph. A shared branch is evaluated in each stage that consumes it. Fragment-only dependencies are validated transitively; use a native custom interpolator when a vertex-computed value must be passed to Fragment.

The target is forward-only, including when used in a deferred renderer. It emits shadow, depth, depth-normal, motion-vector, meta, scene-selection and picking passes where applicable. Optional **Baked Albedo / Baked Emission** inputs describe lightmapping separately from the final lit Color; **Normal (World) / Smoothness** describe the depth-normal output. A PBR result is not treated as an albedo for baking.

## Gradients and curves

Native compile-time Gradient inputs remain available. Editable **Gradient LUT** and **Curve LUT** parameters store their authored keys and bake a linear floating-point one-dimensional texture. The matching sample node accepts normalized `T`; values outside `[0,1]` clamp to the endpoints. Sampling is a finite-resolution approximation, including for fixed gradients and sharp curve transitions.

The same LUT can be sampled in Vertex and Fragment with explicit LOD. Imported graphs retain default textures as subassets. Material edits create independent LUT data when required, with Undo/Redo support. Export produces persistent LUT assets beside the shader. `WhimLutTexture` supports runtime creation, update and binding to a Material or MaterialPropertyBlock without recompiling the shader. See [parameter details](Editor/Parameters/README.md).

## Previews

Node and final previews have **Image**, **Height** and **3D** presentation and **RGBA / R / G / B / A** channel selection. Nodes with multiple outputs can select the displayed output. Presentation settings are stored in the graph. Height reuses WhimTex's horizon renderer, height-channel/scale/texture/range settings and preview controls; it does not change the generated shader. Final RGBA buttons support independent channel combinations and drag toggling. 3D evaluates the actual shader on a mesh.

## Custom Function

Create **HLSL → Custom Function** to start with `Out = In;`. Edit the code directly on the node, configure inputs/outputs under **Ports**, then press **Compile** (or Ctrl/Command+Enter). The CodeArea includes syntax coloring, line numbers, search, selection indentation, automatic indentation and Undo/Redo. Drag its lower-right handle to resize it.

**Body** contains statements inside a generated function and supports `$precision`. **File** selects a project/package HLSL file and an entry function; ports are discovered from its signature, including matrices, resource types, return values and `inout`. **Source** contains complete function definitions and helpers. **Convert to Code** embeds a file for editing and preserves its relative include locations. **Refresh** rescans source; in File mode it also recompiles the function.

Code and port edits remain a saved draft until compilation succeeds. An invalid draft leaves the applied function and its connections intact. Renaming a body port keeps its ID; removing a port or changing its direction removes that port's existing connections when applied. File discovery reads declarations without evaluating preprocessor branches; ambiguous entry declarations require an unambiguous wrapper.

### Expand to Nodes

Compile the Body, then right-click the Custom Function node and choose **Expand to Nodes**. The command checks the applied code and ports, builds a graph on a copy and validates it before committing one undoable edit. New nodes start with collapsed previews. They use the existing group, or a new group named after the function. Undo restores the original function. The change is local to the graph and does not update any HLSL files.

```hlsl
float x = In * 2.0;
float wave = sin(x);
x += wave;
Out = saturate(x * 0.5 + 0.5);
```

The two reads of the original `x` share one Multiply. The reassignment creates a new Add. The converter reuses Split nodes and places literal vector components directly into the node fields.

| Body code | What expands |
| --- | --- |
| Numbers and vectors | Float through Float4 ports, `float`, `half`, `$precision`, constructors, casts, compound arithmetic and math functions such as `dot`, `normalize`, `smoothstep`, `pow` and `lerp`. Derivatives require fragment-compatible consumers. |
| Components | Reads and writes using `xyzw` or `rgba`. Assignments such as `v.xy = v.yx` read all components before writing. |
| Conditions | Boolean ports, scalar comparisons, `&&`, `||`, `!`, `?:` and simple `if/else` statements. Each output needs a complete value on every path. |
| Square matrices | Matrix2x2 through Matrix4x4, row-order constructors, constant row indices, `mul`, `transpose` and `determinant`. |
| Textures | Texture2D and SamplerState inputs, including Bare ports. `SAMPLE_TEXTURE2D` and `SAMPLE_TEXTURE2D_LOD` use a raw sample node that preserves explicit sampler and LOD inputs. |

For a Texture2D input named `Tex`, a Float2 input named `UV` and a Float4 output named `Out`, try this Body.

```hlsl
float4 c = SAMPLE_TEXTURE2D(Tex.tex, Tex.samplerstate, UV);
if (c.a < 0.5) c.rgb *= 0.5;
Out = c;
```

The sample uses the supplied coordinates and skips HDR decoding. Pass `Tex.GetTransformedUV(UV)` as the UV argument to apply the texture's tiling and offset. For a separate sampler use `S.samplerstate`. Bare ports pass the texture and sampler identifiers directly.

Shader Graph evaluates both inputs to Branch. Expansion rejects operations such as conditional texture reads, derivatives or division guarded by a nonzero check. File and Source functions, loops, directives, integer-only arithmetic and calls to user functions stay in code. Unsupported code and incompatible stages leave the original function in place. The parser limits source length, tokens and nesting. An expansion can create at most 96 nodes and has no live link to the original code.

## Agent authoring

Agents can discover nodes, read only graph nodes/connections, and create or patch graphs with short JSON aliases and named ports. Positions are optional: automatic arrangement reuses WhimTex's algorithm. New branches preserve existing positions; **Arrange → All Nodes / Selected Nodes** exposes the planner in the UI. Live edits validate on a copy and apply with Undo and revision checks. See [the compact agent API](Documentation~/AgentAPI.md).

Agents can also request a specific node's preview as a PNG, selecting its output, channels, Image/Height/3D mode and animation time. This works with collapsed nodes and unsaved edits without changing the graph's preview settings.

## Integration boundary

WhimShader does not patch Unity package files or use reflection to access their private members. Its Editor sources compile through an assembly reference into URP.Editor, which already has Shader Graph friend access. Its small runtime LUT helpers use URP.Runtime's assembly reference so the Editor integration can reference them without altering Unity's asmdefs. This is a version-pinned internal API dependency, not a promise of compatibility with arbitrary future Unity releases.

The serialized graph uses Unity's native MultiJson format and node versions. WhimShader-only presentation and parameter-layout nodes carry no shader code. WhimShader-authored `.shadersubgraph` files remain native Sub Graph assets and reopen in WhimShader.

## Validation

Run `./Tests~/Invoke-GuardedCheck.ps1 -Check Wires` on Windows with NVIDIA counters to exercise input values, parameter references, wire insertion, deletion and graph history on a temporary in-memory graph. This check disables preview rendering and leaves the global Undo cursor alone.

On Windows with NVIDIA counters, run `./Tests~/Invoke-GuardedCheck.ps1 -Check Switcher` for an isolated GraphView check with preview rendering disabled. It exercises the temporary port, insertion between wires and radio selection. Use `-Check Graph` for the underlying graph, history and ShaderLab checks.

See [Editor reliability and preview measurements](Documentation~/Performance.md) for the scoped regression suite, deterministic graph, timing definitions and Pipeline commands.

Explicit Editor checks live in `Editor/Validation`, `Editor/URP/WhimShaderURPValidation.cs` and `Editor/Parameters/WhimLutValidation.cs`. They cover stage validation, graph serialization, lighting and clipping on GPU, LUT sampling in both stages, parameter copy-on-write, Undo/Redo and resource export. They do not run on import. Tests may create isolated fixtures under `Assets/WhimShaderValidation`; they do not change the user's scenes or pipeline settings.

The initial Unity validation passed 6 graph/stage checks, 6 document/presentation checks, 9 LUT checks and all 32 tested URP pass compilations. The copied Height renderer matched WhimTex in 232 configurations (696 GPU comparisons; maximum difference 0). Image/Height/3D, output selection, alpha, preview collapse, save/reopen and idle render counters were checked on isolated graphs.

No player build is part of the current validation. Shadow/GI/Forward+ variants and auxiliary-pass pixel results are not an exhaustive cross-platform certification.

See [third-party notices](ThirdPartyNotices.md) for the MIT and Unity Companion source boundaries.
