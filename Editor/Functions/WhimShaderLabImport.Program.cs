using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor.Graphing;
using UnityEditor.Rendering.Universal.ShaderGraph;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Internal;
using DCFApixels.WhimShader.Vendor.UnityShaderParser.Common;
using DCFApixels.WhimShader.Vendor.UnityShaderParser.HLSL.PreProcessor;
using H = DCFApixels.WhimShader.Vendor.UnityShaderParser.HLSL;

namespace DCFApixels.WhimShader
{
    internal sealed partial class WhimShaderLabImport
    {
        readonly List<(string id, string title)> stages = new();
        readonly Dictionary<string, H.StructTypeNode> structs = new();
        readonly Dictionary<string, SlotReference> sources = new();
        readonly Dictionary<string, (SlotReference source, int width)> varyings = new();
        string code;
        string Text(H.HLSLSyntaxNode node) => node.GetCodeInSourceText(code).Trim();
        static string Semantic(H.VariableDeclaratorNode d)
        {
            string semantic = d.Qualifiers.OfType<H.SemanticNode>().SingleOrDefault()?.Name.Identifier.ToUpperInvariant();
            return semantic is "TEXCOORD" or "COLOR" ? semantic + "0" : semantic;
        }
        static int FieldWidth(string type, string semantic) =>
            (type == "uint" && semantic is "SV_VERTEXID" or "SV_INSTANCEID") ||
            (type == "bool" && semantic == "SV_ISFRONTFACE") ? 1 : Width(type);
        static int Width(string type) => type switch
        {
            "float" or "half" => 1, "float2" or "half2" => 2,
            "float3" or "half3" => 3, "float4" or "half4" => 4,
            _ => throw new FormatException("Unsupported stage field type " + type)
        };
        static string VectorType(int width) => width == 1 ? "Float" : "Float" + width;
        static bool Uses(string text, string name) => Regex.IsMatch(text, @"\b" + Regex.Escape(name) + @"\b");
        static string ReplaceName(string text, string name, string value) =>
            Regex.Replace(text, @"\b" + Regex.Escape(name).Replace(@"\.", @"\s*\.\s*") + @"\b", _ => value);

        void ReadProgram(string program, string path, Func<string, string> readInclude)
        {
            string vertex = null, fragment = null;
            code = new Includes(report, readInclude).Expand(program, path, out var pragmas, lightingFlags);
            if (Regex.IsMatch(code, @"\bWSI_\w+"))
                throw new FormatException("Expected HLSL without the reserved WSI_ prefix.");
            var lighting = new HashSet<string>();
            foreach (string pragma in pragmas)
            {
                var words = Regex.Split(pragma.Trim(), @"\s+");
                if (words.Length == 2 && words[0] == "vertex" && vertex == null) vertex = words[1];
                else if (words.Length == 2 && words[0] == "fragment" && fragment == null) fragment = words[1];
                else if (words[0] == "target") report.review.Add("Shader target is selected by URP.");
                else if (current.groups.Any(g => g.pragma == string.Join(" ", words))) continue;
                else if (LightingPragma(words))
                {
                    foreach (string word in words.Skip(1).Where(w => w != "_" && w != "__"))
                        lighting.Add(word == "_FORWARD_PLUS" ? "_CLUSTER_LIGHT_LOOP" : word);
                }
                else throw new FormatException($"Unsupported #pragma {pragma}. Resolve shader variants before import.");
            }
            if (vertex == null || fragment == null) throw new FormatException("Both #pragma vertex and #pragma fragment are required.");
            if (report.fullscreen && vertex != "Vert")
                throw new FormatException("Fullscreen import expects Blit.hlsl's Vert entry.");
            if (!report.fullscreen && (Uses(code, "UniversalFragmentPBR") || Uses(code, "GetMainLight")))
            {
                var variants = new WhimLightingVariants { imported = true, enabled = lighting.OrderBy(s => s).ToArray() };
                if (current.custom == null) WhimCustomPass.Target(graph).lightingVariants = variants;
                else current.custom.lightingVariants = variants;
                report.converted.Add(current.Title + "Match Source Lighting · " +
                    (lighting.Count == 0 ? "base variant" : string.Join(", ", variants.enabled)));
            }
            code = Regex.Replace(code, @"\bCBUFFER_START\s*\(\s*UnityPerMaterial\s*\)|\bCBUFFER_END\b", " ");
            code = Regex.Replace(code, @"\b(SurfaceData|InputData)\s+(\w+)\s*;\s*ZERO_INITIALIZE\s*\(\s*\1\s*,\s*\2\s*\)\s*;",
                "$1 $2 = ($1)0;");
            code = Regex.Replace(code, @"\b(?:TEXTURE2D|SAMPLER)\s*\(\s*\w+\s*\)\s*;", " ");
            code = Regex.Replace(code, @"\bfixed([1-4]?)\b", "half$1");
            code = Regex.Replace(code, @"\b(?:UNITY_VERTEX_INPUT_INSTANCE_ID|UNITY_VERTEX_OUTPUT_STEREO)\b", " ");
            code = Regex.Replace(code, @"\bUNITY_(?:SETUP_INSTANCE_ID|INITIALIZE_VERTEX_OUTPUT_STEREO|SETUP_STEREO_EYE_INDEX_POST_VERTEX)\s*\(\s*\w+\s*\)\s*;", " ");
            if (code.Length > 65536) throw new FormatException("Program exceeds 64 KiB.");
            int depth = 0;
            foreach (char c in code)
            {
                if (c is '(' or '{' or '[') depth++;
                if (c is ')' or '}' or ']') depth--;
                if (depth < 0 || depth > 48) throw new FormatException("Invalid or excessive HLSL nesting.");
            }
            constants.Clear();
            var declarations = ShaderParser.ParseTopLevelDeclarations(code,
                new H.HLSLParserConfig { PreProcessorMode = PreProcessorMode.DoNothing }, out var errors, out _);
            if (errors.Count != 0) throw new FormatException("HLSL parsing failed. " + errors[0].Text);
            var functions = declarations.OfType<H.FunctionDefinitionNode>().ToArray();
            foreach (var declaration in declarations)
            {
                switch (declaration)
                {
                    case H.StructDefinitionNode s: structs.Add(s.StructType.Name.GetName(), s.StructType); break;
                    case H.FunctionDefinitionNode: break;
                    case H.VariableDeclarationStatementNode globals:
                        if (ReadConstant(globals)) break;
                        foreach (var d in globals.Declarators)
                        {
                            string uniform = d.Name.Identifier;
                            if (this.declarations.ContainsKey(uniform) || IsTextureCompanion(uniform)) continue;
                            throw new FormatException($"Global {uniform} needs an explicit ShaderLab property or local declaration.");
                        }
                        break;
                    default: throw new FormatException($"Unsupported HLSL declaration at program line {declaration.Span.Start.Line}.");
                }
            }
            H.FunctionDefinitionNode Find(string name) => functions.SingleOrDefault(f => f.Name.GetName() == name)
                ?? throw new FormatException("Entry function not found: " + name);
            var vert = report.fullscreen ? null : Find(vertex);
            if (report.fullscreen && functions.Any(f => f.Name.GetName() == vertex))
                throw new FormatException("Custom vertex transformations require manual fullscreen conversion.");
            var frag = Find(fragment);
            var helpers = functions.Where(f => f != vert && f != frag).ToArray();
            if (helpers.Any(h => Uses(Text(h.Body), "UniversalFragmentPBR")))
                throw new FormatException("Move UniversalFragmentPBR to the fragment entry to expose its surface inputs.");
            var shared = string.Join("\n", declarations.Where(d => d is not H.FunctionDefinitionNode || d != vert && d != frag).Select(Text));
            if (vert != null) BindVariantStage("V" + Text(vert) + shared, () => Vertex(vert, helpers));
            BindVariantStage("F" + Text(frag) + shared + string.Join(",", lightingFlags.OrderBy(s => s)), () => Fragment(frag, helpers));
        }

        bool IsTextureCompanion(string name) => properties.Any(p => p.Value is Texture2DShaderProperty &&
            (name == p.Key + "_ST" || name == "sampler" + p.Key));

        IEnumerable<(string name, string semantic, int width)> Fields(string type, string instance)
        {
            if (!structs.TryGetValue(type, out var definition))
            {
                if (type is "appdata_base" or "appdata_img" or "appdata_tan" or "appdata_full")
                {
                    yield return (instance + ".vertex", "POSITION", 4);
                    yield return (instance + ".texcoord", "TEXCOORD0", type == "appdata_img" ? 2 : 4);
                    if (type != "appdata_img") yield return (instance + ".normal", "NORMAL", 3);
                    if (type is "appdata_tan" or "appdata_full") yield return (instance + ".tangent", "TANGENT", 4);
                    if (type == "appdata_full")
                    {
                        yield return (instance + ".color", "COLOR0", 4);
                        for (int i = 1; i < 4; i++) yield return (instance + ".texcoord" + i, "TEXCOORD" + i, 4);
                    }
                    yield break;
                }
                throw new FormatException("Missing HLSL struct " + type);
            }
            foreach (var field in definition.Fields)
            foreach (var d in field.Declarators)
            {
                if (field.Modifiers.Count != 0 || d.ArrayRanks.Count != 0)
                    throw new FormatException("Unsupported interpolation modifier or array on " + d.Name.Identifier);
                string semantic = Semantic(d);
                yield return (instance + "." + d.Name.Identifier, semantic, FieldWidth(Text(field.Kind), semantic));
            }
        }

        IEnumerable<(string name, string semantic, int width)> Inputs(H.FunctionDefinitionNode f)
        {
            foreach (var parameter in f.Parameters)
            {
                var variable = parameter.Declarator;
                string type = Text(parameter.ParamType), name = variable.Name.Identifier;
                if (Semantic(variable) is string semantic) yield return (name, semantic, FieldWidth(type, semantic));
                else foreach (var field in Fields(type, name)) yield return field;
            }
        }

        static H.ReturnStatementNode Result(H.FunctionDefinitionNode f)
        {
            if (f.Body.Statements.LastOrDefault() is not H.ReturnStatementNode ret || ret.Expression == null)
                throw new FormatException(f.Name.GetName() + " needs a final return value.");
            return ret;
        }

        void Vertex(H.FunctionDefinitionNode f, H.FunctionDefinitionNode[] helpers)
        {
            var stage = new Stage(current.Title + "Vertex · " + f.Name.GetName());
            string result = Text(Result(f).Expression);
            var body = new List<string>();
            string type = Text(f.ReturnType);
            var dest = new List<(string name, string semantic, int width)>();
            if (f.Semantic != null) dest.Add(("", f.Semantic.Name.Identifier.ToUpperInvariant(), 4));
            else
            {
                if (!Regex.IsMatch(result, @"^\w+$")) throw new FormatException("Return a named vertex output structure.");
                dest.AddRange(Fields(type, result));
            }
            var position = dest.SingleOrDefault(v => v.semantic is "SV_POSITION" or "POSITION");
            if (position.name == null) throw new FormatException("Vertex output needs SV_POSITION.");
            string projection = f.Semantic == null ? null : result;
            var meshPositions = new Dictionary<string, string>();
            foreach (var statement in f.Body.Statements.Take(f.Body.Statements.Count - 1))
            {
                if (statement is H.VariableDeclarationStatementNode d && Text(d.Kind) == type && f.Semantic == null &&
                    d.Declarators.Count == 1 && d.Declarators[0].Name.Identifier == result)
                {
                    if (d.Declarators[0].Initializer != null &&
                        !Regex.IsMatch(Text(d), @"=\s*\(\s*" + Regex.Escape(type) + @"\s*\)\s*0\s*;"))
                        throw new FormatException("Unsupported initial vertex output value.");
                    continue;
                }
                if (statement is H.VariableDeclarationStatementNode pos && Text(pos.Kind) == "VertexPositionInputs" &&
                    pos.Declarators.Count == 1 && pos.Declarators[0].Initializer is H.ValueInitializerNode
                    { Expression: H.FunctionCallExpressionNode init } && init.Name.GetName() == "GetVertexPositionInputs" &&
                    init.Arguments.Count == 1)
                {
                    string local = "WSI_MeshPosition" + meshPositions.Count;
                    meshPositions.Add(pos.Declarators[0].Name.Identifier, local);
                    body.Add("float3 " + local + " = " + Text(init.Arguments[0]) + ";");
                    continue;
                }
                if (statement is H.ExpressionStatementNode { Expression: H.AssignmentExpressionNode a } &&
                    Regex.Replace(Text(a.Left), @"\s", "") == position.name)
                {
                    if (projection != null || a.Operator != H.OperatorKind.Assignment)
                        throw new FormatException("Only one clip-space projection is supported.");
                    projection = Text(a.Right);
                    foreach (var pair in meshPositions)
                        if (Compact(projection) == pair.Key + ".positionCS")
                            projection = "TransformObjectToHClip(" + pair.Value + ")";
                    body.Add("WSI_Position = " + ObjectPosition(projection) + ";");
                }
                else body.Add(Text(statement));
            }
            if (projection == null) throw new FormatException("Missing clip-space projection.");
            if (f.Semantic != null) body.Add("WSI_Position = " + ObjectPosition(projection) + ";");
            stage.body = string.Join("\n", body);
            foreach (var pair in meshPositions)
            {
                stage.body = ReplaceName(stage.body, pair.Key + ".positionWS", "TransformObjectToWorld(" + pair.Value + ")");
                if (Uses(stage.body, pair.Key)) throw new FormatException("Only positionCS and positionWS are supported for VertexPositionInputs.");
            }
            stage.Output("WSI_Position", 3, Block(BlockFields.VertexDescription.Position));
            foreach (var output in dest.Where(v => v.name != position.name))
            {
                if (output.semantic == null || !Regex.IsMatch(output.semantic, @"^(TEXCOORD|COLOR)\d*$"))
                    throw new FormatException("Unsupported varying " + output.name);
                if (!varyingBlocks.TryGetValue(output.semantic, out var block))
                {
                    block = new BlockNode();
                    block.InitCustomDefault();
                    block.customName = current.Prefix + output.semantic;
                    block.customWidth = (BlockNode.CustomBlockType)output.width;
                    graph.AddBlock(block, graph.vertexContext, -1);
                    var reader = new CustomInterpolatorNode();
                    reader.ConnectToCustomBlock(block);
                    graph.AddNode(reader);
                    varyingBlocks.Add(output.semantic, block);
                    varyings.Add(output.semantic, (reader.GetSlotReference(0), output.width));
                    report.converted.Add($"{output.semantic} · {VectorType(output.width)} custom interpolator");
                }
                else if (varyings[output.semantic].width != output.width)
                    throw report.SuggestBake("Varying " + output.semantic + " changes width. Use Bake Variant.");
                stage.body = ReplaceName(stage.body, output.name, block.customName);
                stage.Output(block.customName, output.width, block);
            }
            if (f.Semantic == null && Uses(stage.body, result))
                throw new FormatException("An unsupported access to the vertex output remains.");
            BindInputs(stage, f, true);
            Emit(stage, helpers);
        }

        static string ObjectPosition(string projection)
        {
            var m = Regex.Match(projection, @"^(?:TransformObjectToHClip|UnityObjectToClipPos|mul\s*\(\s*UNITY_MATRIX_MVP\s*,)\s*(.*)$", RegexOptions.Singleline);
            if (!m.Success) throw new FormatException("Use TransformObjectToHClip, UnityObjectToClipPos or mul(UNITY_MATRIX_MVP, …).");
            string argument = projection.StartsWith("mul", StringComparison.Ordinal)
                ? "(" + m.Groups[1].Value : m.Groups[1].Value;
            if (!argument.StartsWith("(") || !argument.EndsWith(")"))
                throw new FormatException("Unsupported vertex projection.");
            int depth = 0;
            for (int i = 0; i < argument.Length; i++)
            {
                if (argument[i] == '(') depth++;
                if (argument[i] == ')' && --depth == 0 && i != argument.Length - 1)
                    throw new FormatException("Clip-space edits require manual conversion.");
            }
            return argument + ".xyz";
        }

        string FragmentBody(H.FunctionDefinitionNode f, Stage stage)
        {
            string color = Text(Result(f).Expression);
            string type = Text(f.ReturnType);
            string EmitReturn(string expression)
            {
                string rgba = Width(type) == 3 ? "float4(WSI_Result, 1.0)" : "WSI_Result";
                return type + " WSI_Result = " + expression + ";\nWSI_RGBA = " + rgba + ";";
            }
            int guards = 0;
            var body = new List<string>();
            var tests = new List<string>();
            string threshold = null;
            foreach (var statement in f.Body.Statements.Take(f.Body.Statements.Count - 1))
            {
                H.ExpressionNode value, cutoff;
                string reject;
                if (statement is H.IfStatementNode { ElseClause: null } guard &&
                    SingleReturn(guard.Body) is { Expression: { } early })
                {
                    if (++guards > 8) throw new FormatException("Too many early color returns.");
                    body.Add("if (" + Text(guard.Condition) + ") {\n" + EmitReturn(Text(early)) + "\n} else {");
                    continue;
                }
                if (statement is H.ExpressionStatementNode { Expression: H.FunctionCallExpressionNode call } &&
                    call.Name.GetName() == "clip" && call.Arguments.Count == 1)
                {
                    value = call.Arguments[0];
                    cutoff = null;
                    if (value is H.BinaryExpressionNode { Operator: H.OperatorKind.Minus } sub)
                    { value = sub.Left; cutoff = sub.Right; }
                    reject = "(" + Text(call.Arguments[0]) + ") < 0.0";
                }
                else if (statement is H.IfStatementNode { ElseClause: null } branch &&
                    (branch.Body is H.DiscardStatementNode || branch.Body is H.BlockNode b &&
                        b.Statements.Count == 1 && b.Statements[0] is H.DiscardStatementNode))
                {
                    value = cutoff = null;
                    if (branch.Condition is H.BinaryExpressionNode { Operator: H.OperatorKind.LessThan } less)
                    { value = less.Left; cutoff = less.Right; }
                    reject = Text(branch.Condition);
                }
                else { body.Add(Text(statement)); continue; }

                string alpha = value == null ? "" : Regex.Replace(Text(value), @"\s", "");
                bool final = statement == f.Body.Statements[f.Body.Statements.Count - 2];
                if (tests.Count == 0 && final && cutoff != null && Regex.IsMatch(color, @"^\w+$") &&
                    (alpha == color + ".a" || alpha == color + ".w"))
                    threshold = Text(cutoff);
                else
                {
                    string name = "WSI_Reject" + tests.Count;
                    body.Add("float " + name + " = (" + reject + ") ? 1.0 : 0.0;");
                    tests.Add(name + " > 0.5");
                }
            }
            // The Shader Graph port is single precision. Preserve the entry's
            // return conversion before subsequent alpha and color operations.
            body.Add(EmitReturn(color));
            if (guards > 0)
            {
                if (tests.Count > 0 || threshold != null)
                    throw new FormatException("Combining early returns and clipping requires manual conversion.");
                body.Add(new string('}', guards));
                report.converted.Add("Early color returns → guarded fragment branches");
            }
            if (tests.Count != 0)
            {
                // Keep the original alpha for blending. The native alpha test
                // compares it with a threshold on the appropriate side of it.
                threshold = "WSI_RGBA.a + ((" + string.Join(" || ", tests) + ") ? 1.0 : -1.0)";
                report.review.Add("Conditional discard uses a binary mask. Check alpha-to-coverage when using MSAA.");
            }
            if (threshold != null)
            {
                if (report.fullscreen) throw new FormatException("Fullscreen clipping requires manual conversion.");
                graph.activeTargets.OfType<UniversalTarget>().Single().alphaClip = true;
                WhimSurfaceSubTarget.SyncOutputs(graph);
                body.Add("WSI_Threshold = " + threshold + ";");
                stage.Output("WSI_Threshold", 1, Block(BlockFields.SurfaceDescription.AlphaClipThreshold));
                report.converted.Add("Alpha Clipping · Alpha Clip Threshold");
            }
            return string.Join("\n", body);
        }

        void Fragment(H.FunctionDefinitionNode f, H.FunctionDefinitionNode[] helpers)
        {
            if (f.Semantic == null || !Regex.IsMatch(f.Semantic.Name.Identifier, @"^(SV_Target|COLOR)0?$", RegexOptions.IgnoreCase))
                throw new FormatException("Expected one fragment color output (SV_Target).");
            int width = Width(Text(f.ReturnType));
            if (width is not (3 or 4)) throw new FormatException("Return a three- or four-component fragment color.");
            if (width == 3) report.review.Add("Three-component fragment colors are imported with Alpha = 1.");
            if (Uses(Text(f.Body), "UniversalFragmentPBR"))
            {
                if (report.fullscreen) throw new FormatException("PBR shading requires a surface target.");
                LitFragment(f, helpers);
                return;
            }
            var stage = new Stage(current.Title + "Fragment · " + f.Name.GetName());
            var split = new SplitNode();
            graph.AddNode(split);
            stage.Output("WSI_RGBA", 4, Block(report.fullscreen ? BlockFields.SurfaceDescription.BaseColor : WhimSurfaceBlocks.Color), split);
            stage.body = FragmentBody(f, stage);
            if (report.fullscreen) BindBlitInputs(stage, f);
            else
            {
                BindMainLight(stage);
                BindInputs(stage, f, false);
            }
            current.outputs.Add(Block(BlockFields.SurfaceDescription.Alpha), split.GetSlotReference(4));
            Emit(stage, helpers);
        }
    }
}
