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
        internal static Button PassButton(WhimShaderPassSwitchNode node, Action changed)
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
            if (!Current() || !Numeric(input) || input is IMaterialSlotSupportsLiteralMode { LiteralMode: true } ||
                port.userData is WhimShaderSwitcherView) return false;

            if (input is WhimPassInputSlot && input.owner is WhimShaderPassSwitchNode node)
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
                        if (Current()) EditSwitcher("Change Passes", () => node.Toggle(row, flag));
                    }, _ => status);
                }
                menu.InsertAction(index, "Remove Pass Input", _ =>
                {
                    if (Current()) EditSwitcher("Remove Pass Input", () => node.Remove(row));
                });
                return true;
            }

            if (!CanInsertPassSwitch(input)) return false;
            var anchor = editor.graphView.contentViewContainer.WorldToLocal(port.worldBound.center);
            InsertPassActions(menu, flag =>
            {
                if (!Current() || !CanInsertPassSwitch(input)) return;
                EditSwitcher("Insert Pass Switch", () => InsertPassSwitch(Graph, input, flag, anchor));
            }, Graph);
            return true;
        }

        internal static void InsertPassActions(DropdownMenu menu, Action<WhimShaderPassSwitchNode.Choice> insert, GraphData graph = null)
        {
            int index = 0;
            foreach (var flag in WhimShaderPassSwitchNode.Choices(graph))
                menu.InsertAction(index++, "Insert Pass Switch/" + flag.Label, _ => insert(flag));
        }

        static bool CanInsertPassSwitch(MaterialSlot input) => input.isConnected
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
            var node = new WhimShaderPassSwitchNode();
            if (node.AddPass(flag) == null) return null;
            var binding = old == null ? PassDefault(input) : null;
            var source = old?.outputSlot.slot ?? binding?.GetOutputSlots<MaterialSlot>().FirstOrDefault();
            if (!Numeric(source)) return null;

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
            if (graph.Connect(source.slotReference, node.GetSlotReference(WhimShaderPassSwitchNode.Default)) != null &&
                graph.Connect(node.GetSlotReference(WhimShaderPassSwitchNode.Output), dest) != null)
                return node;

            graph.RemoveNode(node);
            if (binding != null) graph.RemoveNode(binding);
            if (old != null && !input.isConnected) graph.Connect(old.outputSlot, dest);
            return null;
        }
    }
}
