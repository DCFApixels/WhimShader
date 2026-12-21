using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEngine;

namespace DCFApixels.WhimShader
{
    // Editor choice, never a material property, keyword or run-time branch.
    [Title("Utility", "Switcher")]
    internal sealed class WhimShaderSwitcherNode : AbstractMaterialNode
    {
        internal const int Output = 0;
        [SerializeField] int selected = 1;
        [SerializeField] int nextId = 2;
        public override bool hasPreview => false;
        protected override bool CanPropagateFloatLiteral => true;

        public WhimShaderSwitcherNode()
        {
            name = "Switcher";
            synonyms = new[] { "switch", "reroute", "compare", "radio", "selector" };
            UpdateNodeAfterDeserialization();
        }

        public override void UpdateNodeAfterDeserialization()
        {
            if (!this.GetInputSlots<MaterialSlot>().Any()) AddInput(1);
            if (FindOutputSlot<MaterialSlot>(Output) == null)
                AddSlot(new DynamicVectorMaterialSlot(Output, "Out", "Out", SlotType.Output, Vector4.zero, literalMode: true));
        }

        void AddInput(int id) => AddSlot(new DynamicVectorMaterialSlot(id, "In " + id, "In" + id,
            SlotType.Input, Vector4.zero));

        internal List<MaterialSlot> Inputs => this.GetInputSlots<MaterialSlot>().ToList();
        internal int Selected => selected;

        internal void Select(int id)
        {
            if (id == selected || FindInputSlot<MaterialSlot>(id)?.isConnected != true) return;
            selected = id;
            owner.ValidateGraph();
            Dirty(ModificationScope.Graph);
        }

        internal bool CanInsert(MaterialSlot output)
        {
            var input = FindInputSlot<MaterialSlot>(selected);
            if (owner == null || output == null || !output.isOutputSlot || output.owner?.owner != owner ||
                output.owner == this || input == null || !output.IsCompatibleWith(input) ||
                !WhimShaderStages.Compatible(output, input)) return false;
            var downstream = new List<AbstractMaterialNode>();
            NodeUtils.CollectNodesNodeFeedsInto(downstream, this);
            return !downstream.Contains(output.owner);
        }

        internal bool Insert(MaterialSlot output, int index)
        {
            if (!CanInsert(output)) return false;
            var inputs = Inputs;
            bool first = inputs.Count == 1 && !inputs[0].isConnected;
            int id = first ? inputs[0].id : nextId++;
            if (!first)
            {
                AddInput(id);
                var order = inputs.Select(s => s.id).ToList();
                order.Insert(Mathf.Clamp(index, 0, order.Count), id);
                order.Add(Output);
                SetSlotOrder(order);
            }
            if (owner.Connect(output.slotReference, GetSlotReference(id)) == null)
            {
                if (!first) RemoveSlot(id);
                return false;
            }
            if (first) selected = id;
            Dirty(ModificationScope.Topological);
            return true;
        }

        // Reconcile once after the whole wire edit. A replacement disconnects
        // and reconnects the same port within one GraphView operation.
        internal void Compact()
        {
            var inputs = Inputs;
            if (inputs.Count <= 1) { selected = inputs[0].id; return; }
            int pivot = Math.Max(0, inputs.FindIndex(s => s.id == selected));
            int nearest = -1;
            for (int i = 0; i < inputs.Count; i++)
                if (inputs[i].isConnected && (nearest < 0 || Math.Abs(i - pivot) < Math.Abs(nearest - pivot))) nearest = i;
            int previous = selected;
            selected = inputs[nearest < 0 ? pivot : nearest].id;
            foreach (var input in inputs)
                if (input.id != selected && !input.isConnected) RemoveSlot(input.id);
            if (selected != previous)
            {
                owner.ValidateGraph();
                Dirty(ModificationScope.Graph);
            }
        }

        // Concretize each radio input independently. A parked color must not
        // promote a selected scalar to float4, or change its precision.
        public override void UpdatePrecision(List<MaterialSlot> inputSlots)
        {
            for (int i = inputSlots.Count - 1; i >= 0; i--)
            {
                var slot = inputSlots[i];
                if (slot.id == selected) continue;
                if (slot is DynamicVectorMaterialSlot vector &&
                    owner.GetEdges(slot.slotReference).FirstOrDefault()?.outputSlot.slot is MaterialSlot upstream)
                    vector.SetConcreteType(upstream.concreteValueType);
                inputSlots.RemoveAt(i);
            }
            base.UpdatePrecision(inputSlots);
        }

        public override string GetVariableNameForSlot(int slotId)
        {
            if (slotId != Output) return base.GetVariableNameForSlot(slotId);
            return owner != null && FindInputSlot<MaterialSlot>(selected)?.isConnected == true
                ? GetSlotValue(selected, GenerationMode.ForReals) : "0.0";
        }

        internal static Generator Generate(GraphData graph, AbstractMaterialNode root, GenerationMode mode,
            string name, bool humanReadable = false)
        {
            using var scope = new ActiveInputs(graph);
            using var passes = WhimShaderPassSwitchNode.Generation.Begin(graph, mode);
            return new Generator(graph, root, mode, name, humanReadable: humanReadable);
        }

        // Shader Graph 17.7 walks non-virtual GetInputSlots in both Generator
        // and PreviewManager. Limit that synchronous traversal to the selected
        // port without disconnecting edges or sending graph/Undo notifications.
        // Only the input enumeration is filtered. The UI always sees real inputs.
        internal readonly struct ActiveInputs : IDisposable
        {
            readonly List<MaterialSlot> parked;

            internal ActiveInputs(GraphData graph) : this(graph.GetNodes<WhimShaderSwitcherNode>()) { }

            internal ActiveInputs(IEnumerable<WhimShaderSwitcherNode> nodes)
            {
                parked = null;
                foreach (var node in nodes)
                    foreach (var input in node.GetInputSlots<MaterialSlot>())
                        if (input.id != node.selected) (parked ??= new()).Add(input);
                if (parked == null) return;
                foreach (var input in parked) input.SetInternalData(SlotType.Output, input.shaderOutputName);
            }

            public void Dispose()
            {
                if (parked == null) return;
                foreach (var input in parked) input.SetInternalData(SlotType.Input, input.shaderOutputName);
            }
        }
    }
}
