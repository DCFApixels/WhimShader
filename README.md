# WhimShader

URP shader authoring with the WhimTex workspace and Unity Shader Graph's graph model, node implementations, stage validation and ShaderLab generator.

## Requirements and installation

The first version targets **Unity 6000.7 and URP / Shader Graph 17.7.0**. It has been exercised in Unity 6000.7.0a6 on Direct3D 12. Other package versions are rejected explicitly rather than silently generating incompatible shaders.

Install this repository with Package Manager → Add package from Git URL:

```
https://github.com/DCFApixels/WhimShader.git
```

WhimTex is not a dependency. Its MIT-licensed workspace, visual controls, icons and catalog thumbnail atlas are included here.

## Fullscreen effects

Choose **Assets → Create → WhimShader → Fullscreen Shader Graph**. The new graph connects **Blit Source** to **Fragment → Base Color** and **Alpha**. Insert a color operation between them or use **Blit UV** to offset the sampling coordinates. Its **Texel Size** output contains inverse width, inverse height, width and height. **Blit Source** supports Linear and Point filtering with clamp addressing.

The fullscreen graph has one Fragment stack. **Shader Settings** uses the URP Fullscreen controls for blending, depth, stencil and material overrides. The source selector in **Shader Preview** is local to the window.

| Source | Preview |
| --- | --- |
| Image | Default. Choose a Texture2D in **Blit Source** or clear it to restore the test pattern. |
| 3D Scene | An isolated URP studio with curved surfaces, hard edges, shadows and overlapping silhouettes. |
| Scene View | A square snapshot from the last active Scene view camera. |
| Camera | Select a camera in the scene. **Refresh** updates either camera view after you move it or change the scene. |

The scene modes share one 512 × 512 capture across the graph. **Blit Source** reads frame color, **Scene Color** reads the opaque copy, **Scene Depth** reads depth and **URP Sample Buffer → Normal World Space** reads world normals. A snapshot uses a temporary camera without post-processing, camera stacking or editor overlays. Check motion vectors, stencil tests and injection timing in the destination renderer.

**Shader Settings → Renderer Requirements** lists the settings for the Full Screen Pass Renderer Feature. It follows connected Fragment inputs, the selected Reroute input, Sub Graph dependencies and keyword variants. **Fetch Color Buffer** supplies Blit Source. **Color** requests the opaque texture. **Depth** makes sampled depth available. **Bind Depth-Stencil Attachment** enables testing and writing depth or stencil. For dependencies hidden in custom HLSL, select the WhimShader Custom Function and set **Node Settings → Extra Inputs**. These hints add to automatically detected inputs.

Save the graph, create a material and add a **Full Screen Pass Renderer Feature** to your URP Renderer. Select that material and pass index 0 (**DrawProcedural**). Choose the injection point and match the switches and input flags shown in **Renderer Requirements**. Editing the graph leaves the renderer configuration unchanged.

## Importing shaders

### Unity Shader Graph

Select a `.shadergraph` or a material that uses it and choose **Assets → Convert to WhimShader**. The source needs a single URP Lit, Unlit or Fullscreen target with color writes enabled. The converter works on a copy of the graph. Nodes, wires, groups, notes, properties, keywords, Sub Graph references and vertex interpolators stay editable. File-based Custom Functions continue to use their original HLSL sources.

Lit inputs feed **Unity PBR → Fragment Color**. Unlit Base Color feeds **Fragment Color** directly. Check **Warnings** for inactive surface inputs and material-specific overrides. The optional **Material** supplies comparison values only. **Compare** renders the forward pass on a sphere, so meshes with special vertex data such as SDF text may need a separate scene check. **Difference** amplifies absolute RGB error eight times.

The report lists isolated nodes that the original target disallows and which the importer skips. A connection on such a node stops import. Use **Create Graph** to save a new `.whimshader`. Changes to the graph or its dependencies require a fresh review. The source graph and materials are left in place.

### ShaderLab

The importer detects a single color pass including URP's `Blit.hlsl` and using its `Vert` entry. It maps `Varyings.texcoord`, `_BlitTexture_TexelSize` and `SAMPLE_TEXTURE2D_X` reads from `_BlitTexture` with linear or point clamp samplers. **Compare** uses the same procedural fullscreen triangle and source image for both shaders. Use `Cull Off ZWrite Off ZTest Always`. Split multiple fullscreen passes and custom vertex programs before import.

Scalar and vector global constants can be used in entries and helpers. A simple top-level `if (condition) return color;` before the final color return stays conditional. Early returns mixed with clipping require manual conversion. Three-component fragment colors receive alpha 1.

Select a `.shader` or a material using one in the Project window and choose **Assets → Convert to WhimShader**. The report lists converted settings and parameters, calculations kept in editable Custom Functions and items to review. Use **Copy Report** to keep the text. **Create Graph** saves a new `.whimshader` and opens it. The original shader and existing materials stay untouched. A changed source, include or material triggers a fresh review before saving.

Choose **Material** to select its active keywords, render states and render queue. Converting a material selects it automatically. With no material, the importer reads the source defaults. Click **Compare** to render **Original**, **Converted** and **Difference** on demand. Both renders use the same sphere, camera, lights, time and material values, including texture scale and offset. Regular color, numeric and texture parameters retain their shader defaults in the saved graph.

The summary counts visible graph nodes outside the output stacks, shader properties and editable keywords. Expand **Warnings** for review items and **Conversion Report** for import details and **Copy Report**. Errors open the report automatically. If there are too many variants, choose **Bake Variant** in the error message to convert the selected combination.

**Mode** appears only for user keywords. Shaders with property-driven render states and no user keywords show **Keep State Bindings** instead. Turn it off to fix the states to the selected values.

- **Preserve Keywords** converts supported `shader_feature` and `multi_compile` groups to Boolean and Enum keywords with editable branches. It shares identical vertex and fragment stages. The importer supports local and global keywords and vertex or fragment suffixes. Enum options need a common prefix and up to eight entries. Preserve expands at most 16 combinations across the graph.
- **Bake Variant** imports only the selected combination. Use it for large keyword sets, unrelated keyword names, or when you want a smaller graph. URP lighting variants remain under **Match Source Lighting** in either mode.
- Property-driven **Cull**, **ZWrite**, **ZTest**, **Blend** (including separate alpha) and **AlphaToMask** take their values from the material or the shader defaults. Preserve keeps bindings under a separate `_WSState` prefix so URP can manage its own properties. Bake fixes their values. **Use Imported States** in Shader Settings controls the imported overrides. The surface type follows the blend mode at conversion time.

**Difference** displays absolute RGB error amplified 8×. Black means little or no difference. The mean covers RGB channels over the union of visible pixels. RGB and alpha maxima are reported separately. All numbers use the raw forward render before display encoding and amplification. The comparison requires URP. Check scene-dependent effects, renderer features, shadows, other keywords and animation in the intended scene.

The importer reads one SubShader with vertex/fragment programs in HLSLPROGRAM or CGPROGRAM. It chooses a unique UniversalForward or UniversalForwardOnly pass as Forward. Otherwise it looks for an untagged, Always or SRPDefaultUnlit pass. When several untagged passes tie for first place, the first one wins. Resolve ambiguous tagged color passes, UsePass and GrabPass before importing.

### URP Lit

Return `UniversalFragmentPBR(input, surface)` directly or through an unchanged local. The eight-argument overload also works. Use named `InputData` and `SurfaceData` locals with explicit fields. The importer connects albedo, metallic or specular, smoothness, occlusion, emission and optional coat to **Unity PBR**. Alpha and clipping go to the Fragment stack. `_SPECULAR_SETUP` selects Specular. A static define selects the workflow at import time. The importer also recognizes `_CLEARCOAT`, `_CLEARCOATMAP`, `_SPECULARHIGHLIGHTS_OFF` and `_ENVIRONMENTREFLECTIONS_OFF`.

Set `InputData.normalWS` explicitly. URP supplies standard position, view, shadows and indirect lighting. Simple `GetMainLight()` field reads become **Scene Lighting** outputs. **Shader Settings → Match Source Lighting** preserves supported additional light, shadow and reflection probe variants per imported pass. Turn it off to use the full Whim Surface variant set. This option appears only on graphs with imported lighting.

Custom GI, arbitrary modification after the lighting call, full Shader Graph exports with platform variants, and the stock URP Lit shader with external pass entry points require manual adaptation. Unsupported lighting layouts stop conversion with a report.

### Passes and supported inputs

Additional supported color passes become **Custom Passes**. **Pass Switch** routes Position, Color, Alpha and Alpha Clip Threshold where they differ. All passes share material properties. Each program keeps its own vertex calculations and interpolators, even when multiple passes use TEXCOORD0. Custom passes retain their explicit custom LightMode tags or get a new tag when necessary. Use the tags in the conversion report to configure **Render Objects** in your URP renderer. The importer leaves Renderer Data unchanged.

Custom passes support imported render states, constant ColorMask and single-sided stencil settings. The report flags built-in auxiliary passes such as DepthOnly for review because WhimShader generates its own URP passes. Unsupported custom programs and render states stop conversion and identify the affected pass. Geometry shader programs require manual conversion.

The importer maps Float, Range, integer, Vector, Color and 2D texture properties. It reads HDR uniforms directly, preserves half return conversions and connects time, UVs, texture scale and offset, `tex2D` and `SAMPLE_TEXTURE2D`. Vertex calculations run in object space. Use `TransformObjectToHClip` or `UnityObjectToClipPos` for final projection. Interpolators carry values between stages.

- Vertex inputs support position, normal, tangent XYZ, color, UV0–3, vertex ID and instance ID. The IDs use float graph ports, so check large IDs. The fragment stage also supports `SV_IsFrontFace`.
- A final `clip(color.a - cutoff)` or `if (color.a < cutoff) discard;` before returning that color connects the cutoff directly to Alpha Clip Threshold. Other top-level scalar tests preserve the output alpha and drive a binary mask. Review alpha-to-coverage if using MSAA.
- The importer follows active project `.hlsl` and `.cginc` includes relative to the source or under Assets and Packages. It recognizes URP Core, Lighting, Input, RealtimeLights, SurfaceData and UnityCG without expanding engine headers. Local defines, simple function macros and conditional branches resolve separately for each imported combination. Undefined symbols are off. Changes to active headers before saving invalidate the report. Saved graphs contain a snapshot and have no live include link.
- The **Expand to Nodes** converter handles nested local helpers. Helpers can read material parameters. Remaining calculations appear in editable Custom Functions. Review the report for unsupported keyword groups, platform conditions, missing files, render states or clip-space edits that require manual conversion.

The report validates graph structure and ShaderLab generation. Compare fog, output alpha, queue tags and rendered pixels in your scene.

## Authoring

- Click **Save** to save the graph. Its arrow opens **Save As**, **Compile** and **Export ShaderLab**. **Create Material** and **Export ShaderLab** appear only on main graphs.
- **View** contains **Frame All**, **Frame Selection** and visibility toggles for each floating window and the final preview. Hiding a window keeps its tabs and splits together. **Reset Layout** restores the default positions and shows all windows. **Arrange** moves all nodes or only the selected nodes.
- Use **Color Mode** at the right end of the toolbar to color node headers by **Category**, **Heatmap**, **Precision** or **User Defined**. Heatmap uses the project's Shader Graph heat values. In User Defined mode, select nodes and use their context menu to set or reset a color. `<None>` restores compact headers.

Use **Assets → Create → WhimShader → Shader Graph**. A `.whimshader` file imports as a usable Shader asset. Open it, edit the graph, save, and create a material with **Create Material**. **Export ShaderLab** writes a readable `.shader` and its parameter resources; exported shaders still reference the installed URP, Shader Graph and WhimShader HLSL includes.

- Drag from a free input and release over empty space. **Value** at the top of **Create Node** creates a compatible Unity node with the input's current value. Right-click the input or its field and choose **Create Parameter** to expose the same value and connect it. Inputs with implicit geometry bindings such as mesh UVs keep their regular search.
- Right-click a parameter and choose **Use in Graph** to place another reference in the center of the view. Use **Convert to Parameter** on a supported constant or **Convert to Value** on a compatible parameter node to change how its value is stored.
- Double-click a wire or right-click it and choose **Add Reroute**. The new Reroute is selected. Deleting it reconnects the source to each destination.
- **Parameters** defines graph inputs and Group, Foldout, Tabs and Tab organization.
- **Inspector** edits parameter defaults.
- **Node Settings** shows the selected node's controls first. **Preview** groups display mode, output, channels and height controls. **Advanced** contains Precision and technical sampling options where supported. These sections start collapsed and remember their state separately for each node. **Shader Settings** opens by default in the same panel. Drag either tab to dock it elsewhere or split the panel.
- Expand **Node Settings → Information** to see a node's shader stages, passes, resolved precision, preview mode and output types. Hover over the stage or pass list for a breakdown by pass. This read-only section starts collapsed. Each node remembers its foldout state while the window is open.
- **Utility → Reroute** also appears first when dropping a wire from either an input or an output on empty canvas. A single input needs no selector. Drag another compatible output near the node and drop on **+** to add an alternative. Drop between rows to insert, or on a socket to replace its wire. A translucent extension appears only on the target. Dropping above the first input grows the node upward, and dropping below the last grows it downward. The output stays put until you release the wire.
- Click a dot to select a source. Dragging a dot moves the node. Only the selected input contributes to previews and generated shaders. Compatible branches can carry numeric values, Boolean, matrices, textures, samplers and gradients. **Keep Selected Input** removes the alternatives in one undoable edit. Disconnecting the active source selects the nearest remaining row.
- Select a Reroute and open **Node Settings → Reroute Inputs** to name each branch or choose one with the radio buttons. Hover over a socket or dot to see its name. Switching branches keeps each label with its wire.
- **Utility → Pass Switch** selects a numeric or color input when generating each URP pass. Right-click a compatible input port and choose **Insert Pass Switch → Shadow Caster** to keep the old connection on **Default** and provide a different value for shadows. For example, insert it before **Alpha** on a clipped material to simplify its shadow silhouette.
- **+ Pass** adds a socket for Forward, Shadow Caster, Depth Only, Depth Normals, Motion Vectors, Meta, Scene Selection, Picking or any [custom pass](#custom-passes). Right-click that socket to share it with other passes under **Passes**, or choose **Remove Pass Input**. Each pass can belong to one socket. Unassigned and disconnected passes inherit **Default**. A connected Default fixes the output width.
- **Node Settings → Pass Inputs** lists all passes on a Pass Switch. Choose **New Input** to give a pass its own socket, select a numbered input to share a branch or return to **Default**. Moving the last pass away from an input removes that socket and its wire. Undo restores both.
- Numeric and color Pass Switch nodes default to **Auto** under **Node Settings → Preview → Pass**. The field shows the active pass, for example **Auto (Gold Rim)**. The switch and downstream node previews follow Shader Preview. **Combined** draws multiple passes in Shader Preview and uses **Forward** for automatic node previews.
- Select a specific pass, including **Forward**, to pin one switch independently. **Default** pins its Default input. The graph saves that choice. Select **Auto** to follow the current window again. Pins affect only node previews and their input markers. The final image, **Highlight Pass Branches** and runtime shaders keep their own pass routing.
- A filled dot marks the selected Reroute input, the Keyword or Dropdown default, or the input used by a numeric Pass Switch preview. Material keywords and Sub Graph instances may choose different inputs. **Branch** and **Geometry Branch** show the local predicate choice until a wire supplies the condition. Both dots remain hollow when the choice depends on shader execution. Hover over a port for its meaning. Only Reroute dots switch the source directly.
- Pass Switch is available in main graphs. It only affects passes that consume the connected block. Routing an existing pass adds no passes, shader keywords or runtime branches.
- Open **Generated HLSL** at the bottom of the graph or drag its grip upward. The read-only viewer uses the same syntax highlighting, line numbers and **Ctrl+F** (**Cmd+F** on macOS) search as Custom Function. **Enter** and **Shift+Enter** move between matches. Collapse and reopen the panel to return to your selection and scroll position. Edits are batched while the panel is open.
- Expand **Diagnostics** to inspect graph validation, shader import, Custom Function and preview messages. Click a linked row to frame its node or select a generated line. The viewer uses the importer's line numbering for local compiler messages. Include files and preview programs have their own line numbers. Pass names appear when Unity supplies them or the source identifies the pass.
- **Nodes** and **Create Node** share category colors, compact icons and 32×32 thumbnails. The bundled WhimTex atlas and the additional [WhimShader artwork](Tools~/BakeThumbnails.cjs) are baked offline. Browsing the catalog does not render shaders.
- Drag from **Nodes** to position a translucent preview by its title. Release over the canvas to place the node at full opacity or press Esc to cancel. The drag preview does not compile a shader.
- Right-click a node and choose **Replace Node**. The catalog opens at the current entry. The replacement keeps its position, group, preview settings and matching connections and inline values. Ports must have a unique matching name, direction and resolved type and pass stage checks. Unmatched wires disconnect. Undo restores the original node and its wires in one step.
- Right-click an unconnected input and choose **Reset** to restore just that input's initial value. Drag a color label horizontally to shift hue in **Parameters**, **Inspector** or a node input. Press Esc to restore the starting color.
- In **Parameters**, right-click a parameter header and choose **Duplicate** for an independent copy next to it. Right-click a parameter node and use **Parameter** to switch that one node to another parameter of the same type.
- Copy, cut and duplicate retain each selected node's output, channels, Height and 3D preview settings. Pasting into the same graph reuses its parameters. Pasting into another WhimShader graph imports the referenced parameters with their parent groups and tabs. Existing parameters with matching names are left intact.
- Right-click a sticky note and choose **Hue…** to shift the colors of its current theme. **Reset Hue** restores the theme colors.
- Connected ports align vertically within four screen pixels while moving a node or a selection. GraphView's alignment takes precedence. Hold Shift to move freely.
- **Shader Settings** shows Surface Type, Render Face, Alpha Clipping, Cast Shadows and Receive Shadows. Transparent surfaces also expose Blending Mode. Expand **Advanced** for Allow Material Override, depth, stencil and motion options. **Graph Settings** contains Unity's graph-wide settings.
- **Import Settings** appears when the graph contains imported render states or lighting variants. Click a value marked **Imported** to inspect its source. The displayed value uses the graph default, which an individual material can override. Turn off **Use Imported States** to edit the graph controls for Forward and custom passes. Turning it back on restores the bindings. **Match Source Lighting** is independent.
- Panels can be detached, snapped, combined as tabs, or split horizontally/vertically. The layout persists per user.
- Press **Tab** on the canvas or choose **View → Hide Panels (Tab)** to temporarily hide the floating panels, including Shader Preview. Repeat to restore the same panels. Tab keeps its usual behavior in fields and code editors.
- Double-click a tab or the empty space in its header to collapse a section. Click a folded tab to open it. The **⋮** menu and header context menu also offer **Collapse** and **Expand**. Side-by-side sections fold into vertical strips. Drag the empty part of the header to move a window.
- Double-click the Shader Preview header to fold or expand it. Its context menu also offers both actions. Folded windows remember their size and anchors. **View → Reset Layout** restores the default layout.
- The orange graph icon distinguishes WhimShader assets and windows from Unity Shader Graph.

The node catalog comes from the installed Unity packages, including dynamic parameter, keyword, custom-interpolator and Sub Graph entries. Nodes unavailable for this URP target remain unavailable. Native node algorithms and names are preserved. Extensions include **SoftSign**, **Inverse SoftSign**, **Unity PBR**, **Scene Lighting**, **Sample Gradient LUT** and **Sample Curve LUT**.

## Custom passes

Standard passes work with **Shader Settings → Custom Passes** collapsed. Use **+** for an editable starting point or right-click an input and choose **Insert Pass Switch → + New Custom Pass...**. The latter creates the pass and the switch in one Undo step. The existing source or implicit binding stays on **Default**. On an existing switch, use **+ Pass**.

| Preset | Initial settings |
| --- | --- |
| Default | Front faces, opaque replacement, ZWrite Off, ZTest LEqual, all channels |
| Outline | Back faces. Supply the offset and color in the graph. |
| Object Mask | Red channel only. Connect the mask to Color and inspect R. |
| Depth Only | ZWrite On, no color writes. The name starts at Custom Depth Only to avoid the standard pass. |
| Stencil Write | Replace stencil with 1, no color writes |
| Additive | Blend SrcAlpha One |

**Name** appears in ShaderLab and on Pass Switch. **Light Mode** is the tag a Renderer Feature requests. Both must be unique. New tags follow the name until you edit or copy the tag or assign the pass to a switch. Use **Copy** beside Light Mode to paste the exact value into Render Objects. Renaming either preserves the wires. The pass menu offers **Duplicate** and **Remove**. A duplicate starts with its own ID and inherits Default until you assign overrides.

**Advanced** contains ZWrite, ZTest, Color Mask and Stencil. The final preview gains a pass selector when the first custom pass exists. **Forward** shows the base material. Selecting a name draws only that pass, so a depth-only or stencil-only pass can be blank. **Combined** draws Forward and then each pass in list order on the preview camera. This previews the material's settings without simulating external overrides, layer filters or different Renderer Feature timings. The choice is local to the window.

**Highlight Pass Branches** is checked by default at the bottom of the pass menu. While the preview is visible, it lights up the selected Pass Switch inputs and dims nodes and wires used exclusively by other passes. Shared inputs and unfinished branches stay at full opacity. Hover over or select a dimmed node to inspect it at full brightness. Uncheck the option to turn off the overlay without changing the selected pass. This preference is saved in the editor workspace.

Each pass has its own render face, blend, depth write, depth test, color mask and optional stencil settings. It reads the graph's vertex and fragment blocks, including the graph's alpha clipping. Color and Alpha go directly to the output without the Forward pass's automatic fog or pre-exposure. Use this for data masks as well as visible effects. The renderer determines when and where to draw the pass.

### Outline with URP Render Objects

1. Choose **+ → Outline** and set **Light Mode** to `WhimOutline`.
2. Right-click **Vertex → Position** and choose **Insert Pass Switch → Outline**. Keep the original position on Default. Connect `Position (Object) + Normal Vector (Object) × 0.055` to Outline. Adjust the width in object units for your mesh.
3. Insert a second switch at **Fragment → Color**. Keep the main color on Default and connect the outline color to Outline. Save the graph and assign its material to a mesh.
4. Check **Combined** on the 3D sphere. In the active URP Renderer Data, add **Render Objects**. For an opaque mesh, choose **After Rendering Opaques**, **Opaque**, the mesh's layer and **Pass Names → WhimOutline**. Set **Override Mode → None**. The feature uses the material's own pass.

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

New main graphs start with **Vertex → Position** and **Fragment → Color, Alpha**. Use the **+** buttons or right-click a stack to add supported outputs. Vertex offers **Normal**, **Tangent** and **Motion Vector**. Adding Motion Vector enables custom motion vectors. Fragment groups optional outputs under **Depth Normals** and **Lightmapping**. Enabling **Alpha Clipping** adds **Alpha Clip Threshold**. Disabling it removes an unused default and keeps edited values and wires. Existing graph outputs stay in place.

Connect **Unity PBR** to Color for URP lighting, or supply a color directly for an unlit result. Lighting is an ordinary node, so additional color/math operations can follow it.

In **Node Settings**, each Unity PBR has its own **Workflow** (Metallic or Specular) and **Normal Space** (Tangent, Object or World). An unconnected normal uses the mesh normal. Metallic and World are the defaults. **Specular Highlights** controls direct highlights. **Environment Reflections** controls indirect specular lighting from the scene. Node previews use a simplified light without reflection probes. **Clear Coat** adds Coat Mask and Coat Smoothness. Switching workflows or disabling the coat preserves input values and wires. Connected inactive inputs are marked **(off)** and skipped during generation.

**Scene Lighting** exposes main-light direction/color/attenuation, additional-light diffuse contribution, baked GI, vertex lighting, shadow mask and ambient-occlusion terms. Availability still depends on the URP renderer and its enabled features. Unity PBR follows URP's light loops and BRDF.

Use **Node Settings → Outputs** to hide unused Scene Lighting groups. Connected outputs remain on the canvas until disconnected. All outputs remain available for preview.

In world space, **Scene Lighting → Main Direction** points from the surface toward the light, as expected by a diffuse dot product. **Main Light Direction** follows the incoming ray in the opposite direction. Preview lighting uses Shader Graph's key light and the direction from each surface point toward the camera. Node previews approximate the BRDF. The exported shader uses the scene lights and URP shading.

### Custom interpolators

Add **Vertex → + → Custom Interpolator**. Set its **Name**, **Type** (Float through Vector4) and **Interpolation** in **Node Settings**. Connect a vertex calculation to this row. Drag its name onto the canvas or pick **Interpolators → name** in Nodes or Create Node. Each reader uses the same interpolated value in Fragment. Hover to highlight the matching nodes, or double-click a reader to reveal the declaration in Vertex.

For example, connect **UV → Tiling And Offset** to **Vertex → SurfaceUV**. Connect the **SurfaceUV** reader to **Sample Texture 2D**. The UV transform runs per vertex and the texture sample stays in Fragment. Fragment-only operations such as DDX and Unity PBR cannot feed Vertex. Use Pass Switch downstream to restrict the transfer to specific passes.

To convert an existing branch, right-click a compatible numeric wire and choose **Create Interpolator**. WhimShader infers its initial type from the source and changes only that wire. Older **Vertex To Fragment** nodes migrate on load, preserving their connections and interpolation mode. Save the graph to keep the new representation on disk.

**Linear** applies perspective correction. **No Perspective** interpolates in screen space. **No Interpolation** gives the whole triangle a single vertex value. Nonlinear functions may look different on coarse meshes. Use the final 3D preview to see interpolation across triangles. The number of interpolators available depends on the target platform.

The target is forward-only, including when used in a deferred renderer. It emits shadow, depth, depth-normal, motion-vector, meta, scene-selection and picking passes where applicable. Optional **Baked Albedo / Baked Emission** inputs describe lightmapping separately from the final lit Color; **Normal (World) / Smoothness** describe the depth-normal output. A PBR result is not treated as an albedo for baking.

Choose **Color Mode → Shader Stage** to trace geometry (purple), vertex (blue) and fragment (orange) work. Shared nodes have a split strip. Unused nodes are gray. Folding a stack section leaves its shader code active.

**Information → Used in Passes** follows the active output blocks and routed inputs for each generated pass, independent of the preview pass. A custom pass appears here even if the current renderer does not request its Light Mode. An empty override follows Default. Source Mesh indicates a geometry bypass. Sub Graphs show **By caller** for usage determined by the parent graph. These labels describe graph dependencies before GPU compiler optimizations.

### Geometry

Copy [Lumen Bloom.whimshader](Documentation~/Examples/Lumen%20Bloom.whimshader) into your project's Assets folder. Apply it to a triangulated sphere with smooth normals. Each triangle grows one curved petal. The **PetalUV** row in Vertex passes each generated vertex’s ribbon coordinates to the **PetalUV** reader in Fragment for the petal gradient and the gold edge mask. To draw the **Gold Rim** pass in URP, add a Render Objects feature after opaque rendering, set Pass Names to `WhimGoldRim` and leave material override off.

To grow one blade of grass per triangle, connect **Primitive Center.Position** to **Add Ribbon.Root**, then drop **Add Ribbon.Out** on the **Vertex** header. You can also choose **Vertex → + → Geometry** and connect the generator to **Source**. Click **⋮** on the Geometry header to open Input Primitive, Output Stream and Copies in **Node Settings**. Right-click **Source** to remove Geometry. **Vertex.Position** remains available for deformation. Render both faces to see the ribbon from either side. Use the final 3D preview to inspect the generated shape.

Existing Geometry Stage files migrate when opened. Save the graph to keep the new representation on disk. Ordinary graphs only show Vertex and Fragment.

- **Direction** is the full root-to-tip vector before bending. **Side** sets the width axis. **Width** and **TipWidth** are full widths in object space. The ribbon has four pairs of vertices. At height fraction *t* the center is *Root + Direction × t + Bend × t²*. Animate Bend with a sine of Time plus a position-dependent phase. UV0 runs across the width and from root to tip.
- **Primitive Vertex** reads original corners by zero-based index. **Primitive Center** and **Primitive Sample** interpolate position, normal, UV0.xy and color. Sample normalizes barycentric weights. **Primitive ID**, **Primitive Area** and **Primitive Normal** describe the source primitive in object space.
- **Add Vertex** appends one vertex with explicit position, normal, UV and color. **Restart Strip** separates strips. **Add Triangle**, **Add Quad**, **Add Ribbon**, **Add Billboard**, **Add Box** and **Add Line** make independent strips. Quad takes strip order A, B, C, D. **Merge** keeps two streams separate. Use Line Strip output for Add Line.
- **Transform Geometry** applies component scale, XYZ rotation in degrees and translation. **Subdivide** splits a triangle into four, interpolating its attributes. **Extrude** creates a closed triangular prism. Both take a single triangle and use the source triangle when their input is empty.
- **Copies** repeats the program for each input primitive. **Utility → Iteration** gives the zero-based copy index. Use it to vary a sample position or direction. **Utility → Geometry Branch** selects True for a positive Predicate. An empty branch emits nothing. The vertex budget uses the larger branch multiplied by Copies.
- Geometry wires connect only to other **geo** sockets. Right-click **Source → Insert Pass Switch** to choose a generator per pass. An empty override inherits Default. Choose **Use Source Mesh** on a pass input to bypass generation. Right-click each generator input for **Geometry Settings**. Use Merge for multiple generators in one pass.
- Select **Source**, a connected generator or a geometry **Pass Switch** to edit **Input Primitive**, **Output Stream** and **Copies** in **Node Settings**. Each consuming input has its own settings. **Max Vertices** shows the worst-case count per primitive including all copies, with the same limit and validation as shader generation.

The input topology must match the draw. The default is triangle input and triangle strip output. A geometry-enabled pass requires a graphics API with geometry shader support. WhimShader limits each source primitive to 24 output vertices including all copies, with up to 128 expanded commands. Large interpolator payloads may hit a device limit sooner.

The geometry shader reads the original mesh attributes, evaluates generation inputs using the first corner as the base and runs the usual vertex blocks on each emitted vertex. The rasterizer interpolates named vertex outputs for Fragment. Additional UV channels and source vertex ID come from the first corner. Motion Vectors reuse the current generated shape for the previous frame, so changes to generation parameters alone do not provide accurate deformation velocity. Expand renderer bounds to cover geometry growing outside the original mesh.

## Gradients and curves

Native compile-time Gradient inputs remain available. Editable **Gradient LUT** and **Curve LUT** parameters store their authored keys and bake a linear floating-point one-dimensional texture. The matching sample node accepts normalized `T`; values outside `[0,1]` clamp to the endpoints. Sampling is a finite-resolution approximation, including for fixed gradients and sharp curve transitions.

The same LUT can be sampled in Vertex and Fragment with explicit LOD. Imported graphs retain default textures as subassets. Material edits create independent LUT data when required, with Undo/Redo support. Export produces persistent LUT assets beside the shader. `WhimLutTexture` supports runtime creation, update and binding to a Material or MaterialPropertyBlock without recompiling the shader. See [parameter details](Editor/Parameters/README.md).

## Previews

Node and final previews have **Image**, **Height** and **3D** presentation and **RGBA / R / G / B / A** channel selection. Nodes with multiple outputs can select the displayed output. Presentation settings are stored in the graph. Height reuses WhimTex's horizon renderer, height-channel/scale/texture/range settings and preview controls; it does not change the generated shader. Final RGBA buttons support independent channel combinations and drag toggling. 3D evaluates the actual shader on a mesh.

Node previews follow Shader Graph's **Inherit** rule. A node with no 3D input shows an image unless the node itself requests 3D, as Unity PBR does. One 3D input is enough to make an inheriting branch use the preview mesh. Removing the last 3D input returns it to Image. Collapsed previews and nodes without a preview still carry the mode. Reroute follows the selected input and Pass Switch follows **Preview → Pass**, falling back to Default.

Use **Node Settings → Preview** to choose **Inherit**, **Image (2D)**, **Height** or **3D**. The highlighted icon on the node shows the effective mode. Click an icon to pin that mode, including the currently inherited one. Click the pinned icon again to restore **Inherit**. The tooltip tells you which action is available.

**Preview → Output** appears for nodes with multiple previewable outputs. Click or drag across **Channels** to toggle R, G, B and A independently. **Height** adds Height Channel, Height Scale, Texture and Highlight Outside 0–1, accessible from **⋮** on the node through **Node Settings → Preview**. Relief stays local and supplies a 2D input downstream. These settings work with collapsed previews and leave the final preview independent.

Open **3D → ⋮** in the final preview to choose a **Mesh** asset. Save the graph to keep the choice for both node and final 3D previews. Clear the field to restore the sphere. Each submesh uses the same preview material.

In a main graph, **Stage** changes only the final 3D preview. Select a pass or **Combined** independently. The diagnostic views retain pass depth, culling and color-write settings and bypass fragment shading and alpha clipping.

| Stage | What the preview shows |
| --- | --- |
| Geometry | Generated faces colored by face normal before Vertex runs. Available when the stack includes Geometry. |
| Vertex | Deformed mesh colored by interpolated world-space normals. |
| Fragment | The final shaded surface, including clipping. This is the default. |

Changing Stage leaves the graph and exported shader unchanged. Switching to Image or Height resets Stage to Fragment.

## Custom Function

**Node Settings → Signature** and **Ports** on the node share one draft. In Body mode, use **+** to add an input or output and the arrows to reorder ports within each list. Renaming or moving a port preserves its connections. Compile from either view to apply the code and signature together. File and Source show the signature discovered from HLSL.

Create **HLSL → Custom Function** to start with `Out = In;`. Edit the code directly on the node, configure inputs/outputs under **Ports**, then press **Compile** (or Ctrl/Command+Enter). The CodeArea includes syntax coloring, line numbers, search, selection indentation, automatic indentation and Undo/Redo. Drag its lower-right handle to resize it.

**Body** contains statements inside a generated function and supports `$precision`. **File** selects a project/package HLSL file and an entry function; ports are discovered from its signature, including matrices, resource types, return values and `inout`. **Source** contains complete function definitions and helpers. **Convert to Code** embeds a file for editing and preserves its relative include locations. **Refresh** rescans source; in File mode it also recompiles the function.

Code and port edits remain a saved draft until compilation succeeds. An invalid draft leaves the applied function and its connections intact. Renaming a body port keeps its ID; removing a port or changing its direction removes that port's existing connections when applied. File discovery reads declarations without evaluating preprocessor branches; ambiguous entry declarations require an unambiguous wrapper.

### Expand to Nodes

Compile the Custom Function in **Body**, **Source** or **File** mode, then right-click the node and choose **Expand to Nodes**. The command checks the applied code and ports, builds a graph on a copy and validates it before committing one undoable edit. New nodes start with collapsed previews. They use the existing group, or a new group named after the function. Undo restores the original function. The change is local to the graph and does not update any HLSL files.

```hlsl
float x = In * 2.0;
float wave = sin(x);
x += wave;
Out = saturate(x * 0.5 + 0.5);
```

The two reads of the original `x` share one Multiply. The reassignment creates a new Add. The converter reuses Split nodes and places literal vector components directly into the node fields.

| HLSL | What expands |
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

#### Hybrid expansion

Expansion keeps isolated HLSL in compact Custom Function nodes. For example, this Body produces a Multiply, a single loop with two outputs, an Add and a Saturate.

```hlsl
float x = In * 2.0;
float y = 0.0;
[unroll] for (int i = 0; i < 3; ++i) { x += In; y += x; }
Out = saturate(x + y);
```

You can open the loop and edit its Body. Integer and array locals stay with their uses. Shader Graph evaluates both inputs to Branch, so a conditional protecting a division can stay together in HLSL. Selected intrinsics such as `mad` and `refract` keep just the call in a function. A single `sincos` call exposes both outputs.

For **Source** and **File**, expansion starts from the selected entry. It follows unambiguous helpers, including standalone calls with `out` and `inout` variables. File discovery also follows quoted includes of sibling HLSL files. A helper that needs its own definitions can retain the original embedded source or file reference. Native nodes and extracted Body fragments are snapshots. Only remaining File nodes continue to follow file edits.

Expansion leaves the original node intact when it cannot isolate dependencies, resolve a shader variant, preserve stage constraints or expose any native operations. The parser limits source length, tokens, nesting and helper calls. A single expansion can create at most 96 nodes.

### Convert to Custom Function

Select a chain of calculations and right-click a selected node. Choose **Convert to Custom Function** to replace it with one editable function. You can also right-click a single calculation. One Undo restores the original nodes and their connections.

- Each distinct incoming source slot becomes one input. A source shared by several calculations needs just one wire.
- Each result used outside the selection gets an output with all its consumers. A terminal node with no connected outputs exposes its results for later use.
- Numeric field values become HLSL literals. Live inputs such as parameters, UVs, time and texture assets remain in the graph. Implicit UV channels and texture inputs become explicit connections. For a special texture fallback such as an unassigned normal map, connect the texture explicitly first.
- Simple calculations use **Body**. When Shader Graph generates helper functions, **Source** contains the helper definitions and an entry function. You can edit either form with **Compile**.

Include the intermediate nodes of each path. If a path leaves the selection and returns to it, collapsing it would create a cycle. The command checks a temporary graph before applying the change. Graph-specific bindings, external includes or incompatible shader stages can prevent conversion. Leave the affected node outside the selection and connect its output as an input.

**Expand to Nodes** can turn supported generated HLSL back into nodes. Use Undo to recover the exact original layout and node identities.

## Agent authoring

Agents can discover nodes, read only graph nodes/connections, and create or patch graphs with short JSON aliases and named ports. Positions are optional: automatic arrangement reuses WhimTex's algorithm. New branches preserve existing positions; **Arrange → All Nodes / Selected Nodes** exposes the planner in the UI. Live edits validate on a copy and apply with Undo and revision checks. See [the compact agent API](Documentation~/AgentAPI.md).

Agents can also request a specific node's preview as a PNG, selecting its output, channels, Image/Height/3D mode and animation time. This works with collapsed nodes and unsaved edits without changing the graph's preview settings.

## Integration boundary

WhimShader does not patch Unity package files or use reflection to access their private members. Its Editor sources compile through an assembly reference into URP.Editor, which already has Shader Graph friend access. Its small runtime LUT helpers use URP.Runtime's assembly reference so the Editor integration can reference them without altering Unity's asmdefs. This is a version-pinned internal API dependency, not a promise of compatibility with arbitrary future Unity releases.

The serialized graph uses Unity's native MultiJson format and node versions. WhimShader-only presentation and parameter-layout nodes carry no shader code. WhimShader-authored `.shadersubgraph` files remain native Sub Graph assets and reopen in WhimShader.

## Validation

Run `./Tests~/Invoke-GuardedCheck.ps1 -Check NodeOptions` to exercise the lighting, Custom Function and Reroute settings in a narrow panel. It checks Undo/Redo, graph serialization and shader compilation in memory with preview rendering disabled.

Run `./Tests~/Invoke-GuardedCheck.ps1 -Check ShaderSettings` to check the surface controls, imported pass settings, switching back to graph settings, generated ShaderLab and Undo/Redo in a temporary editor window.

Use **-Check Geometry** for the offscreen ribbon, custom pass routing, vertex interpolation and graph reload checks. Use **-Check GeometryPrimitives** for generator, topology, preview and invalid-program checks. Both use in-memory graphs and temporary rendering resources.

On Windows, run `./Tests~/Invoke-GuardedCheck.ps1 -Check CustomPasses` to check presets, input insertion, branch selection, duplication, deletion, serialization, Undo/Redo and compilation. **CustomPassUI** checks the narrow settings dock. `-Check PassBranches` verifies Forward, Gold Rim, Combined, the highlight toggle and a catalog drag on an in-memory copy of Lumen Bloom without rendering shaders. **PassPreview** compares Forward, Outline and Combined in the final preview and checks branch highlighting. **Outline** draws the same mesh and material with and without a temporary Render Objects feature. Both rendering checks write comparison PNGs under `Temp/WhimShader/Previews`. They leave Renderer Data assets unchanged.

**LitImport** runs through `./Tests~/Invoke-GuardedCheck.ps1 -Check LitImport -Verbose`. It checks per-pass lighting, then reopens and compares three small Lit graphs. **KeywordImport** checks both import modes on three material configurations and switches each preserved graph to a second variant without regenerating its shader. Reports and 288×288 frames are written under `Temp/WhimShader/<check>/<run-id>`. The suffixes 0, 1 and 2 correspond to Original, Converted and Difference.

**PassPreview** also checks narrow 3D controls, mesh persistence and shader reuse. **MasterStack** checks migration, stage rendering on Lumen Bloom, pass compilation and an imported three-pass Unlit graph. It saves Geometry, Vertex and Fragment side by side under `Temp/WhimShader/Previews`.

Run `./Tests~/Invoke-GuardedCheck.ps1 -Check PassSwitch` to check vertex overrides, a separate shadow alpha mask, and graph history. It compiles all eight standard URP passes of one in-memory shader for the current graphics API and material keywords. It does not save assets or render a scene.

Use `-Check PassSwitchScene` for the visual check. A temporary URP scene renders two clipped discs with the same visible half. Only the right disc inverts Alpha in Shadow Caster. The check compares the visible halves and the two cast shadows, then leaves the PNG in `Temp/WhimShader/Previews`. This requires main light shadows on the current URP asset.

The guarded `-Check Colors` scenario opens a temporary graph with preview draws disabled. It checks right alignment, category and precision colors, newly created nodes, custom color and reset.

Run `./Tests~/Invoke-GuardedCheck.ps1 -Check Lighting` for a guarded 96×96 sphere check. It compares the two main-light directions, checks diffuse light and isolates the specular highlight on white metal. The two images are saved under `Temp/WhimShader/Previews`. The model-only `Graph` check also verifies lighting in node, explicit-output and final preview sources.

Run `./Tests~/Invoke-GuardedCheck.ps1 -Check Wires` on Windows with NVIDIA counters to exercise input values, parameter references, wire insertion, deletion and graph history on a temporary in-memory graph. This check disables preview rendering and leaves the global Undo cursor alone.

On Windows with NVIDIA counters, run `./Tests~/Invoke-GuardedCheck.ps1 -Check Reroute` for an isolated GraphView check with shader preview rendering disabled. It exercises the temporary port, insertion between wires, radio selection and hit testing on both halves of each selector. UI Toolkit renders the Reroute layouts and insertion markers to `Temp/WhimShader/RoutingStyle/<run-id>`. Use `-Check Graph` for the underlying graph, history and ShaderLab checks.

See [Editor reliability and preview measurements](Documentation~/Performance.md) for the scoped regression suite, deterministic graph, timing definitions and Pipeline commands.

Explicit Editor checks live in `Editor/Validation`, `Editor/URP/WhimShaderURPValidation.cs` and `Editor/Parameters/WhimLutValidation.cs`. They cover stage validation, graph serialization, lighting and clipping on GPU, LUT sampling in both stages, parameter copy-on-write, Undo/Redo and resource export. They do not run on import. Tests may create isolated fixtures under `Assets/WhimShaderValidation`; they do not change the user's scenes or pipeline settings.

The initial Unity validation passed 6 graph/stage checks, 6 document/presentation checks, 9 LUT checks and all 32 tested URP pass compilations. The copied Height renderer matched WhimTex in 232 configurations (696 GPU comparisons; maximum difference 0). Image/Height/3D, output selection, alpha, preview collapse, save/reopen and idle render counters were checked on isolated graphs.

No player build is part of the current validation. Shadow/GI/Forward+ variants and auxiliary-pass pixel results are not an exhaustive cross-platform certification.

See [third-party notices](ThirdPartyNotices.md) for the MIT and Unity Companion source boundaries.
