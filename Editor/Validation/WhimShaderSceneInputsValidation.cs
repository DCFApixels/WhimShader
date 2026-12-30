using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.Graphing;
using UnityEditor.Rendering.Universal;
using UnityEditor.SceneManagement;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Serialization;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Inputs = DCFApixels.WhimShader.WhimRendererInputs;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        async Task ValidateSceneInputs(GraphData graph, WhimBlitSourceNode blit, string folder, Action<bool, string> check)
        {
            var menu = rootVisualElement.Q<DropdownField>("fullscreen-input");
            var service = PreviewService;
            var output = graph.fragmentContext.blocks.Select(b => b.value)
                .Single(b => b.descriptor == BlockFields.SurfaceDescription.BaseColor).GetSlotReference(0);
            var depth = new SceneDepthNode();
            var normals = new UniversalSampleBufferNode();
            var motion = new UniversalSampleBufferNode { bufferType = UniversalSampleBufferNode.BufferType.MotionVectors };
            var color = new SceneColorNode();
            var uv = new WhimBlitUVNode();
            var stylize = new WhimShaderCustomFunctionNode();
            stylize.ApplyUnchecked(new WhimFunctionDraft
            {
                title = "Ink edges",
                requiredStage = ShaderStageCapability.Fragment,
                ports = new List<WhimFunctionPort>
                {
                    new() { id = 3, name = "Image", type = "Float4" },
                    new() { id = 4, name = "Depth", type = "Float" },
                    new() { id = 5, name = "NormalWS", type = "Float3" },
                    new() { id = 7, name = "Coords", type = "Float2" },
                    new() { id = 8, name = "Texel", type = "Float4" },
                    new() { id = 6, name = "Result", type = "Float3", direction = SlotType.Output }
                },
                code = @"float z = SHADERGRAPH_SAMPLE_SCENE_DEPTH(Coords);
                    float ink = 0;
                    [unroll] for (int i = 0; i < 8; ++i)
                    {
                        float a = i * .78539816;
                        float2 p = Coords + float2(cos(a),sin(a)) * Texel.xy * 1.8;
                        float dz = abs(z - SHADERGRAPH_SAMPLE_SCENE_DEPTH(p));
                        float dn = length(NormalWS - SHADERGRAPH_SAMPLE_SCENE_NORMAL(p));
                        ink += smoothstep(.18,.42,max(dz * 390,dn));
                    }
                    float3 sky = lerp(float3(.42,.68,.86),float3(.04,.14,.34),Coords.y);
                    float3 paint = lerp(saturate(Image.rgb),sky,smoothstep(.60,1,Depth));
                    Result = lerp(paint, float3(.004,.009,.036), smoothstep(0,2.3,ink));"
            });
            foreach (var item in new AbstractMaterialNode[] { depth, normals, motion, color, stylize, uv }) graph.AddNode(item);
            SyncEdit();
            Inputs Analyze() => WhimFullscreenRequirements.Analyze(graph);
            check(Analyze() == Inputs.FetchColorBuffer, "Unconnected buffers ignored: " + Analyze());
            void Route(AbstractMaterialNode from, int id)
            {
                if (graph.Connect(from.GetSlotReference(id), output) == null)
                    throw new InvalidOperationException("Failed to connect " + from.name);
            }
            Route(motion, 2);
            check(Analyze() == (Inputs.Motion | Inputs.FetchColorBuffer), "Motion and alpha's Blit Source");
            Route(color, 1);
            check(Analyze() == (Inputs.OpaqueColor | Inputs.FetchColorBuffer), "Opaque Color is distinct from Blit Source");
            var sub = new SubGraphNode();
            graph.AddNode(sub);
            sub.asset = AssetDatabase.LoadAssetAtPath<SubGraphAsset>("Packages/com.unity.shadergraph/GraphTemplates/Subgraphs/Depth Fade.shadersubgraph");
            check(sub.asset != null && sub.asset.isValid, "Package Depth Fade subgraph");
            Route(sub, sub.GetOutputSlots<MaterialSlot>().First().id);
            check(Analyze() == (Inputs.Depth | Inputs.FetchColorBuffer), "Sub Graph propagates depth to fullscreen");
            Route(blit, WhimBlitSourceNode.RGBA);
            graph.RemoveNode(sub);
            SyncEdit();
            check(Analyze() == Inputs.FetchColorBuffer, "Removing the last depth path releases the input");

            string before = MultiJson.Serialize(graph);
            menu.index = (int)WhimFullscreenInput.Scene3D;
            check(before == MultiJson.Serialize(graph), "Input selection is window-local");
            var target = RenderTexture.GetTemporary(512, 512, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            try
            {
                async Task<Color[]> Draw(string name)
                {
                    SyncEdit();
                    var preview = await service.DrawPassForValidation();
                    check(preview.width == preview.height, "Preserved source aspect · " + name);
                    service.DrawFullscreenFixture(target);
                    return Save(target, name);
                }
                Color[] Save(RenderTexture rt, string name, bool remap = false)
                {
                    var old = RenderTexture.active;
                    var read = new Texture2D(rt.width, rt.height, TextureFormat.RGBAFloat, false, true);
                    var image = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false, true);
                    try
                    {
                        RenderTexture.active = rt;
                        read.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0, false);
                        var pixels = read.GetPixels();
                        var rgb = new Color32[pixels.Length];
                        for (int i = 0; i < pixels.Length; ++i)
                        {
                            var value = pixels[i];
                            rgb[i] = remap ? value * .5f + Color.white * .5f : value.gamma;
                        }
                        image.SetPixels32(rgb);
                        image.Apply(false, false);
                        File.WriteAllBytes(Path.Combine(folder, name + ".png"), image.EncodeToPNG());
                        return pixels;
                    }
                    finally { RenderTexture.active = old; DestroyImmediate(read); DestroyImmediate(image); }
                }
                var scene = await Draw("Scene");
                var cached = service.SceneInput;
                check(scene.Count(c => c.r > c.b + .12f) > 2000 && scene.Count(c => c.b > c.r + .08f) > 2000, "Colored 3D studio");
                var geometry = Save(service.SceneGeometry, "Normals", true);
                Route(depth, 1);
                var linear = await Draw("Depth");
                check(WhimShaderNodePresentation.SupportsPreview(depth) && WhimShaderNodePresentation.SupportsPreview(color),
                    "Fullscreen scene readers have node previews");
                var nodeDepth = Save(await service.DrawPassForValidation(depth), "NodeDepth");
                Route(normals, 2);
                var world = await Draw("NormalsRaw");
                var nodeNormal = Save(await service.DrawPassForValidation(normals), "NodeNormal");
                double errorDepth = 0, errorNormal = 0;
                for (int i = 0; i < linear.Length; ++i)
                {
                    float d = SystemInfo.usesReversedZBuffer ? 1 - geometry[i].a : geometry[i].a;
                    float expected = 1 / Mathf.Lerp(13 / .15f, 1, d);
                    errorDepth += Math.Abs(linear[i].r - expected);
                    errorNormal += Math.Abs(Mathf.Max(0, world[i].g) - Mathf.Max(0, geometry[i].g));
                }
                errorDepth /= linear.Length;
                errorNormal /= world.Length;
                check(errorDepth < .005 && linear.Max(c => c.r) - linear.Min(c => c.r) > .2f, $"Linear01 vs URP depth · mean {errorDepth:G5}");
                check(errorNormal < .005 && world.Any(c => c.g > .9f), $"World normal vs URP · mean {errorNormal:G5}");
                check(nodeDepth.Max(c => c.r) - nodeDepth.Min(c => c.r) > .1f && nodeNormal.Any(c => c.g > .8f), "Live node depth and normal buffers");

                graph.Connect(blit.GetSlotReference(WhimBlitSourceNode.RGBA), stylize.GetSlotReference(3));
                graph.Connect(depth.GetSlotReference(1), stylize.GetSlotReference(4));
                graph.Connect(normals.GetSlotReference(2), stylize.GetSlotReference(5));
                graph.Connect(uv.GetSlotReference(0), stylize.GetSlotReference(7));
                graph.Connect(uv.GetSlotReference(1), stylize.GetSlotReference(8));
                Route(stylize, 6);
                var edges = await Draw("Contours");
                var requirements = Inputs.FetchColorBuffer | Inputs.Depth | Inputs.Normal;
                check(Analyze() == requirements, "Depth + normal + blit without attachment: " + Analyze());
                check(rootVisualElement.Q<WhimFullscreenRequirements>()?.contentContainer.Query<Toggle>().ToList()
                    .Count(t => t.value) == 3,
                    "Shader Settings reflect live connections");
                check(ReferenceEquals(cached, service.SceneInput), "One shared frame for nodes and final output");
                check(edges.Where((c, i) => c.r < .02f && scene[i].r > .09f).Count() > 100, "Depth and normal contours");
                var generated = WhimShaderRerouteNode.Generate(graph, graph.outputNode, GenerationMode.ForReals,
                    "Hidden/WhimShader/SceneInputRuntime", true).generatedShader;
                check(!generated.Contains("WhimFullscreenInputs") && !generated.Contains("_WhimScene"), "Runtime code stays native");
                var runtime = ShaderUtil.CreateShaderAsset(generated, false);
                try { check(!ShaderUtil.ShaderHasError(runtime), "Runtime contour shader compiles"); }
                finally { DestroyImmediate(runtime); }
                stylize.rendererInputs = Inputs.Motion;
                var copy = WhimShaderApi.Clone(graph);
                try { check(WhimFullscreenRequirements.Analyze(copy) == (requirements | Inputs.Motion), "Custom Function hints survive reload"); }
                finally { DestroyImmediate(copy.owner); stylize.rendererInputs = Inputs.None; }
                menu.index = (int)WhimFullscreenInput.Image;
                check(cached == null && service.SceneInput is Texture2D, "Image mode releases scene targets");
                var testScene = EditorSceneManager.NewPreviewScene();
                try
                {
                    var cameraObject = new GameObject("WhimShader Camera Probe") { hideFlags = HideFlags.HideAndDontSave };
                    UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(cameraObject, testScene);
                    var camera = cameraObject.AddComponent<Camera>();
                    camera.enabled = false;
                    camera.scene = testScene;
                    camera.overrideSceneCullingMask = EditorSceneManager.GetSceneCullingMask(testScene);
                    camera.clearFlags = CameraClearFlags.SolidColor;
                    camera.backgroundColor = new Color(.25f, .4f, .82f);
                    camera.orthographic = true;
                    camera.aspect = 1.7f;
                    menu.index = (int)WhimFullscreenInput.Camera;
                    rootVisualElement.Q<ObjectField>("fullscreen-camera").value = camera;
                    var selected = service.SceneInput;
                    check(selected is RenderTexture && camera.targetTexture == null && !camera.enabled &&
                        Mathf.Abs(camera.aspect - 1.7f) < .001f, "Selected camera captured without changing it");
                    if (SceneView.lastActiveSceneView?.camera != null)
                    {
                        menu.index = (int)WhimFullscreenInput.SceneView;
                        check(selected == null && service.SceneInput is RenderTexture, "Scene View camera snapshot");
                    }
                    menu.index = (int)WhimFullscreenInput.Image;
                }
                finally { EditorSceneManager.ClosePreviewScene(testScene); }
            }
            finally { RenderTexture.ReleaseTemporary(target); }
        }
    }

    internal sealed partial class WhimShaderPreviewService
    {
        internal Texture SceneInput => fullscreen.Input;
        internal RenderTexture SceneGeometry => fullscreen.Geometry;
        internal void DrawFullscreenFixture(RenderTexture target)
        {
            validationGuard.Check();
            fullscreen.Draw(final.material, properties.Block, target, final.compilePass);
        }
    }
}
