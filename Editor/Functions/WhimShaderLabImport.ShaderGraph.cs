using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Graphing;
using UnityEditor.Rendering.Universal;
using UnityEditor.Rendering.Universal.ShaderGraph;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Internal;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using Surface = UnityEditor.ShaderGraph.BlockFields.SurfaceDescription;

namespace DCFApixels.WhimShader
{
    internal sealed partial class WhimShaderLabImport
    {
        internal static bool IsShaderGraph(string path) =>
            path?.EndsWith(".shadergraph", StringComparison.OrdinalIgnoreCase) == true;

        // Use the package's own deserializer and upgrades. Only the temporary
        // graph's surface changes. Never rebuild the user's nodes from HLSL.
        void BuildShaderGraph(string source, string path, Action checkpoint)
        {
            report.nativeGraph = true;
            report.shader = Path.GetFileNameWithoutExtension(path);
            if (string.IsNullOrWhiteSpace(source)) throw new FormatException("Empty Shader Graph.");
            if (material != null && AssetDatabase.GetAssetPath(material.shader) != path)
                throw new FormatException("Select a material using the source graph.");
            WhimShaderURP.RequireVersion();
            checkpoint?.Invoke();
            graph = WhimShaderApi.Clone(null, source);
            var upgraded = WhimShaderFunctions.UpgradeLegacy(graph);
            if (!ReferenceEquals(graph, upgraded))
            {
                var owner = graph.owner;
                graph.OnDisable();
                owner.graph = graph = upgraded;
                WhimShaderStages.Prepare(graph);
                report.converted.Add("Custom Function nodes · original HLSL and file references");
            }
            var targets = graph.activeTargets.ToArray();
            if (targets.Length == 1 && WhimFullscreen.Target(graph) is { } fullscreen)
            {
                if (fullscreen.fullscreenData.fullscreenMode != UnityEditor.Rendering.Fullscreen.ShaderGraph.FullscreenMode.FullScreen)
                    throw new FormatException("Custom Render Texture graphs are not fullscreen passes.");
                report.shader += " · URP Fullscreen";
                report.fullscreen = true;
                report.converted.Add("Fullscreen · native nodes, inputs, blend, depth and stencil settings");
                WhimFullscreen.Sync(graph);
                Finish(checkpoint);
                return;
            }
            if (targets.Length != 1 || targets[0] is not UniversalTarget target ||
                target.activeSubTarget is not (UniversalLitSubTarget or UniversalUnlitSubTarget))
                throw new FormatException("Select a Shader Graph with a single URP Lit, Unlit or Fullscreen target.");
            if (target.activeSubTarget is UniversalUnlitSubTarget unlit && !unlit.writesColor)
                throw new FormatException("An Unlit graph with color writes disabled requires a custom pass.");
            // Shader Graph ignores errors on unused nodes when building its asset.
            // Leave no invalid nodes in the editor, and never discard a wire.
            var unsupported = graph.GetNodes<AbstractMaterialNode>()
                .Where(n => n is not BlockNode && !target.IsNodeAllowedByTarget(n.GetType())).ToArray();
            foreach (var group in unsupported.GroupBy(n => n.name))
            {
                foreach (var node in group)
                {
                    if (graph.edges.Any(e => e.inputSlot.node == node || e.outputSlot.node == node))
                        throw new FormatException(node.name + " is not supported by the source target. Resolve its connections before import.");
                    graph.RemoveNode(node);
                }
                report.review.Add($"Skipped {group.Count()} disconnected {group.Key} node(s) unsupported by the source target.");
            }
            Validate();
            var lit = target.activeSubTarget as UniversalLitSubTarget;
            var blocks = graph.fragmentContext.blocks.Select(b => b.value).ToArray();
            var active = graph.GetActiveBlocksForAllActiveTargets().ToHashSet();
            report.shader += lit != null ? " · URP Lit" : " · URP Unlit";
            report.converted.Add("Native graph · nodes, connections, layout, parameters and keywords");
            report.converted.Add("Vertex blocks, interpolators and URP surface settings");
            if (!string.IsNullOrEmpty(target.customEditorGUI))
                report.review.Add("The source material inspector is replaced by WhimShader.");
            if (target.allowMaterialOverride)
                report.review.Add("Check material overrides. Lighting workflow follows the graph default.");
            if (lit != null && target.surfaceType == SurfaceType.Transparent && lit.blendModePreserveSpecular)
                report.review.Add("Compare transparent specular highlights in the target scene.");
            if (!target.TrySetActiveSubTarget(typeof(WhimSurfaceSubTarget)))
                throw new FormatException("Whim Surface is unavailable.");
            target.activeSubTarget.target = target;
            target.customEditorGUI = WhimShaderMaterialGUI.CustomEditorName;
            var created = new HashSet<string>();
            void Add(AbstractMaterialNode node)
            {
                graph.AddNode(node, usePreviewPref: false);
                created.Add(node.objectId);
            }
            void Link(SlotReference output, AbstractMaterialNode node, int input = 0)
            {
                if (graph.Connect(output, node.GetSlotReference(input)) == null)
                    throw new FormatException("Could not connect " + node.name + " input " + input + ".");
            }
            void CopyInput(MaterialSlot sourceSlot, AbstractMaterialNode node, int input = 0)
            {
                node.FindInputSlot<MaterialSlot>(input).CopyValuesFrom(sourceSlot);
                var edge = graph.GetEdges(sourceSlot.slotReference).SingleOrDefault();
                if (edge != null) Link(edge.outputSlot, node, input);
            }

            checkpoint?.Invoke();
            // An inactive block might have the same descriptor as a new active
            // input (Alpha or NormalWS). Do not accidentally enable its old value.
            foreach (var block in blocks.Where(b => !active.Contains(b.descriptor)))
            {
                if (block.FindInputSlot<MaterialSlot>(0)?.isConnected == true)
                    report.review.Add("Inactive " + block.descriptor.name + " input omitted. Its upstream nodes are retained.");
                graph.RemoveNode(block);
            }
            var color = WhimSurfaceSubTarget.EnsureBlock(graph, WhimSurfaceBlocks.Color);
            WhimSurfaceSubTarget.EnsureBlock(graph, Surface.Alpha);
            UnityPBRNode pbr = null;
            if (lit != null)
            {
                pbr = new UnityPBRNode
                {
                    specularWorkflow = lit.workflowMode == WorkflowMode.Specular,
                    clearCoat = lit.clearCoat,
                    normalSpace = lit.normalDropOffSpace switch
                    {
                        NormalDropOffSpace.Object => CoordinateSpace.Object,
                        NormalDropOffSpace.Tangent => CoordinateSpace.Tangent,
                        _ => CoordinateSpace.World
                    }
                };
                pbr.UpdateNormal();
                Add(pbr);
                Link(pbr.GetSlotReference(UnityPBRNode.ColorSlot), color);
                report.converted.Add("Lit surface → Unity PBR → Fragment Color");
            }
            else report.converted.Add("Unlit Base Color → Fragment Color");

            foreach (var block in blocks.Where(b => active.Contains(b.descriptor)))
            {
                var field = block.descriptor;
                var slot = block.FindInputSlot<MaterialSlot>(0);
                if (field == Surface.Alpha || field == Surface.AlphaClipThreshold) continue;
                if (field == Surface.BaseColor)
                {
                    if (pbr != null) CopyInput(slot, pbr, UnityPBRNode.BaseColorSlot);
                    else if (!slot.isConnected && slot is ColorRGBMaterialSlot rgb && rgb.colorMode == ColorMode.Default)
                    {
                        // Whim Color is HDR. An explicit sRGB constant keeps the source
                        // conversion correct in both linear and gamma color spaces.
                        var v = rgb.value;
                        var constant = new ColorNode { color = new ColorNode.Color(new Color(v.x, v.y, v.z), ColorMode.Default) };
                        Add(constant);
                        Link(constant.GetSlotReference(ColorNode.OutputSlotId), color);
                    }
                    else CopyInput(slot, color);
                    CopyInput(slot, WhimSurfaceSubTarget.EnsureBlock(graph, WhimSurfaceBlocks.BakedAlbedo));
                }
                else if (pbr != null && field == Surface.Emission)
                {
                    CopyInput(slot, pbr, UnityPBRNode.EmissionSlot);
                    CopyInput(slot, WhimSurfaceSubTarget.EnsureBlock(graph, WhimSurfaceBlocks.BakedEmission));
                }
                else if (pbr != null && (field == Surface.NormalTS || field == Surface.NormalOS || field == Surface.NormalWS))
                {
                    CopyInput(slot, pbr, UnityPBRNode.WorldNormalSlot);
                    if (slot.isConnected && field != Surface.NormalWS)
                    {
                        var normal = new TransformNode
                        {
                            conversion = new CoordinateSpaceConversion(pbr.normalSpace, CoordinateSpace.World),
                            conversionType = ConversionType.Normal, normalize = true
                        };
                        Add(normal);
                        CopyInput(slot, normal);
                        Link(normal.GetSlotReference(1), WhimSurfaceSubTarget.EnsureBlock(graph, Surface.NormalWS));
                    }
                }
                else
                {
                    int input = field == Surface.Smoothness ? UnityPBRNode.SmoothnessSlot :
                        field == Surface.Metallic ? UnityPBRNode.MetallicSlot :
                        field == Surface.Specular ? UnityPBRNode.SpecularSlot :
                        field == Surface.Occlusion ? UnityPBRNode.OcclusionSlot :
                        field == Surface.CoatMask ? UnityPBRNode.CoatMaskSlot :
                        field == Surface.CoatSmoothness ? UnityPBRNode.CoatSmoothnessSlot : -1;
                    if (pbr == null || input < 0)
                        throw new FormatException("Unsupported active surface block " + field.name + ".");
                    CopyInput(slot, pbr, input);
                }
            }
            // Retain the shared Alpha, Clip, Smoothness and NormalWS blocks in place.
            // Remove old inputs only once every consumer has been connected.
            foreach (var block in blocks)
                if (active.Contains(block.descriptor) && !WhimSurfaceSubTarget.SupportedBlocks.Contains(block.descriptor))
                    graph.RemoveNode(block);
            WhimSurfaceSubTarget.SyncOutputs(graph);
            if (created.Count > 0) WhimShaderArrangement.Arrange(graph, created);
            Finish(checkpoint);
        }
    }
}
