using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEditor.Graphing;
using UnityEditor.Rendering.Universal;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Internal;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    [Flags]
    internal enum WhimRendererInputs
    {
        None = 0, FetchColorBuffer = 1, OpaqueColor = 2, Depth = 4, Normal = 8, Motion = 16, DepthStencil = 32
    }

    // Fetch Color Buffer is the blit input. URP's Color requirement is the earlier opaque copy.
    // Neither reading depth nor sampling normals implies binding a writable depth/stencil target.
    internal sealed class WhimFullscreenRequirements : Foldout
    {
        static readonly (WhimRendererInputs flag, string label)[] rows =
        {
            (WhimRendererInputs.FetchColorBuffer, "Fetch Color Buffer"),
            (WhimRendererInputs.OpaqueColor, "Color (Opaque)"),
            (WhimRendererInputs.Depth, "Depth"),
            (WhimRendererInputs.Normal, "Normal"),
            (WhimRendererInputs.Motion, "Motion"),
            (WhimRendererInputs.DepthStencil, "Bind Depth-Stencil Attachment")
        };
        readonly Toggle[] indicators = new Toggle[rows.Length];
        readonly GraphData graph;

        internal WhimFullscreenRequirements(GraphData graph)
        {
            this.graph = graph;
            text = "Renderer Requirements";
            name = "fullscreen-requirements";
            contentContainer.style.marginLeft = 0;
            tooltip = "Settings for Full Screen Pass Renderer Feature, pass 0. Includes all connected keyword variants. Renderer assets are left unchanged.";
            for (int i = 0; i < rows.Length; ++i)
            {
                var field = new Toggle { text = rows[i].label, focusable = false };
                field.SetEnabled(false);
                Add(indicators[i] = field);
            }
            Refresh();
        }

        internal void Refresh()
        {
            var inputs = Analyze(graph);
            for (int i = 0; i < rows.Length; ++i)
                indicators[i].SetValueWithoutNotify((inputs & rows[i].flag) != 0);
        }

        internal static WhimRendererInputs Analyze(GraphData graph)
        {
            var inputs = WhimRendererInputs.None;
            var data = WhimFullscreen.Target(graph)?.fullscreenData;
            if (data == null) return inputs;
            if (data.enableStencil || data.depthWrite || data.depthTestMode != UnityEngine.Rendering.CompareFunction.Disabled)
                inputs |= WhimRendererInputs.DepthStencil;

            var visited = new HashSet<AbstractMaterialNode>();
            var pending = new Stack<AbstractMaterialNode>();
            foreach (var block in graph.fragmentContext.blocks)
                if (block.value.isActive) pending.Push(block.value);
            while (pending.Count > 0)
            {
                var node = pending.Pop();
                if (node == null || !visited.Add(node)) continue;
                switch (node)
                {
                    case WhimBlitSourceNode:
                        inputs |= WhimRendererInputs.FetchColorBuffer;
                        break;
                    case UniversalSampleBufferNode sample:
                        inputs |= sample.bufferType switch
                        {
                            UniversalSampleBufferNode.BufferType.BlitSource => WhimRendererInputs.FetchColorBuffer,
                            UniversalSampleBufferNode.BufferType.NormalWorldSpace => WhimRendererInputs.Normal,
                            _ => WhimRendererInputs.Motion
                        };
                        break;
                    case SubGraphNode sub when sub.asset != null:
                        // The importer flattens nested function dependencies into the asset.
                        foreach (var f in sub.asset.functions)
                        {
                            if (f.key != null && f.key.StartsWith(ManualKey, StringComparison.Ordinal) &&
                                int.TryParse(f.key.Substring(ManualKey.Length), out int mask))
                                inputs |= (WhimRendererInputs)mask;
                            inputs |= ReadCode(f.value);
                        }
                        break;
                    case CustomFunctionNode function:
                        inputs |= ReadCode(function.functionBody);
                        if (function is WhimShaderCustomFunctionNode custom)
                            inputs |= custom.rendererInputs | ReadCode(custom.appliedSource);
                        break;
                }
                foreach (var input in node.GetInputSlots<MaterialSlot>())
                {
                    if (node is WhimShaderRerouteNode reroute && input != reroute.In) continue;
                    foreach (var edge in graph.GetEdges(input.slotReference))
                    {
                        if (edge.outputSlot.node is WhimBlitUVNode && edge.outputSlot.slotId == 1)
                            inputs |= WhimRendererInputs.FetchColorBuffer;
                        pending.Push(edge.outputSlot.node);
                    }
                }
            }

            var native = ShaderGraphRequirements.FromNodes(visited, ShaderStageCapability.Fragment, false);
            if (native.requiresCameraOpaqueTexture) inputs |= WhimRendererInputs.OpaqueColor;
            if (native.requiresDepthTexture || native.requiresPosition != 0 || native.requiresPositionPredisplacement != 0)
                inputs |= WhimRendererInputs.Depth;
            if (native.requiresNormal != 0 || native.requiresBitangent != 0) inputs |= WhimRendererInputs.Normal;
            return inputs;
        }

        internal const string ManualKey = "WhimRendererInputs_";
        static WhimRendererInputs ReadCode(string code)
        {
            if (string.IsNullOrEmpty(code)) return WhimRendererInputs.None;
            code = Regex.Replace(code, @"/\*[\s\S]*?\*/|//[^\r\n]*", " ");
            var inputs = WhimRendererInputs.None;
            if (code.Contains("_BlitTexture") || WhimBlitSourceNode.UsesBlit(code) || code.Contains("Unity_Universal_SampleBuffer_BlitSource_"))
                inputs |= WhimRendererInputs.FetchColorBuffer;
            if (code.Contains("_CameraDepthTexture") || code.Contains("SceneDepth(") || code.Contains("SHADERGRAPH_SAMPLE_SCENE_DEPTH"))
                inputs |= WhimRendererInputs.Depth;
            if (code.Contains("_CameraNormalsTexture") || code.Contains("SceneNormals(") || code.Contains("SHADERGRAPH_SAMPLE_SCENE_NORMAL") ||
                code.Contains("Unity_Universal_SampleBuffer_NormalWorldSpace_")) inputs |= WhimRendererInputs.Normal;
            if (code.Contains("_MotionVectorTexture") || code.Contains("Unity_Universal_SampleBuffer_MotionVectors_")) inputs |= WhimRendererInputs.Motion;
            if (code.Contains("_CameraOpaqueTexture") || code.Contains("SceneColor(") || code.Contains("SHADERGRAPH_SAMPLE_SCENE_COLOR"))
                inputs |= WhimRendererInputs.OpaqueColor;
            return inputs;
        }
    }
}
