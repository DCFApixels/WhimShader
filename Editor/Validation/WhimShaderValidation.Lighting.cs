using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DCFApixels.WhimShader
{
    public static partial class WhimShaderValidation
    {
        // The two nodes expose opposite directions by URP convention. Any
        // disagreement produces nonzero emission, even on a fully shadowed metal.
        static UnityPBRNode LightingProbe(GraphData graph)
        {
            var pbr = graph.GetNodes<UnityPBRNode>().Single();
            var lighting = new SceneLightingNode();
            var ray = new MainLightDirectionNode();
            var sum = new AddNode();
            var error = new AbsoluteNode();
            graph.AddNode(lighting);
            graph.AddNode(ray);
            graph.AddNode(sum);
            graph.AddNode(error);
            graph.Connect(lighting.GetSlotReference(1), sum.GetSlotReference(0));
            graph.Connect(ray.GetSlotReference(0), sum.GetSlotReference(1));
            graph.Connect(sum.GetSlotReference(2), error.GetSlotReference(0));
            graph.Connect(error.GetSlotReference(1), pbr.GetSlotReference(UnityPBRNode.EmissionSlot));
            graph.ValidateGraph();
            AssertNoGraphErrors(graph, "Lighting preview");
            return pbr;
        }

        static void ValidateLightingSources(ValidationMemoryGuard guard)
        {
            var graph = WhimShaderURP.CreateGraph();
            try
            {
                var pbr = LightingProbe(graph);
                if (Vector3.Dot(WhimShaderPreviewLighting.ToLight, Vector3.back) <= 0)
                    throw new Exception("Preview key light is behind the sphere.");
                foreach (var root in new AbstractMaterialNode[] { pbr, graph.outputNode })
                {
                    guard?.Check();
                    string raw = WhimShaderSwitcherNode.Generate(graph, root, GenerationMode.Preview,
                        "Hidden/WhimShader/Validation/LightingSource", humanReadable: true).generatedShader;
                    string source = WhimShaderPreviewSource.Prepare(raw, root, null);
                    if (source == raw || !source.Contains("IN.WorldSpaceViewDirection") ||
                        !source.Contains("WhimUnityPBR(") || !source.Contains("WhimSceneLighting("))
                        throw new Exception("Lighting preview lost the view direction or native main light adapter.");
                    if (root == pbr && !WhimShaderPreviewSource.Prepare(raw, root, UnityPBRNode.ColorSlot)
                        .Contains("IN.WorldSpaceViewDirection"))
                        throw new Exception("Explicit output preview lost the view direction.");
                }
            }
            finally { Object.DestroyImmediate(graph.owner); }
        }

        // One node shader and one small sphere. Do not open a graph window or
        // compile the full URP pass set for this preview regression.
        public static object CheckLighting(string monitor)
        {
            const int size = 96;
            using var guard = new ValidationMemoryGuard(monitor, 30);
            using var renderer = new WhimPreviewRenderer();
            var previous = RenderTexture.active;
            bool previousAsync = ShaderUtil.allowAsyncCompilation;
            var graph = WhimShaderURP.CreateGraph();
            Material material = null;
            Shader shader = null;
            RenderTexture raw = null;
            Texture2D pixels = null;
            try
            {
                var pbr = LightingProbe(graph);
                var generated = WhimShaderSwitcherNode.Generate(graph, pbr, GenerationMode.Preview,
                    "Hidden/WhimShader/Validation/Lighting");
                guard.Check();
                ShaderUtil.allowAsyncCompilation = false;
                var source = WhimShaderPreviewSource.Prepare(generated.generatedShader, pbr, null);
                shader = ShaderUtil.CreateShaderAsset(source, false);
                shader.hideFlags = HideFlags.HideAndDontSave;
                material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                ShaderUtil.CompilePass(material, 0, true);
                if (ShaderUtil.ShaderHasError(shader))
                    throw new Exception(string.Join("\n", ShaderUtil.GetShaderMessages(shader).Select(m => m.message)));
                guard.Check();
                var properties = new WhimShaderPreviewProperties();
                raw = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
                pixels = new Texture2D(size, size, TextureFormat.RGBA32, false, true) { hideFlags = HideFlags.HideAndDontSave };

                void Draw()
                {
                    guard.Check();
                    properties.Rebuild(graph, generated.temporaryBlocks);
                    properties.SetTime(0);
                    renderer.RenderMaterial(material, properties.Block, WhimShaderPreviewMode.ThreeD, raw, false);
                    RenderTexture.active = raw;
                    pixels.ReadPixels(new Rect(0, 0, size, size), 0, 0, false);
                    pixels.Apply(false, false);
                    RenderTexture.active = previous;
                    guard.Check();
                }

                Draw();
                float center = pixels.GetPixel(size / 2, size / 2).g;
                float shadow = pixels.GetPixel(72, 24).g;
                if (center <= shadow + .03f)
                    throw new Exception($"PBR center is not lit. Center {center}, shadow {shadow}.");
                var folder = Path.GetFullPath("Temp/WhimShader/Previews");
                Directory.CreateDirectory(folder);
                var standard = Path.Combine(folder, $"lighting-{monitor}.png");
                File.WriteAllBytes(standard, pixels.EncodeToPNG());

                // A white metal has no diffuse term. A light or eye vector facing
                // the wrong hemisphere leaves the front of this sphere black.
                pbr.FindInputSlot<ColorRGBMaterialSlot>(UnityPBRNode.BaseColorSlot).value = Vector3.one;
                pbr.FindInputSlot<Vector1MaterialSlot>(UnityPBRNode.MetallicSlot).value = 1;
                Draw();
                var dark = pixels.GetPixel(72, 24);
                if (dark.maxColorComponent > .03f)
                    throw new Exception($"PBR shadow received light or the two direction outputs disagree: {dark}.");
                var colors = pixels.GetPixels32();
                int peak = 0;
                for (int i = 1; i < colors.Length; i++)
                    if (colors[i].g > colors[peak].g) peak = i;
                int x = peak % size, y = peak / size;
                if (colors[peak].g < 180 || x >= size / 2 || y <= size / 2 ||
                    Vector2.Distance(new Vector2(x, y), Vector2.one * (size / 2f)) > size * .39f)
                    throw new Exception($"Expected a front-facing upper-left highlight, got {colors[peak].g} at ({x},{y}).");

                var metal = Path.Combine(folder, $"metal-{monitor}.png");
                File.WriteAllBytes(metal, pixels.EncodeToPNG());
                return new { passed = true, center, shadow, peak = colors[peak].g, x, y, standard, metal };
            }
            finally
            {
                ShaderUtil.allowAsyncCompilation = previousAsync;
                RenderTexture.active = previous;
                if (pixels != null) Object.DestroyImmediate(pixels);
                if (raw != null) RenderTexture.ReleaseTemporary(raw);
                if (material != null) Object.DestroyImmediate(material);
                if (shader != null) Object.DestroyImmediate(shader);
                Object.DestroyImmediate(graph.owner);
            }
        }
    }
}
