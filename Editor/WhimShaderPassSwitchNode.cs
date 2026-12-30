using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.Graphing;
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
        internal static readonly (int flag, string label)[] StandardChoices =
        {
            (1, "Forward"), (2, "Shadow Caster"), (4, "Depth Only"), (8, "Depth Normals"),
            (16, "Motion Vectors"), (32, "Meta"), (64, "Scene Selection"), (128, "Picking")
        };

        // Keep the original bit mask on disk. Custom passes have graph-local IDs
        // so a rename, reorder or replacement cannot silently retarget a wire.
        internal readonly struct Choice
        {
            internal readonly int flag;
            internal readonly WhimCustomPass custom;
            Choice(int flag, WhimCustomPass custom) { this.flag = flag; this.custom = custom; }
            internal string Label => custom?.name ?? StandardLabel(flag);
            internal string Key => custom?.id ?? flag.ToString();
            static string StandardLabel(int value) => StandardChoices.First(c => c.flag == value).label;
            public static implicit operator Choice(int flag) => new(flag, null);
            public static implicit operator Choice(WhimCustomPass pass) => new(0, pass);
        }

        internal static IEnumerable<Choice> Choices(GraphData graph)
        {
            foreach (var (flag, _) in StandardChoices) yield return flag;
            if (WhimCustomPass.Target(graph) is { } target)
                foreach (var custom in target.customPasses) yield return custom;
        }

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
            public List<string> customIds = new();
            internal bool Has(Choice key) => key.custom == null ? (mask & key.flag) != 0 : customIds.Contains(key.custom.id);
            internal bool Only(Choice key) => key.custom == null ? mask == key.flag && customIds.Count == 0 :
                mask == 0 && customIds.Count == 1 && Has(key);
            internal void Toggle(Choice key)
            {
                if (key.custom == null) mask ^= key.flag;
                else if (!customIds.Remove(key.custom.id)) customIds.Add(key.custom.id);
            }
            internal string Label(GraphData graph)
            {
                var text = string.Join(", ", Choices(graph).Where(Has).Select(c => c.Label));
                return text.Length == 0 ? "Missing Pass" : text;
            }
        }

        [SerializeField] List<Row> rows = new();
        [SerializeField] int nextId = 2;
        [SerializeField] bool geometry;
        [SerializeField] string previewPass;
        // The empty serialized value follows the window. An explicit Forward
        // ("1") stays pinned even when the window switches to a custom pass.
        internal const string Auto = "auto";
        internal string PreviewPass => string.IsNullOrEmpty(previewPass) ? Auto : previewPass;
        internal int PreviewInput => ResolvePreviewInput(null);
        internal int ResolvePreviewInput(WhimCustomPass automatic)
        {
            if (PreviewPass == Auto) return automatic == null ? Selected(1) : Selected(automatic);
            if (PreviewPass == "1") return Selected(1);
            if (PreviewPass == "default") return Default;
            foreach (var choice in Choices(owner))
                if (choice.Key == PreviewPass) return Selected(choice);
            return Selected(1);
        }
        internal void SetPreviewPass(string key)
        {
            previewPass = key == Auto ? null : key;
            Dirty(ModificationScope.Layout);
        }
        internal bool Geometry => geometry;
        public override bool hasPreview => !geometry;
        internal static WhimShaderPassSwitchNode ForGeometry()
        {
            var result = new WhimShaderPassSwitchNode { geometry = true };
            result.UpdateNodeAfterDeserialization();
            return result;
        }
        [NonSerialized] int generating;
        internal IReadOnlyList<Row> Rows => rows;
        public override bool allowedInSubGraph => false;

        public WhimShaderPassSwitchNode()
        {
            name = "Pass Switch";
            synonyms = new[] { "shadow caster", "depth only", "depth normals", "motion vectors", "meta", "pass branch" };
            UpdateNodeAfterDeserialization();
        }

        public override void UpdateNodeAfterDeserialization()
        {
            if (geometry)
            {
                void Ensure(int id, string title)
                {
                    if (FindSlot<WhimGeometrySlot>(id) == null)
                        AddSlot(new WhimGeometrySlot(id, title, id == Output ? SlotType.Output : SlotType.Input), false, false);
                }
                Ensure(Default, "Default");
                foreach (var row in rows) Ensure(row.id, row.Label(owner));
                Ensure(Output, "Out");
                return;
            }
            if (FindSlot<MaterialSlot>(Default) == null)
                AddSlot(new DynamicVectorMaterialSlot(Default, "Default", "DefaultIn", SlotType.Input, Vector4.zero));
            foreach (var row in rows)
            {
                row.customIds ??= new List<string>();
                if (FindSlot<MaterialSlot>(row.id) == null) AddSlot(new WhimPassInputSlot(row.id, row.Label(owner)));
            }
            if (FindSlot<MaterialSlot>(Output) == null)
                AddSlot(new DynamicVectorMaterialSlot(Output, "Out", "Out", SlotType.Output, Vector4.zero));
        }

        internal Row For(Choice key) => rows.Find(row => row.Has(key));

        internal int Selected(Choice flag)
        {
            var row = For(flag);
            return row != null && FindSlot<MaterialSlot>(row.id)?.isConnected == true ? row.id : Default;
        }

        internal Row AddPass(Choice flag)
        {
            if (flag.custom == null && !StandardChoices.Any(c => c.flag == flag.flag) || For(flag) != null) return null;
            var row = new Row { id = nextId++ };
            if (flag.custom != null && owner != null) flag.custom.followName = false;
            row.Toggle(flag);
            rows.Add(row);
            MaterialSlot input = geometry ? new WhimGeometrySlot(row.id, flag.Label, SlotType.Input)
                : new WhimPassInputSlot(row.id, flag.Label);
            if (input is WhimGeometrySlot program) program.CopyProgram(FindInputSlot<WhimGeometrySlot>(Default));
            input.OverrideObjectId(objectId, "slot-" + row.id);
            AddSlot(input);
            SetSlotOrder(new[] { Default }.Concat(rows.Select(r => r.id)).Append(Output).ToList());
            Changed();
            return row;
        }

        internal void Toggle(Row row, Choice flag)
        {
            if (!rows.Contains(row) || row.Only(flag) ||
                (For(flag) is Row assigned && assigned != row)) return;
            Assign(flag, row.Has(flag) ? Default : row.id);
        }

        internal void Forget(WhimCustomPass pass)
        {
            if (PreviewPass == pass.id) previewPass = null;
            var row = For(pass);
            if (row == null) return;
            if (row.Only(pass)) Remove(row);
            else Toggle(row, pass);
        }

        // A pass belongs to zero or one override. Moving it must not renumber the remaining sockets.
        internal void Assign(Choice pass, int destination)
        {
            var previous = For(pass);
            var target = rows.Find(r => r.id == destination);
            if (destination == (previous?.id ?? Default) || (destination != Default && destination != NewInput && target == null)) return;
            if (previous != null)
            {
                if (previous.Only(pass))
                {
                    if (destination == NewInput) return;
                    rows.Remove(previous);
                    RemoveSlot(previous.id);
                }
                else
                {
                    previous.Toggle(pass);
                    FindSlot<MaterialSlot>(previous.id).displayName = previous.Label(owner);
                }
            }
            if (destination == NewInput)
            {
                AddPass(pass);
                return;
            }
            if (target != null)
            {
                if (pass.custom != null) pass.custom.followName = false;
                target.Toggle(pass);
                FindSlot<MaterialSlot>(target.id).displayName = target.Label(owner);
            }
            Changed();
        }
        internal const int NewInput = -1;

        internal void RefreshLabels()
        {
            foreach (var row in rows)
            {
                var slot = FindSlot<MaterialSlot>(row.id);
                var label = row.Label(owner);
                if (slot.displayName != label) slot.displayName = label;
            }
            Dirty(ModificationScope.Topological);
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

        public override void ValidateNode()
        {
            base.ValidateNode();
            if (geometry && owner != null)
                foreach (var input in this.GetInputSlots<WhimGeometrySlot>()) WhimGeometryProgram.Validate(input);
        }

        public override void Concretize()
        {
            base.Concretize();
            if (owner == null || geometry) return;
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
            if (geometry) return;
            var output = FindOutputSlot<MaterialSlot>(Output);
            int port = generating == 0 ? Selected(Flag("UniversalForwardOnly")) : generating;
            sb.AppendLine($"{output.concreteValueType.ToShaderString()} {GetVariableNameForSlot(Output)} = {GetSlotValue(port, mode)};");
        }

        // Unity 17.7 collects all graph properties first. GetActiveBlocks then
        // runs once per pass immediately before traversal of its vertex/fragment
        // stacks. Reuse Reroute's input filtering, scoped to this graph only.
        internal sealed class Generation : IDisposable
        {
            readonly WhimSurfaceSubTarget target;
            internal readonly WhimPassPreview preview;
            internal readonly GraphData geometryGraph;
            readonly List<(WhimShaderPassSwitchNode node, MaterialSlot[] inputs)> switches = new();

            internal Generation(IEnumerable<WhimShaderPassSwitchNode> nodes, WhimSurfaceSubTarget target = null,
                WhimPassPreview preview = default, GraphData geometryGraph = null, bool nodePreview = false)
            {
                this.target = target;
                this.preview = preview;
                this.geometryGraph = geometryGraph;
                foreach (var node in nodes)
                    switches.Add((node, node.GetInputSlots<MaterialSlot>().ToArray()));
                if (target != null) target.passSwitches = this;
                else Select(1, nodePreview);
            }

            internal static Generation Begin(GraphData graph, GenerationMode mode, WhimPassPreview preview = default, bool final = false)
            {
                var nodes = graph.GetNodes<WhimShaderPassSwitchNode>().ToArray();
                var geometry = (final || !mode.IsPreview()) && graph.GetNodes<WhimGeometryStageNode>().Any() ? graph : null;
                if (nodes.Length == 0 && geometry == null && preview.Id == null && !preview.Inspecting) return null;
                bool perPass = !mode.IsPreview() || final && (preview.Id != null || geometry != null || preview.Inspecting);
                return new Generation(nodes, perPass ? WhimCustomPass.Target(graph) : null, preview, geometry,
                    nodePreview: !final && mode.IsPreview());
            }

            internal void Select(string lightMode)
            {
                Choice flag = Flag(lightMode);
                if (flag.flag == 1 && preview.solo != null) flag = preview.solo;
                if (flag.flag == 0 && target?.customPasses.Find(p => p.lightMode == lightMode) is { } custom)
                    flag = custom;
                Select(flag);
            }

            internal void Select(Choice flag, bool nodePreview = false)
            {
                foreach (var (node, inputs) in switches)
                {
                    Restore(node, inputs);
                    node.generating = nodePreview ? node.ResolvePreviewInput(preview.solo) : node.Selected(flag);
                    foreach (var input in inputs)
                        if (input.id != node.generating) WhimShaderRerouteNode.ParkInput(input);
                }
            }

            static void Restore(WhimShaderPassSwitchNode node, MaterialSlot[] inputs)
            {
                if (node.generating == 0) return;
                foreach (var input in inputs) WhimShaderRerouteNode.RestoreInput(input);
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
