using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor.Rendering.Universal.ShaderGraph;
using UnityEditor.ShaderGraph;
using H = DCFApixels.WhimShader.Vendor.UnityShaderParser.HLSL;

namespace DCFApixels.WhimShader
{
    internal sealed partial class WhimShaderLabImport
    {
        static readonly string[] LightingFlags = { "_SPECULAR_SETUP", "_CLEARCOAT", "_CLEARCOATMAP",
            "_SPECULARHIGHLIGHTS_OFF", "_ENVIRONMENTREFLECTIONS_OFF", "_RECEIVE_SHADOWS_OFF" };
        readonly HashSet<string> lightingFlags = new();

        static bool LightingPragma(string[] words) =>
            words.Length > 1 && (words[0] is "multi_compile" or "multi_compile_fragment" or "multi_compile_vertex") &&
            words.Skip(1).All(w => w is "_" or "__" or "_FORWARD_PLUS" || WhimLightingVariants.Supported(w));

        // Only lower field reads. A Light passed by reference or a custom shadow lookup
        // must not silently become a different light query.
        void BindMainLight(Stage stage, string shadow = null)
        {
            if (!Uses(stage.body, "GetMainLight")) return;
            // The zero-argument overload doesn't sample the shadow map.
            const string direct = @"GetMainLight\s*\(\s*\)";
            string lookup = direct;
            if (shadow != null)
            {
                string coord = Regex.Escape(shadow).Replace(@"\.", @"\s*\.\s*");
                lookup = @"GetMainLight\s*\(\s*(?:" + coord + @")?\s*\)";
            }
            var names = new List<string>();
            var unshadowed = new List<string> { direct };
            stage.body = Regex.Replace(stage.body, @"\bLight\s+(\w+)\s*=\s*(" + lookup + @")\s*;", m =>
            {
                names.Add(m.Groups[1].Value);
                if (Compact(m.Groups[2].Value) == "GetMainLight()") unshadowed.Add(m.Groups[1].Value);
                return "";
            });
            stage.body = Regex.Replace(stage.body, @"\b(?:" + string.Join("|", unshadowed) + @")\s*\.\s*shadowAttenuation\b", "1.0");
            string access = @"\b(?:" + lookup + string.Concat(names.Select(n => "|" + n)) + @")\s*\.\s*";
            foreach (var (field, id, width) in new[] { ("direction", 1, 3), ("color", 2, 3),
                ("distanceAttenuation", 3, 1), ("shadowAttenuation", 4, 1) })
            {
                string port = "WSI_Main_" + field;
                string rewritten = Regex.Replace(stage.body, access + field + @"\b", port);
                if (stage.body == rewritten) continue;
                stage.body = rewritten;
                var light = Source("fragment:mainLight", () => new SceneLightingNode()).node;
                stage.Input(port, VectorType(width), light.GetSlotReference(id));
                report.converted.Add("GetMainLight()." + field + " → Scene Lighting");
                if (id == 4) report.review.Add("Scene Lighting uses the URP shadow and AO context for attenuation.");
            }
            if (names.Any(n => Uses(stage.body, n)) || Uses(stage.body, "GetMainLight"))
                throw new FormatException("Use GetMainLight() and read direction, color, distanceAttenuation or shadowAttenuation.");
        }

        static readonly (string name, int slot, int width)[] SurfaceFields =
        {
            ("albedo", UnityPBRNode.BaseColorSlot, 3),
            ("metallic", UnityPBRNode.MetallicSlot, 1),
            ("specular", UnityPBRNode.SpecularSlot, 3),
            ("smoothness", UnityPBRNode.SmoothnessSlot, 1),
            ("occlusion", UnityPBRNode.OcclusionSlot, 1),
            ("emission", UnityPBRNode.EmissionSlot, 3),
            ("alpha", -1, 1),
            ("clearCoatMask", UnityPBRNode.CoatMaskSlot, 1),
            ("clearCoatSmoothness", UnityPBRNode.CoatSmoothnessSlot, 1),
            ("normalTS", -2, 3)
        };

        static string Compact(string text) => Regex.Replace(text, @"\s+", "");

        void LitFragment(H.FunctionDefinitionNode f, H.FunctionDefinitionNode[] helpers)
        {
            var statements = f.Body.Statements;
            var result = Result(f);
            H.FunctionCallExpressionNode call = result.Expression as H.FunctionCallExpressionNode;
            int end = statements.Count - 1;
            // A named return is equivalent only when the result isn't changed after lighting.
            if (end > 0 && statements[end - 1] is H.VariableDeclarationStatementNode decl &&
                decl.Declarators.Count == 1 && decl.Declarators[0].Name.Identifier == Text(result.Expression) &&
                decl.Declarators[0].Initializer is H.ValueInitializerNode { Expression: H.FunctionCallExpressionNode value })
            {
                call = value;
                end--;
            }
            if (call == null || call.Name.GetName() != "UniversalFragmentPBR" || call.Arguments.Count is not (2 or 8))
                throw new FormatException("Return UniversalFragmentPBR(input, surface) or its eight-argument overload directly. Move post-lighting edits into graph nodes.");

            string input = Text(call.Arguments[0]);
            string surface = call.Arguments.Count == 2 ? Text(call.Arguments[1]) : null;
            var pbr = new UnityPBRNode
            {
                specularWorkflow = lightingFlags.Contains("_SPECULAR_SETUP"),
                clearCoat = lightingFlags.Contains("_CLEARCOAT") || lightingFlags.Contains("_CLEARCOATMAP"),
                highlights = !lightingFlags.Contains("_SPECULARHIGHLIGHTS_OFF"),
                reflections = !lightingFlags.Contains("_ENVIRONMENTREFLECTIONS_OFF")
            };
            graph.AddNode(pbr);
            if (current.custom == null)
                graph.activeTargets.OfType<UniversalTarget>().Single().receiveShadows = !lightingFlags.Contains("_RECEIVE_SHADOWS_OFF");

            var stage = new Stage(current.Title + "Surface · " + f.Name.GetName());
            var body = new List<string>();
            var members = new Dictionary<string, string> { [input + ".normalWS"] = "WSI_NormalWS" };
            var assigned = new HashSet<string>();
            var clips = new List<string>();
            bool hasInput = false, hasSurface = false, zero = false;
            var generated = new HashSet<string>();
            if (surface != null)
                foreach (var field in SurfaceFields) members.Add(surface + "." + field.name, "WSI_" + field.name);
            string Rewrite(string text)
            {
                foreach (var pair in members) text = ReplaceName(text, pair.Key, pair.Value);
                return text;
            }

            // Keep assignment order, including reads of earlier fields, until the
            // standard Body expander can turn each independent output into nodes.
            foreach (var statement in statements.Take(end))
            {
                if (statement is H.VariableDeclarationStatementNode d && Text(d.Kind) is "InputData" or "SurfaceData")
                {
                    string type = Text(d.Kind);
                    bool isInput = type == "InputData";
                    if (d.Declarators.Count != 1 || d.Declarators[0].Name.Identifier != (isInput ? input : surface))
                        throw new FormatException("Declare a single named " + type + " used by UniversalFragmentPBR.");
                    bool initialized = d.Declarators[0].Initializer != null;
                    if (initialized && !Compact(Text(d)).EndsWith("=(" + type + ")0;", StringComparison.Ordinal))
                        throw new FormatException("Use (" + type + ")0 or explicit field assignments.");
                    if (isInput) { hasInput = true; body.Add("half3 WSI_NormalWS;"); }
                    else
                    {
                        hasSurface = true;
                        zero = initialized;
                        foreach (var field in SurfaceFields)
                            body.Add((field.width == 1 ? "half " : "half3 ") + "WSI_" + field.name + (zero ? " = 0;" : ";"));
                    }
                    continue;
                }
                if (statement is H.ExpressionStatementNode { Expression: H.AssignmentExpressionNode a })
                {
                    string dest = Compact(Text(a.Left));
                    if (dest.StartsWith(input + ".", StringComparison.Ordinal) && dest != input + ".normalWS")
                    {
                        string field = dest.Substring(input.Length + 1);
                        if (a.Operator != H.OperatorKind.Assignment || !PipelineInput(field, Compact(Text(a.Right))))
                            throw new FormatException("Custom InputData." + field + " cannot be represented by Unity PBR.");
                        generated.Add(field);
                        continue;
                    }
                    if (members.TryGetValue(dest, out string local) && a.Operator == H.OperatorKind.Assignment)
                        assigned.Add(local);
                }
                if (statement is H.ExpressionStatementNode { Expression: H.FunctionCallExpressionNode clip } &&
                    clip.Name.GetName() == "clip" && clip.Arguments.Count == 1)
                {
                    string test = "WSI_Keep" + clips.Count;
                    body.Add("float " + test + " = (" + Rewrite(Text(clip.Arguments[0])) + ") < 0.0 ? 1.0 : -1.0;");
                    clips.Add(test);
                    continue;
                }
                body.Add(Rewrite(Text(statement)));
            }

            if (!hasInput || !assigned.Contains("WSI_NormalWS") || surface != null && !hasSurface)
                throw new FormatException("Declare InputData, assign its world-space normalWS and provide the surface to UniversalFragmentPBR.");
            if (surface == null)
            {
                for (int i = 1; i <= 7; i++)
                {
                    var field = SurfaceFields[i - 1];
                    string local = "WSI_" + field.name;
                    body.Add((field.width == 1 ? "half " : "half3 ") + local + " = " + Rewrite(Text(call.Arguments[i])) + ";");
                    assigned.Add(local);
                }
            }
            var links = new List<(int port, int slot)>();
            void Field(string name, int slot, int width)
            {
                string local = "WSI_" + name, output = "WSI_Out_" + name;
                if (!zero && !assigned.Contains(local)) throw new FormatException("Missing surface field " + name);
                body.Add(output + " = " + local + ";");
                if (slot >= 0) links.Add((stage.Output(output, width), slot));
                else stage.Output(output, width, Block(BlockFields.SurfaceDescription.Alpha));
            }
            Field("NormalWS", UnityPBRNode.WorldNormalSlot, 3);
            foreach (var field in SurfaceFields)
                if (field.slot != -2 && pbr.Uses(field.slot)) Field(field.name, field.slot, field.width);
            if (clips.Count > 0)
            {
                graph.activeTargets.OfType<UniversalTarget>().Single().alphaClip = true;
                WhimSurfaceSubTarget.SyncOutputs(graph);
                stage.Output("WSI_Threshold", 1, Block(BlockFields.SurfaceDescription.AlphaClipThreshold));
                body.Add("WSI_Threshold = WSI_alpha + " + clips.Aggregate((x, y) => $"max({x}, {y})") + ";");
                report.converted.Add("Lit clipping → Alpha Clip Threshold");
            }

            stage.body = string.Join("\n", body);
            BindMainLight(stage, generated.Contains("shadowCoord") ? input + ".shadowCoord" : null);
            if (Uses(stage.body, input) || surface != null && Uses(stage.body, surface) || Uses(stage.body, "UniversalFragmentPBR"))
                throw new FormatException("Unsupported use of the lighting structs. Use explicit field assignments and a single lighting call.");
            BindInputs(stage, f, false);
            var fn = Emit(stage, helpers);
            foreach (var link in links) Link(fn.GetSlotReference(link.port), pbr.GetSlotReference(link.slot));
            current.outputs.Add(Block(WhimSurfaceBlocks.Color), pbr.GetSlotReference(UnityPBRNode.ColorSlot));
            report.converted.Add(current.Title + "UniversalFragmentPBR → Unity PBR · " +
                (pbr.specularWorkflow ? "Specular" : "Metallic") + (pbr.clearCoat ? " · Clear Coat" : ""));
            report.converted.Add("InputData.normalWS → World Normal · SurfaceData.alpha → Alpha");
            report.review.Add("URP supplies position, view direction, shadows, GI and additional lights. Check lighting in your scene." +
                (generated.Count == 0 ? "" : " Rebuilt fields: " + string.Join(", ", generated.OrderBy(s => s)) + "."));
            if (assigned.Contains("WSI_normalTS"))
                report.review.Add("Unity PBR uses InputData.normalWS. SurfaceData.normalTS alone does not change the world normal.");
        }

        static bool PipelineInput(string field, string value) => field switch
        {
            "positionWS" or "positionCS" => Regex.IsMatch(value, @"^\w+(\.\w+)?$"),
            "viewDirectionWS" => Regex.IsMatch(value,
                @"^(GetWorldSpaceNormalizeViewDir\(\w+(\.\w+)?\)|(SafeNormalize|normalize)\(((_WorldSpaceCameraPos|GetCameraPositionWS\(\))-)?\w+(\.\w+)?\))$"),
            "bakedGI" => Regex.IsMatch(value, @"^SampleSH\(\w+(\.\w+)?\)$"),
            "shadowCoord" => Regex.IsMatch(value, @"^TransformWorldToShadowCoord\(\w+(\.\w+)?\)$") || value == "0",
            "normalizedScreenSpaceUV" => Regex.IsMatch(value, @"^GetNormalizedScreenSpaceUV\(\w+(\.\w+)?\)$"),
            "shadowMask" => Regex.IsMatch(value, @"^(1(\.0)?[hf]?|(half|float)4\(1,1,1,1\))$"),
            "fogCoord" or "vertexLighting" => value == "0",
            _ => false
        };
    }
}
