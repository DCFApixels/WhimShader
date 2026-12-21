using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.Graphing;
using UnityEditor.Rendering.Universal.ShaderGraph;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Internal;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    // An empty override inherits Default. Keep its socket visible but do not
    // draw a value editor for a constant that would never be read.
    [Serializable]
    internal sealed class WhimPassInputSlot : DynamicVectorMaterialSlot
    {
        public WhimPassInputSlot() { }
        internal WhimPassInputSlot(int id, string title)
            : base(id, title, "Pass" + id, SlotType.Input, Vector4.zero) { }
        public override VisualElement InstantiateControl() => null;
    }

    [Serializable, Title("Utility", "Pass Switch")]
    internal sealed class WhimShaderPassSwitchNode : AbstractMaterialNode, IGeneratesBodyCode
    {
        internal const int Output = 0, Default = 1;
        // Persist masks independently of the URP pass indices. Never recycle
        // a port ID or change it when another pass joins/leaves an input.
        internal static readonly (int flag, string label)[] Choices =
        {
            (1, "Forward"), (2, "Shadow Caster"), (4, "Depth Only"), (8, "Depth Normals"),
            (16, "Motion Vectors"), (32, "Meta"), (64, "Scene Selection"), (128, "Picking")
        };

        internal static int Flag(string lightMode) => lightMode switch
        {
            "UniversalForward" or "UniversalForwardOnly" => 1,
            "ShadowCaster" => 2,
            "DepthOnly" => 4,
            "DepthNormals" or "DepthNormalsOnly" => 8,
            "MotionVectors" or "XRMotionVectors" => 16,
            "Meta" => 32,
            "SceneSelectionPass" => 64,
            "Picking" => 128,
            _ => 0
        };

        [Serializable]
        internal sealed class Row
        {
            public int id, mask;
            internal string Label => string.Join(", ", Choices.Where(c => (c.flag & mask) != 0).Select(c => c.label));
        }

        [SerializeField] List<Row> rows = new();
        [SerializeField] int nextId = 2;
        [NonSerialized] int generating;
        internal IReadOnlyList<Row> Rows => rows;
        public override bool allowedInSubGraph => false;
        public override bool hasPreview => true;

        public WhimShaderPassSwitchNode()
        {
            name = "Pass Switch";
            synonyms = new[] { "shadow caster", "depth only", "depth normals", "motion vectors", "meta", "pass branch" };
            UpdateNodeAfterDeserialization();
        }

        public override void UpdateNodeAfterDeserialization()
        {
            if (FindSlot<MaterialSlot>(Default) == null)
                AddSlot(new DynamicVectorMaterialSlot(Default, "Default", "DefaultIn", SlotType.Input, Vector4.zero));
            foreach (var row in rows)
                if (FindSlot<MaterialSlot>(row.id) == null) AddSlot(new WhimPassInputSlot(row.id, row.Label));
            if (FindSlot<MaterialSlot>(Output) == null)
                AddSlot(new DynamicVectorMaterialSlot(Output, "Out", "Out", SlotType.Output, Vector4.zero));
        }

        internal Row For(int flag) => rows.Find(row => (row.mask & flag) != 0);

        internal int Selected(int flag)
        {
            var row = For(flag);
            return row != null && FindSlot<MaterialSlot>(row.id)?.isConnected == true ? row.id : Default;
        }

        internal Row AddPass(int flag)
        {
            if (!Choices.Any(c => c.flag == flag) || For(flag) != null) return null;
            var row = new Row { id = nextId++, mask = flag };
            rows.Add(row);
            AddSlot(new WhimPassInputSlot(row.id, row.Label));
            SetSlotOrder(new[] { Default }.Concat(rows.Select(r => r.id)).Append(Output).ToList());
            Changed();
            return row;
        }

        internal void Toggle(Row row, int flag)
        {
            if (!rows.Contains(row) || !Choices.Any(c => c.flag == flag) || row.mask == flag ||
                (For(flag) is Row assigned && assigned != row)) return;
            row.mask ^= flag;
            FindSlot<MaterialSlot>(row.id).displayName = row.Label;
            Changed();
        }

        internal void Remove(Row row)
        {
            if (!rows.Remove(row)) return;
            RemoveSlot(row.id);
            Changed();
        }

        void Changed()
        {
            if (owner == null) return;
            owner.ValidateGraph();
            Dirty(ModificationScope.Topological);
        }

        public override void Concretize()
        {
            base.Concretize();
            if (owner == null) return;
            // Connecting an override must never widen an existing Default path.
            var input = FindInputSlot<DynamicVectorMaterialSlot>(Default);
            if (input == null || !input.isConnected) return;
            var edge = owner.GetEdges(input.slotReference).FirstOrDefault();
            if (edge?.outputSlot.slot is not MaterialSlot upstream) return;
            var type = upstream.concreteValueType;
            if (type is not (ConcreteSlotValueType.Vector1 or ConcreteSlotValueType.Vector2 or
                ConcreteSlotValueType.Vector3 or ConcreteSlotValueType.Vector4)) return;
            foreach (var slot in this.GetSlots<DynamicVectorMaterialSlot>()) slot.SetConcreteType(type);
        }

        public void GenerateNodeCode(ShaderStringBuilder sb, GenerationMode mode)
        {
            var output = FindOutputSlot<MaterialSlot>(Output);
            int port = generating == 0 ? Selected(Flag("UniversalForwardOnly")) : generating;
            sb.AppendLine($"{output.concreteValueType.ToShaderString()} {GetVariableNameForSlot(Output)} = {GetSlotValue(port, mode)};");
        }

        // Unity 17.7 collects all graph properties first. GetActiveBlocks then
        // runs once per pass immediately before traversal of its vertex/fragment
        // stacks. Reuse Switcher's input filtering, scoped to this graph only.
        internal sealed class Generation : IDisposable
        {
            readonly WhimSurfaceSubTarget target;
            readonly List<(WhimShaderPassSwitchNode node, MaterialSlot[] inputs)> switches = new();

            internal Generation(IEnumerable<WhimShaderPassSwitchNode> nodes, WhimSurfaceSubTarget target = null)
            {
                this.target = target;
                foreach (var node in nodes)
                    switches.Add((node, node.GetInputSlots<MaterialSlot>().ToArray()));
                if (target != null) target.passSwitches = this;
                else Select("UniversalForwardOnly");
            }

            internal static Generation Begin(GraphData graph, GenerationMode mode)
            {
                var nodes = graph.GetNodes<WhimShaderPassSwitchNode>().ToArray();
                if (nodes.Length == 0) return null;
                return new Generation(nodes, mode.IsPreview() ? null :
                    graph.activeTargets.OfType<UniversalTarget>().FirstOrDefault()?.activeSubTarget as WhimSurfaceSubTarget);
            }

            internal void Select(string lightMode)
            {
                int flag = Flag(lightMode);
                foreach (var (node, inputs) in switches)
                {
                    Restore(node, inputs);
                    node.generating = node.Selected(flag);
                    foreach (var input in inputs)
                        if (input.id != node.generating) input.SetInternalData(SlotType.Output, input.shaderOutputName);
                }
            }

            static void Restore(WhimShaderPassSwitchNode node, MaterialSlot[] inputs)
            {
                if (node.generating == 0) return;
                foreach (var input in inputs) input.SetInternalData(SlotType.Input, input.shaderOutputName);
                node.generating = 0;
            }

            public void Dispose()
            {
                if (target != null) target.passSwitches = null;
                foreach (var (node, inputs) in switches) Restore(node, inputs);
            }
        }
    }
}
