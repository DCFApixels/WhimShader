using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor.Graphing;
using UnityEditor.Graphing.Util;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.ShaderGraph.Internal;
using UnityEditor.ShaderGraph.Serialization;
using UnityEngine;
using DCFApixels.WhimShader.Vendor.UnityShaderParser.Common;
using DCFApixels.WhimShader.Vendor.UnityShaderParser.HLSL.PreProcessor;
using ParserConfig = DCFApixels.WhimShader.Vendor.UnityShaderParser.HLSL.HLSLParserConfig;
using LabConfig = DCFApixels.WhimShader.Vendor.UnityShaderParser.ShaderLab.ShaderLabParserConfig;
using Object = UnityEngine.Object;

namespace DCFApixels.WhimShader
{
    public static partial class WhimShaderExpansionValidation
    {
        // Model only. No windows, assets, GPU shaders or changes to Unity's Undo stack.
        public static object Run(string monitor)
        {
            using var guard = new ValidationMemoryGuard(monitor, 30);
            var checks = new List<string>();
            void Check(bool condition, string description)
            {
                guard.Check();
                if (!condition) throw new InvalidOperationException("Expansion: " + description);
                checks.Add(description);
            }
            var parser = InspectSources(guard, Check);
            var draft = new WhimFunctionDraft();
            WhimHlslBody Parse(string code)
            {
                draft.code = code;
                return WhimHlslBody.Parse(draft, Precision.Single);
            }
            void Reject(string code)
            {
                try { Parse(code); }
                catch (FormatException) { Check(true, "Refused " + code); return; }
                throw new InvalidOperationException("Unexpected expansion of " + code);
            }
            var plan = Parse("float x = In + 1; float y = x * In; x += 2; Out = x - y;");
            var args = plan.outputs[1].args;
            Check(args[0].op == "+" && args[1].op == "*" && args[0].args[0] == args[1].args[0],
                "Reassignment preserves the previous local and shares its calculation");
            var half = Parse("half x = (half)In; Out = x;").outputs[1];
            Check(half.op == "cast" && half.args[0].type.precision == Precision.Half, "Explicit precision boundaries");
            Reject("Out = 1 / 2;");
            Reject("Out = (In > 0 ? 1 : 2) / 2;");
            Check(Parse("float t = In > 0 ? 1 : 2; Out = t / 2;").outputs[1].op == "/",
                "Floating point assignment before division");
            Reject("if (In > 0) Out = In;");
            Reject("Out = In != 0 ? 1.0 / In : 0.0;");
            Reject("if (In > 0) Out = ddx(In); else Out = 0.0;");
            Reject("float2 t; t.x = In; Out = t.y;");
            Reject("float2 t = 0; t.xx = In; Out = t.x;");
            Reject("float2x2 t = float2x2(1,2,3,4); Out = mul(t,float3(1,2,3)).x;");
            Reject("Out = unknown(In);");
            Reject("float x; Out = x;");
            Reject("Out = In.y;");
            Reject("Out = In + ;");
            Reject("float x = In;");
            Reject("#include \"missing.hlsl\"\nOut = In;");
            Reject("Out = " + new string('(', 25) + "In" + new string(')', 25) + ";");

            var graph = WhimShaderURP.CreateGraph();
            GraphData candidate = null;
            try
            {
                var fn = new WhimShaderCustomFunctionNode();
                var root = graph.GetNodes<BlockNode>().First(n => n.descriptor == WhimSurfaceBlocks.Color);
                var vertex = graph.GetNodes<BlockNode>().First(n => n.descriptor == BlockFields.VertexDescription.Position);
                var input = new Vector1Node();
                var other = new SineNode();
                foreach (var node in new AbstractMaterialNode[] { input, other, fn }) graph.AddNode(node, false);
                graph.Connect(input.GetSlotReference(0), fn.GetSlotReference(0));
                graph.Connect(fn.GetSlotReference(1), root.GetSlotReference(0));
                graph.Connect(fn.GetSlotReference(1), vertex.GetSlotReference(0));
                guard.Check();
                candidate = WhimShaderExpansion.Prepare(fn);
                Check(candidate.edges.Count(e => e.outputSlot.node is Vector1Node) == 3 &&
                    !candidate.GetNodes<WhimShaderCustomFunctionNode>().Any(), "Identity and vertex/fragment fan-out");
                Object.DestroyImmediate(candidate.owner);
                candidate = null;

                void RefuseEdit(string description)
                {
                    string snapshot = MultiJson.Serialize(graph);
                    try { candidate = WhimShaderExpansion.Prepare(fn); }
                    catch (FormatException)
                    {
                        Check(snapshot == MultiJson.Serialize(graph), description);
                        return;
                    }
                    throw new InvalidOperationException(description);
                }
                fn.draft.code = "Out = sin(In);";
                RefuseEdit("Uncompiled changes retain draft, function and wires");
                fn.ApplyUnchecked(new WhimFunctionDraft { code = "Out = ddx(In);" });
                RefuseEdit("Fragment derivative cannot feed vertex");
                fn.ApplyUnchecked(new WhimFunctionDraft
                {
                    title = "Rim Light",
                    code = @"float3 n = normalize(Normal);
float3 v = normalize(ViewDirection);
float fresnel = 1.0 - saturate(dot(n, v));
$precision mask = pow(fresnel, In);
Out = lerp(BaseColor, RimColor, mask);
Mask = mask;",
                    ports = new List<WhimFunctionPort>
                    {
                        Input(0, "In", "Float"), Input(2, "Normal", "Float3"), Input(3, "ViewDirection", "Float3"),
                        Input(4, "BaseColor", "Float3"), Input(5, "RimColor", "Float3"),
                        Output(1, "Out", "Float3"), Output(6, "Mask", "Float")
                    }
                });
                fn.FindInputSlot<Vector3MaterialSlot>(2).value = Vector3.forward;
                fn.FindInputSlot<Vector3MaterialSlot>(3).value = new Vector3(.6f, 0, .8f);
                fn.FindInputSlot<Vector3MaterialSlot>(4).value = new Vector3(.4f, .5f, .6f);
                fn.FindInputSlot<Vector3MaterialSlot>(5).value = new Vector3(.1f, .2f, .9f);
                graph.Connect(fn.GetSlotReference(6), other.GetSlotReference(0));
                graph.ValidateGraph();
                string before = MultiJson.Serialize(graph);
                guard.Check();
                candidate = WhimShaderExpansion.Prepare(fn);
                Check(MultiJson.Serialize(graph) == before, "Staging leaves original intact");
                var group = candidate.groups.Single(g => g.title == "Rim Light");
                var members = candidate.GetNodes<AbstractMaterialNode>().Where(n => n.group == group).ToArray();
                Check(members.Length >= 10 && members.All(n => !n.previewExpanded) &&
                    members.Select(n => n.drawState.position.position).Distinct().Count() == members.Length, "Group, layout and collapsed previews");
                Check(candidate.GetNodes<NormalizeNode>().Count() == 2 && candidate.GetNodes<DotProductNode>().Count() == 1 &&
                    candidate.GetNodes<OneMinusNode>().Count() == 1, "Fresnel operations");
                Check(candidate.GetNodes<Vector3Node>().Any(n => n.FindInputSlot<Vector1MaterialSlot>(3).value == .9f),
                    "Non-connected vector default");
                Check(candidate.GetNodes<PowerNode>().Count() == 1 &&
                    candidate.edges.Count(e => e.outputSlot.node is PowerNode) == 2 &&
                    candidate.edges.Count(e => e.outputSlot.node is LerpNode && e.inputSlot.node is BlockNode) == 2 &&
                    candidate.edges.Any(e => e.outputSlot.node.objectId == input.objectId && e.inputSlot.node is PowerNode),
                    "Shared local, upstream wire, two output ports and multiple consumers");
                CheckRim(candidate, input.objectId, root.objectId, Check);
                var shader = WhimShaderSwitcherNode.Generate(candidate, candidate.outputNode, GenerationMode.ForReals,
                    "WhimShader/Expanded", true).generatedShader;
                Check(shader.Contains("VertexDescriptionFunction") && shader.Contains("SurfaceDescriptionFunction") &&
                    shader.Contains("Unity_Lerp") && !shader.Contains("WhimFunction_"), "Native ShaderLab generation");
                string after = MultiJson.Serialize(candidate);
                Object.DestroyImmediate(candidate.owner);
                candidate = null;
                void Restore(string json)
                {
                    graph.ClearChanges();
                    var next = new GraphData();
                    MultiJson.Deserialize(next, json);
                    graph.owner.graphDataStore.Dispatch(new HandleUndoRedoAction { newGraphData = next });
                    graph.ValidateGraph();
                    guard.Check();
                }
                Restore(after);
                Restore(before);
                Check(graph.GetNodes<WhimShaderCustomFunctionNode>().Single().draft.code.Contains("fresnel") &&
                    graph.GetNodes<WhimShaderCustomFunctionNode>().Single().FindInputSlot<Vector3MaterialSlot>(5).value.z == .9f &&
                    graph.edges.Count() == 4 && graph.groups.All(g => g.title != "Rim Light"), "Undo restores Body, defaults and edges");
                Restore(after);
                Check(!graph.GetNodes<WhimShaderCustomFunctionNode>().Any() &&
                    graph.edges.Count(e => e.outputSlot.node is PowerNode) == 2, "Redo restores expanded graph");
                CheckRim(graph, input.objectId, root.objectId, Check);
            }
            finally
            {
                if (candidate != null) Object.DestroyImmediate(candidate.owner);
                Object.DestroyImmediate(graph.owner);
            }
            var vectorGraph = WhimShaderURP.CreateGraph();
            try
            {
                var body = new WhimShaderCustomFunctionNode();
                body.ApplyUnchecked(new WhimFunctionDraft
                {
                    code = "const $precision2 uv = In.yx; Out = float4(uv, sin(uv.x), 1.0);",
                    ports = new List<WhimFunctionPort> { Input(0, "In", "Float2"), Output(1, "Out", "Float4") }
                });
                vectorGraph.AddNode(body, false);
                var result = WhimShaderExpansion.Prepare(body);
                try
                {
                    Check(result.GetNodes<SplitNode>().Count() == 1 && !result.GetNodes<SwizzleNode>().Any() &&
                        result.GetNodes<Vector4Node>().Count() == 1 && result.GetNodes<SineNode>().Count() == 1,
                        "Fold nested swizzles and share one Split across a mixed constructor");
                }
                finally { Object.DestroyImmediate(result.owner); }
            }
            finally { Object.DestroyImmediate(vectorGraph.owner); }
            CheckExtensions(guard, Check);
            CheckExtraction(guard, Check);
            CheckUnlitImport(guard, Check);
            return new { passed = true, count = checks.Count, checks, parser };
        }

        static WhimFunctionPort Input(int id, string name, string type) =>
            new() { id = id, name = name, type = type, direction = SlotType.Input };
        static WhimFunctionPort Output(int id, string name, string type) =>
            new() { id = id, name = name, type = type, direction = SlotType.Output };

        static List<string> InspectSources(ValidationMemoryGuard guard, Action<bool, string> check)
        {
            var report = new List<string>();
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(WhimSurfaceSubTarget.ShaderRoot + "WhimPreview.shader");
            string folder = Path.Combine(package.resolvedPath, "Shaders");
            foreach (var name in new[] { "WhimPreview.shader", "WhimHeightPreviewDisplay.shader" })
            {
                guard.Check();
                var text = File.ReadAllText(Path.Combine(folder, name));
                var shader = ShaderParser.ParseUnityShader(text, new LabConfig { ParseEmbeddedHLSL = false }, out var diagnostics);
                check(shader?.SubShaders?.Count > 0 && diagnostics.Count == 0, name + " ShaderLab structure");
                report.Add(name + " (ShaderLab only) OK");
            }
            // Parse the raw include files separately. Retain diagnostics on URP macros
            // without processing includes, reading user files or selecting a variant.
            foreach (var name in new[] { "WhimMetaPass.hlsl", "WhimForwardPass.hlsl", "WhimLighting.hlsl",
                "WhimLightingContext.hlsl", "WhimContextFromVaryings.hlsl", "WhimVaryings.hlsl" })
            {
                guard.Check();
                var text = File.ReadAllText(Path.Combine(folder, name));
                var config = new ParserConfig { PreProcessorMode = PreProcessorMode.DoNothing };
                var decls = ShaderParser.ParseTopLevelDeclarations(text, config, out var diagnostics, out _);
                report.Add($"{name} declarations={decls.Count} diagnostics={diagnostics.Count}" +
                    (diagnostics.Count == 0 ? "" : " " + diagnostics[0].Text));
            }
            return report;
        }
    }
}
