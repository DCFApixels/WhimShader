using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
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
        SearcherProvider catalogProvider;
        WhimShaderConnectedPortSnapper portSnapper;
        bool Editable => Graph != null && graphObject != null;
        sealed class CatalogChoice
        {
            internal NodeEntry entry;
            internal bool valueFromInput;
            string searchAliases;
            internal string aliases => searchAliases ??= string.Join(" ", entry.node.synonyms ?? Array.Empty<string>());
        }

        VisualElement BuildCatalog()
        {
            catalogProvider?.Dispose();
            catalogProvider = new SearcherProvider();
            catalogProvider.Initialize(this, Graph, editor.graphView);
            nodePalette = new NodePalette(this); nodePalette.RefreshIfNeeded();
            paletteDragPreview = new PaletteDragPreview(this);
            portSnapper = new WhimShaderConnectedPortSnapper(editor.graphView);
            editor.graphView.AddManipulator(portSnapper);
            editor.graphView.RegisterCallback<MouseDownEvent>(OnWireMouseDown, TrickleDown.TrickleDown);
            BindReroute();
            BindInterpolatorGestures();
            BindOutputMenus();
            editor.graphView.RegisterCallback<ContextualMenuPopulateEvent>(ReplacementMenu);
            editor.graphView.nodeCreationRequest = request => OpenCreateNode(request);
            editor.graphView.RegisterCallback<DragUpdatedEvent>(evt =>
            {
                if (!ReadNodePaletteDrag(out _)) return;
                DragAndDrop.visualMode = DragAndDropVisualMode.Copy; evt.StopPropagation();
            });
            editor.graphView.RegisterCallback<DragPerformEvent>(evt =>
            {
                if (!ReadNodePaletteDrag(out var choice)) return;
                Vector2 position = paletteDragPreview.DropPosition(evt.mousePosition);
                paletteDragPreview.Clear();
                DragAndDrop.AcceptDrag();
                CreateNodeChoice(choice, position); evt.StopPropagation();
            });
            return nodePalette;
        }
        internal static IEnumerable<NodeEntry> AvailableOutputs(ContextData context)
        {
            if (context.shaderStage == ShaderStage.Vertex)
            {
                var varying = new BlockNode();
                varying.InitCustomDefault();
                yield return new NodeEntry { node = varying, title = new[] { "Custom Interpolator" }, compatibleSlotId = -1 };
            }
            foreach (var descriptor in WhimSurfaceSubTarget.SupportedBlocks)
            {
                if (descriptor.shaderStage != context.shaderStage ||
                    context.blocks.Any(b => b.value.descriptor == descriptor)) continue;
                BlockNode node = descriptor == WhimSurfaceBlocks.Geometry ? new WhimGeometryBlock() : new BlockNode();
                node.Init(descriptor);
                yield return new NodeEntry { node = node, title = WhimSurfaceSubTarget.BlockPath(descriptor), compatibleSlotId = -1 };
            }
        }

        List<SearchTreeEntry> CreateNodeSearchTree()
        {
            catalogProvider.connectedPort = null; catalogProvider.target = null;
            catalogProvider.GenerateNodeEntries();
            return ToSearchTree(CatalogEntries(catalogProvider, Graph));
        }

        internal static IEnumerable<NodeEntry> CatalogEntries(SearcherProvider provider, GraphData graph)
        {
            if (provider.target is ContextView stack)
            {
                if (WhimFullscreen.Is(graph)) yield break;
                foreach (var entry in AvailableOutputs(stack.contextData)) yield return entry;
                yield break;
            }
            bool fullscreen = WhimFullscreen.Is(graph);
            foreach (var entry in provider.currentNodeEntries)
            {
                if (fullscreen && entry.node is (WhimGeometryNode or WhimShaderPassSwitchNode or CustomInterpolatorNode)) continue;
                if (entry.node.GetType() == typeof(CustomFunctionNode)) continue;
                // A connected search exposes one typed shortcut instead of a duplicate leaf in Utility.
                if (entry.node is WhimShaderRerouteNode && provider.connectedPort != null) continue;
                WhimShaderStages.Prepare(entry.node);
                if (entry.compatibleSlotId >= 0 && entry.node is UnityPBRNode pbr && !pbr.Uses(entry.compatibleSlotId)) continue;
                if (entry.compatibleSlotId >= 0 && provider.connectedPort?.slot is { } connected &&
                    !WhimShaderStages.Compatible(connected, entry.node.FindSlot<MaterialSlot>(entry.compatibleSlotId))) continue;
                yield return entry;
            }

            var connectedSlot = provider.connectedPort?.slot;
            if (!graph.isSubGraph && connectedSlot is WhimGeometrySlot geometry && (geometry.IsSource || geometry.isOutputSlot))
            {
                var route = WhimShaderPassSwitchNode.ForGeometry();
                yield return new NodeEntry { node = route, title = new[] { "Utility", "Pass Switch" },
                    compatibleSlotId = geometry.isInputSlot ? WhimShaderPassSwitchNode.Output : WhimShaderPassSwitchNode.Default };
            }
            foreach (var item in FunctionEntries(new WhimShaderCustomFunctionNode(), new[] { "HLSL", "Custom Function" }))
                yield return item;
            foreach (var entry in WhimShaderFunctionCatalog.Entries)
                foreach (var item in FunctionEntries(entry.template, entry.title))
                    yield return item;

            IEnumerable<NodeEntry> FunctionEntries(WhimShaderCustomFunctionNode function, string[] title)
            {
                if (graph.isSubGraph ? !function.allowedInSubGraph : !function.allowedInMainGraph)
                    yield break;
                if (connectedSlot == null)
                {
                    yield return new NodeEntry { node = function, title = title, compatibleSlotId = -1 };
                    yield break;
                }
                foreach (var slot in function.GetSlots<MaterialSlot>())
                    if (slot.IsCompatibleWith(connectedSlot) && WhimShaderStages.Compatible(slot, connectedSlot))
                        yield return new NodeEntry { node = function, title = title, compatibleSlotId = slot.id, slotName = slot.displayName };
            }
        }

        internal static AbstractMaterialNode CopyCatalogNode(SearcherProvider provider, AbstractMaterialNode template)
        {
            if (template is WhimShaderPassSwitchNode { Geometry: true }) return WhimShaderPassSwitchNode.ForGeometry();
            var copy = provider.CopyNodeForGraph(template);
            if (template is WhimShaderCustomFunctionNode source && !string.IsNullOrEmpty(source.appliedInclude))
            {
                var function = (WhimShaderCustomFunctionNode)copy;
                function.ApplyPrepared(source.draft, source.functionBody);
                function.codeExpanded = source.codeExpanded;
            }
            return copy;
        }

        List<SearchTreeEntry> ToSearchTree(IEnumerable<NodeEntry> sourceEntries)
        {
            var leaves = sourceEntries.Where(e => !Graph.activeTargets.Any() ||
                Graph.activeTargets.Any(t => t.IsNodeAllowedByTarget(e.node.GetType())))
                .Select(e => (entry: e, path: CatalogPath(e))).OrderBy(e => RootOrder(e.path[0]))
                .ThenBy(e => string.Join("/", e.path), StringComparer.OrdinalIgnoreCase).ToArray();
            var result = new List<SearchTreeEntry> { new SearchTreeGroupEntry(new GUIContent("Create Node"), 0) };
            var previous = Array.Empty<string>();
            foreach (var leaf in leaves)
            {
                int common = 0;
                while (common < previous.Length && common < leaf.path.Length - 1 && previous[common] == leaf.path[common]) common++;
                for (int i = common; i < leaf.path.Length - 1; i++)
                    result.Add(new SearchTreeGroupEntry(new GUIContent(leaf.path[i]), i + 1));
                result.Add(new SearchTreeEntry(new GUIContent(leaf.path[^1])) {
                    level = leaf.path.Length, userData = new CatalogChoice { entry = leaf.entry } });
                previous = leaf.path.Take(leaf.path.Length - 1).ToArray();
            }
            return result;
        }

        internal static string[] CatalogPath(NodeEntry entry)
        {
            var path = entry.title.ToArray();
            if (entry.node is PropertyNode property) path = new[] { "Parameters", property.property.displayName };
            else if (entry.node is CustomInterpolatorNode reader) path = new[] { "Interpolators", reader.customBlockNodeName };
            else if (entry.node is SubGraphNode && path[0] != "Sub Graphs") path = new[] { "Sub Graphs" }.Concat(path).ToArray();
            if (entry.compatibleSlotId >= 0 && entry.node.FindSlot<MaterialSlot>(entry.compatibleSlotId) is { } slot)
                path[^1] += " : " + slot.displayName;
            return path;
        }

        static float RootOrder(string root)
        {
            Color.RGBToHSV(ShaderGraphCatalogIcon.CategoryColor(root), out float hue, out float saturation, out _);
            return root switch { "Parameters" => -3, "Interpolators" => -2.5f, "Input" or "Sampling" => -2, "UV" => -1.5f,
                "Procedural" => -1, "Sub Graphs" => 2, "HLSL" => 3, _ => saturation == 0 ? 1 : hue };
        }

        static ShaderGraphCatalogIcon.Appearance CatalogAppearance(SearchTreeEntry entry, string path)
        {
            if (entry is SearchTreeGroupEntry) return ShaderGraphCatalogIcon.ForCategory(path);
            var choice = entry.userData as CatalogChoice;
            var title = choice?.entry.title;
            string name = title?.LastOrDefault() ?? entry.content.text;
            // Shader Graph appends a version leaf when deprecated versions are enabled.
            if (title is { Length: > 1 } && name.Length > 1 && name[0] == 'v' && int.TryParse(name.Substring(1), out _))
                name = title[^2];
            string kind = name.Replace(" ", "");
            kind = kind switch { "Float" => "Value",
                "DDXY" => "FWidth", "Logarithm" => "Log", "SimpleNoise" => "ValueNoise", "GradientNoise" => "PerlinNoise",
                "Voronoi" => "CellularNoise",
                "SampleTexture2D" => "SampleTexture", "SampleCurveLUT" => "SampleCurve",
                "Branch" => "Select", "Comparison" => "Compare", "Modulo" => "Modulo", _ => kind };
            if (choice?.entry.node is PropertyNode property) kind = property.property switch
            {
                WhimGradientShaderProperty => "SampleGradient",
                WhimCurveShaderProperty => "SampleCurve",
                { propertyType: PropertyType.Float or PropertyType.Vector2 or PropertyType.Vector3 or PropertyType.Vector4 } => "Value",
                { propertyType: PropertyType.Color } => "Color",
                { propertyType: PropertyType.Boolean } => "Boolean",
                { propertyType: PropertyType.SamplerState } => "SamplerState",
                { propertyType: PropertyType.Matrix2 or PropertyType.Matrix3 or PropertyType.Matrix4 } => "MatrixConstruction",
                { propertyType: PropertyType.Texture2D or PropertyType.Texture2DArray or PropertyType.Texture3D or
                    PropertyType.Cubemap or PropertyType.VirtualTexture } => "SampleTexture",
                { propertyType: PropertyType.Gradient } => "SampleGradient",
                _ => "Parameter"
            };
            // Asset, parameter and function names are user-defined and may also
            // match a built-in node title. Choose artwork from the entry type.
            kind = choice?.entry.node switch
            {
                SubGraphNode => "SubGraph",
                CustomFunctionNode => "CustomFunction",
                CustomInterpolatorNode => "CustomInterpolator",
                ColorNode => "ColorWheel",
                SampleGradient => "SampleGradientAtT",
                DropdownNode => "Dropdown",
                WhimShaderRerouteNode => "Switcher",
                WhimShaderPassSwitchNode => "Switch",
                KeywordNode => "Keyword",
                BlockNode block when block.isCustomBlock => "CustomInterpolator",
                BlockNode block => block.descriptor.name == "Tangent" ? "TangentVector" : block.descriptor.name,
                _ => kind
            };
            return ShaderGraphCatalogIcon.ForNode(path, kind);
        }

        internal string CatalogThumbnailReport()
        {
            var lines = new List<string>();
            int total = 0, covered = 0, reused = 0;
            foreach (var entry in CreateNodeSearchTree())
            {
                if (entry is SearchTreeGroupEntry) continue;
                var choice = (CatalogChoice)entry.userData;
                string path = string.Join("/", CatalogPath(choice.entry));
                string kind = CatalogAppearance(entry, path).kind;
                string resolved = ShaderGraphCatalogThumbnails.ResolveKind(kind);
                bool available = ShaderGraphCatalogThumbnails.TryGet(kind, out _, out _);
                total++; if (available) covered++;
                if (available && resolved != kind) reused++;
                lines.Add($"{(available ? "thumbnail" : "icon")}\t{path}\t{resolved}");
            }
            lines.Insert(0, $"{covered}/{total} entries with thumbnails; {reused} use shared atlas aliases.");
            return string.Join("\n", lines);
        }

        bool CreateNodeChoice(object choice, Vector2 position, ContextView context = null, ShaderPort connectedPort = null)
        {
            if (!Editable || choice is not CatalogChoice candidate) return false;
            AbstractMaterialNode node;
            if (candidate.entry.node is WhimShaderRerouteNode && connectedPort?.slot is { } port)
            {
                if (!WhimShaderRerouteNode.Supports(port) || port.owner?.owner != Graph) return false;
                node = WhimShaderRerouteNode.ForPort(port);
                position -= new Vector2(24, 12);
            }
            else if (candidate.valueFromInput)
            {
                if (!CurrentInput(connectedPort)) return false;
                node = InputProperty(connectedPort.slot)?.ToConcreteNode();
                var output = node?.FindOutputSlot<MaterialSlot>(candidate.entry.compatibleSlotId);
                if (node?.GetType() != candidate.entry.node.GetType() || output == null || !output.IsCompatibleWith(connectedPort.slot))
                {
                    node?.Dispose();
                    return false;
                }
            }
            else node = CopyCatalogNode(catalogProvider, candidate.entry.node);
            WhimShaderStages.Prepare(node);
            if (connectedPort?.slot is { } connected && candidate.entry.compatibleSlotId >= 0)
            {
                var portSlot = node.FindSlot<MaterialSlot>(candidate.entry.compatibleSlotId);
                if (!WhimShaderStages.Compatible(connected, portSlot)) return false;
                if (connected.owner is WhimShaderRerouteNode && node is not WhimShaderRerouteNode &&
                    !WhimShaderRerouteNode.CanConnect(connected.isOutputSlot ? connected : portSlot,
                        connected.isOutputSlot ? portSlot : connected)) return false;
            }
            graphObject.RegisterCompleteObjectUndo("Create " + candidate.entry.node.name);
            if (node is BlockNode block)
            {
                if (context == null) return false;
                if (block.descriptor == WhimSurfaceBlocks.Geometry) geometryFolded = false;
                else if (context.contextData.shaderStage == ShaderStage.Vertex) vertexFolded = false;
                else fragmentFolded = false;
                if (block.isCustomBlock)
                    block.customName = GraphUtil.SanitizeName(context.contextData.blocks.Select(b => b.value.descriptor.displayName), "{0}_{1}", block.descriptor.displayName);
                else if (context.contextData.blocks.Any(b => b.value.name == block.name)) return true;
                WhimSurfaceSubTarget.PrepareBlock(Graph, block.descriptor);
                block.owner = Graph;
                WhimGeometryStack.AddBlock(Graph, block, context.contextData);
                nextUpdate = 0;
                if (block.descriptor == WhimSurfaceSubTarget.Motion) RefreshSettingsPanel();
                return true;
            }
            if (node is WhimShaderRerouteNode route) pendingReroute = route;
            var draw = node.drawState; draw.position = new Rect(position, Vector2.zero); node.drawState = draw;
            Graph.AddNode(node);
            if (connectedPort?.slot != null && candidate.entry.compatibleSlotId >= 0)
            {
                var source = connectedPort.slot.slotReference;
                var created = node.GetSlotReference(candidate.entry.compatibleSlotId);
                Graph.Connect(connectedPort.slot.isOutputSlot ? source : created, connectedPort.slot.isOutputSlot ? created : source);
            }
            Graph.ValidateGraph(); nextUpdate = 0;
            return true;
        }

        void OpenCreateNode(NodeCreationContext request, ShaderPort connectedPort = null)
        {
            if (!Editable) return;
            if (request.target == null && connectedPort == null && !Graph.isSubGraph)
            {
                var hit = rootVisualElement.panel?.Pick(request.screenMousePosition - position.position);
                request.target = hit as ContextView ?? hit?.GetFirstAncestorOfType<ContextView>();
            }
            var root = PrepareCreateNode(request, connectedPort);
            ShowCreateNode(request, connectedPort, root);
        }

        WhimShaderSearchDropdown.Item PrepareCreateNode(NodeCreationContext request, ShaderPort connectedPort)
        {
            catalogProvider.connectedPort = connectedPort; catalogProvider.target = request.target;
            // Share the palette's templates only for the same unconstrained context.
            // CopyNodeForGraph creates a fresh instance, including dynamic property bindings.
            List<SearchTreeEntry> tree;
            bool reusable = connectedPort == null && request.target == null && !Graph.addedInputs.Any() && !Graph.removedInputs.Any();
            if (reusable)
            {
                tree = nodePalette.Entries();
                if (nodePalette.menu != null) return nodePalette.menu;
            }
            else
            {
                if (request.target is not ContextView) catalogProvider.GenerateNodeEntries();
                tree = ToSearchTree(CatalogEntries(catalogProvider, Graph));
            }
            if (CurrentInput(connectedPort)) AddInputValueChoice(tree, connectedPort.slot);
            if (connectedPort?.slot is { } source && WhimShaderRerouteNode.Supports(source))
            {
                var route = WhimShaderRerouteNode.ForPort(source);
                var other = source.isOutputSlot ? route.In : route.Out;
                if (other.IsCompatibleWith(source) && WhimShaderStages.Compatible(source, other))
                    tree.Insert(1, new SearchTreeEntry(new GUIContent("Reroute")) {
                        level = 1, userData = new CatalogChoice { entry = new NodeEntry {
                            title = new[] { "Utility", "Reroute" }, node = route, compatibleSlotId = other.id
                        }}
                    });
            }
            var root = BuildCatalogMenu(tree, null, out _);
            // Only share item definitions. Navigation, search and drop state are per popup.
            if (reusable) nodePalette.menu = root;
            return root;
        }

        // WhimTex ConnectedSearchTree: use the input's type. Restrict the shortcut to
        // native choices that already passed the target, port and stage filters.
        static void AddInputValueChoice(List<SearchTreeEntry> tree, MaterialSlot slot)
        {
            if (slot is Texture2DInputMaterialSlot { texture: null }) return;
            var value = InputProperty(slot)?.ToConcreteNode();
            if (value == null) return;
            try
            {
                for (int i = 1; i < tree.Count; i++)
                {
                    if (tree[i].userData is not CatalogChoice choice || choice.entry.node.GetType() != value.GetType()) continue;
                    var output = value.FindOutputSlot<MaterialSlot>(choice.entry.compatibleSlotId);
                    if (output == null || !output.IsCompatibleWith(slot)) continue;
                    tree.Insert(1, new SearchTreeEntry(new GUIContent($"Value ({choice.entry.title.Last()})")) {
                        level = 1, userData = new CatalogChoice { entry = choice.entry, valueFromInput = true }
                    });
                    return;
                }
            }
            finally { value.Dispose(); }
        }

        static WhimShaderSearchDropdown.Item BuildCatalogMenu(List<SearchTreeEntry> tree,
            AbstractMaterialNode previous, out string[] initialPath)
        {
            initialPath = null;
            var root = new WhimShaderSearchDropdown.Item(previous == null ? "Create Node" : "Replace Node", true);
            var parents = new List<WhimShaderSearchDropdown.Item> { root };
            foreach (var entry in tree.Skip(1))
            {
                while (parents.Count > entry.level) parents.RemoveAt(parents.Count - 1);
                string path = string.Join("/", parents.Skip(1).Select(p => p.text).Append(entry.content.text));
                var appearance = CatalogAppearance(entry, path);
                var item = new WhimShaderSearchDropdown.Item(entry.content.text, entry is SearchTreeGroupEntry, entry) {
                    makeIcon = () => { var preview = new ShaderGraphCatalogPreview(); preview.Bind(appearance); return preview; },
                    accentColor = appearance.color, searchAlias = (entry.userData as CatalogChoice)?.aliases,
                    highlighted = entry.userData is CatalogChoice { valueFromInput: true } ||
                        entry.level == 1 && entry.userData is CatalogChoice { entry: { node: WhimShaderRerouteNode } }
                };
                if (previous != null && entry.userData is CatalogChoice candidate && MatchesReplacement(previous, candidate.entry.node))
                {
                    item.highlighted = true;
                    initialPath = parents.Skip(1).Select(parent => parent.text).ToArray();
                }
                parents[^1].children.Add(item); if (item.group) parents.Add(item);
            }
            return root;
        }

        WhimShaderSearchDropdown ShowCreateNode(NodeCreationContext request, ShaderPort connectedPort,
            WhimShaderSearchDropdown.Item root, AbstractMaterialNode previous = null, string[] initialPath = null)
        {
            var graph = Graph;
            Vector2 panelPosition = request.screenMousePosition - position.position;
            Vector2 nodePosition = editor.graphView.contentViewContainer.WorldToLocal(panelPosition);
            return WhimShaderSearchDropdown.Show(request.screenMousePosition, root, item => {
                var entry = (SearchTreeEntry)item.data;
                if (entry.userData is not CatalogChoice choice) return false;
                if (previous != null) return ReplaceNode(previous, choice);
                return CreateNodeChoice(choice, nodePosition, request.target as ContextView, connectedPort);
            }, initialPath: initialPath, owner: this, valid: () => editor != null && ReferenceEquals(Graph, graph) &&
                (previous == null || ReferenceEquals(graph.GetNodeFromId(previous.objectId), previous)) &&
                (connectedPort == null || connectedPort.slot?.owner?.owner == graph),
                makeOptions: ShaderGraphCatalogThumbnails.CreateSelector,
                rowHeight: item => ShaderGraphCatalogThumbnails.Height(CatalogAppearance((SearchTreeEntry)item.data, item.text).kind, 20));
        }

        internal bool ConnectPorts(MaterialSlot a, MaterialSlot b)
        {
            if (Graph == null || a?.owner?.owner != Graph || b?.owner?.owner != Graph ||
                a.isInputSlot == b.isInputSlot) return false;
            var output = a.isOutputSlot ? a : b;
            var input = a.isInputSlot ? a : b;
            if (!WhimShaderRerouteNode.CanConnect(output, input)) return false;
            bool connected = false;
            void Connect()
            {
                WhimShaderRerouteNode.BindTypes(ref output, ref input);
                connected = Graph.Connect(output.slotReference, input.slotReference) != null;
            }
            if (input.owner is WhimShaderRerouteNode || output.owner is WhimShaderRerouteNode)
                EditGraphStructure("Connect Reroute", Connect);
            else EditTopology("Connect Edge", Connect);
            return connected;
        }

        sealed class CatalogEdgeListener : IEdgeConnectorListener
        {
            readonly WhimShaderWindow window;
            internal CatalogEdgeListener(WhimShaderWindow window) { this.window = window; }
            public void OnDropOutsidePort(UnityEditor.Experimental.GraphView.Edge edge, Vector2 position)
            {
                var dragged = edge.output?.edgeConnector?.edgeDragHelper.draggedPort ?? edge.input?.edgeConnector?.edgeDragHelper.draggedPort;
                var source = dragged as ShaderPort ?? edge.output as ShaderPort ?? window.rerouteDrag;
                if (source?.direction == Direction.Output && window.DropReroute(source, position)) return;
                if (window.DropGeometry(source, position)) return;
                if (dragged is not ShaderPort port || port.slot == null || window.editor == null) return;
                // SG 17.7 can classify a valid second use of a shared branch as an
                // outside drop because its port highlighter intersects both directions.
                var hit = window.rootVisualElement.panel?.Pick(position);
                var target = hit as ShaderPort ?? hit?.GetFirstAncestorOfType<ShaderPort>();
                if (target != null && target != port && target.enabledInHierarchy)
                {
                    if (window.ConnectPorts(port.slot, target.slot) ||
                        target.slot.owner is WhimShaderRerouteNode || port.slot.owner is WhimShaderRerouteNode) return;
                }
                window.OpenCreateNode(new NodeCreationContext { screenMousePosition = position + window.position.position }, port);
            }
            public void OnDrop(GraphView view, UnityEditor.Experimental.GraphView.Edge edge)
            {
                if (edge.output is ShaderPort output &&
                    window.DropReroute(output, edge.candidatePosition)) return;
                window.ConnectPorts(edge.output.GetSlot(), edge.input.GetSlot());
            }
        }
    }
}
