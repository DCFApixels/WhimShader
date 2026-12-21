using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Serialization;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DCFApixels.WhimShader
{
    public static partial class WhimShaderExpansionValidation
    {
        // CPU oracle for the small fixtures below. Follow native edges and read
        // actual node settings independently of the parser and its value objects.
        static Vector4 Evaluate(GraphData graph, string sink, string parameter, float x,
            Func<MaterialSlot, Func<int, Vector4>, Vector4?> fixture = null)
        {
            var cache = new Dictionary<MaterialSlot, Vector4>();
            Vector4 Read(AbstractMaterialNode node, int slot)
            {
                var input = node.FindInputSlot<MaterialSlot>(slot);
                var edge = graph.GetEdges(input.slotReference).SingleOrDefault();
                if (edge != null) return OutputValue(edge.outputSlot.slot);
                if (input is Vector1MaterialSlot scalar) return Vector4.one * scalar.value;
                throw new Exception($"Unexpected unconnected input {node.name}.{slot}");
            }

            Vector4 OutputValue(MaterialSlot slot)
            {
                var node = slot.owner;
                if (node.objectId == parameter) return Vector4.one * x;
                if (cache.TryGetValue(slot, out var saved)) return saved;
                Vector4 V(int input) => Read(node, input);
                float F(int input) => V(input).x;
                Vector4 Bool(bool value) => value ? Vector4.one : Vector4.zero;
                Vector4 Swizzle(string mask)
                {
                    var source = V(0);
                    Vector4 value = default;
                    for (int i = 0; i < mask.Length; ++i) value[i] = source["xyzw".IndexOf(mask[i])];
                    return mask.Length == 1 ? value.x * Vector4.one : value;
                }
                var result = fixture?.Invoke(slot, V) ?? node switch
                {
                    Vector1Node => V(1),
                    Vector2Node => new Vector4(F(1), F(2), 0, 0),
                    Vector3Node => new Vector4(F(1), F(2), F(3), 0),
                    Vector4Node => new Vector4(F(1), F(2), F(3), F(4)),
                    SplitNode => Vector4.one * V(0)[slot.id - 1],
                    CombineNode => new Vector4(F(0), F(1), F(2), F(3)),
                    SwizzleNode swizzle => Swizzle(swizzle.maskInput),
                    SineNode => Vector4.one * Mathf.Sin(F(0)),
                    NormalizeNode => V(0).normalized,
                    DotProductNode => Vector4.one * Vector4.Dot(V(0), V(1)),
                    SaturateNode => Vector4.one * Mathf.Clamp01(F(0)),
                    OneMinusNode => Vector4.one - V(0),
                    PowerNode => Vector4.one * Mathf.Pow(F(0), F(1)),
                    LerpNode => Vector4.LerpUnclamped(V(0), V(1), F(2)),
                    AddNode => V(0) + V(1),
                    SubtractNode => V(0) - V(1),
                    MultiplyNode => Vector4.Scale(V(0), V(1)),
                    NegateNode => -V(0),
                    BooleanNode b => Bool(b.m_Value),
                    NotNode => Bool(F(0) == 0),
                    OrNode => Bool(F(0) != 0 || F(1) != 0),
                    AndNode => Bool(F(0) != 0 && F(1) != 0),
                    BranchNode => F(0) != 0 ? V(1) : V(2),
                    ComparisonNode cmp => Bool(cmp.comparisonType switch
                    {
                        ComparisonType.Greater => F(0) > F(1), ComparisonType.GreaterOrEqual => F(0) >= F(1),
                        ComparisonType.Less => F(0) < F(1), ComparisonType.LessOrEqual => F(0) <= F(1),
                        ComparisonType.Equal => F(0) == F(1), ComparisonType.NotEqual => F(0) != F(1),
                        _ => throw new Exception("Unsupported comparison")
                    }),
                    _ => throw new Exception($"Unexpected test operation {node.name}")
                };
                if (fixture != null && node.concretePrecision == UnityEditor.ShaderGraph.Internal.ConcretePrecision.Half)
                    for (int i = 0; i < 4; ++i) result[i] = Mathf.HalfToFloat(Mathf.FloatToHalf(result[i]));
                cache[slot] = result;
                return result;
            }
            return Read(graph.GetNodeFromId(sink), 0);
        }

        static void CheckRim(GraphData graph, string parameter, string sink, Action<bool, string> check)
        {
            float error = 0;
            foreach (float power in new[] { .25f, 1f, 2f, 4f })
            {
                var expected = Vector3.LerpUnclamped(new Vector3(.4f, .5f, .6f), new Vector3(.1f, .2f, .9f), Mathf.Pow(1 - .8f, power));
                Vector3 actual = Evaluate(graph, sink, parameter, power);
                error = Mathf.Max(error, (actual - expected).magnitude);
            }
            check(error <= 1e-5f, $"CPU rim-light formula vs expanded edges, 4 inputs. Max error {error:G4}");
        }

        static void CheckExtensions(ValidationMemoryGuard guard, Action<bool, string> check)
        {
            // One graph at a time, no global Undo operations or preview managers.
            void Case(WhimFunctionDraft draft, Action<GraphData, WhimShaderCustomFunctionNode> prepare,
                Action<GraphData, string> verify, bool history = false)
            {
                guard.Check();
                var graph = WhimShaderURP.CreateGraph();
                try
                {
                    var fn = new WhimShaderCustomFunctionNode();
                    fn.ApplyUnchecked(draft);
                    graph.AddNode(fn, false);
                    prepare?.Invoke(graph, fn);
                    var sink = graph.GetNodes<BlockNode>().First(n => n.descriptor == WhimSurfaceBlocks.Color);
                    var link = graph.Connect(fn.GetSlotReference(draft.ports.First(p => p.direction == SlotType.Output).id), sink.GetSlotReference(0));
                    if (link == null) throw new Exception("Cannot connect the expansion fixture.");
                    graph.ValidateGraph();
                    string before = history ? MultiJson.Serialize(graph) : null;
                    guard.Check();
                    var expanded = WhimShaderExpansion.Prepare(fn);
                    try
                    {
                        guard.Check();
                        verify(expanded, sink.objectId);
                        if (history) CheckFragmentHistory(graph, before, MultiJson.Serialize(expanded), guard, check);
                    }
                    finally { Object.DestroyImmediate(expanded.owner); }
                }
                finally { Object.DestroyImmediate(graph.owner); }
            }

            CheckHybrid(Case, guard, check);
            string parameter = null;
            Case(new WhimFunctionDraft
            {
                code = @"float2 v = float2(In, In + 1.0);
v.xy = v.yx;
v.y *= 2.0;
bool inside = !(In < 0.0) && (In <= 1.0 || In == 2.0);
float t;
if (inside) { float k = v.x + v.y; t = k; } else { t = -v.x; }
Out = In != 0.0 ? t : 0.25;"
            }, (graph, fn) =>
            {
                var value = new Vector1Node();
                parameter = value.objectId;
                graph.AddNode(value, false);
                graph.Connect(value.GetSlotReference(0), fn.GetSlotReference(0));
            }, (graph, sink) =>
            {
                check(graph.GetNodes<BranchNode>().Count() == 2 && graph.GetNodes<AndNode>().Any() &&
                    graph.GetNodes<OrNode>().Any() && graph.GetNodes<NotNode>().Any(), "Logical predicates and two Branch nodes");
                float error = 0;
                foreach (float x in new[] { -3f, -.1f, 0f, .3f, 1f, 1.1f, 2f, 3f })
                {
                    float expected = x == 0 ? .25f : x >= 0 && (x <= 1 || x == 2) ? x + 1 + 2 * x : -(x + 1);
                    error = Mathf.Max(error, Mathf.Abs(Evaluate(graph, sink, parameter, x).x - expected));
                }
                check(error <= 1e-5f, $"CPU condition and simultaneous component writes, 8 inputs. Max error {error:G4}");
            });

            Case(new WhimFunctionDraft
            {
                title = "",
                code = "float4 t; t.xyz = In; Out.rgb = t.zyx; Out.a = Enable ? t.x : 0.0;",
                ports = new List<WhimFunctionPort> { Input(0, "In", "Float3"), Input(2, "Enable", "Boolean"), Output(1, "Out", "Float4") }
            }, (_, fn) =>
            {
                fn.FindInputSlot<Vector3MaterialSlot>(0).value = new Vector3(.1f, .2f, .4f);
                fn.FindInputSlot<BooleanMaterialSlot>(2).value = true;
            }, (graph, sink) =>
            {
                var actual = Evaluate(graph, sink, null, 0);
                check(graph.GetNodes<CombineNode>().Count() == 1 && graph.GetNodes<SplitNode>().Count() == 1 &&
                    actual == new Vector4(.4f, .2f, .1f, .1f), "Partial output writes and Boolean default");
                check(graph.groups.Any(g => g.title == "Custom Function"), "Empty title uses the compiled fallback name");
            });

            Case(new WhimFunctionDraft
            {
                code = "float2x2 m = float2x2(1.0, 2.0, 3.0, 4.0); Out = mul(transpose(m), In) + determinant(m);",
                ports = new List<WhimFunctionPort> { Input(0, "In", "Float2"), Output(1, "Out", "Float2") }
            }, null, (graph, _) =>
            {
                var matrix = graph.GetNodes<MatrixConstructionNode>().Single();
                var product = graph.GetNodes<MultiplyNode>().Single();
                Vector2 Row(int slot)
                {
                    var row = matrix.GetInputNodeFromSlot(slot);
                    return new Vector2(row.FindInputSlot<Vector1MaterialSlot>(1).value, row.FindInputSlot<Vector1MaterialSlot>(2).value);
                }
                check(Row(0) == new Vector2(1, 2) && Row(1) == new Vector2(3, 4), "Matrix literal order and row defaults");
                check(graph.GetNodes<MatrixDeterminantNode>().Any() && graph.GetNodes<MatrixTransposeNode>().Any() &&
                    product.GetInputNodeFromSlot(0) is MatrixTransposeNode &&
                    graph.edges.Count(e => e.outputSlot.node == matrix && e.outputSlot.slotId == MatrixConstructionNode.Output2x2SlotId) == 2,
                    "Row-major matrix construction, transpose, multiplication order and determinant");
            });
            foreach (int n in new[] { 3, 4 })
            {
                Case(new WhimFunctionDraft
                {
                    code = "Out = mul(M[0], M);",
                    ports = new List<WhimFunctionPort> { Input(0, "M", $"Matrix{n}x{n}"), Output(1, "Out", $"Float{n}") }
                }, null, (graph, _) =>
                {
                    check(graph.GetNodes<MatrixSplitNode>().Count() == 1 &&
                        graph.GetNodes<MultiplyNode>().Single().GetInputNodeFromSlot(0) is MatrixSplitNode,
                        $"Matrix {n}x{n} default and row-vector multiplication");
                });
            }

            Case(new WhimFunctionDraft
            {
                code = @"float4 c = SAMPLE_TEXTURE2D(Tex.tex, Tex.samplerstate, UV);
float4 d = SAMPLE_TEXTURE2D(Tex.tex, Tex.samplerstate, Tex.GetTransformedUV(UV));
Out = c + d + SAMPLE_TEXTURE2D_LOD(Tex.tex, S.samplerstate, UV, 2.0);",
                ports = new List<WhimFunctionPort>
                {
                    Input(0, "Tex", "Texture2D"), Input(2, "S", "SamplerState"), Input(3, "UV", "Float2"), Output(1, "Out", "Float4")
                }
            }, (graph, fn) =>
            {
                var tex = new Texture2DAssetNode();
                var sampler = new SamplerStateNode();
                graph.AddNode(tex, false); graph.AddNode(sampler, false);
                graph.Connect(tex.GetSlotReference(0), fn.GetSlotReference(0));
                graph.Connect(sampler.GetSlotReference(0), fn.GetSlotReference(2));
            }, (graph, _) =>
            {
                var nodes = graph.GetNodes<WhimShaderRawSampleNode>().ToArray();
                var regular = nodes.Single(n => n.mipSamplingMode == Texture2DMipSamplingMode.Standard && !n.transformUV);
                var lod = nodes.Single(n => n.mipSamplingMode == Texture2DMipSamplingMode.LOD);
                check(regular.GetInputNodeFromSlot(SampleTexture2DNode.TextureInputId) == lod.GetInputNodeFromSlot(SampleTexture2DNode.TextureInputId)
                    && lod.GetInputNodeFromSlot(SampleTexture2DNode.SamplerInput) is SamplerStateNode &&
                    lod.GetInputNodeFromSlot(SampleTexture2DNode.LodInput) is Vector1Node &&
                    lod.FindOutputSlot<MaterialSlot>(0).stageCapability == ShaderStageCapability.All &&
                    regular.FindOutputSlot<MaterialSlot>(0).stageCapability == ShaderStageCapability.Fragment, "Texture, sampler, LOD, stage constraints");
                var copy = WhimShaderApi.Clone(graph, MultiJson.Serialize(graph));
                try
                {
                    guard.Check();
                    var shader = WhimShaderSwitcherNode.Generate(copy, copy.outputNode, GenerationMode.ForReals, "WhimShader/ExpansionSamples", true).generatedShader;
                    var samples = shader.Split('\n').Where(s => s.Contains(" = SAMPLE_TEXTURE2D")).ToArray();
                    check(samples.Any(s => s.Contains(" = SAMPLE_TEXTURE2D(") && !s.Contains("GetTransformedUV")) &&
                        samples.Any(s => s.Contains(" = SAMPLE_TEXTURE2D_LOD(") && !s.Contains("GetTransformedUV")) &&
                        samples.Any(s => s.Contains(" = SAMPLE_TEXTURE2D(") && s.Contains("GetTransformedUV")),
                        "Texture roundtrip preserves raw UV, explicit Tiling/Offset and LOD");
                }
                finally { Object.DestroyImmediate(copy.owner); }
            });
        }
    }
}
