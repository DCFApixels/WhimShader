using System;
using System.Linq;
using UnityEditor.Graphing;
using UnityEditor.Graphing.Util;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Internal;
using UnityEngine;

namespace DCFApixels.WhimShader
{
    internal static class WhimInterpolators
    {
        internal static string Label(MaterialSlot source)
        {
            if (source == null) return "Interpolator";
            var label = source.RawDisplayName();
            if (string.IsNullOrEmpty(label) || label == "Out")
                label = source.owner is PropertyNode property ? property.property.displayName : source.owner.name;
            return NodeUtils.ConvertToValidHLSLIdentifier(label);
        }

        internal static bool CanInsert(IEdge edge)
        {
            var source = edge.outputSlot.slot;
            var destination = edge.inputSlot.slot;
            return source?.owner?.owner is { isSubGraph: false } && destination != null && source is not WhimGeometrySlot &&
                source.concreteValueType is ConcreteSlotValueType.Vector1 or ConcreteSlotValueType.Vector2
                    or ConcreteSlotValueType.Vector3 or ConcreteSlotValueType.Vector4 &&
                (NodeUtils.GetEffectiveShaderStageCapability(source, true) & ShaderStageCapability.Vertex) != 0 &&
                (NodeUtils.GetEffectiveShaderStageCapability(destination, false) & ShaderStageCapability.Fragment) != 0;
        }

        internal static BlockNode Declare(GraphData graph, string name, int width,
            BlockNode.CustomInterpolationType mode = BlockNode.CustomInterpolationType.Linear, string seed = null)
        {
            if (graph.isSubGraph || width < 1 || width > 4) throw new ArgumentException("Invalid interpolator declaration.");
            var block = new BlockNode();
            block.InitCustomDefault();
            block.customName = GraphUtil.SanitizeName(graph.vertexContext.blocks.Select(b => b.value.descriptor.name),
                "{0}_{1}", name);
            block.customWidth = (BlockNode.CustomBlockType)width;
            block.customInterpolation = mode;
            if (seed != null) WhimShaderStages.SetMigrationIds(block, seed, "interpolator");
            graph.AddBlock(block, graph.vertexContext, -1);
            return block;
        }

        internal static CustomInterpolatorNode Read(BlockNode block, Vector2 position, string seed = null)
        {
            var reader = new CustomInterpolatorNode();
            reader.ConnectToCustomBlock(block);
            var draw = reader.drawState;
            draw.position = new Rect(position, Vector2.zero);
            reader.drawState = draw;
            if (seed != null) WhimShaderStages.SetMigrationIds(reader, seed, "reader");
            block.owner.AddNode(reader);
            return reader;
        }

        internal static CustomInterpolatorNode Insert(GraphData graph, IEdge edge, Vector2 position)
        {
            if (!CanInsert(edge)) throw new ArgumentException("This wire cannot cross shader stages.");
            var source = edge.outputSlot.slot;
            var block = Declare(graph, Label(source), source.concreteValueType.GetChannelCount());
            CustomInterpolatorNode reader = null;
            try
            {
                Connect(graph, edge.outputSlot, block.GetSlotReference(0));
                reader = Read(block, position);
                if (source.owner.group != null && source.owner.group == edge.inputSlot.node.group)
                    graph.SetGroup(reader, source.owner.group);
                Connect(graph, reader.GetSlotReference(0), edge.inputSlot);
                return reader;
            }
            catch
            {
                if (reader != null) graph.RemoveNode(reader);
                graph.RemoveNode(block);
                if (!edge.inputSlot.slot.isConnected) Connect(graph, edge.outputSlot, edge.inputSlot);
                throw;
            }
        }

        internal static void Connect(GraphData graph, SlotReference source, SlotReference input)
        {
            if (graph.Connect(source, input) == null)
                throw new InvalidOperationException("Failed to connect interpolator to " + input.node.name);
        }
    }
}
