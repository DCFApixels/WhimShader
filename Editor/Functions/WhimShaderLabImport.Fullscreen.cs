using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor.Rendering.Fullscreen.ShaderGraph;
using UnityEditor.ShaderGraph;
using UnityEngine.Rendering;
using H = DCFApixels.WhimShader.Vendor.UnityShaderParser.HLSL;
using Lab = DCFApixels.WhimShader.Vendor.UnityShaderParser.ShaderLab;
using Blend = UnityEngine.Rendering.BlendMode;

namespace DCFApixels.WhimShader
{
    internal sealed partial class WhimShaderLabImport
    {
        const string BlitHeader = "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl";

        static bool IsBlitProgram(string program)
        {
            string source = Regex.Replace(program, @"/\*[\s\S]*?\*/|//[^\r\n]*", " ");
            return Regex.IsMatch(source, @"(?m)^[ \t]*#[ \t]*include\s+[""<]" + Regex.Escape(BlitHeader) + @"["">]");
        }

        void FullscreenSettings(IEnumerable<Lab.ShaderLabCommandNode> commands)
        {
            var data = WhimFullscreen.Target(graph).fullscreenData;
            data.allowMaterialOverride = false;
            data.depthTestMode = CompareFunction.Disabled;
            data.depthWrite = false;
            data.blendMode = FullscreenBlendMode.Disabled;
            foreach (var command in commands)
            {
                switch (command)
                {
                    case Lab.ShaderLabCommandNameNode or Lab.ShaderLabCommandLodNode: break;
                    case Lab.ShaderLabCommandTagsNode tags:
                        if (tags.Tags.Any(p => p.Key == "RenderPipeline" && p.Value != "UniversalPipeline"))
                            throw new FormatException("Only URP or untagged fullscreen passes are supported.");
                        break;
                    case Lab.ShaderLabCommandCullNode c when !c.Mode.IsPropertyReference && c.Mode.Value == Lab.CullMode.Off: break;
                    case Lab.ShaderLabCommandZWriteNode w when !w.Enabled.IsPropertyReference && !w.Enabled.Value: break;
                    case Lab.ShaderLabCommandZTestNode z when !z.Mode.IsPropertyReference &&
                        z.Mode.Value is Lab.ComparisonMode.Off or Lab.ComparisonMode.Always: break;
                    case Lab.ShaderLabCommandBlendNode b when b.RenderTarget == 0:
                        data.blendMode = b.Enabled ? FullscreenBlendMode.Custom : FullscreenBlendMode.Disabled;
                        if (!b.Enabled) break;
                        var factors = new[] { b.SourceFactorRGB.Value, b.DestinationFactorRGB.Value,
                            b.SourceFactorAlpha ?? b.SourceFactorRGB.Value, b.DestinationFactorAlpha ?? b.DestinationFactorRGB.Value };
                        if (factors.Any(v => v.IsPropertyReference))
                            throw new FormatException("Fullscreen blend factors must be literals.");
                        var values = factors.Select(f => Enum.Parse<Blend>(f.Value.ToString())).ToArray();
                        data.srcColorBlendMode = values[0];
                        data.dstColorBlendMode = values[1];
                        data.srcAlphaBlendMode = values[2];
                        data.dstAlphaBlendMode = values[3];
                        break;
                    case Lab.ShaderLabCommandStencilNode stencil:
                        var state = new WhimCustomPass();
                        Stencil(state, stencil);
                        data.enableStencil = true;
                        data.stencilReference = state.reference;
                        data.stencilReadMask = state.readMask;
                        data.stencilWriteMask = state.writeMask;
                        data.stencilCompareFunction = Enum.Parse<CompareFunction>(state.compare.ToString());
                        data.stencilPassOperation = state.pass;
                        data.stencilFailOperation = state.fail;
                        data.stencilDepthTestFailOperation = state.zFail;
                        report.review.Add("Enable Bind Depth-Stencil Attachment on the renderer feature.");
                        break;
                    default: throw new FormatException("Unsupported fullscreen state " + command.GetType().Name +
                        ". Use Cull Off, ZWrite Off and ZTest Always for a color pass.");
                }
            }
            report.converted.Add("URP Fullscreen · Blit.hlsl Vert → fragment color and alpha");
        }

        void BindBlitInputs(Stage stage, H.FunctionDefinitionNode f)
        {
            if (f.Parameters.Count > 1 || f.Parameters.Any(p => Text(p.ParamType) != "Varyings"))
                throw new FormatException("Expected one Blit.hlsl Varyings parameter or no input.");
            foreach (var p in f.Parameters)
            {
                string id = p.Declarator.Name.Identifier;
                stage.body = ReplaceName(stage.body, id + ".texcoord", "WSI_BlitUV");
                if (Uses(stage.body, id))
                    throw new FormatException("Only Varyings.texcoord is supported for fullscreen fragment inputs.");
            }
        }

        void BindBlitSamples(Stage stage)
        {
            if (Uses(stage.body, "WSI_BlitUV") || Uses(stage.body, "_BlitTexture_TexelSize"))
            {
                var uv = Source("blit:uv", () => new WhimBlitUVNode());
                if (Uses(stage.body, "WSI_BlitUV")) stage.Input("WSI_BlitUV", "Float2", uv);
                if (Uses(stage.body, "_BlitTexture_TexelSize"))
                {
                    stage.body = ReplaceName(stage.body, "_BlitTexture_TexelSize", "WSI_BlitSize");
                    stage.Input("WSI_BlitSize", "Float4", uv.node.GetSlotReference(1));
                }
            }
            stage.body = Regex.Replace(stage.body,
                @"\bSAMPLE_TEXTURE2D(?:_X)?(_LOD)?\s*\(\s*_BlitTexture\s*,\s*sampler_(Linear|Point)Clamp\s*,",
                m => "WhimBlit" + m.Groups[2].Value + (m.Groups[1].Success ? "LOD(" : "("));
            if (Uses(stage.body, "_BlitTexture") || Uses(stage.body, "_BlitScaleBias"))
                throw new FormatException("Use Varyings.texcoord and SAMPLE_TEXTURE2D_X with sampler_LinearClamp or sampler_PointClamp.");
        }

        static H.ReturnStatementNode SingleReturn(H.StatementNode statement) => statement switch
        {
            H.ReturnStatementNode ret => ret,
            H.BlockNode block when block.Statements.Count == 1 => block.Statements[0] as H.ReturnStatementNode,
            _ => null
        };

        // A reachable helper can refer to shader-scope constants independently
        // of the entry point. Recreate only its dependencies in declaration order.
        readonly List<(string name, string declaration)> constants = new();

        bool ReadConstant(H.VariableDeclarationStatementNode statement)
        {
            if (!statement.Modifiers.Contains(H.BindingModifier.Const)) return false;
            string type = Text(statement.Kind);
            if (!Regex.IsMatch(type, @"^(?:float|half|uint|int|bool)[1-4]?$") ||
                statement.Modifiers.Any(m => m is not (H.BindingModifier.Static or H.BindingModifier.Const)))
                throw new FormatException("Use scalar or vector constants in shared HLSL.");
            foreach (var d in statement.Declarators)
            {
                string name = d.Name.Identifier;
                if (d.Initializer is not H.ValueInitializerNode { Expression: { } value } || d.ArrayRanks.Count != 0 ||
                    constants.Any(c => c.name == name) || declarations.ContainsKey(name))
                    throw new FormatException("Unsupported or duplicate global constant " + name);
                constants.Add((name, $"const {type} {name} = {Text(value)};"));
            }
            return true;
        }

        void BindConstants(Stage stage, bool helper)
        {
            if (constants.Count == 0) return;
            string prefix = "";
            for (int i = constants.Count - 1; i >= 0; --i)
            {
                var c = constants[i];
                if (!Uses(stage.body, c.name) && !Uses(prefix, c.name)) continue;
                if (Regex.IsMatch(stage.body, @"\b(?:float|half|uint|int|bool)[1-4]?\s+" + Regex.Escape(c.name) + @"\b"))
                    throw new FormatException("Rename the local that shadows global constant " + c.name);
                prefix = c.declaration + "\n" + prefix;
                report.converted.Add("HLSL constant · " + c.name);
            }
            if (prefix.Length > 0)
                stage.body = stage.body.Insert(helper ? stage.body.IndexOf('{') + 1 : 0, prefix);
        }
    }
}
