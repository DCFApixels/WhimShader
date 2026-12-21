using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.Graphing;
using UnityEditor.Rendering.Universal.ShaderGraph;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Internal;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DCFApixels.WhimShader
{
    public static partial class WhimShaderExpansionValidation
    {
        // Independent reference for Demo/Waves. Supply mesh inputs and the
        // texture lookup at the graph boundary, then follow the reopened edges.
        static void CheckWaveMath(GraphData graph, Action<bool, string> check)
        {
            var position = graph.GetNodes<BlockNode>().Single(b => b.descriptor == BlockFields.VertexDescription.Position);
            var color = graph.GetNodes<BlockNode>().Single(b => b.descriptor == WhimSurfaceBlocks.Color);
            var alpha = graph.GetNodes<BlockNode>().Single(b => b.descriptor == BlockFields.SurfaceDescription.Alpha);
            var interpolator = graph.GetNodes<CustomInterpolatorNode>().Single();
            var uvBlock = interpolator.e_targetBlockNode;
            var transform = graph.GetNodes<SplitTextureTransformNode>().Single();
            var sample = graph.GetNodes<WhimShaderRawSampleNode>().Single();
            bool MainTex(AbstractMaterialNode n, int port) =>
                n.GetInputNodeFromSlot(port) is PropertyNode p && p.property.referenceName == "_MainTex";
            check(MainTex(transform, 0) && MainTex(sample, SampleTexture2DNode.TextureInputId) &&
                graph.GetNodes<WhimRawColorPropertyNode>().Single().property.referenceName == "_Tint" &&
                graph.GetNodes<SwizzleNode>().Any(n => n.concretePrecision == ConcretePrecision.Half),
                "Raw HDR uniform, half conversion and the texture shared by UV transform and sample survive import");

            Vector4 st = new(.7f, .8f, .13f, .07f);
            Vector4[] coords = { new(.02f,.23f,0,0), new(.81f,.3f,0,0), new(.47f,.94f,0,0) };
            Vector4 weights = new(.25f, .6f, .15f, 0); // perspective-correct weights at one fragment
            float geometryError = 0, uvError = 0, colorError = 0;
            static float Half(float x) => Mathf.HalfToFloat(Mathf.FloatToHalf(x));
            foreach (var linear in new[] { false, true })
            foreach (var time in new[] { -.75f, 0f, 1.9f })
            {
                Vector4 vertex = default, uv = default, interpolated = default;
                float Decode(float x) => linear ? Mathf.GammaToLinearSpace(x) : x;
                Vector4? Inputs(MaterialSlot slot, Func<int, Vector4> input)
                {
                    switch (slot.owner)
                    {
                        case TimeNode when slot.id == TimeNode.OutputSlotId: return time * Vector4.one;
                        case UVNode texcoord when (int)texcoord.uvChannel == 0: return uv;
                        case PositionNode pos when pos.spacePopup.selectedEntry == (int)CoordinateSpace.Object: return vertex;
                        case PropertyNode p when p.property is Vector1ShaderProperty g: return g.value * Vector4.one;
                        case WhimRawColorPropertyNode hdr: return (Vector4)((ColorShaderProperty)hdr.property).value;
                        case SplitTextureTransformNode when slot.id == 1: return new Vector4(st.x, st.y, 0, 0);
                        case SplitTextureTransformNode when slot.id == 2: return new Vector4(st.z, st.w, 0, 0);
                        case CustomInterpolatorNode reader when reader == interpolator: return interpolated;
                        case WhimShaderRawSampleNode raw when !raw.transformUV:
                            var at = input(SampleTexture2DNode.UVInput);
                            var rgba = new Vector4(Decode(at.x), Decode(at.y), Decode(.43f), 1 - at.x);
                            return slot.id == SampleTexture2DNode.OutputSlotRGBAId ? rgba :
                                Vector4.one * rgba[slot.id - SampleTexture2DNode.OutputSlotRId];
                        default: return null;
                    }
                }
                Vector4 Run(BlockNode block) => Evaluate(graph, block.objectId, null, 0, Inputs);
                Vector2 referenceUV = default;
                for (int i = 0; i < 3; i++)
                {
                    vertex = new Vector4(i * .4f, i - .25f, -.3f, 1);
                    uv = coords[i];
                    Vector3 expected = new(vertex.x, vertex.y + Mathf.Sin(time) * .7f, vertex.z);
                    geometryError = Mathf.Max(geometryError, ((Vector3)Run(position) - expected).magnitude);
                    referenceUV += new Vector2(uv.x * st.x + st.z, uv.y * st.y + st.w) * weights[i];
                    interpolated += Run(uvBlock) * weights[i];
                }
                uvError = Mathf.Max(uvError, (referenceUV - (Vector2)interpolated).magnitude);
                var expectedColor = new Vector4(Half(Half(Decode(referenceUV.x)) * .7f),
                    Half(Half(Decode(referenceUV.y)) * .25f * .7f), Half(Half(Decode(.43f)) * .4f * .7f),
                    Half(Half(1 - referenceUV.x) * .7f));
                var actual = Run(color);
                actual.w = Run(alpha).x;
                colorError = Mathf.Max(colorError, (actual - expectedColor).magnitude);
            }
            check(geometryError < 1e-5f && uvError < 1e-5f && colorError < .001f,
                $"CPU Waves reference vs reopened graph, 18 vertices and 6 fragments, Gamma/Linear. Max errors XYZ {geometryError:G4}, UV {uvError:G4}, RGBA {colorError:G4}");
        }

        static void CheckUnlitFeatures(Action pulse, Action<bool, string> check)
        {
            var files = new Dictionary<string, string>
            {
                ["Assets/Shaders/Shared/Color.hlsl"] = @"#ifndef COLOR_INCLUDED
#define COLOR_INCLUDED
#include ""Gain.cginc""
float4 Shade(float4 x) {return ScaleColor(x) * _Tint;}
#endif",
                ["Assets/Shaders/Shared/Gain.cginc"] = @"#define ENABLE_GAIN 1
#define APPLY_GAIN(x) ((x) * _Gain)
#if defined(ENABLE_GAIN) && ENABLE_GAIN
float4 ScaleColor(float4 c) {return APPLY_GAIN(c);}
#else
#include ""NotUsed.hlsl""
#endif"
            };
            string Read(string path) => files.TryGetValue(path, out var text) ? text : null;
            WhimShaderLabImport.Report Import(string shader) =>
                WhimShaderLabImport.Convert(shader, pulse, "Assets/Shaders/Demo.shader", Read);
            const string aux = @"Pass { Name ""Depth"" Tags { ""LightMode""=""DepthOnly"" }
 HLSLPROGRAM
 #pragma vertex unused
 #pragma fragment unused
 ENDHLSL
 }";
            const string entry = "return color * _Tint * _Gain;";
            string extended = Waves.Replace("Pass {", aux + "\n Pass { Name \"Main\" Tags { \"LightMode\"=\"UniversalForward\" }")
                .Replace("struct Attributes", "#include \"Shared/Color.hlsl\"\n struct Attributes")
                .Replace(entry, "float4 shaded = Shade(color); clip(shaded.a - 0.25); return shaded;");
            var report = Import(extended);
            if (!report.Ready) throw new Exception(report.Summary());
            check(report.dependencies.Count == 2 && report.review.Any(s => s.Contains("DepthOnly")) &&
                report.converted.Any(s => s.Contains("Main")) && WhimShaderLabImport.DependenciesMatch(report, Read),
                "Forward pass selected, DepthOnly reported, active nested HLSL and CG include snapshots verified");
            files["Assets/Shaders/Shared/Gain.cginc"] += "\n// revision";
            check(!WhimShaderLabImport.DependenciesMatch(report, Read), "Include edits invalidate the reviewed graph");
            var graph = WhimShaderApi.Clone(null, report.json);
            try
            {
                check(!graph.GetNodes<WhimShaderCustomFunctionNode>().Any() &&
                    graph.GetNodes<MultiplyNode>().Count() >= 3, "Nested helpers, property captures and function macros become graph arithmetic. " + string.Join(", ", report.retained));
                var threshold = graph.GetNodes<BlockNode>().Single(b => b.descriptor == BlockFields.SurfaceDescription.AlphaClipThreshold);
                check(graph.activeTargets.OfType<UniversalTarget>().Single().alphaClip &&
                    Evaluate(graph, threshold.objectId, null, 0).x == .25f, "clip(alpha - cutoff) restores the exact Alpha Clip Threshold");
                CheckWaveMath(graph, check);
            }
            finally { Object.DestroyImmediate(graph.owner); }

            var discard = Import(Waves.Replace(entry, "if (color.a < 0.5) { discard; } return color;"));
            if (!discard.Ready) throw new Exception(discard.Summary());
            var cutout = WhimShaderApi.Clone(null, discard.json);
            try
            {
                var threshold = cutout.GetNodes<BlockNode>().Single(b => b.descriptor == BlockFields.SurfaceDescription.AlphaClipThreshold);
                var alpha = cutout.GetNodes<BlockNode>().Single(b => b.descriptor == BlockFields.SurfaceDescription.Alpha);
                foreach (float a in new[] { .25f, .5f, .75f })
                {
                    Vector4? Source(MaterialSlot slot, Func<int, Vector4> _) => slot.owner is WhimShaderRawSampleNode ? Vector4.one * a : (Vector4?)null;
                    float value = Evaluate(cutout, alpha.objectId, null, 0, Source).x;
                    float cutoff = Evaluate(cutout, threshold.objectId, null, 0, Source).x;
                    check(value == a && (value < cutoff) == (a < .5f), "discard boundary and original alpha at " + a);
                }
            }
            finally { Object.DestroyImmediate(cutout.owner); }

            string tangent = Waves.Replace("positionOS:POSITION;", "positionOS:POSITION; float4 tangent:TANGENT;")
                .Replace("v.positionOS.xyz;", "v.positionOS.xyz + v.tangent.xyz;");
            var semantics = Import(tangent);
            check(semantics.Ready && semantics.json.Contains("TangentVectorNode"), "TANGENT.xyz uses object-space Tangent Vector. " + semantics.error);
            var ids = Import(Waves.Replace("vert(Attributes v)", "vert(Attributes v, uint vid:SV_VertexID, uint iid:SV_InstanceID)")
                .Replace("p.y +=", "p.x += (vid + iid) * 0.001; p.y +=")
                .Replace("frag(Varyings i)", "frag(Varyings i, bool front:SV_IsFrontFace)")
                .Replace(entry, "if (!front) discard; return color;"));
            check(ids.Ready && ids.json.Contains("VertexIDNode") && ids.json.Contains("InstanceIDNode") &&
                ids.json.Contains("IsFrontFaceNode"), "Vertex ID, Instance ID and front face are sourced from native nodes. " + ids.error);
            var ambiguous = Import(Waves.Replace("Pass {", aux.Replace("DepthOnly", "SRPDefaultUnlit") + "\n Pass {"));
            check(!ambiguous.Ready && ambiguous.error.Contains("Ambiguous"), "Ambiguous color passes rejected");
            var missing = Import(extended.Replace("Shared/Color.hlsl", "Missing.hlsl"));
            check(!missing.Ready && missing.error.Contains("Missing.hlsl"), "Missing active include reports its path");
            var escape = Import(extended.Replace("Shared/Color.hlsl", "../../Secret.hlsl"));
            check(!escape.Ready && escape.error.Contains("Invalid project include"), "Include cannot escape Assets");
            files["Assets/Shaders/Shared/Color.hlsl"] = "#include \"Color.hlsl\"\n";
            var cycle = Import(extended);
            check(!cycle.Ready && cycle.error.Contains("recursion"), "Recursive include stops before graph generation");
            var malformed = Import(Waves.Replace("struct Attributes", "#define TWICE(x) x+x\nTWICE(\nstruct Attributes"));
            check(!malformed.Ready && malformed.error.Contains("Unclosed macro"), "Malformed macro invocation terminates with a diagnostic");
        }
    }
}
