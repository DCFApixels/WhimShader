using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.ShaderGraph.Internal;
using UnityEngine;
using UnityEngine.UIElements;
using PassSwitch = DCFApixels.WhimShader.WhimShaderPassSwitchNode;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        readonly HashSet<(string node, string field)> collapsedStageSettings = new();

        Foldout StageGroup(AbstractMaterialNode node, string id, string label)
        {
            var key = (node.objectId, id);
            var group = new Foldout { text = label, name = id, value = !collapsedStageSettings.Contains(key) };
            group.contentContainer.style.marginLeft = 0;
            group.RegisterValueChangedCallback(e =>
            {
                if (e.target != group) return;
                if (e.newValue) collapsedStageSettings.Remove(key);
                else collapsedStageSettings.Add(key);
            });
            return group;
        }

        internal Action AddStageSettings(VisualElement sheet, MaterialNodeView view)
        {
            var node = view.node;
            if (node is WhimShaderCustomFunctionNode && view.Q<WhimShaderFunctionEditor>() is { } function)
            {
                var signature = StageGroup(node, "function-signature", "Signature");
                function.BindSignature(signature);
                sheet.Add(signature);
                return null;
            }
            var block = node is CustomInterpolatorNode reader ? reader.e_targetBlockNode : node as BlockNode;
            if (node is not (PassSwitch or WhimVertexToFragmentNode or WhimCommandNode or WhimSourceMeshNode or WhimLightingNode) &&
                block?.isCustomBlock != true && block?.descriptor != WhimSurfaceBlocks.Geometry) return null;

            var section = new VisualElement { name = "whim-stage-settings" };
            section.RegisterCallback<AttachToPanelEvent>(_ => node.RegisterCallback(Modified));
            section.RegisterCallback<DetachFromPanelEvent>(_ => node.UnregisterCallback(Modified));
            sheet.Add(section);
            Rebuild();
            return Rebuild;

            void Modified(AbstractMaterialNode _, ModificationScope scope)
            {
                if (nodeSettings != null && scope is ModificationScope.Graph or ModificationScope.Topological)
                    nodeSettings.StagesDirty = true;
            }

            void Rebuild()
            {
                section.Clear();
                if (!Editable || Graph.GetNodeFromId(node.objectId) != node) return;
                if (node is UnityPBRNode material) PbrSettings(section, material);
                else if (node is SceneLightingNode scene) LightingOutputs(section, scene);
                else if (node is PassSwitch route)
                {
                    PassSettings(section, route);
                    if (route.Geometry) GeometryFields(section, route.GetInputSlots<WhimGeometrySlot>());
                }
                else if (node is WhimVertexToFragmentNode inline) InterpolatorFields(section, view, inline);
                else if (block?.isCustomBlock == true)
                    section.Add(new Button(() => InlineInterpolator(block, node as CustomInterpolatorNode))
                        { text = "Inline Interpolator", name = "inline-interpolator" });
                else if (block != null) GeometryFields(section, block.GetInputSlots<WhimGeometrySlot>());
                else GeometryFields(section, GeometryConsumers(node));
            }
        }

        static void StageRow(VisualElement parent, string label, VisualElement field)
        {
            var row = new PropertyRow(new Label(label) { tooltip = label });
            row.Add(field);
            parent.Add(row);
        }

        static DropdownField StageChoice(VisualElement parent, string id, string label, List<string> choices,
            int selected, Action<int> changed)
        {
            var field = new DropdownField(choices, Math.Max(0, selected)) { name = id };
            field.tooltip = field.value;
            field.RegisterValueChangedCallback(e =>
            {
                field.tooltip = e.newValue;
                if (field.index >= 0) changed(field.index);
            });
            StageRow(parent, label, field);
            return field;
        }

        void PbrSettings(VisualElement section, UnityPBRNode node)
        {
            void Edit(string label, Action change)
            {
                if (!Editable || Graph.GetNodeFromId(node.objectId) != node) return;
                EditGraphStructure("Change PBR " + label, () =>
                {
                    change();
                    node.Dirty(ModificationScope.Topological);
                });
            }
            StageChoice(section, "pbr-workflow", "Workflow", new() { "Metallic", "Specular" },
                node.specularWorkflow ? 1 : 0, i => Edit("Workflow", () => node.specularWorkflow = i == 1));
            var spaces = new[] { CoordinateSpace.Tangent, CoordinateSpace.Object, CoordinateSpace.World };
            StageChoice(section, "pbr-normal-space", "Normal Space", spaces.Select(s => s.ToString()).ToList(),
                Array.IndexOf(spaces, node.normalSpace), i => Edit("Normal Space", () =>
                {
                    node.normalSpace = spaces[i];
                    node.UpdateNormal();
                }));
            ToggleOption("pbr-highlights", "Specular Highlights", node.highlights, value => node.highlights = value);
            ToggleOption("pbr-reflections", "Environment Reflections", node.reflections, value => node.reflections = value);
            ToggleOption("pbr-coat", "Clear Coat", node.clearCoat, value => node.clearCoat = value);
            void ToggleOption(string id, string title, bool current, Action<bool> write)
            {
                var field = new Toggle { name = id, text = title, value = current };
                field.RegisterValueChangedCallback(e => Edit(title, () => write(e.newValue)));
                section.Add(field);
            }
        }

        void LightingOutputs(VisualElement section, SceneLightingNode node)
        {
            var group = StageGroup(node, "lighting-outputs", "Outputs");
            section.Add(group);
            Output(SceneLightingNode.Group.Main, "Main Light");
            Output(SceneLightingNode.Group.Additional, "Additional & Vertex Lights");
            Output(SceneLightingNode.Group.Indirect, "Baked GI");
            Output(SceneLightingNode.Group.ShadowMask, "Shadow Mask");
            Output(SceneLightingNode.Group.AmbientOcclusion, "Ambient Occlusion");
            void Output(SceneLightingNode.Group flag, string title)
            {
                var field = new Toggle { name = "lighting-" + flag, text = title,
                    value = (node.collapsedOutputs & flag) == 0, tooltip = "Connected outputs stay visible." };
                field.RegisterValueChangedCallback(e =>
                {
                    if (!Editable || Graph.GetNodeFromId(node.objectId) != node) return;
                    EditGraphStructure("Show Scene Lighting Outputs", () =>
                    {
                        if (e.newValue) node.collapsedOutputs &= ~flag;
                        else node.collapsedOutputs |= flag;
                        node.Dirty(ModificationScope.Layout);
                        previewService?.RefreshPorts(node);
                    });
                });
                group.Add(field);
            }
        }

        internal void RerouteSettings(VisualElement parent, WhimShaderRerouteNode node)
        {
            bool Current() => Editable && Graph.GetNodeFromId(node.objectId) == node;
            var group = StageGroup(node, "reroute-inputs", "Reroute Inputs");
            parent.Add(group);
            var radios = new GroupBox();
            group.Add(radios);
            var inputs = node.Inputs;
            for (int i = 0; i < inputs.Count; i++)
            {
                var input = inputs[i];
                int id = input.id;
                var row = new VisualElement { style = { flexDirection = FlexDirection.Row } };
                var source = node.GetInputNodeFromSlot(id);
                string label = $"{i + 1} · {source?.name ?? "Disconnected"}";
                var active = new RadioButton { name = "reroute-active-" + id, value = node.Selected == id, tooltip = label };
                active.SetEnabled(source != null && inputs.Count > 1);
                active.RegisterValueChangedCallback(e =>
                {
                    if (e.newValue && Current() && node.Selected != id && input.isConnected)
                        EditGraphStructure("Select Reroute Input", () => node.Select(id));
                });
                var field = new TextField { name = "reroute-name-" + id, isDelayed = true, value = node.InputName(id),
                    tooltip = label, style = { flexGrow = 1 } };
                field.textEdition.placeholder = label;
                field.RegisterValueChangedCallback(e =>
                {
                    if (!Current() || node.InputName(id) == e.newValue.Trim()) return;
                    EditGraphStructure("Rename Reroute Input", () => node.RenameInput(id, e.newValue));
                    previewService?.RefreshPorts(node);
                    field.SetValueWithoutNotify(node.InputName(id));
                });
                row.Add(active);
                row.Add(field);
                radios.Add(row);
            }
        }

        void PassSettings(VisualElement section, PassSwitch node)
        {
            bool Current() => Editable && Graph.GetNodeFromId(node.objectId) == node;
            var choices = PassSwitch.Choices(Graph).ToList();
            string Title(PassSwitch.Choice choice) => choice.custom == null ? choice.Label : "Custom · " + choice.Label;
            if (!node.Geometry)
            {
                var labels = choices.Select(Title).Append("Default").ToList();
                int selected = node.PreviewPass == "default" ? choices.Count : choices.FindIndex(c => c.Key == node.PreviewPass);
                var preview = StageChoice(section, "switch-preview-pass", "Preview Pass", labels, selected, index =>
                {
                    var key = index == choices.Count ? "default" : choices[index].Key;
                    if (!Current() || node.PreviewPass == key) return;
                    EditGraphStructure("Change Preview Pass", () => node.SetPreviewPass(key));
                    previewService?.PreviewPassChanged(node);
                });
                preview.tooltip = "Choose the input for this switch and downstream node previews. The final preview uses its own pass.";
            }
            var ports = node.Rows.Select((row, index) => (row.id, label: $"{index + 1} · {row.Label(Graph)}")).ToList();
            var group = StageGroup(node, "switch-inputs", "Pass Inputs");
            group.tooltip = "Choose an existing input to share it. Moving the last pass away removes its socket and wire.";
            section.Add(group);
            foreach (var choice in choices)
            {
                var row = node.For(choice);
                var labels = new List<string> { "Default" };
                labels.AddRange(ports.Select(p => p.label));
                if (row == null || !row.Only(choice)) labels.Add("New Input");
                int selected = row == null ? 0 : ports.FindIndex(p => p.id == row.id) + 1;
                StageChoice(group, "switch-pass-" + choice.Key, choice.Label, labels, selected, index =>
                {
                    if (!Current() || node.For(choice) != row) return;
                    int destination = index == 0 ? PassSwitch.Default :
                        index > ports.Count ? PassSwitch.NewInput : ports[index - 1].id;
                    EditGraphStructure("Assign Pass Input", () => node.Assign(choice, destination));
                });
            }
            group.Add(PassButton(node, () => { nextUpdate = 0; }, CustomPassAdded));
        }

        void InterpolatorFields(VisualElement section, MaterialNodeView view, WhimVertexToFragmentNode node)
        {
            bool Current() => Editable && Graph.GetNodeFromId(node.objectId) == node;
            var nameField = new TextField { name = "varying-name", value = node.VaryingName, isDelayed = true,
                tooltip = "Optional interpolator name. Leave empty to generate a unique name." };
            nameField.RegisterValueChangedCallback(e =>
            {
                if (!Current() || e.newValue == node.VaryingName) return;
                EditGraphStructure("Name Interpolator", () => node.SetName(e.newValue));
                nameField.SetValueWithoutNotify(node.VaryingName);
            });
            StageRow(section, "Name", nameField);
            StageChoice(section, "varying-type", "Type", new List<string> { "Auto", "Float", "Vector2", "Vector3", "Vector4" },
                node.FixedWidth, width =>
                {
                    if (Current() && node.FixedWidth != width)
                        EditGraphStructure("Change Interpolator Type", () => node.SetWidth(width));
                });
            var interpolation = new EnumField(node.Interpolation) { name = "varying-interpolation" };
            var inline = view.Query<EnumField>().Where(f => f.value is BlockNode.CustomInterpolationType).First();
            inline?.SetValueWithoutNotify(node.Interpolation);
            interpolation.RegisterValueChangedCallback(e =>
            {
                if (!Current() || e.newValue.Equals(node.Interpolation)) return;
                EditGraphStructure("Change Interpolation", () => node.Interpolation = (BlockNode.CustomInterpolationType)e.newValue);
                inline?.SetValueWithoutNotify(node.Interpolation);
            });
            StageRow(section, "Interpolation", interpolation);
            section.Add(new Button(() => ExposeInterpolator(node)) { text = "Expose in Vertex", name = "expose-in-vertex" });
        }

        // A generator can feed several outputs with different topology and copy counts.
        IEnumerable<WhimGeometrySlot> GeometryConsumers(AbstractMaterialNode node)
        {
            var seen = new HashSet<AbstractMaterialNode>();
            var pending = new Stack<AbstractMaterialNode>();
            pending.Push(node);
            while (pending.Count != 0)
            {
                var current = pending.Pop();
                if (!seen.Add(current)) continue;
                foreach (var output in current.GetOutputSlots<WhimGeometrySlot>())
                    foreach (var edge in Graph.GetEdges(output.slotReference))
                        if (edge.inputSlot.slot is WhimGeometrySlot input)
                        {
                            if (input.IsSource) yield return input;
                            else pending.Push(input.owner);
                        }
            }
        }

        void GeometryFields(VisualElement section, IEnumerable<WhimGeometrySlot> inputs)
        {
            var visited = new HashSet<WhimGeometrySlot>();
            foreach (var input in inputs) Show(input);
            if (visited.Count == 0) Message(section, "Connect to Geometry Source to edit stream settings.");

            void Show(WhimGeometrySlot input)
            {
                if (!visited.Add(input)) return;
                var source = input.owner.GetInputNodeFromSlot(input.id);
                if (source is PassSwitch nested)
                {
                    foreach (var port in nested.GetInputSlots<WhimGeometrySlot>()) Show(port);
                    return;
                }
                var group = StageGroup(input.owner, "geometry-settings-" + input.id,
                    input.owner is PassSwitch ? input.RawDisplayName() : "Geometry");
                section.Add(group);
                if (source is WhimSourceMeshNode) { Message(group, "Use Source Mesh"); return; }
                if (source == null && input.owner is PassSwitch && input.id != PassSwitch.Default)
                { Message(group, "Uses Default until connected."); return; }

                void Option<T>(string id, string title, T current, Action<T> write) where T : struct, Enum
                {
                    var field = new EnumField(current) { name = id };
                    field.RegisterValueChangedCallback(e =>
                    {
                        if (!current.Equals(e.newValue)) EditGeometry(input, title, () => write((T)e.newValue));
                    });
                    StageRow(group, title, field);
                }
                Option("geometry-primitive", "Input Primitive", input.primitive, value => input.primitive = value);
                Option("geometry-stream", "Output Stream", input.stream, value => input.stream = value);
                StageChoice(group, "geometry-copies", "Copies", Enum.GetValues(typeof(WhimCopies)).Cast<WhimCopies>()
                    .Select(value => ((int)value).ToString()).ToList(), (int)input.copies - 1,
                    i => EditGeometry(input, "Copies", () => input.copies = (WhimCopies)(i + 1)));
                if (source == null) { Message(group, "Connect a generator to calculate the vertex count."); return; }
                try
                {
                    int count = WhimGeometryProgram.Measure(input);
                    StageRow(group, "Max Vertices", new Label($"{count} / {WhimGeometryProgram.MaxVertices}")
                        { name = "geometry-vertices", tooltip = "Upper bound per input primitive, including all copies." });
                }
                catch (InvalidOperationException error) { Message(group, error.Message); }
            }

            static void Message(VisualElement parent, string text) =>
                parent.Add(new Label(text) { name = "geometry-info", style = { whiteSpace = WhiteSpace.Normal } });
        }
    }
}
