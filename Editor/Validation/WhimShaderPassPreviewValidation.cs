using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Serialization;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        public static Task<object> CheckPassPreview(string monitor) =>
            CheckGraphView(monitor, "Pass Preview", host => host.CheckPassImages(monitor));

        async Task<object> CheckPassImages(string monitor)
        {
            WhimShaderURPValidation.OutlineGraph(Graph);
            var tint = Graph.GetNodes<Vector3Node>().Single();
            var colorWire = Graph.GetEdges(tint.GetSlotReference(Vector3Node.OutputSlotId)).Single();
            var bridge = InsertVertexToFragment(Graph, colorWire, Vector2.zero);
            if (bridge == null) throw new Exception("Could not interpolate the Outline tint.");
            WhimShaderNodePresentationMetadata.WriteFinal(Graph,
                new WhimShaderNodePreviewSettings { mode = WhimShaderPreviewMode.ThreeD });
            Graph.ValidateGraph();
            CreateGUI();
            await Task.Delay(280);
            validationGuard.Check();
            var menu = rootVisualElement.Q<DropdownField>("preview-pass");
            if (menu == null || !menu.choices.SequenceEqual(new[] { "Forward", "Outline", "Combined" }))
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
                    menu.index = i;
                    if (MultiJson.Serialize(Graph) != before) throw new Exception("Preview selection edited the graph.");
                    nextUpdate = nextEdit = 0;
                    Update();
                    validationGuard.Check();
                    var frame = await PreviewService.DrawPassForValidation();
                    if (i == 0)
                    {
                        width = frame.width;
                        height = frame.height;
                        pixels = new Texture2D(width * 3, height, TextureFormat.RGBA32, false)
                            { hideFlags = HideFlags.HideAndDontSave };
                    }
                    var previous = RenderTexture.active;
                    try
                    {
                        RenderTexture.active = frame;
                        pixels.ReadPixels(new Rect(0, 0, width, height), i * width, 0, false);
                    }
                    finally { RenderTexture.active = previous; }
                    bool Muted(AbstractMaterialNode n) => canvas.GetNodeByGuid(n.objectId)
                        .ClassListContains(WhimShaderPreviewService.InactivePass);
                    active = canvas.Query(className: WhimShaderPreviewService.ActivePass).ToList().Count;
                    if (Muted(bridge) != (i == 0) || Muted(pbr) != (i == 1) || Muted(extra) != (i == 0) || active != (i == 2 ? 4 : 2))
                        throw new Exception($"Wrong paths for {menu.value}: PBR muted={Muted(pbr)}, offset muted={Muted(extra)}, active={active}.");
                    foreach (var edge in canvas.edges)
                    {
                        if (edge.userData is not IEdge wire || wire.inputSlot.node is not WhimShaderPassSwitchNode) continue;
                        bool fallback = wire.inputSlot.slotId == WhimShaderPassSwitchNode.Default;
                        if (edge.ClassListContains(WhimShaderPreviewService.InactivePass) != (i == 0 && !fallback || i == 1 && fallback))
                            throw new Exception("Wrong wire emphasis for " + menu.value);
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
                if (menu.value != "Combined") throw new Exception("Display changes reset the pass selection.");
                menu.index = 1;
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
        internal async Task<RenderTexture> DrawPassForValidation()
        {
            if (validationGuard?.SuspendDraws != true) throw new InvalidOperationException("Requires an isolated fixture.");
            // Only render the final entry. Use normal compilation, properties, camera and display.
            while (true)
            {
                validationGuard.Check();
                int budget = 1;
                UpdateEntry(final, ref budget);
                if (final.error != null) throw new InvalidOperationException(final.error);
                if (!final.compiling && !final.codeDirty && !final.rawDirty && !final.displayDirty)
                    return final.display;
                await Task.Delay(60);
            }
        }
    }
}
