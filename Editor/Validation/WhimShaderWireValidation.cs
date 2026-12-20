using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.ShaderGraph.Internal;
using UnityEditor.ShaderGraph.Serialization;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        public static Task<object> CheckWires(string monitor) =>
            CheckGraphView(monitor, "Wires", host => host.CheckWireView());

        // As in WhimTex's arrangement checks, populate the actual menu without displaying it.
        sealed class WireMenuCapture : ContextualMenuManager
        {
            public override void DisplayMenuIfEventMatches(EventBase evt, IEventHandler target) { }
            protected internal override void DoDisplayMenu(DropdownMenu menu, EventBase triggerEvent) { }
        }

        async Task<object> CheckWireView()
        {
            var checks = new List<string>();
            void Verify(bool condition, string name)
            {
                if (!condition) throw new InvalidOperationException(name + " failed after " + string.Join(", ", checks));
                checks.Add(name);
            }
            async Task Tick()
            {
                validationGuard.Check();
                nextUpdate = 0;
                Update();
                Repaint();
                await Task.Delay(120);
                validationGuard.Check();
            }
            Verify(InputProperty(new UVMaterialSlot()) == null, "implicit UV protected");
            Verify(!WhimShaderParametersPanel.CanConvertToValue(new WhimCurveShaderProperty()), "curve LUT protected");
            var tint = new ColorRGBMaterialSlot(0, "Color", "Color", SlotType.Input, new Color(2, .5f, .25f), ColorMode.HDR);
            Verify(InputProperty(tint) is ColorShaderProperty { colorMode: ColorMode.HDR } color &&
                color.value == new Color(2, .5f, .25f), "HDR color");
            var matrix = Matrix4x4.identity;
            matrix.m01 = -.25f;
            Verify(InputProperty(new Matrix2MaterialSlot(0, "M", "M", SlotType.Input) { value = matrix }) is
                Matrix2ShaderProperty m && m.value.m01 == -.25f, "matrix rows");
            var vector = new DynamicVectorMaterialSlot(0, "V", "V", SlotType.Input, Vector4.zero);
            vector.SetConcreteType(ConcreteSlotValueType.Vector3);
            vector.value = new Vector4(-1, 2, 3, 0);
            Verify(InputProperty(vector) is Vector3ShaderProperty v && v.value == vector.value, "dynamic vector");

            var graph = Graph;
            var add = new AddNode();
            var draw = add.drawState;
            draw.position = new Rect(-600, -270, 0, 0);
            add.drawState = draw;
            graph.AddNode(add);
            add.FindInputSlot<DynamicVectorMaterialSlot>(0).value = Vector4.one * .375f;
            add.FindInputSlot<DynamicVectorMaterialSlot>(1).value = Vector4.one * -.125f;
            graph.ValidateGraph();
            CreateGUI();
            await Tick();
            var canvas = editor.graphView;
            void Command(VisualElement target, string name, Vector2 at)
            {
                var menu = new DropdownMenu();
                using (var trigger = MouseDownEvent.GetPooled(new Event { type = EventType.MouseDown, button = 1, mousePosition = at }))
                using (var evt = ContextualMenuPopulateEvent.GetPooled(trigger, menu, target, new WireMenuCapture()))
                    target.SendEvent(evt);
                var actions = menu.MenuItems().OfType<DropdownMenuAction>().ToList();
                var command = actions.SingleOrDefault(a => a.name == name);
                if (command == null) throw new InvalidOperationException(name + " missing from " + string.Join(", ", actions.Select(a => a.name)));
                Verify(!actions.Any(a => a.name.StartsWith("Add Redirect Node", StringComparison.Ordinal)), name + " menu");
                command.Execute();
            }
            canvas.UpdateViewTransform(new Vector3(1260, 490, 0), Vector3.one);
            await Tick();
            ShaderPort Port(int id) => canvas.GetNodeByGuid(add.objectId).inputContainer.Query<ShaderPort>()
                .ToList().Single(p => p.slot.id == id);
            var port = Port(0);
            var menu = PrepareCreateNode(new NodeCreationContext { screenMousePosition = position.center }, port);
            var first = (SearchTreeEntry)menu.children[0].data;
            Verify(first.userData is CatalogChoice { valueFromInput: true } && first.content.text.StartsWith("Value ("),
                "first connected choice " + first.content.text);
            var drop = new Vector2(-900, -270);
            Verify(CreateNodeChoice(first.userData, drop, connectedPort: port), "create value");
            await Tick();
            var value = add.GetInputNodeFromSlot(0) as Vector1Node;
            Verify(value != null && value.FindInputSlot<Vector1MaterialSlot>(Vector1Node.InputSlotXId).value == .375f &&
                !CreateNodeChoice(first.userData, drop, connectedPort: port), "value retained and stale drop rejected");
            var before = MultiJson.Serialize(graph);
            var input = Port(1);
            Command(input, "Create Parameter", input.Q("connector").worldBound.center);
            await Tick();
            var parameter = (add.GetInputNodeFromSlot(1) as PropertyNode)?.property;
            Verify(parameter is Vector1ShaderProperty p && p.value == -.125f && graph.properties.Contains(parameter),
                "parameter retained");
            var header = parameterPanel.Q<Toggle>(className: "whimshader-parameter-block-header");
            Verify(header != null, "new parameter visible");
            Command(header, "Use in Graph", header.worldBound.center);
            await Tick();
            Verify(graph.GetNodes<PropertyNode>().Count(n => n.property == parameter) == 2, "use same parameter");
            var placed = graph.GetNodes<PropertyNode>().Single(n => n.property == parameter && n != add.GetInputNodeFromSlot(1));
            Verify(Vector2.Distance(placed.drawState.position.position,
                canvas.contentViewContainer.WorldToLocal(canvas.worldBound.center)) <= 1, "use at viewport center");
            var wire = Port(0).connections.Single();
            Verify(wire is WhimShaderEdge && wire.output.connections.Contains(wire), "custom wire attached");
            var point = new Vector2(-720, -253);
            using (var click = MouseDownEvent.GetPooled(new Event { type = EventType.MouseDown,
                button = 0, clickCount = 2, mousePosition = canvas.contentViewContainer.LocalToWorld(point) }))
            {
                click.target = wire;
                wire.SendEvent(click);
            }
            await Tick();
            var redirect = graph.GetNodes<RedirectNodeData>().Single();
            var reroute = canvas.GetNodeByGuid(redirect.objectId);
            Verify(add.GetInputNodeFromSlot(0) == redirect && redirect.GetInputNodeFromSlot(RedirectNodeData.kInputSlotID) == value &&
                canvas.selection.Contains(reroute), "double click and selection");
            Verify(Vector2.Distance(canvas.contentViewContainer.WorldToLocal(reroute.worldBound.center), point) <= 1,
                "centered reroute");
            var after = MultiJson.Serialize(graph);
            var other = new SineNode();
            graph.AddNode(other);
            graph.Connect(redirect.GetSlotReference(RedirectNodeData.kOutputSlotID), other.GetSlotReference(0));
            await Tick();
            canvas.ClearSelection();
            canvas.AddToSelection(reroute);
            canvas.deleteSelection("Delete", GraphView.AskUser.DontAskUser);
            await Tick();
            Verify(add.GetInputNodeFromSlot(0) == value && other.GetInputNodeFromSlot(0) == value &&
                Port(0).connections.Single() is WhimShaderEdge, "delete reconnects both consumers");
            Command(Port(0).connections.Single(), "Add Reroute", canvas.contentViewContainer.LocalToWorld(point));
            await Tick();
            Verify(add.GetInputNodeFromSlot(0) is RedirectNodeData inserted &&
                inserted.GetInputNodeFromSlot(0) == value && other.GetInputNodeFromSlot(0) == value,
                "menu insertion only splits the chosen wire");
            var reference = canvas.GetNodeByGuid(add.GetInputNodeFromSlot(1).objectId);
            canvas.ClearSelection();
            canvas.AddToSelection(reference);
            Command(reference, "Convert to Value", reference.worldBound.center);
            await Tick();
            Verify(add.GetInputNodeFromSlot(1) is Vector1Node constant &&
                constant.FindInputSlot<Vector1MaterialSlot>(Vector1Node.InputSlotXId).value == -.125f &&
                graph.GetNodes<PropertyNode>().Count(n => n.property == parameter) == 1, "freeze one reference");
            var inline = canvas.GetNodeByGuid(add.GetInputNodeFromSlot(1).objectId);
            canvas.ClearSelection();
            canvas.AddToSelection(inline);
            Command(inline, "Convert to Parameter", inline.worldBound.center);
            await Tick();
            Verify(add.GetInputNodeFromSlot(1) is PropertyNode { property: Vector1ShaderProperty newProperty } &&
                newProperty != parameter && newProperty.value == -.125f, "expose inline value");
            // Use SG's history action on a separate owner. Leave global Undo alone.
            var history = WhimShaderURP.CreateGraph();
            try
            {
                void Restore(string json, bool connected)
                {
                    history.ClearChanges();
                    var snapshot = new GraphData();
                    MultiJson.Deserialize(snapshot, json);
                    history.owner.graphDataStore.Dispatch(new HandleUndoRedoAction { newGraphData = snapshot });
                    var target = history.GetNodes<AddNode>().Single();
                    Verify(connected ? target.GetInputNodeFromSlot(0) is RedirectNodeData &&
                        target.GetInputNodeFromSlot(1) is PropertyNode property && property.property is Vector1ShaderProperty f && f.value == -.125f :
                        target.GetInputNodeFromSlot(0) is Vector1Node && target.GetInputNodeFromSlot(1) == null,
                        connected ? "restore connected" : "restore original");
                }
                Restore(after, true);
                Restore(before, false);
                Restore(after, true);
            }
            finally { DestroyImmediate(history.owner); }
            Verify(previewService.RawRenderCount == 0 && previewService.ShaderBuildCount == 0, "no preview rendering");
            return new { passed = true, checks };
        }
    }
}
