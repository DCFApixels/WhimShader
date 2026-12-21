using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.ShaderGraph.Serialization;
using UnityEngine;

namespace DCFApixels.WhimShader
{
    public static partial class WhimShaderExpansionValidation
    {
        delegate void Fixture(WhimFunctionDraft draft, Action<GraphData, WhimShaderCustomFunctionNode> prepare,
            Action<GraphData, string> verify, bool history = false);

        static void CheckHybrid(Fixture test, ValidationMemoryGuard guard, Action<bool, string> check)
        {
            const string loop = "[unroll] for (int i = 0; i < 3; ++i) { x += In; y += x; }";
            test(new WhimFunctionDraft
            {
                code = "float x = In * 2.0;\r\nfloat y = 0.0;\r\n" + loop + "\r\nOut = saturate(x + y);"
            }, null, (graph, _) =>
            {
                var node = graph.GetNodes<WhimShaderCustomFunctionNode>().Single();
                var add = graph.GetNodes<AddNode>().Single();
                check(node.functionBody.Contains(loop) && !node.functionBody.Contains("saturate") &&
                    node.GetInputSlots<MaterialSlot>().Count() == 3 && node.GetOutputSlots<MaterialSlot>().Count() == 2 &&
                    graph.edges.Any(e => e.inputSlot.node == node && e.outputSlot.node is MultiplyNode) &&
                    graph.edges.Count(e => e.outputSlot.node == node && e.inputSlot.node == add) == 2 &&
                    graph.GetNodes<SaturateNode>().Single().GetInputNodeFromSlot(0) == add,
                    "One loop preserves both accumulators between native operations");
                guard.Check();
                var shader = WhimShaderSwitcherNode.Generate(graph, graph.outputNode, GenerationMode.ForReals,
                    "WhimShader/ExpandedLoop", true).generatedShader;
                check(shader.Contains("x += In;") && shader.Contains("Unity_Saturate"), "Mixed ShaderLab contains the loop and native math");
                try { UnityEngine.Object.DestroyImmediate(WhimShaderExpansion.Prepare(node).owner); }
                catch (FormatException e) when (e.Message.Contains("No part"))
                { check(true, "Expanding an unchanged residual stops without nesting it"); return; }
                throw new Exception("Residual loop expanded into another wrapper.");
            }, true);

            test(new WhimFunctionDraft
            {
                code = "float v = sin(In); float t; if (v != 0.0) t = 1.0 / v; else t = 0.0; Out = abs(t);"
            }, null, (graph, _) =>
            {
                var node = graph.GetNodes<WhimShaderCustomFunctionNode>().Single();
                check(node.functionBody.Contains("if (v != 0.0)") && node.functionBody.Contains("1.0 / v") &&
                    !graph.GetNodes<DivideNode>().Any() && !graph.GetNodes<BranchNode>().Any() &&
                    graph.GetNodes<SineNode>().Any() && graph.GetNodes<AbsoluteNode>().Any(),
                    "A guarded division stays inside the conditional");
            });

            test(new WhimFunctionDraft
            {
                code = "float v = abs(In); uint n = (uint)v; float k = (float)(n & 3u); Out = k + In;"
            }, null, (graph, _) =>
            {
                var node = graph.GetNodes<WhimShaderCustomFunctionNode>().Single();
                check(node.functionBody.Contains("uint n") && node.functionBody.Contains("n & 3u") &&
                    node.GetOutputSlots<MaterialSlot>().Count() == 1 && graph.GetNodes<AddNode>().Any(),
                    "Integer arithmetic stays local up to the float boundary");
            });

            test(new WhimFunctionDraft { code = "Out = saturate(mad(sin(In), In, 1.0));" }, null, (graph, _) =>
            {
                var node = graph.GetNodes<WhimShaderCustomFunctionNode>().Single();
                check(node.functionBody == "Out = mad(A, B, C);" && graph.GetNodes<SineNode>().Any() &&
                    graph.GetNodes<SaturateNode>().Any(), "Isolate a single intrinsic inside a larger expression");
            });

            test(new WhimFunctionDraft { code = "float s, c; sincos(In * 2.0, s, c); Out = s + c;" }, null, (graph, _) =>
            {
                var node = graph.GetNodes<WhimShaderCustomFunctionNode>().Single();
                check(node.functionBody == "sincos(Angle, Sine, Cosine);" && graph.GetNodes<MultiplyNode>().Any() &&
                    graph.edges.Count(e => e.outputSlot.node == node && e.inputSlot.node is AddNode) == 2,
                    "One sincos call exposes both results to the graph");
            });

            WhimFunctionDraft Entry(string name, string code = null, string file = null)
            {
                var draft = new WhimFunctionDraft
                {
                    mode = file == null ? WhimFunctionSource.Source : WhimFunctionSource.File, code = code,
                    fileGuid = file == null ? null : AssetDatabase.AssetPathToGUID(WhimSurfaceSubTarget.ShaderRoot + file),
                    entry = name, ports = new List<WhimFunctionPort>()
                };
                WhimShaderFunctions.DiscoverPorts(draft);
                return draft;
            }

            void RejectSource(string source, string expected)
            {
                guard.Check();
                var node = new WhimShaderCustomFunctionNode();
                node.ApplyUnchecked(Entry("Tone", source));
                try { WhimHlslBody.Expand(node, UnityEditor.ShaderGraph.Internal.Precision.Single); }
                catch (FormatException e) when (e.Message.Contains(expected))
                { check(true, "Source refused safely. " + expected); return; }
                throw new Exception("Unexpected Source expansion.");
            }
            RejectSource("#ifndef OTHER_VARIANT\nfloat Tone(float x) { return x * x; }\n#endif", "shader directives");
            RejectSource(@"float Foo(float x) { return x; }
float Foo(float2 x) { return x.x; }
float Tone(float x) { return Foo(x); }", "ambiguous HLSL overload");

            var source = Entry("Tone", @"float SquareValue(float a) { return a * a; }
void Adjust(inout float v, out float k) { k = SquareValue(v); v += 1.0; }
float Tone(float x) { float k; Adjust(x, k); return SquareValue(x) + k; }");
            test(source, (_, fn) => fn.FindInputSlot<Vector1MaterialSlot>(source.ports[0].id).value = 2, (graph, sink) =>
            {
                check(!graph.GetNodes<WhimShaderCustomFunctionNode>().Any() && graph.GetNodes<MultiplyNode>().Count() == 2 &&
                    Evaluate(graph, sink, null, 0).x == 13, "Source nested helpers keep independent scopes, return, out and inout");
            });

            var early = Entry("Shade", @"float Gate(float x) { if (x < 0.0) return -x; return x; }
float Shade(float x) { return saturate(Gate(sin(x))); }");
            test(early, null, (graph, _) =>
            {
                var node = graph.GetNodes<WhimShaderCustomFunctionNode>().Single();
                check(node.draft.mode == WhimFunctionSource.Source && node.appliedSource == early.code &&
                    node.draft.entry.StartsWith("Gate(") && graph.GetNodes<SineNode>().Any() && graph.GetNodes<SaturateNode>().Any(),
                    "Early return remains an editable Source helper with its definitions");
            });

            test(Entry("WhimTexHueLinear", file: "HdrColor.cginc"), null, (graph, _) =>
            {
                var node = graph.GetNodes<WhimShaderCustomFunctionNode>().Single();
                string guid = AssetDatabase.AssetPathToGUID(WhimSurfaceSubTarget.ShaderRoot + "HueGradient.cginc");
                check(node.draft.mode == WhimFunctionSource.File && !string.IsNullOrEmpty(guid) && node.appliedInclude == guid &&
                    node.draft.entry.StartsWith("WhimTexHue(") && graph.GetNodes<PowerNode>().Any() && graph.GetNodes<LerpNode>().Any(),
                    "File expands SpriteDecode and retains the included hue texture helper by GUID");
            });
        }

        static void CheckFragmentHistory(GraphData graph, string before, string after, ValidationMemoryGuard guard, Action<bool, string> check)
        {
            void Restore(string snapshot)
            {
                guard.Check();
                graph.ClearChanges();
                var next = new GraphData();
                MultiJson.Deserialize(next, snapshot);
                graph.owner.graphDataStore.Dispatch(new HandleUndoRedoAction { newGraphData = next });
                graph.ValidateGraph();
            }
            Restore(after);
            Restore(before);
            check(graph.GetNodes<WhimShaderCustomFunctionNode>().Single().functionBody.Contains("saturate(x + y)") &&
                !graph.GetNodes<SaturateNode>().Any(), "Undo returns the mixed graph to its single function");
            Restore(after);
            var fragment = graph.GetNodes<WhimShaderCustomFunctionNode>().Single();
            check(fragment.functionBody == fragment.draft.code && !fragment.codeExpanded &&
                graph.edges.Count(e => e.outputSlot.node == fragment) == 2 &&
                graph.edges.Count(e => e.inputSlot.node == fragment) == 3, "Redo restores fragment code, ports and all five links");
        }
    }
}
