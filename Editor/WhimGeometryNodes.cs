using System;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing.Controls;
using UnityEditor.ShaderGraph.Internal;
using UnityEditor.ShaderGraph.ProviderSystem;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    // A connection carries instructions, never a float or a shader property.
    // Shader Graph's explicit slot handshake applies to both ends of the wire.
    [Serializable]
    internal sealed class WhimGeometrySlot : Vector1MaterialSlot, INeedsExplicitCompatibilityTest
    {
        [SerializeField] internal WhimPrimitive primitive;
        [SerializeField] internal WhimStream stream;
        [SerializeField] internal WhimCopies copies = WhimCopies.One;
        internal void CopyProgram(WhimGeometrySlot other)
        {
            primitive = other.primitive;
            stream = other.stream;
            copies = other.copies;
        }
        internal bool IsSource => isInputSlot && owner is (BlockNode or WhimShaderPassSwitchNode);
        public WhimGeometrySlot() { }
        internal WhimGeometrySlot(int id, string label, SlotType direction)
            : base(id, label, label, direction, 0, ShaderStageCapability.Vertex) { }
        public bool HasExplicitCompatibility(MaterialSlot other)
        {
            if (other is not WhimGeometrySlot slot) return false;
            var input = isInputSlot ? this : slot;
            var output = isInputSlot ? slot : this;
            return input.IsSource || output.owner is not (WhimSourceMeshNode or WhimShaderPassSwitchNode);
        }
        public override VisualElement InstantiateControl() => null;
    }

    [Serializable]
    internal abstract class WhimGeometryNode : AbstractMaterialNode, IGeneratesBodyCode
    {
        protected const ShaderStageCapability Vertex = ShaderStageCapability.Vertex;
        public override bool allowedInSubGraph => false;
        public override bool hasPreview => false;
        protected WhimGeometryNode(string title)
        {
            name = title;
            UpdateNodeAfterDeserialization();
        }

        protected void Geometry(int id = 1, string label = "Geometry") =>
            AddSlot(new WhimGeometrySlot(id, label, SlotType.Input));
        protected void Scalar(int id, string label, float value = 0) =>
            AddSlot(new Vector1MaterialSlot(id, label, label, SlotType.Input, value, Vertex));
        protected void Pair(int id, string label, Vector2 value) =>
            AddSlot(new Vector2MaterialSlot(id, label, label, SlotType.Input, value, Vertex));
        protected void Vector(int id, string label, Vector3 value = default) =>
            AddSlot(new Vector3MaterialSlot(id, label, label, SlotType.Input, value, Vertex));
        protected void Output(int id, string label) =>
            AddSlot(new Vector3MaterialSlot(id, label, label, SlotType.Output, Vector3.zero, Vertex));
        public abstract void GenerateNodeCode(ShaderStringBuilder builder, GenerationMode mode);
    }

    internal enum WhimPrimitive { Triangle, Line, Point }
    internal enum WhimStream { TriangleStrip, LineStrip, Point }
    internal enum WhimCopies { One = 1, Two, Three, Four, Five, Six, Seven, Eight }

    [Serializable, Title("Geometry", "Input", "Source Mesh")]
    internal sealed class WhimSourceMeshNode : WhimGeometryNode
    {
        public WhimSourceMeshNode() : base("Source Mesh") { }
        public override void UpdateNodeAfterDeserialization() =>
            AddSlot(new WhimGeometrySlot(0, "Mesh", SlotType.Output));
        public override void GenerateNodeCode(ShaderStringBuilder builder, GenerationMode mode) { }
    }

    // Legacy file reader and private codegen adapter. Never offered in either node catalog.
    [Serializable]
    internal sealed class WhimGeometryStageNode : WhimGeometryNode
    {
        [SerializeField] WhimPrimitive primitive;
        [SerializeField] WhimStream stream;
        [SerializeField] WhimCopies copies = WhimCopies.One;

        [EnumControl("Input")]
        public WhimPrimitive Primitive { get => primitive; set { primitive = value; Dirty(ModificationScope.Graph); } }
        [EnumControl("Output")]
        public WhimStream Stream { get => stream; set { stream = value; Dirty(ModificationScope.Graph); } }
        [EnumControl("Copies")]
        public WhimCopies Copies { get => copies; set { copies = value; Dirty(ModificationScope.Graph); } }

        public WhimGeometryStageNode() : base("Geometry Stage") { }
        public override void UpdateNodeAfterDeserialization()
        {
            Geometry();
            AddSlot(new PositionMaterialSlot(2, "Position", "Position", CoordinateSpace.Object, Vertex));
            Output(0, "Position");
        }

        internal string Define => "WHIM_STAGE_" + objectId;
        internal void Report(string message) => owner.AddValidationError(objectId, message,
            UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error);

        internal bool ValidProgram()
        {
            if (owner == null || !FindInputSlot<MaterialSlot>(1).isConnected) return false;
            try { WhimGeometryProgram.Build(this, null, GenerationMode.ForReals); return true; }
            catch (InvalidOperationException e) { Report(e.Message); return false; }
        }

        public override void ValidateNode()
        {
            base.ValidateNode();
            ValidProgram();
        }

        public override void GenerateNodeCode(ShaderStringBuilder builder, GenerationMode mode)
        {
            builder.AppendLine($"float3 {GetVariableNameForSlot(0)} = {GetSlotValue(2, mode)};");
            if (ValidProgram())
                WhimGeometryProgram.Build(this, builder, mode);
        }
    }

    [Serializable]
    internal abstract class WhimPrimitiveNode : WhimGeometryNode
    {
        protected WhimPrimitiveNode(string title) : base(title) { }
        protected abstract string Expression(GenerationMode mode);
        public override void UpdateNodeAfterDeserialization()
        {
            if (this is WhimPrimitiveIDNode or WhimPrimitiveAreaNode or WhimIterationNode)
                AddSlot(new Vector1MaterialSlot(0, "Out", "Out", SlotType.Output, 0, Vertex));
            else if (this is WhimPrimitiveNormalNode) Output(0, "Normal");
            else
            {
                if (this is WhimPrimitiveVertexNode) Scalar(1, "Index");
                if (this is WhimPrimitiveSampleNode) Vector(1, "Barycentric", Vector3.one / 3);
                Output(0, "Position");
                Output(2, "Normal");
                AddSlot(new Vector2MaterialSlot(3, "UV", "UV", SlotType.Output, Vector2.zero, Vertex));
                AddSlot(new Vector4MaterialSlot(4, "Color", "Color", SlotType.Output, Vector4.one, Vertex));
            }
        }

        public override void GenerateNodeCode(ShaderStringBuilder b, GenerationMode mode)
        {
            foreach (var slot in this.GetOutputSlots<MaterialSlot>())
                b.AppendLine($"{slot.concreteValueType.ToShaderString()} {GetVariableNameForSlot(slot.id)} = 0;");
            b.AppendLine("#if defined(WHIM_GEOMETRY)");
            if (FindOutputSlot<MaterialSlot>(2) == null)
                b.AppendLine($"{GetVariableNameForSlot(0)} = {Expression(mode)};");
            else
            {
                b.AppendLine("{");
                b.AppendLine($"WhimGeoVertex sampleData = {Expression(mode)};");
                b.AppendLine($"{GetVariableNameForSlot(0)} = sampleData.pos;");
                b.AppendLine($"{GetVariableNameForSlot(2)} = sampleData.normal;");
                b.AppendLine($"{GetVariableNameForSlot(3)} = sampleData.uv;");
                b.AppendLine($"{GetVariableNameForSlot(4)} = sampleData.color;");
                b.AppendLine("}");
            }
            b.AppendLine("#endif");
        }
    }

    [Serializable, Title("Geometry", "Input", "Primitive ID")]
    internal sealed class WhimPrimitiveIDNode : WhimPrimitiveNode
    {
        public WhimPrimitiveIDNode() : base("Primitive ID") { }
        protected override string Expression(GenerationMode mode) => "whimPrimitiveID";
    }

    [Serializable, Title("Geometry", "Input", "Primitive Normal")]
    internal sealed class WhimPrimitiveNormalNode : WhimPrimitiveNode
    {
        public WhimPrimitiveNormalNode() : base("Primitive Normal") { }
        protected override string Expression(GenerationMode mode) => "WhimGeoUnit(WhimGeoCross())";
    }

    [Serializable, Title("Geometry", "Input", "Primitive Area")]
    internal sealed class WhimPrimitiveAreaNode : WhimPrimitiveNode
    {
        public WhimPrimitiveAreaNode() : base("Primitive Area") { }
        protected override string Expression(GenerationMode mode) => "0.5 * length(WhimGeoCross())";
    }

    [Serializable, Title("Geometry", "Input", "Primitive Vertex")]
    internal sealed class WhimPrimitiveVertexNode : WhimPrimitiveNode
    {
        public WhimPrimitiveVertexNode() : base("Primitive Vertex") { }
        protected override string Expression(GenerationMode mode) => $"whimSource[(uint)clamp(floor({GetSlotValue(1, mode)}), 0, 2)]";
    }

    [Serializable, Title("Geometry", "Input", "Primitive Center")]
    internal sealed class WhimPrimitiveCenterNode : WhimPrimitiveNode
    {
        public WhimPrimitiveCenterNode() : base("Primitive Center") { }
        protected override string Expression(GenerationMode mode) => "WhimGeoSample(whimCenterWeights)";
    }

    [Serializable, Title("Geometry", "Input", "Primitive Sample")]
    internal sealed class WhimPrimitiveSampleNode : WhimPrimitiveNode
    {
        public WhimPrimitiveSampleNode() : base("Primitive Sample") { }
        protected override string Expression(GenerationMode mode) => $"WhimGeoSample({GetSlotValue(1, mode)})";
    }

    [Serializable, Title("Utility", "Iteration")]
    internal sealed class WhimIterationNode : WhimPrimitiveNode
    {
        public WhimIterationNode() : base("Iteration") { }
        protected override string Expression(GenerationMode mode) => "whimIteration";
    }

    [Serializable]
    internal abstract class WhimCommandNode : WhimGeometryNode
    {
        protected WhimCommandNode(string title) : base(title) { }
        public sealed override void UpdateNodeAfterDeserialization()
        {
            Inputs();
            AddSlot(new WhimGeometrySlot(0, "Out", SlotType.Output));
        }
        protected abstract void Inputs();
        // The stage inlines the connected command tree in strip order. SG still
        // owns all numeric inputs, dependency traversal and expression sharing.
        public sealed override void GenerateNodeCode(ShaderStringBuilder b, GenerationMode mode) { }
    }

    [Serializable, Title("Geometry", "Generation", "Add Vertex")]
    internal sealed class WhimAddVertexNode : WhimCommandNode
    {
        public WhimAddVertexNode() : base("Add Vertex") { }
        protected override void Inputs()
        {
            Geometry(); Vector(2, "Position"); Vector(3, "Normal", Vector3.forward); Pair(4, "UV", Vector2.zero);
            AddSlot(new Vector4MaterialSlot(5, "Color", "Color", SlotType.Input, Vector4.one, Vertex));
        }
    }

    [Serializable, Title("Geometry", "Generation", "Add Triangle")]
    internal sealed class WhimAddTriangleNode : WhimCommandNode
    {
        public WhimAddTriangleNode() : base("Add Triangle") { }
        protected override void Inputs() { Geometry(); Vector(2, "A"); Vector(3, "B", Vector3.right); Vector(4, "C", Vector3.up); }
    }

    [Serializable, Title("Geometry", "Generation", "Add Quad")]
    internal sealed class WhimAddQuadNode : WhimCommandNode
    {
        public WhimAddQuadNode() : base("Add Quad") { }
        protected override void Inputs()
        {
            Geometry(); Vector(2, "A"); Vector(3, "B", Vector3.right); Vector(4, "C", Vector3.up);
            Vector(5, "D", Vector3.right + Vector3.up);
        }
    }

    [Serializable, Title("Geometry", "Generation", "Add Line")]
    internal sealed class WhimAddLineNode : WhimCommandNode
    {
        public WhimAddLineNode() : base("Add Line") { }
        protected override void Inputs() { Geometry(); Vector(2, "Start"); Vector(3, "End", Vector3.up); }
    }

    [Serializable, Title("Geometry", "Generation", "Add Ribbon")]
    internal sealed class WhimAddRibbonNode : WhimCommandNode
    {
        public WhimAddRibbonNode() : base("Add Ribbon") { }
        protected override void Inputs()
        {
            Geometry(); Vector(2, "Root"); Vector(3, "Direction", Vector3.up); Vector(4, "Side", Vector3.right);
            Scalar(5, "Width", .12f); Scalar(6, "TipWidth"); Vector(7, "Bend");
        }
    }

    [Serializable, Title("Geometry", "Generation", "Add Billboard")]
    internal sealed class WhimAddBillboardNode : WhimCommandNode
    {
        public WhimAddBillboardNode() : base("Add Billboard") { }
        protected override void Inputs() { Geometry(); Vector(2, "Center"); Pair(3, "Size", Vector2.one); }
    }

    [Serializable, Title("Geometry", "Generation", "Add Box")]
    internal sealed class WhimAddBoxNode : WhimCommandNode
    {
        public WhimAddBoxNode() : base("Add Box") { }
        protected override void Inputs() { Geometry(); Vector(2, "Center"); Vector(3, "Size", Vector3.one); }
    }

    [Serializable, Title("Geometry", "Generation", "Restart Strip")]
    internal sealed class WhimRestartStripNode : WhimCommandNode
    {
        public WhimRestartStripNode() : base("Restart Strip") { }
        protected override void Inputs() => Geometry();
    }

    [Serializable, Title("Geometry", "Operations", "Merge")]
    internal sealed class WhimMergeNode : WhimCommandNode
    {
        public WhimMergeNode() : base("Merge") { }
        protected override void Inputs() { Geometry(1, "A"); Geometry(2, "B"); }
    }

    [Serializable, Title("Geometry", "Operations", "Transform Geometry")]
    internal sealed class WhimTransformGeometryNode : WhimCommandNode
    {
        public WhimTransformGeometryNode() : base("Transform Geometry") { }
        protected override void Inputs()
        {
            Geometry(); Vector(2, "Offset"); Vector(3, "Rotation"); Vector(4, "Scale", Vector3.one);
        }
    }

    [Serializable, Title("Geometry", "Operations", "Extrude")]
    internal sealed class WhimExtrudeNode : WhimCommandNode
    {
        public WhimExtrudeNode() : base("Extrude") { }
        protected override void Inputs() { Geometry(); Vector(2, "Offset", Vector3.forward); }
    }

    [Serializable, Title("Geometry", "Operations", "Subdivide")]
    internal sealed class WhimSubdivideNode : WhimCommandNode
    {
        public WhimSubdivideNode() : base("Subdivide") { }
        protected override void Inputs() => Geometry();
    }

    [Serializable, Title("Utility", "Geometry Branch")]
    internal sealed class WhimGeometryBranchNode : WhimCommandNode
    {
        public WhimGeometryBranchNode() : base("Geometry Branch") { }
        protected override void Inputs() { Geometry(1, "True"); Geometry(2, "False"); Scalar(3, "Predicate", 1); }
    }
}
