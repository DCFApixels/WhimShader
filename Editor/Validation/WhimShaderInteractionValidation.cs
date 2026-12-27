using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEngine;
using UnityEngine.UIElements;
using Node = UnityEditor.Experimental.GraphView.Node;

namespace DCFApixels.WhimShader
{
    public static partial class WhimShaderPerformance
    {
        public static async Task<object> CheckInteractions()
        {
            using var fixture = new WhimShaderValidationFixture();
            var request = BuildGraph(2);
            request["nodes"]["spare"] = new JObject { ["type"] = "Absolute", ["preview"] = true };
            request["nodes"]["extra"] = new JObject { ["type"] = "Absolute", ["preview"] = true,
                ["in"] = new JObject { ["In"] = "freq0" } };
            var window = fixture.Open(fixture.Create(request));
            var bench = new Bench(window);
            await bench.Sample("open", null, null);
            string original = bench.Pixels(null);
            await window.ValidateInteractions();
            var restored = new Bench(window);
            await restored.Sample("settle", null, null);
            if (restored.Pixels(null) != original) throw new InvalidOperationException("Undo failed to restore original pixels.");
            window.ValidateFinalReplacement();
            var after = new Bench(window);
            await after.Sample("settle", null, null);
            string changed = after.Pixels(null);
            if (changed == original) throw new InvalidOperationException("Replace did not update final pixels.");
            return new { original, changed, replacement = "Multiply -> Add", fanOut = 2,
                undoRedo = true, ghost = true, portAlignment = true };
        }
    }

    public sealed partial class WhimShaderWindow
    {
        // Exercise the actual catalog, retained views and Undo stack on the isolated fixture.
        internal async Task ValidateInteractions()
        {
            void Check(bool ok, string message)
            {
                if (!ok) throw new InvalidOperationException(message);
            }
            AbstractMaterialNode Model(string id) => WhimShaderApi.Resolve(Graph, id);
            CatalogChoice Choice<T>() => nodePalette.Entries().Select(e => e.userData).OfType<CatalogChoice>()
                .First(c => c.entry.node is T);
            var canvas = editor.graphView;
            Vector2 mouse = canvas.worldBound.center;
            var add = Choice<AddNode>();
            var source = Model("freq0");
            Check(!WhimShaderSearchDropdown.IsOpen, "Close the active menu before validation.");
            var popup = ShowReplacementSearch(source, position.center);
            try
            {
                Check(popup != null && popup.CurrentGroup?.children.Any(i => i.highlighted && i.text == "Multiply") == true,
                    "The current node was not highlighted in its category.");
            }
            finally { if (popup != null) popup.Close(); }

            string revision = WhimShaderApi.Revision(Graph);
            int builds = previewService.ShaderBuildCount;
            var data = new NodePaletteDragData { palette = nodePalette, graph = Graph, choice = add };
            Vector2 drop;
            using (var ghost = new PaletteDragPreview(this))
            {
                foreach (var choice in new[] { Choice<PropertyNode>(), Choice<WhimShaderCustomFunctionNode>(), Choice<MultiplyNode>() })
                {
                    data.choice = choice;
                    ghost.Begin(data, mouse);
                    Check(ghost.View?.panel != null && ghost.View.Q<ShaderPort>() != null, "Missing ghost for " + choice.entry.node.name);
                    ghost.Clear();
                }
                data.choice = add;
                ghost.Begin(data, mouse);
                var view = ghost.View;
                Check(view != null && view.Query<ShaderPort>().ToList().Count == 3 &&
                    view.Query<PortInputView>().ToList().Count == 2, "Missing detached Add ports or fields.");
                for (int i = 0; i < 60 && !(view.worldBound.width > 0); i++) await Task.Delay(30);
                mouse += new Vector2(42, 10);
                ghost.Move(mouse);
                await Task.Delay(150);
                drop = ghost.DropPosition(mouse);
                var header = view.titleContainer;
                Check(Vector2.Distance(header.LocalToWorld(header.contentRect.center), mouse) < 1.5f &&
                    Vector2.Distance(canvas.contentViewContainer.LocalToWorld(drop), view.worldBound.position) < 1.5f,
                    $"Detached node did not follow cursor at zoom. Header {header.worldBound}, expected {mouse}, node {view.worldBound}.");
                Check(view.parent.resolvedStyle.opacity is > 0 and < 1 && view.resolvedStyle.opacity == 1 &&
                    view.Q<PortInputView>().Q("slot").resolvedStyle.display == DisplayStyle.None,
                    "The overlay is missing the node styles.");
                Check(view.Query<VisualElement>().ToList().All(v => v.pickingMode == PickingMode.Ignore), "Drag overlay intercepts input.");
                ghost.Clear();
                Check(view.panel == null && WhimShaderApi.Revision(Graph) == revision && builds == previewService.ShaderBuildCount,
                    "Cancel leaked a view, changed the graph or compiled a shader.");
            }

            await ValidatePortAlignment(Model("extra"), source, Model("spare"));
            int count = Graph.GetNodes<AbstractMaterialNode>().Count();
            Undo.IncrementCurrentGroup();
            Check(CreateNodeChoice(Choice<AddNode>(), drop), "Drop rejected.");
            var created = Graph.addedNodes.OfType<AddNode>().Single();
            string createdId = created.objectId;
            Check(created.drawState.position.position == drop, "Wrong drop position.");
            void UndoOne()
            {
                Undo.FlushUndoRecordObjects();
                Undo.IncrementCurrentGroup();
                Undo.PerformUndo();
                AuthoringEnsureReady();
            }
            void RedoOne() { Undo.PerformRedo(); AuthoringEnsureReady(); }
            UndoOne();
            Check(Graph.GetNodeFromId(createdId) == null && Graph.GetNodes<AbstractMaterialNode>().Count() == count, "Drop Undo failed.");
            RedoOne();
            Check(Graph.GetNodeFromId(createdId)?.drawState.position.position == drop, "Drop Redo failed.");
            UndoOne();

            // Multiply stores the four vector components in row zero. Exercise both
            // directions using a real Vector4 input, then restore the scalar fixture.
            Undo.IncrementCurrentGroup();
            graphObject.RegisterCompleteObjectUndo("Set vector fixture");
            var vector = new Vector4(2, 3, 5, 7);
            var multiply = Model("freq0");
            var vectorSlot = multiply.GetInputSlots<DynamicValueMaterialSlot>().Single(s => s.RawDisplayName() == "B");
            var matrix = vectorSlot.value;
            matrix.SetRow(0, vector);
            vectorSlot.value = matrix;
            Graph.Connect(Model("uv").GetOutputSlots<MaterialSlot>().First().slotReference,
                multiply.GetInputSlots<MaterialSlot>().Single(s => s.RawDisplayName() == "A").slotReference);
            Check(ReplaceNode(multiply, Choice<AddNode>()) &&
                Model("freq0").GetInputSlots<DynamicVectorMaterialSlot>().Single(s => s.RawDisplayName() == "B").value == vector &&
                Model("freq0").GetOutputSlots<MaterialSlot>().Single().concreteValueType == ConcreteSlotValueType.Vector4,
                "Vector input width or inline channels lost.");
            Check(ReplaceNode(Model("freq0"), Choice<MultiplyNode>()) &&
                Model("freq0").GetInputSlots<DynamicValueMaterialSlot>().Single(s => s.RawDisplayName() == "B").value.GetRow(0) == vector,
                "Vector components lost in reverse replacement.");
            UndoOne();
            UndoOne();
            UndoOne();

            // A different name must not match by ordinal. Split also has no Out.
            Check(ReplaceNode(Model("freq0"), Choice<SplitNode>()), "Split rejected.");
            Check(!Graph.GetEdges(Model("freq0")).Any(), "Incompatible ports were rewired.");
            UndoOne();
            source = Model("freq0");
            var group = new GroupData("Validation", source.drawState.position.position);
            Graph.CreateGroup(group);
            Graph.SetGroup(source, group);
            var settings = WhimShaderNodePresentationMetadata.Read(source);
            settings.mode = WhimShaderPreviewMode.Height;
            settings.channelMask = 1;
            settings.heightScale = .7f;
            previewService.SetNodeSettings(source, settings);
            var originalPosition = source.drawState.position.position;
            source.SetColor("User Defined", Color.magenta);
            string oldId = source.objectId;
            var unrelated = Model("weight1");
            int edges = Graph.edges.Count();
            void Verify(bool replaced)
            {
                var node = Model("freq0");
                Check(replaced ? node is AddNode : node is MultiplyNode, "Alias did not resolve after replace or Undo.");
                var b = node.GetInputSlots<MaterialSlot>().Single(s => s.RawDisplayName() == "B");
                float value = b is DynamicVectorMaterialSlot v ? v.value.x : ((DynamicValueMaterialSlot)b).value.m00;
                Check(value == 6 && node.group?.objectId == group.objectId &&
                    Vector2.Distance(node.drawState.position.position, originalPosition) < 1f, "Lost inline B, group or position.");
                Color tint = default;
                Check(node.TryGetColor("User Defined", ref tint) && tint == Color.magenta, "User-defined color lost.");
                var preview = WhimShaderNodePresentationMetadata.Read(node);
                Check(preview.mode == settings.mode && preview.channelMask == settings.channelMask &&
                    preview.heightScale == settings.heightScale, "Lost preview settings.");
                var connections = Graph.GetEdges(node).ToArray();
                Check(Graph.edges.Count() == edges && connections.Length == 3 &&
                    connections.Any(e => e.outputSlot.node == Model("noise0") && e.inputSlot.slot.RawDisplayName() == "A") &&
                    connections.Any(e => e.inputSlot.node == Model("wave0")) && connections.Any(e => e.inputSlot.node == Model("extra")),
                    "Failed to preserve incoming and both outgoing wires.");
            }
            Check(ReplaceNode(source, Choice<AddNode>()), "Replacement rejected.");
            Verify(true);
            Check(Model("weight1") == unrelated, "Unrelated branch changed.");
            string newId = Model("freq0").objectId;
            UndoOne();
            Verify(false);
            Check(Model("freq0").objectId == oldId, "Wrong identity after Undo.");
            RedoOne();
            Verify(true);
            Check(Model("freq0").objectId == newId && Graph.GetNodeFromId(oldId) == null, "Wrong identity after Redo.");
            UndoOne();
            Verify(false);
        }

        internal void ValidateFinalReplacement()
        {
            var next = nodePalette.Entries().Select(e => e.userData).OfType<CatalogChoice>().First(c => c.entry.node is AddNode);
            if (!ReplaceNode(WhimShaderApi.Resolve(Graph, "freq0"), next)) throw new InvalidOperationException("Replace failed.");
        }

        async Task ValidatePortAlignment(AbstractMaterialNode connected, AbstractMaterialNode freq, AbstractMaterialNode spare)
        {
            var canvas = editor.graphView;
            var edge = canvas.edges.ToList().First(e => e.userData is IEdge wire &&
                wire.outputSlot.node == freq && wire.inputSlot.node == connected);
            Node first = edge.input.node;
            Node second = canvas.nodes.ToList().First(n => n is IShaderNodeView view && view.node == spare);
            var start = first.GetPosition();
            var other = second.GetPosition();
            Vector2 mouse = first.worldBound.center;
            float scale = canvas.contentViewContainer.worldTransform.m11;
            float Delta() => portSnapper.PortY(edge.output) - portSnapper.PortY(edge.input);
            var original = connected.drawState.position.position;
            try
            {
                canvas.ClearSelection(); canvas.AddToSelection(first); canvas.AddToSelection(second);
                portSnapper.BeginDrag(first, mouse, false);
                // Only one boundary wire. Pick a free Y, since native rectangle
                // alignments depend on actual window size and zoom.
                float gap = new[] { 2.5f, -2.5f, 1f, -1f, 3.8f, -3.8f }.First(px =>
                    !portSnapper.RectAligned(new Rect(start.position + Vector2.up * (Delta() + px / scale), start.size), scale));
                var delta = new Vector2(32, Delta() + gap / scale);
                first.SetPosition(new Rect(start.position + delta, start.size));
                second.SetPosition(new Rect(other.position + delta, other.size));
                portSnapper.Snap(mouse + delta * scale, true);
                if (Mathf.Abs(Delta() * scale + gap) > .1f) throw new InvalidOperationException("Shift override failed.");
                portSnapper.Snap(mouse + delta * scale + Vector2.up, false);
                if (Mathf.Abs(Delta() * scale + gap) > .1f) throw new InvalidOperationException("Native Y override failed.");
                portSnapper.Snap(mouse + delta * scale, false);
                if (Mathf.Abs(Delta() * scale) > .1f ||
                    Mathf.Abs(second.style.top.value.value - first.style.top.value.value - (other.y - start.y)) > .1f)
                    throw new InvalidOperationException($"Port snap failed. Residual {Delta() * scale} px.");
                await Task.Delay(120);
                Undo.IncrementCurrentGroup();
                canvas.graphViewChanged(new GraphViewChange { movedElements = new List<GraphElement> { first, second } });
                Undo.FlushUndoRecordObjects();
                Undo.IncrementCurrentGroup();
                var moved = connected.drawState.position.position;
                if (moved == original) throw new InvalidOperationException("Native move did not commit.");
                Undo.PerformUndo(); AuthoringEnsureReady();
                if (WhimShaderApi.Resolve(Graph, "extra").drawState.position.position != original) throw new InvalidOperationException("Move Undo failed.");
                Undo.PerformRedo(); AuthoringEnsureReady();
                if (WhimShaderApi.Resolve(Graph, "extra").drawState.position.position != moved) throw new InvalidOperationException("Move Redo failed.");
                Undo.PerformUndo(); AuthoringEnsureReady();
            }
            finally
            {
                portSnapper.Clear();
                canvas.ClearSelection();
            }
        }
    }
}
