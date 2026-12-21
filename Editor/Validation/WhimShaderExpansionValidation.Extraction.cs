using System;
using System.Linq;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.ShaderGraph.Serialization;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DCFApixels.WhimShader
{
    public static partial class WhimShaderExpansionValidation
    {
        static void CheckExtraction(ValidationMemoryGuard guard, Action<bool, string> check)
        {
            guard.Check();
            var graph = WhimShaderURP.CreateGraph();
            GraphData converted = null;
            try
            {
                var color = graph.GetNodes<BlockNode>().First(n => n.descriptor == WhimSurfaceBlocks.Color);
                var vertex = graph.GetNodes<BlockNode>().First(n => n.descriptor == BlockFields.VertexDescription.Position);
                var input = new Vector1Node();
                var add = new AddNode();
                var product = new MultiplyNode();
                var saturate = new SaturateNode();
                var other = new SineNode();
                var group = new GroupData("Tint", Vector2.zero);
                graph.CreateGroup(group);
                add.group = product.group = saturate.group = group;
                foreach (var n in new AbstractMaterialNode[] { input, add, product, saturate, other }) graph.AddNode(n, false);
                add.FindInputSlot<DynamicVectorMaterialSlot>(1).value = Vector4.one * .25f;
                graph.Connect(input.GetSlotReference(0), add.GetSlotReference(0));
                graph.Connect(input.GetSlotReference(0), product.GetSlotReference(1));
                graph.Connect(add.GetSlotReference(2), product.GetSlotReference(0));
                graph.Connect(product.GetSlotReference(2), saturate.GetSlotReference(0));
                graph.Connect(product.GetSlotReference(2), other.GetSlotReference(0));
                graph.Connect(saturate.GetSlotReference(1), color.GetSlotReference(0));
                graph.Connect(saturate.GetSlotReference(1), vertex.GetSlotReference(0));
                graph.ValidateGraph();

                string before = MultiJson.Serialize(graph);
                try
                {
                    var invalid = WhimShaderExtraction.Prepare(graph, new[] { add.objectId, saturate.objectId });
                    Object.DestroyImmediate(invalid.owner);
                    throw new Exception("Selection would have formed a self-dependency.");
                }
                catch (FormatException e) when (e.Message.Contains("cycle"))
                {
                    check(MultiJson.Serialize(graph) == before, "Non-contiguous selection refuses a cycle without editing the original graph");
                }
                guard.Check();
                converted = WhimShaderExtraction.Prepare(graph, new[] { saturate.objectId, product.objectId, add.objectId });
                var fn = converted.GetNodes<WhimShaderCustomFunctionNode>().Single();
                check(fn.draft.mode == WhimFunctionSource.Body && fn.group?.title == "Tint" && fn.draft.title == "Tint" &&
                    fn.draft.code.Contains("0.25") && !fn.draft.code.Contains("Unity_") && !fn.draft.code.Contains(input.objectId),
                    "Readable Body preserves group and numeric defaults independent of selection order");
                check(fn.GetInputSlots<MaterialSlot>().Count() == 1 && fn.GetOutputSlots<MaterialSlot>().Count() == 2 &&
                    converted.edges.Count(e => e.outputSlot.node == fn) == 3 &&
                    converted.edges.Single(e => e.inputSlot.node == fn).outputSlot.node.objectId == input.objectId,
                    "Shared input deduplicated and both results wired to three consumers");
                string after = MultiJson.Serialize(converted);
                check(before == MultiJson.Serialize(graph), "Extraction stages the full edit on a copy");
                guard.Check();
                var shader = WhimShaderSwitcherNode.Generate(converted, converted.outputNode, GenerationMode.ForReals,
                    "WhimShader/ExtractedFunction", true).generatedShader;
                check(shader.Contains(fn.functionName) && shader.Contains("saturate(") &&
                    shader.Contains("VertexDescriptionFunction") && shader.Contains("SurfaceDescriptionFunction"),
                    "Extracted helper participates in vertex and fragment generation");
                Object.DestroyImmediate(converted.owner);
                converted = null;

                void Restore(string json)
                {
                    guard.Check();
                    graph.ClearChanges();
                    var next = new GraphData();
                    MultiJson.Deserialize(next, json);
                    graph.owner.graphDataStore.Dispatch(new HandleUndoRedoAction { newGraphData = next });
                    graph.ValidateGraph();
                }
                Restore(after);
                Restore(before);
                check(!graph.GetNodes<WhimShaderCustomFunctionNode>().Any() &&
                    graph.GetNodes<MultiplyNode>().Single().objectId == product.objectId && graph.edges.Count() == 7,
                    "Undo restores all extracted node identities and seven wires");
                Restore(after);
                var restored = graph.GetNodes<WhimShaderCustomFunctionNode>().Single();
                check(restored.draft.code == fn.draft.code && graph.edges.Count() == 4 && restored.group?.title == "Tint",
                    "Redo restores function source, group and boundary connections");
                converted = WhimShaderExpansion.Prepare(restored);
                float error = 0f;
                foreach (float x in new[] { -.8f, -.1f, .2f, .5f, 1.5f })
                {
                    float actual = Evaluate(converted, color.objectId, input.objectId, x).x;
                    error = Mathf.Max(error, Mathf.Abs(actual - Mathf.Clamp01((x + .25f) * x)));
                }
                check(error <= 1e-5f, $"Extract and expand numerical roundtrip, five samples. Max error {error:G4}");
            }
            finally
            {
                if (converted != null) Object.DestroyImmediate(converted.owner);
                Object.DestroyImmediate(graph.owner);
            }

            void Single(AbstractMaterialNode original, int output, Action<GraphData, WhimShaderCustomFunctionNode> verify)
            {
                guard.Check();
                var graph = WhimShaderURP.CreateGraph();
                try
                {
                    var color = graph.GetNodes<BlockNode>().First(n => n.descriptor == WhimSurfaceBlocks.Color);
                    graph.AddNode(original, false);
                    graph.Connect(original.GetSlotReference(output), color.GetSlotReference(0));
                    graph.ValidateGraph();
                    var copy = WhimShaderExtraction.Prepare(graph, new[] { original.objectId });
                    try { verify(copy, copy.GetNodes<WhimShaderCustomFunctionNode>().Single()); }
                    finally { Object.DestroyImmediate(copy.owner); }
                }
                finally { Object.DestroyImmediate(graph.owner); }
            }
            Single(new CombineNode(), 5, (copy, fn) =>
            {
                check(fn.draft.mode == WhimFunctionSource.Source && fn.draft.code.Contains("Helper0") &&
                    fn.draft.ports.Single().type == "Float3" && fn.functionBody.Contains("Evaluate("),
                    "Multi-assignment node uses editable Source and exports only its used RGB output");
                guard.Check();
                var shader = WhimShaderSwitcherNode.Generate(copy, copy.outputNode, GenerationMode.ForReals,
                    "WhimShader/ExtractedSource", true).generatedShader;
                check(shader.Contains(fn.draft.entry.Split('(')[0]) && shader.Contains("Helper0"),
                    "Source entry and scoped helpers survive native ShaderLab generation");
            });
            Single(new SampleTexture2DNode(), SampleTexture2DNode.OutputSlotRGBAId, (copy, fn) =>
            {
                check(copy.GetNodes<UVNode>().Any() && copy.GetNodes<Texture2DAssetNode>().Any() &&
                    fn.draft.ports.Any(p => p.type == "Texture2D") && fn.draft.code.Contains("GetTransformedUV") &&
                    fn.draft.code.Contains("DecodeHDRSample") && !fn.draft.code.Contains("IN.uv"),
                    "Texture and implicit UV become explicit inputs with tiling and HDR decode intact");
                check(fn.GetOutputSlots<MaterialSlot>().Single().stageCapability == ShaderStageCapability.Fragment &&
                    !WhimShaderStages.Compatible(fn.GetOutputSlots<MaterialSlot>().Single(),
                        copy.GetNodes<BlockNode>().First(n => n.descriptor == BlockFields.VertexDescription.Position).FindInputSlot<MaterialSlot>(0)),
                    "Extracted fragment sampling cannot connect to a vertex block");
            });
        }
    }
}
