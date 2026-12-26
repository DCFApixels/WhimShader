using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.ProviderSystem;
using UnityEngine;

namespace DCFApixels.WhimShader
{
    // Editor choice, never a material property, keyword or run-time branch.
    [Title("Utility", "Reroute")]
    internal sealed class WhimShaderRerouteNode : RedirectNodeData
    {
        internal const int Output = kOutputSlotID;
        // Shader Graph follows input 0 for property metadata (notably virtual textures)
        // and when reconnecting the consumers of a deleted redirect. Keep it active.
        const int ActiveInput = kInputSlotID;
        [SerializeField] int nextId = 2;
        // Keep native slot names stable for port lookup and compact JSON.
        [Serializable] sealed class InputLabel { public int id; public string text; }
        [SerializeField] List<InputLabel> inputLabels = new();
        public override bool hasPreview => false;

        public WhimShaderRerouteNode()
        {
            name = "Reroute";
            UpdateNodeAfterDeserialization();
        }

        public override void UpdateNodeAfterDeserialization()
        {
            // Slot classes, order and IDs are part of the serialized node.
            if (FindOutputSlot<MaterialSlot>(Output) == null) Configure(null);
        }

        internal static bool Supports(MaterialSlot slot) => slot != null && slot is not WhimGeometrySlot &&
            slot.concreteValueType != ConcreteSlotValueType.PropertyConnectionState &&
            (slot.concreteValueType != ConcreteSlotValueType.External || slot is ExternalMaterialSlot);

        internal static WhimShaderRerouteNode ForPort(MaterialSlot port)
        {
            var node = new WhimShaderRerouteNode();
            node.Configure(port);
            return node;
        }

        static MaterialSlot MakeSlot(MaterialSlot exemplar, int id)
        {
            var direction = id == Output ? SlotType.Output : SlotType.Input;
            var label = id == Output ? "Out" : "In " + id;
            var variable = id == Output ? "Out" : "In" + id;
            if (exemplar is ExternalMaterialSlot external)
                return new ExternalMaterialSlot(id, label, variable, external.TypeName, direction);
            var type = exemplar?.concreteValueType ?? ConcreteSlotValueType.Vector1;
            if (type.GetChannelCount() > 0 || type == ConcreteSlotValueType.Boolean)
                return new DynamicVectorMaterialSlot(id, label, variable, direction, Vector4.zero, literalMode: id == Output);
            var kind = SlotValueHelper.GetMatrixDimension(type) > 0 ? SlotValueType.DynamicMatrix : type.ToSlotValueType();
            return MaterialSlot.CreateMaterialSlot(kind, id, label, variable, direction, Vector4.zero);
        }

        // A standalone Reroute takes its family from the first actual connection.
        // No slot is replaced during hovering, radio selection or row insertion.
        void Configure(MaterialSlot exemplar)
        {
            AddSlot(MakeSlot(exemplar, ActiveInput), false, false);
            AddSlot(MakeSlot(exemplar, Output), false, false);
        }

        internal MaterialSlot In => FindInputSlot<MaterialSlot>(ActiveInput);
        internal MaterialSlot Out => FindOutputSlot<MaterialSlot>(Output);
        bool Unbound => !In.isConnected && !Out.isConnected && !this.GetInputSlots<MaterialSlot>().Any(i => i.isConnected);

        internal static bool CanConnect(MaterialSlot source, MaterialSlot destination)
        {
            if (source?.isOutputSlot != true || destination?.isInputSlot != true || source.owner == destination.owner)
                return false;
            var from = source.owner as WhimShaderRerouteNode;
            var to = destination.owner as WhimShaderRerouteNode;
            if (from == null && to == null)
                return source.IsCompatibleWith(destination) && WhimShaderStages.Compatible(source, destination);
            if (!Supports(source) || !Supports(destination)) return false;
            if (!source.IsCompatibleWith(destination))
            {
                // Empty routes may adopt a new family, but not bypass literal
                // requirements or provider-specific checks on the opposite port.
                if (to?.Unbound == true)
                {
                    if (!source.IsCompatibleWith(MakeSlot(source, ActiveInput))) return false;
                }
                else if (from?.Unbound != true || !destination.IsCompatibleWith(MakeSlot(destination, Output))) return false;
            }
            if (!WhimShaderStages.Compatible(source, destination)) return false;
            if (to != null)
            {
                var downstream = new List<AbstractMaterialNode>();
                NodeUtils.CollectNodesNodeFeedsInto(downstream, to);
                if (downstream.Contains(source.owner)) return false;
            }
            // Verify all selectable sources against every consumer, including
            // chains. A smaller matrix, for example, cannot feed a larger one.
            return CompatibleRoutes(source, destination, new HashSet<(MaterialSlot, MaterialSlot)>());
        }

        static bool CompatibleRoutes(MaterialSlot source, MaterialSlot destination,
            HashSet<(MaterialSlot, MaterialSlot)> visited)
        {
            if (!visited.Add((source, destination))) return true;
            if (source.owner is WhimShaderRerouteNode from)
            {
                bool connected = false;
                foreach (var input in from.GetInputSlots<MaterialSlot>())
                    foreach (var edge in from.owner.GetEdges(input.slotReference))
                    {
                        connected = true;
                        if (!CompatibleRoutes(edge.outputSlot.slot, destination, visited)) return false;
                    }
                if (connected || from.Unbound) return true;
            }
            if (destination.owner is WhimShaderRerouteNode to)
            {
                foreach (var edge in to.owner.GetEdges(to.Out.slotReference))
                    if (!CompatibleRoutes(source, edge.inputSlot.slot, visited)) return false;
                return true;
            }
            return source.IsCompatibleWith(destination) && WhimShaderStages.Compatible(source, destination);
        }

        internal static void BindTypes(ref MaterialSlot source, ref MaterialSlot destination)
        {
            if (source.IsCompatibleWith(destination)) return;
            if (destination.owner is WhimShaderRerouteNode to && to.Unbound)
            {
                to.Configure(source);
                destination = to.In;
            }
            else if (source.owner is WhimShaderRerouteNode from && from.Unbound)
            {
                from.Configure(destination);
                source = from.Out;
            }
        }

        internal List<MaterialSlot> Inputs => this.GetInputSlots<MaterialSlot>().ToList();
        internal int Selected => ActiveInput;

        internal string InputName(int id) => inputLabels.Find(item => item.id == id)?.text ?? "";

        internal void RenameInput(int id, string text)
        {
            text = text?.Trim() ?? "";
            if (FindInputSlot<MaterialSlot>(id) == null || InputName(id) == text) return;
            inputLabels.RemoveAll(item => item.id == id);
            if (text.Length != 0) inputLabels.Add(new InputLabel { id = id, text = text });
            Dirty(ModificationScope.Layout);
        }

        void RemoveInput(int id)
        {
            inputLabels.RemoveAll(item => item.id == id);
            RemoveSlot(id);
        }

        internal void Select(int id)
        {
            if (id == ActiveInput || FindInputSlot<MaterialSlot>(id)?.isConnected != true) return;
            // Swap both bindings and their places to keep the visible wires in their rows.
            var other = GetSlotReference(id);
            var chosen = owner.GetEdges(other).Single().outputSlot;
            var previous = owner.GetEdges(In.slotReference).FirstOrDefault();
            var order = Inputs.Select(i => i.id == ActiveInput ? id : i.id == id ? ActiveInput : i.id).ToList();
            order.Add(Output);
            if (previous == null) owner.RemoveEdge(owner.GetEdges(other).Single());
            else owner.Connect(previous.outputSlot, other);
            owner.Connect(chosen, In.slotReference);
            foreach (var label in inputLabels)
                label.id = label.id == ActiveInput ? id : label.id == id ? ActiveInput : label.id;
            SetSlotOrder(order);
            Dirty(ModificationScope.Topological);
        }

        internal bool CanInsert(MaterialSlot output) =>
            owner != null && output?.owner?.owner == owner && CanConnect(output, In);

        internal bool Insert(MaterialSlot output, int index)
        {
            if (!CanInsert(output)) return false;
            var inputs = Inputs;
            bool first = inputs.Count == 1 && !inputs[0].isConnected;
            int id = first ? inputs[0].id : nextId++;
            if (!first)
            {
                AddSlot(MakeSlot(In, id));
                var order = inputs.Select(s => s.id).ToList();
                order.Insert(Mathf.Clamp(index, 0, order.Count), id);
                order.Add(Output);
                SetSlotOrder(order);
            }
            var destination = FindInputSlot<MaterialSlot>(id);
            BindTypes(ref output, ref destination);
            if (owner.Connect(output.slotReference, GetSlotReference(id)) == null)
            {
                if (!first) RemoveSlot(id);
                return false;
            }
            Dirty(ModificationScope.Topological);
            return true;
        }

        internal void KeepSelected()
        {
            foreach (var slot in Inputs)
                if (slot.id != ActiveInput) RemoveInput(slot.id);
            Dirty(ModificationScope.Topological);
        }

        // Reconcile once after the whole wire edit. A replacement disconnects
        // and reconnects the same port within one GraphView operation.
        internal void Compact()
        {
            var inputs = Inputs;
            if (inputs.Count <= 1) return;
            if (!In.isConnected)
            {
                int pivot = inputs.FindIndex(s => s.id == ActiveInput);
                var nearest = inputs.Select((slot, index) => (slot, distance: Math.Abs(index - pivot)))
                    .Where(row => row.slot.isConnected).OrderBy(row => row.distance).FirstOrDefault();
                if (nearest.slot != null) Select(nearest.slot.id);
            }
            foreach (var input in inputs)
                if (input.id != ActiveInput && !input.isConnected) RemoveInput(input.id);
        }

        // An open end is a deliberate wire placeholder in WhimShader.
        public override void ValidateNode()
        {
            if (In.isConnected) base.ValidateNode();
        }

        // Concretize each radio input independently. A parked color must not
        // promote a selected scalar to float4, or change its precision.
        public override void UpdatePrecision(List<MaterialSlot> inputSlots)
        {
            for (int i = inputSlots.Count - 1; i >= 0; i--)
            {
                var slot = inputSlots[i];
                if (slot.id == ActiveInput) continue;
                if (owner.GetEdges(slot.slotReference).FirstOrDefault()?.outputSlot.slot is MaterialSlot upstream)
                {
                    if (slot is DynamicVectorMaterialSlot vector) vector.SetConcreteType(upstream.concreteValueType);
                    if (slot is DynamicMatrixMaterialSlot matrix) matrix.SetConcreteType(upstream.concreteValueType);
                }
                inputSlots.RemoveAt(i);
            }
            base.UpdatePrecision(inputSlots);
        }

        public override void Concretize()
        {
            base.Concretize();
            // SG converts bool to float for arithmetic. A wire preserves the source type.
            if (Out is DynamicVectorMaterialSlot vector &&
                owner?.GetEdges(In.slotReference).FirstOrDefault()?.outputSlot.slot?.concreteValueType == ConcreteSlotValueType.Boolean)
                vector.SetConcreteType(ConcreteSlotValueType.Boolean);
        }

        protected internal override string GetOutputForSlot(SlotReference fromSocketRef, ConcreteSlotValueType valueType,
            GenerationMode generationMode)
        {
            var edge = owner.GetEdges(In.slotReference).FirstOrDefault();
            if (edge == null)
            {
                if (valueType.GetChannelCount() != 0 || valueType == ConcreteSlotValueType.Boolean ||
                    SlotValueHelper.GetMatrixDimension(valueType) > 0)
                    return $"({valueType.ToShaderString(concretePrecision.ToShaderString())})0";
                return GetSlotValue(ActiveInput, generationMode);
            }
            var source = edge.outputSlot;
            return source.node.GetOutputForSlot(source, valueType, generationMode);
        }

        internal static Generator Generate(GraphData graph, AbstractMaterialNode root, GenerationMode mode,
            string name, bool humanReadable = false, WhimPassPreview preview = default)
        {
            GraphData copy = null;
            try
            {
                if (root == null && (WhimGeometryStack.Block(graph) != null || graph.GetNodes<WhimVertexToFragmentNode>().Any(n =>
                    n.FindInputSlot<MaterialSlot>(WhimVertexToFragmentNode.Input).isConnected &&
                    n.FindOutputSlot<MaterialSlot>(WhimVertexToFragmentNode.Output).isConnected)))
                {
                    graph = copy = WhimShaderApi.Clone(graph);
                    WhimGeometryStack.Lower(graph);
                    WhimVertexToFragmentNode.Lower(graph);
                    if (preview.Id != null)
                        preview = new WhimPassPreview(WhimCustomPass.Target(graph).customPasses, preview.Id, preview.stage);
                }
                using var scope = new ActiveInputs(graph);
                using var passes = WhimShaderPassSwitchNode.Generation.Begin(graph, mode, preview, final: root == null);
                return new Generator(graph, root, mode, name, humanReadable: humanReadable);
            }
            finally
            {
                if (copy != null) UnityEngine.Object.DestroyImmediate(copy.owner);
            }
        }

        // Shader Graph 17.7 walks non-virtual GetInputSlots in both Generator
        // and PreviewManager. Limit that synchronous traversal to the selected
        // port without disconnecting edges or sending graph/Undo notifications.
        // Shader Graph 17.7 tests Input and Output independently. A parked input
        // must match neither: GenerateSurfaceDescriptionRemap reads the first output
        // when the switch itself is the root of a node preview. This sentinel is
        // local to the synchronous traversal and is never a serialized port type.
        internal static void ParkInput(MaterialSlot input) =>
            input.SetInternalData((SlotType)(-1), input.shaderOutputName);

        internal static void RestoreInput(MaterialSlot input) =>
            input.SetInternalData(SlotType.Input, input.shaderOutputName);

        internal readonly struct ActiveInputs : IDisposable
        {
            readonly List<MaterialSlot> parked;

            internal ActiveInputs(GraphData graph) : this(graph.GetNodes<WhimShaderRerouteNode>(), graph.GetNodes<UnityPBRNode>()) { }

            internal ActiveInputs(IEnumerable<WhimShaderRerouteNode> nodes, IEnumerable<UnityPBRNode> materials)
            {
                List<MaterialSlot> unused = null;
                foreach (var node in nodes)
                    foreach (var input in node.GetInputSlots<MaterialSlot>())
                        if (input.id != ActiveInput) (unused ??= new()).Add(input);
                foreach (var node in materials)
                {
                    // The common unconnected case needs no list, slot enumeration or mutations.
                    void Skip(int id)
                    {
                        var input = node.FindInputSlot<MaterialSlot>(id);
                        if (input?.isConnected == true) (unused ??= new()).Add(input);
                    }
                    Skip(node.specularWorkflow ? UnityPBRNode.MetallicSlot : UnityPBRNode.SpecularSlot);
                    if (node.clearCoat) continue;
                    Skip(UnityPBRNode.CoatMaskSlot);
                    Skip(UnityPBRNode.CoatSmoothnessSlot);
                }
                parked = unused;
                if (parked == null) return;
                foreach (var input in parked) ParkInput(input);
            }

            public void Dispose()
            {
                if (parked == null) return;
                foreach (var input in parked) RestoreInput(input);
            }
        }
    }
}
