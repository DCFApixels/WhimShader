using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Serialization;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        public static Task<object> CheckPassBranches(string monitor) =>
            CheckGraphView(monitor, "Pass Branches", host => host.ValidatePassBranches());

        async Task<object> ValidatePassBranches()
        {
            const string toggle = "Highlight Pass Branches";
            const string inactive = WhimShaderPreviewService.InactivePass;
            const string active = WhimShaderPreviewService.ActivePass;
            int checks = 0;
            void Check(bool valid, string label)
            {
                validationGuard.Check();
                if (!valid) throw new InvalidOperationException($"Pass branch check {checks + 1}: {label}");
                checks++;
            }
            async Task Layout()
            {
                SyncEdit();
                Repaint();
                await Task.Delay(160);
                validationGuard.Check();
            }

            // Only the isolated window owns this copy. Never route a catalog drag
            // through global DragAndDrop, the user's graph or an imported asset.
            string path = "Assets/Lumen Bloom.whimshader";
            if (!File.Exists(path)) path = PackagePath + "/Documentation~/Examples/Lumen Bloom.whimshader";
            if (!File.Exists(path)) path = "WhimShader~/Documentation~/Examples/Lumen Bloom.whimshader";
            string original = File.ReadAllText(path);
            var graph = WhimShaderApi.Clone(null, original);
            Undo.ClearUndo(graphObject);
            DestroyImmediate(graphObject);
            graphObject = graph.owner;
            CreateGUI();
            await Layout();
            var canvas = editor.graphView;
            var menu = PreviewPassMenu();
            var rim = WhimCustomPass.Target(graph).customPasses.Single(p => p.lightMode == "WhimGoldRim");
            var route = (WhimShaderPassSwitchNode)graph.GetNodes<BlockNode>().Single(n =>
                n.descriptor == WhimSurfaceBlocks.Color).GetInputNodeFromSlot(0);
            int rimId = route.Selected(rim);
            var color = route.GetInputNodeFromSlot(route.Selected(1));
            var gold = route.GetInputNodeFromSlot(rimId);
            var shared = graph.GetNodes<CustomInterpolatorNode>().Single();
            var geometry = graph.GetNodes<WhimAddRibbonNode>().Single();
            var before = MultiJson.Serialize(graph);
            VisualElement View(AbstractMaterialNode model) => canvas.GetNodeByGuid(model.objectId);
            VisualElement Wire(SlotReference slot) => canvas.edges.ToList().Single(v =>
                v.userData is IEdge e && e.inputSlot.Equals(slot));
            bool Muted(VisualElement view) => view.ClassListContains(inactive);
            void Bright(VisualElement view, string label) =>
                Check(!Muted(view) && view.resolvedStyle.opacity == 1 &&
                    (view.Q("disabledOverlay")?.resolvedStyle.backgroundColor.a ?? 0) == 0, label);
            async Task Click(string label)
            {
                SelectPassItem(menu, label);
                await Layout();
            }
            Check(!layout.hidePassBranches && menu.text == "Forward" && menu.layout.width > 0, "default menu");
            Check(!Muted(View(color)) && Muted(View(gold)) && Muted(Wire(route.GetSlotReference(rimId))),
                "Forward and custom input");
            Check(Mathf.Approximately(View(gold).resolvedStyle.opacity, .36f), "other pass opacity");
            Bright(View(shared), "shared interpolator in Forward");
            Bright(View(geometry), "shared generator in Forward");
            canvas.AddToSelection(canvas.GetNodeByGuid(gold.objectId));
            await Layout();
            Check(View(gold).resolvedStyle.opacity == 1, "selection restores opacity");
            canvas.ClearSelection();
            await Click(rim.name);
            Check(menu.text == rim.name && Muted(View(color)) && !Muted(View(gold)), "Gold Rim");
            Bright(View(shared), "shared interpolator in Gold Rim");
            await Click(toggle);
            Check(layout.hidePassBranches && menu.text == rim.name && canvas.Q(className: inactive) == null &&
                canvas.Q(className: active) == null, "disable all marks without changing pass");
            await Click("Forward");
            Check(menu.text == "Forward" && canvas.Q(className: inactive) == null, "disabled across pass changes");
            await Click(toggle);
            Check(!layout.hidePassBranches && Muted(View(gold)), "re-enable");
            await Click("Combined");
            Check(!Muted(View(gold)) && !Muted(View(color)) && !Muted(Wire(route.GetSlotReference(rimId))),
                "Combined union");
            await Click("Forward");
            Check(before == MultiJson.Serialize(graph), "display choices left graph unchanged");

            using var ghost = new PaletteDragPreview(this);
            async Task<T> Drop<T>(float offset) where T : AbstractMaterialNode
            {
                var choice = nodePalette.Entries().Select(e => e.userData).OfType<CatalogChoice>()
                    .First(c => c.entry.node is T);
                var existing = graph.GetNodes<T>().ToList();
                var pointer = canvas.worldBound.center + new Vector2(offset, 0);
                ghost.Begin(new NodePaletteDragData { palette = nodePalette, graph = graph, choice = choice }, pointer);
                await Layout();
                Check(ghost.View?.panel != null && ghost.View.layout.width > 0 &&
                    Mathf.Approximately(ghost.View.parent.resolvedStyle.opacity, .85f) &&
                    ghost.View.parent.resolvedStyle.display == DisplayStyle.Flex,
                    typeof(T).Name + " translucent drag overlay");
                Bright(ghost.View, typeof(T).Name + " drag");
                var position = ghost.DropPosition(pointer);
                ghost.Clear();
                Check(CreateNodeChoice(choice, position), "drop " + typeof(T).Name);
                await Layout();
                var created = graph.GetNodes<T>().Single(n => !existing.Contains(n));
                Bright(View(created), "detached " + typeof(T).Name);
                return created;
            }

            var first = await Drop<SineNode>(-115);
            var next = await Drop<AddNode>(115);
            var input = next.GetInputSlots<MaterialSlot>().First().slotReference;
            graph.Connect(first.GetOutputSlots<MaterialSlot>().Single().slotReference, input);
            await Layout();
            Bright(View(first), "unassigned source");
            Bright(View(next), "unassigned consumer");
            Bright(Wire(input), "unassigned wire");
            var link = graph.Connect(next.GetOutputSlots<MaterialSlot>().Single().slotReference, route.GetSlotReference(rimId));
            await Layout();
            Check(link != null && Muted(View(first)) && Muted(View(next)) && Muted(Wire(input)),
                "new branch only in Gold Rim");
            Bright(View(gold), "displaced input is now unassigned");
            await Click(rim.name);
            Bright(View(first), "new branch active");
            Bright(Wire(input), "new wire active");
            await Click("Forward");
            graph.RemoveEdge(link);
            await Layout();
            Bright(View(first), "detached branch source");
            Bright(View(next), "detached branch consumer");
            Bright(Wire(input), "detached branch wire");
            Check(File.ReadAllText(path) == original && previewService.RawRenderCount == 0 &&
                previewService.ShaderBuildCount == 0, "no writes, renders or shader builds");
            return new { passed = true, checks, path, pass = rim.name, drag = "Sine, Add", width = menu.layout.width };
        }
    }
}
