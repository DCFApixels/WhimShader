using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Serialization;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        public static Task<object> CheckPassPreview(string monitor) =>
            CheckGraphView(monitor, "Pass Preview", host => host.CheckPassImages(monitor));

        ToolbarMenu PreviewPassMenu() => rootVisualElement.Q<ToolbarMenu>("preview-pass") ??
            throw new InvalidOperationException("Pass selector is missing.");

        static void SelectPassItem(ToolbarMenu menu, string label) =>
            menu.menu.MenuItems().OfType<DropdownMenuAction>().Single(a => a.name == label).Execute();

        static void ReadPreviewColumn(RenderTexture frame, ref Texture2D sheet, int column)
        {
            if (sheet == null)
                sheet = new Texture2D(frame.width * 3, frame.height, TextureFormat.RGBA32, false)
                    { hideFlags = HideFlags.HideAndDontSave };
            if (frame.width * 3 != sheet.width || frame.height != sheet.height)
                throw new InvalidOperationException("Preview size changed between frames.");
            var previous = RenderTexture.active;
            try
            {
                RenderTexture.active = frame;
                sheet.ReadPixels(new Rect(0, 0, frame.width, frame.height), column * frame.width, 0, false);
            }
            finally { RenderTexture.active = previous; }
        }

        async Task<object> CheckPassImages(string monitor)
        {
            WhimShaderURPValidation.OutlineGraph(Graph);
            var tint = Graph.GetNodes<Vector3Node>().Single();
            var colorWire = Graph.GetEdges(tint.GetSlotReference(Vector3Node.OutputSlotId)).Single();
            var bridge = WhimInterpolators.Insert(Graph, colorWire, Vector2.zero);
            if (bridge == null) throw new Exception("Could not interpolate the Outline tint.");
            WhimShaderNodePresentationMetadata.WriteFinal(Graph,
                new WhimShaderNodePreviewSettings { mode = WhimShaderPreviewMode.ThreeD });
            Graph.ValidateGraph();
            CreateGUI();
            await Task.Delay(280);
            validationGuard.Check();
            var menu = PreviewPassMenu();
            var choices = new[] { "Forward", "Outline", "Combined" };
            if (!menu.menu.MenuItems().OfType<DropdownMenuAction>().Select(a => a.name)
                .SequenceEqual(choices.Append("Highlight Pass Branches")))
                throw new InvalidOperationException("Pass selector is missing.");
            var pbr = Graph.GetNodes<UnityPBRNode>().Single();
            var extra = Graph.GetNodes<AddNode>().Single();
            var pass = WhimCustomPass.Target(Graph).customPasses.Single();
            var canvas = editor.graphView;
            var directory = Directory.CreateDirectory(Path.GetFullPath("Temp/WhimShader/Previews"));
            string imagePath = Path.Combine(directory.FullName, $"pass-preview-{monitor}.png");
            Texture2D pixels = null;
            try
            {
                int width = 0, height = 0;
                int active = 0;
                for (int i = 0; i < 3; i++)
                {
                    var before = MultiJson.Serialize(Graph);
                    SelectPassItem(menu, choices[i]);
                    if (MultiJson.Serialize(Graph) != before) throw new Exception("Preview selection edited the graph.");
                    nextUpdate = nextEdit = 0;
                    Update();
                    validationGuard.Check();
                    var frame = await PreviewService.DrawPassForValidation();
                    width = frame.width;
                    height = frame.height;
                    ReadPreviewColumn(frame, ref pixels, i);
                    bool Muted(AbstractMaterialNode n) => canvas.GetNodeByGuid(n.objectId)
                        .ClassListContains(WhimShaderPreviewService.InactivePass);
                    active = canvas.Query(className: WhimShaderPreviewService.ActivePass).ToList().Count;
                    if (Muted(bridge) != (i == 0) || Muted(pbr) != (i == 1) || Muted(extra) != (i == 0) || active != (i == 2 ? 4 : 2))
                        throw new Exception($"Wrong paths for {menu.text}: PBR muted={Muted(pbr)}, offset muted={Muted(extra)}, active={active}.");
                    foreach (var edge in canvas.edges)
                    {
                        if (edge.userData is not IEdge wire || wire.inputSlot.node is not WhimShaderPassSwitchNode) continue;
                        bool fallback = wire.inputSlot.slotId == WhimShaderPassSwitchNode.Default;
                        if (edge.ClassListContains(WhimShaderPreviewService.InactivePass) != (i == 0 && !fallback || i == 1 && fallback))
                            throw new Exception("Wrong wire emphasis for " + menu.text);
                    }
                }
                pixels.Apply(false, false);
                File.WriteAllBytes(imagePath, pixels.EncodeToPNG());
                var colors = pixels.GetPixels32();
                int forward = 0, solo = 0, combined = 0, stable = 0;
                static bool Orange(Color32 c) => c.r > 205 && c.g > 30 && c.b < 115;
                for (int y = 0; y < height; ++y)
                for (int x = 0; x < width; ++x)
                {
                    int at = y * width * 3 + x;
                    var a = colors[at];
                    var b = colors[at + 2 * width];
                    if (Orange(a)) ++forward;
                    if (Orange(colors[at + width])) ++solo;
                    if (Orange(b)) ++combined;
                    if (a.b > a.r + 20 && a.b > 60 && Math.Abs(a.b - b.b) < 4) ++stable;
                }
                if (forward != 0 || combined < width || solo <= combined * 2 || stable < width * height / 10)
                    throw new Exception($"Unexpected orange area {forward}/{solo}/{combined}, preserved {stable}. {imagePath}");

                var mesh = rootVisualElement.Q<UnityEditor.UIElements.ObjectField>("preview-mesh");
                var stages = rootVisualElement.Q<DropdownField>("preview-stage");
                if (stages.choices.Contains("Geometry")) throw new Exception("Inactive geometry stage shown.");
                var panel = mesh.GetFirstAncestorOfType<WhimShaderFinalPreviewPanel>();
                var options = rootVisualElement.Q("preview-3d-options");
                panel.ToggleMeshSettings();
                options.style.width = 190; // Allow for borders inside a 200 px panel.
                await Task.Delay(160);
                validationGuard.Check();
                foreach (var field in new VisualElement[] { mesh, stages })
                {
                    var label = field.Q(className: "unity-base-field__label").worldBound;
                    var input = field.Q(className: "unity-base-field__input").worldBound;
                    if (label.width < 30 || input.width < 80 || label.xMax > input.xMin + 1 ||
                        input.xMax > options.worldBound.xMax + 1 || input.height <= 0)
                        throw new Exception($"Clipped {field.name} at narrow width: {label}, {input} in {options.worldBound}.");
                }
                options.style.width = StyleKeyword.Null;
                panel.ToggleMeshSettings();
                await Task.Delay(160);
                int beforeMesh = PreviewService.ShaderBuildCount;
                mesh.value = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
                if (mesh.value == null || Graph.previewData.serializedMesh.mesh != mesh.value)
                    throw new Exception("Mesh picker did not update graph preview.");
                var savedMesh = WhimShaderApi.Clone(Graph);
                try
                {
                    if (savedMesh.previewData.serializedMesh.mesh != mesh.value) throw new Exception("Lost preview mesh.");
                }
                finally { DestroyImmediate(savedMesh.owner); }
                var altered = await PreviewService.DrawPassForValidation();
                if (altered == null || beforeMesh != PreviewService.ShaderBuildCount)
                    throw new Exception("Changing mesh must redraw without shader compilation.");
                mesh.value = null;
                stages.value = "Vertex";
                await PreviewService.DrawPassForValidation();
                if (stages.value != "Vertex" || menu.text != "Combined") throw new Exception("Stage reset pass selection.");
                var controls = new WhimShaderNodePreviewSettings { mode = WhimShaderPreviewMode.Flat, channelMask = 1 };
                PreviewService.SetFinalPreviewSettings(controls);
                nextUpdate = nextEdit = 0;
                Update();
                await PreviewService.DrawPassForValidation();
                int flatRenders = PreviewService.RawRenderCount;
                if (HeightPreviewRenderer.Supported)
                {
                    controls.mode = WhimShaderPreviewMode.Height;
                    PreviewService.SetFinalPreviewSettings(controls);
                    nextUpdate = nextEdit = 0;
                    Update();
                    var heightMap = await PreviewService.DrawPassForValidation();
                    if (heightMap.width != heightMap.height || PreviewService.RawRenderCount != flatRenders)
                        throw new Exception("Height should reuse the combined flat frame.");
                }
                if (menu.text != "Combined") throw new Exception("Display changes reset the pass selection.");
                SelectPassItem(menu, "Outline");
                WhimCustomPass.Remove(Graph, pass);
                OnCustomPassChanged();
                nextUpdate = nextEdit = 0;
                Update();
                if (rootVisualElement.Q("preview-pass") != null ||
                    canvas.Q(className: WhimShaderPreviewService.InactivePass) != null)
                    throw new Exception("Removing the last pass left preview controls or muted nodes.");
                return new { passed = true, vertexToFragment = true, imagePath, width, height, forward, solo, combined, stable, active,
                    flatRenders, heightPreview = HeightPreviewRenderer.Supported };
            }
            finally { if (pixels != null) DestroyImmediate(pixels); }
        }
    }

    internal sealed partial class WhimShaderPreviewService
    {
        internal async Task<RenderTexture> DrawPassForValidation(AbstractMaterialNode node = null)
        {
            if (validationGuard?.SuspendDraws != true) throw new InvalidOperationException("Requires an isolated fixture.");
            // Only draw the requested entry. Use normal compilation, properties, camera and display.
            var entry = node == null ? final : entries[node];
            while (true)
            {
                validationGuard.Check();
                int budget = 1;
                UpdateEntry(entry, ref budget);
                if (entry.error != null) throw new InvalidOperationException(entry.error);
                if (!entry.compiling && !entry.codeDirty && !entry.rawDirty && !entry.displayDirty)
                    return entry.display;
                await Task.Delay(60);
            }
        }
    }
}
