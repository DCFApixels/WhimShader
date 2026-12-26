using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.Graphing;
using UnityEditor.Graphing.Util;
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
        [SerializeField] int fixedWidth;
        [SerializeField] string varyingName;
        internal int FixedWidth => fixedWidth;
        internal string VaryingName => varyingName ?? string.Empty;

        internal void SetName(string value)
        {
            varyingName = string.IsNullOrWhiteSpace(value) ? null : NodeUtils.ConvertToValidHLSLIdentifier(value.Trim());
            Dirty(ModificationScope.Graph);
        }

        internal void SetWidth(int width)
        {
            if (width == fixedWidth || width < 0 || width > 4) return;
            // SG AddSlot replaces by ID, keeps wires and converts the previous value via CopyValuesFrom.
            fixedWidth = width;
            UpdateNodeAfterDeserialization();
            owner?.ValidateGraph();
            Dirty(ModificationScope.Topological);
        }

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
            return source?.owner?.owner is { isSubGraph: false } && destination != null && source is not WhimGeometrySlot &&
                source.concreteValueType is ConcreteSlotValueType.Vector1 or ConcreteSlotValueType.Vector2
                    or ConcreteSlotValueType.Vector3 or ConcreteSlotValueType.Vector4 &&
                (NodeUtils.GetEffectiveShaderStageCapability(source, true) & ShaderStageCapability.Vertex) != 0 &&
                (NodeUtils.GetEffectiveShaderStageCapability(destination, false) & ShaderStageCapability.Fragment) != 0;
        }

        // A named block and its readers are the native representation. Inline
        // stores the declared type as well (it can differ from the source width).
        internal BlockNode Expose(string requestedName = null)
        {
            var graph = owner;
            var block = new BlockNode();
            block.InitCustomDefault();
            string label = requestedName ?? (string.IsNullOrEmpty(varyingName) ? "CustomInterpolator" : varyingName);
            block.customName = GraphUtil.SanitizeName(graph.vertexContext.blocks.Select(b => b.value.descriptor.name),
                "{0}_{1}", label);
            block.customWidth = (BlockNode.CustomBlockType)FindOutputSlot<MaterialSlot>(Output).concreteValueType.GetChannelCount();
            block.customInterpolation = Interpolation;
            graph.AddBlock(block, graph.vertexContext, -1);
            var input = FindInputSlot<MaterialSlot>(Input);
            var target = block.FindInputSlot<MaterialSlot>(0);
            if (input is DynamicVectorMaterialSlot dynamic && target is Vector1MaterialSlot scalar) scalar.value = dynamic.value.x;
            else if (input.GetType() == target.GetType()) target.CopyValuesFrom(input);
            var reader = new CustomInterpolatorNode { group = group, drawState = drawState };
            reader.ConnectToCustomBlock(block);
            graph.AddNode(reader);
            var upstream = graph.GetEdges(input.slotReference).SingleOrDefault();
            if (upstream != null) Connect(graph, upstream.outputSlot, target.slotReference);
            foreach (var edge in graph.GetEdges(GetSlotReference(Output)).ToArray())
                Connect(graph, reader.GetSlotReference(0), edge.inputSlot);
            graph.RemoveNode(this);
            return block;
        }

        internal static WhimVertexToFragmentNode Inline(BlockNode block, CustomInterpolatorNode selected = null)
        {
            var graph = block.owner;
            var readers = graph.GetNodes<CustomInterpolatorNode>().Where(r => r.e_targetBlockNode == block).ToArray();
            var anchor = selected ?? readers.FirstOrDefault();
            var node = new WhimVertexToFragmentNode {
                varyingName = block.customName, fixedWidth = (int)block.customWidth,
                interpolation = block.customInterpolation, group = anchor?.group
            };
            node.UpdateNodeAfterDeserialization();
            var draw = anchor?.drawState ?? node.drawState;
            if (anchor == null) draw.position = new Rect(graph.vertexContext.position + new Vector2(-300, 0), Vector2.zero);
            node.drawState = draw;
            graph.AddNode(node);
            node.FindInputSlot<MaterialSlot>(Input).CopyValuesFrom(block.FindInputSlot<MaterialSlot>(0));
            var upstream = graph.GetEdges(block.GetSlotReference(0)).SingleOrDefault();
            if (upstream != null) Connect(graph, upstream.outputSlot, node.GetSlotReference(Input));
            foreach (var reader in readers)
            {
                foreach (var edge in graph.GetEdges(reader.GetSlotReference(0)).ToArray())
                    Connect(graph, node.GetSlotReference(Output), edge.inputSlot);
                graph.RemoveNode(reader);
            }
            graph.RemoveNode(block);
            return node;
        }

        static void Connect(GraphData graph, SlotReference source, SlotReference input)
        {
            if (graph.Connect(source, input) == null)
                throw new InvalidOperationException("Failed to connect interpolator to " + input.node.name);
        }

        // Only run on the importer graph or a private generation copy.
        internal static void Lower(GraphData graph)
        {
            foreach (var node in graph.GetNodes<WhimVertexToFragmentNode>().ToArray())
                if (node.FindOutputSlot<MaterialSlot>(Output).isConnected)
                    node.Expose(string.IsNullOrEmpty(node.varyingName) ? "WhimVarying_" + node.objectId : node.varyingName);
        }
    }
}
