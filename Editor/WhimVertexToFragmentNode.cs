using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing.Controls;
using UnityEditor.ShaderGraph.Internal;
using UnityEngine;

namespace DCFApixels.WhimShader
{
    [Serializable, Title("Utility", "Vertex To Fragment")]
    internal sealed class WhimVertexToFragmentNode : AbstractMaterialNode, IGeneratesBodyCode
    {
        internal const int Input = 0, Output = 1;
        [SerializeField] BlockNode.CustomInterpolationType interpolation;

        [EnumControl("Interpolation")]
        public BlockNode.CustomInterpolationType Interpolation
        {
            get => interpolation;
            set
            {
                if (interpolation == value) return;
                interpolation = value;
                Dirty(ModificationScope.Graph);
            }
        }

        public override bool allowedInSubGraph => false;
        public override bool hasPreview => true;
        public WhimVertexToFragmentNode()
        {
            name = "Vertex To Fragment";
            synonyms = new[] { "vertex interpolator", "varying", "custom interpolator", "vertex to pixel" };
            UpdateNodeAfterDeserialization();
        }

        public override void UpdateNodeAfterDeserialization()
        {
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

        public override void ValidateNode()
        {
            base.ValidateNode();
            if (owner == null) return;
            var input = FindInputSlot<MaterialSlot>(Input);
            if (input.isConnected && !WhimShaderStages.Compatible(owner.GetEdges(input.slotReference).First().outputSlot.slot, input))
                owner.AddValidationError(objectId, "Vertex To Fragment needs a vertex-compatible input.",
                    UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error);
        }

        // Individual node previews use the input directly, like native custom interpolators.
        public void GenerateNodeCode(ShaderStringBuilder builder, GenerationMode mode)
        {
            var type = FindOutputSlot<MaterialSlot>(Output).concreteValueType.ToShaderString();
            builder.AppendLine($"{type} {GetVariableNameForSlot(Output)} = {GetSlotValue(Input, mode)};");
        }

        internal static bool CanInsert(IEdge edge)
        {
            var source = edge.outputSlot.slot;
            var destination = edge.inputSlot.slot;
            return source?.owner?.owner is { isSubGraph: false } && destination != null &&
                source.concreteValueType is ConcreteSlotValueType.Vector1 or ConcreteSlotValueType.Vector2
                    or ConcreteSlotValueType.Vector3 or ConcreteSlotValueType.Vector4 &&
                (NodeUtils.GetEffectiveShaderStageCapability(source, true) & ShaderStageCapability.Vertex) != 0 &&
                (NodeUtils.GetEffectiveShaderStageCapability(destination, false) & ShaderStageCapability.Fragment) != 0;
        }

        // Only run on the importer graph or a private generation copy. Native SG
        // discovers readers per pass after Pass Switch has selected the active edges.
        internal static void Lower(GraphData graph)
        {
            foreach (var node in graph.GetNodes<WhimVertexToFragmentNode>().ToArray())
            {
                var upstream = graph.GetEdges(node.GetSlotReference(Input)).SingleOrDefault();
                var consumers = graph.GetEdges(node.GetSlotReference(Output)).Select(e => e.inputSlot).ToArray();
                if (upstream == null || consumers.Length == 0) continue;
                var block = new BlockNode();
                block.InitCustomDefault();
                block.customName = "WhimVarying_" + node.objectId;
                block.customWidth = (BlockNode.CustomBlockType)node.FindOutputSlot<MaterialSlot>(Output).concreteValueType.GetChannelCount();
                block.customInterpolation = node.Interpolation;
                graph.AddBlock(block, graph.vertexContext, -1);
                var reader = new CustomInterpolatorNode();
                reader.ConnectToCustomBlock(block);
                graph.AddNode(reader);
                if (graph.Connect(upstream.outputSlot, block.GetSlotReference(0)) == null)
                    throw new InvalidOperationException("Failed to write vertex interpolator " + block.customName);
                foreach (var input in consumers)
                    if (graph.Connect(reader.GetSlotReference(0), input) == null)
                        throw new InvalidOperationException("Failed to read vertex interpolator " + block.customName);
                graph.RemoveNode(node);
            }
        }
    }
}
