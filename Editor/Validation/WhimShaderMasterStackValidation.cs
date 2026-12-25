using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEditor.UIElements;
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
        public static Task<object> CheckMasterStack(string monitor) =>
            CheckGraphView(monitor, "MasterStack", host => host.VerifyMasterStack(monitor));

        async Task<object> VerifyMasterStack(string monitor)
        {
            var checks = new List<string>();
            var passes = new List<string>();
            void Check(bool ok, string label)
            {
                validationGuard.Check();
                if (!ok) throw new InvalidOperationException(label + " after " + string.Join(", ", checks));
                checks.Add(label);
            }
            async Task Layout()
            {
                nextUpdate = 0;
                Update();
                Repaint();
                await Task.Delay(160);
                validationGuard.Check();
            }
            const string pragma = "#pragma geometry WhimGeometryMain";
            string Generate(GraphData graph, string preview = null)
            {
                validationGuard.Check();
                graph.ValidateGraph();
                var errors = graph.messageManager.ErrorStrings(_ => true).ToArray();
                if (errors.Length > 0) throw new Exception(string.Join(", ", errors));
                var mode = preview == null ? GenerationMode.ForReals : GenerationMode.Preview;
                return WhimShaderRerouteNode.Generate(graph, null, mode, "Hidden/WhimShader/StackValidation",
                    preview: new WhimPassPreview(WhimCustomPass.Target(graph).customPasses, preview)).generatedShader;
            }
            void Restore(GraphData graph, string json)
            {
                graph.ClearChanges();
                var snapshot = new GraphData();
                MultiJson.Deserialize(snapshot, json);
                graph.owner.graphDataStore.Dispatch(new HandleUndoRedoAction { newGraphData = snapshot });
                graph.ValidateGraph();
            }
            void Compile(string code)
            {
                Shader shader = null;
                Material material = null;
                var previous = ShaderUtil.allowAsyncCompilation;
                try
                {
                    ShaderUtil.allowAsyncCompilation = false;
                    shader = ShaderUtil.CreateShaderAsset(code, false);
                    shader.hideFlags = HideFlags.HideAndDontSave;
                    material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                    if (material.passCount == 0) throw new Exception("Missing passes");
                    for (int i = 0; i < material.passCount; ++i)
                    {
                        validationGuard.Check();
                        string label = material.GetPassName(i);
                        WhimShaderURPValidation.CompilePass(material, i, label);
                        passes.Add(label);
                    }
                    var messages = ShaderUtil.GetShaderMessages(shader);
                    Check(!messages.Any(m => m.message.Contains("require geometry") ||
                        m.message.Contains("loop only executes for 1 iteration")), "no redundant geometry warnings");
                }
                finally
                {
                    ShaderUtil.allowAsyncCompilation = previous;
                    if (material != null) DestroyImmediate(material);
                    if (shader != null) DestroyImmediate(shader);
                }
            }

            CreateGUI();
            await Layout();
            bool Header(string stage) => editor.graphView.Q(className: "whim-stack-" + stage) is { } h &&
                h.worldBound.width > 0 && h.worldBound.height > 0;
            Check(Header("Vertex") && Header("Fragment") && !Header("Geometry") &&
                !Generate(Graph).Contains(pragma), "standard two-section graph");
            Check(!nodePalette.Entries().Any(e => e.content.text == "Geometry Stage"), "no legacy stage in catalog");
            var vs = editor.graphView.Query<ContextView>().ToList().Single(c => c.contextData == Graph.vertexContext);
            var menu = PrepareCreateNode(new NodeCreationContext { target = vs }, null);
            bool Has(string label) => menu.children.Any(c => c.text == label);
            Check(Has("Geometry") && Has("Custom Interpolator"), "Vertex add menu");
            var ribbon = new WhimAddRibbonNode();
            var placement = ribbon.drawState;
            placement.position = new Rect(Graph.vertexContext.position + new Vector2(-260, 0), Vector2.zero);
            ribbon.drawState = placement;
            Graph.AddNode(ribbon);
            editor.graphView.UpdateViewTransform(new Vector3(450 - Graph.vertexContext.position.x,
                150 - Graph.vertexContext.position.y, 0), Vector3.one);
            await Layout();
            var ribbonPort = editor.graphView.GetNodeByGuid(ribbon.objectId).outputContainer.Q<ShaderPort>();
            var center = vs.Q(className: "whim-stack-Vertex").worldBound.center;
            Check(DropGeometry(ribbonPort, center), "geometry drop on Vertex header");
            var input = WhimGeometryStack.Block(Graph).FindInputSlot<WhimGeometrySlot>(0);
            await Layout();
            Check(Header("Geometry") && Header("Vertex") && input.isConnected, "optional Geometry section");
            var port = vs.Query<ShaderPort>().ToList().Single(p => p.slot == input);
            var actions = new DropdownMenu();
            Check(GeometryPortMenu(actions, port, input) && actions.MenuItems().OfType<DropdownMenuAction>()
                .Any(a => a.name == "Insert Pass Switch/Shadow Caster"), "geometry port Pass Switch menu");
            var mode = rootVisualElement.Q<ToolbarMenu>("graph-color-mode");
            mode.menu.MenuItems().OfType<DropdownMenuAction>().Single(a => a.name == StageMode).Execute();
            Check(editor.graphView.GetNodeByGuid(ribbon.objectId).Q(className: "whim-stage-Geometry") != null,
                "stage color mode");
            geometryFolded = vertexFolded = fragmentFolded = true;
            BindOutputMenus();
            Check(Generate(Graph).Contains(pragma), "collapsed sections still compile");
            geometryFolded = vertexFolded = fragmentFolded = false;

            // A file produced before Geometry was a block: Default and a grouped
            // override have different programs, with arithmetic on both sides.
            var oldGraph = WhimShaderURP.CreateGraph(false);
            try
            {
                var oldPosition = oldGraph.vertexContext.blocks.Single().value;
                var direction = new Vector3Node();
                var oldRibbon = new WhimAddRibbonNode();
                var oldLine = new WhimAddLineNode();
                var first = new WhimGeometryStageNode();
                var other = new WhimGeometryStageNode { Stream = WhimStream.LineStrip, Copies = WhimCopies.Two };
                var selection = new WhimShaderPassSwitchNode();
                var tail = new SineNode();
                foreach (var n in new AbstractMaterialNode[] { direction, oldRibbon, oldLine, first, other, selection, tail })
                    oldGraph.AddNode(n);
                var shadow = selection.AddPass(2);
                selection.Toggle(shadow, 4);
                oldGraph.Connect(oldRibbon.GetSlotReference(0), first.GetSlotReference(1));
                oldGraph.Connect(oldLine.GetSlotReference(0), other.GetSlotReference(1));
                oldGraph.Connect(direction.GetOutputSlots<MaterialSlot>().Single().slotReference, first.GetSlotReference(2));
                oldGraph.Connect(first.GetSlotReference(0), selection.GetSlotReference(1));
                oldGraph.Connect(other.GetSlotReference(0), selection.GetSlotReference(shadow.id));
                oldGraph.Connect(selection.GetSlotReference(0), tail.GetSlotReference(0));
                oldGraph.Connect(tail.GetSlotReference(1), oldPosition.GetSlotReference(0));
                var upgraded = WhimShaderApi.Clone(oldGraph);
                try
                {
                    var repeat = WhimShaderApi.Clone(oldGraph);
                    try { Check(WhimShaderApi.Revision(upgraded) == WhimShaderApi.Revision(repeat), "stable grouped migration"); }
                    finally { DestroyImmediate(repeat.owner); }
                    var geo = WhimGeometryStack.Block(upgraded).FindInputSlot<WhimGeometrySlot>(0);
                    var position = upgraded.vertexContext.blocks.Single(b => b.value.descriptor == BlockFields.VertexDescription.Position).value;
                    var selector = upgraded.GetNodes<WhimShaderPassSwitchNode>().Single(n => !n.Geometry);
                    Check(position.GetInputNodeFromSlot(0) is SineNode && selector.GetInputNodeFromSlot(1) is Vector3Node &&
                        selector.GetInputNodeFromSlot(shadow.id) is PositionNode, "preserve legacy position expressions");
                    Check(WhimGeometryStack.Select(geo, 2) == WhimGeometryStack.Select(geo, 4) &&
                        WhimGeometryStack.Select(geo, 2).copies == WhimCopies.Two &&
                        WhimGeometryStack.Select(geo, 1).stream == WhimStream.TriangleStrip &&
                        Generate(upgraded).Contains("#define WHIM_STREAM LineStream"), "migrate grouped pass topology");
                }
                finally { DestroyImmediate(upgraded.owner); }
            }
            finally { DestroyImmediate(oldGraph.owner); }

            // Use the project example when present. The bundled example remains a
            // frozen migration input after the user saves their own migrated copy.
            const string path = "Assets/Lumen Bloom.whimshader";
            var original = File.Exists(path) ? File.ReadAllText(path) : "";
            var legacy = original.Contains("WhimGeometryStageNode") ? original :
                File.ReadAllText("WhimShader~/Documentation~/Examples/Lumen Bloom.whimshader");
            var bloom = WhimShaderApi.Clone(null, legacy);
            var reread = WhimShaderApi.Clone(null, legacy);
            try { Check(WhimShaderApi.Revision(bloom) == WhimShaderApi.Revision(reread), "stable Lumen Bloom migration"); }
            finally { DestroyImmediate(reread.owner); }
            DisposeView();
            Undo.ClearUndo(graphObject);
            DestroyImmediate(graphObject);
            graphObject = bloom.owner;
            CreateGUI();
            await Layout();
            var source = WhimGeometryStack.Block(bloom);
            var custom = WhimCustomPass.Target(bloom).customPasses.Single(p => p.lightMode == "WhimGoldRim");
            Check(Header("Geometry") && Header("Vertex") && Header("Fragment") &&
                source?.GetInputNodeFromSlot(0) is WhimAddRibbonNode && !bloom.GetNodes<WhimGeometryStageNode>().Any() &&
                bloom.GetNodes<WhimShaderPassSwitchNode>().Count(s => s.For(custom) != null) == 2,
                "Lumen Bloom migration and Gold Rim color/alpha");
            var header = editor.graphView.Q(className: "whim-stack-Geometry");
            var vertex = editor.graphView.Q(className: "whim-stack-Vertex");
            Check(header.worldBound.yMax <= vertex.worldBound.yMin + 1, "non-overlapping Geometry and Vertex");
            var code = Generate(bloom);
            Check(code.Contains(pragma) && code.Contains("WhimGoldRim") && code.Contains("IN.WhimVarying_"),
                "Lumen Bloom shader and interpolator");
            Compile(code);
            Check(code.Contains("#pragma require geometry"), "explicit geometry capability");
            PreviewService.SetFinalPreviewSettings(new WhimShaderNodePreviewSettings { mode = WhimShaderPreviewMode.ThreeD });
            await Layout();
            var stages = rootVisualElement.Q<DropdownField>("preview-stage");
            Check(stages.choices.SequenceEqual(new[] { "Geometry", "Vertex", "Fragment" }), "geometry preview available");
            var beforeStage = MultiJson.Serialize(bloom);
            var passMenu = rootVisualElement.Q<DropdownField>("preview-pass");
            passMenu.value = "Combined";
            string stagePath = Path.GetFullPath($"Temp/WhimShader/Previews/stages-{monitor}.png");
            Texture2D sheet = null;
            try
            {
                for (int column = 0; column < 3; column++)
                {
                    string stage = stages.choices[column];
                    stages.value = stage;
                    var frame = await PreviewService.DrawPassForValidation();
                    Check(frame != null && stages.value == stage && passMenu.value == "Combined", stage + " stage preview");
                    ReadPreviewColumn(frame, ref sheet, column);
                }
                sheet.Apply(false, false);
                Directory.CreateDirectory(Path.GetDirectoryName(stagePath));
                File.WriteAllBytes(stagePath, sheet.EncodeToPNG());
                var colors = sheet.GetPixels32();
                int width = sheet.width / 3;
                for (int column = 1; column < 3; column++)
                {
                    int different = 0;
                    for (int y = 0; y < sheet.height; ++y)
                    for (int x = 0; x < width; ++x)
                    {
                        int i = y * sheet.width + column * width + x;
                        var a = colors[i - width];
                        var b = colors[i];
                        if (Math.Abs(a.r - b.r) + Math.Abs(a.g - b.g) + Math.Abs(a.b - b.b) > 12) ++different;
                    }
                    Check(different > width, "distinct " + stages.choices[column] + " pixels");
                }
            }
            finally { if (sheet != null) DestroyImmediate(sheet); }
            Check(beforeStage == MultiJson.Serialize(bloom), "preview stages do not edit graph");
            var saved = MultiJson.Serialize(bloom);
            var live = bloom.GetNodes<WhimVertexToFragmentNode>().Single();
            var expose = new DropdownMenu();
            InterpolatorMenu(expose, live);
            expose.MenuItems().OfType<DropdownMenuAction>().Single(a => a.name == "Expose in Vertex").Execute();
            await Layout();
            var activeReader = bloom.GetNodes<CustomInterpolatorNode>().Single();
            Check(nodePalette.Entries().Any(e => e.content.text == activeReader.customBlockNodeName) &&
                activeReader.e_targetBlockNode?.isCustomBlock == true, "named reader in Nodes");
            var fold = new DropdownMenu();
            InterpolatorMenu(fold, activeReader);
            fold.MenuItems().OfType<DropdownMenuAction>().Single(a => a.name == "Inline Interpolator").Execute();
            await Layout();
            Check(!bloom.GetNodes<CustomInterpolatorNode>().Any() &&
                bloom.GetNodes<WhimVertexToFragmentNode>().Count() == 1, "inline command on reader");
            var copy = WhimShaderApi.Clone(null, saved);
            try
            {
                Check(WhimGeometryStack.Block(copy)?.GetInputNodeFromSlot(0) is WhimAddRibbonNode &&
                    !saved.Contains("WhimGeometryStageNode") && Generate(copy, custom.id).Contains(pragma),
                    "reopen migrated graph and preview Gold Rim");
                var inline = copy.GetNodes<WhimVertexToFragmentNode>().Single();
                inline.Interpolation = BlockNode.CustomInterpolationType.NoPerspective;
                var consumers = copy.GetEdges(inline.GetSlotReference(1)).Count();
                var width = inline.FindOutputSlot<MaterialSlot>(1).concreteValueType.GetChannelCount();
                var named = inline.Expose("PetalUV");
                Check((int)named.customWidth == width && Generate(copy).Contains("IN.PetalUV"), "expose named PetalUV");
                var reader = new CustomInterpolatorNode();
                reader.ConnectToCustomBlock(named);
                copy.AddNode(reader);
                var sine = new SineNode();
                copy.AddNode(sine);
                copy.Connect(reader.GetSlotReference(0), sine.GetInputSlots<MaterialSlot>().First().slotReference);
                var exposed = MultiJson.Serialize(copy);
                inline = WhimVertexToFragmentNode.Inline(named);
                Check(copy.GetEdges(inline.GetSlotReference(1)).Count() == consumers + 1 &&
                    Generate(copy).Contains("noperspective"), "inline multiple readers and preserve interpolation");
                var compact = MultiJson.Serialize(copy);
                Restore(copy, exposed);
                Check(copy.GetNodes<CustomInterpolatorNode>().Count(n => n.e_targetBlockNode?.customName == "PetalUV") == 2 &&
                    Generate(copy).Contains("IN.PetalUV"), "Undo inline");
                Restore(copy, compact);
                Check(copy.GetNodes<WhimVertexToFragmentNode>().Single().Interpolation == BlockNode.CustomInterpolationType.NoPerspective &&
                    Generate(copy).Contains("noperspective"), "Redo inline");
                var root = WhimGeometryStack.Block(copy).FindInputSlot<WhimGeometrySlot>(0);
                var pass = WhimCustomPass.Target(copy).customPasses.Single(p => p.id == custom.id);
                var route = InsertPassSwitch(copy, root, pass, Vector2.zero);
                Check(WhimGeometryStack.Select(root, pass) == WhimGeometryStack.Select(root, 1), "empty pass inherits Default");
                var mesh = new WhimSourceMeshNode();
                copy.AddNode(mesh);
                copy.Connect(mesh.GetSlotReference(0), route.GetSlotReference(route.For(pass).id));
                Check(!Generate(copy, pass.id).Contains(pragma) && Generate(copy).Contains(pragma), "Source Mesh only in Gold Rim");
                var line = new WhimAddLineNode();
                copy.AddNode(line);
                var alternate = route.FindInputSlot<WhimGeometrySlot>(route.For(pass).id);
                alternate.stream = WhimStream.LineStrip;
                alternate.copies = WhimCopies.Two;
                copy.Connect(line.GetSlotReference(0), alternate.slotReference);
                string routed = MultiJson.Serialize(copy);
                Restore(copy, compact);
                Check(!copy.GetNodes<WhimShaderPassSwitchNode>().Any(n => n.Geometry) &&
                    Generate(copy, pass.id).Contains(pragma), "Undo geometry switch");
                Restore(copy, routed);
                string solo = Generate(copy, pass.id);
                Check(solo.Contains("#define WHIM_STREAM LineStream") && solo.Contains("#define WHIM_COPIES 2") &&
                    Generate(copy).Contains("#define WHIM_STREAM TriangleStream"), "Redo per-pass topology and copies");
            }
            finally { DestroyImmediate(copy.owner); }
            Check(!File.Exists(path) || File.ReadAllText(path) == original, "source asset unchanged");
            var bloomPasses = passes.ToArray();
            passes.Clear();
            var imported = WhimShaderLabImport.Convert(WhimShaderExpansionValidation.MultiplePasses(), () => validationGuard.Check());
            if (!imported.Ready) throw new Exception(imported.Summary());
            var converted = WhimShaderApi.Clone(null, imported.json);
            try
            {
                Compile(Generate(converted));
                Check(passes.Contains("Rim") && passes.Contains("Mask"), "compile both imported custom passes");
            }
            finally { DestroyImmediate(converted.owner); }
            return new { passed = true, checks, passes = bloomPasses, importedPasses = passes, stagePath };
        }
    }
}
