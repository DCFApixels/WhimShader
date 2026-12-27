using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.Graphing;
using UnityEditor.Graphing.Util;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Internal;
using UnityEngine;

namespace DCFApixels.WhimShader
{
    // Read-only compatibility with graphs saved before named interpolators.
    [Serializable]
    internal sealed class WhimVertexToFragmentNode : AbstractMaterialNode
    {
        internal const int Input = 0, Output = 1;
        [SerializeField] BlockNode.CustomInterpolationType interpolation;
        [SerializeField] int fixedWidth;
        [SerializeField] string varyingName;
        internal override bool ExposeToSearcher => false;
        public override bool allowedInSubGraph => false;
        public WhimVertexToFragmentNode()
        {
            name = "Vertex To Fragment";
            UpdateNodeAfterDeserialization();
        }

        public override void UpdateNodeAfterDeserialization()
        {
            if (fixedWidth > 0)
            {
                var type = fixedWidth switch { 1 => SlotValueType.Vector1, 2 => SlotValueType.Vector2,
                    3 => SlotValueType.Vector3, _ => SlotValueType.Vector4 };
                AddSlot(MaterialSlot.CreateMaterialSlot(type, Input, "In", "In", SlotType.Input, Vector4.zero, ShaderStageCapability.Vertex));
                AddSlot(MaterialSlot.CreateMaterialSlot(type, Output, "Out", "Out", SlotType.Output, Vector4.zero, ShaderStageCapability.Fragment));
                return;
            }
            AddSlot(new DynamicVectorMaterialSlot(Input, "In", "In", SlotType.Input,
                Vector4.zero, ShaderStageCapability.Vertex));
            AddSlot(new DynamicVectorMaterialSlot(Output, "Out", "Out", SlotType.Output,
                Vector4.zero, ShaderStageCapability.Fragment));
            RemoveSlotsNameNotMatching(new[] { Input, Output });
        }

        // Shader Graph walks these overloads for stage constraints. Type inference and
        // preview dependencies still see the real connection through GetInputSlots(list).
        public override void GetInputSlots<T>(MaterialSlot startingSlot, List<T> foundSlots) { }
        public override void GetOutputSlots<T>(MaterialSlot startingSlot, List<T> foundSlots) { }

        internal static void Migrate(GraphData graph)
        {
            var legacy = graph.GetNodes<WhimVertexToFragmentNode>().ToArray();
            if (legacy.Length == 0) return;
            graph.ValidateGraph();
            foreach (var node in legacy)
            {
                var input = node.FindInputSlot<MaterialSlot>(Input);
                var source = graph.GetEdges(input.slotReference).SingleOrDefault()?.outputSlot.slot;
                var width = node.FindOutputSlot<MaterialSlot>(Output).concreteValueType.GetChannelCount();
                var block = WhimInterpolators.Declare(graph, string.IsNullOrEmpty(node.varyingName)
                    ? WhimInterpolators.Label(source) : node.varyingName, width, node.interpolation, node.objectId);
                var target = block.FindInputSlot<MaterialSlot>(0);
                if (input is DynamicVectorMaterialSlot dynamic && target is Vector1MaterialSlot scalar) scalar.value = dynamic.value.x;
                else if (input.GetType() == target.GetType()) target.CopyValuesFrom(input);
                var reader = WhimInterpolators.Read(block, node.drawState.position.position, node.objectId);
                if (node.group != null) graph.SetGroup(reader, node.group);
                if (source != null) WhimInterpolators.Connect(graph, source.slotReference, target.slotReference);
                foreach (var edge in graph.GetEdges(node.GetSlotReference(Output)).ToArray())
                    WhimInterpolators.Connect(graph, reader.GetSlotReference(0), edge.inputSlot);
                foreach (var metadata in graph.GetNodes<WhimShaderNodePresentationMetadata>())
                {
                    foreach (var alias in metadata.authoringNames.Where(a => a.nodeId == node.objectId))
                        alias.nodeId = reader.objectId;
                    metadata.previews.RemoveAll(entry => entry.nodeId == node.objectId);
                }
                graph.RemoveNode(node);
            }
            graph.ValidateGraph();
        }
    }
}
