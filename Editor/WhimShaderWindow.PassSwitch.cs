using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.ShaderGraph.Internal;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        const string NewPassMenu = "+ New Custom Pass.../";

        internal static Button PassButton(WhimShaderPassSwitchNode node, Action changed, Action<WhimCustomPass> added)
        {
            return new Button(() =>
            {
                var menu = new GenericMenu();
                bool separator = false;
                foreach (var flag in WhimShaderPassSwitchNode.Choices(node.owner))
                {
                    if (flag.custom != null && !separator) { menu.AddSeparator(""); separator = true; }
                    var item = new GUIContent(flag.Label);
                    if (node.For(flag) != null) menu.AddDisabledItem(item, true);
                    else menu.AddItem(item, false, () =>
                    {
                        var graph = node.owner;
                        if (graph?.owner == null || graph.GetNodeFromId(node.objectId) != node || node.For(flag) != null) return;
                        graph.owner.RegisterCompleteObjectUndo("Add Pass Input");
                        node.AddPass(flag);
                        changed?.Invoke();
                    });
                }
                if (WhimCustomPass.Target(node.owner) is { } target)
                {
                    menu.AddSeparator("");
                    foreach (var option in WhimCustomPass.Presets)
                        menu.AddItem(new GUIContent(NewPassMenu + option.label), false, () =>
                        {
                            var graph = node.owner;
                            if (graph?.owner == null || graph.GetNodeFromId(node.objectId) != node ||
                                WhimCustomPass.Target(graph) != target) return;
                            graph.owner.RegisterCompleteObjectUndo("Add Custom Pass Input");
                            var pass = WhimCustomPass.Add(target.customPasses, preset: option.value);
                            node.AddPass(pass);
                            added(pass);
                        });
                }
                menu.ShowAsContext();
            })
            {
                text = "+ Pass",
                tooltip = "Unconnected passes use Default. Right-click a pass input to group passes or remove it."
            };
        }

        bool PassSwitchMenu(DropdownMenu menu, ShaderPort port)
        {
            var input = port.slot;
            bool Current() => Editable && !Graph.isSubGraph && port.enabledInHierarchy && input.owner != null &&
                ReferenceEquals(Graph.GetNodeFromId(input.owner.objectId), input.owner) &&
                ReferenceEquals(input.owner.FindInputSlot<MaterialSlot>(input.id), input);
            if (!Current() || !(Numeric(input) || input is WhimGeometrySlot { IsSource: true }) || input is IMaterialSlotSupportsLiteralMode { LiteralMode: true } ||
                input.owner is WhimShaderRerouteNode) return false;

            if (input.id != WhimShaderPassSwitchNode.Default && input.owner is WhimShaderPassSwitchNode node)
            {
                var row = node.Rows.FirstOrDefault(r => r.id == input.id);
                if (row == null) return false;
                int index = 0;
                foreach (var flag in WhimShaderPassSwitchNode.Choices(Graph))
                {
                    var assigned = node.For(flag);
                    var status = assigned == row ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal;
                    if (assigned != null && (assigned != row || row.Only(flag))) status |= DropdownMenuAction.Status.Disabled;
                    menu.InsertAction(index++, "Passes/" + flag.Label, _ =>
                    {
                        if (Current()) EditGraphStructure("Change Passes", () => node.Toggle(row, flag));
                    }, _ => status);
                }
                menu.InsertAction(index, "Remove Pass Input", _ =>
                {
                    if (Current()) EditGraphStructure("Remove Pass Input", () => node.Remove(row));
                });
                return true;
            }

            if (WhimFullscreen.Is(Graph) || !CanInsertPassSwitch(input)) return false;
            var anchor = editor.graphView.contentViewContainer.WorldToLocal(port.worldBound.center);
            InsertPassActions(menu, flag =>
            {
                if (!Current() || !CanInsertPassSwitch(input)) return;
                EditGraphStructure("Insert Pass Switch", () => InsertPassSwitch(Graph, input, flag, anchor));
            }, Graph, preset =>
            {
                if (!Current() || !CanInsertPassSwitch(input)) return;
                EditGraphStructure("Insert Custom Pass Switch", () =>
                {
                    var pass = InsertCustomPass(Graph, input, preset, anchor);
                    if (pass != null) CustomPassAdded(pass);
                });
            });
            return true;
        }

        void CustomPassAdded(WhimCustomPass pass)
        {
            settingsPanel?.Q<WhimCustomPassSettings>()?.RevealPass(pass);
            OnCustomPassChanged();
        }

        internal static WhimCustomPass InsertCustomPass(GraphData graph, MaterialSlot input,
            WhimCustomPass.Preset preset, Vector2 anchor)
        {
            var target = WhimCustomPass.Target(graph);
            if (target == null || !CanInsertPassSwitch(input)) return null;
            var pass = WhimCustomPass.Add(target.customPasses, preset: preset);
            if (InsertPassSwitch(graph, input, pass, anchor) != null) return pass;
            target.customPasses.Remove(pass);
            return null;
        }

        internal static void InsertPassActions(DropdownMenu menu, Action<WhimShaderPassSwitchNode.Choice> insert,
            GraphData graph = null, Action<WhimCustomPass.Preset> create = null)
        {
            int index = 0;
            foreach (var flag in WhimShaderPassSwitchNode.Choices(graph))
                menu.InsertAction(index++, "Insert Pass Switch/" + flag.Label, _ => insert(flag));
            if (create != null && WhimCustomPass.Target(graph) != null)
                foreach (var option in WhimCustomPass.Presets)
                    menu.InsertAction(index++, "Insert Pass Switch/" + NewPassMenu + option.label, _ => create(option.value));
        }

        static bool CanInsertPassSwitch(MaterialSlot input) => input is WhimGeometrySlot geometry ? geometry.IsSource : input.isConnected
            ? Numeric(input.owner.owner.GetEdges(input.slotReference).FirstOrDefault()?.outputSlot.slot)
            : input is UVMaterialSlot or PositionMaterialSlot or NormalMaterialSlot or TangentMaterialSlot
                or BitangentMaterialSlot or ViewDirectionMaterialSlot or ScreenPositionMaterialSlot or VertexColorMaterialSlot ||
                InputProperty(input) != null;

        // Make an implicit binding explicit only for a previously unwired input.
        // In particular, the vertex Position block must keep its object-space position.
        static AbstractMaterialNode PassDefault(MaterialSlot input)
        {
            AbstractMaterialNode source = input switch
            {
                PositionMaterialSlot => new PositionNode(),
                NormalMaterialSlot => new NormalVectorNode(),
                TangentMaterialSlot => new TangentVectorNode(),
                BitangentMaterialSlot => new BitangentVectorNode(),
                ViewDirectionMaterialSlot => new ViewDirectionNode(),
                ScreenPositionMaterialSlot screen => new ScreenPositionNode { screenSpaceType = screen.screenSpaceType },
                VertexColorMaterialSlot => new VertexColorNode(),
                UVMaterialSlot uv => new UVNode { uvChannel = uv.channel },
                _ => InputProperty(input)?.ToConcreteNode()
            };
            if (source is GeometryNode geometry && input is SpaceMaterialSlot space)
            {
                var popup = geometry.spacePopup;
                popup.selectedEntry = (int)space.space;
                geometry.spacePopup = popup;
            }
            return source;
        }

        internal static WhimShaderPassSwitchNode InsertPassSwitch(GraphData graph, MaterialSlot input, WhimShaderPassSwitchNode.Choice flag, Vector2 anchor)
        {
            var dest = input.slotReference;
            var old = graph.GetEdges(dest).FirstOrDefault();
            var geometry = input as WhimGeometrySlot;
            var node = geometry != null ? WhimShaderPassSwitchNode.ForGeometry() : new WhimShaderPassSwitchNode();
            if (geometry != null) node.FindInputSlot<WhimGeometrySlot>(WhimShaderPassSwitchNode.Default).CopyProgram(geometry);
            if (node.AddPass(flag) == null) return null;
            var binding = old == null && geometry == null ? PassDefault(input) : null;
            var source = old?.outputSlot.slot ?? binding?.GetOutputSlots<MaterialSlot>().FirstOrDefault();
            if (geometry == null && !Numeric(source)) return null;

            void Place(AbstractMaterialNode item, float offset)
            {
                var draw = item.drawState;
                draw.position = new Rect(anchor - new Vector2(offset, 44), Vector2.zero);
                item.drawState = draw;
                item.group = input.owner.group;
                WhimShaderStages.Prepare(item);
                graph.AddNode(item);
            }

            if (binding != null) Place(binding, 510);
            Place(node, 260);
            if ((source == null || graph.Connect(source.slotReference, node.GetSlotReference(WhimShaderPassSwitchNode.Default)) != null) &&
                graph.Connect(node.GetSlotReference(WhimShaderPassSwitchNode.Output), dest) != null)
            {
                if (flag.custom != null) flag.custom.followName = false;
                return node;
            }

            graph.RemoveNode(node);
            if (binding != null) graph.RemoveNode(binding);
            if (old != null && !input.isConnected) graph.Connect(old.outputSlot, dest);
            return null;
        }
    }
}
