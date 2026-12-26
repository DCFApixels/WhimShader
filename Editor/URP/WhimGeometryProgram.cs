using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;

namespace DCFApixels.WhimShader
{
    // Pass layout is fixed before Shader Graph walks the selected blocks.
    // Follow the same switches here, without mutating the original wires.
    internal sealed class WhimGeometryProgram
    {
        internal static WhimGeometryStageNode Active(GraphData graph, WhimShaderPassSwitchNode.Choice pass)
        {
            if (graph == null) return null;
            var position = graph.vertexContext.blocks.Select(b => b.value)
                .FirstOrDefault(b => b.descriptor == BlockFields.VertexDescription.Position);
            var visited = new HashSet<AbstractMaterialNode>();
            WhimGeometryStageNode found = null;
            bool duplicate = false;
            Visit(position);
            if (duplicate) found.Report("Only one Geometry Stage can feed Position per pass. Combine generators with Merge.");
            return duplicate ? null : found;

            void Visit(AbstractMaterialNode node)
            {
                if (node == null || !visited.Add(node)) return;
                if (node is WhimGeometryStageNode stage && stage.FindInputSlot<MaterialSlot>(1).isConnected)
                {
                    if (found != null) duplicate = true;
                    found = stage;
                }
                if (node is WhimShaderPassSwitchNode choice)
                    Visit(choice.GetInputNodeFromSlot(choice.Selected(pass)));
                else
                    foreach (var input in node.GetInputSlots<MaterialSlot>())
                        if (input.isConnected && input is not WhimGeometrySlot) Visit(node.GetInputNodeFromSlot(input.id));
            }
        }

        internal static void Configure(ref PassDescriptor pass, GraphData graph, WhimShaderPassSwitchNode.Choice choice)
        {
            var active = Active(graph, choice);
            if (active == null || !active.ValidProgram()) return;
            // A second stage can be reachable via another vertex block. Only
            // the instance on this pass's Position path may emit instructions.
            pass.defines = new DefineCollection(pass.defines);
            pass.defines.Add(new KeywordDescriptor { referenceName = active.Define,
                type = KeywordType.Boolean, definition = KeywordDefinition.Predefined }, 1);
            var pragmas = new PragmaCollection();
            foreach (var item in pass.pragmas)
            {
                var pragma = item.descriptor;
                if (pragma.value.StartsWith("vertex ")) pragma = Pragma.Vertex("WhimGeometryVertex");
                if (pragma.value is "target 2.0" or "target 2.5" or "target 3.0" or "target 3.5" or "target 4.0")
                    pragma = Pragma.Target(ShaderModel.Target45);
                pragmas.Add(pragma, item.fieldConditions);
            }
            pass.pragmas = pragmas.Add(new PragmaDescriptor { value = "require geometry" })
                .Add(Pragma.Geometry("WhimGeometryMain"));
            pass.requiredFields = WhimSurfaceSubTarget.MergeFields(pass.requiredFields, new FieldCollection {
                StructFields.Attributes.normalOS, StructFields.Attributes.tangentOS, StructFields.Attributes.uv0,
                StructFields.Attributes.color
            });
            // The forward template is shared with custom passes. Do not append to its collections.
            var includes = new IncludeCollection();
            foreach (var item in pass.includes)
                includes.AddInternal(item.guid, item.path, item.location, item.fieldConditions, item.shouldIncludeWithPragmas);
            includes.Add(WhimSurfaceSubTarget.ShaderRoot + "WhimGeometryContext.hlsl", IncludeLocation.Pregraph);
            includes.Add(WhimSurfaceSubTarget.ShaderRoot + "WhimGeometry.hlsl", IncludeLocation.Postgraph);
            pass.includes = includes;
        }

        internal const int MaxVertices = 24;
        readonly WhimPrimitive primitive;
        readonly WhimStream stream;
        readonly ShaderStringBuilder builder;
        readonly GenerationMode mode;
        int visits;

        WhimGeometryProgram(WhimPrimitive primitive, WhimStream stream, ShaderStringBuilder builder, GenerationMode mode)
        {
            this.primitive = primitive;
            this.stream = stream;
            this.builder = builder;
            this.mode = mode;
        }

        internal static void Build(WhimGeometryStageNode stage, ShaderStringBuilder builder, GenerationMode mode)
        {
            int count = stage.Primitive switch { WhimPrimitive.Point => 1, WhimPrimitive.Line => 2, _ => 3 };
            int copies = (int)stage.Copies;
            builder?.AppendLine($"#if defined({stage.Define})");
            builder?.AppendLine($"#define WHIM_INPUT {stage.Primitive.ToString().ToLowerInvariant()}");
            builder?.AppendLine($"#define WHIM_COUNT {count}");
            builder?.AppendLine($"#define WHIM_STREAM {stage.Stream.ToString().Replace("Strip", "")}Stream");
            builder?.AppendLine($"#define WHIM_COPIES {copies}");
            builder?.AppendLine("if (whimBuilding) {");
            int maximum = new WhimGeometryProgram(stage.Primitive, stage.Stream, builder, mode).Compile(stage, 1, copies);
            builder?.AppendLine("}");
            builder?.AppendLine($"#define WHIM_MAX_VERTICES {maximum}");
            builder?.AppendLine("#endif");
        }

        internal static int Measure(WhimGeometrySlot input)
            => new WhimGeometryProgram(input.primitive, input.stream, null, GenerationMode.ForReals)
                .Compile(input.owner, input.id, (int)input.copies);

        internal static void Validate(WhimGeometrySlot input)
        {
            if (input.owner.GetInputNodeFromSlot(input.id) is not WhimCommandNode) return;
            try
            {
                Measure(input);
            }
            catch (InvalidOperationException error)
            {
                input.owner.owner.AddValidationError(input.owner.objectId, input.displayName + ": " + error.Message,
                    UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error);
            }
        }

        int Compile(AbstractMaterialNode root, int slot, int copies)
        {
            if (copies < 1 || copies > 8) throw new InvalidOperationException("Geometry Stage requires 1 to 8 copies.");
            int maximum = Emit(root, slot) * copies;
            if (maximum == 0) throw new InvalidOperationException("Connect a generator to Geometry Stage.");
            if (maximum > MaxVertices)
                throw new InvalidOperationException($"Geometry Stage would emit {maximum} vertices. Limit is {MaxVertices} per primitive including copies.");
            return maximum;
        }

        // Return the worst-case vertex count even when no code is requested (live validation).
        int Emit(AbstractMaterialNode parent, int slot)
        {
            if (parent.GetInputNodeFromSlot(slot) is not WhimCommandNode node) return 0;
            if (++visits > 128) throw new InvalidOperationException("Geometry program exceeds 128 expanded commands.");
            string Value(int id) => builder == null ? "" : node.GetSlotValue(id, mode);
            void Line(string text) => builder?.AppendLine(text);
            int Input(int id = 1) => Emit(node, id);
            void Require(WhimStream stream)
            {
                if (this.stream != stream) throw new InvalidOperationException($"{node.name} requires {stream} output.");
            }
            int Add(string function, int vertices, int last)
            {
                Require(node is WhimAddLineNode ? WhimStream.LineStrip : WhimStream.TriangleStrip);
                int previous = Input();
                Line("WhimGeoRestart();");
                if (builder != null)
                    Line($"WhimGeo{function}({string.Join(", ", Enumerable.Range(2, last - 1).Select(Value))});");
                Line("WhimGeoRestart();");
                return previous + vertices;
            }

            switch (node)
            {
                case WhimAddVertexNode:
                    int total = Input();
                    Line($"WhimGeoPush({Value(2)}, {Value(3)}, {Value(4)}, {Value(5)});");
                    return total + 1;
                case WhimAddTriangleNode: return Add("Triangle", 3, 4);
                case WhimAddQuadNode: return Add("Quad", 4, 5);
                case WhimAddLineNode: return Add("Line", 2, 3);
                case WhimAddBillboardNode: return Add("Billboard", 4, 3);
                case WhimAddRibbonNode: return Add("Ribbon", 8, 7);
                case WhimAddBoxNode: return Add("Box", 24, 3);
                case WhimRestartStripNode:
                    int before = Input();
                    Line("WhimGeoRestart();");
                    return before;
                case WhimMergeNode:
                    int a = Input();
                    Line("WhimGeoRestart();");
                    return a + Input(2);
                case WhimGeometryBranchNode:
                    Line($"if (({Value(3)}) > 0) {{");
                    int yes = Input();
                    Line("} else {");
                    int no = Input(2);
                    Line("}");
                    return Math.Max(yes, no);
                case WhimTransformGeometryNode:
                    Line("{ uint firstVertex = whimCount;");
                    int transformed = Input();
                    Line($"WhimGeoTransform(firstVertex, {Value(2)}, {Value(3)}, {Value(4)}); }}");
                    return transformed;
                case WhimSubdivideNode:
                case WhimExtrudeNode:
                    Require(WhimStream.TriangleStrip);
                    Line("{ uint firstVertex = whimCount;");
                    if (node.GetInputNodeFromSlot(1) != null)
                    {
                        if (Input() != 3) throw new InvalidOperationException($"{node.name} takes one triangle.");
                    }
                    else
                    {
                        if (primitive != WhimPrimitive.Triangle)
                            throw new InvalidOperationException($"{node.name} needs a triangle input.");
                        Line("WhimGeoSourceTriangle();");
                    }
                    Line("if (whimCount == firstVertex + 3) {");
                    Line(node is WhimExtrudeNode ? $"WhimGeoExtrude(firstVertex, {Value(2)});" : "WhimGeoSubdivide(firstVertex);");
                    Line("} }");
                    return node is WhimExtrudeNode ? 18 : 12;
                default: throw new InvalidOperationException("Unsupported geometry command " + node.name);
            }
        }
    }
}
