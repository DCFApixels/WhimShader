using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.Rendering.Fullscreen.ShaderGraph;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.ShaderGraph.Serialization;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        public static Task<object> CheckFullscreen(string monitor) =>
            CheckGraphView(monitor, "Fullscreen", host => host.ValidateFullscreen(monitor), 90);

        async Task<object> ValidateFullscreen(string monitor)
        {
            const string template = @"Shader ""Hidden/WhimShader/Test/EFFECT""
{
    Properties { _Amount(""Amount"", Range(0,1)) = 0.82 }
    SubShader {
        Tags { ""RenderPipeline""=""UniversalPipeline"" }
        Pass {
            ZTest Always ZWrite Off Cull Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include ""Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl""
            #include ""Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl""
            CBUFFER_START(UnityPerMaterial)
            float _Amount;
            CBUFFER_END
            HELPERS
            float4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                BODY
            }
            ENDHLSL
        }
    }
}";
            string folder = Path.GetFullPath("Temp/WhimShader/Fullscreen/" + monitor);
            Directory.CreateDirectory(folder);
            var checks = new List<string>();
            var failures = new List<string>();
            void Pulse() => validationGuard.Check();
            void Check(bool ok, string description)
            {
                Pulse();
                if (!ok) throw new InvalidOperationException(description);
                checks.Add(description);
            }
            void Failure(string name, Exception e)
            {
                if (e is OperationCanceledException or OutOfMemoryException) throw e;
                File.AppendAllText(Path.Combine(folder, name + ".txt"), "\n" + e);
                failures.Add(name + " · " + e.Message);
            }
            void Probe(string name, string body, string helpers = "", bool surface = false)
            {
                Pulse();
                var input = surface ? body : template.Replace("EFFECT", name).Replace("HELPERS", helpers).Replace("BODY", body);
                string prefix = Path.Combine(folder, name);
                Shader shader = null;
                GraphData graph = null;
                try
                {
                    var report = WhimShaderLabImport.Convert(input, Pulse);
                    File.WriteAllText(prefix + ".txt", report.Summary());
                    Check(report.Ready && report.fullscreen != surface, name + " import " + report.error);
                    graph = WhimShaderApi.Clone(null, report.json);
                    Check(WhimFullscreen.Is(graph) != surface, name + " target roundtrip");
                    report.generatedShader = WhimShaderRerouteNode.Generate(graph, graph.outputNode, GenerationMode.ForReals,
                        "Hidden/WhimShader/Converted/" + name, true).generatedShader;
                    File.WriteAllText(prefix + ".shader", report.generatedShader);
                    shader = ShaderUtil.CreateShaderAsset(input, false);
                    shader.hideFlags = HideFlags.HideAndDontSave;
                    using var comparison = WhimShaderImportComparison.Render(report, shader, checkpoint: Pulse);
                    const int size = WhimShaderImportComparison.Size;
                    var strip = new Texture2D(3 * size, size, TextureFormat.RGB24, false);
                    try
                    {
                        for (int i = 0; i < 3; ++i) strip.SetPixels(i * size, 0, size, size, comparison.images[i].GetPixels());
                        strip.Apply();
                        File.WriteAllBytes(prefix + ".png", strip.EncodeToPNG());
                    }
                    finally { DestroyImmediate(strip); }
                    var result = $"{name} · {comparison.covered} pixels · mean {comparison.mean:G6} · peak {comparison.peak:G6} · alpha {comparison.alpha:G6}";
                    File.AppendAllText(prefix + ".txt", "\n" + result);
                    var pixels = comparison.images[0].GetPixels32();
                    Check(pixels.Select(p => p.r).Distinct().Count() > 8 && comparison.covered > 500 &&
                        comparison.mean < .002f && comparison.alpha < .005f, result);
                    if (name == "Invert") Check(graph.GetNodes<WhimBlitSourceNode>().Any(), "Editable Blit Source");
                }
                catch (Exception e) { Failure(name, e); }
                finally
                {
                    if (graph != null) DestroyImmediate(graph.owner);
                    DestroyImmediate(shader);
                }
            }
            Probe("Invert", @"float4 col = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, input.texcoord);
                return float4(lerp(col.rgb, 1.0 - col.rgb, _Amount), col.a);");
            Probe("Channels", @"float4 col = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, input.texcoord, 0);
                return col.bgra;");
            Probe("Offset", @"float2 uv = input.texcoord;
                float2 offset = float2(_BlitTexture_TexelSize.x, 0);
                float4 col = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_PointClamp, uv + offset);
                if (uv.x < 0.5) return col;
                return float4(Tint(col.rgb), col.a);", @"
                static const float3 Weights = float3(0.299,0.587,0.114);
                float Gray(float3 v) { return dot(v, Weights); }
                float3 Tint(float3 v) { return lerp(v, Gray(v) * float3(1,0.72,0.35), _Amount); }");
            Probe("Surface", @"Shader ""Hidden/WhimShader/Test/Surface"" {
              SubShader { Pass {
                HLSLPROGRAM
                #pragma vertex Vert
                #pragma fragment Frag
                #include ""Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl""
                static const float Strength = 0.45;
                struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };
                Varyings Vert(float3 positionOS : POSITION, float2 uv : TEXCOORD0) {
                    Varyings o; o.positionCS = TransformObjectToHClip(positionOS); o.uv = uv; return o;
                }
                float4 Frag(Varyings i) : SV_Target {
                    if (i.uv.x < 0.3) return float4(0.2,0.4,0.7,1);
                    return float4(i.uv,Strength,1);
                }
                ENDHLSL
              } }
            }", surface: true);
            var invalid = WhimShaderLabImport.Convert(template.Replace("HELPERS", "").Replace("BODY", "return 1;")
                .Replace("ZWrite Off", "ZWrite On"), Pulse);
            Check(!invalid.Ready && invalid.error.Contains("ZWrite"), "Unsupported fullscreen state stops conversion");

            try
            {
                var path = WhimShaderFunctions.PhysicalPath("Packages/com.unity.render-pipelines.universal/Editor/ShaderGraph/GraphTemplates/Fullscreen Basic URP.shadergraph");
                var loaded = WhimShaderApi.Clone(null, File.ReadAllText(path));
                try
                {
                    Check(WhimFullscreen.Target(loaded)?.fullscreenData != null, "Native settings restored before inspection");
                    string preview = WhimShaderRerouteNode.Generate(loaded, loaded.outputNode, GenerationMode.Preview,
                        "Hidden/WhimShader/FullscreenNativePreview").generatedShader;
                    Check(WhimFullscreenPreview.BindNativeBuffer(preview).Contains("_WhimCameraColor"), "Native buffer preview binding");
                }
                finally { DestroyImmediate(loaded.owner); }
                var imported = WhimShaderLabImport.Convert(File.ReadAllText(path), Pulse, "Assets/Fullscreen.shadergraph");
                Check(imported.Ready && imported.fullscreen, "URP Fullscreen Basic template " + imported.error);
                using var report = new WhimFullscreenPreview();
                var native = ShaderUtil.CreateShaderAsset(imported.generatedShader, false);
                var mat = new Material(native);
                var rt = RenderTexture.GetTemporary(128, 128, 0, RenderTextureFormat.ARGBHalf);
                try
                {
                    report.Draw(mat, new MaterialPropertyBlock(), rt);
                    Check(!ShaderUtil.ShaderHasError(native), "Native Sample Buffer compiles");
                    Capture(rt, "Native");
                }
                finally { RenderTexture.ReleaseTemporary(rt); DestroyImmediate(mat); DestroyImmediate(native); }
            }
            catch (Exception e) { Failure("Native", e); }

            try
            {
                string request = "{\"op\":\"create\",\"target\":\"Fullscreen\",\"path\":\"Assets/WhimScreen" + monitor +
                    ".whimshader\",\"dryRun\":true,\"nodes\":{\"source\":\"Blit Source\"}," +
                    "\"fragment\":{\"Color\":\"source.RGBA\",\"Alpha\":\"source.A\"}}";
                var output = WhimShaderApi.Parse(WhimShaderApi.Execute(request));
                Check((bool)output["success"], "Fullscreen API dry run " + (string)output["message"]);
            }
            catch (Exception e) { Failure("API", e); }

            void Capture(RenderTexture frame, string name)
            {
                var old = RenderTexture.active;
                var texture = new Texture2D(frame.width, frame.height, TextureFormat.RGBA32, false);
                try
                {
                    RenderTexture.active = frame;
                    texture.ReadPixels(new Rect(0, 0, frame.width, frame.height), 0, 0);
                    texture.Apply();
                    File.WriteAllBytes(Path.Combine(folder, name + ".png"), texture.EncodeToPNG());
                    Check(texture.GetPixels32().Select(p => p.r).Distinct().Count() > 8, name + " varied input");
                    var sun = texture.GetPixelBilinear(.68f, .65f);
                    var sky = texture.GetPixelBilinear(.16f, .84f);
                    Check(sun.r > sun.b && sky.b > sky.r, name + " full source extent and orientation");
                }
                finally { RenderTexture.active = old; DestroyImmediate(texture); }
            }
            try
            {
                Undo.ClearUndo(graphObject);
                DestroyImmediate(graphObject);
                var graph = WhimFullscreen.Create();
                graphObject = graph.owner;
                CreateGUI();
                await Task.Delay(200);
                SyncEdit();
                Pulse();
                var stacks = editor.graphView.Query<ContextView>().ToList();
                Check(stacks.Any(v => v.contextData.shaderStage == ShaderStage.Fragment && v.resolvedStyle.display != DisplayStyle.None) &&
                    stacks.All(v => v.contextData.shaderStage != ShaderStage.Vertex || v.resolvedStyle.display == DisplayStyle.None) &&
                    graph.vertexContext.blocks.Count == 0, "Fragment only");
                Check(rootVisualElement.Q("fullscreen-source") != null, "Isolated preview input");
                var data = WhimFullscreen.Target(graph).fullscreenData;
                var blit = graph.GetNodes<WhimBlitSourceNode>().Single();
                Capture(await PreviewService.DrawPassForValidation(), "Preview");
                Capture(await PreviewService.DrawPassForValidation(blit), "Node");
                await ValidateSceneInputs(graph, blit, folder, Check);
                data.depthWrite = true;
                WhimFullscreen.Sync(graph);
                Check(WhimFullscreenRequirements.Analyze(graph).HasFlag(WhimRendererInputs.DepthStencil), "Depth output requires an attachment");
                Check(graph.fragmentContext.blocks.Count == 3, "Optional depth block");
                data.depthWriteMode = FullscreenDepthWriteMode.Raw;
                WhimFullscreen.Sync(graph);
                var graphCopy = WhimShaderApi.Clone(graph);
                try
                {
                    Check(graphCopy.fragmentContext.blocks.Count(b => b.value.descriptor == FullscreenBlocks.rawDepth) == 1 &&
                        graphCopy.fragmentContext.blocks.Count == 3, "Depth encoding survives serialization");
                }
                finally { DestroyImmediate(graphCopy.owner); }
            }
            catch (Exception e) { Failure("Editor", e); }
            Pulse();
            if (failures.Count > 0) throw new InvalidOperationException(folder + "\n" + string.Join("\n", failures));
            return new { passed = true, checks, folder };
        }
    }
}
