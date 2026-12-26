using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        const string StageMode = "Shader Stage";
        bool stageColors;

        // Local to WhimShader. Registering an IColorProvider would also alter
        // Unity's own Shader Graph menu in every project using the package.
        internal static Dictionary<AbstractMaterialNode, int> StageUsage(GraphData graph)
        {
            var result = new Dictionary<AbstractMaterialNode, int>();
            foreach (var block in graph.GetNodes<BlockNode>())
            {
                if (!block.isActive || block.isCustomBlock) continue;
                Visit(block, block.descriptor == WhimSurfaceBlocks.Geometry ? 1 :
                    block.descriptor.shaderStage == ShaderStage.Vertex ? 2 : 4);
            }
            return result;

            void Visit(AbstractMaterialNode node, int stage)
            {
                if (node == null) return;
                result.TryGetValue(node, out var mask);
                if ((mask & stage) != 0) return;
                result[node] = mask | stage;
                if (node is CustomInterpolatorNode reader) Visit(reader.e_targetBlockNode, 2);
                if (node is WhimVertexToFragmentNode)
                {
                    stage = 2;
                    result[node] |= stage;
                }
                foreach (var input in node.GetInputSlots<MaterialSlot>())
                    if (input.isConnected) Visit(node.GetInputNodeFromSlot(input.id), stage);
            }
        }

        void RefreshStageColors()
        {
            var usage = stageColors ? StageUsage(Graph) : null;
            foreach (var view in editor.graphView.Query<MaterialNodeView>().ToList())
            {
                if (view.node is BlockNode || view.Q("title") is not { } title) continue;
                var strip = title.Q("whim-stage-strip");
                if (!stageColors) { strip?.RemoveFromHierarchy(); continue; }
                if (strip == null)
                {
                    strip = new VisualElement { name = "whim-stage-strip", pickingMode = PickingMode.Ignore };
                    title.Add(strip);
                }
                usage.TryGetValue(view.node, out int mask);
                if (strip.userData is int previous && previous == mask) continue;
                strip.userData = mask;
                strip.Clear();
                void Part(string label)
                {
                    var part = new VisualElement { pickingMode = PickingMode.Ignore };
                    part.AddToClassList("whim-stage-" + label);
                    strip.Add(part);
                }
                if (mask == 0) Part("Unused");
                if ((mask & 1) != 0) Part("Geometry");
                if ((mask & 2) != 0) Part("Vertex");
                if ((mask & 4) != 0) Part("Fragment");
            }
        }

        // Keep the native stack, its edges, drag handling and block history. The
        // optional source is pinned to the top of the Vertex context.
        bool geometryFolded, vertexFolded, fragmentFolded;

        void BindOutputMenus()
        {
            if (Graph.isSubGraph) return;
            foreach (var stack in editor.graphView.Query<ContextView>().ToList())
            {
                var label = stack.Q<Label>("headerLabel");
                var header = label?.parent;
                if (header == null) continue;
                bool vertex = stack.contextData.shaderStage == ShaderStage.Vertex;
                var blocks = stack.Query<MaterialNodeView>().ToList();
                var source = vertex ? blocks.FirstOrDefault(v => v.node is BlockNode b &&
                    b.descriptor == WhimSurfaceBlocks.Geometry) : null;
                string title = vertex ? "Vertex" : "Fragment";
                label.style.display = DisplayStyle.None;
                header.Q("whim-stack-header")?.RemoveFromHierarchy();
                if (source != null)
                {
                    source.capabilities &= ~Capabilities.Movable;
                    var slot = source.node.FindInputSlot<WhimGeometrySlot>(0);
                    header.Add(StackHeader("Geometry", geometryFolded, () => {
                        geometryFolded = !geometryFolded; BindOutputMenus();
                    }, "⋮", "Geometry settings", _ => ShowGeometrySettings(slot)));
                    source.mainContainer.Q("whim-stack-header")?.RemoveFromHierarchy();
                    source.mainContainer.Add(OutputHeader());
                    source.inputContainer.style.display = geometryFolded ? DisplayStyle.None : DisplayStyle.Flex;
                }
                else header.Add(OutputHeader());
                foreach (var view in blocks)
                    if (view != source)
                        view.style.display = (vertex ? vertexFolded : fragmentFolded) ? DisplayStyle.None : DisplayStyle.Flex;

                VisualElement OutputHeader() => StackHeader(title, vertex ? vertexFolded : fragmentFolded, () =>
                {
                    if (vertex) vertexFolded = !vertexFolded; else fragmentFolded = !fragmentFolded;
                    BindOutputMenus();
                }, "+", "Add " + title + " Output", add => OpenCreateNode(new NodeCreationContext
                {
                    target = stack, screenMousePosition = position.position + add.worldBound.min + Vector2.up * add.worldBound.height
                }));
            }
        }

        static VisualElement StackHeader(string title, bool folded, Action fold, string action, string hint, Action<Button> invoke)
        {
            var row = new VisualElement { name = "whim-stack-header" };
            row.AddToClassList("whim-stack-header");
            row.AddToClassList("whim-stack-" + title);
            var toggle = new Button(fold) { text = folded ? "▸" : "▾", tooltip = folded ? "Expand " + title : "Collapse " + title };
            row.Add(toggle);
            row.Add(new Label(title) { pickingMode = PickingMode.Ignore });
            var add = new Button { text = action, name = action == "+" ? "add-whim-output" : "whim-geometry-settings", tooltip = hint };
            add.clicked += () => invoke(add);
            row.Add(add);
            return row;
        }

        bool DropGeometry(ShaderPort port, Vector2 point)
        {
            if (!Editable || Graph.isSubGraph || port?.slot is not WhimGeometrySlot { isOutputSlot: true } output ||
                output.owner.owner != Graph) return false;
            var hit = rootVisualElement.panel?.Pick(point);
            // During an edge drag GraphView can pick the stack itself or the
            // transient edge. Check the real header bounds in panel space.
            if (hit is ShaderGraphFloatingPanel || hit?.GetFirstAncestorOfType<ShaderGraphFloatingPanel>() != null)
                return false;
            var stack = editor.graphView.GetContext(Graph.vertexContext);
            if (stack == null || !stack.Query<VisualElement>("whim-stack-header").ToList()
                .Any(h => h.worldBound.Contains(point))) return false;
            var top = hit as Node ?? hit?.GetFirstAncestorOfType<Node>();
            if (top != null && top != stack && top.GetFirstAncestorOfType<ContextView>() != stack) return false;
            // Dropping on a header never silently replaces an existing connection.
            if (WhimGeometryStack.Block(Graph)?.FindInputSlot<MaterialSlot>(0)?.isConnected == true) return true;
            EditGraphStructure("Connect Geometry", () =>
            {
                if (geometryFolded) { geometryFolded = false; BindOutputMenus(); }
                Graph.Connect(output.slotReference, WhimGeometryStack.Ensure(Graph).slotReference);
            });
            return true;
        }

        bool GeometryPortMenu(DropdownMenu menu, ShaderPort port, WhimGeometrySlot input)
        {
            if (!input.IsSource) return false;
            PassSwitchMenu(menu, port);
            menu.InsertAction(0, "Geometry Settings", _ => ShowGeometrySettings(input));
            if (input.owner is WhimShaderPassSwitchNode)
                menu.InsertAction(1, "Use Source Mesh", _ =>
                {
                    if (input.owner?.owner != Graph || input.owner.GetInputNodeFromSlot(input.id) is WhimSourceMeshNode) return;
                    EditGraphStructure("Use Source Mesh", () =>
                    {
                        var mesh = new WhimSourceMeshNode { group = input.owner.group };
                        var draw = mesh.drawState;
                        draw.position = new Rect(editor.graphView.contentViewContainer.WorldToLocal(port.worldBound.center) -
                            new Vector2(215, 35), Vector2.zero);
                        mesh.drawState = draw;
                        Graph.AddNode(mesh);
                        Graph.Connect(mesh.GetSlotReference(0), input.slotReference);
                    });
                });
            return true;
        }

        void ShowGeometrySettings(WhimGeometrySlot input)
        {
            if (!Editable || input?.owner?.owner != Graph) return;
            var graph = Graph;
            var menu = new GenericMenu();
            void Options<T>(string path, T current, Action<T> write) where T : struct, Enum
            {
                foreach (T value in Enum.GetValues(typeof(T)))
                    menu.AddItem(new GUIContent(path + "/" + ObjectNames.NicifyVariableName(value.ToString())),
                        current.Equals(value), () =>
                        {
                            if (Graph == graph && !current.Equals(value)) EditGeometry(input, path, () => write(value));
                        });
            }
            if (input.owner.GetInputNodeFromSlot(input.id) is WhimShaderPassSwitchNode)
                menu.AddDisabledItem(new GUIContent("Set topology on each Pass Switch input"));
            else
            {
                Options("Input", input.primitive, v => input.primitive = v);
                Options("Output", input.stream, v => input.stream = v);
                Options("Copies", input.copies, v => input.copies = v);
            }
            if (input.owner is BlockNode block)
            {
                menu.AddSeparator("");
                menu.AddItem(new GUIContent("Remove Geometry"), false, () =>
                {
                    if (graph == Graph && WhimGeometryStack.Block(graph) == block)
                        EditGraphStructure("Remove Geometry", () => graph.RemoveNode(block));
                });
            }
            menu.ShowAsContext();
        }

        void InterpolatorMenu(DropdownMenu menu, AbstractMaterialNode node)
        {
            if (!Editable || Graph.isSubGraph) return;
            if (node is WhimVertexToFragmentNode inline)
                menu.InsertAction(0, "Expose in Vertex", _ => ExposeInterpolator(inline));
            var block = node is CustomInterpolatorNode reader ? reader.e_targetBlockNode : node as BlockNode;
            if (block?.isCustomBlock == true)
                menu.InsertAction(0, "Inline Interpolator", _ => InlineInterpolator(block, node as CustomInterpolatorNode));
        }

        void EditGeometry(WhimGeometrySlot input, string label, Action edit)
        {
            if (!Editable || input?.owner is not { } node || Graph.GetNodeFromId(node.objectId) != node ||
                node.FindInputSlot<WhimGeometrySlot>(input.id) != input || node.GetInputNodeFromSlot(input.id) is WhimShaderPassSwitchNode) return;
            EditGraphStructure("Change Geometry " + label, () =>
            {
                edit();
                node.Dirty(ModificationScope.Graph);
                nodeSettings.StagesDirty = true;
                Graph.ValidateGraph();
            });
        }

        void ExposeInterpolator(WhimVertexToFragmentNode inline)
        {
            if (!Editable || Graph.GetNodeFromId(inline.objectId) != inline) return;
            vertexFolded = false;
            EditGraphStructure("Expose in Vertex", () => inline.Expose());
        }

        void InlineInterpolator(BlockNode block, CustomInterpolatorNode reader)
        {
            if (Editable && Graph.GetNodeFromId(block.objectId) == block)
                EditGraphStructure("Inline Interpolator", () => WhimVertexToFragmentNode.Inline(block, reader));
        }
    }
}
